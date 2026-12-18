// Port of src/views/environmentsTreeProvider.ts: Explorer TreeView (`awacode.python.environments`, "Python 环境与依赖").
// Displays discovered Python interpreters/virtual environments (with active marker + click-to-select) and project
// dependencies parsed from pyproject.toml & requirements*.txt.

using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaPython;

public abstract record PythonEnvTreeNode(string Id);

/// <summary><see cref="GroupKind"/>: <c>interpreters</c> | <c>dependencies</c>.</summary>
public sealed record EnvGroupNode(string Id, string GroupKind, string Label, int Count) : PythonEnvTreeNode(Id);

public sealed record InterpreterNode(string Id, PythonInterpreterInfo Interpreter, bool IsActive) : PythonEnvTreeNode(Id);

public sealed record DependencyNode(string Id, PythonDependencyInfo Dependency) : PythonEnvTreeNode(Id);

public sealed record EnvEmptyNode(string Id, string Message) : PythonEnvTreeNode(Id);

public sealed class PythonEnvironmentsTreeProvider : TreeDataProvider<PythonEnvTreeNode>
{
    public const string ViewId = "awacode.python.environments";

    private readonly IPythonRuntime runtime;
    private readonly PythonWorkspaceModel workspaceModel;

    public PythonEnvironmentsTreeProvider(IPythonRuntime runtime, PythonWorkspaceModel workspaceModel)
    {
        this.runtime = runtime;
        this.workspaceModel = workspaceModel;
    }

    /// <summary>The registered view (null when the host has no tree views, or in tests).</summary>
    public TreeView<PythonEnvTreeNode>? View { get; set; }

    /// <summary>Raised after every refresh (the <c>onDidChangeTreeData</c> event).</summary>
    public event Action? DidChangeTreeData;

    public async Task<PythonWorkspaceSnapshot> RefreshAsync(CancellationToken cancellation = default)
    {
        var settings = runtime.GetSettings();
        var snap = await workspaceModel.ScanAsync(runtime.GetWorkspaceRoots(), new WorkspaceScanOptions
        {
            WorkspaceState = runtime.WorkspaceStore,
            DefaultInterpreterPath = settings.DefaultInterpreterPath,
        }, cancellation).ConfigureAwait(true);
        View?.Refresh();
        DidChangeTreeData?.Invoke();
        return snap;
    }

    public override TreeItem GetTreeItem(PythonEnvTreeNode element)
    {
        switch (element)
        {
            case EnvGroupNode group:
                return new TreeItem(group.Label)
                {
                    Id = group.Id,
                    Description = group.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    CollapsibleState = TreeItemCollapsibleState.Expanded,
                    ContextValue = group.GroupKind == "interpreters" ? "awaPythonInterpretersGroup" : "awaPythonDependenciesGroup",
                    IconId = group.GroupKind == "interpreters" ? "vm" : "library",
                };

            case InterpreterNode interp:
            {
                var info = interp.Interpreter;
                return new TreeItem(interp.IsActive ? $"★ {info.DisplayLabel}" : info.DisplayLabel)
                {
                    Id = interp.Id,
                    Description = $"{info.Kind} · {info.Path}",
                    Tooltip = $"{info.DisplayLabel}\nKind: {info.Kind}\nPath: {info.Path}{(interp.IsActive ? "\n(Active Interpreter)" : "")}",
                    CollapsibleState = TreeItemCollapsibleState.None,
                    ContextValue = "awaPythonInterpreter",
                    IconId = interp.IsActive ? "check" : "terminal-python",
                    Command = new Command("awacode.python.selectInterpreter", "Select Interpreter", [JsonValue.Create(info.Path)]),
                };
            }

            case DependencyNode dep:
            {
                var d = dep.Dependency;
                string extrasStr = d.Extras.Count > 0 ? $"[{string.Join(',', d.Extras)}]" : "";
                return new TreeItem($"{d.Name}{extrasStr}")
                {
                    Id = dep.Id,
                    Description = $"{(d.Specifier.Length > 0 ? d.Specifier : "*")} · {d.Group}",
                    Tooltip = $"{d.Name}{extrasStr} {d.Specifier}\nGroup: {d.Group}\nSource: {Path.GetFileName(d.SourceFile)}",
                    CollapsibleState = TreeItemCollapsibleState.None,
                    ContextValue = "awaPythonDependency",
                    IconId = "package",
                };
            }

            default:
                return new TreeItem(element is EnvEmptyNode empty ? empty.Message : element.Id)
                {
                    Id = element.Id,
                    CollapsibleState = TreeItemCollapsibleState.None,
                    ContextValue = "awaPythonEmpty",
                    IconId = "info",
                };
        }
    }

    public override async Task<IReadOnlyList<PythonEnvTreeNode>> GetRootsAsync(CancellationToken cancellation)
    {
        var snap = workspaceModel.GetSnapshot() ?? await RefreshAsync(cancellation).ConfigureAwait(true);
        return GetChildren(null, snap);
    }

    public override async Task<IReadOnlyList<PythonEnvTreeNode>> GetChildrenAsync(PythonEnvTreeNode element, CancellationToken cancellation)
    {
        var snap = workspaceModel.GetSnapshot() ?? await RefreshAsync(cancellation).ConfigureAwait(true);
        return GetChildren(element, snap);
    }

    /// <summary>Synchronous <c>getChildren</c> over a known snapshot.</summary>
    public static IReadOnlyList<PythonEnvTreeNode> GetChildren(PythonEnvTreeNode? element, PythonWorkspaceSnapshot snap)
    {
        if (element is null)
        {
            return
            [
                new EnvGroupNode("group:interpreters", "interpreters", "解释器与虚拟环境 (Interpreters)", snap.Interpreters.Count),
                new EnvGroupNode("group:dependencies", "dependencies", "项目依赖 (Dependencies)", snap.Dependencies.Count),
            ];
        }

        if (element is EnvGroupNode { GroupKind: "interpreters" })
        {
            if (snap.Interpreters.Count == 0)
                return [new EnvEmptyNode("empty:interpreters", "未检测到 Python 解释器")];
            string activePath = snap.ActiveInterpreter?.Path ?? "";
            return [.. snap.Interpreters.Select(interp => new InterpreterNode($"interp:{interp.Id}", interp, interp.Path == activePath))];
        }

        if (element is EnvGroupNode { GroupKind: "dependencies" })
        {
            if (snap.Dependencies.Count == 0)
                return [new EnvEmptyNode("empty:dependencies", "无 pyproject.toml 或 requirements.txt 依赖")];
            return [.. snap.Dependencies.Select(static (dep, idx) => new DependencyNode($"dep:{dep.Group}:{dep.Name}:{idx}", dep))];
        }

        return [];
    }

    /// <summary>TS <c>registerPythonEnvironmentsView</c>.</summary>
    public static PythonEnvironmentsTreeProvider Register(PythonHost host, PythonWorkspaceModel workspaceModel)
    {
        var provider = new PythonEnvironmentsTreeProvider(host, workspaceModel);
        provider.View = host.RegisterTreeView(ViewId, provider, showCollapseAll: true);
        return provider;
    }
}
