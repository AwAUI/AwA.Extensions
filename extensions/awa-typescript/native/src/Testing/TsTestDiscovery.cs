// Vitest / Jest / Node test runner detector and pure test discovery parser supporting nested describe/suite +
// it/test (with .only/.skip/.todo/.each/.concurrent) and exact line numbers. Port of src/testing/tsTestDiscovery.ts.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AwaTypeScript;

/// <summary>A discovered test; <c>Line</c> is 1-based. <c>Kind</c>: <c>it</c> | <c>test</c>; <c>Modifier</c>: <c>none</c> | <c>only</c> | <c>skip</c> | <c>todo</c> | <c>each</c> | <c>concurrent</c>.</summary>
public sealed record DiscoveredTsTest(
    string Id,
    string Name,
    string FullName,
    IReadOnlyList<string> SuitePath,
    string Kind,
    string Modifier,
    string FilePath,
    string RelativePath,
    int Line)
{
    public JsonObject ToJson() => new()
    {
        ["id"] = Id,
        ["name"] = Name,
        ["fullName"] = FullName,
        ["suitePath"] = JsJson.StringArray(SuitePath),
        ["kind"] = Kind,
        ["modifier"] = Modifier,
        ["filePath"] = FilePath,
        ["relativePath"] = RelativePath,
        ["line"] = Line,
    };
}

public sealed record DiscoveredTsSuite(string Name, int Line, int Depth)
{
    public JsonObject ToJson() => new() { ["name"] = Name, ["line"] = Line, ["depth"] = Depth };
}

public sealed record DiscoveredTsTestFile(
    string FilePath,
    string RelativePath,
    string Runner,
    IReadOnlyList<DiscoveredTsSuite> Suites,
    IReadOnlyList<DiscoveredTsTest> Tests)
{
    public JsonObject ToJson() => new()
    {
        ["filePath"] = FilePath,
        ["relativePath"] = RelativePath,
        ["runner"] = Runner,
        ["suites"] = new JsonArray([.. Suites.Select(static s => (JsonNode)s.ToJson())]),
        ["tests"] = new JsonArray([.. Tests.Select(static t => (JsonNode)t.ToJson())]),
    };
}

public sealed record TsTestDiscoveryResult(string Runner, IReadOnlyList<DiscoveredTsTestFile> Files, int TotalTests)
{
    public JsonObject ToJson() => new()
    {
        ["runner"] = Runner,
        ["files"] = new JsonArray([.. Files.Select(static f => (JsonNode)f.ToJson())]),
        ["totalTests"] = TotalTests,
    };
}

public sealed record TestRunOptions
{
    public string? FilePath { get; init; }
    public string? TestName { get; init; }
    public string? WorkspaceRoot { get; init; }
    /// <summary>Executable for the <c>node</c> runner (the TS used <c>process.execPath</c>); detected on PATH by default.</summary>
    public string? NodeExecutable { get; init; }
}

public static partial class TsTestDiscovery
{
    [GeneratedRegex(@"\.(?:test|spec)\.(?:[cm]?[jt]s|[jt]sx)\z", RegexOptions.IgnoreCase)]
    private static partial Regex TestFileRe();

    /// <summary>True when <paramref name="fileName"/> matches <c>*.test.*</c> or <c>*.spec.*</c> for TS/JS.</summary>
    public static bool IsTestFileName(string fileName) =>
        !string.IsNullOrEmpty(fileName) && TestFileRe().IsMatch(Path.GetFileName(fileName));

    private static readonly HashSet<string> SkipDirs = new(StringComparer.Ordinal)
    {
        "node_modules", ".git", "dist", "build", "out", ".next", "coverage", "artifacts",
    };

    private static readonly string[] VitestConfigs = ["vitest.config.ts", "vitest.config.mts", "vitest.config.js", "vitest.config.mjs"];
    private static readonly string[] JestConfigs = ["jest.config.ts", "jest.config.js", "jest.config.cjs", "jest.config.mjs", "jest.config.json"];

    [GeneratedRegex(@"\bvitest\b")]
    private static partial Regex VitestWordRe();

    [GeneratedRegex(@"\bjest\b")]
    private static partial Regex JestWordRe();

