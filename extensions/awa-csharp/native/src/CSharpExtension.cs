using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>Entry point of awacode.csharp: the NativeAOT host AwA.Code runs for <c>awa.nativeMain</c>.</summary>
public sealed class CSharpExtension : IAwaExtension
{
    public const string Version = "0.6.0";

    public static readonly IReadOnlyList<string> RegisteredCommands =
    [
        "awacode.csharp.organizeUsings",
        "awacode.csharp.convertNamespaceStyle",
        "awacode.csharp.generateConstructor",
        "awacode.csharp.generateXmlDoc",
        "awacode.csharp.extractInterface",
        "awacode.csharp.implementInterface",
        "awacode.csharp.addMissingUsing",
        "awacode.csharp.toggleAsyncMethod",
        "awacode.csharp.newItem",
        "awacode.csharp.newProject",
        "awacode.csharp.newSolution",
        "awacode.csharp.addProjectToSolution",
        "awacode.csharp.removeProjectFromSolution",
        "awacode.csharp.generateEditorConfig",
        "awacode.csharp.selectSolution",
        "awacode.csharp.inspectSolution",
        "awacode.csharp.selectConfiguration",
        "awacode.csharp.generateAssets",
        "awacode.csharp.dotnetBuild",
        "awacode.csharp.dotnetTest",
        "awacode.csharp.dotnetRestore",
        "awacode.csharp.dotnetClean",
        "awacode.csharp.dotnetFormat",
        "awacode.csharp.addPackage",
        "awacode.csharp.addProjectReference",
        "awacode.csharp.doctor",
        "awacode.csharp.selectLanguageServer",
        "awacode.csharp.inspectPackages",
        "awacode.csharp.solutionExplorer.refresh",
        "awacode.csharp.solutionExplorer.openFile",
        "awacode.csharp.solutionExplorer.openProjectFile",
        "awacode.csharp.solutionExplorer.buildProject",
        "awacode.csharp.solutionExplorer.rebuildProject",
        "awacode.csharp.solutionExplorer.cleanProject",
        "awacode.csharp.solutionExplorer.runProject",
        "awacode.csharp.test.discover",
        "awacode.csharp.test.runAll",
        "awacode.csharp.test.runProject",
        "awacode.csharp.test.runAtCursor",
        "awacode.csharp.test.runFailed",
        "awacode.csharp.test.debugAtCursor",
        "awacode.csharp.test.goToTest",
        "awacode.csharp.test.openStackFrame",
        "awacode.csharp.nuget.searchAndInstall",
        "awacode.csharp.nuget.checkOutdated",
        "awacode.csharp.nuget.removePackage",
        "awacode.csharp.setStartupProject",
        "awacode.csharp.selectLaunchProfile",
        "awacode.csharp.hotReload",
        "awacode.csharp.manageTools",
        "awacode.csharp.solution.manage",
        "awacode.csharp.solution.addFolder",
        "awacode.csharp.solution.addItem",
        "awacode.csharp.solution.migrateToSlnx",
        "awacode.csharp.solution.createFilter",
        "awacode.csharp.project.properties",
        "awacode.csharp.removeProjectReference",
        "awacode.csharp.nuget.manage",
        "awacode.csharp.nuget.audit",
        "awacode.csharp.nuget.upgradeFromLens",
    ];

    public CSharpHost? Host { get; private set; }
    public CSharpWorkspaceModel? WorkspaceModel { get; private set; }
    public CSharpStatusBarManager? StatusBar { get; private set; }
    public CSharpLanguageServerManager? LanguageServer { get; private set; }
    public SolutionExplorerProvider? SolutionExplorer { get; private set; }
    public TestExplorerProvider? TestExplorer { get; private set; }
    public CSharpTestManager? TestManager { get; private set; }
    public CSharpTestCodeLensProvider? TestCodeLens { get; private set; }
    public DotnetDebugManager? DebugManager { get; private set; }
    internal WorkspaceOperations? Operations { get; private set; }
    internal ManagerPanel? Manager { get; private set; }
    public Task InitialScanTask { get; private set; } = Task.CompletedTask;
    public Task InitialLanguageServerTask { get; private set; } = Task.CompletedTask;
    internal Func<ExtensionSettings, CSharpLanguageServerLaunch?>? LanguageServerResolverOverride { get; set; }

