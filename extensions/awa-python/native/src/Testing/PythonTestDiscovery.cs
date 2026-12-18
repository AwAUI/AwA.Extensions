// Port of src/testing/pythonTestDiscovery.ts: multi-framework Python test discovery (pytest & unittest) + stateful
// PythonTestManager. Discovers `def test_*`, `async def test_*`, `class Test*`, `unittest.TestCase` subclasses and
// `@pytest.mark.parametrize` decorators with exact 1-based line numbers.

using System.Text.RegularExpressions;

namespace AwaPython;

/// <summary><c>unrun</c> | <c>passed</c> | <c>failed</c> | <c>skipped</c>.</summary>
public static class PythonTestOutcome
{
    public const string Unrun = "unrun";
    public const string Passed = "passed";
    public const string Failed = "failed";
    public const string Skipped = "skipped";
}

public sealed record DiscoveredPythonTest
{
    public required string Id { get; init; }
    public required string NodeId { get; init; }
    public required string Name { get; init; }
    public string? ClassName { get; init; }
    public required string FilePath { get; init; }
    public required string RelativePath { get; init; }
    /// <summary>1-based line number of the <c>def</c> / <c>async def</c>.</summary>
    public int Line { get; init; }
    public bool IsAsync { get; init; }
    public bool IsParametrized { get; init; }
    public IReadOnlyList<string> ParametrizeArgs { get; init; } = [];
    /// <summary><c>pytest</c> | <c>unittest</c>.</summary>
    public required string Framework { get; init; }
}

public sealed class DiscoveredPythonTestClass
{
    public required string Name { get; init; }
    public required string FilePath { get; init; }
    public required string RelativePath { get; init; }
    public int Line { get; init; }
    public required string Framework { get; init; }
    public List<DiscoveredPythonTest> Tests { get; } = [];
}

public sealed record DiscoveredPythonTestFile
{
    public required string FilePath { get; init; }
    public required string RelativePath { get; init; }
    public IReadOnlyList<DiscoveredPythonTestClass> Classes { get; init; } = [];
    public IReadOnlyList<DiscoveredPythonTest> TopLevelTests { get; init; } = [];
    public IReadOnlyList<DiscoveredPythonTest> AllTests { get; init; } = [];
}

public sealed record PythonTestDiscoveryResult(IReadOnlyList<DiscoveredPythonTestFile> Files, int TotalTests)
{
    public static PythonTestDiscoveryResult Empty { get; } = new([], 0);
}

public sealed record PythonTestRunSummary
{
    public bool Ok { get; init; }
    public required string Framework { get; init; }
    public required string Command { get; init; }
    public int ExitCode { get; init; }
    public int Passed { get; init; }
    public int Failed { get; init; }
    public int Skipped { get; init; }
    public string Stdout { get; init; } = "";
    public string Stderr { get; init; } = "";
    public IReadOnlyList<string> FailedIds { get; init; } = [];
}

public sealed record PytestOutputSummary(int Passed, int Failed, int Skipped, IReadOnlyList<KeyValuePair<string, string>> NodeOutcomes)
{
    public string? OutcomeOf(string nodeId) => NodeOutcomes.FirstOrDefault(p => p.Key == nodeId).Value;
}

public sealed record UnittestOutputSummary(int Passed, int Failed, int Skipped);

public static partial class PythonTestDiscovery
{
    private static readonly HashSet<string> SkipDirs = new(StringComparer.Ordinal)
    {
        ".git", ".venv", "venv", "env", ".env", "__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache",
        "node_modules", "dist", "build", ".tox",
    };

    [GeneratedRegex(@"^test_.*\.py\z", RegexOptions.IgnoreCase)]
    private static partial Regex TestPrefixFileRegex();

    [GeneratedRegex(@".*_test\.py\z", RegexOptions.IgnoreCase)]
    private static partial Regex TestSuffixFileRegex();

    [GeneratedRegex(@"(?:^|/)tests/.*\.py\z", RegexOptions.IgnoreCase)]
    private static partial Regex TestsDirFileRegex();

    [GeneratedRegex(@"^(\s*)class\s+([A-Za-z_][A-Za-z0-9_]*)(?:\s*\(([^)]*)\))?\s*:")]
    private static partial Regex ClassRegex();

