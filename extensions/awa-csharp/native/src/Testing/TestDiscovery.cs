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
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.Ordinal) { "bin", "obj", ".git", ".vs", "node_modules", "TestResults" };
    private static readonly HashSet<string> XunitAttrs = new(StringComparer.Ordinal) { "Fact", "FactAttribute", "Theory", "TheoryAttribute", "StaFact", "WpfFact" };
    private static readonly HashSet<string> XunitDataAttrs = new(StringComparer.Ordinal) { "InlineData", "InlineDataAttribute", "MemberData", "MemberDataAttribute", "ClassData", "ClassDataAttribute" };
    private static readonly HashSet<string> NunitAttrs = new(StringComparer.Ordinal) { "Test", "TestAttribute", "TestCase", "TestCaseAttribute", "TestCaseSource", "TestCaseSourceAttribute", "Theory" };
    private static readonly HashSet<string> NunitDataAttrs = new(StringComparer.Ordinal) { "TestCase", "TestCaseAttribute", "TestCaseSource", "TestCaseSourceAttribute" };
    private static readonly HashSet<string> MstestAttrs = new(StringComparer.Ordinal) { "TestMethod", "TestMethodAttribute", "DataTestMethod", "DataTestMethodAttribute" };
    private static readonly HashSet<string> MstestDataAttrs = new(StringComparer.Ordinal) { "DataRow", "DataRowAttribute", "DynamicData", "DynamicDataAttribute" };

    [GeneratedRegex(@"(?:\[|,)[\t\n\v\f\r    -     　﻿]*(?:[a-z]+[\t\n\v\f\r    -     　﻿]*:[\t\n\v\f\r    -     　﻿]*)?([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.CultureInvariant)]
    private static partial Regex AttributeTokenRegex();

    [GeneratedRegex(@"\[(Fact|Theory|Test|TestCase|TestMethod|DataTestMethod|Xunit\.|NUnit\.|Microsoft\.VisualStudio\.TestTools)", RegexOptions.CultureInvariant)]
    private static partial Regex TestAttributePrecheckRegex();

    [GeneratedRegex("The following Tests are available:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListTestsHeaderRegex();

    [GeneratedRegex(@"^[\t\n\v\f\r    -     　﻿]{2,}[^\t\n\v\f\r    -     　﻿]", RegexOptions.CultureInvariant)]
    private static partial Regex IndentedLineRegex();

    [GeneratedRegex(@"\(.*\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingArgsRegex();

    private static List<string> ExtractAttributeNamesFromBlock(string[] lines, int methodLineZero)
    {
        var attrs = new List<string>();
        int lineIdx = methodLineZero - 1;
        int bracketBalance = 0;

        while (lineIdx >= 0)
        {
            string trimmed = CSharpAstLite.JsTrim(lines[lineIdx]);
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
        var parsed = CSharpAstLite.ParseCSharpDocument(source);
        string masked = CSharpAstLite.MaskCommentsAndStrings(source);
        string[] maskedLines = CSharpAstLite.SplitLines(masked);
        var usingTargets = parsed.Usings.Select(static u => u.Target).ToHashSet(StringComparer.Ordinal);
        string ns = parsed.NamespaceDecl?.Name ?? "";
        var results = new List<DiscoveredTestCase>();

        foreach (var typeDecl in parsed.Types)
        {
            if (typeDecl.Kind is "interface" or "enum") continue;
            foreach (var member in typeDecl.Members)
            {
                if (member.Kind != "method") continue;
                var rawAttrs = ExtractAttributeNamesFromBlock(maskedLines, member.LineStart);
                if (ClassifyTestAttributes(rawAttrs, usingTargets) is not { } classified) continue;

                string fqn = ns.Length > 0 ? $"{ns}.{typeDecl.Name}.{member.Name}" : $"{typeDecl.Name}.{member.Name}";
                results.Add(new DiscoveredTestCase
                {
                    Id = $"{(projectPath.Length > 0 ? projectPath : projectName)}::{fqn}",
                    Fqn = fqn,
                    ProjectName = projectName,
                    ProjectPath = projectPath,
                    FilePath = Path.GetFullPath(filePath),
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

    private static List<string> CollectCsFilesInDir(string dir, int maxDepth = 7)
    {
        var output = new List<string>();
        void Walk(string current, int depth)
        {
            if (depth > maxDepth || !Directory.Exists(current)) return;
            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(current).Select(Path.GetFileName).OfType<string>().ToArray();
                Array.Sort(entries, StringComparer.Ordinal);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }
            foreach (var name in entries)
            {
                if (IgnoredDirs.Contains(name) || name.StartsWith('.')) continue;
                string full = Path.Combine(current, name);
                if (Directory.Exists(full))
                    Walk(full, depth + 1);
                else if (File.Exists(full) && name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    output.Add(full);
            }
        }
        Walk(dir, 0);
        return output;
    }

    public static IReadOnlyList<DiscoveredTestCase> DiscoverTestsInWorkspace(CSharpWorkspaceModel? workspaceModel, WorkspaceModelSnapshot snapshot)
    {
        _ = workspaceModel;
        var allTests = new List<DiscoveredTestCase>();
        var testProjects = snapshot.Projects.Where(static p => p.IsTestProject).ToList();
        var projectsToScan = testProjects.Count > 0 ? testProjects : snapshot.Projects;

        foreach (var proj in projectsToScan)
        {
            string projDir = Path.GetDirectoryName(proj.FilePath) ?? ".";
            foreach (var csFile in CollectCsFilesInDir(projDir))
            {
                try
                {
                    string content = File.ReadAllText(csFile);
                    if (!TestAttributePrecheckRegex().IsMatch(content))
                        continue;
                    allTests.AddRange(DiscoverTestsInSource(content, csFile, proj.Name, proj.FilePath));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Ignore unreadable files.
                }
            }
        }

        return allTests
            .OrderBy(static t => t.ProjectName, SolutionNodeCompat.LocaleComparer)
            .ThenBy(static t => t.Fqn, SolutionNodeCompat.LocaleComparer)
            .ToList();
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
            string withoutArgs = CSharpAstLite.JsTrim(TrailingArgsRegex().Replace(listed, "", 1));
            if (baseFqns.Contains(withoutArgs) || baseFqns.Contains(listed))
                matched++;
            else
                extra.Add(listed);
        }
        return new ListTestsReconciliation(matched, extra, discovered);
    }
}
