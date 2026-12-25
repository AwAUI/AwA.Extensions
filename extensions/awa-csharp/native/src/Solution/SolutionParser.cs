// Port of src/solution/solutionParser.ts: pure, zero-dependency parsers for .slnx, .sln, .csproj/.fsproj/.vbproj,
// Directory.Build.props, Directory.Packages.props (Central Package Management), and global.json.
// The XML formats are parsed with the same regexes as the TS code so malformed input is tolerated identically.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace AwaCSharp;

/// <summary>A project listed in a solution.</summary>
public sealed record SolutionProjectEntry
{
    public string Name { get; init; } = "";
    public string RelativePath { get; init; } = "";
    public string FullPath { get; init; } = "";
    public string? FolderPath { get; init; }
    public string? Guid { get; init; }
    public string? TypeGuid { get; init; }
}

/// <summary>A solution folder (<c>Path</c> is <c>/a/b/</c> style).</summary>
public sealed record SolutionFolderEntry
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public string? Guid { get; init; }
}

/// <summary>A parsed .slnx or .sln.</summary>
public sealed record ParsedSolution
{
    /// <summary><c>slnx</c> | <c>sln</c>.</summary>
    public string Format { get; init; } = "slnx";
    public string FilePath { get; init; } = "";
    public string Name { get; init; } = "";
    public IReadOnlyList<SolutionFolderEntry> Folders { get; init; } = [];
    public IReadOnlyList<SolutionProjectEntry> Projects { get; init; } = [];
    public IReadOnlyList<string> Configurations { get; init; } = [];
    /// <summary>Solution items (loose files shown in solution folders).</summary>
    public IReadOnlyList<SolutionItemEntry> Items { get; init; } = [];
    /// <summary>For a solution filter (<c>.slnf</c>): the solution it filters.</summary>
    public string? BaseSolutionPath { get; init; }
    /// <summary>The file structural edits apply to: the filtered solution for a <c>.slnf</c>, else <see cref="FilePath"/>.</summary>
    public string EditPath => BaseSolutionPath ?? FilePath;
}

/// <summary>A file linked into a solution folder. <c>FolderPath</c> uses the <c>/a/b/</c> form.</summary>
public sealed record SolutionItemEntry(string FolderPath, string RelativePath, string FullPath);

/// <summary>A <c>&lt;PackageReference&gt;</c> with its resolved version.</summary>
public sealed record PackageReferenceInfo
{
    public string Id { get; init; } = "";
    public string? Version { get; init; }
    public string? VersionOverride { get; init; }
    public string? ResolvedVersion { get; init; }
    /// <summary><c>inline</c> | <c>override</c> | <c>cpm</c> | <c>global</c> | <c>unspecified</c>.</summary>
    public string VersionSource { get; init; } = "unspecified";
    public string? PrivateAssets { get; init; }
}

/// <summary>A <c>&lt;ProjectReference&gt;</c>.</summary>
public sealed record ProjectReferenceInfo
{
    public string RelativePath { get; init; } = "";
    public string FullPath { get; init; } = "";
    public string Name { get; init; } = "";
}

/// <summary>A parsed MSBuild project file.</summary>
public sealed record ParsedProject
{
    public string FilePath { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary><c>csharp</c> | <c>fsharp</c> | <c>vb</c> | <c>unknown</c>.</summary>
    public string Language { get; init; } = "unknown";
    public string? Sdk { get; init; }
    public IReadOnlyList<string> TargetFrameworks { get; init; } = [];
    public string RootNamespace { get; init; } = "";
    public string AssemblyName { get; init; } = "";
    public string OutputType { get; init; } = "Library";
    public string? LangVersion { get; init; }
    public string? Nullable { get; init; }
    public string? ImplicitUsings { get; init; }
    public bool IsTestProject { get; init; }
    public bool IsExecutable { get; init; }
    public IReadOnlyList<PackageReferenceInfo> PackageReferences { get; init; } = [];
    public IReadOnlyList<ProjectReferenceInfo> ProjectReferences { get; init; } = [];
    public string? DirectoryBuildPropsPath { get; init; }
    public string? DirectoryPackagesPropsPath { get; init; }
}

/// <summary>Selected properties of a Directory.Build.props.</summary>
public sealed record DirectoryBuildPropsInfo
{
    public string FilePath { get; init; } = "";
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>A <c>&lt;GlobalPackageReference&gt;</c> from Directory.Packages.props.</summary>
public sealed record GlobalPackageReferenceInfo(string Id, string? Version);

/// <summary>A parsed Directory.Packages.props (Central Package Management).</summary>
public sealed record DirectoryPackagesPropsInfo
{
    public string FilePath { get; init; } = "";
    public bool ManagePackageVersionsCentrally { get; init; }
    public IReadOnlyDictionary<string, string> PackageVersions { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public IReadOnlyList<GlobalPackageReferenceInfo> GlobalPackageReferences { get; init; } = [];
}

/// <summary>The <c>sdk</c> section of global.json.</summary>
public sealed record GlobalJsonInfo
{
    public string FilePath { get; init; } = "";
    public string? SdkVersion { get; init; }
    public string? RollForward { get; init; }
    public bool? AllowPrerelease { get; init; }
}

/// <summary>Parsers for solution, project and MSBuild props files (port of solutionParser.ts).</summary>
public static partial class SolutionParser
{
    public const string SolutionFolderTypeGuid = "2150E333-8FDC-42A3-9474-1A3956D46DE8";

