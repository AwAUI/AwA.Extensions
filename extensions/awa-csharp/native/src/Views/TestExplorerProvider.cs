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
/// Uses a version-keyed indexed hierarchy cache and bottom-up outcome aggregates for O(1) tree lookups,
/// sensible default collapse thresholds for large suites, and debounced view refreshes.
/// </summary>
public sealed class TestExplorerProvider : TreeDataProvider<TestTreeNode>, IDisposable
{
    public const string ViewId = "awacode.csharp.testExplorer";
    public const int AutoExpandMaxTests = 50;
    public const int DefaultRefreshDebounceMs = 75;

    private readonly CSharpTestManager testManager;
    private readonly TimeSpan refreshDebounce;
    private readonly Lock cacheLock = new();
    private readonly Lock refreshLock = new();
    private readonly Action onTestsChangedHandler;
    private Timer? refreshTimer;
    private bool disposed;

    private long cachedDiscoveryVersion = -1;
    private StructureIndex? cachedStructure;
    private long cachedAggregateDiscoveryVersion = -1;
    private long cachedAggregateStateVersion = -1;
    private AggregateCache? cachedAggregates;

    public TestExplorerProvider(CSharpTestManager testManager, TimeSpan? refreshDebounce = null)
    {
        this.testManager = testManager;
        this.refreshDebounce = refreshDebounce ?? TimeSpan.FromMilliseconds(DefaultRefreshDebounceMs);
        onTestsChangedHandler = ScheduleRefresh;
        testManager.DidChangeTests += onTestsChangedHandler;
    }

    public TreeView<TestTreeNode>? View { get; internal set; }

    /// <summary>Test hook invoked whenever a debounced view refresh is dispatched.</summary>
    internal event Action? RefreshDispatched;

    /// <summary>Number of times the indexed hierarchy was rebuilt (diagnostics / tests).</summary>
    internal int IndexBuildCount { get; private set; }

    public void Refresh()
    {
        testManager.DiscoverWorkspaceTests();
        FlushPendingRefresh();
    }

    public async Task RefreshAsync(CancellationToken cancellation = default)
    {
        await testManager.DiscoverWorkspaceTestsAsync(cancellation: cancellation).ConfigureAwait(false);
        FlushPendingRefresh();
    }

    internal void FlushPendingRefresh()
    {
        bool hadPending;
        lock (refreshLock)
        {
            if (disposed) return;
            hadPending = refreshTimer is not null;
            refreshTimer?.Dispose();
            refreshTimer = null;
        }
        if (hadPending || View is not null)
            DispatchRefresh();
    }

