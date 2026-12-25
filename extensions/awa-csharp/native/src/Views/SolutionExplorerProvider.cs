// Full C# Dev Kit Solution Explorer TreeDataProvider ("C# 项目详细信息"):
// Solution -> Nested Solution Folders -> Projects ->
//   [依赖项 (框架 / 包 + 递归传递依赖 / 项目 / 分析器), 属性 (launchSettings.json), 源文件目录与文件].
// Port of src/views/solutionExplorerProvider.ts.

using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>Values of <see cref="SolutionTreeNode.Kind"/> (the TS <c>SolutionTreeNodeKind</c> union).</summary>
public static class SolutionTreeNodeKind
{
    public const string Solution = "solution";
    public const string SolutionFolder = "solutionFolder";
    public const string Project = "project";
    public const string DependenciesRoot = "dependenciesRoot";
    public const string TfmGroup = "tfmGroup";
    public const string FrameworksGroup = "frameworksGroup";
    public const string FrameworkItem = "frameworkItem";
    public const string PackagesGroup = "packagesGroup";
    public const string PackageItem = "packageItem";
    public const string ProjectRefsGroup = "projectRefsGroup";
    public const string ProjectRefItem = "projectRefItem";
    public const string AnalyzersGroup = "analyzersGroup";
    public const string AnalyzerPackageGroup = "analyzerPackageGroup";
    public const string AnalyzerItem = "analyzerItem";
    public const string PropertiesRoot = "propertiesRoot";
    public const string LaunchProfileItem = "launchProfileItem";
    public const string Directory = "directory";
    public const string File = "file";
    public const string Info = "info";
    /// <summary>Opens the solution / NuGet manager panel.</summary>
    public const string Manager = "manager";
}

/// <summary>An element of the Solution Explorer tree (port of the TS <c>SolutionTreeNode</c> interface).</summary>
public sealed class SolutionTreeNode
{
    public required string Id { get; init; }
    /// <summary>One of <see cref="SolutionTreeNodeKind"/>.</summary>
    public required string Kind { get; init; }
    public required string Label { get; init; }
    public string? Description { get; init; }
    public string? Tooltip { get; init; }
    public TreeItemCollapsibleState Collapsible { get; init; }
    public required string ContextValue { get; init; }
    public required string IconId { get; init; }
    public string? FilePath { get; init; }
    public string? ProjectPath { get; init; }
    public string? SolutionPath { get; init; }
    public string? FolderPath { get; init; }
    public string? Tfm { get; init; }
    public PackageDependencyNode? PackageNode { get; init; }
    public ProjectAssetsGraph? AssetsGraph { get; init; }
    public TargetFrameworkAssetsGraph? TargetGraph { get; init; }
    public IReadOnlyList<AnalyzerReferenceInfo>? Analyzers { get; init; }
    public LaunchProfileInfo? LaunchProfile { get; init; }
    public ParsedProject? Project { get; init; }
    public ParsedSolution? Solution { get; init; }
}

/// <summary>Result of <see cref="SolutionExplorerProvider.RegisterSolutionExplorerView"/>.</summary>
public sealed record SolutionExplorerRegistration(SolutionExplorerProvider Provider, bool Registered);

/// <summary>Tree data for the <c>awacode.csharp.solutionExplorer</c> view.</summary>
public sealed class SolutionExplorerProvider : TreeDataProvider<SolutionTreeNode>
{
    public const string ViewId = "awacode.csharp.solutionExplorer";
    public const string StateStartupProject = "awacode.csharp.startupProject";

    private static readonly HashSet<string> IgnoredFsEntries = new(StringComparer.Ordinal)
    {
        "bin",
        "obj",
        ".git",
        ".vs",
        ".idea",
        "node_modules",
        "TestResults",
        ".DS_Store",
        "Thumbs.db",
    };

    private readonly CSharpWorkspaceModel workspaceModel;
    private readonly Func<ExtensionSettings> getSettings;
    private readonly Func<IReadOnlyList<string>> getWorkspaceRoots;
    private readonly IStateStore? workspaceState;
    private readonly Dictionary<string, ProjectAssetsGraph> assetsCache = new(StringComparer.Ordinal);
    /// <summary>Terminal of the last run per project; running again replaces it, so ports are free.</summary>
    private readonly Dictionary<string, Terminal> runTerminals = new(StringComparer.Ordinal);
    private readonly Lock refreshStateLock = new();
    private Task<WorkspaceModelSnapshot>? inFlightRefresh;
    private long inFlightRefreshId;
    private volatile WorkspaceModelSnapshot? snapshot;

    public SolutionExplorerProvider(CSharpHost host, CSharpWorkspaceModel workspaceModel)
        : this(workspaceModel, host.GetSettings, host.GetWorkspaceRoots, host.WorkspaceStore)
    {
    }

    /// <summary>Host-independent constructor (tests).</summary>
    internal SolutionExplorerProvider(
        CSharpWorkspaceModel workspaceModel,
        Func<ExtensionSettings> getSettings,
        Func<IReadOnlyList<string>> getWorkspaceRoots,
        IStateStore? workspaceState)
    {
        this.workspaceModel = workspaceModel;
        this.getSettings = getSettings;
        this.getWorkspaceRoots = getWorkspaceRoots;
        this.workspaceState = workspaceState;
    }

    /// <summary>The registered view (null when the host has no tree views); refreshed by <see cref="Refresh"/>.</summary>
    public TreeView<SolutionTreeNode>? View { get; internal set; }

    /// <summary><c>onDidChangeTreeData</c>: raised with null (whole tree) after every refresh.</summary>
    public event Action<SolutionTreeNode?>? DidChangeTreeData;

    /// <summary>Raised whenever a refresh produces a new workspace snapshot.</summary>
    public event Action<WorkspaceModelSnapshot>? SnapshotRefreshed;

