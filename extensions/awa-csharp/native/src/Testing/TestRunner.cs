using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>Last known run state of one test (port of <c>TestCaseRunState</c>).</summary>
public sealed record TestCaseRunState
{
    public string Fqn { get; init; } = "";
    /// <summary>One of <see cref="TestOutcomeState"/>.</summary>
    public string Outcome { get; init; } = TestOutcomeState.NotRun;
    public long DurationMs { get; init; }
    public string? ErrorMessage { get; init; }
    public IReadOnlyList<ParsedStackFrame> StackFrames { get; init; } = [];
    public long LastRunAt { get; init; }
}

public sealed record TrxExecutionResult(
    bool Ok,
    int ExitCode,
    string TargetPath,
    string? FilterFqn,
    ParsedTrxReport? Report,
    string Stdout,
    string Stderr);

public sealed record TrxRunOptions(string TargetPath)
{
    public string? FilterFqn { get; init; }
    public string? Configuration { get; init; }
    public string? Framework { get; init; }
    public bool NoBuild { get; init; }
}

/// <summary>Port of the <c>CSharpTestManager</c> class (testing/testRunner.ts): discovered tests and TRX run states.</summary>
public sealed partial class CSharpTestManager : IDisposable
{
    private readonly CSharpHost? host;
    private readonly Action<string>? log;
    private readonly CSharpWorkspaceModel workspaceModel;
    private readonly Lock stateLock = new();
    private readonly Lock discoveryLock = new();
    private CancellationTokenSource? activeDiscoveryCts;
    private long discoveryGeneration;
    private IReadOnlyList<DiscoveredTestCase> discoveredTests = [];
    // Insertion-ordered like a JS Map.
    private readonly List<string> stateOrder = [];
    private readonly Dictionary<string, TestCaseRunState> runStates = new(StringComparer.Ordinal);
    private long discoveryVersion;
    private long stateVersion;

    public CSharpTestManager(CSharpHost host, CSharpWorkspaceModel workspaceModel)
    {
        this.host = host;
        this.log = host.Log;
        this.workspaceModel = workspaceModel;
    }

    /// <summary>Host-independent constructor for unit tests.</summary>
    internal CSharpTestManager(CSharpWorkspaceModel workspaceModel, Action<string>? log = null)
    {
        this.workspaceModel = workspaceModel;
        this.log = log;
    }

    /// <summary>Raised whenever discovered tests or run states change (<c>onDidChangeTests</c>).</summary>
    public event Action? DidChangeTests;

    /// <summary>Monotonically incremented whenever the discovered test list changes.</summary>
    public long DiscoveryVersion
    {
        get { lock (stateLock) return discoveryVersion; }
    }

    /// <summary>Monotonically incremented whenever any test outcome/run state changes.</summary>
    public long StateVersion
    {
        get { lock (stateLock) return stateVersion; }
    }

    /// <summary>True when at least one test has a recorded run state (allows O(1) aggregate fast-path when false).</summary>
    public bool HasRunStates
    {
        get { lock (stateLock) return runStates.Count > 0; }
    }