    private void ScheduleRefresh()
    {
        if (refreshDebounce <= TimeSpan.Zero)
        {
            DispatchRefresh();
            return;
        }

        lock (refreshLock)
        {
            if (disposed) return;
            if (refreshTimer is null)
            {
                refreshTimer = new Timer(static state => ((TestExplorerProvider)state!).OnDebounceTimerFired(),
                    this, refreshDebounce, Timeout.InfiniteTimeSpan);
            }
            else
            {
                refreshTimer.Change(refreshDebounce, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void OnDebounceTimerFired()
    {
        lock (refreshLock)
        {
            if (disposed) return;
            refreshTimer?.Dispose();
            refreshTimer = null;
        }
        try
        {
            DispatchRefresh();
        }
        catch (Exception ex)
        {
            // Timer thread: anything escaping here (e.g. AwA.Code just closed the connection) would end the process.
            testManager.LogMessage($"Test explorer refresh failed: {ex.Message}");
        }
    }

    private void DispatchRefresh()
    {
        if (Volatile.Read(ref disposed)) return;
        View?.Refresh();
        RefreshDispatched?.Invoke();
    }

    public void Dispose()
    {
        lock (refreshLock)
        {
            if (disposed) return;
            disposed = true;
            refreshTimer?.Dispose();
            refreshTimer = null;
        }
        testManager.DidChangeTests -= onTestsChangedHandler;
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

        return CreateAggregate(passed, failed, skipped, running, notRun, durationMs);
    }

    private static TestOutcomeAggregate CreateAggregate(int passed, int failed, int skipped, int running, int notRun, long durationMs)
    {
        var summary = TestOutcomeState.NotRun;
        if (running > 0) summary = TestOutcomeState.Running;
        else if (failed > 0) summary = TestOutcomeState.Failed;
        else if (passed > 0 && notRun == 0) summary = TestOutcomeState.Passed;
        else if (skipped > 0 && passed == 0) summary = TestOutcomeState.Skipped;

        return new TestOutcomeAggregate(passed, failed, skipped, running, notRun, durationMs, summary);
    }

    private static TestOutcomeAggregate NotRunAggregate(int count) =>
        new(0, 0, 0, 0, count, 0, TestOutcomeState.NotRun);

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

    private (StructureIndex Structure, AggregateCache? Aggregates) GetCachedIndex()
    {
        long discVer = testManager.DiscoveryVersion;
        long stateVer = testManager.StateVersion;
        bool hasStates = testManager.HasRunStates;

        lock (cacheLock)
        {
            if (cachedStructure is null || cachedDiscoveryVersion != discVer)
            {
                cachedStructure = BuildStructureIndex(testManager.GetDiscoveredTests());
                cachedDiscoveryVersion = discVer;
                cachedAggregates = null;
                cachedAggregateDiscoveryVersion = -1;
                cachedAggregateStateVersion = -1;
                IndexBuildCount++;
            }

            if (!hasStates)
                return (cachedStructure, null);

            if (cachedAggregates is null || cachedAggregateDiscoveryVersion != discVer || cachedAggregateStateVersion != stateVer)
            {
                cachedAggregates = BuildAggregateCache(cachedStructure, testManager);
                cachedAggregateDiscoveryVersion = discVer;
                cachedAggregateStateVersion = stateVer;
            }

            return (cachedStructure, cachedAggregates);
        }
    }

    private static StructureIndex BuildStructureIndex(IReadOnlyList<DiscoveredTestCase> allTests)
    {
        if (allTests.Count == 0)
            return StructureIndex.Empty;

        var projectBuilders = new List<ProjectBuilder>();
        var projectsByKey = new Dictionary<string, ProjectBuilder>(StringComparer.Ordinal);

        foreach (var t in allTests)
        {
            string projKey = $"{t.ProjectName}||{t.ProjectPath}";
            if (!projectsByKey.TryGetValue(projKey, out var proj))
            {
                proj = new ProjectBuilder(projKey, t.ProjectName, t.ProjectPath);
                projectsByKey[projKey] = proj;
                projectBuilders.Add(proj);
            }
            proj.TotalTests++;

            if (!proj.NamespacesByName.TryGetValue(t.Namespace, out var ns))
            {
                ns = new NamespaceBuilder(t.Namespace);
                proj.NamespacesByName[t.Namespace] = ns;
            }
            ns.TotalTests++;

            if (!ns.ClassesByName.TryGetValue(t.ClassName, out var cls))
            {
                string classFqn = !string.IsNullOrEmpty(t.Namespace) && t.Namespace != "(global)"
                    ? $"{t.Namespace}.{t.ClassName}"
                    : t.ClassName;
                cls = new ClassBuilder(t.ClassName, classFqn, t.FilePath, t.ClassLine);
                ns.ClassesByName[t.ClassName] = cls;
            }
            cls.Methods.Add(t);
        }

        var projects = new IndexedProject[projectBuilders.Count];
        var projectByKeyMap = new Dictionary<string, IndexedProject>(projectBuilders.Count, StringComparer.Ordinal);
        var projectByNameMap = new Dictionary<string, IndexedProject>(projectBuilders.Count, StringComparer.Ordinal);
        int nsCursor = 0;
        int clsCursor = 0;

        for (int pIdx = 0; pIdx < projectBuilders.Count; pIdx++)
        {
            var pb = projectBuilders[pIdx];
            var sortedNsNames = pb.NamespacesByName.Keys.ToList();
            sortedNsNames.Sort(SolutionNodeCompat.LocaleComparer);

            var namespaces = new IndexedNamespace[sortedNsNames.Count];
            var nsMap = new Dictionary<string, IndexedNamespace>(sortedNsNames.Count, StringComparer.Ordinal);

            for (int n = 0; n < sortedNsNames.Count; n++)
            {
                var nb = pb.NamespacesByName[sortedNsNames[n]];
                var sortedClsNames = nb.ClassesByName.Keys.ToList();
                sortedClsNames.Sort(SolutionNodeCompat.LocaleComparer);

                var classes = new IndexedClass[sortedClsNames.Count];
                var clsMap = new Dictionary<string, IndexedClass>(sortedClsNames.Count, StringComparer.Ordinal);

                for (int c = 0; c < sortedClsNames.Count; c++)
                {
                    var cb = nb.ClassesByName[sortedClsNames[c]];
                    cb.Methods.Sort(static (a, b) => a.Line.CompareTo(b.Line));
                    var indexedClass = new IndexedClass(clsCursor++, cb.ClassName, cb.ClassFqn, cb.FilePath, cb.ClassLine, cb.Methods);
                    classes[c] = indexedClass;
                    clsMap[cb.ClassName] = indexedClass;
                }

                var indexedNs = new IndexedNamespace(nsCursor++, nb.Namespace, nb.TotalTests, classes, clsMap);
                namespaces[n] = indexedNs;
                nsMap[nb.Namespace] = indexedNs;
            }

            var indexedProj = new IndexedProject(pIdx, pb.Key, pb.ProjectName, pb.ProjectPath, pb.TotalTests, namespaces, nsMap);
            projects[pIdx] = indexedProj;
            projectByKeyMap[pb.Key] = indexedProj;
            projectByNameMap.TryAdd(pb.ProjectName, indexedProj);
        }

        return new StructureIndex(allTests.Count, projects, projectByKeyMap, projectByNameMap, nsCursor, clsCursor);
    }

    private static AggregateCache BuildAggregateCache(StructureIndex index, CSharpTestManager testManager)
    {
        var projAggs = new TestOutcomeAggregate[index.Projects.Length];
        var nsAggs = new TestOutcomeAggregate[index.NamespaceCount];
        var clsAggs = new TestOutcomeAggregate[index.ClassCount];

        foreach (var proj in index.Projects)
        {
            int pPassed = 0, pFailed = 0, pSkipped = 0, pRunning = 0, pNotRun = 0;
            long pDuration = 0;

            foreach (var ns in proj.Namespaces)
            {
                int nPassed = 0, nFailed = 0, nSkipped = 0, nRunning = 0, nNotRun = 0;
                long nDuration = 0;

                foreach (var cls in ns.Classes)
                {
                    int cPassed = 0, cFailed = 0, cSkipped = 0, cRunning = 0, cNotRun = 0;
                    long cDuration = 0;

                    foreach (var m in cls.Methods)
                    {
                        var st = testManager.GetTestState(m.Fqn);
                        if (st is null || st.Outcome == TestOutcomeState.NotRun) cNotRun++;
                        else if (st.Outcome == TestOutcomeState.Running) cRunning++;
                        else if (st.Outcome == TestOutcomeState.Failed) cFailed++;
                        else if (st.Outcome == TestOutcomeState.Passed) cPassed++;
                        else cSkipped++;
                        cDuration += st?.DurationMs ?? 0;
                    }

                    clsAggs[cls.AggregateIndex] = CreateAggregate(cPassed, cFailed, cSkipped, cRunning, cNotRun, cDuration);
                    nPassed += cPassed;
                    nFailed += cFailed;
                    nSkipped += cSkipped;
                    nRunning += cRunning;
                    nNotRun += cNotRun;
                    nDuration += cDuration;
                }

                nsAggs[ns.AggregateIndex] = CreateAggregate(nPassed, nFailed, nSkipped, nRunning, nNotRun, nDuration);
                pPassed += nPassed;
                pFailed += nFailed;
                pSkipped += nSkipped;
                pRunning += nRunning;
                pNotRun += nNotRun;
                pDuration += nDuration;
            }

            projAggs[proj.AggregateIndex] = CreateAggregate(pPassed, pFailed, pSkipped, pRunning, pNotRun, pDuration);
        }

        return new AggregateCache(projAggs, nsAggs, clsAggs);
    }

    private static IndexedProject? FindProject(StructureIndex index, TestTreeNode element)
    {
        if (element.ProjectName is null) return null;
        if (element.ProjectPath is not null &&
            index.ProjectsByKey.TryGetValue($"{element.ProjectName}||{element.ProjectPath}", out var byKey))
        {
            return byKey;
        }
        return index.ProjectsByName.GetValueOrDefault(element.ProjectName);
    }

    public IReadOnlyList<TestTreeNode> GetChildren(TestTreeNode? element)
    {
        if (element is { Kind: TestTreeNodeKind.Method, Fqn: not null })
        {
            var frames = testManager.GetTestState(element.Fqn)?.StackFrames ?? [];
            if (frames.Count == 0) return [];
            var frameNodes = new TestTreeNode[frames.Count];
            for (int idx = 0; idx < frames.Count; idx++)
            {
                var frame = frames[idx];
                frameNodes[idx] = new TestTreeNode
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
                };
            }
            return frameNodes;
        }

        var (index, aggregates) = GetCachedIndex();

        if (element is null)
        {
            if (index.TotalTests == 0)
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

            var projectCollapsible = index.Projects.Length == 1 && index.TotalTests <= AutoExpandMaxTests
                ? TreeItemCollapsibleState.Expanded
                : TreeItemCollapsibleState.Collapsed;

            var projNodes = new TestTreeNode[index.Projects.Length];
            for (int i = 0; i < index.Projects.Length; i++)
            {
                var proj = index.Projects[i];
                var agg = aggregates is not null ? aggregates.Projects[proj.AggregateIndex] : NotRunAggregate(proj.TotalTests);
                projNodes[i] = new TestTreeNode
                {
                    Id = $"testproj:{proj.Key}",
                    Kind = TestTreeNodeKind.Project,
                    Label = proj.ProjectName,
                    Description = FormatSummaryBadge(agg, proj.TotalTests),
                    Tooltip = string.IsNullOrEmpty(proj.ProjectPath) ? proj.ProjectName : proj.ProjectPath,
                    Collapsible = projectCollapsible,
                    ContextValue = "csharpTestProjectNode",
                    IconId = IconForOutcome(agg.SummaryOutcome),
                    ProjectName = proj.ProjectName,
                    ProjectPath = proj.ProjectPath,
                };
            }
            return projNodes;
        }

        switch (element.Kind)
        {
            case TestTreeNodeKind.Project:
            {
                if (FindProject(index, element) is not { } proj)
                    return [];

                var nsCollapsible = proj.Namespaces.Length == 1 && proj.TotalTests <= AutoExpandMaxTests
                    ? TreeItemCollapsibleState.Expanded
                    : TreeItemCollapsibleState.Collapsed;

                var nsNodes = new TestTreeNode[proj.Namespaces.Length];
                for (int i = 0; i < proj.Namespaces.Length; i++)
                {
                    var ns = proj.Namespaces[i];
                    var agg = aggregates is not null ? aggregates.Namespaces[ns.AggregateIndex] : NotRunAggregate(ns.TotalTests);
                    nsNodes[i] = new TestTreeNode
                    {
                        Id = $"testns:{proj.ProjectName}:{ns.Namespace}",
                        Kind = TestTreeNodeKind.Namespace,
                        Label = ns.Namespace,
                        Description = FormatSummaryBadge(agg, ns.TotalTests),
                        Collapsible = nsCollapsible,
                        ContextValue = "csharpTestNamespaceNode",
                        IconId = agg.SummaryOutcome == TestOutcomeState.NotRun ? "symbol-namespace" : IconForOutcome(agg.SummaryOutcome),
                        ProjectName = proj.ProjectName,
                        ProjectPath = proj.ProjectPath,
                        Namespace = ns.Namespace,
                        Fqn = ns.Namespace == "(global)" ? null : ns.Namespace,
                    };
                }
                return nsNodes;
            }

            case TestTreeNodeKind.Namespace:
            {
                if (element.Namespace is null || FindProject(index, element) is not { } proj ||
                    !proj.NamespacesByName.TryGetValue(element.Namespace, out var ns))
                {
                    return [];
                }

                var clsNodes = new TestTreeNode[ns.Classes.Length];
                for (int i = 0; i < ns.Classes.Length; i++)
                {
                    var cls = ns.Classes[i];
                    var agg = aggregates is not null ? aggregates.Classes[cls.AggregateIndex] : NotRunAggregate(cls.Methods.Count);
                    clsNodes[i] = new TestTreeNode
                    {
                        Id = $"testcls:{proj.ProjectName}:{cls.ClassFqn}",
                        Kind = TestTreeNodeKind.Class,
                        Label = cls.ClassName,
                        Description = FormatSummaryBadge(agg, cls.Methods.Count),
                        Tooltip = $"{cls.FilePath}:{cls.ClassLine}",
                        Collapsible = TreeItemCollapsibleState.Collapsed,
                        ContextValue = "csharpTestClassNode",
                        IconId = agg.SummaryOutcome == TestOutcomeState.NotRun ? "symbol-class" : IconForOutcome(agg.SummaryOutcome),
                        ProjectName = proj.ProjectName,
                        ProjectPath = proj.ProjectPath,
                        Namespace = ns.Namespace,
                        ClassName = cls.ClassName,
                        Fqn = cls.ClassFqn,
                        FilePath = cls.FilePath,
                        Line = cls.ClassLine,
                    };
                }
                return clsNodes;
            }

            case TestTreeNodeKind.Class:
            {
                if (element.Namespace is null || element.ClassName is null ||
                    FindProject(index, element) is not { } proj ||
                    !proj.NamespacesByName.TryGetValue(element.Namespace, out var ns) ||
                    !ns.ClassesByName.TryGetValue(element.ClassName, out var cls))
                {
                    return [];
                }

                var methodNodes = new TestTreeNode[cls.Methods.Count];
                for (int i = 0; i < cls.Methods.Count; i++)
                    methodNodes[i] = MethodNode(cls.Methods[i]);
                return methodNodes;
            }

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
        host.Context.Subscriptions.Add(provider);
        provider.View = host.RegisterTreeView(ViewId, provider, showCollapseAll: true);
        return (provider, provider.View is not null);
    }

    private sealed class ProjectBuilder(string key, string projectName, string projectPath)
    {
        public string Key { get; } = key;
        public string ProjectName { get; } = projectName;
        public string ProjectPath { get; } = projectPath;
        public int TotalTests { get; set; }
        public Dictionary<string, NamespaceBuilder> NamespacesByName { get; } = new(StringComparer.Ordinal);
    }

    private sealed class NamespaceBuilder(string ns)
    {
        public string Namespace { get; } = ns;
        public int TotalTests { get; set; }
        public Dictionary<string, ClassBuilder> ClassesByName { get; } = new(StringComparer.Ordinal);
    }

    private sealed class ClassBuilder(string className, string classFqn, string filePath, int classLine)
    {
        public string ClassName { get; } = className;
        public string ClassFqn { get; } = classFqn;
        public string FilePath { get; } = filePath;
        public int ClassLine { get; } = classLine;
        public List<DiscoveredTestCase> Methods { get; } = [];
    }

    private sealed class IndexedClass(
        int aggregateIndex,
        string className,
        string classFqn,
        string filePath,
        int classLine,
        List<DiscoveredTestCase> methods)
    {
        public int AggregateIndex { get; } = aggregateIndex;
        public string ClassName { get; } = className;
        public string ClassFqn { get; } = classFqn;
        public string FilePath { get; } = filePath;
        public int ClassLine { get; } = classLine;
        public List<DiscoveredTestCase> Methods { get; } = methods;
    }

    private sealed class IndexedNamespace(
        int aggregateIndex,
        string ns,
        int totalTests,
        IndexedClass[] classes,
        Dictionary<string, IndexedClass> classesByName)
    {
        public int AggregateIndex { get; } = aggregateIndex;
        public string Namespace { get; } = ns;
        public int TotalTests { get; } = totalTests;
        public IndexedClass[] Classes { get; } = classes;
        public Dictionary<string, IndexedClass> ClassesByName { get; } = classesByName;
    }

    private sealed class IndexedProject(
        int aggregateIndex,
        string key,
        string projectName,
        string projectPath,
        int totalTests,
        IndexedNamespace[] namespaces,
        Dictionary<string, IndexedNamespace> namespacesByName)
    {
        public int AggregateIndex { get; } = aggregateIndex;
        public string Key { get; } = key;
        public string ProjectName { get; } = projectName;
        public string ProjectPath { get; } = projectPath;
        public int TotalTests { get; } = totalTests;
        public IndexedNamespace[] Namespaces { get; } = namespaces;
        public Dictionary<string, IndexedNamespace> NamespacesByName { get; } = namespacesByName;
    }

    private sealed class StructureIndex(
        int totalTests,
        IndexedProject[] projects,
        Dictionary<string, IndexedProject> projectsByKey,
        Dictionary<string, IndexedProject> projectsByName,
        int namespaceCount,
        int classCount)
    {
        public static readonly StructureIndex Empty = new(
            0,
            [],
            new Dictionary<string, IndexedProject>(StringComparer.Ordinal),
            new Dictionary<string, IndexedProject>(StringComparer.Ordinal),
            0,
            0);

        public int TotalTests { get; } = totalTests;
        public IndexedProject[] Projects { get; } = projects;
        public Dictionary<string, IndexedProject> ProjectsByKey { get; } = projectsByKey;
        public Dictionary<string, IndexedProject> ProjectsByName { get; } = projectsByName;
        public int NamespaceCount { get; } = namespaceCount;
        public int ClassCount { get; } = classCount;
    }

    private sealed class AggregateCache(
        TestOutcomeAggregate[] projects,
        TestOutcomeAggregate[] namespaces,
        TestOutcomeAggregate[] classes)
    {
        public TestOutcomeAggregate[] Projects { get; } = projects;
        public TestOutcomeAggregate[] Namespaces { get; } = namespaces;
        public TestOutcomeAggregate[] Classes { get; } = classes;
    }
}
