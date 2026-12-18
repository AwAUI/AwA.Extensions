using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaPython;

/// <summary>
/// Provides "▶ Run Test" and "🐞 Debug Test" CodeLenses above discovered Python test functions (<c>def test_*</c>,
/// <c>async def test_*</c>) and test classes (<c>class Test*</c>, <c>unittest.TestCase</c>).
/// </summary>
public sealed class PythonTestCodeLensProvider : IDisposable
{
    public const int DefaultRefreshDebounceMs = 75;
    public const string RunTestItemCommand = "awacode.python.runTestItem";
    public const string DebugTestItemCommand = "awacode.python.debugTestItem";

    private readonly IPythonRuntime runtime;
    private readonly PythonTestManager testManager;
    private readonly TimeSpan refreshDebounce;
    private readonly Lock refreshLock = new();
    private readonly Action onTestsChangedHandler;
    private Timer? refreshTimer;
    private bool disposed;

    public PythonTestCodeLensProvider(IPythonRuntime runtime, PythonTestManager testManager, TimeSpan? refreshDebounce = null)
    {
        this.runtime = runtime;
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
                refreshTimer = new Timer(static state => ((PythonTestCodeLensProvider)state!).OnDebounceTimerFired(),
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
        if (!Volatile.Read(ref disposed))
            Registration?.Refresh();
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
        if (!string.Equals(languageId, "python", StringComparison.Ordinal))
            return [];

        string? workspaceRoot = runtime.GetWorkspaceRoots().FirstOrDefault();
        var discovered = PythonTestDiscovery.DiscoverPythonTestsInSource(text, fileName, workspaceRoot);
        if (discovered.Classes.Count == 0 && discovered.AllTests.Count == 0)
            return [];

        var lenses = new List<CodeLens>((discovered.Classes.Count + discovered.AllTests.Count) * 2);

        foreach (var cls in discovered.Classes)
        {
            int lineZero = Math.Max(0, cls.Line - 1);
            var range = new TextRange(lineZero, 0, lineZero, 0);
            string classNodeId = $"{cls.RelativePath}::{cls.Name}";
            lenses.Add(Lens(range, "▶ Run Test", RunTestItemCommand, classNodeId, cls.Framework, cls.FilePath, cls.RelativePath, cls.Name, null, cls.Line));
            lenses.Add(Lens(range, "🐞 Debug Test", DebugTestItemCommand, classNodeId, cls.Framework, cls.FilePath, cls.RelativePath, cls.Name, null, cls.Line));
        }

        foreach (var t in discovered.AllTests)
        {
            int lineZero = Math.Max(0, t.Line - 1);
            var range = new TextRange(lineZero, 0, lineZero, 0);
            string runTitle = testManager.GetOutcome(t.NodeId) switch
            {
                PythonTestOutcome.Passed => "✓ Run Test",
                PythonTestOutcome.Failed => "✗ Run Test",
                PythonTestOutcome.Skipped => "⊘ Run Test",
                _ => "▶ Run Test",
            };
            lenses.Add(Lens(range, runTitle, RunTestItemCommand, t.NodeId, t.Framework, t.FilePath, t.RelativePath, t.ClassName, t.Name, t.Line));
            lenses.Add(Lens(range, "🐞 Debug Test", DebugTestItemCommand, t.NodeId, t.Framework, t.FilePath, t.RelativePath, t.ClassName, t.Name, t.Line));
        }

        return lenses;
    }

    private static CodeLens Lens(
        TextRange range,
        string title,
        string command,
        string nodeId,
        string framework,
        string filePath,
        string relativePath,
        string? className,
        string? testName,
        int line)
    {
        var payload = new JsonObject
        {
            ["nodeId"] = nodeId,
            ["framework"] = framework,
            ["filePath"] = filePath,
            ["relativePath"] = relativePath,
            ["line"] = line,
        };
        if (!string.IsNullOrEmpty(className))
            payload["className"] = className;
        if (!string.IsNullOrEmpty(testName))
            payload["testName"] = testName;
        return new CodeLens(range, new Command(command, title, [payload]));
    }

    public static (PythonTestCodeLensProvider Provider, bool Registered) Register(PythonHost host, PythonTestManager testManager)
    {
        var provider = new PythonTestCodeLensProvider(host, testManager);
        host.Context.Subscriptions.Add(provider);
        provider.Registration = host.RegisterCodeLensProvider([DocumentFilter.ForLanguage("python")], provider.ProvideCodeLensesAsync);
        return (provider, provider.Registration is not null);
    }
}
