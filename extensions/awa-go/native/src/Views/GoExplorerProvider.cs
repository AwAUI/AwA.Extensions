using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaGo;

public enum GoExplorerNodeKind
{
    Module,
    Package,
    Test,
}

public sealed record GoExplorerNode
{
    public required string Id { get; init; }
    public required GoExplorerNodeKind Kind { get; init; }
    public required string Label { get; init; }
    public string? Description { get; init; }
    public string? Tooltip { get; init; }
    public required string ContextValue { get; init; }
    public required string IconId { get; init; }
    public TreeItemCollapsibleState Collapsible { get; init; }
    public string? ModuleDir { get; init; }
    public string? PackageDir { get; init; }
    public string? FilePath { get; init; }
    public string? TestName { get; init; }
    public string? TestKind { get; init; }
    public int? Line { get; init; }
}

/// <summary>
/// Go Packages &amp; Tests Explorer TreeView (<c>awacode.go.explorer</c>):
/// Module → Package → Test / Benchmark / Fuzz / Example functions.
/// </summary>
public sealed class GoExplorerProvider : TreeDataProvider<GoExplorerNode>
{
    public const string ViewId = "awacode.go.explorer";

    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.Ordinal)
    {
        ".git", "node_modules", "vendor", "dist", "build", "bin", ".idea", ".vscode", "target", "testdata",
    };

    private readonly Lock gate = new();
    private readonly Dictionary<string, GoExplorerNode> nodesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<GoExplorerNode>> childrenByParent = new(StringComparer.Ordinal);
    private IReadOnlyList<GoExplorerNode> rootNodes = [];
    private GoWorkspaceSnapshot snapshot = new();

    public IGoTreeView? View { get; internal set; }

    public void UpdateSnapshot(GoWorkspaceSnapshot nextSnapshot)
    {
        lock (gate)
        {
            snapshot = nextSnapshot;
            RebuildLocked();
        }
        if (View is { } view)
        {
            view.Message = rootNodes.Count == 0
                ? "No Go modules or packages found in workspace."
                : null;
            view.Refresh();
        }
    }

    public GoExplorerNode? FindNodeById(string? rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
            return null;
        string normalized = rawId.StartsWith("id:", StringComparison.Ordinal) ? rawId[3..] : rawId;
        lock (gate)
            return nodesById.GetValueOrDefault(normalized);
    }

    public override Task<IReadOnlyList<GoExplorerNode>> GetRootsAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult(rootNodes);
    }

    public override Task<IReadOnlyList<GoExplorerNode>> GetChildrenAsync(GoExplorerNode element, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult<IReadOnlyList<GoExplorerNode>>(childrenByParent.TryGetValue(element.Id, out var kids) ? kids : []);
    }

    public override TreeItem GetTreeItem(GoExplorerNode element)
    {
        Command? clickCommand = element.Kind switch
        {
            GoExplorerNodeKind.Test when element.FilePath is { Length: > 0 } fp =>
                new Command("awacode.go.explorer.openItem", "Open Test", [JsonValue.Create(fp), JsonValue.Create((element.Line ?? 0) + 1)]),
            GoExplorerNodeKind.Module when element.FilePath is { Length: > 0 } fp =>
                new Command("awacode.go.explorer.openItem", "Open go.mod", [JsonValue.Create(fp), JsonValue.Create(1)]),
            _ => null,
        };

        Uri? resourceUri = null;
        if (element.FilePath is { Length: > 0 } path && Path.IsPathFullyQualified(path))
        {
            try { resourceUri = new Uri(path); }
            catch (UriFormatException) { }
        }

        return new TreeItem(element.Label)
        {
            Id = element.Id,
            Description = element.Description,
            Tooltip = element.Tooltip,
            CollapsibleState = element.Collapsible,
            ContextValue = element.ContextValue,
            IconId = element.IconId,
            Command = clickCommand,
            ResourceUri = resourceUri,
        };
    }

    private void RebuildLocked()
    {
        nodesById.Clear();
        childrenByParent.Clear();
        var roots = new List<GoExplorerNode>();

        var moduleDirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mod in snapshot.Modules)
        {
            if (!string.IsNullOrEmpty(mod.Dir))
                moduleDirs.Add(mod.Dir);
        }

        if (snapshot.Modules.Count > 0)
        {
            foreach (var mod in snapshot.Modules)
            {
                if (string.IsNullOrEmpty(mod.Dir) || !Directory.Exists(mod.Dir))
                    continue;
                string modId = $"mod:{mod.Dir}";
                string label = !string.IsNullOrEmpty(mod.ModulePath)
                    ? mod.ModulePath
                    : Path.GetFileName(mod.Dir.TrimEnd('/', '\\'));
                var packageNodes = DiscoverPackages(mod.Dir, modId, moduleDirs);
                var modNode = new GoExplorerNode
                {
                    Id = modId,
                    Kind = GoExplorerNodeKind.Module,
                    Label = label,
                    Description = string.IsNullOrEmpty(mod.GoVersion) ? null : $"go {mod.GoVersion}",
                    Tooltip = mod.FilePath ?? mod.Dir,
                    ContextValue = "goModule",
                    IconId = "package",
                    Collapsible = packageNodes.Count > 0
                        ? (snapshot.Modules.Count <= 3 ? TreeItemCollapsibleState.Expanded : TreeItemCollapsibleState.Collapsed)
                        : TreeItemCollapsibleState.None,
                    ModuleDir = mod.Dir,
                    FilePath = mod.FilePath,
                };
                roots.Add(modNode);
                nodesById[modNode.Id] = modNode;
                childrenByParent[modNode.Id] = packageNodes;
            }
        }
        else
        {
            foreach (string root in snapshot.Roots)
            {
                if (!Directory.Exists(root))
                    continue;
                string modId = $"root:{root}";
                var packageNodes = DiscoverPackages(root, modId, moduleDirs);
                if (packageNodes.Count == 0)
                    continue;
                var rootNode = new GoExplorerNode
                {
                    Id = modId,
                    Kind = GoExplorerNodeKind.Module,
                    Label = Path.GetFileName(root.TrimEnd('/', '\\')) is { Length: > 0 } name ? name : root,
                    Tooltip = root,
                    ContextValue = "goModule",
                    IconId = "package",
                    Collapsible = TreeItemCollapsibleState.Expanded,
                    ModuleDir = root,
                };
                roots.Add(rootNode);
                nodesById[rootNode.Id] = rootNode;
                childrenByParent[rootNode.Id] = packageNodes;
            }
        }

        rootNodes = roots;
    }

    private List<GoExplorerNode> DiscoverPackages(string moduleDir, string moduleId, HashSet<string> allModuleDirs)
    {
        var packageDirs = new List<string>();
        WalkGoPackageDirs(moduleDir, moduleDir, allModuleDirs, packageDirs, depth: 0, maxDepth: 5);
        packageDirs.Sort(StringComparer.Ordinal);

        var packages = new List<GoExplorerNode>(packageDirs.Count);
        foreach (string pkgDir in packageDirs)
        {
            string rel = Js.Relative(moduleDir, pkgDir);
            string displayName = string.IsNullOrEmpty(rel) || rel == "." ? "." : "./" + rel;
            string pkgId = $"{moduleId}|pkg:{pkgDir}";

            var tests = DiscoverTestsInPackage(pkgDir, pkgId);
            var pkgNode = new GoExplorerNode
            {
                Id = pkgId,
                Kind = GoExplorerNodeKind.Package,
                Label = displayName,
                Description = tests.Count > 0 ? $"{tests.Count} test{(tests.Count == 1 ? "" : "s")}" : null,
                Tooltip = pkgDir,
                ContextValue = "goPackage",
                IconId = "folder",
                Collapsible = tests.Count > 0 ? TreeItemCollapsibleState.Collapsed : TreeItemCollapsibleState.None,
                ModuleDir = moduleDir,
                PackageDir = pkgDir,
            };

            packages.Add(pkgNode);
            nodesById[pkgNode.Id] = pkgNode;
            childrenByParent[pkgNode.Id] = tests;
        }

        return packages;
    }

    private List<GoExplorerNode> DiscoverTestsInPackage(string pkgDir, string pkgId)
    {
        string[] testFiles;
        try
        {
            testFiles = [.. Directory.EnumerateFiles(pkgDir, "*_test.go", SearchOption.TopDirectoryOnly)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }

        Array.Sort(testFiles, StringComparer.Ordinal);
        var nodes = new List<GoExplorerNode>();

        foreach (string filePath in testFiles)
        {
            string text;
            try
            {
                text = File.ReadAllText(filePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            string fileName = Path.GetFileName(filePath);
            foreach (var test in GoTestCodeLensProvider.ScanGoTests(text.AsSpan()))
            {
                string testId = $"{pkgId}|test:{fileName}:{test.Name}:{test.Line}";
                var node = new GoExplorerNode
                {
                    Id = testId,
                    Kind = GoExplorerNodeKind.Test,
                    Label = test.Name,
                    Description = test.Kind == "test" ? fileName : $"{test.Kind} · {fileName}",
                    Tooltip = $"{test.Name} ({filePath}:{test.Line + 1})",
                    ContextValue = "goTest",
                    IconId = test.Kind == "benchmark" ? "dashboard" : "beaker",
                    Collapsible = TreeItemCollapsibleState.None,
                    PackageDir = pkgDir,
                    FilePath = filePath,
                    TestName = test.Name,
                    TestKind = test.Kind,
                    Line = test.Line,
                };
                nodes.Add(node);
                nodesById[node.Id] = node;
            }
        }

        return nodes;
    }

    private static void WalkGoPackageDirs(
        string dir,
        string rootModuleDir,
        HashSet<string> allModuleDirs,
        List<string> results,
        int depth,
        int maxDepth)
    {
        if (depth > maxDepth)
            return;

        if (depth > 0 && allModuleDirs.Contains(dir))
            return;

        string[] entries;
        try
        {
            entries = [.. Directory.EnumerateFileSystemEntries(dir)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return;
        }

        bool hasGoFile = false;
        var subDirs = new List<string>();
        foreach (string entry in entries)
        {
            string name = Path.GetFileName(entry);
            if (name.EndsWith(".go", StringComparison.OrdinalIgnoreCase) && File.Exists(entry))
            {
                hasGoFile = true;
            }
            else if (Directory.Exists(entry) && !IgnoredDirs.Contains(name) && !name.StartsWith('.') && !name.StartsWith('_'))
            {
                subDirs.Add(entry);
            }
        }

        if (hasGoFile)
            results.Add(dir);

        subDirs.Sort(StringComparer.Ordinal);
        foreach (string sub in subDirs)
            WalkGoPackageDirs(sub, rootModuleDir, allModuleDirs, results, depth + 1, maxDepth);
    }
}
