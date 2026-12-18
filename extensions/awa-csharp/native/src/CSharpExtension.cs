using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>Native entry point of awacode.csharp v0.3.0 (port of src/extension.ts).</summary>
public sealed class CSharpExtension : IAwaExtension
{
    public const string Version = "0.3.0";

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
    ];

    public CSharpHost? Host { get; private set; }
    public CSharpWorkspaceModel? WorkspaceModel { get; private set; }
    public CSharpStatusBarManager? StatusBar { get; private set; }
    public SolutionExplorerProvider? SolutionExplorer { get; private set; }
    public TestExplorerProvider? TestExplorer { get; private set; }
    public CSharpTestManager? TestManager { get; private set; }
    public CSharpTestCodeLensProvider? TestCodeLens { get; private set; }
    public DotnetDebugManager? DebugManager { get; private set; }

    public Task ActivateAsync(ExtensionContext context, CancellationToken cancellation)
    {
        var host = Host = new CSharpHost(context);
        // Subscriptions are disposed in reverse order: the host (output channel, owned registrations) goes last.
        context.Subscriptions.Add(host);
        var workspaceModel = WorkspaceModel = new CSharpWorkspaceModel();
        var statusBar = StatusBar = new CSharpStatusBarManager(host);
        context.Subscriptions.Add(statusBar);

        // Solution Explorer TreeView ("C# 项目详细信息")
        var solutionExplorer = SolutionExplorerProvider.RegisterSolutionExplorerView(host, workspaceModel);
        SolutionExplorer = solutionExplorer.Provider;

        void RefreshWorkspaceViews()
        {
            var snap = solutionExplorer.Provider.Refresh();
            statusBar.UpdateFromWorkspace(snap);
        }

        // Zero-config debug provider (awa-coreclr / netcoredbg), Hot Reload and tooling manager
        var debugSetup = DotnetDebugManager.RegisterDebugAndToolingCommands(host, workspaceModel, RefreshWorkspaceViews);
        DebugManager = debugSetup.Manager;

        // Test Explorer TreeView, TRX runner and test CodeLens
        var testManager = TestManager = new CSharpTestManager(host, workspaceModel);
        TestExplorer = TestExplorerProvider.RegisterTestExplorerView(host, testManager).Provider;
        TestCodeLens = CSharpTestCodeLensProvider.RegisterTestCodeLens(host, workspaceModel, testManager).Provider;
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
            solutionExplorer.Provider.Refresh();
        });
        DotnetCliCommands.Register(host, workspaceModel, (errors, warnings) =>
            statusBar.UpdateDiagnostics((int)Math.Min(errors, int.MaxValue), (int)Math.Min(warnings, int.MaxValue)));
        DoctorCommand.Register(host, workspaceModel, statusBar.UpdateFromDoctor);

        // React to configuration changes (AwA.Code does not scope the event by section).
        void OnConfigurationChanged()
        {
            var settings = host.GetSettings();
            host.Log($"Configuration updated: backend={settings.ServerBackend}, config={settings.BuildConfiguration}");
            RefreshWorkspaceViews();
        }
        host.Workspace.ConfigurationChanged += OnConfigurationChanged;
        context.Subscriptions.Add(new Disposable(() => host.Workspace.ConfigurationChanged -= OnConfigurationChanged));

        // Initial workspace scan, status bar hydration and fast test discovery
        var initialSnap = solutionExplorer.Provider.Refresh();
        statusBar.UpdateFromWorkspace(initialSnap);
        if (initialSnap.Projects.Count > 0)
            testManager.DiscoverWorkspaceTests();

        var caps = host.Capabilities;
        host.Log(
            $"Activated awacode.csharp v{Version} ({RegisteredCommands.Count} commands, {initialSnap.Projects.Count} projects, " +
            $"capabilities={{\"outputChannel\":{Js(caps.OutputChannel)},\"statusBar\":{Js(caps.StatusBar)},\"treeViews\":{Js(caps.TreeViews)}," +
            $"\"codeLens\":{Js(caps.CodeLens)},\"debugProvider\":{Js(caps.DebugProvider)}}}) [native host].");
        return Task.CompletedTask;
    }

    private static string Js(bool value) => value ? "true" : "false";
}
