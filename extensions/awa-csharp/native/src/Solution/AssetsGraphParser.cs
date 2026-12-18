// Port of src/solution/assetsGraphParser.ts: deep MSBuild obj/project.assets.json dependency graph & analyzer parser.
// Extracts per-TFM frameworks, direct & transitive NuGet package dependency trees, project references,
// Roslyn analyzers, and restore health status.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace AwaCSharp;

/// <summary>A <c>frameworkReferences</c> entry (e.g. Microsoft.NETCore.App).</summary>
public sealed record FrameworkDependencyInfo(string Name, string? PrivateAssets);

/// <summary>A NuGet package node in the per-TFM dependency tree.</summary>
public sealed record PackageDependencyNode
{
    public string Id { get; init; } = "";
    public string Version { get; init; } = "";
    public bool IsDirect { get; init; }
    public string? RequestedRange { get; init; }
    public IReadOnlyList<PackageDependencyNode> Dependencies { get; init; } = [];
    public int AnalyzerCount { get; init; }
}

/// <summary>A project-to-project reference in project.assets.json.</summary>
public sealed record ProjectGraphReference
{
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public bool IsDirect { get; init; }
    public string? MsbuildProject { get; init; }
    public string? FullPath { get; init; }
}

/// <summary>A Roslyn analyzer assembly shipped by a package.</summary>
public sealed record AnalyzerReferenceInfo
{
    public string PackageId { get; init; } = "";
    public string PackageVersion { get; init; } = "";
    public string AssemblyName { get; init; } = "";
    public string RelativePath { get; init; } = "";
    public string? FullPath { get; init; }
}

/// <summary>Flat package entry of a target (TS inline type in <c>allPackages</c>).</summary>
public sealed record AssetsPackageEntry
{
    public string Id { get; init; } = "";
    public string Version { get; init; } = "";
    public bool IsDirect { get; init; }
    public IReadOnlyList<string> DependencyIds { get; init; } = [];
}

/// <summary>The dependency graph of one target (TFM or TFM/RID).</summary>
public sealed record TargetFrameworkAssetsGraph
{
    public string TargetFramework { get; init; } = "";
    public IReadOnlyList<FrameworkDependencyInfo> Frameworks { get; init; } = [];
    public IReadOnlyList<PackageDependencyNode> DirectPackages { get; init; } = [];
    public IReadOnlyList<AssetsPackageEntry> AllPackages { get; init; } = [];
    public IReadOnlyList<ProjectGraphReference> ProjectReferences { get; init; } = [];
    public IReadOnlyList<AnalyzerReferenceInfo> Analyzers { get; init; } = [];
}

/// <summary>Parsed project.assets.json plus restore health.</summary>
public sealed record ProjectAssetsGraph
{
    public string ProjectFilePath { get; init; } = "";
    public string AssetsFilePath { get; init; } = "";
    /// <summary>RestoreHealthStatus: <c>restored</c> | <c>stale</c> | <c>missing</c> | <c>corrupt</c>.</summary>
    public string RestoreStatus { get; init; } = "restored";
    public string RestoreMessage { get; init; } = "";
    public double? FormatVersion { get; init; }
    public string? SdkAnalysisLevel { get; init; }
    public IReadOnlyList<string> PackageFolders { get; init; } = [];
    public IReadOnlyList<string> Sources { get; init; } = [];
    public IReadOnlyDictionary<string, TargetFrameworkAssetsGraph> Targets { get; init; } = new Dictionary<string, TargetFrameworkAssetsGraph>(StringComparer.Ordinal);
    public IReadOnlyList<string> TargetFrameworks { get; init; } = [];
}

/// <summary>project.assets.json parsing (port of assetsGraphParser.ts).</summary>
public static partial class AssetsGraphParser
{
    [GeneratedRegex(@"^([^\s>=<]+)(?:\s+([^\n\r  ]+))?$")]
    private static partial Regex DirectDependencyRegex();

