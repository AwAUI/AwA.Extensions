using System.Text.Json;
using AwA.Code.Extensibility;
using AwaUiStudio.Features;
using AwaUiStudio.Preview;

namespace AwaUiStudio;

/// <summary>Native entry point of awacode.awaui (AwAUI Studio).</summary>
public sealed class AwaUiExtension : IAwaExtension
{
    public const string Version = "0.2.2";

    public static readonly IReadOnlyList<string> RegisteredCommands =
    [
        "awaui.run",
        "awaui.preview.open",
        "awaui.hotReload.start",
        "awaui.hotReload.apply",
        "awaui.verifyNow",
        "awaui.newProject",
        "awaui.doctor",
        "awaui.explainDiagnostic",
        "awaui.restartLanguageServer",
        "awaui.sessions.refresh",
        "awaui.sessions.clean",
        "awaui.sessions.snapshot",
        "awaui.sessions.screenshot",
        "awaui.sessions.logs",
    ];

    public StudioHost? Host { get; private set; }
    public LanguageServerFeature? LanguageServer { get; private set; }
    public SessionsFeature? Sessions { get; private set; }
    public VerifyFeature? Verify { get; private set; }
    public HotReloadFeature? HotReload { get; private set; }
    public PreviewFeature? Preview { get; private set; }
    private StudioLspClient? lspBackend;

    public async Task ActivateAsync(ExtensionContext context, CancellationToken cancellation)
    {
        Text.UseLocale(context.UiLocale);
        var host = Host = new StudioHost(context);
        context.Subscriptions.Add(host);
        host.Log($"AwAUI Studio {Version} activated ({context.ActivationReason}).");

        var languageServer = LanguageServer = new LanguageServerFeature(host);
        context.Subscriptions.Add(languageServer);
        var sessions = Sessions = new SessionsFeature(host, SynchronizationContext.Current);
        context.Subscriptions.Add(sessions);
        var verify = Verify = new VerifyFeature(host, sessions);
        context.Subscriptions.Add(verify);
        var backend = lspBackend = new StudioLspClient(
            () => languageServer.Resolve(),
            () => host.WorkspaceRoots.FirstOrDefault(),
            host.Log);
        context.Subscriptions.Add(new Disposable(() =>
        {
            if (Interlocked.Exchange(ref lspBackend, null) is { } b)
                _ = b.DisposeAsync();
        }));
        var hotReload = HotReload = new HotReloadFeature(host, backend);
        hotReload.PatchApplied += verify.ShowFastPatch;
        context.Subscriptions.Add(hotReload);
        var preview = Preview = new PreviewFeature(host, backend, SynchronizationContext.Current);
        context.Subscriptions.Add(preview);
        var run = new RunFeature(host, sessions, hotReload.BuildLaunchEnvironmentAsync);
        context.Subscriptions.Add(run);
        var newProject = new NewProjectFeature(host);
        var doctor = new DoctorFeature(host, languageServer);
        var diagnostics = new DiagnosticsFeature(host);
        context.Subscriptions.Add(diagnostics);

        host.RunRequested = () => run.RunAsync(null, CancellationToken.None);
        run.NewProjectRequested = () => newProject.RunAsync(CancellationToken.None);
        newProject.RunRequested = project => run.RunAsync(project, CancellationToken.None);
        languageServer.DoctorRequested = () => doctor.RunAsync(CancellationToken.None);

        var commands = context.Commands;
        context.Subscriptions.Add(commands.Register("awaui.run", (args, ct) => run.RunAsync(args.GetString(0), ct)));
        context.Subscriptions.Add(commands.Register("awaui.preview.open", (args, ct) => preview.OpenAsync(args.GetString(0), ct)));
        context.Subscriptions.Add(commands.Register("awaui.hotReload.start", ct => hotReload.StartCommandAsync(ct)));
        context.Subscriptions.Add(commands.Register("awaui.hotReload.apply", (args, ct) => hotReload.ApplyFileCommandAsync(args.GetString(0), ct)));
        context.Subscriptions.Add(commands.Register("awaui.verifyNow", (args, ct) => verify.VerifyNowAsync(StudioHost.SessionIdFrom(args), ct)));
        context.Subscriptions.Add(commands.Register("awaui.newProject", ct => newProject.RunAsync(ct)));
        context.Subscriptions.Add(commands.Register("awaui.doctor", ct => doctor.RunAsync(ct)));
        context.Subscriptions.Add(commands.Register("awaui.explainDiagnostic", (args, ct) => diagnostics.ExplainAsync(ExplainArgument(args), ct)));
        context.Subscriptions.Add(commands.Register("awaui.restartLanguageServer", async ct =>
        {
            hotReload.Reset();
            preview.ResetBackendState();
            await backend.StopAsync().ConfigureAwait(false);
            await languageServer.EnsureAsync(force: true, ct).ConfigureAwait(false);
        }));
        context.Subscriptions.Add(commands.Register("awaui.sessions.refresh", _ =>
        {
            sessions.Rescan();
            return Task.CompletedTask;
        }));
        context.Subscriptions.Add(commands.Register("awaui.sessions.clean", _ => sessions.CleanAsync()));
        context.Subscriptions.Add(commands.Register("awaui.sessions.snapshot", (args, ct) => sessions.SnapshotAsync(StudioHost.SessionIdFrom(args), ct)));
        context.Subscriptions.Add(commands.Register("awaui.sessions.screenshot", (args, ct) => sessions.ScreenshotAsync(StudioHost.SessionIdFrom(args), ct)));
        context.Subscriptions.Add(commands.Register("awaui.sessions.logs", (args, ct) => sessions.ShowLogAsync(StudioHost.SessionIdFrom(args), ct)));

        // Settings can point at another server or turn it off; trust allows servers to start.
        Action onConfigChanged = () => _ = RefreshLanguageServerAndBackendAsync(languageServer, hotReload, preview, backend, host, force: false);
        Action onTrustGranted = () => _ = EnsureLanguageServerSafelyAsync(languageServer, host, force: true);
        context.Workspace.ConfigurationChanged += onConfigChanged;
        context.Workspace.TrustGranted += onTrustGranted;
        context.Subscriptions.Add(new Disposable(() =>
        {
            context.Workspace.ConfigurationChanged -= onConfigChanged;
            context.Workspace.TrustGranted -= onTrustGranted;
        }));

        await languageServer.EnsureAsync(force: false, cancellation);
    }

