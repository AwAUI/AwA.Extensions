// Port of src/debug/pythonDebugManager.ts: zero-config `awa-debugpy` DebugConfigurationProvider for Python files,
// modules, pytest and remote attach.

using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaPython;

public sealed class PythonDebugManager : DebugConfigurationProvider
{
    public const string DebugType = "awa-debugpy";

    private readonly IPythonRuntime runtime;
    private readonly PythonWorkspaceModel workspaceModel;

    public PythonDebugManager(IPythonRuntime runtime, PythonWorkspaceModel workspaceModel)
    {
        this.runtime = runtime;
        this.workspaceModel = workspaceModel;
    }

    public async Task<string> GetActivePythonPathAsync(CancellationToken cancellation = default)
    {
        var settings = runtime.GetSettings();
        var snap = workspaceModel.GetSnapshot() ?? await workspaceModel.ScanAsync(runtime.GetWorkspaceRoots(), new WorkspaceScanOptions
        {
            WorkspaceState = runtime.WorkspaceStore,
            DefaultInterpreterPath = settings.DefaultInterpreterPath,
        }, cancellation).ConfigureAwait(true);
        return snap.ActiveInterpreter?.Path ?? settings.DefaultInterpreterPath;
    }

    public async Task<JsonObject> BuildFileLaunchConfigurationAsync(string filePath, IReadOnlyList<string>? extraArgs = null, CancellationToken cancellation = default)
    {
        string absFile = Path.GetFullPath(filePath);
        string pythonPath = await GetActivePythonPathAsync(cancellation).ConfigureAwait(true);
        string root = runtime.GetWorkspaceRoots().FirstOrDefault() ?? Path.GetDirectoryName(absFile) ?? absFile;
        var snap = workspaceModel.GetSnapshot();
        var env = new JsonObject();
        if (snap?.ActiveInterpreter is { IsVirtualEnv: true, EnvDir: { Length: > 0 } envDir })
            env["VIRTUAL_ENV"] = envDir;
        return new JsonObject
        {
            ["name"] = $"Python: Debug {Path.GetFileName(absFile)} (debugpy)",
            ["type"] = DebugType,
            ["request"] = "launch",
            ["python"] = pythonPath,
            ["program"] = absFile,
            ["args"] = ModelJson.StringArray(extraArgs ?? []),
            ["cwd"] = root,
            ["env"] = env,
            ["console"] = "integratedTerminal",
            ["justMyCode"] = true,
            ["stopOnEntry"] = false,
            ["redirectOutput"] = true,
        };
    }

    public async Task<JsonObject> BuildPytestDebugConfigurationAsync(string? nodeId = null, CancellationToken cancellation = default)
    {
        string pythonPath = await GetActivePythonPathAsync(cancellation).ConfigureAwait(true);
        string root = runtime.GetWorkspaceRoots().FirstOrDefault() ?? Directory.GetCurrentDirectory();
        return new JsonObject
        {
            ["name"] = !string.IsNullOrEmpty(nodeId) ? $"Python: Debug Pytest ({nodeId})" : "Python: Debug Pytest Suite (debugpy)",
            ["type"] = DebugType,
            ["request"] = "launch",
            ["python"] = pythonPath,
            ["module"] = "pytest",
            ["args"] = !string.IsNullOrEmpty(nodeId) ? ModelJson.StringArray(["-s", nodeId]) : ModelJson.StringArray(["-q"]),
            ["cwd"] = root,
            ["console"] = "integratedTerminal",
            ["justMyCode"] = true,
        };
    }

    public async Task<JsonObject> BuildUnittestDebugConfigurationAsync(string? target = null, CancellationToken cancellation = default)
    {
        string pythonPath = await GetActivePythonPathAsync(cancellation).ConfigureAwait(true);
        string root = runtime.GetWorkspaceRoots().FirstOrDefault() ?? Directory.GetCurrentDirectory();
        string? unittestTarget = ConvertToUnittestTarget(target);
        return new JsonObject
        {
            ["name"] = !string.IsNullOrEmpty(unittestTarget) ? $"Python: Debug Unittest ({unittestTarget})" : "Python: Debug Unittest Suite (debugpy)",
            ["type"] = DebugType,
            ["request"] = "launch",
            ["python"] = pythonPath,
            ["module"] = "unittest",
            ["args"] = !string.IsNullOrEmpty(unittestTarget)
                ? ModelJson.StringArray(["-v", unittestTarget])
                : ModelJson.StringArray(["discover", "-v"]),
            ["cwd"] = root,
            ["console"] = "integratedTerminal",
            ["justMyCode"] = true,
        };
    }

