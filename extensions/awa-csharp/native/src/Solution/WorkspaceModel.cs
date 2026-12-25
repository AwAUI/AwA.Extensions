// Port of src/solution/workspaceModel.ts: workspace solution/project discovery, Central Package Management
// resolution, project dependency graph, owning project resolution, and workspace-state persistence keys.

using System.IO.Enumeration;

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

    private static readonly EnumerationOptions WalkEnumerationOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.None,
    };

    private readonly Lock scanLock = new();
    private CancellationTokenSource? activeScanCts;
    private long scanGeneration;
    private volatile WorkspaceModelSnapshot? snapshot;

    internal delegate bool FileNamePredicate(ReadOnlySpan<char> fileName);

    private readonly record struct WalkEntry(string Name, string FullPath, bool IsDirectory);

    private static bool IsWorkspaceMetadataFile(ReadOnlySpan<char> fileName)
    {
        if (fileName.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return fileName.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("global.json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCSharpFile(ReadOnlySpan<char> fileName) =>
        fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    internal static List<string> WalkFiles(
        string rootDir,
        int maxDepth = 6,
        FileNamePredicate? fileFilter = null,
        int maxFiles = int.MaxValue,
        CancellationToken cancellation = default)
    {
        var results = new List<string>();
        var ignoredLookup = IgnoredDirs.GetAlternateLookup<ReadOnlySpan<char>>();

        void Visit(string dir, int depth)
        {
            cancellation.ThrowIfCancellationRequested();
            if (depth > maxDepth || results.Count >= maxFiles)
                return;

            var entries = new List<WalkEntry>();
            try
            {
                var enumerable = new FileSystemEnumerable<WalkEntry>(
                    dir,
                    (ref FileSystemEntry entry) =>
                    {
                        var name = entry.FileName;
                        if (name.IsEmpty || name[0] == '.')
                            return default;

                        bool isReparse = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
                        bool isDir = entry.IsDirectory;

                        if (isDir)
                        {
                            if (depth >= maxDepth || ignoredLookup.Contains(name))
                                return default;
                            string full = entry.ToFullPath();
                            if (isReparse && !Directory.Exists(full))
                                return default;
                            return new WalkEntry(name.ToString(), full, true);
                        }

                        if (isReparse)
                        {
                            // Symlink target might be a directory or a broken link.
                            if (ignoredLookup.Contains(name))
                                return default;
                            string full = entry.ToFullPath();
                            if (Directory.Exists(full))
                                return depth < maxDepth ? new WalkEntry(name.ToString(), full, true) : default;
                            if (!File.Exists(full))
                                return default;
                            if (fileFilter is not null && !fileFilter(name))
                                return default;
                            return new WalkEntry(name.ToString(), full, false);
                        }

                        if (fileFilter is not null && !fileFilter(name))
                            return default;
                        return new WalkEntry(name.ToString(), entry.ToFullPath(), false);
                    },
                    WalkEnumerationOptions)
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
                        return fileFilter is null || fileFilter(name);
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
                if (results.Count >= maxFiles)
                    return;
                if (entry.IsDirectory)
                    Visit(entry.FullPath, depth + 1);
                else
                    results.Add(entry.FullPath);
            }
        }

        if (Directory.Exists(rootDir))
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

    public WorkspaceModelSnapshot Scan(
        IReadOnlyList<string> workspaceRoots,
        WorkspaceScanOptions? options = null,
        CancellationToken cancellation = default)
    {
        long gen;
        lock (scanLock)
            gen = ++scanGeneration;

        var computed = ScanCore(workspaceRoots, options, cancellation);
        lock (scanLock)
        {
            if (gen >= scanGeneration)
                snapshot = computed;
        }
        return computed;
    }

    /// <summary>
    /// Runs a workspace scan on a background thread and cancels any earlier in-flight scan so stale results
    /// never overwrite newer snapshots or block the extension thread.
    /// </summary>
    public async Task<WorkspaceModelSnapshot> ScanAsync(
        IReadOnlyList<string> workspaceRoots,
        WorkspaceScanOptions? options = null,
        CancellationToken cancellation = default)
    {
        var rootsCopy = workspaceRoots is string[] arr ? arr : workspaceRoots.ToArray();
        CancellationTokenSource linkedCts;
        CancellationTokenSource? previousCts;
        long gen;
        lock (scanLock)
        {
            previousCts = activeScanCts;
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            activeScanCts = linkedCts;
            gen = ++scanGeneration;
        }

        if (previousCts is not null)
        {
            try { previousCts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        try
        {
            var token = linkedCts.Token;
            var computed = await Task.Run(() => ScanCore(rootsCopy, options, token), token).ConfigureAwait(false);
            lock (scanLock)
            {
                if (gen == scanGeneration)
                    snapshot = computed;
            }
            return computed;
        }
        finally
        {
            lock (scanLock)
            {
                if (ReferenceEquals(activeScanCts, linkedCts))
                    activeScanCts = null;
            }
            linkedCts.Dispose();
        }
    }

    private WorkspaceModelSnapshot ScanCore(
        IReadOnlyList<string> workspaceRoots,
        WorkspaceScanOptions? options,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var normalizedRoots = workspaceRoots.Select(r => SolutionNodeCompat.Resolve(r)).Where(Path.Exists).ToList();
        var solutionPaths = new List<string>();
        var filterPaths = new List<string>();
        var solutionPathSet = new HashSet<string>(StringComparer.Ordinal);
        var standaloneProjectPaths = new List<string>();
        var standaloneProjectSet = new HashSet<string>(StringComparer.Ordinal);
        var buildPropsCache = new Dictionary<string, DirectoryBuildPropsInfo>(StringComparer.Ordinal);
        var packagesPropsCache = new Dictionary<string, DirectoryPackagesPropsInfo>(StringComparer.Ordinal);
        GlobalJsonInfo? globalJson = null;

        foreach (string root in normalizedRoots)
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (string file in WalkFiles(root, 6, IsWorkspaceMetadataFile, cancellation: cancellation))
            {
                string ext = SolutionNodeCompat.Extname(file).ToLowerInvariant();
                string lowerBase = Path.GetFileName(file).ToLowerInvariant();
                if (ext is ".slnx" or ".sln")
                {
                    if (solutionPathSet.Add(file))
                        solutionPaths.Add(file);
                }
                else if (ext == ".slnf")
                {
                    if (solutionPathSet.Add(file))
                        filterPaths.Add(file);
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
            cancellation.ThrowIfCancellationRequested();
            if (TryRead(slnPath) is not { } raw)
                continue;
            solutions.Add(slnPath.ToLowerInvariant().EndsWith(".slnx", StringComparison.Ordinal)
                ? SolutionParser.ParseSlnx(raw, slnPath)
                : SolutionParser.ParseSln(raw, slnPath));
        }

        // Solution filters come last, so one only becomes active when the user picks it.
        foreach (string filterPath in filterPaths.Order(SolutionNodeCompat.LocaleComparer))
        {
            if (TryRead(filterPath) is not { } raw || SolutionFilterFile.Parse(raw, filterPath) is not { } filter)
                continue;
            var baseSolution = solutions.FirstOrDefault(s => s.FilePath == filter.SolutionPath);
            if (baseSolution is null && TryRead(filter.SolutionPath) is { } baseRaw)
            {
                baseSolution = SolutionFileEditor.IsSlnx(filter.SolutionPath)
                    ? SolutionParser.ParseSlnx(baseRaw, filter.SolutionPath)
                    : SolutionParser.ParseSln(baseRaw, filter.SolutionPath);
            }
            if (baseSolution is not null)
                solutions.Add(SolutionFilterFile.Apply(filterPath, baseSolution, filter.Projects));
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
            cancellation.ThrowIfCancellationRequested();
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

        return new WorkspaceModelSnapshot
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
            int remaining = maxFiles - files.Count;
            if (remaining <= 0)
                return files;
            files.AddRange(WalkFiles(SolutionNodeCompat.Resolve(root), 8, IsCSharpFile, remaining));
            if (files.Count >= maxFiles)
                return files;
        }
        return files;
    }
}