    public WorkspaceModelSnapshot Refresh(IReadOnlyList<string>? explicitRoots = null)
    {
        assetsCache.Clear();
        var settings = getSettings();
        var roots = explicitRoots ?? getWorkspaceRoots();
        var scanned = workspaceModel.Scan(roots, new WorkspaceScanOptions
        {
            WorkspaceState = workspaceState,
            DefaultSolutionSetting = settings.DefaultSolution,
            DefaultConfiguration = settings.BuildConfiguration,
            DefaultTargetFramework = settings.TargetFramework,
        });
        snapshot = scanned;
        View?.Refresh();
        DidChangeTreeData?.Invoke(null);
        SnapshotRefreshed?.Invoke(scanned);
        return scanned;
    }

    public Task<WorkspaceModelSnapshot> RefreshAsync(IReadOnlyList<string>? explicitRoots = null, CancellationToken cancellation = default)
    {
        if (explicitRoots is not null)
            return RefreshCoreAsync(explicitRoots, refreshId: 0, cancellation);

        long id;
        lock (refreshStateLock)
            id = ++inFlightRefreshId;

        var task = RefreshCoreAsync(explicitRoots: null, id, cancellation);
        lock (refreshStateLock)
        {
            if (inFlightRefreshId == id && !task.IsCompleted)
                inFlightRefresh = task;
        }
        return task;
    }

    private async Task<WorkspaceModelSnapshot> RefreshCoreAsync(
        IReadOnlyList<string>? explicitRoots,
        long refreshId,
        CancellationToken cancellation)
    {
        var settings = getSettings();
        var roots = explicitRoots ?? getWorkspaceRoots();
        try
        {
            var scanned = await workspaceModel.ScanAsync(roots, new WorkspaceScanOptions
            {
                WorkspaceState = workspaceState,
                DefaultSolutionSetting = settings.DefaultSolution,
                DefaultConfiguration = settings.BuildConfiguration,
                DefaultTargetFramework = settings.TargetFramework,
            }, cancellation).ConfigureAwait(true);
            assetsCache.Clear();
            snapshot = scanned;
            View?.Refresh();
            DidChangeTreeData?.Invoke(null);
            SnapshotRefreshed?.Invoke(scanned);
            return scanned;
        }
        finally
        {
            if (refreshId != 0)
            {
                lock (refreshStateLock)
                {
                    if (inFlightRefreshId == refreshId)
                        inFlightRefresh = null;
                }
            }
        }
    }

    public void ApplySnapshot(WorkspaceModelSnapshot nextSnapshot)
    {
        assetsCache.Clear();
        snapshot = nextSnapshot;
        View?.Refresh();
        DidChangeTreeData?.Invoke(null);
    }

    public string? GetStartupProjectPath()
    {
        string? saved = workspaceState?.GetString(StateStartupProject);
        if (!string.IsNullOrEmpty(saved))
            return SolutionNodeCompat.Resolve(saved);
        string cfg = getSettings().StartupProject;
        if (!string.IsNullOrEmpty(cfg))
            return SolutionNodeCompat.Resolve(cfg);
        var snap = EnsureSnapshot();
        var firstExe = snap.Projects.FirstOrDefault(static p => p.IsExecutable && !p.IsTestProject);
        return firstExe is not null ? SolutionNodeCompat.Resolve(firstExe.FilePath) : null;
    }

    private WorkspaceModelSnapshot EnsureSnapshot() => snapshot ?? workspaceModel.GetSnapshot() ?? Refresh();

    private async Task<WorkspaceModelSnapshot> EnsureSnapshotAsync(CancellationToken cancellation)
    {
        if ((snapshot ?? workspaceModel.GetSnapshot()) is { } existing)
            return existing;

        // Join an in-flight background refresh instead of starting a second ScanAsync, which would cancel the
        // initial activation scan (e.g. when the host primes the Explorer tree view right after activation).
        Task<WorkspaceModelSnapshot>? pending;
        lock (refreshStateLock)
            pending = inFlightRefresh;

        if (pending is not null)
        {
            try
            {
                return await pending.WaitAsync(cancellation).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                if ((snapshot ?? workspaceModel.GetSnapshot()) is { } updated)
                    return updated;
            }
        }

        return await RefreshAsync(cancellation: cancellation).ConfigureAwait(true);
    }

    private ProjectAssetsGraph GetAssetsGraph(ParsedProject project)
    {
        string key = SolutionNodeCompat.Resolve(project.FilePath);
        if (!assetsCache.TryGetValue(key, out var cached))
        {
            cached = AssetsGraphParser.LoadProjectAssetsGraph(project.FilePath, project.DirectoryPackagesPropsPath);
            assetsCache[key] = cached;
        }
        return cached;
    }

    // ------------------------------------------------------------------ TreeDataProvider

    public override async Task<IReadOnlyList<SolutionTreeNode>> GetRootsAsync(CancellationToken cancellation)
    {
        await EnsureSnapshotAsync(cancellation).ConfigureAwait(true);
        return GetChildren(null);
    }

    public override Task<IReadOnlyList<SolutionTreeNode>> GetChildrenAsync(SolutionTreeNode element, CancellationToken cancellation) =>
        Task.FromResult(GetChildren(element));

