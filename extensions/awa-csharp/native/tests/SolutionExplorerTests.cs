using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaCSharp;

namespace AwaCSharp.Tests;

// Port of test "7." in test/csharp-extension.test.mjs: full C# Dev Kit Solution Explorer traversal
// (Folders -> Projects -> Dependencies -> Transitive -> Analyzers -> Files) through the native host.
public sealed class SolutionExplorerTests
{
    private static SolutionTempDir CreateWorkspace()
    {
        var temp = new SolutionTempDir("awa-solexp-");
        Directory.CreateDirectory(Path.Combine(temp.PathName, "src", "Core", "bin"));
        temp.Write("App.slnx", """
            <Solution>
              <Folder Name="/src/">
                <Project Path="src/Core/Core.csproj" />
              </Folder>
            </Solution>
            """);
        temp.Write(Path.Combine("src", "Core", "Core.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        temp.Write(Path.Combine("src", "Core", "Services", "Engine.cs"), "namespace Core.Services; public class Engine {}");
        temp.Write(Path.Combine("src", "Core", "Properties", "launchSettings.json"),
            """{"profiles":{"CLI":{"commandName":"Project","commandLineArgs":"--serve"}}}""");
        temp.Write(Path.Combine("src", "Core", "obj", "project.assets.json"), """
            {
              "version": 4,
              "targets": {
                "net11.0": {
                  "Dapper/2.1.35": { "type": "package", "dependencies": { "System.Data.Common": "4.3.0" } },
                  "System.Data.Common/4.3.0": { "type": "package" },
                  "Meziantou.Analyzer/2.0.180": { "type": "package" }
                }
              },
              "libraries": {
                "Meziantou.Analyzer/2.0.180": { "type": "package", "files": ["analyzers/dotnet/cs/Meziantou.Analyzer.dll"] }
              },
              "projectFileDependencyGroups": { "net11.0": ["Dapper >= 2.1.35", "Meziantou.Analyzer >= 2.0.180"] },
              "project": { "frameworks": { "net11.0": { "frameworkReferences": { "Microsoft.NETCore.App": { "privateAssets": "all" } } } } }
            }
            """);
        return temp;
    }

    [Fact]
    public async Task Test7_SolutionExplorerTreeTraversal()
    {
        using var temp = CreateWorkspace();
        string corePath = Path.Combine(temp.PathName, "src", "Core", "Core.csproj");
        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        var provider = host.Extension.SolutionExplorer!;
        Assert.True(host.Extension.Host!.Capabilities.TreeViews);
        Assert.Contains(host.EventsNamed("ui/treeViewRegister"),
            e => e.Params.GetProperty("treeViewId").GetString() == SolutionExplorerProvider.ViewId);

        var roots = provider.GetChildren(null);
        var root = Assert.Single(roots);
        Assert.Equal(SolutionTreeNodeKind.Solution, root.Kind);
        Assert.Contains("项目: 1", root.Description, StringComparison.Ordinal);

        var slnChildren = provider.GetChildren(root);
        Assert.Equal(SolutionTreeNodeKind.SolutionFolder, slnChildren[0].Kind);
        Assert.Equal("src", slnChildren[0].Label);

        var folderChildren = provider.GetChildren(slnChildren[0]);
        var coreNode = folderChildren[0];
        Assert.Equal(SolutionTreeNodeKind.Project, coreNode.Kind);
        Assert.Equal("Core", coreNode.Label);
        Assert.Equal("awaCSharpProject", coreNode.ContextValue);
        Assert.Contains("★ 启动项", coreNode.Description, StringComparison.Ordinal);

        // solutionExplorer.runProject dryRun on the project node
        var runProjRes = await host.ExecuteCommandAsync("awacode.csharp.solutionExplorer.runProject", new JsonObject
        {
            ["projectPath"] = coreNode.ProjectPath,
            ["dryRun"] = true,
        });
        Assert.True(runProjRes.GetProperty("ok").GetBoolean());
        Assert.Equal(["run", "--project", coreNode.ProjectPath],
            runProjRes.GetProperty("args").EnumerateArray().Take(3).Select(static a => a.GetString()));

        var projChildren = provider.GetChildren(coreNode);
        Assert.Contains(projChildren, static c => c.Kind == SolutionTreeNodeKind.DependenciesRoot);
        Assert.Contains(projChildren, static c => c.Kind == SolutionTreeNodeKind.PropertiesRoot);
        Assert.Contains(projChildren, static c => c.Kind == SolutionTreeNodeKind.Directory && c.Label == "Services");
        Assert.DoesNotContain(projChildren, static c => c.Label is "bin" or "obj"); // bin/ and obj/ must be excluded

        var depRoot = projChildren.Single(static c => c.Kind == SolutionTreeNodeKind.DependenciesRoot);
        var depCats = provider.GetChildren(depRoot);
        Assert.Equal(
            [SolutionTreeNodeKind.FrameworksGroup, SolutionTreeNodeKind.PackagesGroup, SolutionTreeNodeKind.ProjectRefsGroup, SolutionTreeNodeKind.AnalyzersGroup],
            depCats.Select(static c => c.Kind));

        // Frameworks
        Assert.Equal("Microsoft.NETCore.App", provider.GetChildren(depCats[0])[0].Label);

        // Direct -> transitive NuGet packages
        var dapperNode = Assert.Single(provider.GetChildren(depCats[1]), static p => p.Label == "Dapper");
        var transitive = Assert.Single(provider.GetChildren(dapperNode));
        Assert.Equal("System.Data.Common", transitive.Label);

        // Roslyn analyzers
        var analyzerGroup = Assert.Single(provider.GetChildren(depCats[3]));
        Assert.Equal("Meziantou.Analyzer", provider.GetChildren(analyzerGroup)[0].Label);

        // Properties -> launchSettings profiles
        var propsNode = projChildren.Single(static c => c.Kind == SolutionTreeNodeKind.PropertiesRoot);
        Assert.Equal("CLI", provider.GetChildren(propsNode)[0].Label);

        // GetTreeItem produces a TreeItem whose command opens files
        var servicesDir = projChildren.Single(static c => c.Label == "Services");
        var engineItem = provider.GetTreeItem(provider.GetChildren(servicesDir)[0]);
        Assert.Equal("awacode.csharp.solutionExplorer.openFile", engineItem.Command?.Id);

        // The same tree as AwA.Code reads it over the protocol (treeView/getChildren).
        var wireRoot = Assert.Single(await host.GetTreeChildrenAsync(SolutionExplorerProvider.ViewId));
        Assert.Equal("解决方案 'App'", wireRoot.GetProperty("label").GetString());
        Assert.Equal((int)TreeItemCollapsibleState.Expanded, wireRoot.GetProperty("collapsibleState").GetInt32());
        var wireSolution = await host.GetTreeChildrenAsync(SolutionExplorerProvider.ViewId, wireRoot.GetProperty("handle").GetString());
        // The manager entries follow the solution content.
        Assert.Equal(["src", "管理解决方案…", "管理 NuGet 包…"], wireSolution.Select(static c => c.GetProperty("label").GetString()));
        Assert.Equal("awacode.csharp.nuget.manage", wireSolution[2].GetProperty("commandId").GetString());
        var wireFolder = wireSolution[0];
        Assert.Equal("src", wireFolder.GetProperty("label").GetString());
        var wireProject = Assert.Single(await host.GetTreeChildrenAsync(SolutionExplorerProvider.ViewId, wireFolder.GetProperty("handle").GetString()));
        Assert.Equal("Core", wireProject.GetProperty("label").GetString());
        Assert.Equal("awaCSharpProject", wireProject.GetProperty("contextValue").GetString());
        Assert.Equal(new Uri(corePath).AbsoluteUri, wireProject.GetProperty("resourceUri").GetString());
        var wireProjectChildren = await host.GetTreeChildrenAsync(SolutionExplorerProvider.ViewId, wireProject.GetProperty("handle").GetString());
        Assert.DoesNotContain(wireProjectChildren, static c => c.GetProperty("label").GetString() is "bin" or "obj");
        var wireServices = Assert.Single(wireProjectChildren, static c => c.GetProperty("label").GetString() == "Services");
        var wireEngine = Assert.Single(await host.GetTreeChildrenAsync(SolutionExplorerProvider.ViewId, wireServices.GetProperty("handle").GetString()));
        Assert.Equal("Engine.cs", wireEngine.GetProperty("label").GetString());
        Assert.Equal("awacode.csharp.solutionExplorer.openFile", wireEngine.GetProperty("commandId").GetString());
        string enginePath = Path.Combine(temp.PathName, "src", "Core", "Services", "Engine.cs");
        Assert.Equal(enginePath, JsonNode.Parse(wireEngine.GetProperty("commandArgumentsJson").GetString()!)![0]!.GetValue<string>());

        // Running the item command opens the file in an editor.
        var openRes = await host.ExecuteCommandAsync("awacode.csharp.solutionExplorer.openFile", JsonValue.Create(enginePath));
        Assert.True(openRes.GetProperty("ok").GetBoolean());
        Assert.Contains(host.CallbacksNamed("showTextDocument"),
            c => c.Params.GetProperty("uri").GetString() == new Uri(enginePath).AbsoluteUri);
    }

    [Fact]
    public async Task GetRootsAsync_JoinsInFlightRefreshWithoutCancellingInitialScan()
    {
        using var temp = new SolutionTempDir("awa-solexp-race-");
        Directory.CreateDirectory(Path.Combine(temp.PathName, "src", "Demo"));
        temp.Write("Demo.slnx", """<Solution><Project Path="src/Demo/Demo.csproj" /></Solution>""");
        temp.Write(Path.Combine("src", "Demo", "Demo.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>""");

        var model = new CSharpWorkspaceModel();
        var snapshots = new List<WorkspaceModelSnapshot>();
        var provider = new SolutionExplorerProvider(model, static () => new ExtensionSettings(), () => [temp.PathName], workspaceState: null);
        provider.SnapshotRefreshed += snapshots.Add;

        // Simulate AwA.Code priming the tree view immediately after activation while the initial scan is in flight.
        var initialRefresh = provider.RefreshAsync();
        var rootsTask = provider.GetRootsAsync(CancellationToken.None);

        var snap = await initialRefresh;
        var roots = await rootsTask;

        Assert.NotNull(snap.ActiveSolution);
        Assert.Equal("Demo.slnx", Path.GetFileName(snap.ActiveSolution!.FilePath));
        Assert.Single(roots, static r => r.Label == "解决方案 'Demo'");
        Assert.Single(snapshots);
    }
}