    [GeneratedRegex(@"^(\s*)(async\s+)?def\s+(test_[A-Za-z0-9_]*)\s*\(")]
    private static partial Regex DefRegex();

    [GeneratedRegex(@"^(\s*)@pytest\.mark\.parametrize\s*\((.*)\z")]
    private static partial Regex ParamRegex();

    [GeneratedRegex(@"^[""']([^""']+)[""']")]
    private static partial Regex QuotedArgRegex();

    [GeneratedRegex(@"^\(\s*[""']([^""']+)[""']")]
    private static partial Regex ParenQuotedArgRegex();

    [GeneratedRegex(@"^[\(\[]?\s*[""']([^""']+)[""']")]
    private static partial Regex NextLineQuotedArgRegex();

    [GeneratedRegex(@"\b(?:unittest\.)?TestCase\b")]
    private static partial Regex TestCaseBaseRegex();

    [GeneratedRegex(@"^([^\s]+::[^\s]+?)(?:\[[^\]]*\])?\s+(PASSED|FAILED|ERROR|SKIPPED|XFAIL)\b")]
    private static partial Regex PytestNodeLineRegex();

    [GeneratedRegex(@"=+\s*([^=]+?)\s+in\s+[0-9.]+s\s*=+")]
    private static partial Regex PytestSummaryRegex();

    [GeneratedRegex(@"([0-9]+)\s+passed")]
    private static partial Regex PassedCountRegex();

    [GeneratedRegex(@"([0-9]+)\s+(?:failed|error)")]
    private static partial Regex FailedCountRegex();

    [GeneratedRegex(@"([0-9]+)\s+skipped")]
    private static partial Regex SkippedCountRegex();

    [GeneratedRegex(@"Ran\s+([0-9]+)\s+tests?\s+in\s+[0-9.]+s")]
    private static partial Regex UnittestRanRegex();

    [GeneratedRegex(@"failures=([0-9]+)")]
    private static partial Regex FailuresRegex();

    [GeneratedRegex(@"errors=([0-9]+)")]
    private static partial Regex ErrorsRegex();

    [GeneratedRegex(@"skipped=([0-9]+)")]
    private static partial Regex SkippedRegex();

    public static bool IsPythonTestFileName(string fileName, string relPosix)
    {
        if (!fileName.EndsWith(".py", StringComparison.Ordinal)) return false;
        if (TestPrefixFileRegex().IsMatch(fileName) || TestSuffixFileRegex().IsMatch(fileName)) return true;
        return TestsDirFileRegex().IsMatch(relPosix) && fileName != "__init__.py" && fileName != "conftest.py";
    }

    private static int LeadingWhitespace(string line)
    {
        int i = 0;
        while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
        return i;
    }

