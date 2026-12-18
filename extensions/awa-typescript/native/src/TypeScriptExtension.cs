// AwA TypeScript & JavaScript (`awacode.typescript`) native entry point. Port of src/extension.ts.

using AwA.Code.Extensibility;

namespace AwaTypeScript;

/// <summary>What activation wired up (the TS <c>activate()</c> API object, minus the pure helpers).</summary>
public sealed record TypeScriptActivation(
    ITypeScriptHost Host,
    TsWorkspaceModel WorkspaceModel,
    NpmScriptsTreeProvider NpmScriptsProvider,
    bool NpmScriptsViewRegistered,
    TypeScriptStatusBarManager StatusBar,
    TsDebugManager DebugManager,
    bool DebugProviderRegistered,
    TsTestCodeLensProvider TestCodeLensProvider,
    bool TestCodeLensRegistered,
    TsLanguageServerManager LanguageServerManager);

public sealed class TypeScriptExtension : IAwaExtension
{
    public const string Id = "awacode.typescript";
    public const string Version = "0.3.0";

    public static readonly IReadOnlyList<string> RegisteredCommands =
    [
        "awacode.typescript.doctor",
        "awacode.typescript.refreshScripts",
        "awacode.typescript.runNpmScript",
        "awacode.typescript.typecheck",
        "awacode.typescript.organizeImports",
        "awacode.typescript.convertToArrowFunction",
        "awacode.typescript.toggleAsyncAwait",
        "awacode.typescript.scaffoldTsConfig",
        "awacode.typescript.discoverTests",
        "awacode.typescript.runAllTests",
        "awacode.typescript.runTestAtCursor",
        "awacode.typescript.selectPackageManager",
        "awacode.typescript.inspectDependencies",
        "awacode.typescript.openTsConfig",
        "awacode.typescript.showOutput",
        "awacode.ts.debugFile",
        "awacode.ts.generateLaunchJson",
        "awacode.ts.runFile",
        "awacode.ts.testAll",
        "awacode.ts.runTestItem",
        "awacode.ts.debugTestItem",
    ];

    public TypeScriptActivation? Activation { get; private set; }

    public Task ActivateAsync(ExtensionContext context, CancellationToken cancellation)
    {
        var host = new TypeScriptHost(context);
        // Subscriptions are disposed in reverse order: the host (output channel, owned registrations) goes last.
        context.Subscriptions.Add(host);
        Activation = Activate(host);
        return Task.CompletedTask;
    }

    /// <summary>Host-independent activation (tests pass an in-memory host).</summary>
    public static TypeScriptActivation Activate(ITypeScriptHost host)
    {
        var workspaceModel = new TsWorkspaceModel();
        var statusBar = new TypeScriptStatusBarManager(host);
        host.AddSubscription(statusBar);

        var npmScripts = NpmScriptsTreeProvider.RegisterNpmScriptsView(host, workspaceModel);
        var debugSetup = TsDebugManager.Register(host);
        var codeLensSetup = TsTestCodeLensProvider.Register(host, workspaceModel);
        var lspManager = new TsLanguageServerManager(host);
        host.AddSubscription(lspManager);

        TsCommands.Register(host, workspaceModel, npmScripts.Provider, statusBar, debugSetup.Manager);

        var shutdown = new CancellationTokenSource();
        var shutdownToken = shutdown.Token;
        host.AddSubscription(new Disposable(() =>
        {
            try { shutdown.Cancel(); }
            catch (ObjectDisposedException) { }
            shutdown.Dispose();
        }));

        async void RefreshLanguageServer()
        {
            try
            {
                await lspManager.EnsureAsync(cancellation: shutdownToken);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                host.Log($"Language server refresh failed: {ex.Message}");
            }
        }

        // AwA.Code does not scope the event by section: refresh on any configuration change.
        host.OnConfigurationChanged(() =>
        {
            try
            {
                var snap = npmScripts.Provider.Refresh();
                statusBar.UpdateFromWorkspace(snap);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                host.Log($"Configuration refresh failed: {ex.Message}");
            }
            RefreshLanguageServer();
        });

        host.OnTrustGranted(RefreshLanguageServer);

        var initialSnap = npmScripts.Provider.Refresh();
        statusBar.UpdateFromWorkspace(initialSnap);
        RefreshLanguageServer();

        host.Log(
            $"Activated {Id} v{Version} ({RegisteredCommands.Count} commands, {initialSnap.Packages.Count} packages, " +
            $"pm={initialSnap.PackageManager.PackageManager}, capabilities={host.Capabilities.ToJson().ToJsonString()}).");

        return new TypeScriptActivation(
            host,
            workspaceModel,
            npmScripts.Provider,
            npmScripts.Registered,
            statusBar,
            debugSetup.Manager,
            debugSetup.Registered,
            codeLensSetup.Provider,
            codeLensSetup.Registered,
            lspManager);
    }
}