    /// <summary>Returns <c>vitest</c> | <c>jest</c> | <c>node</c>.</summary>
    public static string DetectTestRunner(TsWorkspaceSnapshot? workspace, string setting = "auto")
    {
        if (setting != "auto")
            return setting;

        foreach (string root in workspace?.Roots ?? [])
        {
            if (VitestConfigs.Any(cfg => NodePath.Exists(Path.Join(root, cfg)))) return "vitest";
            if (JestConfigs.Any(cfg => NodePath.Exists(Path.Join(root, cfg)))) return "jest";
        }

        foreach (var pkg in workspace?.Packages ?? [])
        {
            string testScript = pkg.Scripts["test"] ?? "";
            if (!string.IsNullOrEmpty(pkg.DevDependencies["vitest"]) || !string.IsNullOrEmpty(pkg.Dependencies["vitest"]) || VitestWordRe().IsMatch(testScript))
                return "vitest";
            if (!string.IsNullOrEmpty(pkg.DevDependencies["jest"]) || !string.IsNullOrEmpty(pkg.Dependencies["jest"]) || JestWordRe().IsMatch(testScript))
                return "jest";
        }

        return "node";
    }

    [GeneratedRegex(@"^\s*(?:describe|suite)(?:\.(only|skip|concurrent|todo|each))?\s*(?:\([^)]*\))?\s*\(\s*(['""`])((?:\\[^\n\r\u2028\u2029]|(?!\2)[^\n\r\u2028\u2029])*)\2")]
    private static partial Regex DescribeRe();

    [GeneratedRegex(@"^\s*(it|test)(?:\.(only|skip|concurrent|todo|each))?\s*(?:\([^)]*\))?\s*\(\s*(['""`])((?:\\[^\n\r\u2028\u2029]|(?!\3)[^\n\r\u2028\u2029])*)\3")]
    private static partial Regex TestRe();

    [GeneratedRegex(@"//[^\n\r\u2028\u2029]*\z")]
    private static partial Regex TrailingCommentRe();

    [GeneratedRegex(@"^\s*\}+")]
    private static partial Regex LeadingClosesRe();

    [GeneratedRegex(@"'(?:\\[^\n\r\u2028\u2029]|[^'\\])*'")]
    private static partial Regex SingleQuotedRe();

    [GeneratedRegex(@"""(?:\\[^\n\r\u2028\u2029]|[^""\\])*""")]
    private static partial Regex DoubleQuotedRe();

    [GeneratedRegex(@"`(?:\\[^\n\r\u2028\u2029]|[^`\\])*`")]
    private static partial Regex TemplateRe();

    private sealed record SuiteFrame(string Name, int EnterDepth);

    public static DiscoveredTsTestFile DiscoverTestsInTsSource(string source, string filePath, string? workspaceRoot = null, string runner = "vitest")
    {
        string absPath = NodePath.Resolve(filePath);
        string relPath = !string.IsNullOrEmpty(workspaceRoot) ? NodePath.Relative(NodePath.Resolve(workspaceRoot), absPath) : absPath;
        string[] lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        var suites = new List<DiscoveredTsSuite>();
        var tests = new List<DiscoveredTsTest>();

        // Track active describe/suite stack by brace depth
        var suiteStack = new List<SuiteFrame>();
        int braceDepth = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string rawLine = lines[i];
            string stripped = TrailingCommentRe().Replace(rawLine, "", 1);
            int lineNum = i + 1;

            // Pop suites whose closing brace returned depth to or below enterDepth
            var leading = LeadingClosesRe().Match(stripped);
            int leadingCloses = leading.Success ? leading.Value.Count(static c => c == '}') : 0;
            int effectiveDepthBefore = Math.Max(0, braceDepth - leadingCloses);
            while (suiteStack.Count > 0 && suiteStack[^1].EnterDepth >= effectiveDepthBefore && leadingCloses > 0)
                suiteStack.RemoveAt(suiteStack.Count - 1);

            var mDesc = DescribeRe().Match(stripped);
            if (mDesc.Success)
            {
                string suiteName = mDesc.Groups[3].Value;
                suites.Add(new DiscoveredTsSuite(suiteName, lineNum, suiteStack.Count));
                suiteStack.Add(new SuiteFrame(suiteName, braceDepth));
            }
            else
            {
                var mTest = TestRe().Match(stripped);
                if (mTest.Success)
                {
                    string kind = mTest.Groups[1].Value == "it" ? "it" : "test";
                    string modRaw = mTest.Groups[2].Value;
                    string modifier = modRaw is "only" or "skip" or "todo" or "each" or "concurrent" ? modRaw : "none";
                    string testName = mTest.Groups[4].Value;
                    var suitePath = suiteStack.Select(static s => s.Name).ToList();
                    string fullName = suitePath.Count > 0 ? $"{string.Join(" > ", suitePath)} > {testName}" : testName;
                    tests.Add(new DiscoveredTsTest(
                        $"{relPath}::{lineNum}::{fullName}",
                        testName,
                        fullName,
                        suitePath,
                        kind,
                        modifier,
                        absPath,
                        relPath,
                        lineNum));
                }
            }

            // Update brace depth outside simple string literals
            string noStrings = TemplateRe().Replace(DoubleQuotedRe().Replace(SingleQuotedRe().Replace(stripped, "''"), "\"\""), "``");
            foreach (char ch in noStrings)
            {
                if (ch == '{')
                {
                    braceDepth++;
                }
                else if (ch == '}')
                {
                    braceDepth = Math.Max(0, braceDepth - 1);
                    while (suiteStack.Count > 0 && suiteStack[^1].EnterDepth >= braceDepth)
                        suiteStack.RemoveAt(suiteStack.Count - 1);
                }
            }
        }

