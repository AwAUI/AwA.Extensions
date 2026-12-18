using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

public enum TestTreeNodeKind
{
    Project,
    Namespace,
    Class,
    Method,
    StackFrame,
    Info,
}

public sealed record TestTreeNode
{
    public required string Id { get; init; }
    public required TestTreeNodeKind Kind { get; init; }
    public required string Label { get; init; }
    public string? Description { get; init; }
    public string? Tooltip { get; init; }
    public TreeItemCollapsibleState Collapsible { get; init; }
    public required string ContextValue { get; init; }
    public required string IconId { get; init; }
    public string? ProjectName { get; init; }
    public string? ProjectPath { get; init; }
    public string? Namespace { get; init; }
    public string? ClassName { get; init; }
    public string? Fqn { get; init; }
    public string? FilePath { get; init; }
    public int? Line { get; init; }
    public DiscoveredTestCase? TestCase { get; init; }
    public ParsedStackFrame? StackFrame { get; init; }
}

public sealed record TestOutcomeAggregate(int Passed, int Failed, int Skipped, int Running, int NotRun, long DurationMs, string SummaryOutcome);

/// <summary>
/// Port of views/testExplorerProvider.ts ("C# 测试资源管理器"): Test Project → Namespace → Test Class → Test Method
/// (→ stack frames on failure) with live TRX outcome icons and aggregated durations.
/// </summary>
public sealed class TestExplorerProvider : TreeDataProvider<TestTreeNode>
{
    public const string ViewId = "awacode.csharp.testExplorer";

    private readonly CSharpTestManager testManager;

    public TestExplorerProvider(CSharpTestManager testManager)
    {
        this.testManager = testManager;
        testManager.DidChangeTests += () => View?.Refresh();
    }

    public TreeView<TestTreeNode>? View { get; internal set; }

    public void Refresh()
    {
        testManager.DiscoverWorkspaceTests();
        View?.Refresh();
    }

    public static TestOutcomeAggregate AggregateOutcomes(IEnumerable<DiscoveredTestCase> tests, CSharpTestManager testManager)
    {
        int passed = 0, failed = 0, skipped = 0, running = 0, notRun = 0;
        long durationMs = 0;
        foreach (var t in tests)
        {
            var st = testManager.GetTestState(t.Fqn);
            if (st is null || st.Outcome == TestOutcomeState.NotRun) notRun++;
            else if (st.Outcome == TestOutcomeState.Running) running++;
            else if (st.Outcome == TestOutcomeState.Failed) failed++;
            else if (st.Outcome == TestOutcomeState.Passed) passed++;
            else skipped++;
            durationMs += st?.DurationMs ?? 0;
        }

        var summary = TestOutcomeState.NotRun;
        if (running > 0) summary = TestOutcomeState.Running;
        else if (failed > 0) summary = TestOutcomeState.Failed;
        else if (passed > 0 && notRun == 0) summary = TestOutcomeState.Passed;
        else if (skipped > 0 && passed == 0) summary = TestOutcomeState.Skipped;

        return new TestOutcomeAggregate(passed, failed, skipped, running, notRun, durationMs, summary);
    }

    public static string IconForOutcome(string outcome) => outcome switch
    {
        TestOutcomeState.Passed => "pass",
        TestOutcomeState.Failed => "error",
        TestOutcomeState.Skipped => "circle-slash",
        TestOutcomeState.Running => "loading~spin",
        _ => "beaker",
    };

    public static string FormatSummaryBadge(TestOutcomeAggregate agg, int total)
    {
        var parts = new List<string>();
        if (agg.Running > 0) parts.Add($"⟳{agg.Running}");
        if (agg.Passed > 0) parts.Add($"✓{agg.Passed}");
        if (agg.Failed > 0) parts.Add($"✗{agg.Failed}");
        if (agg.Skipped > 0) parts.Add($"⊘{agg.Skipped}");
        if (parts.Count == 0) return $"{total} test(s)";
        var dur = agg.DurationMs > 0 ? $" • {agg.DurationMs}ms" : "";
        return $"{string.Join(' ', parts)} / {total}{dur}";
    }

    public override Task<IReadOnlyList<TestTreeNode>> GetRootsAsync(CancellationToken cancellation) =>
        Task.FromResult(GetChildren(null));

    public override Task<IReadOnlyList<TestTreeNode>> GetChildrenAsync(TestTreeNode element, CancellationToken cancellation) =>
        Task.FromResult(GetChildren(element));