    public async Task DeactivateAsync(CancellationToken cancellation)
    {
        Preview?.Dispose();
        HotReload?.Dispose();
        if (Interlocked.Exchange(ref lspBackend, null) is { } backend)
            await backend.DisposeAsync().ConfigureAwait(false);
    }

    private static async Task RefreshLanguageServerAndBackendAsync(
        LanguageServerFeature languageServer,
        HotReloadFeature hotReload,
        PreviewFeature preview,
        StudioLspClient backend,
        StudioHost host,
        bool force)
    {
        var before = languageServer.Current;
        await EnsureLanguageServerSafelyAsync(languageServer, host, force);
        if (!Equals(before, languageServer.Current) && backend.IsRunning)
        {
            hotReload.Reset();
            preview.ResetBackendState();
            await backend.StopAsync();
        }
    }

    private static async Task EnsureLanguageServerSafelyAsync(LanguageServerFeature languageServer, StudioHost host, bool force)
    {
        try
        {
            await languageServer.EnsureAsync(force, CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            host.Log($"Language server refresh failed: {ex.Message}");
        }
    }

    /// <summary>An AW code passed as a string, or as a diagnostic object with a <c>code</c> (Problems panel actions).</summary>
    private static string? ExplainArgument(CommandArgs args)
    {
        if (args.Count == 0)
            return null;
        var arg = args[0];
        if (arg.ValueKind == JsonValueKind.String)
            return arg.GetString();
        if (arg.ValueKind == JsonValueKind.Object && arg.TryGetProperty("code", out var code))
        {
            if (code.ValueKind == JsonValueKind.String)
                return code.GetString();
            if (code.ValueKind == JsonValueKind.Object && code.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        return null;
    }
}
