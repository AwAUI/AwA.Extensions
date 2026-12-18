// Port of src/solution/workspaceModel.ts: workspace solution/project discovery, Central Package Management
// resolution, project dependency graph, owning project resolution, and workspace-state persistence keys.

namespace AwaCSharp;

/// <summary>Everything discovered by <see cref="CSharpWorkspaceModel.Scan"/>.</summary>
public sealed record WorkspaceModelSnapshot
{
    public IReadOnlyList<string> WorkspaceRoots { get; init; } = [];
    public IReadOnlyList<ParsedSolution> Solutions { get; init; } = [];
    public ParsedSolution? ActiveSolution { get; init; }
    public IReadOnlyList<ParsedProject> Projects { get; init; } = [];
    /// <summary>Project name → referenced project names.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> DependencyGraph { get; init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
    public GlobalJsonInfo? GlobalJson { get; init; }
    public IReadOnlyList<DirectoryBuildPropsInfo> DirectoryBuildProps { get; init; } = [];
    public IReadOnlyList<DirectoryPackagesPropsInfo> DirectoryPackagesProps { get; init; } = [];
    /// <summary><c>Debug</c> | <c>Release</c>.</summary>
    public string SelectedConfiguration { get; init; } = "Debug";
    public string SelectedTargetFramework { get; init; } = "";
}

/// <summary>Options of <see cref="CSharpWorkspaceModel.Scan"/> (TS inline options object).</summary>
public sealed record WorkspaceScanOptions
{
    public IStateStore? WorkspaceState { get; init; }
    public string? DefaultSolutionSetting { get; init; }
    /// <summary><c>Debug</c> | <c>Release</c>.</summary>
    public string? DefaultConfiguration { get; init; }
    public string? DefaultTargetFramework { get; init; }
}