    [GeneratedRegex(@"^analyzers/dotnet/[^/]+\.dll$")]
    private static partial Regex DotnetRootAnalyzerRegex();

    [GeneratedRegex(@"^analyzers/[^/]+\.dll$")]
    private static partial Regex RootAnalyzerRegex();

    private sealed record PackageRecord(string Key, string Id, string Version, JsonElement? Entry);

    private static (string Id, string Version) SplitPackageKey(string key)
    {
        int slash = key.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? (key, "") : (key[..slash], key[(slash + 1)..]);
    }

    private static Dictionary<string, string?> ParseDirectDependencyIds(JsonElement? groupEntries)
    {
        var direct = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (groupEntries is not { ValueKind: JsonValueKind.Array } arr)
            return direct;
        foreach (var raw in arr.EnumerateArray())
        {
            if (raw.ValueKind != JsonValueKind.String)
                continue;
            string trimmed = SolutionNodeCompat.JsTrim(raw.GetString()!);
            if (trimmed.Length == 0)
                continue;
            var m = DirectDependencyRegex().Match(trimmed);
            if (m.Success)
                direct[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Success ? SolutionNodeCompat.JsTrim(m.Groups[2].Value) : null;
        }
        return direct;
    }

    private static List<AnalyzerReferenceInfo> ExtractAnalyzersForLibrary(
        string id, string version, JsonElement? lib, IReadOnlyList<string> packageFolders)
    {
        var results = new List<AnalyzerReferenceInfo>();
        if (SolutionNodeCompat.Prop(lib, "files") is not { ValueKind: JsonValueKind.Array } files)
            return results;
        string pkgRel = SolutionNodeCompat.Prop(lib, "path") is { ValueKind: JsonValueKind.String } p
            ? p.GetString()!
            : $"{id.ToLowerInvariant()}/{version.ToLowerInvariant()}";

        foreach (var rawFile in files.EnumerateArray())
        {
            if (rawFile.ValueKind != JsonValueKind.String)
                continue;
            string normalized = rawFile.GetString()!.Replace('\\', '/');
            string lower = normalized.ToLowerInvariant();
            if (!lower.EndsWith(".dll", StringComparison.Ordinal))
                continue;
            bool isCSharpOrCommonAnalyzer =
                lower.StartsWith("analyzers/dotnet/cs/", StringComparison.Ordinal)
                || DotnetRootAnalyzerRegex().IsMatch(lower)
                || RootAnalyzerRegex().IsMatch(lower);
            if (!isCSharpOrCommonAnalyzer)
                continue;

            string? fullPath = null;
            foreach (string folder in packageFolders)
            {
                string candidate = SolutionNodeCompat.Join(folder, pkgRel, normalized);
                if (Path.Exists(candidate))
                {
                    fullPath = candidate;
                    break;
                }
            }

            results.Add(new AnalyzerReferenceInfo
            {
                PackageId = id,
                PackageVersion = version,
                AssemblyName = SolutionNodeCompat.Basename(normalized, ".dll"),
                RelativePath = normalized,
                FullPath = fullPath,
            });
        }
        return results;
    }

    private static ProjectAssetsGraph Empty(string projectFilePath, string assetsFilePath, string status, string message) => new()
    {
        ProjectFilePath = projectFilePath,
        AssetsFilePath = assetsFilePath,
        RestoreStatus = status,
        RestoreMessage = message,
    };

    public static ProjectAssetsGraph ParseProjectAssetsJson(
        string rawJson,
        string projectFilePath,
        string? assetsFilePath = null,
        string restoreStatus = "restored",
        string restoreMessage = "Restored")
    {
        string projDir = SolutionNodeCompat.Dirname(SolutionNodeCompat.Resolve(projectFilePath));
        string resolvedAssets = assetsFilePath ?? SolutionNodeCompat.Join(projDir, "obj", "project.assets.json");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawJson, new JsonDocumentOptions { MaxDepth = 256 });
        }
        catch (JsonException ex)
        {
            return Empty(projectFilePath, resolvedAssets, "corrupt", $"Malformed project.assets.json: {SolutionNodeCompat.SyntaxError(ex)}");
        }

