using AwA.Code.Extensibility;

namespace AwaGo;

/// <summary>Native entry point of awacode.go (port of src/extension.ts <c>activate</c>/<c>deactivate</c>).</summary>
public sealed class GoExtension : IAwaExtension
{
    public GoExtensionCore? Core { get; private set; }

    public async Task ActivateAsync(ExtensionContext context, CancellationToken cancellation)
    {
        var core = await GoExtensionCore.ActivateAsync(new AwaPlatform(context), cancellation: cancellation);
        Core = core;
        context.Subscriptions.Add(core);
    }
}

/// <summary>
/// The activated extension over an <see cref="IGoPlatform"/>: host runtime, status bar, <c>awa-delve</c> debug
/// provider, the twelve commands and the cached Go workspace snapshot (the TS <c>activate</c> return value).
/// </summary>
public sealed class GoExtensionCore : IDisposable
{
    public const string Version = "0.3.0";

    public static readonly IReadOnlyList<string> RegisteredCommands =
    [
        "awacode.go.testAll",
        "awacode.go.testPackage",
        "awacode.go.testAtCursor",
        "awacode.go.runTest",
        "awacode.go.debugTest",
        "awacode.go.build",
        "awacode.go.run",
        "awacode.go.vet",
        "awacode.go.modTidy",
        "awacode.go.formatFile",
        "awacode.go.addStructTags",
        "awacode.go.inspectModule",
        "awacode.go.generateLaunchJson",
        "awacode.go.doctor",
        "awacode.go.explorer.refresh",
        "awacode.go.explorer.openItem",
    ];

    private readonly List<IDisposable> registrations = [];
    private readonly CancellationTokenSource shutdown = new();
    private int disposed;

    private GoExtensionCore(GoHost host, GoToolEnvironment? toolEnvironment)
    {
        Host = host;
        ToolEnvironment = toolEnvironment;
        StatusBar = new GoStatusBarManager(host);
        DebugProvider = new GoDebugConfigurationProvider(host, () => CachedWorkspace, toolEnvironment);
        LanguageServer = new GoLanguageServerManager(host, toolEnvironment);
        CodeLensProvider = new GoTestCodeLensProvider();
        Explorer = new GoExplorerProvider();
        Commands = new GoCommands(this);
    }

    public GoHost Host { get; }

    public GoStatusBarManager StatusBar { get; }

    public GoDebugConfigurationProvider DebugProvider { get; }

    public GoLanguageServerManager LanguageServer { get; }

    public GoTestCodeLensProvider CodeLensProvider { get; }

    public GoExplorerProvider Explorer { get; }

    public GoCommands Commands { get; }

    /// <summary>Overrides the process environment used for tool detection (tests); null = the real environment.</summary>
    public GoToolEnvironment? ToolEnvironment { get; }

    public GoWorkspaceSnapshot CachedWorkspace { get; internal set; } = new();

    public static async Task<GoExtensionCore> ActivateAsync(
        IGoPlatform platform,
        GoToolEnvironment? toolEnvironment = null,
        CancellationToken cancellation = default)
    {
        var host = new GoHost(platform);
        var core = new GoExtensionCore(host, toolEnvironment);
        try
        {
            core.CachedWorkspace = await core.DiscoverAsync(host.GetWorkspaceRoots(), cancellation);
            core.StatusBar.UpdateFromWorkspace(core.CachedWorkspace);

            host.SafeRegisterDebugConfigurationProvider(GoDebugConfigurationProvider.DebugType, core.DebugProvider);
            host.SafeRegisterCodeLensProvider([DocumentFilter.ForLanguage("go")], core.CodeLensProvider.ProvideCodeLensesAsync);
            core.Explorer.View = host.SafeCreateTreeView(GoExplorerProvider.ViewId, core.Explorer, new TreeViewOptions { ShowCollapseAll = true });
            core.Explorer.UpdateSnapshot(core.CachedWorkspace);

            foreach (var (id, handler) in core.Commands.CreateHandlers())
                core.registrations.Add(platform.RegisterCommand(id, handler));

            try
            {
                platform.ConfigurationChanged += core.OnConfigurationChanged;
                core.registrations.Add(new Disposable(() => platform.ConfigurationChanged -= core.OnConfigurationChanged));
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
            {
                // Guard optional configuration listener differences.
            }

            try
            {
                platform.TrustGranted += core.OnTrustGranted;
                core.registrations.Add(new Disposable(() => platform.TrustGranted -= core.OnTrustGranted));
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
            {
                // Guard optional trust listener differences.
            }

            await core.LanguageServer.EnsureAsync(force: false, cancellation);

            host.Log(
                $"Activated awacode.go v{Version} ({RegisteredCommands.Count} commands, {core.CachedWorkspace.Modules.Count} module(s), " +
                $"capabilities={host.Capabilities.ToJsonString()}) [native host].");
            return core;
        }
        catch
        {
            core.Dispose();
            throw;
        }
    }

    /// <summary>Discovers go.mod / go.work files off the calling (extension) thread.</summary>
    public Task<GoWorkspaceSnapshot> DiscoverAsync(IReadOnlyList<string> roots, CancellationToken cancellation = default) =>
        Task.Run(() => GoModParser.DiscoverGoWorkspace(roots, cancellation), cancellation);

    /// <summary>The TS API's <c>tooling.runDoctor()</c>: re-scan, detect, report and refresh the status bar (no notification).</summary>
    public async Task<GoDoctorReport> RunDoctorAsync(CancellationToken cancellation = default)
    {
        var settings = Host.GetSettings();
        CachedWorkspace = await DiscoverAsync(Host.GetWorkspaceRoots(), cancellation);
        var tooling = await GoDetector.DetectGoToolingAsync(settings, ToolEnvironment, cancellation);
        var report = GoDetector.BuildGoDoctorReport(tooling, CachedWorkspace);
        StatusBar.UpdateFromWorkspace(CachedWorkspace);
        StatusBar.UpdateFromDoctor(report);
        Explorer.UpdateSnapshot(CachedWorkspace);
        return report;
    }

    /// <summary>AwA.Code does not scope configuration events by section: refresh on every change.</summary>
    private void OnConfigurationChanged() => _ = RefreshAfterConfigurationChangedAsync();

    private void OnTrustGranted() => _ = EnsureLanguageServerBackgroundAsync();

    private async Task RefreshAfterConfigurationChangedAsync()
    {
        try
        {
            CachedWorkspace = await DiscoverAsync(Host.GetWorkspaceRoots(), shutdown.Token);
            StatusBar.UpdateFromWorkspace(CachedWorkspace);
            Explorer.UpdateSnapshot(CachedWorkspace);
            await LanguageServer.EnsureAsync(force: false, shutdown.Token);
        }
        catch (OperationCanceledException)
        {
            // Extension shutting down.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            Host.Log($"Workspace refresh failed: {ex.Message}");
        }
    }

    private async Task EnsureLanguageServerBackgroundAsync()
    {
        try
        {
            await LanguageServer.EnsureAsync(force: false, shutdown.Token);
        }
        catch (OperationCanceledException)
        {
            // Extension shutting down.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            Host.Log($"Language server refresh failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { shutdown.Cancel(); }
        catch (ObjectDisposedException) { }
        LanguageServer.Dispose();
        for (int i = registrations.Count - 1; i >= 0; i--)
        {
            try { registrations[i].Dispose(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        registrations.Clear();
        StatusBar.Dispose();
        Host.Dispose();
        shutdown.Dispose();
    }
}
