// Explorer TreeView (`awacode.typescript.npmScripts`, "NPM 脚本") displaying detected workspace packages and runnable
// NPM scripts with codicons and click-to-run commands. Port of src/views/npmScriptsTreeProvider.ts.

using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaTypeScript;

/// <summary><c>Kind</c>: <c>package</c> | <c>script</c> | <c>empty</c> (TS <c>NpmTreeNode</c> union).</summary>
public sealed class NpmTreeNode
{
    public required string Kind { get; init; }
    public required string Id { get; init; }
    public ParsedPackageJson? Pkg { get; init; }
    public string? PackageManager { get; init; }
    public string? ScriptName { get; init; }
    public string? ScriptCommand { get; init; }
    public string? Message { get; init; }

    /// <summary>The node as a command argument (what the TS tree passed to <c>runNpmScript</c>).</summary>
    public JsonObject ToJson()
    {
        var obj = new JsonObject { ["kind"] = Kind, ["id"] = Id };
        if (Kind == "empty")
        {
            obj["message"] = Message;
            return obj;
        }
        obj["pkg"] = Pkg?.ToJson();
        if (Kind == "script")
        {
            obj["scriptName"] = ScriptName;
            obj["scriptCommand"] = ScriptCommand;
        }
        obj["packageManager"] = PackageManager;
        return obj;
    }
}

public sealed class NpmScriptsTreeProvider : TreeDataProvider<NpmTreeNode>
{
    public const string ViewId = "awacode.typescript.npmScripts";

    private readonly ITypeScriptHost host;
    private readonly TsWorkspaceModel workspaceModel;

    public NpmScriptsTreeProvider(ITypeScriptHost host, TsWorkspaceModel workspaceModel)
    {
        this.host = host;
        this.workspaceModel = workspaceModel;
    }

    /// <summary>Fires <c>onDidChangeTreeData</c> (set once the view is registered).</summary>
    public Action? ViewRefresh { get; set; }

    public TsWorkspaceSnapshot Refresh(CancellationToken cancellation = default)
    {
        var settings = host.GetSettings();
        var snap = workspaceModel.Scan(host.GetWorkspaceRoots(), new WorkspaceScanOptions
        {
            PackageManagerSetting = settings.PackageManager,
            Tsdk = settings.Tsdk,
        }, cancellation);
        try
        {
            ViewRefresh?.Invoke();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Keep the snapshot even when the view transport is gone.
        }
        return snap;
    }

    public override TreeItem GetTreeItem(NpmTreeNode element)
    {
        if (element.Kind == "empty")
        {
            return new TreeItem(element.Message ?? "")
            {
                Id = element.Id,
                CollapsibleState = TreeItemCollapsibleState.None,
                ContextValue = "awaNpmEmpty",
                IconId = "info",
            };
        }

        var pkg = element.Pkg!;
        if (element.Kind == "package")
        {
            int scriptCount = pkg.Scripts.Count;
            string label = pkg.RelativeDir == "." ? pkg.Name : $"{pkg.Name} ({pkg.RelativeDir})";
            return new TreeItem(label)
            {
                Id = element.Id,
                CollapsibleState = scriptCount > 0 ? TreeItemCollapsibleState.Expanded : TreeItemCollapsibleState.None,
                Description = $"v{pkg.Version} · {element.PackageManager} · {scriptCount} scripts",
                Tooltip = $"{pkg.FilePath}\nPackage Manager: {element.PackageManager}\nScripts: {scriptCount}\nDependencies: {pkg.AllDependencies.Count}",
                ContextValue = "awaNpmPackage",
                IconId = "package",
            };
        }

        string scriptName = element.ScriptName ?? "";
        return new TreeItem(scriptName)
        {
            Id = element.Id,
            CollapsibleState = TreeItemCollapsibleState.None,
            Description = element.ScriptCommand,
            Tooltip = $"Run: {element.PackageManager} run {scriptName}\nCommand: {element.ScriptCommand}\nDir: {pkg.DirPath}",
            ContextValue = "awaNpmScript",
            IconId = PickScriptIcon(scriptName),
            Command = new Command("awacode.typescript.runNpmScript", $"Run {scriptName}", [element.ToJson()]),
        };
    }

    /// <summary>The TS <c>getChildren(element?)</c>; null returns the roots.</summary>
    public IReadOnlyList<NpmTreeNode> GetChildren(NpmTreeNode? element = null)
    {
        var snap = workspaceModel.GetSnapshot() ?? Refresh();
        string pm = snap.PackageManager.PackageManager;

        if (element is null)
        {
            if (snap.Packages.Count == 0)
            {
                return [new NpmTreeNode { Kind = "empty", Id = "awa-npm-empty", Message = "未检测到 package.json (No package.json found)" }];
            }
            return [.. snap.Packages.Select(pkg => new NpmTreeNode
            {
                Kind = "package",
                Id = $"pkg:{pkg.FilePath}",
                Pkg = pkg,
                PackageManager = pm,
            })];
        }

        if (element.Kind == "package" && element.Pkg is { } parent)
        {
            var entries = JsCollator.StableSorted(parent.Scripts, static (a, b) => JsCollator.Compare(a.Key, b.Key));
            if (entries.Count == 0)
            {
                return [new NpmTreeNode { Kind = "empty", Id = $"empty:{parent.FilePath}", Message = "无脚本 (No scripts defined)" }];
            }
            return [.. entries.Select(e => new NpmTreeNode
            {
                Kind = "script",
                Id = $"script:{parent.FilePath}:{e.Key}",
                Pkg = parent,
                ScriptName = e.Key,
                ScriptCommand = e.Value,
                PackageManager = element.PackageManager,
            })];
        }

        return [];
    }

    public override Task<IReadOnlyList<NpmTreeNode>> GetRootsAsync(CancellationToken cancellation) =>
        Task.FromResult(GetChildren(null));

    public override Task<IReadOnlyList<NpmTreeNode>> GetChildrenAsync(NpmTreeNode element, CancellationToken cancellation) =>
        Task.FromResult(GetChildren(element));

    public static string PickScriptIcon(string scriptName)
    {
        string lower = scriptName.ToLowerInvariant();
        bool Has(string s) => lower.Contains(s, StringComparison.Ordinal);
        if (Has("test") || Has("spec")) return "beaker";
        if (Has("build") || Has("compile") || Has("pack")) return "tools";
        if (Has("lint") || Has("check") || Has("type")) return "checklist";
        if (Has("dev") || Has("start") || Has("serve") || Has("watch")) return "debug-start";
        if (Has("clean")) return "trash";
        return "play";
    }

    /// <summary><c>registerNpmScriptsView</c>: the provider plus whether the host accepted the tree view.</summary>
    public static (NpmScriptsTreeProvider Provider, bool Registered) RegisterNpmScriptsView(ITypeScriptHost host, TsWorkspaceModel workspaceModel)
    {
        var provider = new NpmScriptsTreeProvider(host, workspaceModel);
        var refresh = host.RegisterTreeView(ViewId, provider, showCollapseAll: true);
        provider.ViewRefresh = refresh;
        return (provider, refresh is not null);
    }
}
