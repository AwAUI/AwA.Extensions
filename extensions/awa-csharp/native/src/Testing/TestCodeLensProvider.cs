using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>
/// Port of testing/testCodeLensProvider.ts: "▶ 运行测试" and "🐞 调试测试" CodeLenses above every discovered
/// xUnit, NUnit and MSTest test class and test method.
/// </summary>
public sealed class CSharpTestCodeLensProvider : IDisposable
{
    public const int DefaultRefreshDebounceMs = 75;

    private readonly CSharpHost host;
    private readonly CSharpWorkspaceModel workspaceModel;
    private readonly CSharpTestManager testManager;
    private readonly TimeSpan refreshDebounce;
    private readonly Lock refreshLock = new();
    private readonly Action onTestsChangedHandler;
    private Timer? refreshTimer;
    private bool disposed;

    public CSharpTestCodeLensProvider(CSharpHost host, CSharpWorkspaceModel workspaceModel, CSharpTestManager testManager, TimeSpan? refreshDebounce = null)
    {
        this.host = host;
        this.workspaceModel = workspaceModel;
        this.testManager = testManager;
        this.refreshDebounce = refreshDebounce ?? TimeSpan.FromMilliseconds(DefaultRefreshDebounceMs);
        onTestsChangedHandler = ScheduleRefresh;
        testManager.DidChangeTests += onTestsChangedHandler;
    }

    public ProviderRegistration? Registration { get; internal set; }

    private void ScheduleRefresh()
    {
        if (refreshDebounce <= TimeSpan.Zero)
        {
            if (!Volatile.Read(ref disposed))
                Registration?.Refresh();
            return;
        }

        lock (refreshLock)
        {
            if (disposed) return;
            if (refreshTimer is null)
            {
                refreshTimer = new Timer(static state => ((CSharpTestCodeLensProvider)state!).OnDebounceTimerFired(),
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
            if (!Volatile.Read(ref disposed))
                Registration?.Refresh();
        }
        catch (Exception ex)
        {
            // Timer thread: anything escaping here (e.g. AwA.Code just closed the connection) would end the process.
            host.Log($"Test CodeLens refresh failed: {ex.Message}");
        }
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

    public Task<IReadOnlyList<CodeLens>> ProvideCodeLensesAsync(TextDocument document, CancellationToken cancellation) =>
        Task.FromResult(ProvideCodeLenses(document.LanguageId, document.FileName, document.GetText()));

    public IReadOnlyList<CodeLens> ProvideCodeLenses(string languageId, string fileName, string text)
    {
        if (languageId != "csharp") return [];
        if (!host.GetSettings().EnableTestCodeLens) return [];

        var owning = workspaceModel.FindOwningProject(fileName);
        var discovered = TestDiscovery.DiscoverTestsInSource(text, fileName, owning?.Name ?? "Workspace", owning?.FilePath ?? "");
        if (discovered.Count == 0) return [];

        var lenses = new List<CodeLens>();
        var seenClasses = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in discovered)
        {
            var classKey = $"{t.Namespace}.{t.ClassName}@{t.ClassLine}";
            if (seenClasses.Add(classKey))
            {
                var clsLineZero = Math.Max(0, t.ClassLine - 1);
                var clsRange = new TextRange(clsLineZero, 0, clsLineZero, 0);
                var classFqn = !string.IsNullOrEmpty(t.Namespace) && t.Namespace != "(global)"
                    ? $"{t.Namespace}.{t.ClassName}"
                    : t.ClassName;
                lenses.Add(Lens(clsRange, "▶ 运行测试", "awacode.csharp.test.runAtCursor", classFqn, t));
                lenses.Add(Lens(clsRange, "🐞 调试测试", "awacode.csharp.test.debugAtCursor", classFqn, t));
            }

            var lineZero = Math.Max(0, t.Line - 1);
            var range = new TextRange(lineZero, 0, lineZero, 0);
            var state = testManager.GetTestState(t.Fqn);
            var runTitle = state?.Outcome switch
            {
                TestOutcomeState.Passed => $"✓ 运行测试 ({state.DurationMs}ms)",
                TestOutcomeState.Failed => $"✗ 运行测试 ({state.DurationMs}ms)",
                TestOutcomeState.Running => "⟳ 运行中...",
                _ => "▶ 运行测试",
            };
            lenses.Add(Lens(range, runTitle, "awacode.csharp.test.runAtCursor", t.Fqn, t));
            lenses.Add(Lens(range, "🐞 调试测试", "awacode.csharp.test.debugAtCursor", t.Fqn, t));
        }
        return lenses;
    }

    private static CodeLens Lens(TextRange range, string title, string command, string fqn, DiscoveredTestCase t) =>
        new(range, new Command(command, title,
        [
            new JsonObject { ["fqn"] = fqn, ["projectPath"] = t.ProjectPath, ["filePath"] = t.FilePath },
        ]));

    public static (CSharpTestCodeLensProvider Provider, bool Registered) RegisterTestCodeLens(
        CSharpHost host, CSharpWorkspaceModel workspaceModel, CSharpTestManager testManager)
    {
        var provider = new CSharpTestCodeLensProvider(host, workspaceModel, testManager);
        host.Context.Subscriptions.Add(provider);
        provider.Registration = host.RegisterCodeLensProvider([new DocumentFilter("csharp")], provider.ProvideCodeLensesAsync);
        return (provider, provider.Registration is not null);
    }
}