    public override TreeItem GetTreeItem(TestTreeNode element)
    {
        Command? command = null;
        if (!string.IsNullOrEmpty(element.FilePath) && element.Kind == TestTreeNodeKind.StackFrame)
        {
            command = new Command("awacode.csharp.test.openStackFrame", "Open Stack Frame",
            [
                new JsonObject { ["filePath"] = element.FilePath, ["line"] = element.Line ?? 1, ["fqn"] = element.Fqn },
            ]);
        }
        else if (!string.IsNullOrEmpty(element.FilePath) && element.Kind is TestTreeNodeKind.Method or TestTreeNodeKind.Class)
        {
            command = new Command("awacode.csharp.test.goToTest", "Go to Test",
            [
                new JsonObject { ["filePath"] = element.FilePath, ["line"] = element.Line ?? 1 },
            ]);
        }

        return new TreeItem(element.Label)
        {
            Id = element.Id,
            Description = element.Description,
            Tooltip = element.Tooltip ?? element.Label,
            CollapsibleState = element.Collapsible,
            ContextValue = element.ContextValue,
            IconId = element.IconId,
            Command = command,
        };
    }

    public IReadOnlyList<TestTreeNode> GetChildren(TestTreeNode? element)
    {
        var allTests = testManager.GetDiscoveredTests();

        if (element is null)
        {
            if (allTests.Count == 0)
            {
                return
                [
                    new TestTreeNode
                    {
                        Id = "tests:empty",
                        Kind = TestTreeNodeKind.Info,
                        Label = "未发现 C# 测试 (xUnit / NUnit / MSTest)",
                        Description = "点击刷新扫描测试项目",
                        Collapsible = TreeItemCollapsibleState.None,
                        ContextValue = "csharpTestInfo",
                        IconId = "info",
                    },
                ];
            }

            // GroupBy keeps first-occurrence order, like the JS Map.
            return allTests
                .GroupBy(static t => $"{t.ProjectName}||{t.ProjectPath}", StringComparer.Ordinal)
                .Select(g =>
                {
                    var tests = g.ToList();
                    var first = tests[0];
                    var agg = AggregateOutcomes(tests, testManager);
                    return new TestTreeNode
                    {
                        Id = $"testproj:{g.Key}",
                        Kind = TestTreeNodeKind.Project,
                        Label = first.ProjectName,
                        Description = FormatSummaryBadge(agg, tests.Count),
                        Tooltip = string.IsNullOrEmpty(first.ProjectPath) ? first.ProjectName : first.ProjectPath,
                        Collapsible = TreeItemCollapsibleState.Expanded,
                        ContextValue = "csharpTestProjectNode",
                        IconId = IconForOutcome(agg.SummaryOutcome),
                        ProjectName = first.ProjectName,
                        ProjectPath = first.ProjectPath,
                    };
                })
                .ToList();
        }

        switch (element.Kind)
        {
            case TestTreeNodeKind.Project:
                return allTests
                    .Where(t => t.ProjectName == element.ProjectName && t.ProjectPath == element.ProjectPath)
                    .GroupBy(static t => t.Namespace, StringComparer.Ordinal)
                    .OrderBy(static g => g.Key, SolutionNodeCompat.LocaleComparer)
                    .Select(g =>
                    {
                        var tests = g.ToList();
                        var agg = AggregateOutcomes(tests, testManager);
                        return new TestTreeNode
                        {
                            Id = $"testns:{element.ProjectName}:{g.Key}",
                            Kind = TestTreeNodeKind.Namespace,
                            Label = g.Key,
                            Description = FormatSummaryBadge(agg, tests.Count),
                            Collapsible = TreeItemCollapsibleState.Expanded,
                            ContextValue = "csharpTestNamespaceNode",
                            IconId = agg.SummaryOutcome == TestOutcomeState.NotRun ? "symbol-namespace" : IconForOutcome(agg.SummaryOutcome),
                            ProjectName = element.ProjectName,
                            ProjectPath = element.ProjectPath,
                            Namespace = g.Key,
                            Fqn = g.Key == "(global)" ? null : g.Key,
                        };
                    })
                    .ToList();

            case TestTreeNodeKind.Namespace:
                return allTests
                    .Where(t => t.ProjectName == element.ProjectName && t.Namespace == element.Namespace)
                    .GroupBy(static t => t.ClassName, StringComparer.Ordinal)
                    .OrderBy(static g => g.Key, SolutionNodeCompat.LocaleComparer)
                    .Select(g =>
                    {
                        var tests = g.ToList();
                        var first = tests[0];
                        var agg = AggregateOutcomes(tests, testManager);
                        var classFqn = !string.IsNullOrEmpty(element.Namespace) && element.Namespace != "(global)"
                            ? $"{element.Namespace}.{g.Key}"
                            : g.Key;
                        return new TestTreeNode
                        {
                            Id = $"testcls:{element.ProjectName}:{classFqn}",
                            Kind = TestTreeNodeKind.Class,
                            Label = g.Key,
                            Description = FormatSummaryBadge(agg, tests.Count),
                            Tooltip = $"{first.FilePath}:{first.ClassLine}",
                            Collapsible = TreeItemCollapsibleState.Expanded,
                            ContextValue = "csharpTestClassNode",
                            IconId = agg.SummaryOutcome == TestOutcomeState.NotRun ? "symbol-class" : IconForOutcome(agg.SummaryOutcome),
                            ProjectName = element.ProjectName,
                            ProjectPath = element.ProjectPath,
                            Namespace = element.Namespace,
                            ClassName = g.Key,
                            Fqn = classFqn,
                            FilePath = first.FilePath,
                            Line = first.ClassLine,
                        };
                    })
                    .ToList();

            case TestTreeNodeKind.Class:
                return allTests
                    .Where(t => t.ProjectName == element.ProjectName && t.Namespace == element.Namespace && t.ClassName == element.ClassName)
                    .OrderBy(static t => t.Line)
                    .Select(MethodNode)
                    .ToList();

            case TestTreeNodeKind.Method when element.Fqn is not null:
                var frames = testManager.GetTestState(element.Fqn)?.StackFrames ?? [];
                return frames.Select((frame, idx) => new TestTreeNode
                {
                    Id = $"stackframe:{element.Fqn}:{idx}",
                    Kind = TestTreeNodeKind.StackFrame,
                    Label = $"at {frame.Method}",
                    Description = $"{Path.GetFileName(frame.FilePath.Replace('\\', '/'))}:{frame.Line}",
                    Tooltip = $"{frame.FilePath}:{frame.Line}\n{frame.Raw}",
                    Collapsible = TreeItemCollapsibleState.None,
                    ContextValue = "csharpTestStackFrameNode",
                    IconId = "debug-stackframe",
                    Fqn = element.Fqn,
                    FilePath = frame.FilePath,
                    Line = frame.Line,
                    StackFrame = frame,
                }).ToList();

            default:
                return [];
        }
    }

