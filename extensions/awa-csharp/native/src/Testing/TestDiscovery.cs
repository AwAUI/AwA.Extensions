using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace AwaCSharp;

/// <summary>A test method found by the attribute scan (port of <c>DiscoveredTestCase</c>).</summary>
public sealed record DiscoveredTestCase
{
    public string Id { get; init; } = "";
    public string Fqn { get; init; } = "";
    public string ProjectName { get; init; } = "";
    public string ProjectPath { get; init; } = "";
    public string FilePath { get; init; } = "";
    /// <summary>1-based line of the method declaration.</summary>
    public int Line { get; init; }
    /// <summary>1-based line of the class declaration.</summary>
    public int ClassLine { get; init; }
    public string Namespace { get; init; } = "";
    public string ClassName { get; init; } = "";
    public string MethodName { get; init; } = "";
    /// <summary><c>xunit</c> | <c>nunit</c> | <c>mstest</c>.</summary>
    public string Framework { get; init; } = "";
    public bool IsParameterized { get; init; }
    public int DataCaseCount { get; init; }
    public IReadOnlyList<string> Attributes { get; init; } = [];
}

public sealed record ListTestsReconciliation(int MatchedCount, IReadOnlyList<string> ExtraFromDotnet, IReadOnlyList<DiscoveredTestCase> Tests);

