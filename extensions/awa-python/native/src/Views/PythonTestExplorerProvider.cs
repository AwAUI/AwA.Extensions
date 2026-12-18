// Port of src/views/pythonTestExplorerProvider.ts: Activity Bar Test Explorer (`awacode.python.testExplorer`,
// "Python 测试资源管理器"). Displays File -> Class (optional) -> Test Function/Method with parametrize badges,
// pass/fail/unrun icons, and click-to-jump navigation.

using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaPython;

public abstract record PythonTestTreeNode(string Id);

public sealed record PyTestFileNode(string Id, DiscoveredPythonTestFile File) : PythonTestTreeNode(Id);

public sealed record PyTestClassNode(string Id, DiscoveredPythonTestClass Cls) : PythonTestTreeNode(Id);

public sealed record PyTestFunctionNode(string Id, DiscoveredPythonTest Test, string Outcome) : PythonTestTreeNode(Id);

public sealed record PyTestEmptyNode(string Id, string Message) : PythonTestTreeNode(Id);

public sealed class PythonTestExplorerProvider : TreeDataProvider<PythonTestTreeNode>, IDisposable
{
    public const string ViewId = "awacode.python.testExplorer";

    private readonly PythonTestManager testManager;

    public PythonTestExplorerProvider(PythonTestManager testManager)
    {
        this.testManager = testManager;
        testManager.DidChangeTests += OnTestsChanged;
    }

    public TreeView<PythonTestTreeNode>? View { get; set; }

    /// <summary>Raised whenever the tree changes (the <c>onDidChangeTreeData</c> event).</summary>
    public event Action? DidChangeTreeData;

    private void OnTestsChanged()
    {
        View?.Refresh();
        DidChangeTreeData?.Invoke();
    }

    public void Refresh()
    {
        testManager.DiscoverWorkspaceTests();
        OnTestsChanged();
    }

    public static string PickOutcomeIcon(string outcome) => outcome switch
    {
        PythonTestOutcome.Passed => "pass",
        PythonTestOutcome.Failed => "error",
        PythonTestOutcome.Skipped => "debug-step-over",
        _ => "beaker",
    };

    public override TreeItem GetTreeItem(PythonTestTreeNode element)
    {
        switch (element)
        {
            case PyTestFileNode file:
                return new TreeItem(file.File.RelativePath)
                {
                    Id = file.Id,
                    Description = $"{file.File.AllTests.Count} tests",
                    Tooltip = file.File.FilePath,
                    CollapsibleState = TreeItemCollapsibleState.Expanded,
                    ContextValue = "awaPythonTestFile",
                    IconId = "file-code",
                };

            case PyTestClassNode cls:
                return new TreeItem(cls.Cls.Name)
                {
                    Id = cls.Id,
                    Description = $"{cls.Cls.Framework} · {cls.Cls.Tests.Count} tests",
                    Tooltip = $"{cls.Cls.RelativePath}:{cls.Cls.Line}",
                    CollapsibleState = TreeItemCollapsibleState.Expanded,
                    ContextValue = "awaPythonTestClass",
                    IconId = "symbol-class",
                    Command = new Command("awacode.python.goToTest", "Go to Test Class",
                        [new JsonObject { ["filePath"] = cls.Cls.FilePath, ["line"] = cls.Cls.Line }]),
                };

            case PyTestFunctionNode fn:
            {
                var t = fn.Test;
                var badges = new List<string>();
                if (t.IsAsync) badges.Add("async");
                if (t.IsParametrized) badges.Add($"parametrize({string.Join(", ", t.ParametrizeArgs)})");
                badges.Add($"L{t.Line}");
                return new TreeItem(t.Name)
                {
                    Id = fn.Id,
                    Description = string.Join(" · ", badges),
                    Tooltip = $"{t.NodeId}\nFramework: {t.Framework}\nLine: {t.Line}\nStatus: {fn.Outcome}",
                    CollapsibleState = TreeItemCollapsibleState.None,
                    ContextValue = "awaPythonTestFunction",
                    IconId = PickOutcomeIcon(fn.Outcome),
                    Command = new Command("awacode.python.goToTest", "Go to Test", [t.ToJson()]),
                };
            }

            default:
                return new TreeItem(element is PyTestEmptyNode empty ? empty.Message : element.Id)
                {
                    Id = element.Id,
                    CollapsibleState = TreeItemCollapsibleState.None,
                    ContextValue = "awaPythonTestEmpty",
                    IconId = "beaker",
                };
        }
    }

    public override Task<IReadOnlyList<PythonTestTreeNode>> GetRootsAsync(CancellationToken cancellation) =>
        Task.FromResult(GetChildren(null));

    public override Task<IReadOnlyList<PythonTestTreeNode>> GetChildrenAsync(PythonTestTreeNode element, CancellationToken cancellation) =>
        Task.FromResult(GetChildren(element));

    public IReadOnlyList<PythonTestTreeNode> GetChildren(PythonTestTreeNode? element)
    {
        var discovery = testManager.GetDiscovery();

        if (element is null)
        {
            if (discovery.Files.Count == 0)
                return [new PyTestEmptyNode("empty:python-tests", "未发现 Python 测试 (No pytest/unittest tests found)")];
            return [.. discovery.Files.Select(static file => new PyTestFileNode($"pyfile:{file.FilePath}", file))];
        }

        if (element is PyTestFileNode fileNode)
        {
            var nodes = new List<PythonTestTreeNode>();
            foreach (var cls in fileNode.File.Classes)
                nodes.Add(new PyTestClassNode($"pycls:{cls.FilePath}:{cls.Name}", cls));
            foreach (var t in fileNode.File.TopLevelTests)
                nodes.Add(new PyTestFunctionNode($"pytest:{t.NodeId}", t, testManager.GetOutcome(t.NodeId)));
            return nodes;
        }

        if (element is PyTestClassNode clsNode)
            return [.. clsNode.Cls.Tests.Select(t => new PyTestFunctionNode($"pytest:{t.NodeId}", t, testManager.GetOutcome(t.NodeId)))];

        return [];
    }

    public void Dispose() => testManager.DidChangeTests -= OnTestsChanged;

    /// <summary>TS <c>registerPythonTestExplorerView</c>.</summary>
    public static PythonTestExplorerProvider Register(PythonHost host, PythonTestManager testManager)
    {
        var provider = new PythonTestExplorerProvider(testManager);
        host.Context.Subscriptions.Add(provider);
        provider.View = host.RegisterTreeView(ViewId, provider, showCollapseAll: true);
        return provider;
    }
}
