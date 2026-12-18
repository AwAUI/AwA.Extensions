using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AwaCSharp;

namespace AwaCSharp.Tests;

/// <summary>
/// The NativeAOT host no longer builds regexes at runtime (so the regex parser/interpreter can be trimmed). The
/// patterns that embedded a dynamic tag name, package id, project path or folder name were replaced by hand-written
/// scanners; these tests keep the removed <c>new Regex(...)</c> constructions as oracles (tests are not AOT) and
/// compare on tricky and randomized inputs.
/// </summary>
public sealed class RegexFreeScannerTests
{
    private const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string NotWordAfter = "(?!(?-i:[A-Za-z0-9_]))";
    private const string NotWordBefore = "(?<!(?-i:[A-Za-z0-9_]))";

    // Escapes are assembled at runtime to keep the sources ASCII.
    private static string U(int c) => "\\" + "u" + c.ToString("x4", CultureInfo.InvariantCulture);
    private static string Ch(int c) => ((char)c).ToString();

    private static readonly string JsWs =
        "[\\t\\n\\v\\f\\r " + U(0xa0) + U(0x1680) + U(0x2000) + "-" + U(0x200a) + U(0x2028) + U(0x2029) + U(0x202f) +
        U(0x205f) + U(0x3000) + U(0xfeff) + "]";
    private static readonly string JsMultilineStart = "(?:^|(?<=[\\n\\r" + U(0x2028) + U(0x2029) + "]))";

    private static readonly string Kelvin = Ch(0x212A);
    private static readonly string LineSep = Ch(0x2028);
    private static readonly string Nbsp = Ch(0xa0);

    // ------------------------------------------------------------------ oracles (the removed production code)