/// <summary>
/// Port of testing/testDiscovery.ts: multi-framework test discovery (xUnit, NUnit, MSTest) by attribute scan, plus
/// reconciliation with <c>dotnet test --list-tests</c>.
/// </summary>
public static partial class TestDiscovery
{
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.Ordinal)
    {
        "bin", "obj", ".git", ".vs", ".vscode", ".idea", "node_modules", "artifacts", "packages", "dist", "out", "TestResults",
    };

    private static readonly EnumerationOptions CsWalkOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.None,
    };

    private readonly record struct CsWalkEntry(string Name, string FullPath, bool IsDirectory);
    private readonly record struct FileScanJob(string FilePath, string ProjectName, string ProjectPath);
    private static readonly HashSet<string> XunitAttrs = new(StringComparer.Ordinal) { "Fact", "FactAttribute", "Theory", "TheoryAttribute", "StaFact", "WpfFact" };
    private static readonly HashSet<string> XunitDataAttrs = new(StringComparer.Ordinal) { "InlineData", "InlineDataAttribute", "MemberData", "MemberDataAttribute", "ClassData", "ClassDataAttribute" };
    private static readonly HashSet<string> NunitAttrs = new(StringComparer.Ordinal) { "Test", "TestAttribute", "TestCase", "TestCaseAttribute", "TestCaseSource", "TestCaseSourceAttribute", "Theory" };
    private static readonly HashSet<string> NunitDataAttrs = new(StringComparer.Ordinal) { "TestCase", "TestCaseAttribute", "TestCaseSource", "TestCaseSourceAttribute" };
    private static readonly HashSet<string> MstestAttrs = new(StringComparer.Ordinal) { "TestMethod", "TestMethodAttribute", "DataTestMethod", "DataTestMethodAttribute" };
    private static readonly HashSet<string> MstestDataAttrs = new(StringComparer.Ordinal) { "DataRow", "DataRowAttribute", "DynamicData", "DynamicDataAttribute" };

    [GeneratedRegex(@"(?:\[|,)[\t\n\v\f\r    -     　﻿]*(?:[a-z]+[\t\n\v\f\r    -     　﻿]*:[\t\n\v\f\r    -     　﻿]*)?([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.CultureInvariant)]
    private static partial Regex AttributeTokenRegex();

    [GeneratedRegex(@"\[[\t\n\v\f\r ]*(?:[a-z]+[\t\n\v\f\r ]*:[\t\n\v\f\r ]*)?(?:Fact|Theory|StaFact|WpfFact|Test|TestCase|TestMethod|DataTestMethod|Xunit\.|NUnit\.|Microsoft\.VisualStudio\.TestTools)", RegexOptions.CultureInvariant)]
    private static partial Regex TestAttributePrecheckRegex();

    internal static bool HasPotentialTestAttribute(string source) =>
        source.IndexOf('[') >= 0 && TestAttributePrecheckRegex().IsMatch(source);

    [GeneratedRegex("The following Tests are available:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListTestsHeaderRegex();

    [GeneratedRegex(@"^[\t\n\v\f\r    -     　﻿]{2,}[^\t\n\v\f\r    -     　﻿]", RegexOptions.CultureInvariant)]
    private static partial Regex IndentedLineRegex();

    [GeneratedRegex(@"\(.*\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingArgsRegex();

    private static List<string> ExtractAttributeNamesFromBlock(string masked, IReadOnlyList<int> lineStarts, int methodLineZero)
    {
        var attrs = new List<string>();
        int lineIdx = methodLineZero - 1;
        int bracketBalance = 0;

        while (lineIdx >= 0)
        {
            string trimmed = CSharpAstLite.JsTrim(CSharpAstLite.SliceLine(masked, lineStarts, lineIdx));
            if (trimmed.Length == 0 || trimmed.StartsWith("///", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                if (attrs.Count > 0 && bracketBalance == 0 && trimmed.Length == 0)
                    break;
                lineIdx--;
                continue;
            }
            if (trimmed.StartsWith('#'))
            {
                lineIdx--;
                continue;
            }

            for (int i = trimmed.Length - 1; i >= 0; i--)
            {
                if (trimmed[i] == ']') bracketBalance++;
                else if (trimmed[i] == '[') bracketBalance--;
            }

            if (trimmed.StartsWith('[') || trimmed.EndsWith(']') || bracketBalance > 0)
            {
                foreach (Match m in AttributeTokenRegex().Matches(trimmed))
                    attrs.Add(m.Groups[1].Value);
                lineIdx--;
                continue;
            }
            break;
        }
        return attrs;
    }

    private static string SimpleName(string a)
    {
        int dot = a.LastIndexOf('.');
        return dot < 0 ? a : a[(dot + 1)..];
    }

    private static (string Framework, bool IsParameterized, int DataCaseCount)? ClassifyTestAttributes(List<string> rawAttrs, HashSet<string> sourceUsings)
    {
        if (rawAttrs.Count == 0) return null;
        var simpleNames = rawAttrs.Select(SimpleName).ToList();
        bool hasXunitUsing = sourceUsings.Contains("Xunit");
        bool hasNunitUsing = sourceUsings.Contains("NUnit.Framework");
        bool hasMsTestUsing = sourceUsings.Contains("Microsoft.VisualStudio.TestTools.UnitTesting");
        int Count(params string[] names) => simpleNames.Count(n => names.Contains(n));

        foreach (var a in rawAttrs)
        {
            if (a.StartsWith("Xunit.", StringComparison.Ordinal))
            {
                string simple = SimpleName(a);
                if (XunitAttrs.Contains(simple))
                {
                    bool isParam = simple.StartsWith("Theory", StringComparison.Ordinal) || simpleNames.Any(XunitDataAttrs.Contains);
                    return ("xunit", isParam, Count("InlineData", "InlineDataAttribute"));
                }
            }
            if (a.StartsWith("NUnit.Framework.", StringComparison.Ordinal))
            {
                string simple = SimpleName(a);
                if (NunitAttrs.Contains(simple))
                    return ("nunit", simpleNames.Any(NunitDataAttrs.Contains), Count("TestCase", "TestCaseAttribute"));
            }
            if (a.StartsWith("Microsoft.VisualStudio.TestTools.UnitTesting.", StringComparison.Ordinal))
            {
                string simple = SimpleName(a);
                if (MstestAttrs.Contains(simple))
                {
                    bool isParam = simple.StartsWith("DataTestMethod", StringComparison.Ordinal) || simpleNames.Any(MstestDataAttrs.Contains);
                    return ("mstest", isParam, Count("DataRow", "DataRowAttribute"));
                }
            }
        }

        if (simpleNames.Any(MstestAttrs.Contains))
        {
            bool isParam = simpleNames.Contains("DataTestMethod") || simpleNames.Contains("DataTestMethodAttribute") || simpleNames.Any(MstestDataAttrs.Contains);
            return ("mstest", isParam, Count("DataRow", "DataRowAttribute"));
        }

        if (simpleNames.Any(n => n is "Test" or "TestAttribute" || NunitDataAttrs.Contains(n)))
            return ("nunit", simpleNames.Any(NunitDataAttrs.Contains), Count("TestCase", "TestCaseAttribute"));

        if (simpleNames.Any(XunitAttrs.Contains))
        {
            if (!simpleNames.Any(n => n is "Fact" or "FactAttribute") && hasNunitUsing && !hasXunitUsing && !hasMsTestUsing)
                return ("nunit", true, 0);
            bool isParam = simpleNames.Any(n => n is "Theory" or "TheoryAttribute" || XunitDataAttrs.Contains(n));
            return ("xunit", isParam, Count("InlineData", "InlineDataAttribute"));
        }
        return null;
    }

    public static IReadOnlyList<DiscoveredTestCase> DiscoverTestsInSource(string source, string filePath, string projectName = "Workspace", string projectPath = "")
    {
        if (string.IsNullOrEmpty(source) || !HasPotentialTestAttribute(source))
            return [];

        var parsed = CSharpAstLite.ParseCSharpDocumentForDiscovery(source, out string masked, out var lineStarts);
        var usingTargets = parsed.Usings.Select(static u => u.Target).ToHashSet(StringComparer.Ordinal);
        string ns = parsed.NamespaceDecl?.Name ?? "";
        string fullFilePath = Path.GetFullPath(filePath);
        string idPrefix = projectPath.Length > 0 ? projectPath : projectName;
        var results = new List<DiscoveredTestCase>();

        foreach (var typeDecl in parsed.Types)
        {
            if (typeDecl.Kind is "interface" or "enum") continue;
            foreach (var member in typeDecl.Members)
            {
                if (member.Kind != "method") continue;
                var rawAttrs = ExtractAttributeNamesFromBlock(masked, lineStarts, member.LineStart);
                if (ClassifyTestAttributes(rawAttrs, usingTargets) is not { } classified) continue;

                string fqn = ns.Length > 0 ? $"{ns}.{typeDecl.Name}.{member.Name}" : $"{typeDecl.Name}.{member.Name}";
                results.Add(new DiscoveredTestCase
                {
                    Id = $"{idPrefix}::{fqn}",
                    Fqn = fqn,
                    ProjectName = projectName,
                    ProjectPath = projectPath,
                    FilePath = fullFilePath,
                    Line = member.LineStart + 1,
                    ClassLine = typeDecl.LineStart + 1,
                    Namespace = ns.Length > 0 ? ns : "(global)",
                    ClassName = typeDecl.Name,
                    MethodName = member.Name,
                    Framework = classified.Framework,
                    IsParameterized = classified.IsParameterized,
                    DataCaseCount = classified.DataCaseCount,
                    Attributes = rawAttrs,
                });
            }
        }
        return results;
    }

    private static List<string> CollectCsFilesInDir(string dir, int maxDepth = 7, CancellationToken cancellation = default)
    {
        var output = new List<string>();
        var ignoredLookup = IgnoredDirs.GetAlternateLookup<ReadOnlySpan<char>>();

        void Walk(string current, int depth)
        {
            cancellation.ThrowIfCancellationRequested();
            if (depth > maxDepth) return;
            var entries = new List<CsWalkEntry>();
            try
            {
                var enumerable = new FileSystemEnumerable<CsWalkEntry>(
                    current,
                    (ref FileSystemEntry entry) =>
                    {
                        var name = entry.FileName;
                        if (name.IsEmpty || name[0] == '.')
                            return default;

                        bool isReparse = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
                        if (entry.IsDirectory)
                        {
                            if (depth >= maxDepth || ignoredLookup.Contains(name))
                                return default;
                            string full = entry.ToFullPath();
                            if (isReparse && !Directory.Exists(full))
                                return default;
                            return new CsWalkEntry(name.ToString(), full, true);
                        }

                        if (isReparse)
                        {
                            if (ignoredLookup.Contains(name))
                                return default;
                            string full = entry.ToFullPath();
                            if (Directory.Exists(full))
                                return depth < maxDepth ? new CsWalkEntry(name.ToString(), full, true) : default;
                            if (!File.Exists(full) || !name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                                return default;
                            return new CsWalkEntry(name.ToString(), full, false);
                        }

                        if (!name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                            return default;
                        return new CsWalkEntry(name.ToString(), entry.ToFullPath(), false);
                    },
                    CsWalkOptions)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    {
                        var name = entry.FileName;
                        if (name.IsEmpty || name[0] == '.')
                            return false;
                        if (entry.IsDirectory)
                            return depth < maxDepth && !ignoredLookup.Contains(name);
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                            return !ignoredLookup.Contains(name);
                        return name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
                    },
                };

                foreach (var item in enumerable)
                {
                    if (!string.IsNullOrEmpty(item.FullPath))
                        entries.Add(item);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return;
            }

            entries.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
            foreach (var entry in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if (entry.IsDirectory)
                    Walk(entry.FullPath, depth + 1);
                else
                    output.Add(entry.FullPath);
            }
        }

        if (Directory.Exists(dir))
            Walk(dir, 0);
        return output;
    }

    public static IReadOnlyList<DiscoveredTestCase> DiscoverTestsInWorkspace(
        CSharpWorkspaceModel? workspaceModel,
        WorkspaceModelSnapshot snapshot,
        CancellationToken cancellation = default)
    {
        _ = workspaceModel;
        cancellation.ThrowIfCancellationRequested();

        var jobs = new List<FileScanJob>();
        if (snapshot.Projects.Count > 0)
        {
            // Only scan projects identified as test projects (IsTestProject=true, test framework package refs, or *Test(s) name).
            // Never fall back to scanning non-test production projects on huge multi-project solutions.
            foreach (var proj in snapshot.Projects)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!proj.IsTestProject)
                    continue;
                string projDir = Path.GetDirectoryName(proj.FilePath) ?? ".";
                foreach (var csFile in CollectCsFilesInDir(projDir, cancellation: cancellation))
                    jobs.Add(new FileScanJob(csFile, proj.Name, proj.FilePath));
            }
        }
        else
        {
            // Safe fallback when a workspace has loose .cs test files without any .csproj.
            foreach (var root in snapshot.WorkspaceRoots)
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (var csFile in CollectCsFilesInDir(root, cancellation: cancellation))
                    jobs.Add(new FileScanJob(csFile, "Workspace", ""));
            }
        }

        if (jobs.Count == 0)
            return [];

        var allTests = new List<DiscoveredTestCase>();
        if (jobs.Count < 16)
        {
            foreach (var job in jobs)
            {
                cancellation.ThrowIfCancellationRequested();
                if (ScanSingleFile(job) is { Count: > 0 } found)
                    allTests.AddRange(found);
            }
        }
        else
        {
            var perJob = new IReadOnlyList<DiscoveredTestCase>?[jobs.Count];
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4),
                CancellationToken = cancellation,
            };
            Parallel.For(0, jobs.Count, parallelOptions, i =>
            {
                perJob[i] = ScanSingleFile(jobs[i]);
            });
            for (int i = 0; i < perJob.Length; i++)
            {
                if (perJob[i] is { Count: > 0 } found)
                    allTests.AddRange(found);
            }
        }

        allTests.Sort(static (a, b) =>
        {
            int cmp = SolutionNodeCompat.LocaleCompare(a.ProjectName, b.ProjectName);
            return cmp != 0 ? cmp : SolutionNodeCompat.LocaleCompare(a.Fqn, b.Fqn);
        });
        return allTests;
    }

    private static IReadOnlyList<DiscoveredTestCase>? ScanSingleFile(FileScanJob job)
    {
        try
        {
            string content = File.ReadAllText(job.FilePath);
            if (!HasPotentialTestAttribute(content))
                return null;
            return DiscoverTestsInSource(content, job.FilePath, job.ProjectName, job.ProjectPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static IReadOnlyList<string> ParseDotnetListTestsOutput(string output)
    {
        var tests = new List<string>();
        bool inSection = false;
        foreach (var rawLine in CSharpAstLite.SplitLines(output))
        {
            if (ListTestsHeaderRegex().IsMatch(rawLine))
            {
                inSection = true;
                continue;
            }
            if (!inSection) continue;
            if (CSharpAstLite.JsTrim(rawLine).Length == 0) continue;
            if (IndentedLineRegex().IsMatch(rawLine))
            {
                string trimmed = CSharpAstLite.JsTrim(rawLine);
                if (trimmed.Length > 0 && !trimmed.StartsWith("Test run", StringComparison.Ordinal))
                    tests.Add(trimmed);
            }
            else
            {
                inSection = false;
            }
        }
        return tests;
    }

    public static ListTestsReconciliation ReconcileWithDotnetListTests(IReadOnlyList<DiscoveredTestCase> discovered, IReadOnlyList<string> listedFqns)
    {
        var baseFqns = discovered.Select(static t => t.Fqn).ToHashSet(StringComparer.Ordinal);
        int matched = 0;
        var extra = new List<string>();
        foreach (var listed in listedFqns)
        {
            string withoutArgs = CSharpAstLite.JsTrim(TrailingArgsRegex().ReplaceLiteral(listed, "", 1));
            if (baseFqns.Contains(withoutArgs) || baseFqns.Contains(listed))
                matched++;
            else
                extra.Add(listed);
        }
        return new ListTestsReconciliation(matched, extra, discovered);
    }
}