    internal static string? ConvertToUnittestTarget(string? nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId))
            return null;
        string trimmed = nodeId.Trim();
        if (!trimmed.Contains("::", StringComparison.Ordinal))
            return trimmed;
        string[] parts = trimmed.Split("::", StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return null;
        string modulePart = parts[0].Replace('\\', '/');
        if (modulePart.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            modulePart = modulePart[..^3];
        modulePart = modulePart.Trim('/').Replace('/', '.');
        if (modulePart.Length == 0)
            return null;
        return parts.Length == 1
            ? modulePart
            : $"{modulePart}.{string.Join('.', parts[1..])}";
    }

    public override async Task<IReadOnlyList<JsonObject>> ProvideDebugConfigurationsAsync(WorkspaceFolder? folder, CancellationToken cancellation)
    {
        string pythonPath = await GetActivePythonPathAsync(cancellation).ConfigureAwait(true);
        return
        [
            new JsonObject
            {
                ["name"] = "Python: Current File (debugpy)",
                ["type"] = DebugType,
                ["request"] = "launch",
                ["python"] = pythonPath,
                ["program"] = "${file}",
                ["console"] = "integratedTerminal",
                ["justMyCode"] = true,
            },
            await BuildPytestDebugConfigurationAsync(null, cancellation).ConfigureAwait(true),
            new JsonObject
            {
                ["name"] = "Python: Remote Attach (debugpy)",
                ["type"] = DebugType,
                ["request"] = "attach",
                ["connect"] = new JsonObject { ["host"] = "127.0.0.1", ["port"] = 5678 },
                ["justMyCode"] = true,
            },
        ];
    }

    private static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonObject or JsonArray => true,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            JsonValueKind.Number => v.TryGetValue<double>(out var d) ? d != 0 && !double.IsNaN(d) : v.ToJsonString() is not ("0" or "-0"),
            _ => false,
        },
        _ => false,
    };

    private static string? StringOf(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    public override async Task<JsonObject?> ResolveDebugConfigurationAsync(WorkspaceFolder? folder, JsonObject configuration, CancellationToken cancellation)
    {
        string pythonPath = await GetActivePythonPathAsync(cancellation).ConfigureAwait(true);
        string workspaceRoot = (folder?.Uri is { IsFile: true } uri ? uri.LocalPath : null)
            ?? runtime.GetWorkspaceRoots().FirstOrDefault()
            ?? Directory.GetCurrentDirectory();
        string? activeFile = runtime.ActiveEditorFileName;

        string request = StringOf(configuration["request"]) == "attach" ? "attach" : "launch";
        // { ...debugConfiguration, type, name, request, justMyCode }: overwritten keys keep their position.
        var resolved = (JsonObject)configuration.DeepClone();
        string? name = StringOf(configuration["name"]);
        bool justMyCode = !(configuration["justMyCode"] is JsonValue jmc && jmc.GetValueKind() == JsonValueKind.False);
        resolved["type"] = DebugType;
        resolved["name"] = name is not null && name.Trim().Length > 0
            ? name
            : (request == "attach" ? "Python: Attach (debugpy)" : "Python: Launch (debugpy)");
        resolved["request"] = request;
        resolved["justMyCode"] = justMyCode;

        if (request == "launch")
        {
            if (!Truthy(resolved["python"])) resolved["python"] = pythonPath;
            if (!Truthy(resolved["cwd"])) resolved["cwd"] = workspaceRoot;
            if (!Truthy(resolved["console"])) resolved["console"] = "integratedTerminal";
            if (!Truthy(resolved["module"]) && (!Truthy(resolved["program"]) || StringOf(resolved["program"]) == "${file}") && !string.IsNullOrEmpty(activeFile))
                resolved["program"] = activeFile;
        }
        else if (!Truthy(resolved["connect"]) && !Truthy(resolved["processId"]))
        {
            resolved["connect"] = new JsonObject { ["host"] = "127.0.0.1", ["port"] = 5678 };
        }

        return resolved;
    }

    /// <summary>Registers the provider (TS <c>registerPythonDebugProvider</c>); returns whether the host accepted it.</summary>
    public static (PythonDebugManager Manager, bool Registered) Register(PythonHost host, PythonWorkspaceModel workspaceModel)
    {
        var manager = new PythonDebugManager(host, workspaceModel);
        return (manager, host.RegisterDebugConfigurationProvider(DebugType, manager) is not null);
    }
}