    [GeneratedRegex(@"<!--[\s\S]*?-->")]
    private static partial Regex XmlCommentRegex();

    [GeneratedRegex(@"([A-Za-z_][A-Za-z0-9_.:-]*)\s*=\s*(?:""([^""]*)""|'([^']*)')")]
    private static partial Regex XmlAttributeRegex();

    [GeneratedRegex(@"<(/?)(Folder|Project|File|BuildType|Platform)\b([^>]*?)(/?)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlnxTokenRegex();

    [GeneratedRegex(@"^Project\(""\{([0-9A-Fa-f-]+)\}""\)\s*=\s*""([^""]+)"",\s*""([^""]+)"",\s*""\{([0-9A-Fa-f-]+)\}""", RegexOptions.Multiline)]
    private static partial Regex SlnProjectLineRegex();

    [GeneratedRegex(@"GlobalSection\(NestedProjects\)\s*=\s*preSolution([\s\S]*?)EndGlobalSection", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlnNestedSectionRegex();

    [GeneratedRegex(@"\{([0-9A-Fa-f-]+)\}\s*=\s*\{([0-9A-Fa-f-]+)\}")]
    private static partial Regex SlnNestedPairRegex();

    [GeneratedRegex(@"GlobalSection\(SolutionConfigurationPlatforms\)\s*=\s*preSolution([\s\S]*?)EndGlobalSection", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlnConfigSectionRegex();

    [GeneratedRegex(@"^\s*([^|\r\n=]+)\|[^=\r\n]+=", RegexOptions.Multiline)]
    private static partial Regex SlnConfigLineRegex();

    [GeneratedRegex(@"<PackageVersion\b([^>]*?)(?:/>|>([\s\S]*?)</PackageVersion>)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PackageVersionRegex();

    [GeneratedRegex(@"<GlobalPackageReference\b([^>]*?)(?:/>|>([\s\S]*?)</GlobalPackageReference>)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GlobalPackageReferenceRegex();

    [GeneratedRegex(@"<Project\b([^>]*)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectTagRegex();

    [GeneratedRegex(@"<Sdk\b([^>]*)/?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SdkElementRegex();

    [GeneratedRegex(@"<PackageReference\b([^>]*?)(?:/>|>([\s\S]*?)</PackageReference>)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PackageReferenceRegex();

    [GeneratedRegex(@"<ProjectReference\b([^>]*?)(?:/>|>([\s\S]*?)</ProjectReference>)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectReferenceRegex();

    [GeneratedRegex(@"tests?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TestProjectNameRegex();

    [GeneratedRegex(@"^(exe|winexe)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExecutableOutputTypeRegex();

    // ------------------------------------------------------------------ helpers

    internal static string StripXmlComments(string xml) => XmlCommentRegex().ReplaceLiteral(xml, "");

    internal static Dictionary<string, string> ParseXmlAttributes(string attrText)
    {
        var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in XmlAttributeRegex().Matches(attrText))
        {
            string value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : "";
            if (value.Contains('&', StringComparison.Ordinal)) value = System.Net.WebUtility.HtmlDecode(value);
            attrs[m.Groups[1].Value] = SolutionNodeCompat.JsTrim(value);
        }
        return attrs;
    }

    /// <summary>JS <c>attrs.A ?? attrs.B</c>: the first attribute that is present (even when empty).</summary>
    private static string? Attr(Dictionary<string, string> attrs, string name) => attrs.TryGetValue(name, out var v) ? v : null;

    private static string? Attr(Dictionary<string, string> attrs, string name, string fallbackName) =>
        Attr(attrs, name) ?? Attr(attrs, fallbackName);

    internal static string NormalizeRelPath(string raw)
    {
        string s = raw.Replace('\\', '/');
        if (s.StartsWith("./", StringComparison.Ordinal))
            s = s[2..];
        return SolutionNodeCompat.JsTrim(s);
    }

    private static string ProjectLanguageFromPath(string filePath) =>
        SolutionNodeCompat.Extname(filePath).ToLowerInvariant() switch
        {
            ".csproj" => "csharp",
            ".fsproj" => "fsharp",
            ".vbproj" => "vb",
            _ => "unknown",
        };

    /// <summary>
    /// Group 1 of every match of <c>new Regex($@"&lt;{Regex.Escape(tagName)}\b[^&gt;]*&gt;([\s\S]*?)&lt;/{Regex.Escape(tagName)}&gt;",
    /// IgnoreCase | CultureInvariant).Matches(xml)</c>, without constructing a regex at runtime.
    /// </summary>
    internal static List<string> MatchXmlTagContents(string xml, string tagName)
    {
        var contents = new List<string>();
        int pos = 0;
        while (true)
        {
            int lt = xml.IndexOf('<', pos);
            if (lt < 0) break;
            int afterName = lt + 1 + tagName.Length;
            if (!CiXmlScanner.MatchesAt(xml, lt + 1, tagName) || !CiXmlScanner.IsWordBoundary(xml, afterName))
            {
                pos = lt + 1;
                continue;
            }
            // [^>]*> can only end at the first '>'; if there is none (or no closing tag after it), no later
            // start position can match either.
            int gt = xml.IndexOf('>', afterName);
            if (gt < 0) break;
            int close = CiXmlScanner.IndexOfCloseTag(xml, gt + 1, tagName);
            if (close < 0) break;
            contents.Add(xml[(gt + 1)..close]);
            pos = close + tagName.Length + 3;
        }
        return contents;
    }

    internal static List<string> ExtractXmlTagValues(string xml, string tagName)
    {
        var values = new List<string>();
        foreach (string content in MatchXmlTagContents(xml, tagName))
        {
            string trimmed = SolutionNodeCompat.JsTrim(content);
            if (trimmed.Length > 0)
                values.Add(trimmed);
        }
        return values;
    }

    /// <summary>Despite the TS name, returns the <em>last</em> non-empty value (MSBuild "last wins").</summary>
    internal static string? ExtractFirstXmlTagValue(string xml, string tagName)
    {
        var vals = ExtractXmlTagValues(xml, tagName);
        return vals.Count > 0 ? vals[^1] : null;
    }

    private static string? Truthy(string? s) => string.IsNullOrEmpty(s) ? null : s;

    // ------------------------------------------------------------------ .slnx / .sln

    public static ParsedSolution ParseSlnx(string xmlContent, string slnxPath)
    {
        string clean = StripXmlComments(xmlContent);
        string slnDir = SolutionNodeCompat.Dirname(slnxPath);
        var folders = new List<SolutionFolderEntry>();
        var projects = new List<SolutionProjectEntry>();
        var configurations = new List<string> { "Debug", "Release" };
        var folderStack = new List<string>();
        var items = new List<SolutionItemEntry>();

        foreach (Match m in SlnxTokenRegex().Matches(clean))
        {
            bool isClose = m.Groups[1].Value == "/";
            string tag = m.Groups[2].Value.ToLowerInvariant();
            var attrs = ParseXmlAttributes(m.Groups[3].Value);
            bool isSelfClosing = m.Groups[4].Value == "/";

            if (tag == "folder")
            {
                if (isClose)
                {
                    if (folderStack.Count > 0)
                        folderStack.RemoveAt(folderStack.Count - 1);
                    continue;
                }
                string rawName = Attr(attrs, "Name", "name") ?? "";
                string cleanName = rawName.Trim('/');
                string fullFolderPath = rawName.StartsWith('/')
                    ? $"/{cleanName}/"
                    : folderStack.Count > 0
                        ? SolutionNodeCompat.PosixJoin(folderStack[^1], cleanName) + "/"
                        : $"/{cleanName}/";
                if (cleanName.Length > 0)
                    folders.Add(new SolutionFolderEntry { Name = cleanName, Path = fullFolderPath });
                if (!isSelfClosing)
                    folderStack.Add(fullFolderPath);
            }
            else if (tag == "project" && !isClose)
            {
                string? relRaw = Attr(attrs, "Path", "path");
                if (string.IsNullOrEmpty(relRaw))
                    continue;
                string relativePath = NormalizeRelPath(relRaw);
                projects.Add(new SolutionProjectEntry
                {
                    Name = SolutionNodeCompat.Basename(relativePath, SolutionNodeCompat.Extname(relativePath)),
                    RelativePath = relativePath,
                    FullPath = SolutionNodeCompat.Resolve(slnDir, relativePath),
                    FolderPath = folderStack.Count > 0 ? folderStack[^1] : null,
                });
            }
            else if (tag == "file" && !isClose && folderStack.Count > 0)
            {
                if (Attr(attrs, "Path", "path") is { Length: > 0 } file)
                    items.Add(SolutionItem(slnDir, folderStack[^1], file));
            }
            else if (tag == "buildtype" && !isClose)
            {
                string? cfgName = Attr(attrs, "Name", "name");
                if (!string.IsNullOrEmpty(cfgName) && !configurations.Contains(cfgName))
                    configurations.Add(cfgName);
            }
        }

        return new ParsedSolution
        {
            Format = "slnx",
            FilePath = slnxPath,
            Name = SolutionNodeCompat.Basename(slnxPath, SolutionNodeCompat.Extname(slnxPath)),
            Folders = folders,
            Projects = projects,
            Configurations = configurations,
            Items = items,
        };
    }

    private static SolutionItemEntry SolutionItem(string solutionDir, string folderPath, string rawPath)
    {
        string relative = NormalizeRelPath(rawPath);
        return new SolutionItemEntry(folderPath, relative, SolutionNodeCompat.Resolve(solutionDir, relative));
    }

    public static ParsedSolution ParseSln(string content, string slnPath)
    {
        string slnDir = SolutionNodeCompat.Dirname(slnPath);
        var rawFolders = new Dictionary<string, string>(StringComparer.Ordinal); // guid -> name (insertion ordered)
        var rawProjects = new List<(string TypeGuid, string Name, string RelativePath, string Guid)>();
        var nestedParents = new Dictionary<string, string>(StringComparer.Ordinal);
        var configurations = new List<string>();

        foreach (Match m in SlnProjectLineRegex().Matches(content))
        {
            string typeGuid = m.Groups[1].Value.ToUpperInvariant();
            string name = m.Groups[2].Value;
            string relPath = NormalizeRelPath(m.Groups[3].Value);
            string guid = m.Groups[4].Value.ToUpperInvariant();
            if (typeGuid == SolutionFolderTypeGuid)
                rawFolders[guid] = name;
            else
                rawProjects.Add((typeGuid, name, relPath, guid));
        }

        var nestedSection = SlnNestedSectionRegex().Match(content);
        if (nestedSection.Success)
        {
            foreach (Match m in SlnNestedPairRegex().Matches(nestedSection.Groups[1].Value))
                nestedParents[m.Groups[1].Value.ToUpperInvariant()] = m.Groups[2].Value.ToUpperInvariant();
        }

        var configSection = SlnConfigSectionRegex().Match(content);
        if (configSection.Success)
        {
            foreach (Match m in SlnConfigLineRegex().Matches(configSection.Groups[1].Value))
            {
                string cfg = SolutionNodeCompat.JsTrim(m.Groups[1].Value);
                if (cfg.Length > 0 && !configurations.Contains(cfg))
                    configurations.Add(cfg);
            }
        }
        if (configurations.Count == 0)
        {
            configurations.Add("Debug");
            configurations.Add("Release");
        }

        string? BuildFolderPath(string guid)
        {
            var chain = new List<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            string? cur = guid;
            while (!string.IsNullOrEmpty(cur) && visited.Add(cur))
            {
                if (!rawFolders.TryGetValue(cur, out var folderName))
                    break;
                chain.Insert(0, folderName);
                cur = nestedParents.GetValueOrDefault(cur);
            }
            return chain.Count > 0 ? $"/{string.Join('/', chain)}/" : null;
        }

        var folders = new List<SolutionFolderEntry>();
        foreach (var (guid, name) in rawFolders)
        {
            folders.Add(new SolutionFolderEntry
            {
                Name = name,
                Path = BuildFolderPath(guid) ?? $"/{name}/",
                Guid = guid,
            });
        }

        var items = new List<SolutionItemEntry>();
        string? itemsFolder = null;
        bool inItems = false;
        foreach (string rawLine in content.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (SlnProjectLineRegex().Match(rawLine) is { Success: true } header)
                itemsFolder = BuildFolderPath(header.Groups[4].Value.ToUpperInvariant());
            else if (line.StartsWith("ProjectSection(SolutionItems)", StringComparison.OrdinalIgnoreCase))
                inItems = true;
            else if (line.Equals("EndProjectSection", StringComparison.OrdinalIgnoreCase))
                inItems = false;
            else if (inItems && itemsFolder is not null && line.IndexOf('=') is > 0 and var eq)
                items.Add(SolutionItem(slnDir, itemsFolder, line[..eq].Trim()));
        }

        var projects = new List<SolutionProjectEntry>();
        foreach (var p in rawProjects)
        {
            string? parentGuid = nestedParents.GetValueOrDefault(p.Guid);
            projects.Add(new SolutionProjectEntry
            {
                Name = p.Name,
                RelativePath = p.RelativePath,
                FullPath = SolutionNodeCompat.Resolve(slnDir, p.RelativePath),
                FolderPath = !string.IsNullOrEmpty(parentGuid) ? BuildFolderPath(parentGuid) : null,
                Guid = p.Guid,
                TypeGuid = p.TypeGuid,
            });
        }

        return new ParsedSolution
        {
            Format = "sln",
            FilePath = slnPath,
            Name = SolutionNodeCompat.Basename(slnPath, SolutionNodeCompat.Extname(slnPath)),
            Folders = folders,
            Projects = projects,
            Configurations = configurations,
            Items = items,
        };
    }

    // ------------------------------------------------------------------ props / global.json

    private static readonly string[] BuildPropKeys =
    [
        "TargetFramework",
        "TargetFrameworks",
        "LangVersion",
        "Nullable",
        "ImplicitUsings",
        "RootNamespace",
        "Authors",
        "Company",
        "TreatWarningsAsErrors",
        "ManagePackageVersionsCentrally",
    ];

    public static DirectoryBuildPropsInfo ParseDirectoryBuildProps(string xmlContent, string filePath)
    {
        string clean = StripXmlComments(xmlContent);
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in BuildPropKeys)
        {
            string? val = ExtractFirstXmlTagValue(clean, key);
            if (val is not null)
                properties[key] = val;
        }
        return new DirectoryBuildPropsInfo { FilePath = filePath, Properties = properties };
    }

    public static DirectoryPackagesPropsInfo ParseDirectoryPackagesProps(string xmlContent, string filePath)
    {
        string clean = StripXmlComments(xmlContent);
        string? manageRaw = ExtractFirstXmlTagValue(clean, "ManagePackageVersionsCentrally");
        bool manage = manageRaw is null || manageRaw.ToLowerInvariant() != "false";

        var packageVersions = new Dictionary<string, string>(StringComparer.Ordinal);
        var globalPackageReferences = new List<GlobalPackageReferenceInfo>();

        foreach (Match m in PackageVersionRegex().Matches(clean))
        {
            var attrs = ParseXmlAttributes(m.Groups[1].Value);
            string? id = Attr(attrs, "Include", "Update");
            string? ver = Attr(attrs, "Version") ?? BodyTagValue(m.Groups[2], "Version");
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(ver))
                packageVersions[id] = ver;
        }

        foreach (Match m in GlobalPackageReferenceRegex().Matches(clean))
        {
            var attrs = ParseXmlAttributes(m.Groups[1].Value);
            string? id = Attr(attrs, "Include");
            string? ver = Attr(attrs, "Version") ?? BodyTagValue(m.Groups[2], "Version");
            if (!string.IsNullOrEmpty(id))
                globalPackageReferences.Add(new GlobalPackageReferenceInfo(id, ver));
        }

        return new DirectoryPackagesPropsInfo
        {
            FilePath = filePath,
            ManagePackageVersionsCentrally = manage,
            PackageVersions = packageVersions,
            GlobalPackageReferences = globalPackageReferences,
        };
    }

    /// <summary>JS <c>m[2] ? extractFirstXmlTagValue(m[2], tag) : null</c>.</summary>
    private static string? BodyTagValue(Group body, string tagName) =>
        body.Success && body.Value.Length > 0 ? ExtractFirstXmlTagValue(body.Value, tagName) : null;

    public static GlobalJsonInfo ParseGlobalJson(string jsonContent, string filePath)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonContent);
            var sdk = SolutionNodeCompat.Prop(doc.RootElement, "sdk");
            var version = SolutionNodeCompat.Prop(sdk, "version");
            var rollForward = SolutionNodeCompat.Prop(sdk, "rollForward");
            var allowPrerelease = SolutionNodeCompat.Prop(sdk, "allowPrerelease");
            return new GlobalJsonInfo
            {
                FilePath = filePath,
                SdkVersion = version is { ValueKind: JsonValueKind.String } v ? v.GetString() : null,
                RollForward = rollForward is { ValueKind: JsonValueKind.String } r ? r.GetString() : null,
                AllowPrerelease = allowPrerelease?.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null,
                },
            };
        }
        catch (JsonException)
        {
            return new GlobalJsonInfo { FilePath = filePath };
        }
    }

    // ------------------------------------------------------------------ project files

    private static readonly HashSet<string> TestPackageIds = new(StringComparer.Ordinal)
    {
        "xunit", "xunit.v3", "xunit.v3.core", "xunit.v3.mtp-v2", "xunit.core", "nunit", "mstest", "mstest.testframework", "microsoft.net.test.sdk",
    };

    public static ParsedProject ParseCsproj(
        string xmlContent,
        string projectFilePath,
        DirectoryBuildPropsInfo? inheritedBuildProps = null,
        DirectoryPackagesPropsInfo? cpmProps = null)
    {
        string clean = StripXmlComments(xmlContent);
        string projDir = SolutionNodeCompat.Dirname(projectFilePath);
        string fileBaseName = SolutionNodeCompat.Basename(projectFilePath, SolutionNodeCompat.Extname(projectFilePath));

        var projectTagMatch = ProjectTagRegex().Match(clean);
        string? sdk = projectTagMatch.Success ? Attr(ParseXmlAttributes(projectTagMatch.Groups[1].Value), "Sdk") : null;
        if (string.IsNullOrEmpty(sdk))
        {
            var sdkElem = SdkElementRegex().Match(clean);
            if (sdkElem.Success)
                sdk = Attr(ParseXmlAttributes(sdkElem.Groups[1].Value), "Name");
        }

        IReadOnlyDictionary<string, string> buildDefaults = inheritedBuildProps?.Properties ?? new Dictionary<string, string>();
        string tfmsRaw = ExtractFirstXmlTagValue(clean, "TargetFrameworks")
            ?? ExtractFirstXmlTagValue(clean, "TargetFramework")
            ?? buildDefaults.GetValueOrDefault("TargetFrameworks")
            ?? buildDefaults.GetValueOrDefault("TargetFramework")
            ?? "";

        var targetFrameworks = tfmsRaw
            .Split(';')
            .Select(SolutionNodeCompat.JsTrim)
            .Where(s => s.Length > 0 && !s.StartsWith("$(", StringComparison.Ordinal))
            .ToList();

        string assemblyName = ExtractFirstXmlTagValue(clean, "AssemblyName") ?? fileBaseName;
        string rootNamespace = ExtractFirstXmlTagValue(clean, "RootNamespace")
            ?? buildDefaults.GetValueOrDefault("RootNamespace")
            ?? assemblyName;
        bool sdkIsWeb = !string.IsNullOrEmpty(sdk) && sdk.ToLowerInvariant().Contains("web", StringComparison.Ordinal);
        string outputType = ExtractFirstXmlTagValue(clean, "OutputType") ?? (sdkIsWeb ? "Exe" : "Library");
        string? langVersion = ExtractFirstXmlTagValue(clean, "LangVersion") ?? buildDefaults.GetValueOrDefault("LangVersion");
        string? nullable = ExtractFirstXmlTagValue(clean, "Nullable") ?? buildDefaults.GetValueOrDefault("Nullable");
        string? implicitUsings = ExtractFirstXmlTagValue(clean, "ImplicitUsings") ?? buildDefaults.GetValueOrDefault("ImplicitUsings");
        string? isTestRaw = ExtractFirstXmlTagValue(clean, "IsTestProject");

        // Case-insensitive CPM package resolution.
        var cpmMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (cpmProps is { ManagePackageVersionsCentrally: true })
        {
            foreach (var (k, v) in cpmProps.PackageVersions)
                cpmMap[k.ToLowerInvariant()] = v;
        }

        var packageReferences = new List<PackageReferenceInfo>();
        var seenPkgIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in PackageReferenceRegex().Matches(clean))
        {
            var attrs = ParseXmlAttributes(m.Groups[1].Value);
            var body = m.Groups[2];
            string? id = Attr(attrs, "Include", "Update");
            if (string.IsNullOrEmpty(id))
                continue;
            string? inlineVer = Attr(attrs, "Version") ?? BodyTagValue(body, "Version");
            string? verOverride = Attr(attrs, "VersionOverride") ?? BodyTagValue(body, "VersionOverride");
            string? privateAssets = Attr(attrs, "PrivateAssets") ?? BodyTagValue(body, "PrivateAssets");

            string? resolvedVersion = null;
            string versionSource = "unspecified";
            if (Truthy(verOverride) is { } ov)
            {
                resolvedVersion = ov;
                versionSource = "override";
            }
            else if (Truthy(inlineVer) is { } iv)
            {
                resolvedVersion = iv;
                versionSource = "inline";
            }
            else if (cpmMap.TryGetValue(id.ToLowerInvariant(), out var cpmVer))
            {
                resolvedVersion = cpmVer;
                versionSource = "cpm";
            }

            seenPkgIds.Add(id.ToLowerInvariant());
            packageReferences.Add(new PackageReferenceInfo
            {
                Id = id,
                Version = inlineVer,
                VersionOverride = verOverride,
                ResolvedVersion = resolvedVersion,
                VersionSource = versionSource,
                PrivateAssets = privateAssets,
            });
        }

        // Global package references from Directory.Packages.props.
        if (cpmProps is not null)
        {
            foreach (var gpr in cpmProps.GlobalPackageReferences)
            {
                if (!seenPkgIds.Contains(gpr.Id.ToLowerInvariant()))
                {
                    packageReferences.Add(new PackageReferenceInfo
                    {
                        Id = gpr.Id,
                        Version = gpr.Version,
                        VersionOverride = null,
                        ResolvedVersion = gpr.Version,
                        VersionSource = "global",
                        PrivateAssets = "All",
                    });
                }
            }
        }

        var projectReferences = new List<ProjectReferenceInfo>();
        foreach (Match m in ProjectReferenceRegex().Matches(clean))
        {
            var attrs = ParseXmlAttributes(m.Groups[1].Value);
            string? inc = Attr(attrs, "Include");
            if (string.IsNullOrEmpty(inc))
                continue;
            string rel = NormalizeRelPath(inc);
            projectReferences.Add(new ProjectReferenceInfo
            {
                RelativePath = rel,
                FullPath = SolutionNodeCompat.Resolve(projDir, rel),
                Name = SolutionNodeCompat.Basename(rel, SolutionNodeCompat.Extname(rel)),
            });
        }

        bool hasTestPackage = packageReferences.Any(p => TestPackageIds.Contains(p.Id.ToLowerInvariant()));
        bool isTestProject = isTestRaw is not null
            ? isTestRaw.ToLowerInvariant() == "true"
            : hasTestPackage || TestProjectNameRegex().IsMatch(fileBaseName);
        bool isExecutable = ExecutableOutputTypeRegex().IsMatch(outputType) || sdkIsWeb;

        return new ParsedProject
        {
            FilePath = projectFilePath,
            Name = fileBaseName,
            Language = ProjectLanguageFromPath(projectFilePath),
            Sdk = sdk,
            TargetFrameworks = targetFrameworks,
            RootNamespace = rootNamespace,
            AssemblyName = assemblyName,
            OutputType = outputType,
            LangVersion = langVersion,
            Nullable = nullable,
            ImplicitUsings = implicitUsings,
            IsTestProject = isTestProject,
            IsExecutable = isExecutable,
            PackageReferences = packageReferences,
            ProjectReferences = projectReferences,
            DirectoryBuildPropsPath = inheritedBuildProps?.FilePath,
            DirectoryPackagesPropsPath = cpmProps?.FilePath,
        };
    }
}

/// <summary>
/// Node.js <c>path</c> / JS runtime semantics the solution modules rely on (path.resolve/dirname/basename/extname/
/// relative/posix.join, <c>String.prototype.trim</c>, <c>localeCompare</c>, <c>Object.entries</c> over JSON).
/// </summary>
internal static class SolutionNodeCompat
{
    private static readonly char[] JsWhitespace =
    [
        '\t', '\n', '\v', '\f', '\r', ' ', '\u00a0', '\u1680', '\u2000', '\u2001', '\u2002', '\u2003', '\u2004',
        '\u2005', '\u2006', '\u2007', '\u2008', '\u2009', '\u200a', '\u2028', '\u2029', '\u202f', '\u205f', '\u3000', '\ufeff',
    ];

    public static bool IsJsWhitespace(char c) => Array.IndexOf(JsWhitespace, c) >= 0;

    public static string JsTrim(string s) => s.Trim(JsWhitespace);

    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsSep(char c) => c == '/' || (OperatingSystem.IsWindows() && c == '\\');

    private static string TrimTrailingSeparators(string p)
    {
        int end = p.Length;
        while (end > 1 && IsSep(p[end - 1]))
            end--;
        string trimmed = p[..end];
        // Keep "C:\" style roots intact.
        string? root = Path.GetPathRoot(p);
        return !string.IsNullOrEmpty(root) && root.Length > trimmed.Length ? root : trimmed;
    }

    /// <summary>node <c>path.resolve(...segments)</c>: absolute, normalized, no trailing separator (except root).</summary>
    public static string Resolve(params string[] segments)
    {
        string acc = Directory.GetCurrentDirectory();
        foreach (string s in segments)
        {
            if (!string.IsNullOrEmpty(s))
                acc = Path.Combine(acc, s);
        }
        return TrimTrailingSeparators(Path.GetFullPath(acc));
    }

    /// <summary>node <c>path.dirname</c>.</summary>
    public static string Dirname(string p)
    {
        if (p.Length == 0)
            return ".";
        string trimmed = TrimTrailingSeparators(p);
        string? dir = Path.GetDirectoryName(trimmed);
        if (dir is null)
            return Path.GetPathRoot(trimmed) is { Length: > 0 } root ? root : ".";
        return dir.Length == 0 ? "." : dir;
    }

    /// <summary>node <c>path.basename(p, ext)</c>.</summary>
    public static string Basename(string p, string? ext = null)
    {
        string trimmed = p.Length > 1 ? TrimTrailingSeparators(p) : p;
        int idx = trimmed.Length - 1;
        while (idx >= 0 && !IsSep(trimmed[idx]))
            idx--;
        string b = trimmed[(idx + 1)..];
        if (!string.IsNullOrEmpty(ext) && b.Length > ext.Length && b.EndsWith(ext, StringComparison.Ordinal))
            b = b[..^ext.Length];
        return b;
    }

    /// <summary>node <c>path.extname</c>.</summary>
    public static string Extname(string p)
    {
        string b = Basename(p);
        int dot = b.LastIndexOf('.');
        if (dot <= 0)
            return "";
        // "..", "..." etc. (only dots before) have no extension.
        bool allDotsBefore = true;
        for (int i = 0; i < dot; i++)
        {
            if (b[i] != '.')
            {
                allDotsBefore = false;
                break;
            }
        }
        return allDotsBefore && dot == b.Length - 1 ? "" : b[dot..];
    }

    /// <summary>node <c>path.join</c> (normalized; absolute results are fully normalized).</summary>
    public static string Join(params string[] parts)
    {
        string joined = Path.Join(parts);
        if (joined.Length == 0)
            return ".";
        return Path.IsPathRooted(joined) ? Path.GetFullPath(joined) : joined;
    }

    /// <summary>node <c>path.relative(from, to)</c>; "" when equal.</summary>
    public static string Relative(string from, string to)
    {
        string a = Resolve(from);
        string b = Resolve(to);
        if (string.Equals(a, b, PathComparison))
            return "";
        string rootA = Path.GetPathRoot(a) ?? "";
        string rootB = Path.GetPathRoot(b) ?? "";
        if (!string.Equals(rootA, rootB, PathComparison))
            return b;
        var sa = a[rootA.Length..].Split(IsSepArray(), StringSplitOptions.RemoveEmptyEntries);
        var sb = b[rootB.Length..].Split(IsSepArray(), StringSplitOptions.RemoveEmptyEntries);
        int common = 0;
        while (common < sa.Length && common < sb.Length && string.Equals(sa[common], sb[common], PathComparison))
            common++;
        var parts = new List<string>();
        for (int i = common; i < sa.Length; i++)
            parts.Add("..");
        for (int i = common; i < sb.Length; i++)
            parts.Add(sb[i]);
        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    private static char[] IsSepArray() => OperatingSystem.IsWindows() ? ['/', '\\'] : ['/'];

    /// <summary>node <c>path.posix.join</c>.</summary>
    public static string PosixJoin(params string[] parts)
    {
        string joined = string.Join('/', parts.Where(p => p.Length > 0));
        return joined.Length == 0 ? "." : PosixNormalize(joined);
    }

    /// <summary>node <c>path.posix.normalize</c>.</summary>
    public static string PosixNormalize(string path)
    {
        if (path.Length == 0)
            return ".";
        bool isAbsolute = path[0] == '/';
        bool trailing = path[^1] == '/';
        var stack = new List<string>();
        foreach (string seg in path.Split('/'))
        {
            if (seg.Length == 0 || seg == ".")
                continue;
            if (seg == "..")
            {
                if (stack.Count > 0 && stack[^1] != "..")
                    stack.RemoveAt(stack.Count - 1);
                else if (!isAbsolute)
                    stack.Add("..");
                continue;
            }
            stack.Add(seg);
        }
        string result = string.Join('/', stack);
        if (result.Length == 0 && !isAbsolute)
            result = ".";
        if (result.Length > 0 && trailing)
            result += "/";
        return isAbsolute ? "/" + result : result;
    }

    // ------------------------------------------------------------------ localeCompare approximation

    // ICU root collation orders punctuation before digits before letters; letters compare case-insensitively first
    // and lowercase sorts before uppercase on ties. InvariantGlobalization makes culture compares ordinal, so the
    // relevant subset is emulated here.
    private const string PunctuationOrder = " _-,;:!?.'\"()[]{}@*/\\&#%`^+<=>|~$";

    private static (int Class, int Weight) PrimaryKey(char c)
    {
        if (char.IsDigit(c))
            return (2, c);
        if (char.IsLetter(c))
            return (3, char.ToLowerInvariant(c));
        int p = PunctuationOrder.IndexOf(c);
        return p >= 0 ? (0, p) : (1, c);
    }

    public static int LocaleCompare(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            var ka = PrimaryKey(a[i]);
            var kb = PrimaryKey(b[i]);
            if (ka.Class != kb.Class)
                return ka.Class < kb.Class ? -1 : 1;
            if (ka.Weight != kb.Weight)
                return ka.Weight < kb.Weight ? -1 : 1;
        }
        if (a.Length != b.Length)
            return a.Length < b.Length ? -1 : 1;
        for (int i = 0; i < n; i++)
        {
            if (a[i] == b[i])
                continue;
            if (char.IsLower(a[i]) && char.IsUpper(b[i]))
                return -1;
            if (char.IsUpper(a[i]) && char.IsLower(b[i]))
                return 1;
            return a[i] < b[i] ? -1 : 1;
        }
        return 0;
    }

    public static readonly IComparer<string> LocaleComparer = Comparer<string>.Create(LocaleCompare);

    // ------------------------------------------------------------------ JSON as JS values

    /// <summary><c>obj?.name</c>: the (last) property value when <paramref name="obj"/> is a JSON object.</summary>
    public static JsonElement? Prop(JsonElement? obj, string name) =>
        obj is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;

    /// <summary>JS <c>Object.entries</c>/<c>Object.keys</c> order: array-index keys ascending, then insertion order; duplicate keys keep the first position and the last value.</summary>
    public static List<KeyValuePair<string, JsonElement>> Entries(JsonElement? value)
    {
        var result = new List<KeyValuePair<string, JsonElement>>();
        if (value is not { } v)
            return result;
        if (v.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var item in v.EnumerateArray())
                result.Add(new(i++.ToString(System.Globalization.CultureInfo.InvariantCulture), item));
            return result;
        }
        if (v.ValueKind != JsonValueKind.Object)
            return result;

        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var prop in v.EnumerateObject())
        {
            if (index.TryGetValue(prop.Name, out int at))
            {
                result[at] = new(prop.Name, prop.Value);
            }
            else
            {
                index[prop.Name] = result.Count;
                result.Add(new(prop.Name, prop.Value));
            }
        }
        if (result.Any(e => IsArrayIndexKey(e.Key)))
        {
            var integerKeys = result.Where(e => IsArrayIndexKey(e.Key)).OrderBy(e => uint.Parse(e.Key, System.Globalization.CultureInfo.InvariantCulture));
            result = [.. integerKeys, .. result.Where(e => !IsArrayIndexKey(e.Key))];
        }
        return result;
    }

    private static bool IsArrayIndexKey(string key)
    {
        if (key.Length == 0 || key.Length > 10 || (key.Length > 1 && key[0] == '0'))
            return false;
        foreach (char c in key)
        {
            if (c is < '0' or > '9')
                return false;
        }
        return ulong.Parse(key, System.Globalization.CultureInfo.InvariantCulture) < uint.MaxValue;
    }

    /// <summary>JS truthiness of a JSON value (undefined → false).</summary>
    public static bool Truthy(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.String => value.Value.GetString()!.Length > 0,
        JsonValueKind.Number => value.Value.GetDouble() is var d && d != 0 && !double.IsNaN(d),
        JsonValueKind.Object or JsonValueKind.Array => true,
        _ => false,
    };

    /// <summary>JS <c>String(value)</c> for a JSON value.</summary>
    public static string JsString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Number => FormatJsNumber(value.GetDouble()),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        JsonValueKind.Object => "[object Object]",
        JsonValueKind.Array => string.Join(',', value.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? "" : JsString(e))),
        _ => "",
    };

    private static string FormatJsNumber(double d)
    {
        if (double.IsNaN(d))
            return "NaN";
        if (double.IsInfinity(d))
            return d > 0 ? "Infinity" : "-Infinity";
        if (d == Math.Floor(d) && Math.Abs(d) < 1e21)
            return d.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        return d.ToString("R", System.Globalization.CultureInfo.InvariantCulture).Replace("E", "e", StringComparison.Ordinal);
    }

    /// <summary>JS-like rendering of a JSON parse failure (<c>String(err)</c> of a SyntaxError).</summary>
    public static string SyntaxError(JsonException ex) => $"SyntaxError: {ex.Message}";

    public static double MtimeMs(string path) =>
        (File.GetLastWriteTimeUtc(path) - DateTime.UnixEpoch).TotalMilliseconds;
}