    public static DiscoveredPythonTestFile DiscoverPythonTestsInSource(string source, string filePath, string? workspaceRoot = null)
    {
        string absPath = Path.GetFullPath(filePath);
        string relPath = !string.IsNullOrEmpty(workspaceRoot)
            ? Path.GetRelativePath(Path.GetFullPath(workspaceRoot), absPath).Replace('\\', '/')
            : Path.GetFileName(absPath);
        var lines = PythonEnvironmentDetector.SplitLines(source);

        var classes = new List<DiscoveredPythonTestClass>();
        var topLevelTests = new List<DiscoveredPythonTest>();
        var allTests = new List<DiscoveredPythonTest>();

        DiscoveredPythonTestClass? activeClass = null;
        int activeClassIndent = 0;
        var pendingParametrize = new List<string>();
        int pendingDecoratorIndent = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            string rawLine = lines[i];
            string trimmed = rawLine.Trim();
            int lineNum = i + 1;

            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            int indent = LeadingWhitespace(rawLine);

            // Close active class when dedenting back to or below its indent level
            if (activeClass is not null && indent <= activeClassIndent)
                activeClass = null;

            // Reset stale pending decorators if we encounter non-decorator non-def code
            if (pendingParametrize.Count > 0 && !trimmed.StartsWith('@') && !DefRegex().IsMatch(rawLine) && indent <= pendingDecoratorIndent)
            {
                pendingParametrize.Clear();
                pendingDecoratorIndent = -1;
            }

            var mParam = ParamRegex().Match(rawLine);
            if (mParam.Success)
            {
                string argText = mParam.Groups[2].Value.Trim();
                // Check first quoted argument on same or next line
                var argMatch = QuotedArgRegex().Match(argText);
                if (!argMatch.Success) argMatch = ParenQuotedArgRegex().Match(argText);
                if (!argMatch.Success && i + 1 < lines.Length)
                    argMatch = NextLineQuotedArgRegex().Match(lines[i + 1].Trim());
                pendingParametrize.Add(argMatch.Success ? argMatch.Groups[1].Value : "parametrized");
                pendingDecoratorIndent = indent;
                continue;
            }

            if (trimmed.StartsWith('@'))
            {
                // Preserve pendingParametrize across stacked decorators
                continue;
            }

            var mClass = ClassRegex().Match(rawLine);
            if (mClass.Success)
            {
                string clsName = mClass.Groups[2].Value;
                string bases = mClass.Groups[3].Success ? mClass.Groups[3].Value : "";
                bool isUnittest = TestCaseBaseRegex().IsMatch(bases);
                bool isPytestClass = clsName.StartsWith("Test", StringComparison.Ordinal);
                if (isUnittest || isPytestClass)
                {
                    var clsInfo = new DiscoveredPythonTestClass
                    {
                        Name = clsName,
                        FilePath = absPath,
                        RelativePath = relPath,
                        Line = lineNum,
                        Framework = isUnittest ? "unittest" : "pytest",
                    };
                    classes.Add(clsInfo);
                    activeClass = clsInfo;
                    activeClassIndent = indent;
                }
                else
                {
                    activeClass = null;
                }
                pendingParametrize.Clear();
                pendingDecoratorIndent = -1;
                continue;
            }

            var mDef = DefRegex().Match(rawLine);
            if (mDef.Success)
            {
                bool isAsync = mDef.Groups[2].Success;
                string fnName = mDef.Groups[3].Value;
                var inClass = activeClass is not null && indent > activeClassIndent ? activeClass : null;
                string framework = inClass?.Framework ?? "pytest";
                string nodeId = inClass is not null ? $"{relPath}::{inClass.Name}::{fnName}" : $"{relPath}::{fnName}";

                var testObj = new DiscoveredPythonTest
                {
                    Id = nodeId,
                    NodeId = nodeId,
                    Name = fnName,
                    ClassName = inClass?.Name,
                    FilePath = absPath,
                    RelativePath = relPath,
                    Line = lineNum,
                    IsAsync = isAsync,
                    IsParametrized = pendingParametrize.Count > 0,
                    ParametrizeArgs = [.. pendingParametrize],
                    Framework = framework,
                };

                allTests.Add(testObj);
                if (inClass is not null) inClass.Tests.Add(testObj);
                else topLevelTests.Add(testObj);
                pendingParametrize.Clear();
                pendingDecoratorIndent = -1;
            }
        }