    private static string EscapeRegex(string str)
    {
        var sb = new StringBuilder(str.Length + 8);
        foreach (char ch in str)
        {
            if (".*+?^${}()|[]\\".Contains(ch)) sb.Append('\\');
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static Regex OldTagRegex(string tagName)
    {
        string e = Regex.Escape(tagName);
        return new Regex($@"<{e}\b[^>]*>([\s\S]*?)</{e}>", Ci);
    }

    private static Regex OldCpmRegex(string id) => new(
        "(<PackageVersion" + NotWordAfter + "[^>]*?Include" + JsWs + "*=" + JsWs + "*\"" + EscapeRegex(id) + "\"[^>]*?Version" + JsWs + "*=" + JsWs + "*\")([^\"]*)(\"[^>]*?/?>)",
        Ci);

    private static Regex OldCsprojRegex(string id) => new(
        "<PackageReference" + NotWordAfter + "[^>]*?Include" + JsWs + "*=" + JsWs + "*\"" + EscapeRegex(id) + "\"[^>]*/?>",
        Ci);

    private static Regex OldRemoveRegex(string elementName, string id) => new(
        JsMultilineStart + "[ \\t]*<" + elementName + NotWordAfter + "[^>]*?Include" + JsWs + "*=" + JsWs + "*\"" + EscapeRegex(id) +
        "\"[^>]*?(?:/>|>[\\s\\S]*?</" + elementName + ">)[ \\t]*\\r?\\n?",
        Ci);

    private static Regex OldSlnxCheckRegex(string path) => new(
        "<Project" + NotWordAfter + "[^>]*?Path" + JsWs + "*=" + JsWs + "*\"" + EscapeRegex(path) + "\"", Ci);

    private static Regex OldFolderRegex(string folder) => new(
        "(<Folder" + NotWordAfter + "[^>]*?Name" + JsWs + "*=" + JsWs + "*\"" + EscapeRegex(folder) + "\"[^>]*>)([\\s\\S]*?)([ \\t]*</Folder>)",
        Ci);

    private static Regex OldSlnxRemoveRegex(string path) => new(
        JsMultilineStart + "[ \\t]*<Project" + NotWordAfter + "[^>]*?Path" + JsWs + "*=" + JsWs + "*\"" + EscapeRegex(path) + "\"[^>]*/?>[ \\t]*\\r?\\n?",
        Ci);

    private static readonly Regex InlineVersionAttrWithLeadingWs = new(JsWs + "+Version" + JsWs + "*=" + JsWs + "*\"[^\"]*\"", Ci);
    private static readonly Regex InlineVersionAttr = new(NotWordBefore + "Version" + JsWs + "*=" + JsWs + "*\"[^\"]*\"", Ci);
    private static readonly Regex InlineVersionValue = new("(" + NotWordBefore + "Version" + JsWs + "*=" + JsWs + "*\")([^\"]*)(\")", Ci);
    private static readonly Regex TagEnd = new(JsWs + "*/?>\\z");

    /// <summary>The removed "existing PackageVersion" branch of UpsertCpmPackageVersion, or null when it did not apply.</summary>
    private static NuGetXmlEditResult? OldUpsertCpmExisting(Regex existingRe, string xml, string version)
    {
        if (!existingRe.IsMatch(xml)) return null;
        var action = "unchanged";
        var next = existingRe.Replace(xml, m =>
        {
            if (m.Groups[2].Value == version) return m.Value;
            action = "updated";
            return m.Groups[1].Value + version + m.Groups[3].Value;
        }, 1);
        return new NuGetXmlEditResult(next != xml, next, action);
    }

    /// <summary>The removed "existing PackageReference" branch of UpsertCsprojPackageReference, or null when it did not apply.</summary>
    private static NuGetXmlEditResult? OldUpsertCsprojExisting(Regex existingTagRe, string xml, string? version)
    {
        if (!existingTagRe.IsMatch(xml)) return null;
        var action = "unchanged";
        var next = existingTagRe.Replace(xml, tagMatch =>
        {
            var tag = tagMatch.Value;
            if (version is null)
            {
                var stripped = InlineVersionAttrWithLeadingWs.Replace(tag, "", 1);
                if (stripped != tag) action = "updated";
                return stripped;
            }
            if (InlineVersionAttr.IsMatch(tag))
            {
                return InlineVersionValue.Replace(tag, m =>
                {
                    if (m.Groups[2].Value == version) return m.Value;
                    action = "updated";
                    return m.Groups[1].Value + version + m.Groups[3].Value;
                }, 1);
            }
            action = "updated";
            return TagEnd.Replace(tag, m => $" Version=\"{version}\"{m.Value}", 1);
        }, 1);
        return new NuGetXmlEditResult(next != xml, next, action);
    }

    // ------------------------------------------------------------------ comparison helpers

    private static void AssertTagContents(string xml, string tagName, Regex? oracle = null)
    {
        oracle ??= OldTagRegex(tagName);
        var expected = oracle.Matches(xml).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(expected, SolutionParser.MatchXmlTagContents(xml, tagName));
    }

    private static void AssertNuGet(string xml, string id, Regex cpmRe, Regex csprojRe, Regex removeRefRe, Regex removeVerRe)
    {
        var cpm = cpmRe.Match(xml);
        Assert.Equal(cpm.Success ? (cpm.Groups[2].Index, cpm.Groups[2].Index + cpm.Groups[2].Length) : null,
            NuGetClient.FindCpmPackageVersionValue(xml, id));
        if (OldUpsertCpmExisting(cpmRe, xml, "9.9.9") is { } cpmExpected)
        {
            Assert.Equal(cpmExpected, NuGetClient.UpsertCpmPackageVersion(xml, id, "9.9.9"));
            Assert.Equal(OldUpsertCpmExisting(cpmRe, xml, cpm.Groups[2].Value), NuGetClient.UpsertCpmPackageVersion(xml, id, cpm.Groups[2].Value));
        }

        var csproj = csprojRe.Match(xml);
        Assert.Equal(csproj.Success ? (csproj.Index, csproj.Index + csproj.Length) : null,
            NuGetClient.FindCsprojPackageReferenceTag(xml, id));
        foreach (string? version in new[] { null, "1.0", "$&$1" })
        {
            if (OldUpsertCsprojExisting(csprojRe, xml, version) is { } csprojExpected)
                Assert.Equal(csprojExpected, NuGetClient.UpsertCsprojPackageReference(xml, id, version));
        }

        string removedRef = removeRefRe.Replace(xml, "");
        Assert.Equal(new NuGetXmlRemoveResult(removedRef != xml, removedRef), NuGetClient.RemoveCsprojPackageReference(xml, id));
        string removedVer = removeVerRe.Replace(xml, "");
        Assert.Equal(new NuGetXmlRemoveResult(removedVer != xml, removedVer), NuGetClient.RemoveCpmPackageVersion(xml, id));
    }

    private static void AssertNuGet(string xml, string id) =>
        AssertNuGet(xml, id, OldCpmRegex(id), OldCsprojRegex(id), OldRemoveRegex("PackageReference", id), OldRemoveRegex("PackageVersion", id));

    private static void AssertSlnx(string xml, string path, string folderName, Regex checkRe, Regex folderRe, Regex removeRe)
    {
        bool contains = checkRe.IsMatch(xml);
        Assert.Equal(contains, ProjectWizardCommands.SlnxContainsProjectPath(xml, path));

        var folder = folderRe.Match(xml);
        var scanned = ProjectWizardCommands.FindSlnxFolder(xml, $"/{folderName.Trim('/')}/");
        Assert.Equal(folder.Success, scanned is not null);
        if (folder.Success)
        {
            Assert.Equal(folder.Index, scanned!.Index);
            Assert.Equal(folder.Length, scanned.Length);
            Assert.Equal(
                new List<string?> { folder.Groups[0].Value, folder.Groups[1].Value, folder.Groups[2].Value, folder.Groups[3].Value },
                scanned.Groups.ToList());
        }

        if (contains)
        {
            Assert.Equal(new SlnxProjectAddResult(false, xml, true), ProjectWizardCommands.AddProjectToSlnxXml(xml, path, folderName));
        }
        else if (folder.Success)
        {
            string eol = xml.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            // Use a MatchEvaluator so '$' characters in a project path (e.g. "src/$1$&.csproj") are inserted literally.
            string expected = folderRe.Replace(
                xml,
                m => $"{m.Groups[1].Value}{m.Groups[2].Value}    <Project Path=\"{path}\" />{eol}{m.Groups[3].Value}",
                1);
            Assert.Equal(new SlnxProjectAddResult(true, expected, false), ProjectWizardCommands.AddProjectToSlnxXml(xml, path, folderName));
        }

        string removed = removeRe.Replace(xml, "");
        Assert.Equal(new SlnxProjectRemoveResult(removed != xml, removed), ProjectWizardCommands.RemoveProjectFromSlnxXml(xml, path));
    }

    private static void AssertSlnx(string xml, string path, string folderName) =>
        AssertSlnx(xml, path, folderName, OldSlnxCheckRegex(path), OldFolderRegex($"/{folderName.Trim('/')}/"), OldSlnxRemoveRegex(path));

    private static IEnumerable<string> RandomDocs(int seed, string[] tokens, int count, int maxTokens)
    {
        var rng = new Random(seed);
        var sb = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            sb.Clear();
            int n = rng.Next(1, maxTokens + 1);
            for (int k = 0; k < n; k++) sb.Append(tokens[rng.Next(tokens.Length)]);
            yield return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ character semantics

    [Fact]
    public void CharEqualsMatchesRegexIgnoreCaseCultureInvariantForEveryUtf16CodeUnit()
    {
        var all = new StringBuilder(65536);
        for (int c = 0; c < 65536; c++) all.Append((char)c);
        string allChars = all.ToString();

        var byLower = new Dictionary<char, List<int>>();
        for (int c = 0; c < 65536; c++)
        {
            char l = char.ToLowerInvariant((char)c);
            if (!byLower.TryGetValue(l, out var list)) byLower[l] = list = [];
            list.Add(c);
        }

        var mismatches = new List<int>();
        for (int p = 0; p < 65536; p++)
        {
            var regexSet = new Regex(Regex.Escape(((char)p).ToString()), Ci).Matches(allChars).Select(m => m.Index).ToHashSet();
            var scannerSet = byLower[char.ToLowerInvariant((char)p)].Where(c => CiXmlScanner.CharEquals((char)c, (char)p)).ToHashSet();
            scannerSet.Add(p);
            if (!regexSet.SetEquals(scannerSet)) mismatches.Add(p);
        }

        // The published host runs with InvariantGlobalization (as does this test project), where the regex
        // case-equivalence table is exactly ToLowerInvariant equality.
        Assert.True(AppContext.TryGetSwitch("System.Globalization.Invariant", out bool invariant) && invariant);
        Assert.Empty(mismatches.Select(p => $"U+{p:X4}"));
        Assert.True(CiXmlScanner.CharEquals(Kelvin[0], 'k'));
        Assert.True(CiXmlScanner.CharEquals('K', Kelvin[0]));
        Assert.False(CiXmlScanner.CharEquals((char)0x17F, 's'));
        foreach (char structural in "<>/\"= \t")
            Assert.Equal([structural], byLower[char.ToLowerInvariant(structural)].Select(c => (char)c));
    }

    [Fact]
    public void CharacterClassesMatchTheirRegexForEveryUtf16CodeUnit()
    {
        var boundaryAfterA = new Regex(@"^a\b", Ci);
        var jsWs = new Regex("^" + JsWs + "$", Ci);
        var asciiWord = new Regex("^(?-i:[A-Za-z0-9_])$", Ci);
        for (int c = 0; c < 65536; c++)
        {
            char ch = (char)c;
            string s = ch.ToString();
            Assert.True(!boundaryAfterA.IsMatch("a" + s) == CiXmlScanner.IsBoundaryWordChar(ch), $"\\b U+{c:X4}");
            Assert.True(jsWs.IsMatch(s) == CiXmlScanner.IsJsWhiteSpace(ch), $"JsWs U+{c:X4}");
            Assert.True(asciiWord.IsMatch(s) == CiXmlScanner.IsAsciiWordChar(ch), $"W U+{c:X4}");
        }
    }

    // ------------------------------------------------------------------ SolutionParser tag values

    [Theory]
    [InlineData("<TargetFramework>net8.0</TargetFramework>", "TargetFramework")]
    [InlineData("<targetframework>net8.0</TARGETFRAMEWORK>", "TargetFramework")]
    [InlineData("<TargetFrameworks>a;b</TargetFrameworks><TargetFramework>c</TargetFramework>", "TargetFramework")]
    [InlineData("<TargetFramework-x>a</TargetFramework-x><TargetFramework Condition=\"x>y\">b</TargetFramework>", "TargetFramework")]
    [InlineData("<TargetFramework>a<TargetFramework>b</TargetFramework></TargetFramework>", "TargetFramework")]
    [InlineData("<TargetFramework>a</TargetFramework >b</TargetFramework>", "TargetFramework")]
    [InlineData("<TargetFramework\r\n  Condition=\"'$(X)'=='1'\"\r\n>\r\n  net9.0\r\n</TargetFramework>\r\n", "TargetFramework")]
    [InlineData("<TargetFramework/><TargetFramework>z</TargetFramework>", "TargetFramework")]
    [InlineData("<TargetFramework>unclosed", "TargetFramework")]
    [InlineData("<TargetFramework", "TargetFramework")]
    [InlineData("<Version>1</Version><Version.Suffix>x</Version.Suffix><VersionPrefix>2</VersionPrefix>", "Version")]
    [InlineData("<a.b>1</a.b><aXb>2</aXb>", "a.b")]
    public void MatchXmlTagContentsMatchesTagRegex(string xml, string tagName) => AssertTagContents(xml, tagName);

    [Fact]
    public void MatchXmlTagContentsMatchesTagRegexForUnicodeEdgeCases()
    {
        // Kelvin sign is a case variant of k; U+0300 (Mn) and U+200D are \b word characters, U+0903 (Mc) is not.
        string[] docs =
        [
            $"<ManagePac{Kelvin}ageVersionsCentrally>true</MANAGEPACKAGEVERSIONSCENTRALLY>",
            $"<Version{Ch(0x300)}>a</Version><Version>b</Version>",
            $"<Version{Ch(0x200D)}>a</Version><Version>b</Version>",
            $"<Version{Ch(0x903)}>a</Version>",
            $"<Version{Nbsp}x>a</Version>",
            $"<Version>a</Version{Ch(0x300)}></Version>",
        ];
        foreach (string xml in docs)
        {
            AssertTagContents(xml, "ManagePackageVersionsCentrally");
            AssertTagContents(xml, "Version");
        }
    }

    [Fact]
    public void MatchXmlTagContentsMatchesTagRegexOnRandomDocuments()
    {
        string[] tokens =
        [
            "<TargetFramework", "<targetFRAMEWORK", "<TargetFrameworks", "<TargetFramework-x", "<TargetFramework" + Ch(0x300),
            "<TargetFramework" + Ch(0x200D), "<TargetFramework" + Ch(0x903), "<Version", "<version", "<VersionPrefix",
            "</TargetFramework>", "</targetframework>", "</TargetFramework", "</Version>", "</VERSION>", "</Version >",
            ">", "/>", " Condition=\"a>b\"", " ", "\t", "\r\n", "\n", "net8.0", "1.0", "<", "</", "/", "x",
            "<Pac" + Kelvin + "ageVersion>", "</PACKAGEVERSION>", "<PackageVersion",
        ];
        string[] tags = ["TargetFramework", "Version", "PackageVersion"];
        var oracles = tags.Select(OldTagRegex).ToArray();
        foreach (string xml in RandomDocs(1234, tokens, 6000, 14))
        {
            for (int t = 0; t < tags.Length; t++) AssertTagContents(xml, tags[t], oracles[t]);
        }
    }

    [Fact]
    public void ParseCsprojStillReadsCaseInsensitiveLastWinsProperties()
    {
        var info = SolutionParser.ExtractFirstXmlTagValue(
            "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>\r\n<propertygroup><TARGETFRAMEWORK> net9.0 </targetframework><TargetFramework></TargetFramework></propertygroup>",
            "TargetFramework");
        Assert.Equal("net9.0", info);
    }

    // ------------------------------------------------------------------ NuGet CPM / csproj editing

    private const string MultiCsproj =
        "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n" +
        "  <ItemGroup>\r\n" +
        "    <PackageReference Include=\"AxB\" Version=\"0.1\" />\r\n" +
        "    <PackageReferenceX Include=\"A.B\" Version=\"0.2\" />\r\n" +
        "    <packagereference Version=\"1.0\" include=\"a.b\" />\r\n" +
        "    <PackageReference Include=\"A.B\">\r\n" +
        "      <Version>2.0</Version>\r\n" +
        "    </PackageReference>\r\n" +
        "    <PackageReference Include=\"C++\" Version=\"3.0\"></PackageReference>\r\n" +
        "    <PackageReference Include=\"CCC\" Version=\"3.1\" />\r\n" +
        "  </ItemGroup>\r\n" +
        "</Project>\r\n";

    private const string MultiProps =
        "<Project>\n" +
        "  <ItemGroup>\n" +
        "    <PackageVersion Include=\"AxB\" Version=\"0.1\" />\n" +
        "    <PackageVersions Include=\"A.B\" Version=\"0.2\" />\n" +
        "    <PackageVersion Version=\"1.0\" Include=\"A.B\" />\n" +
        "    <packageversion include = \"a.b\"\tversion= \"1.1\"/>\n" +
        "    <PackageVersion Include=\"A.B\" Version=\"1.2\"></PackageVersion>\n" +
        "    <PackageVersion Include=\"C++\" Version=\"3.0\" />\n" +
        "  </ItemGroup>\n" +
        "</Project>\n";

    [Theory]
    [InlineData("A.B")]
    [InlineData("a.b")]
    [InlineData("AxB")]
    [InlineData("C++")]
    [InlineData("c++")]
    [InlineData("CCC")]
    [InlineData("Missing")]
    [InlineData("")]
    [InlineData("A")]
    public void NuGetEditsMatchRuntimeRegexOnTrickyDocuments(string id)
    {
        AssertNuGet(MultiCsproj, id);
        AssertNuGet(MultiProps, id);
        AssertNuGet(MultiCsproj.Replace("\r\n", "\n"), id);
        AssertNuGet(MultiProps.Replace("\n", "\r\n"), id);
        AssertNuGet(MultiProps.Replace("\n", LineSep), id);
        AssertNuGet(MultiCsproj.Replace("    <", "\t<"), id);
    }

    [Fact]
    public void NuGetEditsMatchRuntimeRegexOnEdgeCases()
    {
        (string Xml, string Id)[] cases =
        [
            // The id literal may cross '>' and contain quotes; Include may be glued to a preceding attribute name.
            ("<PackageReference Include=\"a>b\" />", "a>b"),
            ("<PackageReference Include=\"q\"x\" Version=\"1\" />", "q\"x"),
            ("<PackageReference FooInclude=\"A\" />", "A"),
            ("<PackageReference Include=\"A\"", "A"),
            ("<PackageReference Include=\"A\" Include=\"B\" />", "B"),
            ("<PackageReference Include=\"B\" Version=\"1\"\n<PackageReference Include=\"B\" />", "B"),
            // Version value containing '>' and Version only after the first '>'.
            ("<PackageVersion Include=\"A\" Version=\"1>2\" />", "A"),
            ("<PackageVersion Include=\"A\"><Version>1</Version></PackageVersion>", "A"),
            ("<PackageVersion Include=\"A\" Version=\"1\"", "A"),
            ("<PackageVersion Include=\"A\" Version=\"1\" Version=\"2\" />", "A"),
            ("<PackageVersion Include=\"A\" Version=\"unterminated />\n<PackageVersion Include=\"A\" Version=\"2\" />", "A"),
            ("<PackageVersion Include=\"A\" Version=\"1\"\n<PackageVersion Include=\"A\" Version=\"2\"/>", "A"),
            ("<PackageVersion" + Nbsp + "Include" + Nbsp + "=" + LineSep + "\"A\" Version" + Nbsp + "=\"1\" />", "A"),
            ("<Pac" + Kelvin + "ageVersion Include=\"A\" Version=\"1\" />", "A"),
            ("<PackageVersion Include=\"" + Kelvin + "\" Version=\"1\" />", "k"),
            ("<PackageVersion Include=\"A\" Version=\"1\" /><PackageVersion Include=\"A\" Version=\"2\" />", "A"),
            // Removal: open/close bodies, unclosed bodies, several per line, line starts and trailing blanks.
            ("  <PackageReference Include=\"A\">\n    <PrivateAssets>all</PrivateAssets>\n  </packagereference>  \r\n<X/>", "A"),
            ("  <PackageReference Include=\"A\">\n  <PackageReference Include=\"A\" />\n", "A"),
            ("<PackageReference Include=\"A\" /><PackageReference Include=\"A\" />\n<PackageReference Include=\"A\" />\r\r\n", "A"),
            ("x <PackageReference Include=\"A\" />\n\t<PackageReference Include=\"A\"/>\t \n", "A"),
            ("<PackageReference Include=\"A\" / >\n<PackageReference Include=\"A\" >\n</PackageReference>", "A"),
            ("<PackageVersion Include=\"A\" Version=\"1\"></PackageVersion></PackageVersion>\n", "A"),
            ("\r<PackageVersion Include=\"A\"/>\r" + LineSep + "<PackageVersion Include=\"A\"/>", "A"),
            ("<PackageReference Include=\"$1\" Version=\"$2\" />", "$1"),
            ("<PackageReference Include=\"[a]\" />", "[a]"),
            ("<PackageReference Include=\"a\\b\" />", "a\\b"),
            ("", "A"),
        ];
        foreach (var (xml, id) in cases) AssertNuGet(xml, id);
    }

    [Fact]
    public void NuGetEditsMatchRuntimeRegexOnRandomDocuments()
    {
        string[] tokens =
        [
            "<PackageVersion", "<packageversion", "<PackageVersions", "<PackageReference", "<PACKAGEREFERENCE",
            "<PackageReference_", "<Pac" + Kelvin + "ageReference", " Include", " include", "Include", " Update",
            " Version", " version", "Version", "=", " = ", "\t=" + Nbsp, "\"", "\"A.B\"", "\"a.b\"", "\"AxB\"",
            "\"C++\"", "\"Ccc\"", "=\"1.0\"", "=\"\"", "=\"2>3\"", ">", "/>", " />", "/", "</PackageVersion>",
            "</PackageReference>", "</packagereference>", "\n", "\r\n", "\r", LineSep, "  ", "\t", "<ItemGroup>",
            "</ItemGroup>", "<Version>2</Version>", "A.B", "x",
            "<PackageReference Include=\"A.B\" Version=\"1\" />", "<PackageVersion Include=\"a.b\" Version=\"2\" />",
            "<PackageReference Include=\"C++\">", "\n  <PackageVersion Version=\"3\" Include=\"A.B\"></PackageVersion>",
        ];
        string[] ids = ["A.B", "a.b", "AxB", "C++", "Ccc", ""];
        var oracles = ids.Select(id => (id, OldCpmRegex(id), OldCsprojRegex(id), OldRemoveRegex("PackageReference", id), OldRemoveRegex("PackageVersion", id))).ToArray();
        foreach (string xml in RandomDocs(4321, tokens, 4000, 16))
        {
            foreach (var (id, cpm, csproj, removeRef, removeVer) in oracles)
                AssertNuGet(xml, id, cpm, csproj, removeRef, removeVer);
        }
    }

    // ------------------------------------------------------------------ .slnx editing

    private const string Slnx =
        "<Solution>\r\n" +
        "  <Folder Name=\"/src/\">\r\n" +
        "    <Project Path=\"src/AxB.csproj\" />\r\n" +
        "  </Folder>\r\n" +
        "  <folder name=\"/Tests/\" >\r\n" +
        "    <Project Id=\"1\" Path=\"tests/A.B.Tests.csproj\" Type=\"x\" />\r\n" +
        "\t</FOLDER>\r\n" +
        "  <Folder Name=\"/a.b/\" />\r\n" +
        "  <Projects Path=\"src/A.B.csproj\" />\r\n" +
        "  <project path=\"SRC/a.b.csproj\"></project>\r\n" +
        "  <Project Path=\"src/C++.csproj\"/>\r\n" +
        "</Solution>\r\n";

    [Theory]
    [InlineData("src/A.B.csproj", "src")]
    [InlineData("src/AxB.csproj", "/src/")]
    [InlineData("src/A+B.csproj", "Tests")]
    [InlineData("src/C++.csproj", "tests")]
    [InlineData("tests/a.b.tests.csproj", "/a.b/")]
    [InlineData("src/New.csproj", "src")]
    [InlineData("src/New.csproj", "Tests")]
    [InlineData("src/New.csproj", "a.b")]
    [InlineData("src/New.csproj", "axb")]
    [InlineData("src/$1$&.csproj", "src")]
    public void SlnxEditsMatchRuntimeRegexOnTrickyDocuments(string path, string folder)
    {
        AssertSlnx(Slnx, path, folder);
        AssertSlnx(Slnx.Replace("\r\n", "\n"), path, folder);
        AssertSlnx(Slnx.Replace("\r\n", "\r"), path, folder);
        AssertSlnx(Slnx.Replace("\r\n", LineSep), path, folder);
        AssertSlnx(Slnx.Replace("  <", "<"), path, folder);
    }

    [Fact]
    public void SlnxEditsMatchRuntimeRegexOnEdgeCases()
    {
        (string Xml, string Path, string Folder)[] cases =
        [
            ("<Project Path=\"a>b.csproj\" />\n", "a>b.csproj", "f"),
            ("<Project Path=\"a.csproj\"\n", "a.csproj", "f"),
            ("<Project Path=\"a.csproj\" Path=\"b.csproj\" />\n", "b.csproj", "f"),
            ("<ProjectX Path=\"a.csproj\" />\n<Project_ Path=\"a.csproj\" />\n", "a.csproj", "f"),
            ("<Project-x Path=\"a.csproj\" />\n", "a.csproj", "f"),
            ("x<Project Path=\"a.csproj\" />\n  <Project Path=\"a.csproj\" />  \r\n<Project Path=\"a.csproj\" /><Project Path=\"a.csproj\" />", "a.csproj", "f"),
            ("<Folder Name=\"/f/\">", "a.csproj", "f"),
            ("<Folder Name=\"/f/\"></Folder><Folder Name=\"/f/\">  </Folder>", "a.csproj", "f"),
            ("<Folder Name=\"/f/\">\t \t</Folder>", "a.csproj", "f"),
            ("<Folder Name=\"/f/\"><Folder Name=\"/g/\">\n  </Folder>\n  </Folder>", "a.csproj", "f"),
            ("<Folder Name=\"/f/\" />\n<Folder Name=\"/F/\">\n</folder>", "a.csproj", "/f/"),
            ("<Folder Name=\"/f/\"\n", "a.csproj", "f"),
            ("<Folder Name=\"/" + Kelvin + "/\">\n</Folder>", "a.csproj", "k"),
            ("<Folder Name=\"/f/\">\n</Folder" + Nbsp + ">\n</Folder>", "a.csproj", "f"),
            ("<Solution>\n</Solution>\n", "a.csproj", "f"),
            ("", "a.csproj", "f"),
        ];
        foreach (var (xml, path, folder) in cases) AssertSlnx(xml, path, folder);
    }

    [Fact]
    public void SlnxEditsMatchRuntimeRegexOnRandomDocuments()
    {
        string[] tokens =
        [
            "<Project", "<project", "<Projects", "<Project_", "<Folder", "<folder", "<Folders", " Path", " path", " Name",
            " name", "=", " = ", "\t=" + Nbsp, "\"", "\"src/A.B.csproj\"", "\"SRC/a.b.csproj\"", "\"src/AxB.csproj\"",
            "\"/Tests/\"", "\"/tests/\"", "\"/a.b/\"", ">", "/>", " />", "/", "</Folder>", "</folder>", "</Folder >",
            "  ", "\t", "\n", "\r\n", "\r", LineSep, "<Solution>", "</Solution>", "x", "$1",
            "<Project Path=\"src/A.B.csproj\" />", "\n  <Folder Name=\"/Tests/\">", "\n  </Folder>\n",
        ];
        (string Path, string Folder)[] targets = [("src/A.B.csproj", "Tests"), ("src/AxB.csproj", "/a.b/"), ("SRC/A.B.CSPROJ", "tests")];
        var oracles = targets
            .Select(t => (t.Path, t.Folder, OldSlnxCheckRegex(t.Path), OldFolderRegex($"/{t.Folder.Trim('/')}/"), OldSlnxRemoveRegex(t.Path)))
            .ToArray();
        foreach (string xml in RandomDocs(98765, tokens, 4000, 16))
        {
            foreach (var (path, folder, check, folderRe, remove) in oracles)
                AssertSlnx(xml, path, folder, check, folderRe, remove);
        }
    }

    // ------------------------------------------------------------------ literal replacement without the replacement parser

    [Theory]
    [InlineData("a  b\t\tc", "[ \\t]+", " ", -1)]
    [InlineData("a  b\t\tc", "[ \\t]+", "", 1)]
    [InlineData("abc", "x*", "-", -1)]
    [InlineData("abc", "x*", "-", 2)]
    [InlineData("abc", "b", "_", 0)]
    [InlineData("", "x*", "-", -1)]
    [InlineData("<!-- a --><b/><!-- c -->", "<!--[\\s\\S]*?-->", "", -1)]
    public void ReplaceLiteralMatchesRegexReplace(string input, string pattern, string literal, int count)
    {
        var regex = new Regex(pattern);
        Assert.Equal(regex.Replace(input, literal, count), regex.ReplaceLiteral(input, literal, count));
    }
}