        using (doc)
        {
            var parsed = doc.RootElement;
            var project = SolutionNodeCompat.Prop(parsed, "project");
            var restore = SolutionNodeCompat.Prop(project, "restore");
            var packageFolders = SolutionNodeCompat.Entries(SolutionNodeCompat.Prop(parsed, "packageFolders")).Select(e => e.Key).ToList();
            var sources = SolutionNodeCompat.Entries(SolutionNodeCompat.Prop(restore, "sources")).Select(e => e.Key).ToList();
            var libraries = SolutionNodeCompat.Prop(parsed, "libraries");
            var rawTargets = SolutionNodeCompat.Prop(parsed, "targets");
            var rawFrameworks = SolutionNodeCompat.Prop(project, "frameworks");
            var depGroups = SolutionNodeCompat.Prop(parsed, "projectFileDependencyGroups");

            var targets = new Dictionary<string, TargetFrameworkAssetsGraph>(StringComparer.Ordinal);

            foreach (var (tfmKey, targetEntries) in SolutionNodeCompat.Entries(rawTargets))
            {
                // Strip RID suffix (e.g. "net11.0/osx-arm64") when looking up frameworkReferences/depGroups.
                string baseTfm = tfmKey.Split('/')[0];
                var directMap = ParseDirectDependencyIds(NonNullish(SolutionNodeCompat.Prop(depGroups, tfmKey)) ?? SolutionNodeCompat.Prop(depGroups, baseTfm));
                var fwCfg = NonNullish(SolutionNodeCompat.Prop(rawFrameworks, tfmKey)) ?? SolutionNodeCompat.Prop(rawFrameworks, baseTfm);

                // Also include explicit project.frameworks[tfm].dependencies as direct.
                var fwDeps = SolutionNodeCompat.Prop(fwCfg, "dependencies");
                if (SolutionNodeCompat.Truthy(fwDeps))
                {
                    foreach (var (depId, depMeta) in SolutionNodeCompat.Entries(fwDeps))
                    {
                        if (!directMap.ContainsKey(depId.ToLowerInvariant()))
                            directMap[depId.ToLowerInvariant()] = SolutionNodeCompat.Prop(depMeta, "version") is { ValueKind: JsonValueKind.String } dv ? dv.GetString() : null;
                    }
                }

                var frameworks = SolutionNodeCompat.Entries(SolutionNodeCompat.Prop(fwCfg, "frameworkReferences"))
                    .Select(e => new FrameworkDependencyInfo(
                        e.Key,
                        SolutionNodeCompat.Prop(e.Value, "privateAssets") is { ValueKind: JsonValueKind.String } pa ? pa.GetString() : null))
                    .OrderBy(f => f.Name, SolutionNodeCompat.LocaleComparer)
                    .ToList();

                // Index all packages & projects in this target by lowercase ID.
                var packageByLowerId = new Dictionary<string, PackageRecord>(StringComparer.Ordinal);
                var projectReferences = new List<ProjectGraphReference>();
                var allAnalyzers = new List<AnalyzerReferenceInfo>();

                foreach (var (entryKey, entryVal) in SolutionNodeCompat.Entries(targetEntries))
                {
                    var (id, version) = SplitPackageKey(entryKey);
                    string lower = id.ToLowerInvariant();
                    var lib = SolutionNodeCompat.Prop(libraries, entryKey);
                    if (SolutionNodeCompat.Prop(entryVal, "type") is { ValueKind: JsonValueKind.String } t && t.GetString() == "project")
                    {
                        string? msbuildProject = SolutionNodeCompat.Prop(lib, "msbuildProject") is { ValueKind: JsonValueKind.String } mp ? mp.GetString() : null;
                        projectReferences.Add(new ProjectGraphReference
                        {
                            Name = id,
                            Version = version,
                            IsDirect = directMap.ContainsKey(lower),
                            MsbuildProject = msbuildProject,
                            FullPath = !string.IsNullOrEmpty(msbuildProject)
                                ? SolutionNodeCompat.Resolve(projDir, msbuildProject.Replace('\\', '/'))
                                : null,
                        });
                    }
                    else
                    {
                        packageByLowerId[lower] = new PackageRecord(entryKey, id, version, entryVal.ValueKind == JsonValueKind.Null ? null : entryVal);
                        allAnalyzers.AddRange(ExtractAnalyzersForLibrary(id, version, lib, packageFolders));
                    }
                }

                var analyzerCountByPkg = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var a in allAnalyzers)
                {
                    string key = a.PackageId.ToLowerInvariant();
                    analyzerCountByPkg[key] = analyzerCountByPkg.GetValueOrDefault(key) + 1;
                }

                // Cycle-safe recursive transitive dependency tree for any package ID.
                PackageDependencyNode? BuildPackageTree(string lowerId, string? requestedRange, bool isDirect, HashSet<string> ancestors, int maxDepth = 6)
                {
                    if (!packageByLowerId.TryGetValue(lowerId, out var rec))
                        return null;
                    var children = new List<PackageDependencyNode>();
                    if (maxDepth > 0 && !ancestors.Contains(lowerId))
                    {
                        var nextAncestors = new HashSet<string>(ancestors, StringComparer.Ordinal) { lowerId };
                        var deps = SolutionNodeCompat.Entries(SolutionNodeCompat.Prop(rec.Entry, "dependencies"))
                            .OrderBy(d => d.Key, SolutionNodeCompat.LocaleComparer);
                        foreach (var (depId, depVerRange) in deps)
                        {
                            string? range = depVerRange.ValueKind switch
                            {
                                JsonValueKind.String => depVerRange.GetString(),
                                JsonValueKind.Null => null,
                                _ => SolutionNodeCompat.JsString(depVerRange),
                            };
                            var child = BuildPackageTree(depId.ToLowerInvariant(), range, false, nextAncestors, maxDepth - 1);
                            if (child is not null)
                                children.Add(child);
                        }
                    }
                    return new PackageDependencyNode
                    {
                        Id = rec.Id,
                        Version = rec.Version,
                        IsDirect = isDirect,
                        RequestedRange = requestedRange,
                        Dependencies = children,
                        AnalyzerCount = analyzerCountByPkg.GetValueOrDefault(lowerId),
                    };
                }

                var sortedPackages = packageByLowerId.OrderBy(kv => kv.Value.Id, SolutionNodeCompat.LocaleComparer).ToList();
                var directPackages = new List<PackageDependencyNode>();
                foreach (var (lowerId, _) in sortedPackages)
                {
                    if (directMap.TryGetValue(lowerId, out var range))
                    {
                        var tree = BuildPackageTree(lowerId, range, true, []);
                        if (tree is not null)
                            directPackages.Add(tree);
                    }
                }

                // Fallback if projectFileDependencyGroups was omitted in synthetic assets.json.
                if (directPackages.Count == 0 && packageByLowerId.Count > 0)
                {
                    var referencedAsChild = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var rec in packageByLowerId.Values)
                    {
                        foreach (var (depId, _) in SolutionNodeCompat.Entries(SolutionNodeCompat.Prop(rec.Entry, "dependencies")))
                            referencedAsChild.Add(depId.ToLowerInvariant());
                    }
                    foreach (var (lowerId, _) in sortedPackages)
                    {
                        if (!referencedAsChild.Contains(lowerId))
                        {
                            var tree = BuildPackageTree(lowerId, null, true, []);
                            if (tree is not null)
                                directPackages.Add(tree);
                        }
                    }
                }