        return new DiscoveredPythonTestFile
        {
            FilePath = absPath,
            RelativePath = relPath,
            Classes = classes,
            TopLevelTests = topLevelTests,
            AllTests = allTests,
        };
    }

    private static void CollectPythonTestFiles(string root, string dir, int depth, int maxDepth, List<string> output, CancellationToken cancellation)
    {
        if (depth > maxDepth) return;
        cancellation.ThrowIfCancellationRequested();
        string[] names;
        try
        {
            names = Directory.GetFileSystemEntries(dir).Select(static p => Path.GetFileName(p)).ToArray();
            Array.Sort(names, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var name in names)
        {
            if (SkipDirs.Contains(name)) continue;
            string full = Path.Join(dir, name);
            try
            {
                if (Directory.Exists(full))
                {
                    if (!name.StartsWith('.'))
                        CollectPythonTestFiles(root, full, depth + 1, maxDepth, output, cancellation);
                }
                else if (File.Exists(full))
                {
                    string rel = Path.GetRelativePath(root, full).Replace('\\', '/');
                    if (IsPythonTestFileName(name, rel))
                        output.Add(full);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable entries.
            }
        }
    }

    public static PythonTestDiscoveryResult DiscoverPythonTestsInWorkspace(IReadOnlyList<string> roots, int maxDepth = 5, CancellationToken cancellation = default)
    {
        var files = new List<DiscoveredPythonTestFile>();
        int totalTests = 0;

        foreach (var root in roots)
        {
            string absRoot = Path.GetFullPath(root);
            if (!Path.Exists(absRoot)) continue;
            var candidates = new List<string>();
            CollectPythonTestFiles(absRoot, absRoot, 0, maxDepth, candidates, cancellation);
            foreach (var f in candidates)
            {
                if (FileSystem.TryReadText(f) is not { } text) continue;
                var parsed = DiscoverPythonTestsInSource(text, f, absRoot);
                if (parsed.AllTests.Count > 0)
                {
                    files.Add(parsed);
                    totalTests += parsed.AllTests.Count;
                }
            }
        }

        return new PythonTestDiscoveryResult(files, totalTests);
    }

    public static DiscoveredPythonTest? FindPythonTestAtLine(DiscoveredPythonTestFile testFile, int oneBasedLine)
    {
        DiscoveredPythonTest? best = null;
        foreach (var t in testFile.AllTests)
        {
            if (t.Line <= oneBasedLine) best = t;
            else break;
        }
        return best ?? testFile.AllTests.FirstOrDefault();
    }

    public static PytestOutputSummary ParsePytestOutput(string output)
    {
        var nodeOutcomes = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        int passed = 0, failed = 0, skipped = 0;

        foreach (var line in PythonEnvironmentDetector.SplitLines(output))
        {
            var mNode = PytestNodeLineRegex().Match(line);
            if (!mNode.Success) continue;
            string id = mNode.Groups[1].Value;
            string status = mNode.Groups[2].Value;
            nodeOutcomes[id] = status switch
            {
                "PASSED" => PythonTestOutcome.Passed,
                "FAILED" or "ERROR" => PythonTestOutcome.Failed,
                _ => PythonTestOutcome.Skipped,
            };
        }

        var summaryMatch = PytestSummaryRegex().Match(output);
        if (summaryMatch.Success)
        {
            string body = summaryMatch.Groups[1].Value;
            var pM = PassedCountRegex().Match(body);
            var fM = FailedCountRegex().Match(body);
            var sM = SkippedCountRegex().Match(body);
            if (pM.Success) passed = int.Parse(pM.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture);
            if (fM.Success) failed = int.Parse(fM.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture);
            if (sM.Success) skipped = int.Parse(sM.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            foreach (var st in nodeOutcomes.Values)
            {
                if (st == PythonTestOutcome.Passed) passed++;
                else if (st == PythonTestOutcome.Failed) failed++;
                else if (st == PythonTestOutcome.Skipped) skipped++;
            }
        }

        return new PytestOutputSummary(passed, failed, skipped, [.. nodeOutcomes]);
    }

    private static int ToInt(Match m) =>
        m.Success && int.TryParse(m.Groups[1].ValueSpan, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int v) ? v : 0;

    public static UnittestOutputSummary ParseUnittestOutput(string output)
    {
        int total = ToInt(UnittestRanRegex().Match(output));
        int failed = ToInt(FailuresRegex().Match(output)) + ToInt(ErrorsRegex().Match(output));
        int skipped = ToInt(SkippedRegex().Match(output));
        int passed = Math.Max(0, total - failed - skipped);
        return new UnittestOutputSummary(passed, failed, skipped);
    }
}

/// <summary>Discovery cache, per-test outcomes and the pytest / unittest runner (port of <c>PythonTestManager</c>).</summary>
public sealed class PythonTestManager
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMilliseconds(60_000);

    private readonly IPythonRuntime runtime;
    private readonly PythonWorkspaceModel workspaceModel;
    private readonly OrderedDictionary<string, string> outcomes = new(StringComparer.Ordinal);
    private PythonTestDiscoveryResult lastDiscovery = PythonTestDiscoveryResult.Empty;

    public PythonTestManager(IPythonRuntime runtime, PythonWorkspaceModel workspaceModel)
    {
        this.runtime = runtime;
        this.workspaceModel = workspaceModel;
    }

    /// <summary><c>onDidChangeTests</c>.</summary>
    public event Action? DidChangeTests;

    public PythonTestDiscoveryResult GetDiscovery() => lastDiscovery;

    public string GetOutcome(string nodeId) => outcomes.TryGetValue(nodeId, out var o) ? o : PythonTestOutcome.Unrun;

    public void SetOutcome(string nodeId, string outcome)
    {
        outcomes[nodeId] = outcome;
        Fire();
    }

    public IReadOnlyList<string> GetFailedNodeIds() =>
        [.. outcomes.Where(static p => p.Value == PythonTestOutcome.Failed).Select(static p => p.Key)];

    public PythonTestDiscoveryResult DiscoverWorkspaceTests(CancellationToken cancellation = default)
    {
        lastDiscovery = PythonTestDiscovery.DiscoverPythonTestsInWorkspace(runtime.GetWorkspaceRoots(), cancellation: cancellation);
        Fire();
        return lastDiscovery;
    }

    public async Task<PythonTestRunSummary> RunTestsAsync(IReadOnlyList<string>? nodeIds = null, string? framework = null, CancellationToken cancellation = default)
    {
        var settings = runtime.GetSettings();
        var snap = workspaceModel.GetSnapshot() ?? await workspaceModel.ScanAsync(runtime.GetWorkspaceRoots(), new WorkspaceScanOptions
        {
            WorkspaceState = runtime.WorkspaceStore,
            DefaultInterpreterPath = settings.DefaultInterpreterPath,
        }, cancellation).ConfigureAwait(true);

        string pythonExe = snap.ActiveInterpreter?.Path ?? settings.DefaultInterpreterPath;
        string fallbackRoot = snap.Roots.FirstOrDefault() ?? Directory.GetCurrentDirectory();
        string cwd = settings.TestingCwd.Length > 0 ? FileSystem.ResolveAgainst(fallbackRoot, settings.TestingCwd) : fallbackRoot;
        string fw = framework ?? (settings.UnittestEnabled && !settings.PytestEnabled ? "unittest" : "pytest");

        List<string> args = fw == "pytest"
            ? ["-m", "pytest", "-v", .. settings.PytestArgs, .. nodeIds ?? []]
            : ["-m", "unittest", "discover", "-v"];

        string? exe = ProcessRunner.ResolveExecutable(pythonExe);
        ProcessResult proc = exe is null
            ? new ProcessResult(false, -1, "", "", false, $"Python interpreter '{pythonExe}' was not found (only absolute paths or PATH commands are run).")
            : await ProcessRunner.RunAsync(exe, args, cwd, RunTimeout, cancellation: cancellation).ConfigureAwait(true);

        // spawnSync semantics: a missing exit status (start failure, timeout) reports 1.
        int exitCode = proc.FailedToStart || proc.TimedOut ? 1 : proc.ExitCode;
        bool ok = !proc.FailedToStart && !proc.TimedOut && exitCode == 0;
        string stdout = proc.Stdout;
        string stderr = proc.FailedToStart ? proc.StartError! : proc.Stderr;
        string combined = $"{stdout}\n{stderr}";

        int passed, failed, skipped;
        var failedIds = new List<string>();
        if (fw == "pytest")
        {
            var parsed = PythonTestDiscovery.ParsePytestOutput(combined);
            (passed, failed, skipped) = (parsed.Passed, parsed.Failed, parsed.Skipped);
            foreach (var (id, status) in parsed.NodeOutcomes)
            {
                outcomes[id] = status;
                if (status == PythonTestOutcome.Failed) failedIds.Add(id);
            }
        }
        else
        {
            var parsed = PythonTestDiscovery.ParseUnittestOutput(combined);
            (passed, failed, skipped) = (parsed.Passed, parsed.Failed, parsed.Skipped);
            // Mark discovered tests when unittest ran cleanly
            if (ok && passed > 0)
            {
                foreach (var f in lastDiscovery.Files)
                {
                    foreach (var t in f.AllTests)
                        outcomes[t.NodeId] = PythonTestOutcome.Passed;
                }
            }
        }

        Fire();

        return new PythonTestRunSummary
        {
            Ok = ok,
            Framework = fw,
            Command = string.Join(' ', [pythonExe, .. args]),
            ExitCode = exitCode,
            Passed = passed,
            Failed = failed,
            Skipped = skipped,
            Stdout = stdout,
            Stderr = stderr,
            FailedIds = failedIds,
        };
    }

    private void Fire()
    {
        try { DidChangeTests?.Invoke(); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
    }
}