        return new DiscoveredTsTestFile(absPath, relPath, runner, suites, tests);
    }

    private static void CollectTestFiles(string dir, int depth, int maxDepth, List<string> output, CancellationToken cancellation)
    {
        if (depth > maxDepth) return;
        cancellation.ThrowIfCancellationRequested();
        foreach (string name in PackageWorkspace.ReadDirSorted(dir))
        {
            if (SkipDirs.Contains(name) || name.StartsWith('.')) continue;
            string full = Path.Join(dir, name);
            if (Directory.Exists(full))
                CollectTestFiles(full, depth + 1, maxDepth, output, cancellation);
            else if (File.Exists(full) && TestFileRe().IsMatch(name))
                output.Add(full);
        }
    }

    public static TsTestDiscoveryResult DiscoverTestsInTsWorkspace(
        IReadOnlyList<string> roots,
        string runner = "vitest",
        int maxDepth = 5,
        CancellationToken cancellation = default)
    {
        var files = new List<DiscoveredTsTestFile>();
        int totalTests = 0;

        foreach (string root in roots)
        {
            string absRoot = NodePath.Resolve(root);
            if (!NodePath.Exists(absRoot)) continue;
            var foundFiles = new List<string>();
            CollectTestFiles(absRoot, 0, maxDepth, foundFiles, cancellation);
            foreach (string f in foundFiles)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    string content = File.ReadAllText(f);
                    var parsed = DiscoverTestsInTsSource(content, f, absRoot, runner);
                    if (parsed.Tests.Count > 0 || parsed.Suites.Count > 0)
                    {
                        files.Add(parsed);
                        totalTests += parsed.Tests.Count;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable file.
                }
            }
        }

        return new TsTestDiscoveryResult(runner, files, totalTests);
    }

    public static DiscoveredTsTest? FindTestAtLine(DiscoveredTsTestFile testFile, int oneBasedLine)
    {
        DiscoveredTsTest? best = null;
        foreach (var t in testFile.Tests)
        {
            if (t.Line <= oneBasedLine)
                best = t;
            else
                break;
        }
        return best ?? testFile.Tests.FirstOrDefault();
    }

    public static (string Executable, IReadOnlyList<string> Args) BuildTestRunCommand(string runner, TestRunOptions? options = null)
    {
        string? root = !string.IsNullOrEmpty(options?.WorkspaceRoot) ? NodePath.Resolve(options.WorkspaceRoot) : null;
        string? LocalBin(string name)
        {
            if (root is null) return null;
            string bin = Path.Join(root, "node_modules", ".bin", ToolPaths.IsWindows ? $"{name}.cmd" : name);
            return NodePath.Exists(bin) ? bin : null;
        }

        if (runner == "vitest")
        {
            string? bin = LocalBin("vitest");
            var baseArgs = new List<string> { "run" };
            if (!string.IsNullOrEmpty(options?.FilePath)) baseArgs.Add(options.FilePath);
            if (!string.IsNullOrEmpty(options?.TestName)) baseArgs.AddRange(["-t", options.TestName]);
            return bin is not null ? (bin, baseArgs) : ("npx", ["vitest", .. baseArgs]);
        }

        if (runner == "jest")
        {
            string? bin = LocalBin("jest");
            var baseArgs = new List<string>();
            if (!string.IsNullOrEmpty(options?.FilePath)) baseArgs.Add(options.FilePath);
            if (!string.IsNullOrEmpty(options?.TestName)) baseArgs.AddRange(["-t", options.TestName]);
            return bin is not null ? (bin, baseArgs) : ("npx", ["jest", .. baseArgs]);
        }

        var nodeArgs = new List<string> { "--test" };
        if (!string.IsNullOrEmpty(options?.TestName))
            nodeArgs.Add($"--test-name-pattern={options.TestName}");
        if (!string.IsNullOrEmpty(options?.FilePath))
            nodeArgs.Add(options.FilePath);
        string node = options?.NodeExecutable ?? ToolPaths.SearchPath(ToolPaths.ExeNames("node")) ?? "node";
        return (node, nodeArgs);
    }
}
