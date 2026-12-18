using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaRust;

public enum RustExplorerNodeKind
{
    Crate,
    Bin,
    Example,
    Test,
}

public sealed record RustExplorerNode
{
    public required string Id { get; init; }
    public required RustExplorerNodeKind Kind { get; init; }
    public required string Label { get; init; }
    public string? Description { get; init; }
    public string? Tooltip { get; init; }
    public required string ContextValue { get; init; }
    public required string IconId { get; init; }
    public TreeItemCollapsibleState Collapsible { get; init; }
    public string? CrateName { get; init; }
    public string? CrateDir { get; init; }
    public string? TargetName { get; init; }
    public string? FilePath { get; init; }
    public string? TestFullPath { get; init; }
    public int? Line { get; init; }
}

/// <summary>
/// Cargo Workspace &amp; Tests Explorer TreeView (<c>awacode.rust.explorer</c>):
/// Workspace Crates → Binary / Example targets &amp; discovered <c>#[test]</c> / <c>#[tokio::test]</c> functions.
/// </summary>
public sealed class RustExplorerProvider : TreeDataProvider<RustExplorerNode>
{
    public const string ViewId = "awacode.rust.explorer";

    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.Ordinal)
    {
        ".git", "target", "node_modules", "dist", "build", ".idea", ".vscode",
    };

    private readonly Lock gate = new();
    private readonly Dictionary<string, RustExplorerNode> nodesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<RustExplorerNode>> childrenByParent = new(StringComparer.Ordinal);
    private IReadOnlyList<RustExplorerNode> rootNodes = [];
    private CargoWorkspaceSnapshot snapshot = CargoWorkspaceSnapshot.Empty;

    public IRustTreeView? View { get; internal set; }

    public void UpdateSnapshot(CargoWorkspaceSnapshot nextSnapshot)
    {
        lock (gate)
        {
            snapshot = nextSnapshot;
            RebuildLocked();
        }
        if (View is { } view)
        {
            view.Message = rootNodes.Count == 0
                ? "No Cargo crates found in workspace."
                : null;
            view.Refresh();
        }
    }

    public RustExplorerNode? FindNodeById(string? rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
            return null;
        string normalized = rawId.StartsWith("id:", StringComparison.Ordinal) ? rawId[3..] : rawId;
        lock (gate)
            return nodesById.GetValueOrDefault(normalized);
    }

    public override Task<IReadOnlyList<RustExplorerNode>> GetRootsAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult(rootNodes);
    }

    public override Task<IReadOnlyList<RustExplorerNode>> GetChildrenAsync(RustExplorerNode element, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult<IReadOnlyList<RustExplorerNode>>(childrenByParent.TryGetValue(element.Id, out var kids) ? kids : []);
    }

    public override TreeItem GetTreeItem(RustExplorerNode element)
    {
        Command? clickCommand = element.FilePath is { Length: > 0 } fp
            ? new Command(
                "awacode.rust.explorer.openItem",
                element.Kind == RustExplorerNodeKind.Test ? "Open Test" : "Open File",
                [JsonValue.Create(fp), JsonValue.Create((element.Line ?? 0) + 1)])
            : null;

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
        var roots = new List<RustExplorerNode>();

        var packageManifests = snapshot.Manifests.Where(static m => m.Package is not null).ToList();
        var cratesToShow = packageManifests.Count > 0 ? packageManifests : snapshot.Manifests.ToList();

        foreach (var manifest in cratesToShow)
        {
            if (string.IsNullOrEmpty(manifest.Dir) || !Directory.Exists(manifest.Dir))
                continue;

            string crateDir = manifest.Dir;
            string crateName = manifest.Package?.Name
                ?? Path.GetFileName(crateDir.TrimEnd('/', '\\'))
                ?? "workspace";
            string? version = manifest.Package?.Version ?? (manifest.Package?.VersionWorkspace == true ? "workspace" : null);
            string? edition = manifest.Package?.Edition ?? snapshot.WorkspaceManifest?.Workspace?.PackageEdition;
            string desc = version is not null
                ? (edition is not null ? $"v{version} · ed.{edition}" : $"v{version}")
                : (edition is not null ? $"ed.{edition}" : "workspace");

            string crateId = $"crate:{crateDir}";
            var children = new List<RustExplorerNode>();

            if (manifest.Package is not null)
            {
                CollectBinTargets(manifest, crateName, crateDir, crateId, children);
                CollectExampleTargets(crateName, crateDir, crateId, children);
                CollectTestTargets(crateName, crateDir, crateId, children);
            }

            var crateNode = new RustExplorerNode
            {
                Id = crateId,
                Kind = RustExplorerNodeKind.Crate,
                Label = crateName,
                Description = desc,
                Tooltip = manifest.FilePath ?? crateDir,
                ContextValue = "rustCrate",
                IconId = "package",
                Collapsible = children.Count > 0
                    ? (cratesToShow.Count <= 3 ? TreeItemCollapsibleState.Expanded : TreeItemCollapsibleState.Collapsed)
                    : TreeItemCollapsibleState.None,
                CrateName = crateName,
                CrateDir = crateDir,
                FilePath = manifest.FilePath,
            };

            roots.Add(crateNode);
            nodesById[crateNode.Id] = crateNode;
            childrenByParent[crateNode.Id] = children;
        }

        rootNodes = roots;
    }

    private void CollectBinTargets(ParsedCargoToml manifest, string crateName, string crateDir, string crateId, List<RustExplorerNode> output)
    {
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);

        // Explicit [[bin]] declarations
        foreach (var bin in manifest.Bins)
        {
            string name = bin.Name is { Length: > 0 } n ? n : crateName;
            string? path = bin.Path is { Length: > 0 } p
                ? PathUtil.Resolve(Path.Join(crateDir, p))
                : Path.Join(crateDir, "src", "main.rs");
            if (!seenNames.Add(name))
                continue;
            seenPaths.Add(path);
            AddBinNode(crateName, crateDir, crateId, name, path, output);
        }

        // Default src/main.rs
        string defaultMain = Path.Join(crateDir, "src", "main.rs");
        if (File.Exists(defaultMain) && !seenPaths.Contains(defaultMain) && seenNames.Add(crateName))
        {
            seenPaths.Add(defaultMain);
            AddBinNode(crateName, crateDir, crateId, crateName, defaultMain, output);
        }

        // Additional binaries under src/bin/*.rs or src/bin/*/main.rs
        string srcBinDir = Path.Join(crateDir, "src", "bin");
        if (Directory.Exists(srcBinDir))
        {
            foreach (var (name, path) in EnumerateTargetSources(srcBinDir))
            {
                if (!seenPaths.Contains(path) && seenNames.Add(name))
                {
                    seenPaths.Add(path);
                    AddBinNode(crateName, crateDir, crateId, name, path, output);
                }
            }
        }
    }

    private void AddBinNode(string crateName, string crateDir, string crateId, string binName, string filePath, List<RustExplorerNode> output)
    {
        string id = $"{crateId}|bin:{binName}";
        var node = new RustExplorerNode
        {
            Id = id,
            Kind = RustExplorerNodeKind.Bin,
            Label = binName,
            Description = "bin",
            Tooltip = $"Binary target `{binName}` ({filePath})",
            ContextValue = "rustBin",
            IconId = "terminal",
            Collapsible = TreeItemCollapsibleState.None,
            CrateName = crateName,
            CrateDir = crateDir,
            TargetName = binName,
            FilePath = File.Exists(filePath) ? filePath : null,
        };
        output.Add(node);
        nodesById[node.Id] = node;
    }

    private void CollectExampleTargets(string crateName, string crateDir, string crateId, List<RustExplorerNode> output)
    {
        string examplesDir = Path.Join(crateDir, "examples");
        if (!Directory.Exists(examplesDir))
            return;

        foreach (var (name, path) in EnumerateTargetSources(examplesDir))
        {
            string id = $"{crateId}|example:{name}";
            var node = new RustExplorerNode
            {
                Id = id,
                Kind = RustExplorerNodeKind.Example,
                Label = name,
                Description = "example",
                Tooltip = $"Example target `{name}` ({path})",
                ContextValue = "rustExample",
                IconId = "play",
                Collapsible = TreeItemCollapsibleState.None,
                CrateName = crateName,
                CrateDir = crateDir,
                TargetName = name,
                FilePath = path,
            };
            output.Add(node);
            nodesById[node.Id] = node;
        }
    }

    private void CollectTestTargets(string crateName, string crateDir, string crateId, List<RustExplorerNode> output)
    {
        var rsFiles = new List<string>();
        foreach (string sub in (ReadOnlySpan<string>)["src", "tests"])
        {
            string dir = Path.Join(crateDir, sub);
            if (Directory.Exists(dir))
                WalkRustFiles(dir, rsFiles, depth: 0, maxDepth: 5);
        }
        rsFiles.Sort(StringComparer.Ordinal);

        foreach (string filePath in rsFiles)
        {
            string text;
            try { text = File.ReadAllText(filePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            string rel = PathUtil.Relative(crateDir, filePath);
            foreach (var test in RustCodeLensProvider.ScanTests(text.AsSpan()))
            {
                string id = $"{crateId}|test:{rel}:{test.FullPath}:{test.FnLine}";
                var node = new RustExplorerNode
                {
                    Id = id,
                    Kind = RustExplorerNodeKind.Test,
                    Label = test.FullPath,
                    Description = rel,
                    Tooltip = $"{test.FullPath} ({filePath}:{test.FnLine + 1})",
                    ContextValue = "rustTest",
                    IconId = "beaker",
                    Collapsible = TreeItemCollapsibleState.None,
                    CrateName = crateName,
                    CrateDir = crateDir,
                    FilePath = filePath,
                    TestFullPath = test.FullPath,
                    Line = test.FnLine,
                };
                output.Add(node);
                nodesById[node.Id] = node;
            }
        }
    }

    private static List<(string Name, string Path)> EnumerateTargetSources(string dir)
    {
        var found = new List<(string Name, string Path)>();
        try
        {
            string[] entries = [.. Directory.EnumerateFileSystemEntries(dir)];
            Array.Sort(entries, StringComparer.Ordinal);
            foreach (string entry in entries)
            {
                string name = Path.GetFileName(entry);
                if (name.EndsWith(".rs", StringComparison.OrdinalIgnoreCase) && File.Exists(entry))
                {
                    found.Add((Path.GetFileNameWithoutExtension(name), entry));
                }
                else if (Directory.Exists(entry))
                {
                    string mainRs = Path.Join(entry, "main.rs");
                    if (File.Exists(mainRs))
                        found.Add((name, mainRs));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore unreadable target directory.
        }
        return found;
    }

    private static void WalkRustFiles(string dir, List<string> results, int depth, int maxDepth)
    {
        if (depth > maxDepth)
            return;

        string[] entries;
        try { entries = [.. Directory.EnumerateFileSystemEntries(dir)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }

        Array.Sort(entries, StringComparer.Ordinal);
        foreach (string entry in entries)
        {
            string name = Path.GetFileName(entry);
            if (name.EndsWith(".rs", StringComparison.OrdinalIgnoreCase) && File.Exists(entry))
                results.Add(entry);
            else if (Directory.Exists(entry) && !IgnoredDirs.Contains(name) && !name.StartsWith('.'))
                WalkRustFiles(entry, results, depth + 1, maxDepth);
        }
    }
}
