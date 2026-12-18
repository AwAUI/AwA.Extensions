using AwA.Code.Extensibility;

namespace AwaPython;

/// <summary>Native entry point of awacode.python (port of src/extension.ts).</summary>
public sealed class PythonExtension : IAwaExtension
{
    public const string Id = "awacode.python";
    public const string Version = "0.3.0";

    public static readonly IReadOnlyList<string> RegisteredCommands =
    [
        "awacode.python.doctor",
        "awacode.python.selectInterpreter",
        "awacode.python.refreshEnvironments",
        "awacode.python.discoverTests",
        "awacode.python.runAllTests",
        "awacode.python.runTestAtCursor",
        "awacode.python.runFailedTests",
        "awacode.python.debugCurrentFile",
        "awacode.python.organizeImports",
        "awacode.python.addTypeAnnotationsStub",
        "awacode.python.createVirtualEnv",
        "awacode.python.inspectDependencies",
        "awacode.python.generatePyprojectToml",
        "awacode.python.showOutput",
        "awacode.python.goToTest",
        "awacode.python.runFile",
        "awacode.python.runTestItem",
        "awacode.python.debugTestItem",
    ];

    public PythonHost? Host { get; private set; }
    public PythonWorkspaceModel? WorkspaceModel { get; private set; }
    public PythonStatusBarManager? StatusBar { get; private set; }
    public PythonEnvironmentsTreeProvider? EnvironmentsProvider { get; private set; }
    public PythonTestManager? TestManager { get; private set; }
    public PythonTestExplorerProvider? TestExplorerProvider { get; private set; }
    public PythonTestCodeLensProvider? TestCodeLensProvider { get; private set; }
    public PythonDebugManager? DebugManager { get; private set; }
    public PythonLanguageServerManager? LanguageServerManager { get; private set; }

    /// <summary>The initial environment scan + test discovery, started in the background by activation.</summary>
    public Task InitialScanTask { get; private set; } = Task.CompletedTask;

    public Task ActivateAsync(ExtensionContext context, CancellationToken cancellation)
    {
        var host = Host = new PythonHost(context);
        // Subscriptions are disposed in reverse order: the host (output channel, owned registrations) goes last.
        context.Subscriptions.Add(host);

        var workspaceModel = WorkspaceModel = new PythonWorkspaceModel();
        var statusBar = StatusBar = PythonStatusBarManager.Create(host);
        context.Subscriptions.Add(statusBar);

        var environmentsProvider = EnvironmentsProvider = PythonEnvironmentsTreeProvider.Register(host, workspaceModel);
        var debugSetup = PythonDebugManager.Register(host, workspaceModel);
        DebugManager = debugSetup.Manager;

        var testManager = TestManager = new PythonTestManager(host, workspaceModel);
        var testExplorer = TestExplorerProvider = PythonTestExplorerProvider.Register(host, testManager);
        var codeLensSetup = PythonTestCodeLensProvider.Register(host, testManager);
        TestCodeLensProvider = codeLensSetup.Provider;

        var lspManager = LanguageServerManager = new PythonLanguageServerManager(host, workspaceModel);
        context.Subscriptions.Add(lspManager);

        PythonCommands.Register(
            host,
            workspaceModel,
            environmentsProvider,
            testManager,
            testExplorer,
            statusBar,
            debugSetup.Manager,
            ct => lspManager.EnsureAsync(cancellation: ct));

        var shutdown = new CancellationTokenSource();
        var shutdownToken = shutdown.Token;
        context.Subscriptions.Add(new Disposable(() =>
        {
            try { shutdown.Cancel(); }
            catch (ObjectDisposedException) { }
            shutdown.Dispose();
        }));

        // AwA.Code does not scope configuration change events by section: refresh on every change.
        async void OnConfigurationChanged()
        {
            try
            {
                var snap = await environmentsProvider.RefreshAsync(shutdownToken);
                statusBar.UpdateFromWorkspace(snap);
                await lspManager.EnsureAsync(cancellation: shutdownToken);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                host.Log($"Configuration refresh failed: {ex.Message}");
            }
        }
        host.Workspace.ConfigurationChanged += OnConfigurationChanged;
        context.Subscriptions.Add(new Disposable(() => host.Workspace.ConfigurationChanged -= OnConfigurationChanged));

        async void OnTrustGranted()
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
                host.Log($"Trust-granted language server refresh failed: {ex.Message}");
            }
        }
        host.Workspace.TrustGranted += OnTrustGranted;
        context.Subscriptions.Add(new Disposable(() => host.Workspace.TrustGranted -= OnTrustGranted));

        // Non-blocking initial scan: interpreter probes spawn processes, so activation returns immediately.
        InitialScanTask = InitialScanAsync(host, environmentsProvider, statusBar, testManager, lspManager, shutdownToken);
        return Task.CompletedTask;
    }

    private static async Task InitialScanAsync(
        PythonHost host,
        PythonEnvironmentsTreeProvider environmentsProvider,
        PythonStatusBarManager statusBar,
        PythonTestManager testManager,
        PythonLanguageServerManager lspManager,
        CancellationToken cancellation)
    {
        try
        {
            var initialSnap = await environmentsProvider.RefreshAsync(cancellation);
            statusBar.UpdateFromWorkspace(initialSnap);
            await lspManager.EnsureAsync(cancellation: cancellation);
            if (initialSnap.Roots.Count > 0)
                testManager.DiscoverWorkspaceTests(cancellation);

            host.Log(
                $"Activated {Id} v{Version} ({RegisteredCommands.Count} commands, {initialSnap.Interpreters.Count} interpreters, " +
                $"{initialSnap.Dependencies.Count} dependencies, capabilities={host.Capabilities.ToJsonText()}) [native host].");
        }
        catch (OperationCanceledException)
        {
            // Extension shut down during the initial scan.
        }
        catch (Exception ex)
        {
            host.Log($"Initial Python workspace scan failed: {ex.Message}");
        }
    }
}