    private static bool IsWorkspaceStructureFile(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return false;
        ReadOnlySpan<char> fileName = Path.GetFileName(filePath.AsSpan());
        return fileName.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("global.json", StringComparison.OrdinalIgnoreCase);
    }

    public Task ActivateAsync(ExtensionContext context, CancellationToken cancellation)
    {
        var host = Host = new CSharpHost(context);
        // Subscriptions are disposed in reverse order: the host (output channel, owned registrations) goes last.
        context.Subscriptions.Add(host);
        var workspaceModel = WorkspaceModel = new CSharpWorkspaceModel();
        var statusBar = StatusBar = new CSharpStatusBarManager(host);
        context.Subscriptions.Add(statusBar);
        var languageServer = LanguageServer = new CSharpLanguageServerManager(host, LanguageServerResolverOverride);
        context.Subscriptions.Add(languageServer);

        var shutdownCts = new CancellationTokenSource();
        var schedulerLock = new Lock();
        CancellationTokenSource? activeRefreshCts = null;
        Timer? debounceTimer = null;
        bool pendingWorkspaceScan = false;
        bool pendingTestDiscovery = false;
        bool disposed = false;

        // Solution Explorer TreeView ("C# 项目详细信息")
        var solutionExplorer = SolutionExplorerProvider.RegisterSolutionExplorerView(host, workspaceModel);
        SolutionExplorer = solutionExplorer.Provider;
        solutionExplorer.Provider.SnapshotRefreshed += statusBar.UpdateFromWorkspace;
        context.Subscriptions.Add(new Disposable(() => solutionExplorer.Provider.SnapshotRefreshed -= statusBar.UpdateFromWorkspace));

        // Test Explorer TreeView, TRX runner and test CodeLens
        var testManager = TestManager = new CSharpTestManager(host, workspaceModel);
        context.Subscriptions.Add(testManager);
        TestExplorer = TestExplorerProvider.RegisterTestExplorerView(host, testManager).Provider;
        TestCodeLens = CSharpTestCodeLensProvider.RegisterTestCodeLens(host, workspaceModel, testManager).Provider;

        var extSyncContext = SynchronizationContext.Current;

        Task RunCoalescedRefreshAsync(bool scanWorkspace, bool discoverTests)
        {
            CancellationTokenSource linkedCts;
            CancellationTokenSource? previousCts;
            lock (schedulerLock)
            {
                if (disposed) return Task.CompletedTask;
                previousCts = activeRefreshCts;
                linkedCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token);
                activeRefreshCts = linkedCts;
            }

            if (previousCts is not null)
            {
                try { previousCts.Cancel(); }
                catch (ObjectDisposedException) { }
            }

            return ExecuteAsync(linkedCts, scanWorkspace, discoverTests);

            async Task ExecuteAsync(CancellationTokenSource cts, bool doScan, bool doDiscover)
            {
                try
                {
                    var token = cts.Token;
                    WorkspaceModelSnapshot? snap = workspaceModel.GetSnapshot();
                    if (doScan || snap is null)
                    {
                        snap = await solutionExplorer.Provider.RefreshAsync(cancellation: token).ConfigureAwait(true);
                    }

                    if (doDiscover && snap is not null)
                    {
                        await testManager.DiscoverWorkspaceTestsAsync(existingSnapshot: snap, cancellation: token).ConfigureAwait(true);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Superseded by a newer refresh or extension shutdown.
                }
                catch (Exception ex)
                {
                    host.Log($"Background workspace refresh failed: {ex.Message}");
                }
                finally
                {
                    lock (schedulerLock)
                    {
                        if (ReferenceEquals(activeRefreshCts, cts))
                            activeRefreshCts = null;
                    }
                    cts.Dispose();
                }
            }
        }

        void ScheduleBackgroundRefresh(bool scanWorkspace, bool discoverTests, TimeSpan debounce)
        {
            lock (schedulerLock)
            {
                if (disposed) return;
                pendingWorkspaceScan |= scanWorkspace;
                pendingTestDiscovery |= discoverTests;

                if (debounceTimer is null)
                {
                    debounceTimer = new Timer(_ =>
                    {
                        bool runScan;
                        bool runDiscover;
                        lock (schedulerLock)
                        {
                            if (disposed) return;
                            runScan = pendingWorkspaceScan;
                            runDiscover = pendingTestDiscovery;
                            pendingWorkspaceScan = false;
                            pendingTestDiscovery = false;
                            debounceTimer?.Dispose();
                            debounceTimer = null;
                        }

                        if (extSyncContext is not null)
                            extSyncContext.Post(_ => _ = RunCoalescedRefreshAsync(runScan, runDiscover), null);
                        else
                            _ = RunCoalescedRefreshAsync(runScan, runDiscover);
                    }, null, debounce, Timeout.InfiniteTimeSpan);
                }
                else
                {
                    debounceTimer.Change(debounce, Timeout.InfiniteTimeSpan);
                }
            }
        }

        context.Subscriptions.Add(new Disposable(() =>
        {
            CancellationTokenSource? active;
            lock (schedulerLock)
            {
                disposed = true;
                debounceTimer?.Dispose();
                debounceTimer = null;
                active = activeRefreshCts;
                activeRefreshCts = null;
            }
            try { shutdownCts.Cancel(); }
            catch (ObjectDisposedException) { }
            if (active is not null)
            {
                try { active.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            shutdownCts.Dispose();
        }));

        void RefreshWorkspaceViews()
        {
            ScheduleBackgroundRefresh(scanWorkspace: true, discoverTests: false, debounce: TimeSpan.FromMilliseconds(150));
        }

        async Task RefreshLanguageServerSafelyAsync(bool force)
        {
            try
            {
                await languageServer.EnsureAsync(force, shutdownCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Extension shutting down.
            }
            catch (Exception ex)
            {
                host.Log($"C# language server registration refresh failed: {ex.Message}");
            }
        }

        // Zero-config debug provider (awa-coreclr / netcoredbg), Hot Reload and tooling manager
        var debugSetup = DotnetDebugManager.RegisterDebugAndToolingCommands(host, workspaceModel, RefreshWorkspaceViews);
        DebugManager = debugSetup.Manager;

        TestRunner.RegisterTestCommands(host, workspaceModel, testManager, debugSetup.Manager.BuildTestDebugConfiguration);

        // NuGet v3 search / outdated / CPM-aware package manager
        NuGetCommands.Register(host, workspaceModel, RefreshWorkspaceViews);

        // .NET project and solution scaffolding wizard + .editorconfig generator
        ProjectWizardCommands.Register(host, workspaceModel, RefreshWorkspaceViews);

        // Refactoring, item scaffolding, solution, CLI and Doctor commands
        RefactorCommands.Register(host, workspaceModel);
        ProjectCommands.Register(host, workspaceModel);
        SolutionCommands.Register(host, workspaceModel, snap =>
        {
            statusBar.UpdateFromWorkspace(snap);
            solutionExplorer.Provider.ApplySnapshot(snap);
        });
        DotnetCliCommands.Register(host, workspaceModel, (errors, warnings) =>
            statusBar.UpdateDiagnostics((int)Math.Min(errors, int.MaxValue), (int)Math.Min(warnings, int.MaxValue)));

        // Solution / NuGet manager: shared operations, webview panel, commands and package CodeLens
        var operations = Operations = new WorkspaceOperations(host, workspaceModel, snap =>
        {
            statusBar.UpdateFromWorkspace(snap);
            solutionExplorer.Provider.ApplySnapshot(snap);
            Manager?.PublishState(snap);
        });
        context.Subscriptions.Add(operations);
        var manager = Manager = new ManagerPanel(operations, solutionExplorer.Provider.GetStartupProjectPath);
        context.Subscriptions.Add(manager);
        solutionExplorer.Provider.SnapshotRefreshed += manager.PublishState;
        context.Subscriptions.Add(new Disposable(() => solutionExplorer.Provider.SnapshotRefreshed -= manager.PublishState));
        ManagerCommands.Register(host, operations, manager);
        host.RegisterCodeLensProvider([new DocumentFilter("msbuild")], new PackageCodeLensProvider(operations).ProvideCodeLensesAsync);

        DoctorCommand.Register(
            host,
            workspaceModel,
            statusBar.UpdateFromDoctor,
            () => _ = RefreshLanguageServerSafelyAsync(force: false));

        // React to configuration changes (AwA.Code does not scope the event by section) and Workspace Trust grants.
        void OnConfigurationChanged()
        {
            var settings = host.GetSettings();
            host.Log($"Configuration updated: backend={settings.ServerBackend}, config={settings.BuildConfiguration}");
            ScheduleBackgroundRefresh(scanWorkspace: true, discoverTests: false, debounce: TimeSpan.FromMilliseconds(200));
            _ = RefreshLanguageServerSafelyAsync(force: false);
        }
        void OnTrustGranted()
        {
            host.Log("Workspace trust granted; evaluating C# language server registration.");
            _ = RefreshLanguageServerSafelyAsync(force: true);
        }
        host.Workspace.ConfigurationChanged += OnConfigurationChanged;
        host.Workspace.TrustGranted += OnTrustGranted;
        context.Subscriptions.Add(new Disposable(() =>
        {
            host.Workspace.ConfigurationChanged -= OnConfigurationChanged;
            host.Workspace.TrustGranted -= OnTrustGranted;
        }));

        // Debounced file-save watcher: re-scan workspace on project/solution changes, or refresh tests on test .cs saves.
        void OnDocumentSaved(TextDocument doc)
        {
            string filePath = doc.FileName;
            if (IsWorkspaceStructureFile(filePath))
            {
                ScheduleBackgroundRefresh(scanWorkspace: true, discoverTests: true, debounce: TimeSpan.FromMilliseconds(300));
                return;
            }

            if (filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                var snap = workspaceModel.GetSnapshot();
                if (snap is null || snap.Projects.Count == 0)
                {
                    ScheduleBackgroundRefresh(scanWorkspace: false, discoverTests: true, debounce: TimeSpan.FromMilliseconds(300));
                }
                else if (workspaceModel.FindOwningProject(filePath, snap) is { IsTestProject: true })
                {
                    ScheduleBackgroundRefresh(scanWorkspace: false, discoverTests: true, debounce: TimeSpan.FromMilliseconds(300));
                }
            }
        }
        host.Workspace.DidSaveTextDocument += OnDocumentSaved;
        context.Subscriptions.Add(new Disposable(() => host.Workspace.DidSaveTextDocument -= OnDocumentSaved));

        // Non-blocking initial workspace scan, status bar hydration, background test discovery, and LSP auto-registration
        InitialScanTask = RunCoalescedRefreshAsync(scanWorkspace: true, discoverTests: true);
        InitialLanguageServerTask = RefreshLanguageServerSafelyAsync(force: false);

        var caps = host.Capabilities;
        host.Log(
            $"Activated awacode.csharp v{Version} ({RegisteredCommands.Count} commands, background scan started, " +
            $"capabilities={{\"outputChannel\":{Js(caps.OutputChannel)},\"statusBar\":{Js(caps.StatusBar)},\"treeViews\":{Js(caps.TreeViews)}," +
            $"\"codeLens\":{Js(caps.CodeLens)},\"debugProvider\":{Js(caps.DebugProvider)}}}) [native host].");
        return Task.CompletedTask;
    }

    private static string Js(bool value) => value ? "true" : "false";
}