    [GeneratedRegex(@"\(.*\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingArgsRegex();

    public IReadOnlyList<DiscoveredTestCase> GetDiscoveredTests()
    {
        lock (stateLock) return discoveredTests;
    }

    public TestCaseRunState? GetTestState(string fqn)
    {
        lock (stateLock) return runStates.GetValueOrDefault(fqn);
    }

    public IReadOnlyList<TestCaseRunState> GetAllStates()
    {
        lock (stateLock)
        {
            var result = new List<TestCaseRunState>(stateOrder.Count);
            foreach (var k in stateOrder)
                result.Add(runStates[k]);
            return result;
        }
    }

    public void SetDiscoveredTests(IReadOnlyList<DiscoveredTestCase> tests)
    {
        var immutable = tests.Count == 0 ? (IReadOnlyList<DiscoveredTestCase>)[] : Array.AsReadOnly(tests.ToArray());
        lock (stateLock)
        {
            discoveredTests = immutable;
            discoveryVersion++;
        }
        Fire();
    }

    public void SetTestState(TestCaseRunState state)
    {
        lock (stateLock)
            StoreLocked(state);
        Fire();
    }

    private void StoreLocked(TestCaseRunState state)
    {
        if (!runStates.ContainsKey(state.Fqn))
            stateOrder.Add(state.Fqn);
        runStates[state.Fqn] = state;
        stateVersion++;
    }

    internal void LogMessage(string message) => log?.Invoke(message);

    private void Fire()
    {
        try { DidChangeTests?.Invoke(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { log?.Invoke($"Test change listener failed: {ex.Message}"); }
    }

    public IReadOnlyList<DiscoveredTestCase> DiscoverWorkspaceTests(
        IReadOnlyList<string>? explicitRoots = null,
        WorkspaceModelSnapshot? existingSnapshot = null,
        CancellationToken cancellation = default)
    {
        long gen;
        lock (discoveryLock)
            gen = ++discoveryGeneration;

        var snap = existingSnapshot ?? (host is not null
            ? CommandJs.ScanWorkspace(host, workspaceModel, explicitRoots, cancellation)
            : workspaceModel.Scan(explicitRoots ?? [], cancellation: cancellation));
        var found = TestDiscovery.DiscoverTestsInWorkspace(workspaceModel, snap, cancellation);
        var immutable = found.Count == 0 ? (IReadOnlyList<DiscoveredTestCase>)[] : Array.AsReadOnly(found.ToArray());

        bool updated = false;
        lock (discoveryLock)
        {
            if (gen >= discoveryGeneration)
            {
                lock (stateLock)
                {
                    discoveredTests = immutable;
                    discoveryVersion++;
                }
                updated = true;
            }
        }
        if (updated)
            Fire();
        return GetDiscoveredTests();
    }

    /// <summary>
    /// Runs workspace test discovery on a background thread, canceling and superseding any earlier in-flight
    /// discovery so rapid refreshes never block the extension thread or overwrite newer results.
    /// </summary>
    public async Task<IReadOnlyList<DiscoveredTestCase>> DiscoverWorkspaceTestsAsync(
        IReadOnlyList<string>? explicitRoots = null,
        WorkspaceModelSnapshot? existingSnapshot = null,
        CancellationToken cancellation = default)
    {
        // Capture host settings/roots on the calling (extension) thread before hopping to the thread pool.
        IReadOnlyList<string>? capturedRoots = null;
        WorkspaceScanOptions? scanOptions = null;
        if (existingSnapshot is null)
        {
            if (host is not null)
            {
                var settings = host.GetSettings();
                capturedRoots = explicitRoots is not null ? explicitRoots.ToArray() : host.GetWorkspaceRoots().ToArray();
                scanOptions = new WorkspaceScanOptions
                {
                    WorkspaceState = host.WorkspaceStore,
                    DefaultSolutionSetting = settings.DefaultSolution,
                    DefaultConfiguration = settings.BuildConfiguration,
                    DefaultTargetFramework = settings.TargetFramework,
                };
            }
            else
            {
                capturedRoots = explicitRoots is not null ? explicitRoots.ToArray() : [];
            }
        }

        CancellationTokenSource linkedCts;
        CancellationTokenSource? previousCts;
        long gen;
        lock (discoveryLock)
        {
            previousCts = activeDiscoveryCts;
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            activeDiscoveryCts = linkedCts;
            gen = ++discoveryGeneration;
        }

        if (previousCts is not null)
        {
            try { previousCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        try
        {
            var token = linkedCts.Token;
            var snap = existingSnapshot ?? await workspaceModel.ScanAsync(capturedRoots!, scanOptions, token).ConfigureAwait(false);
            var found = await Task.Run(() => TestDiscovery.DiscoverTestsInWorkspace(workspaceModel, snap, token), token).ConfigureAwait(false);
            var immutable = found.Count == 0 ? (IReadOnlyList<DiscoveredTestCase>)[] : Array.AsReadOnly(found.ToArray());

            bool updated = false;
            lock (discoveryLock)
            {
                if (gen == discoveryGeneration)
                {
                    lock (stateLock)
                    {
                        discoveredTests = immutable;
                        discoveryVersion++;
                    }
                    updated = true;
                }
            }
            if (updated)
                Fire();
            return GetDiscoveredTests();
        }
        finally
        {
            lock (discoveryLock)
            {
                if (ReferenceEquals(activeDiscoveryCts, linkedCts))
                    activeDiscoveryCts = null;
            }
            linkedCts.Dispose();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (discoveryLock)
        {
            cts = activeDiscoveryCts;
            activeDiscoveryCts = null;
            discoveryGeneration++;
        }
        if (cts is not null)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    public async Task<JsonObject> ReconcileWithDotnetListAsync(string projectOrSlnPath)
    {
        static JsonObject Failed() => new() { ["ok"] = false, ["listedCount"] = 0, ["matchedCount"] = 0, ["extraFromDotnet"] = new JsonArray() };
        if (host is null) return Failed();
        var tooling = ServerDetector.DetectCSharpTooling(host.GetSettings());
        if (tooling.Dotnet.Path is not { } dotnet)
            return Failed();
        var res = await ProcessRunner.RunAsync(dotnet, ["test", projectOrSlnPath, "--no-build", "--list-tests", "--nologo"],
            Path.GetDirectoryName(projectOrSlnPath), TimeSpan.FromSeconds(60));
        if (!res.Ok)
            return Failed();
        var listed = TestDiscovery.ParseDotnetListTestsOutput(res.Stdout);
        var rec = TestDiscovery.ReconcileWithDotnetListTests(GetDiscoveredTests(), listed);
        return new JsonObject
        {
            ["ok"] = true,
            ["listedCount"] = listed.Count,
            ["matchedCount"] = rec.MatchedCount,
            ["extraFromDotnet"] = CommandJs.StringArray(rec.ExtraFromDotnet),
        };
    }

    public async Task<TrxExecutionResult> RunTestsWithTrxAsync(TrxRunOptions options, CancellationToken cancellation = default)
    {
        if (host is null)
            return new TrxExecutionResult(false, 1, options.TargetPath, options.FilterFqn, null, "", "Host unavailable.");
        var settings = host.GetSettings();
        var tooling = ServerDetector.DetectCSharpTooling(settings);
        if (tooling.Dotnet.Path is not { } dotnet)
            return new TrxExecutionResult(false, 1, options.TargetPath, options.FilterFqn, null, "", "dotnet CLI not found.");

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (stateLock)
        {
            foreach (var t in discoveredTests)
            {
                if (string.IsNullOrEmpty(options.FilterFqn) || t.Fqn.Contains(options.FilterFqn, StringComparison.Ordinal))
                    StoreLocked(new TestCaseRunState { Fqn = t.Fqn, Outcome = TestOutcomeState.Running, LastRunAt = now });
            }
        }
        Fire();

        string tempTrxDir = Directory.CreateTempSubdirectory("awa-csharp-trx-").FullName;
        const string trxFileName = "results.trx";
        var args = new List<string>
        {
            "test", options.TargetPath,
            "-c", options.Configuration ?? settings.BuildConfiguration,
            "--nologo",
            "--results-directory", tempTrxDir,
            "--logger", $"trx;LogFileName={trxFileName}",
        };
        if (!string.IsNullOrEmpty(options.Framework)) args.AddRange(["-f", options.Framework]);
        if (options.NoBuild) args.Add("--no-build");
        if (!string.IsNullOrEmpty(options.FilterFqn)) args.AddRange(["--filter", $"FullyQualifiedName~{options.FilterFqn}"]);

        var res = await ProcessRunner.RunAsync(dotnet, args, Path.GetDirectoryName(options.TargetPath), TimeSpan.FromSeconds(180), cancellation: cancellation);
        int exitCode = res.Ok ? 0 : (res.ExitCode > 0 ? res.ExitCode : 1);

        ParsedTrxReport? report = null;
        try
        {
            string candidate = Path.Combine(tempTrxDir, trxFileName);
            string? trxPath = File.Exists(candidate) ? candidate : null;
            if (trxPath is null && Directory.Exists(tempTrxDir))
            {
                trxPath = Directory.EnumerateFiles(tempTrxDir)
                    .Where(static f => f.EndsWith(".trx", StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.Ordinal)
                    .FirstOrDefault();
            }
            if (trxPath is not null)
            {
                report = TrxParser.ParseTrxXml(File.ReadAllText(trxPath));
                IngestTrxReport(report);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Could not read TRX results: {ex.Message}");
        }
        finally
        {
            try { Directory.Delete(tempTrxDir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return new TrxExecutionResult(exitCode == 0, exitCode, options.TargetPath, options.FilterFqn, report, res.Stdout, res.Stderr);
    }

    public void IngestTrxReport(ParsedTrxReport report)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (stateLock)
        {
            foreach (var item in report.Results)
            {
                string baseFqn = TrailingArgsRegex().ReplaceLiteral(item.Fqn, "", 1);
                var existing = runStates.GetValueOrDefault(baseFqn);
                bool sameRun = existing is not null && existing.LastRunAt == now;
                string outcome = sameRun && existing!.Outcome == TestOutcomeState.Failed ? TestOutcomeState.Failed : item.Outcome;
                StoreLocked(new TestCaseRunState
                {
                    Fqn = baseFqn,
                    Outcome = outcome,
                    DurationMs = (sameRun ? existing!.DurationMs : 0) + item.DurationMs,
                    ErrorMessage = item.ErrorMessage ?? existing?.ErrorMessage,
                    StackFrames = item.StackFrames.Count > 0 ? item.StackFrames : existing?.StackFrames ?? [],
                    LastRunAt = now,
                });
            }
        }
        Fire();
    }

    public DiscoveredTestCase? FindTestAtCursor(string source, string filePath, int cursorLineZero)
    {
        var owning = workspaceModel.FindOwningProject(filePath);
        var testsInFile = TestDiscovery.DiscoverTestsInSource(source, filePath, owning?.Name ?? "Workspace", owning?.FilePath ?? "");
        if (testsInFile.Count == 0) return null;
        int oneBased = cursorLineZero + 1;
        var aboveOrAt = testsInFile.Where(t => t.Line <= oneBased).ToList();
        return aboveOrAt.Count > 0 ? aboveOrAt[^1] : testsInFile[0];
    }
}

/// <summary>JSON shapes of the testing records (camelCase, as the TS returned them).</summary>
public static class TestingJson
{
    public static JsonObject ToJson(DiscoveredTestCase t) => new()
    {
        ["id"] = t.Id,
        ["fqn"] = t.Fqn,
        ["projectName"] = t.ProjectName,
        ["projectPath"] = t.ProjectPath,
        ["filePath"] = t.FilePath,
        ["line"] = t.Line,
        ["classLine"] = t.ClassLine,
        ["namespace"] = t.Namespace,
        ["className"] = t.ClassName,
        ["methodName"] = t.MethodName,
        ["framework"] = t.Framework,
        ["isParameterized"] = t.IsParameterized,
        ["dataCaseCount"] = t.DataCaseCount,
        ["attributes"] = CommandJs.StringArray(t.Attributes),
    };

    public static JsonObject ToJson(TestCaseRunState s) => new()
    {
        ["fqn"] = s.Fqn,
        ["outcome"] = s.Outcome,
        ["durationMs"] = s.DurationMs,
        ["errorMessage"] = s.ErrorMessage,
        ["stackFrames"] = CommandJs.Array(s.StackFrames.Select(static f => (JsonNode?)ModelJson.ToJson(f))),
        ["lastRunAt"] = s.LastRunAt,
    };

    public static JsonObject ToJson(TrxExecutionResult r) => new()
    {
        ["ok"] = r.Ok,
        ["exitCode"] = r.ExitCode,
        ["targetPath"] = r.TargetPath,
        ["filterFqn"] = r.FilterFqn,
        ["report"] = r.Report is null ? null : ModelJson.ToJson(r.Report),
        ["stdout"] = r.Stdout,
        ["stderr"] = r.Stderr,
    };
}

/// <summary>Port of <c>registerTestCommands</c> (testing/testRunner.ts).</summary>
public static class TestRunner
{
    private sealed record TargetArg(string? ProjectPath, string? Fqn, string? FilePath, int? Line);

    private static TargetArg ResolveTargetFromArg(CommandArgs rawArgs)
    {
        var obj = CommandJs.ObjectArg(rawArgs);
        return obj is null
            ? new TargetArg(null, null, null, null)
            : new TargetArg(CommandJs.Str(obj, "projectPath"), CommandJs.Str(obj, "fqn"), CommandJs.Str(obj, "filePath"), CommandJs.Int(obj, "line"));
    }

    private static string? DefaultTestTarget(WorkspaceModelSnapshot? snap) =>
        snap?.ActiveSolution?.FilePath ?? snap?.Projects.FirstOrDefault(static p => p.IsTestProject)?.FilePath;

    public static void RegisterTestCommands(
        CSharpHost host,
        CSharpWorkspaceModel workspaceModel,
        CSharpTestManager testManager,
        Func<string, string, JsonObject>? debugBuilder = null)
    {
        var subs = host.Context.Subscriptions;

        WorkspaceModelSnapshot Snapshot() => workspaceModel.GetSnapshot() ?? workspaceModel.Scan(host.GetWorkspaceRoots());

        static IReadOnlyList<string>? Roots(JsonElement? args) =>
            CommandJs.Str(args, "workspaceRoot") is { Length: > 0 } root ? [Path.GetFullPath(root)] : null;

        // 1. Discover tests
        subs.Add(host.Commands.Register("awacode.csharp.test.discover", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var tests = await testManager.DiscoverWorkspaceTestsAsync(Roots(args), cancellation: ct);
            JsonNode? reconciled = null;
            if (CommandJs.Truthy(args, "listTests") && DefaultTestTarget(workspaceModel.GetSnapshot()) is { } target)
                reconciled = await testManager.ReconcileWithDotnetListAsync(target);
            host.Log($"Discovered {tests.Count} C# test method(s).");
            return new JsonObject
            {
                ["ok"] = true,
                ["count"] = tests.Count,
                ["tests"] = CommandJs.Array(tests.Select(static t => (JsonNode?)TestingJson.ToJson(t))),
                ["reconciled"] = reconciled,
            };
        }));

        // 2. Run all tests
        subs.Add(host.Commands.Register("awacode.csharp.test.runAll", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var tests = await testManager.DiscoverWorkspaceTestsAsync(Roots(args), cancellation: ct);
            if (DefaultTestTarget(workspaceModel.GetSnapshot()) is not { } target)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No C# solution or test project found.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-test-target", ["discoveredCount"] = tests.Count };
            }
            if (CommandJs.Truthy(args, "dryRun"))
                return new JsonObject { ["ok"] = true, ["dryRun"] = true, ["targetPath"] = target, ["discoveredCount"] = tests.Count };
            var res = await testManager.RunTestsWithTrxAsync(new TrxRunOptions(target), ct);
            await host.NotifyAsync(res.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                res.Report is { } r
                    ? $"C# Tests: {r.Passed} passed, {r.Failed} failed, {r.Skipped} skipped."
                    : $"C# Tests finished with exit code {res.ExitCode}.");
            return TestingJson.ToJson(res);
        }));

        // 3. Run project / node tests
        subs.Add(host.Commands.Register("awacode.csharp.test.runProject", async (rawArgs, ct) =>
        {
            var arg = ResolveTargetFromArg(rawArgs);
            var snap = Snapshot();
            string? projectPath = arg.ProjectPath;
            if (string.IsNullOrEmpty(projectPath))
            {
                var testProjects = snap.Projects.Where(static p => p.IsTestProject).ToList();
                var list = testProjects.Count > 0 ? testProjects : [.. snap.Projects];
                if (list.Count == 0) return new JsonObject { ["ok"] = false, ["reason"] = "no-test-projects" };
                if (list.Count == 1)
                {
                    projectPath = list[0].FilePath;
                }
                else
                {
                    var items = list.Select(static p => new QuickPickItem(p.Name) { Detail = p.FilePath }).ToList();
                    var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                    {
                        Title = "Run Project Tests (运行项目测试)",
                        PlaceHolder = "Select test project",
                    });
                    int i = CommandJs.IndexOfReference(items, picked);
                    if (i < 0) return CommandJs.Cancelled();
                    projectPath = list[i].FilePath;
                }
            }
            var res = await testManager.RunTestsWithTrxAsync(new TrxRunOptions(projectPath) { FilterFqn = arg.Fqn }, ct);
            return TestingJson.ToJson(res);
        }));

        // 4. Run test at cursor (or a specified FQN from CodeLens / Test Explorer)
        subs.Add(host.Commands.Register("awacode.csharp.test.runAtCursor", async (rawArgs, ct) =>
        {
            var arg = ResolveTargetFromArg(rawArgs);
            bool dryRun = CommandJs.Truthy(CommandJs.ObjectArg(rawArgs), "dryRun");
            string? targetFqn = arg.Fqn;
            string? projectPath = arg.ProjectPath;

            if (string.IsNullOrEmpty(targetFqn))
            {
                var active = await host.GetActiveDocumentAsync(arg.FilePath);
                if (active is null)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, "Open a C# test file to run test at cursor.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-active-document" };
                }
                int line = active.Editor?.Selection.Active.Line ?? 0;
                var found = testManager.FindTestAtCursor(active.Document.GetText(), active.Document.FileName, line);
                if (found is null)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, "No xUnit/NUnit/MSTest test method found in current file.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-test-at-cursor" };
                }
                targetFqn = found.Fqn;
                projectPath = string.IsNullOrEmpty(projectPath) ? found.ProjectPath : projectPath;
            }

            var snap = Snapshot();
            string? resolvedTarget = !string.IsNullOrEmpty(projectPath) ? projectPath : DefaultTestTarget(snap);
            if (string.IsNullOrEmpty(resolvedTarget))
                return new JsonObject { ["ok"] = false, ["reason"] = "no-test-target", ["fqn"] = targetFqn };
            if (dryRun)
                return new JsonObject { ["ok"] = true, ["dryRun"] = true, ["targetPath"] = resolvedTarget, ["filterFqn"] = targetFqn };
            return TestingJson.ToJson(await testManager.RunTestsWithTrxAsync(new TrxRunOptions(resolvedTarget) { FilterFqn = targetFqn }, ct));
        }));

        // 5. Run failed tests
        subs.Add(host.Commands.Register("awacode.csharp.test.runFailed", async (rawArgs, ct) =>
        {
            bool dryRun = CommandJs.Truthy(CommandJs.ObjectArg(rawArgs), "dryRun");
            var failedFqns = testManager.GetAllStates().Where(static s => s.Outcome == TestOutcomeState.Failed).Select(static s => s.Fqn).ToList();
            if (failedFqns.Count == 0)
            {
                await host.NotifyAsync(NotifyLevel.Info, "No failed tests recorded to re-run.");
                return new JsonObject { ["ok"] = true, ["failedCount"] = 0, ["ran"] = false };
            }
            if (DefaultTestTarget(Snapshot()) is not { } target)
                return new JsonObject { ["ok"] = false, ["reason"] = "no-test-target", ["failedFqns"] = CommandJs.StringArray(failedFqns) };
            if (dryRun)
            {
                return new JsonObject
                {
                    ["ok"] = true,
                    ["dryRun"] = true,
                    ["failedCount"] = failedFqns.Count,
                    ["failedFqns"] = CommandJs.StringArray(failedFqns),
                    ["targetPath"] = target,
                };
            }
            var results = new List<TrxExecutionResult>();
            foreach (var fqn in failedFqns)
                results.Add(await testManager.RunTestsWithTrxAsync(new TrxRunOptions(target) { FilterFqn = fqn }, ct));
            return new JsonObject
            {
                ["ok"] = results.All(static r => r.Ok),
                ["failedCount"] = failedFqns.Count,
                ["results"] = CommandJs.Array(results.Select(static r => (JsonNode?)TestingJson.ToJson(r))),
            };
        }));

        // 6. Debug test at cursor (or from CodeLens / Test Explorer)
        subs.Add(host.Commands.Register("awacode.csharp.test.debugAtCursor", async (rawArgs, _) =>
        {
            var arg = ResolveTargetFromArg(rawArgs);
            string? targetFqn = arg.Fqn;
            string? projectPath = arg.ProjectPath;

            if (string.IsNullOrEmpty(targetFqn))
            {
                var active = await host.GetActiveDocumentAsync(arg.FilePath);
                if (active is not null)
                {
                    int line = active.Editor?.Selection.Active.Line ?? 0;
                    if (testManager.FindTestAtCursor(active.Document.GetText(), active.Document.FileName, line) is { } found)
                    {
                        targetFqn = found.Fqn;
                        projectPath = string.IsNullOrEmpty(projectPath) ? found.ProjectPath : projectPath;
                    }
                }
            }

            if (string.IsNullOrEmpty(targetFqn))
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No test method found at cursor to debug.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-test-at-cursor" };
            }

            var snap = Snapshot();
            string resolvedProject = !string.IsNullOrEmpty(projectPath)
                ? projectPath
                : snap.Projects.FirstOrDefault(static p => p.IsTestProject)?.FilePath ?? "";
            JsonObject debugConfig = debugBuilder is not null
                ? debugBuilder(resolvedProject, targetFqn)
                : new JsonObject
                {
                    ["name"] = $"Debug Test: {targetFqn.Split('.')[^1]}",
                    ["type"] = "awa-coreclr",
                    ["request"] = "launch",
                    ["program"] = "dotnet",
                    ["args"] = CommandJs.StringArray(["test", resolvedProject, "--filter", $"FullyQualifiedName~{targetFqn}"]),
                    ["cwd"] = resolvedProject.Length > 0
                        ? Path.GetDirectoryName(resolvedProject)
                        : host.GetWorkspaceRoots().FirstOrDefault() ?? Environment.CurrentDirectory,
                };

            bool started = await host.StartDebuggingAsync((JsonObject)debugConfig.DeepClone());
            host.Log($"Debug test '{targetFqn}': started={(started ? "true" : "false")}");
            return new JsonObject { ["ok"] = true, ["started"] = started, ["fqn"] = targetFqn, ["debugConfig"] = debugConfig };
        }));

        // 7. Go to test source location
        subs.Add(host.Commands.Register("awacode.csharp.test.goToTest", async (rawArgs, _) =>
        {
            var arg = ResolveTargetFromArg(rawArgs);
            if (string.IsNullOrEmpty(arg.FilePath))
                return new JsonObject { ["ok"] = false, ["reason"] = "no-file-path" };
            var opened = await host.OpenAndShowFileAsync(arg.FilePath, arg.Line ?? 1);
            return CommandJs.SpreadOpened(new JsonObject
            {
                ["ok"] = opened.Opened,
                ["filePath"] = arg.FilePath,
                ["line"] = arg.Line ?? 1,
            }, opened);
        }));

        // 8. Jump to a failed test's stack frame
        subs.Add(host.Commands.Register("awacode.csharp.test.openStackFrame", async (rawArgs, _) =>
        {
            var obj = CommandJs.ObjectArg(rawArgs);
            var frameArg = CommandJs.Prop(obj, "stackFrame");
            string? filePath = CommandJs.Str(frameArg, "filePath") ?? CommandJs.Str(obj, "filePath");
            int? line = CommandJs.Int(frameArg, "line") ?? CommandJs.Int(obj, "line");

            if ((string.IsNullOrEmpty(filePath) || line is null or 0) && CommandJs.Str(obj, "fqn") is { Length: > 0 } fqn &&
                testManager.GetTestState(fqn)?.StackFrames is [var top, ..])
            {
                filePath = top.FilePath;
                line = top.Line;
            }

            if (string.IsNullOrEmpty(filePath))
            {
                var failedWithFrames = testManager.GetAllStates()
                    .Where(static s => s.Outcome == TestOutcomeState.Failed && s.StackFrames.Count > 0)
                    .ToList();
                if (failedWithFrames.Count == 0)
                {
                    await host.NotifyAsync(NotifyLevel.Info, "No failed test stack frames available.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-stack-frames" };
                }
                var frames = failedWithFrames.SelectMany(s => s.StackFrames.Select(f => (State: s, Frame: f))).ToList();
                if (frames.Count == 1)
                {
                    filePath = frames[0].Frame.FilePath;
                    line = frames[0].Frame.Line;
                }
                else
                {
                    var items = frames.Select(static x => new QuickPickItem(x.Frame.Method)
                    {
                        Description = $"{x.Frame.FilePath}:{x.Frame.Line}",
                        Detail = x.State.ErrorMessage ?? x.State.Fqn,
                    }).ToList();
                    var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                    {
                        Title = "Jump to Failed Test Stack Frame (跳转到失败堆栈帧)",
                        PlaceHolder = "Select stack frame to open",
                        MatchOnDescription = true,
                    });
                    int i = CommandJs.IndexOfReference(items, picked);
                    if (i < 0) return CommandJs.Cancelled();
                    filePath = frames[i].Frame.FilePath;
                    line = frames[i].Frame.Line;
                }
            }

            int targetLine = Math.Max(1, line ?? 1);
            var opened = await host.OpenAndShowFileAsync(filePath, targetLine);
            string openedVia = opened.Shown ? "vscode.open" : "openTextDocument";
            bool ok = opened.Opened;
            string uri = opened.Uri ?? new Uri(Path.GetFullPath(filePath)).AbsoluteUri;
            host.Log($"Open stack frame: {filePath}:{targetLine} via {openedVia} (ok={(ok ? "true" : "false")})");
            return new JsonObject { ["ok"] = ok, ["filePath"] = filePath, ["line"] = targetLine, ["uri"] = uri, ["openedVia"] = openedVia };
        }));
    }
}