                var allPackages = packageByLowerId.Values
                    .Select(rec => new AssetsPackageEntry
                    {
                        Id = rec.Id,
                        Version = rec.Version,
                        IsDirect = directMap.ContainsKey(rec.Id.ToLowerInvariant()),
                        DependencyIds = SolutionNodeCompat.Entries(SolutionNodeCompat.Prop(rec.Entry, "dependencies"))
                            .Select(d => d.Key)
                            .OrderBy(k => k, StringComparer.Ordinal)
                            .ToList(),
                    })
                    .OrderBy(p => p.Id, SolutionNodeCompat.LocaleComparer)
                    .ToList();

                var sortedProjectReferences = projectReferences
                    .OrderByDescending(r => r.IsDirect)
                    .ThenBy(r => r.Name, SolutionNodeCompat.LocaleComparer)
                    .ToList();
                var sortedAnalyzers = allAnalyzers
                    .OrderBy(a => a.PackageId, SolutionNodeCompat.LocaleComparer)
                    .ThenBy(a => a.AssemblyName, SolutionNodeCompat.LocaleComparer)
                    .ToList();

                targets[tfmKey] = new TargetFrameworkAssetsGraph
                {
                    TargetFramework = tfmKey,
                    Frameworks = frameworks,
                    DirectPackages = directPackages,
                    AllPackages = allPackages,
                    ProjectReferences = sortedProjectReferences,
                    Analyzers = sortedAnalyzers,
                };
            }

            var formatVersion = SolutionNodeCompat.Prop(parsed, "version");
            return new ProjectAssetsGraph
            {
                ProjectFilePath = projectFilePath,
                AssetsFilePath = resolvedAssets,
                RestoreStatus = restoreStatus,
                RestoreMessage = restoreMessage,
                FormatVersion = formatVersion is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null,
                SdkAnalysisLevel = SolutionNodeCompat.Prop(restore, "SdkAnalysisLevel") is { ValueKind: JsonValueKind.String } s ? s.GetString() : null,
                PackageFolders = packageFolders,
                Sources = sources,
                Targets = targets,
                TargetFrameworks = [.. targets.Keys],
            };
        }
    }

    /// <summary>JS <c>a ?? b</c> treats JSON null like undefined.</summary>
    private static JsonElement? NonNullish(JsonElement? e) => e is { ValueKind: JsonValueKind.Null } ? null : e;

    public static ProjectAssetsGraph LoadProjectAssetsGraph(string projectFilePath, string? directoryPackagesPropsPath = null)
    {
        string absProj = SolutionNodeCompat.Resolve(projectFilePath);
        string assetsPath = SolutionNodeCompat.Join(SolutionNodeCompat.Dirname(absProj), "obj", "project.assets.json");

        if (!Path.Exists(assetsPath))
        {
            return Empty(absProj, assetsPath, "missing",
                "obj/project.assets.json not found. Run `dotnet restore` to populate dependencies.");
        }

        string restoreStatus = "restored";
        string restoreMessage = "Restored (up to date)";
        try
        {
            double assetsMtime = SolutionNodeCompat.MtimeMs(assetsPath);
            if (Path.Exists(absProj) && SolutionNodeCompat.MtimeMs(absProj) > assetsMtime + 1000)
            {
                restoreStatus = "stale";
                restoreMessage = "Project file modified after last restore. Run `dotnet restore`.";
            }
            else if (!string.IsNullOrEmpty(directoryPackagesPropsPath)
                && Path.Exists(directoryPackagesPropsPath)
                && SolutionNodeCompat.MtimeMs(directoryPackagesPropsPath) > assetsMtime + 1000)
            {
                restoreStatus = "stale";
                restoreMessage = "Directory.Packages.props modified after last restore. Run `dotnet restore`.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort staleness check.
        }

        try
        {
            string raw = File.ReadAllText(assetsPath);
            return ParseProjectAssetsJson(raw, absProj, assetsPath, restoreStatus, restoreMessage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Empty(absProj, assetsPath, "corrupt", $"Unable to read project.assets.json: {ex.Message}");
        }
    }
}