    private TestTreeNode MethodNode(DiscoveredTestCase t)
    {
        var st = testManager.GetTestState(t.Fqn);
        var outcome = st?.Outcome ?? TestOutcomeState.NotRun;
        var descParts = new List<string> { t.Framework };
        if (t.IsParameterized) descParts.Add(t.DataCaseCount > 0 ? $"{t.DataCaseCount} cases" : "theory");
        if (st is not null && st.DurationMs > 0) descParts.Add($"{st.DurationMs}ms");
        if (!string.IsNullOrEmpty(st?.ErrorMessage)) descParts.Add($"— {st.ErrorMessage[..Math.Min(60, st.ErrorMessage.Length)]}");

        var tooltipLines = new List<string>
        {
            $"{t.Fqn} ({t.Framework})",
            $"{t.FilePath}:{t.Line}",
            $"Outcome: {outcome}",
        };
        if (!string.IsNullOrEmpty(st?.ErrorMessage)) tooltipLines.Add($"Error: {st.ErrorMessage}");
        if (st is { StackFrames.Count: > 0 }) tooltipLines.Add($"At: {st.StackFrames[0].FilePath}:{st.StackFrames[0].Line}");

        var hasStackFrames = outcome == TestOutcomeState.Failed && st is { StackFrames.Count: > 0 };
        return new TestTreeNode
        {
            Id = $"testmethod:{t.Id}",
            Kind = TestTreeNodeKind.Method,
            Label = t.MethodName,
            Description = string.Join(" • ", descParts),
            Tooltip = string.Join('\n', tooltipLines),
            Collapsible = hasStackFrames ? TreeItemCollapsibleState.Collapsed : TreeItemCollapsibleState.None,
            ContextValue = hasStackFrames ? "csharpTestFailedMethodNode" : "csharpTestMethodNode",
            IconId = outcome == TestOutcomeState.NotRun ? "circle-outline" : IconForOutcome(outcome),
            ProjectName = t.ProjectName,
            ProjectPath = t.ProjectPath,
            Namespace = t.Namespace,
            ClassName = t.ClassName,
            Fqn = t.Fqn,
            FilePath = t.FilePath,
            Line = t.Line,
            TestCase = t,
        };
    }

    public static (TestExplorerProvider Provider, bool Registered) RegisterTestExplorerView(CSharpHost host, CSharpTestManager testManager)
    {
        var provider = new TestExplorerProvider(testManager);
        provider.View = host.RegisterTreeView(ViewId, provider, showCollapseAll: true);
        return (provider, provider.View is not null);
    }
}