/// <summary>Discovers solutions and projects under the workspace roots and keeps the last snapshot.</summary>
public sealed class CSharpWorkspaceModel
{
    public const string StateActiveSolution = "awacode.csharp.activeSolution";
    public const string StateActiveConfiguration = "awacode.csharp.activeConfiguration";
    public const string StateActiveTfm = "awacode.csharp.activeTargetFramework";

    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.Ordinal)
    {
        "bin", "obj", "node_modules", ".git", ".vs", ".vscode", ".idea", "artifacts", "packages", "dist", "out", "TestResults",
    };

    private WorkspaceModelSnapshot? snapshot;

    internal static List<string> WalkFiles(string rootDir, int maxDepth = 6)
    {
        var results = new List<string>();

        void Visit(string dir, int depth)
        {
            if (depth > maxDepth)
                return;
            List<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir).Select(e => Path.GetFileName(e)).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return;
            }
            entries.Sort(StringComparer.Ordinal);
            foreach (string name in entries)
            {
                if (IgnoredDirs.Contains(name) || name.StartsWith('.'))
                    continue;
                string full = Path.Join(dir, name);
                // statSync follows symlinks; broken links are skipped.
                if (Directory.Exists(full))
                    Visit(full, depth + 1);
                else if (File.Exists(full))
                    results.Add(full);
            }
        }

        if (Path.Exists(rootDir))
            Visit(rootDir, 0);
        return results;
    }

    internal static string? FindNearestUpwardFile(string startDir, string fileName, string? boundaryRoot = null)
    {
        string current = SolutionNodeCompat.Resolve(startDir);
        string? boundary = !string.IsNullOrEmpty(boundaryRoot) ? SolutionNodeCompat.Resolve(boundaryRoot) : null;
        for (int step = 0; step < 32; step++)
        {
            string candidate = Path.Join(current, fileName);
            if (Path.Exists(candidate))
                return candidate;
            if (boundary is not null && current == boundary)
                break;
            string parent = SolutionNodeCompat.Dirname(current);
            if (parent == current)
                break;
            current = parent;
        }
        return null;
    }

    internal static bool IsUnderDir(string filePath, string dirPath)
    {
        string rel = SolutionNodeCompat.Relative(SolutionNodeCompat.Resolve(dirPath), SolutionNodeCompat.Resolve(filePath));
        return rel.Length == 0 || (!rel.StartsWith("..", StringComparison.Ordinal) && !rel.StartsWith('/'));
    }

    private static string? TryRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public WorkspaceModelSnapshot Scan(IReadOnlyList<string> workspaceRoots, WorkspaceScanOptions? options = null)
    {
        var normalizedRoots = workspaceRoots.Select(r => SolutionNodeCompat.Resolve(r)).Where(Path.Exists).ToList();
        var solutionPaths = new List<string>();
        var solutionPathSet = new HashSet<string>(StringComparer.Ordinal);
        var standaloneProjectPaths = new List<string>();
        var standaloneProjectSet = new HashSet<string>(StringComparer.Ordinal);
        var buildPropsCache = new Dictionary<string, DirectoryBuildPropsInfo>(StringComparer.Ordinal);
        var packagesPropsCache = new Dictionary<string, DirectoryPackagesPropsInfo>(StringComparer.Ordinal);
        GlobalJsonInfo? globalJson = null;

        foreach (string root in normalizedRoots)
        {
            foreach (string file in WalkFiles(root, 6))
            {
                string ext = SolutionNodeCompat.Extname(file).ToLowerInvariant();
                string lowerBase = Path.GetFileName(file).ToLowerInvariant();
                if (ext is ".slnx" or ".sln")
                {
                    if (solutionPathSet.Add(file))
                        solutionPaths.Add(file);
                }
                else if (ext is ".csproj" or ".fsproj" or ".vbproj")
                {
                    if (standaloneProjectSet.Add(file))
                        standaloneProjectPaths.Add(file);
                }
                else if (lowerBase == "directory.build.props")
                {
                    if (TryRead(file) is { } raw)
                        buildPropsCache[file] = SolutionParser.ParseDirectoryBuildProps(raw, file);
                }
                else if (lowerBase == "directory.packages.props")
                {
                    if (TryRead(file) is { } raw)
                        packagesPropsCache[file] = SolutionParser.ParseDirectoryPackagesProps(raw, file);
                }
                else if (lowerBase == "global.json" && globalJson is null)
                {
                    if (TryRead(file) is { } raw)
                        globalJson = SolutionParser.ParseGlobalJson(raw, file);
                }
            }
        }

        // Parse all discovered solutions (.slnx preferred over .sln when sorting).
        var sortedSolutionPaths = solutionPaths
            .OrderBy(p => p.ToLowerInvariant().EndsWith(".slnx", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(p => p, SolutionNodeCompat.LocaleComparer)
            .ToList();
        var solutions = new List<ParsedSolution>();
        foreach (string slnPath in sortedSolutionPaths)
        {
            if (TryRead(slnPath) is not { } raw)
                continue;
            solutions.Add(slnPath.ToLowerInvariant().EndsWith(".slnx", StringComparison.Ordinal)
                ? SolutionParser.ParseSlnx(raw, slnPath)
                : SolutionParser.ParseSln(raw, slnPath));
        }

        // Active solution: workspaceState -> defaultSolutionSetting -> first discovered.
        string? savedSln = options?.WorkspaceState?.GetString(StateActiveSolution);
        ParsedSolution? activeSolution = null;
        string preferredPath = !string.IsNullOrEmpty(savedSln)
            ? savedSln
            : !string.IsNullOrEmpty(options?.DefaultSolutionSetting) ? options.DefaultSolutionSetting : "";
        if (preferredPath.Length > 0)
        {
            string resolvedPref = normalizedRoots.Count > 0 && !preferredPath.StartsWith('/')
                ? SolutionNodeCompat.Resolve(normalizedRoots[0], preferredPath)
                : SolutionNodeCompat.Resolve(preferredPath);
            activeSolution = solutions.FirstOrDefault(s => SolutionNodeCompat.Resolve(s.FilePath) == resolvedPref);
        }
        if (activeSolution is null && solutions.Count > 0)
            activeSolution = solutions[0];

        // All unique projects from all solutions + standalone discovery.
        var allProjectPaths = new HashSet<string>(standaloneProjectPaths, StringComparer.Ordinal);
        foreach (var sln in solutions)
        {
            foreach (var p in sln.Projects)
            {
                if (Path.Exists(p.FullPath))
                    allProjectPaths.Add(p.FullPath);
            }
        }

        var projects = new List<ParsedProject>();
        foreach (string projPath in allProjectPaths.Order(StringComparer.Ordinal))
        {
            string? owningRoot = normalizedRoots.FirstOrDefault(r => IsUnderDir(projPath, r));
            string projDir = SolutionNodeCompat.Dirname(projPath);

            DirectoryBuildPropsInfo? buildProps = null;
            if (FindNearestUpwardFile(projDir, "Directory.Build.props", owningRoot) is { } nearestBuildPropsPath)
            {
                if (!buildPropsCache.TryGetValue(nearestBuildPropsPath, out buildProps))
                {
                    if (TryRead(nearestBuildPropsPath) is { } raw)
                    {
                        buildProps = SolutionParser.ParseDirectoryBuildProps(raw, nearestBuildPropsPath);
                        buildPropsCache[nearestBuildPropsPath] = buildProps;
                    }
                }
            }

            DirectoryPackagesPropsInfo? pkgProps = null;
            if (FindNearestUpwardFile(projDir, "Directory.Packages.props", owningRoot) is { } nearestPkgPropsPath)
            {
                if (!packagesPropsCache.TryGetValue(nearestPkgPropsPath, out pkgProps))
                {
                    if (TryRead(nearestPkgPropsPath) is { } raw)
                    {
                        pkgProps = SolutionParser.ParseDirectoryPackagesProps(raw, nearestPkgPropsPath);
                        packagesPropsCache[nearestPkgPropsPath] = pkgProps;
                    }
                }
            }

            if (TryRead(projPath) is { } projRaw)
                projects.Add(SolutionParser.ParseCsproj(projRaw, projPath, buildProps, pkgProps));
        }

        // Project dependency graph (project name -> referenced project names).
        var dependencyGraph = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var proj in projects)
            dependencyGraph[proj.Name] = proj.ProjectReferences.Select(r => r.Name).ToList();

        string? savedConfig = options?.WorkspaceState?.GetString(StateActiveConfiguration);
        string selectedConfiguration =
            savedConfig == "Release" || (string.IsNullOrEmpty(savedConfig) && options?.DefaultConfiguration == "Release")
                ? "Release"
                : "Debug";
        string selectedTargetFramework =
            options?.WorkspaceState?.GetString(StateActiveTfm)
            ?? options?.DefaultTargetFramework
            ?? "";

        snapshot = new WorkspaceModelSnapshot
        {
            WorkspaceRoots = normalizedRoots,
            Solutions = solutions,
            ActiveSolution = activeSolution,
            Projects = projects,
            DependencyGraph = dependencyGraph,
            GlobalJson = globalJson,
            DirectoryBuildProps = [.. buildPropsCache.Values],
            DirectoryPackagesProps = [.. packagesPropsCache.Values],
            SelectedConfiguration = selectedConfiguration,
            SelectedTargetFramework = selectedTargetFramework,
        };
        return snapshot;
    }

    public WorkspaceModelSnapshot? GetSnapshot() => snapshot;

    public ParsedProject? FindOwningProject(string filePath, WorkspaceModelSnapshot? snapshotOverride = null)
    {
        var snap = snapshotOverride ?? snapshot;
        if (snap is null)
            return null;
        string absFile = SolutionNodeCompat.Resolve(filePath);
        ParsedProject? best = null;
        int bestDirLen = -1;
        foreach (var proj in snap.Projects)
        {
            string projDir = SolutionNodeCompat.Dirname(SolutionNodeCompat.Resolve(proj.FilePath));
            if (IsUnderDir(absFile, projDir) && projDir.Length > bestDirLen)
            {
                best = proj;
                bestDirLen = projDir.Length;
            }
        }
        return best;
    }

    public IReadOnlyList<string> FindAllCSharpFiles(IReadOnlyList<string> workspaceRoots, int maxFiles = 500)
    {
        var files = new List<string>();
        foreach (string root in workspaceRoots)
        {
            foreach (string f in WalkFiles(SolutionNodeCompat.Resolve(root), 8))
            {
                if (f.ToLowerInvariant().EndsWith(".cs", StringComparison.Ordinal))
                {
                    files.Add(f);
                    if (files.Count >= maxFiles)
                        return files;
                }
            }
        }
        return files;
    }
}