    public override TreeItem GetTreeItem(SolutionTreeNode element)
    {
        Command? command = null;
        Uri? resourceUri = null;

        if (!string.IsNullOrEmpty(element.FilePath))
        {
            resourceUri = ToFileUri(element.FilePath);
            if (element.Kind is SolutionTreeNodeKind.File or SolutionTreeNodeKind.ProjectRefItem)
            {
                command = new Command(
                    "awacode.csharp.solutionExplorer.openFile",
                    "Open File",
                    [JsonValue.Create(element.FilePath)]);
            }
        }

        if (element.Kind == SolutionTreeNodeKind.LaunchProfileItem && !string.IsNullOrEmpty(element.ProjectPath) && element.LaunchProfile is not null)
        {
            command = new Command(
                "awacode.csharp.selectLaunchProfile",
                "Select Launch Profile",
                [new JsonObject { ["projectPath"] = element.ProjectPath, ["profileName"] = element.LaunchProfile.Name }]);
        }

        if (element.Kind == SolutionTreeNodeKind.Manager)
            command = new Command($"awacode.csharp.{element.FolderPath}.manage", element.Label);
        else if (element is { Kind: SolutionTreeNodeKind.PackageItem, PackageNode: { IsDirect: true } package })
            command = new Command("awacode.csharp.nuget.manage", "管理 NuGet 包", [new JsonObject { ["packageId"] = package.Id }]);

        return new TreeItem(element.Label)
        {
            Id = element.Id,
            Description = element.Description,
            Tooltip = element.Tooltip ?? element.Label,
            CollapsibleState = element.Collapsible,
            ContextValue = element.ContextValue,
            IconId = element.IconId,
            Command = command,
            ResourceUri = resourceUri,
        };
    }

    private static Uri? ToFileUri(string filePath)
    {
        try
        {
            return new Uri(Path.GetFullPath(filePath));
        }
        catch (Exception ex) when (ex is ArgumentException or UriFormatException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>Synchronous children query (the TS <c>getChildren</c>); null returns the roots.</summary>
    public IReadOnlyList<SolutionTreeNode> GetChildren(SolutionTreeNode? element)
    {
        var snap = EnsureSnapshot();

        if (element is null)
        {
            if (snap.ActiveSolution is { } active)
            {
                string slnFile = SolutionNodeCompat.Basename(active.FilePath);
                return
                [
                    new SolutionTreeNode
                    {
                        Id = $"sln:{active.FilePath}",
                        Kind = SolutionTreeNodeKind.Solution,
                        Label = $"解决方案 '{active.Name}'",
                        Description = $"{slnFile} • 项目: {active.Projects.Count}",
                        Tooltip = active.FilePath,
                        Collapsible = TreeItemCollapsibleState.Expanded,
                        ContextValue = "csharpSolution",
                        IconId = "folder-library",
                        FilePath = active.FilePath,
                        SolutionPath = active.FilePath,
                        Solution = active,
                    },
                ];
            }

            if (snap.Projects.Count == 0)
            {
                return
                [
                    new SolutionTreeNode
                    {
                        Id = "empty:no-projects",
                        Kind = SolutionTreeNodeKind.Info,
                        Label = "未检测到 C# 解决方案或项目",
                        Description = "可运行 \"New .NET Project...\" 创建",
                        Collapsible = TreeItemCollapsibleState.None,
                        ContextValue = "csharpInfo",
                        IconId = "info",
                    },
                ];
            }

            return [.. snap.Projects.Select(CreateProjectNode)];
        }

        return element.Kind switch
        {
            SolutionTreeNodeKind.Solution =>
            [
                .. GetSolutionFolderChildren(element.Solution!, "/"),
                ManagerNode(element.Solution!, "solution", "管理解决方案…", "文件夹 / 项目 / 引用 / 属性", "settings-gear"),
                ManagerNode(element.Solution!, "nuget", "管理 NuGet 包…", "浏览 / 更新 / 合并 / 安全审计", "package"),
            ],
            SolutionTreeNodeKind.SolutionFolder => GetSolutionFolderChildren(element.Solution!, element.FolderPath ?? "/"),
            SolutionTreeNodeKind.Project => GetProjectChildren(element.Project!),
            SolutionTreeNodeKind.DependenciesRoot => GetDependenciesRootChildren(element.Project!, element.AssetsGraph!),
            SolutionTreeNodeKind.TfmGroup => GetTargetDependenciesCategories(element.Project!, element.AssetsGraph!, element.TargetGraph!),
            SolutionTreeNodeKind.FrameworksGroup => GetFrameworkChildren(element),
            SolutionTreeNodeKind.PackagesGroup => GetPackagesGroupChildren(element),
            SolutionTreeNodeKind.PackageItem => GetTransitivePackageChildren(element),
            SolutionTreeNodeKind.ProjectRefsGroup => GetProjectRefChildren(element),
            SolutionTreeNodeKind.AnalyzersGroup => GetAnalyzersGroupChildren(element),
            SolutionTreeNodeKind.AnalyzerPackageGroup => GetAnalyzerPackageChildren(element),
            SolutionTreeNodeKind.PropertiesRoot => GetPropertiesChildren(element.Project!),
            SolutionTreeNodeKind.Directory => GetDirectoryChildren(element.FilePath!, element.ProjectPath!),
            _ => [],
        };
    }

    private static SolutionTreeNode ManagerNode(ParsedSolution solution, string tab, string label, string description, string icon) => new()
    {
        Id = $"manage:{tab}:{solution.FilePath}",
        Kind = SolutionTreeNodeKind.Manager,
        Label = label,
        Description = description,
        Collapsible = TreeItemCollapsibleState.None,
        ContextValue = "csharpManager",
        IconId = icon,
        FolderPath = tab,
    };

    // ------------------------------------------------------------------ solution folders

    /// <summary>Normalizes a solution folder path to <c>/a/b/</c> (root is <c>/</c>).</summary>
    internal static string NormalizeFolderPath(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return "/";
        string clean = raw.Replace('\\', '/').Trim('/');
        return clean.Length > 0 ? $"/{clean}/" : "/";
    }

    internal static string ParentFolderPath(string folderPath)
    {
        string trimmed = folderPath.Trim('/');
        if (trimmed.Length == 0)
            return "/";
        int idx = trimmed.LastIndexOf('/');
        return idx < 0 ? "/" : $"/{trimmed[..idx]}/";
    }

    /// <summary>Every (normalized) solution folder path, including ancestors of declared folders and project folders.</summary>
    internal static IReadOnlyCollection<string> CollectAllFolderPaths(ParsedSolution solution)
    {
        var set = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void AddWithAncestors(string? fp)
        {
            string cur = NormalizeFolderPath(fp);
            while (cur != "/")
            {
                if (seen.Add(cur))
                    set.Add(cur);
                cur = ParentFolderPath(cur);
            }
        }
        foreach (var f in solution.Folders)
            AddWithAncestors(f.Path);
        foreach (var p in solution.Projects)
            AddWithAncestors(p.FolderPath);
        foreach (var i in solution.Items)
            AddWithAncestors(i.FolderPath);
        return set;
    }

    internal static string IconForFile(string filePath)
    {
        string ext = SolutionNodeCompat.Extname(filePath).ToLowerInvariant();
        return ext switch
        {
            ".cs" or ".csx" => "symbol-class",
            ".razor" or ".cshtml" or ".awaui" => "code",
            ".csproj" or ".fsproj" or ".props" or ".targets" => "file-code",
            ".json" => "json",
            ".md" => "markdown",
            _ => "file",
        };
    }

    private IReadOnlyList<SolutionTreeNode> GetSolutionFolderChildren(ParsedSolution solution, string parentPath)
    {
        var snap = EnsureSnapshot();
        string normalizedParent = NormalizeFolderPath(parentPath);
        var allFolders = CollectAllFolderPaths(solution);
        var nodes = new List<SolutionTreeNode>();

        // Direct child solution folders
        var childFolders = allFolders
            .Where(fp => ParentFolderPath(fp) == normalizedParent)
            .OrderBy(static fp => fp, SolutionNodeCompat.LocaleComparer);

        foreach (string fp in childFolders)
        {
            string cleanName = fp.Trim('/').Split('/')[^1];
            nodes.Add(new SolutionTreeNode
            {
                Id = $"slnfolder:{solution.FilePath}:{fp}",
                Kind = SolutionTreeNodeKind.SolutionFolder,
                Label = cleanName,
                Tooltip = $"Solution Folder {fp}",
                Collapsible = TreeItemCollapsibleState.Expanded,
                ContextValue = "csharpSolutionFolder",
                IconId = "folder",
                SolutionPath = solution.FilePath,
                FolderPath = fp,
                Solution = solution,
            });
        }

        // Projects directly inside this solution folder
        var projectByPath = new Dictionary<string, ParsedProject>(StringComparer.Ordinal);
        foreach (var p in snap.Projects)
            projectByPath[SolutionNodeCompat.Resolve(p.FilePath)] = p;

        var matchingEntries = solution.Projects
            .Where(pe => NormalizeFolderPath(pe.FolderPath) == normalizedParent)
            .OrderBy(static pe => pe.Name, SolutionNodeCompat.LocaleComparer);

        foreach (var entry in matchingEntries)
        {
            if (projectByPath.TryGetValue(SolutionNodeCompat.Resolve(entry.FullPath), out var parsed))
            {
                nodes.Add(CreateProjectNode(parsed));
            }
            else
            {
                nodes.Add(new SolutionTreeNode
                {
                    Id = $"missingproj:{entry.FullPath}",
                    Kind = SolutionTreeNodeKind.Info,
                    Label = entry.Name,
                    Description = "(missing .csproj)",
                    Tooltip = entry.FullPath,
                    Collapsible = TreeItemCollapsibleState.None,
                    ContextValue = "csharpMissingProject",
                    IconId = "warning",
                    FilePath = entry.FullPath,
                });
            }
        }

        nodes.AddRange(solution.Items
            .Where(i => NormalizeFolderPath(i.FolderPath) == normalizedParent)
            .OrderBy(static i => i.RelativePath, SolutionNodeCompat.LocaleComparer)
            .Select(i => new SolutionTreeNode
            {
                Id = $"slnitem:{solution.FilePath}:{normalizedParent}:{i.RelativePath}",
                Kind = SolutionTreeNodeKind.File,
                Label = SolutionNodeCompat.Basename(i.RelativePath),
                Tooltip = i.FullPath,
                Collapsible = TreeItemCollapsibleState.None,
                ContextValue = "csharpSolutionItem",
                IconId = IconForFile(i.FullPath),
                FilePath = i.FullPath,
                SolutionPath = solution.FilePath,
                FolderPath = normalizedParent,
            }));

        return nodes;
    }

    private SolutionTreeNode CreateProjectNode(ParsedProject project)
    {
        string? startupPath = GetStartupProjectPath();
        bool isStartup = startupPath is not null && SolutionNodeCompat.Resolve(project.FilePath) == startupPath;
        string tfmLabel = project.TargetFrameworks.Count > 0 ? string.Join("; ", project.TargetFrameworks) : "";
        if (tfmLabel.Length == 0)
            tfmLabel = "unknown";
        var badges = new List<string> { tfmLabel };
        if (isStartup)
            badges.Add("★ 启动项");
        if (project.IsTestProject)
            badges.Add("Test");

        return new SolutionTreeNode
        {
            Id = $"proj:{project.FilePath}",
            Kind = SolutionTreeNodeKind.Project,
            Label = project.Name,
            Description = string.Join(" • ", badges),
            Tooltip = $"{project.FilePath}\nSDK: {project.Sdk ?? "legacy"}\nOutput: {project.OutputType}",
            Collapsible = TreeItemCollapsibleState.Collapsed,
            ContextValue = "awaCSharpProject",
            IconId = project.IsTestProject ? "beaker" : (isStartup ? "play-circle" : "project"),
            FilePath = project.FilePath,
            ProjectPath = project.FilePath,
            Project = project,
        };
    }

    // ------------------------------------------------------------------ project children

    private IReadOnlyList<SolutionTreeNode> GetProjectChildren(ParsedProject project)
    {
        var nodes = new List<SolutionTreeNode>();
        var assets = GetAssetsGraph(project);
        string? restoreBadge = assets.RestoreStatus == "restored" ? null : $"({assets.RestoreStatus})";

        nodes.Add(new SolutionTreeNode
        {
            Id = $"deps:{project.FilePath}",
            Kind = SolutionTreeNodeKind.DependenciesRoot,
            Label = "依赖项 (Dependencies)",
            Description = restoreBadge,
            Tooltip = assets.RestoreMessage,
            Collapsible = TreeItemCollapsibleState.Collapsed,
            ContextValue = "csharpDependenciesRoot",
            IconId = "library",
            ProjectPath = project.FilePath,
            Project = project,
            AssetsGraph = assets,
        });

        var launchSettings = LaunchSettingsParser.LoadProjectLaunchSettings(project.FilePath);
        if (launchSettings.Exists && launchSettings.Profiles.Count > 0)
        {
            nodes.Add(new SolutionTreeNode
            {
                Id = $"props:{project.FilePath}",
                Kind = SolutionTreeNodeKind.PropertiesRoot,
                Label = "属性 (Properties)",
                Description = $"{launchSettings.Profiles.Count} launch profile(s)",
                Tooltip = launchSettings.FilePath,
                Collapsible = TreeItemCollapsibleState.Collapsed,
                ContextValue = "csharpPropertiesRoot",
                IconId = "settings-gear",
                FilePath = launchSettings.FilePath,
                ProjectPath = project.FilePath,
                Project = project,
            });
        }

        string projDir = SolutionNodeCompat.Dirname(project.FilePath);
        nodes.AddRange(GetDirectoryChildren(projDir, project.FilePath));
        return nodes;
    }

    private IReadOnlyList<SolutionTreeNode> GetDependenciesRootChildren(ParsedProject project, ProjectAssetsGraph assets)
    {
        var tfms = assets.TargetFrameworks;
        if (tfms.Count > 1)
        {
            return
            [
                .. tfms.Select(tfm =>
                {
                    var target = assets.Targets[tfm];
                    return new SolutionTreeNode
                    {
                        Id = $"tfm:{project.FilePath}:{tfm}",
                        Kind = SolutionTreeNodeKind.TfmGroup,
                        Label = tfm,
                        Description = $"{target.DirectPackages.Count} pkgs • {target.ProjectReferences.Count} refs",
                        Collapsible = TreeItemCollapsibleState.Collapsed,
                        ContextValue = "csharpTfmGroup",
                        IconId = "layers",
                        ProjectPath = project.FilePath,
                        Tfm = tfm,
                        Project = project,
                        AssetsGraph = assets,
                        TargetGraph = target,
                    };
                }),
            ];
        }

        if (tfms.Count == 1)
            return GetTargetDependenciesCategories(project, assets, assets.Targets[tfms[0]]);

        // Fallback when obj/project.assets.json is not yet restored: synthesize categories from .csproj directly
        return GetTargetDependenciesCategories(project, assets, BuildUnrestoredTarget(project));
    }

    /// <summary>Dependency categories synthesized from the .csproj when obj/project.assets.json has no targets.</summary>
    internal static TargetFrameworkAssetsGraph BuildUnrestoredTarget(ParsedProject project) => new()
    {
        TargetFramework = project.TargetFrameworks.Count > 0 ? project.TargetFrameworks[0] : "unrestored",
        Frameworks = [],
        DirectPackages =
        [
            .. project.PackageReferences.Select(static p => new PackageDependencyNode
            {
                Id = p.Id,
                Version = p.ResolvedVersion ?? "(unrestored)",
                IsDirect = true,
                RequestedRange = p.Version,
                Dependencies = [],
                AnalyzerCount = 0,
            }),
        ],
        AllPackages =
        [
            .. project.PackageReferences.Select(static p => new AssetsPackageEntry
            {
                Id = p.Id,
                Version = p.ResolvedVersion ?? "(unrestored)",
                IsDirect = true,
                DependencyIds = [],
            }),
        ],
        ProjectReferences =
        [
            .. project.ProjectReferences.Select(static r => new ProjectGraphReference
            {
                Name = r.Name,
                Version = "1.0.0",
                IsDirect = true,
                MsbuildProject = r.RelativePath,
                FullPath = r.FullPath,
            }),
        ],
        Analyzers = [],
    };

    private static IReadOnlyList<SolutionTreeNode> GetTargetDependenciesCategories(
        ParsedProject project,
        ProjectAssetsGraph assets,
        TargetFrameworkAssetsGraph target)
    {
        string tfm = target.TargetFramework;
        string baseId = $"depcat:{project.FilePath}:{tfm}";
        return
        [
            new SolutionTreeNode
            {
                Id = $"{baseId}:frameworks",
                Kind = SolutionTreeNodeKind.FrameworksGroup,
                Label = "框架 (Frameworks)",
                Description = $"{target.Frameworks.Count}",
                Collapsible = target.Frameworks.Count > 0 ? TreeItemCollapsibleState.Collapsed : TreeItemCollapsibleState.None,
                ContextValue = "csharpFrameworksGroup",
                IconId = "circuit-board",
                ProjectPath = project.FilePath,
                Tfm = tfm,
                Project = project,
                AssetsGraph = assets,
                TargetGraph = target,
            },
            new SolutionTreeNode
            {
                Id = $"{baseId}:packages",
                Kind = SolutionTreeNodeKind.PackagesGroup,
                Label = "包 (Packages)",
                Description = $"{target.DirectPackages.Count} direct / {target.AllPackages.Count} total",
                Collapsible = target.DirectPackages.Count > 0 ? TreeItemCollapsibleState.Collapsed : TreeItemCollapsibleState.None,
                ContextValue = "csharpPackagesGroup",
                IconId = "package",
                ProjectPath = project.FilePath,
                Tfm = tfm,
                Project = project,
                AssetsGraph = assets,
                TargetGraph = target,
            },
            new SolutionTreeNode
            {
                Id = $"{baseId}:projects",
                Kind = SolutionTreeNodeKind.ProjectRefsGroup,
                Label = "项目 (Projects)",
                Description = $"{target.ProjectReferences.Count}",
                Collapsible = target.ProjectReferences.Count > 0 ? TreeItemCollapsibleState.Collapsed : TreeItemCollapsibleState.None,
                ContextValue = "csharpProjectRefsGroup",
                IconId = "references",
                ProjectPath = project.FilePath,
                Tfm = tfm,
                Project = project,
                AssetsGraph = assets,
                TargetGraph = target,
            },
            new SolutionTreeNode
            {
                Id = $"{baseId}:analyzers",
                Kind = SolutionTreeNodeKind.AnalyzersGroup,
                Label = "分析器 (Analyzers)",
                Description = $"{target.Analyzers.Count}",
                Collapsible = target.Analyzers.Count > 0 ? TreeItemCollapsibleState.Collapsed : TreeItemCollapsibleState.None,
                ContextValue = "csharpAnalyzersGroup",
                IconId = "shield",
                ProjectPath = project.FilePath,
                Tfm = tfm,
                Project = project,
                AssetsGraph = assets,
                TargetGraph = target,
            },
        ];
    }

    private static IReadOnlyList<SolutionTreeNode> GetFrameworkChildren(SolutionTreeNode element)
    {
        if (element.TargetGraph is not { } target)
            return [];
        return
        [
            .. target.Frameworks.Select(fw => new SolutionTreeNode
            {
                Id = $"fw:{element.Id}:{fw.Name}",
                Kind = SolutionTreeNodeKind.FrameworkItem,
                Label = fw.Name,
                Description = !string.IsNullOrEmpty(fw.PrivateAssets) ? $"privateAssets={fw.PrivateAssets}" : target.TargetFramework,
                Collapsible = TreeItemCollapsibleState.None,
                ContextValue = "csharpFrameworkItem",
                IconId = "symbol-namespace",
                ProjectPath = element.ProjectPath,
            }),
        ];
    }

    private static IReadOnlyList<SolutionTreeNode> GetPackagesGroupChildren(SolutionTreeNode element)
    {
        if (element.TargetGraph is not { } target)
            return [];
        return [.. target.DirectPackages.Select(pkg => CreatePackageTreeNode(element.Id, element.ProjectPath!, pkg))];
    }

    private static SolutionTreeNode CreatePackageTreeNode(string parentId, string projectPath, PackageDependencyNode pkg)
    {
        var extras = new List<string> { pkg.Version };
        if (pkg.Dependencies.Count > 0)
            extras.Add($"{pkg.Dependencies.Count} deps");
        if (pkg.AnalyzerCount > 0)
            extras.Add($"{pkg.AnalyzerCount} analyzers");

        return new SolutionTreeNode
        {
            Id = $"pkg:{parentId}:{pkg.Id}@{pkg.Version}",
            Kind = SolutionTreeNodeKind.PackageItem,
            Label = pkg.Id,
            Description = string.Join(" • ", extras),
            Tooltip = $"{pkg.Id} {pkg.Version}{(pkg.IsDirect ? " (Direct)" : " (Transitive)")}",
            Collapsible = pkg.Dependencies.Count > 0 ? TreeItemCollapsibleState.Collapsed : TreeItemCollapsibleState.None,
            ContextValue = pkg.IsDirect ? "csharpDirectPackage" : "csharpTransitivePackage",
            IconId = "package",
            ProjectPath = projectPath,
            PackageNode = pkg,
        };
    }

    private static IReadOnlyList<SolutionTreeNode> GetTransitivePackageChildren(SolutionTreeNode element)
    {
        if (element.PackageNode is not { } pkg)
            return [];
        return [.. pkg.Dependencies.Select(child => CreatePackageTreeNode(element.Id, element.ProjectPath!, child))];
    }

    private static IReadOnlyList<SolutionTreeNode> GetProjectRefChildren(SolutionTreeNode element)
    {
        if (element.TargetGraph is not { } target)
            return [];
        return
        [
            .. target.ProjectReferences.Select(r => new SolutionTreeNode
            {
                Id = $"projref:{element.Id}:{r.Name}",
                Kind = SolutionTreeNodeKind.ProjectRefItem,
                Label = r.Name,
                Description = r.IsDirect ? "Direct" : "Transitive",
                Tooltip = r.FullPath ?? r.MsbuildProject ?? r.Name,
                Collapsible = TreeItemCollapsibleState.None,
                ContextValue = "csharpProjectRefItem",
                IconId = "project",
                FilePath = r.FullPath,
                ProjectPath = element.ProjectPath,
            }),
        ];
    }

    private static IReadOnlyList<SolutionTreeNode> GetAnalyzersGroupChildren(SolutionTreeNode element)
    {
        if (element.TargetGraph is not { } target)
            return [];
        var order = new List<string>();
        var byPkg = new Dictionary<string, List<AnalyzerReferenceInfo>>(StringComparer.Ordinal);
        foreach (var a in target.Analyzers)
        {
            string key = $"{a.PackageId}/{a.PackageVersion}";
            if (!byPkg.TryGetValue(key, out var list))
            {
                list = [];
                byPkg[key] = list;
                order.Add(key);
            }
            list.Add(a);
        }
        return
        [
            .. order.Select(pkgKey => new SolutionTreeNode
            {
                Id = $"anpkg:{element.Id}:{pkgKey}",
                Kind = SolutionTreeNodeKind.AnalyzerPackageGroup,
                Label = pkgKey,
                Description = $"{byPkg[pkgKey].Count} DLL(s)",
                Collapsible = TreeItemCollapsibleState.Collapsed,
                ContextValue = "csharpAnalyzerPackageGroup",
                IconId = "shield",
                ProjectPath = element.ProjectPath,
                Analyzers = byPkg[pkgKey],
            }),
        ];
    }

    private static IReadOnlyList<SolutionTreeNode> GetAnalyzerPackageChildren(SolutionTreeNode element) =>
    [
        .. (element.Analyzers ?? []).Select(a => new SolutionTreeNode
        {
            Id = $"an:{element.Id}:{a.AssemblyName}",
            Kind = SolutionTreeNodeKind.AnalyzerItem,
            Label = a.AssemblyName,
            Description = a.RelativePath,
            Tooltip = a.FullPath ?? a.RelativePath,
            Collapsible = TreeItemCollapsibleState.None,
            ContextValue = "csharpAnalyzerItem",
            IconId = "symbol-interface",
            ProjectPath = element.ProjectPath,
        }),
    ];

    private IReadOnlyList<SolutionTreeNode> GetPropertiesChildren(ParsedProject project)
    {
        var ls = LaunchSettingsParser.LoadProjectLaunchSettings(project.FilePath);
        string? activeName = LaunchSettingsParser.GetSavedLaunchProfile(workspaceState, project.FilePath) ?? ls.DefaultProfileName;
        return
        [
            .. ls.Profiles.Select(prof =>
            {
                bool isActive = prof.Name == activeName;
                var descParts = new List<string> { prof.CommandName };
                if (!string.IsNullOrEmpty(prof.ApplicationUrl))
                    descParts.Add(prof.ApplicationUrl);
                if (isActive)
                    descParts.Add("★ Active");
                return new SolutionTreeNode
                {
                    Id = $"launchprof:{project.FilePath}:{prof.Name}",
                    Kind = SolutionTreeNodeKind.LaunchProfileItem,
                    Label = prof.Name,
                    Description = string.Join(" • ", descParts),
                    Tooltip = $"Launch Profile '{prof.Name}' ({prof.CommandName})",
                    Collapsible = TreeItemCollapsibleState.None,
                    ContextValue = "csharpLaunchProfile",
                    IconId = isActive ? "debug-alt" : "run",
                    ProjectPath = project.FilePath,
                    LaunchProfile = prof,
                };
            }),
        ];
    }

    /// <summary>Directory listing (folders first, then files; build output and dot entries hidden).</summary>
    internal static IReadOnlyList<SolutionTreeNode> GetDirectoryChildren(string dirPath, string projectPath)
    {
        if (!Path.Exists(dirPath))
            return [];
        List<string> names;
        try
        {
            names = [.. System.IO.Directory.EnumerateFileSystemEntries(dirPath).Select(static e => Path.GetFileName(e))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }

        var dirs = new List<SolutionTreeNode>();
        var files = new List<SolutionTreeNode>();

        foreach (string name in names)
        {
            if (IgnoredFsEntries.Contains(name) || name.StartsWith('.'))
                continue;
            string full = SolutionNodeCompat.Join(dirPath, name);
            bool isDirectory;
            try
            {
                // statSync follows symlinks; broken links are skipped.
                if (System.IO.Directory.Exists(full))
                {
                    isDirectory = true;
                }
                else
                {
                    var info = new FileInfo(full);
                    if (info.LinkTarget is not null)
                    {
                        if (info.ResolveLinkTarget(returnFinalTarget: true) is not FileInfo { Exists: true })
                            continue;
                    }
                    else if (!info.Exists)
                    {
                        continue;
                    }
                    isDirectory = false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                continue;
            }

            if (isDirectory)
            {
                dirs.Add(new SolutionTreeNode
                {
                    Id = $"dir:{full}",
                    Kind = SolutionTreeNodeKind.Directory,
                    Label = name,
                    Tooltip = full,
                    Collapsible = TreeItemCollapsibleState.Collapsed,
                    ContextValue = "csharpDirectory",
                    IconId = "folder",
                    FilePath = full,
                    ProjectPath = projectPath,
                });
            }
            else
            {
                // Hide project's own .csproj from root file listing? Keep it visible for quick access!
                files.Add(new SolutionTreeNode
                {
                    Id = $"file:{full}",
                    Kind = SolutionTreeNodeKind.File,
                    Label = name,
                    Tooltip = full,
                    Collapsible = TreeItemCollapsibleState.None,
                    ContextValue = name.EndsWith(".csproj", StringComparison.Ordinal) ? "csharpProjectFile" : "csharpSourceFile",
                    IconId = IconForFile(full),
                    FilePath = full,
                    ProjectPath = projectPath,
                });
            }
        }

        return
        [
            .. dirs.OrderBy(static n => n.Label, SolutionNodeCompat.LocaleComparer),
            .. files.OrderBy(static n => n.Label, SolutionNodeCompat.LocaleComparer),
        ];
    }

    // ------------------------------------------------------------------ registration and commands

    public static SolutionExplorerRegistration RegisterSolutionExplorerView(CSharpHost host, CSharpWorkspaceModel workspaceModel)
    {
        var provider = new SolutionExplorerProvider(host, workspaceModel);
        provider.View = host.RegisterTreeView(ViewId, provider, showCollapseAll: true);
        var subs = host.Context.Subscriptions;

        subs.Add(host.Commands.Register("awacode.csharp.solutionExplorer.refresh", async (_, ct) =>
        {
            var snap = await provider.RefreshAsync(cancellation: ct);
            return new JsonObject
            {
                ["ok"] = true,
                ["projectCount"] = snap.Projects.Count,
                ["activeSolution"] = snap.ActiveSolution?.FilePath,
            };
        }));

        subs.Add(host.Commands.Register("awacode.csharp.solutionExplorer.openFile", async (args, _) =>
        {
            var arg = FirstArg(args);
            string? filePath = CommandJs.PathArg(arg, "filePath", "projectPath");
            if (string.IsNullOrEmpty(filePath))
                return new JsonObject { ["ok"] = false, ["reason"] = "no-file-path" };
            var res = await host.OpenAndShowFileAsync(filePath);
            return WithOpenResult(new JsonObject { ["ok"] = res.Opened, ["filePath"] = filePath }, res);
        }));

        subs.Add(host.Commands.Register("awacode.csharp.solutionExplorer.openProjectFile", async (args, _) =>
        {
            var arg = FirstArg(args);
            string? projPath = CommandJs.PathArg(arg, "projectPath", "filePath");
            if (string.IsNullOrEmpty(projPath))
                return new JsonObject { ["ok"] = false, ["reason"] = "no-project-path" };
            var res = await host.OpenAndShowFileAsync(projPath);
            return WithOpenResult(new JsonObject { ["ok"] = res.Opened, ["projectPath"] = projPath }, res);
        }));

        subs.Add(host.Commands.Register("awacode.csharp.solutionExplorer.buildProject", async (args, _) =>
            await ExecuteDotnetAsync(host, "awacode.csharp.dotnetBuild", provider.ProjectPathArg(FirstArg(args)))));

        subs.Add(host.Commands.Register("awacode.csharp.solutionExplorer.rebuildProject", async (args, _) =>
        {
            string? projPath = provider.ProjectPathArg(FirstArg(args));
            await ExecuteDotnetAsync(host, "awacode.csharp.dotnetClean", projPath);
            return await ExecuteDotnetAsync(host, "awacode.csharp.dotnetBuild", projPath);
        }));

        subs.Add(host.Commands.Register("awacode.csharp.solutionExplorer.cleanProject", async (args, _) =>
            await ExecuteDotnetAsync(host, "awacode.csharp.dotnetClean", provider.ProjectPathArg(FirstArg(args)))));

        subs.Add(host.Commands.Register("awacode.csharp.solutionExplorer.runProject", async (args, _) =>
            await RunProjectAsync(host, provider, FirstArg(args))));

        return new SolutionExplorerRegistration(provider, provider.View is not null);
    }

    private static async Task<JsonNode?> RunProjectAsync(CSharpHost host, SolutionExplorerProvider provider, JsonElement? arg)
    {
        string? projPath = provider.ProjectPathArg(arg) ?? provider.GetStartupProjectPath();

        if (string.IsNullOrEmpty(projPath))
        {
            await host.NotifyAsync(NotifyLevel.Warning, "No project selected or detected to run.");
            return new JsonObject { ["ok"] = false, ["reason"] = "no-project" };
        }

        var settings = host.GetSettings();
        var tooling = ServerDetector.DetectCSharpTooling(settings);
        string? savedProfile = LaunchSettingsParser.GetSavedLaunchProfile(host.WorkspaceStore, projPath);
        var cliArgs = new List<string> { "run", "--project", projPath, "-c", settings.BuildConfiguration };
        if (!string.IsNullOrEmpty(savedProfile))
        {
            cliArgs.Add("--launch-profile");
            cliArgs.Add(savedProfile);
        }

        if (arg is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("dryRun", out var dry) && IsTruthy(dry))
        {
            return new JsonObject
            {
                ["ok"] = true,
                ["dryRun"] = true,
                ["command"] = tooling.Dotnet.Path ?? "dotnet",
                ["args"] = ToJsonArray(cliArgs),
                ["projectPath"] = projPath,
                ["launchProfile"] = savedProfile,
            };
        }

        if (string.IsNullOrEmpty(tooling.Dotnet.Path))
        {
            await host.NotifyAsync(NotifyLevel.Error, "dotnet CLI not found.");
            return new JsonObject { ["ok"] = false, ["reason"] = "dotnet-not-found" };
        }

        if (!host.Workspace.IsTrusted)
        {
            await host.NotifyAsync(NotifyLevel.Warning, "工作区未受信任，不能运行项目。");
            return new JsonObject { ["ok"] = false, ["reason"] = "untrusted" };
        }

        // A terminal shows live output, accepts input and Ctrl+C, and lets servers run for as long as they need.
        host.Log($"Running in terminal: dotnet {string.Join(' ', cliArgs)}");
        if (provider.runTerminals.Remove(projPath, out var previous))
            previous.Dispose();
        var terminal = host.Window.CreateTerminal(new TerminalOptions($"▶ {SolutionNodeCompat.Basename(projPath, SolutionNodeCompat.Extname(projPath))}")
        {
            Cwd = SolutionNodeCompat.Dirname(projPath),
            ShellPath = tooling.Dotnet.Path,
            ShellArgs = cliArgs,
        });
        provider.runTerminals[projPath] = terminal;
        terminal.Show();
        return new JsonObject
        {
            ["ok"] = true,
            ["terminal"] = terminal.Name,
            ["projectPath"] = projPath,
            ["args"] = ToJsonArray(cliArgs),
        };
    }

    private static async Task<JsonNode?> ExecuteDotnetAsync(CSharpHost host, string command, string? projPath)
    {
        var result = string.IsNullOrEmpty(projPath)
            ? await host.ExecuteCommandAsync(command)
            : await host.ExecuteCommandAsync(command, new JsonObject { ["target"] = projPath });
        return result is { ValueKind: not JsonValueKind.Undefined } e ? JsonNode.Parse(e.GetRawText()) : null;
    }

    private static JsonObject WithOpenResult(JsonObject obj, OpenFileResult res)
    {
        obj["opened"] = res.Opened;
        obj["shown"] = res.Shown;
        if (res.Uri is not null)
            obj["uri"] = res.Uri;
        return obj;
    }

    /// <summary>The project an argument refers to; a source file or folder stands for the project that owns it.</summary>
    private string? ProjectPathArg(JsonElement? arg)
    {
        if (CommandJs.PathArg(arg, "projectPath") is not { } path) return null;
        path = SolutionNodeCompat.Resolve(path);
        if (CommandJs.IsProjectFile(path) || SolutionFilterFile.IsFilter(path) || path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            return path;
        return workspaceModel.FindOwningProject(path, EnsureSnapshot())?.FilePath ?? path;
    }

    private static JsonElement? FirstArg(CommandArgs args) => args.Count > 0 ? args[0] : null;

    private static bool IsTruthy(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.Object or JsonValueKind.Array => true,
        JsonValueKind.String => e.GetString() is { Length: > 0 },
        JsonValueKind.Number => e.TryGetDouble(out double d) && d != 0 && !double.IsNaN(d),
        _ => false,
    };

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var arr = new JsonArray();
        foreach (string v in values)
            arr.Add((JsonNode?)JsonValue.Create(v));
        return arr;
    }
}
