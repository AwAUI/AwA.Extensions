using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaTypeScript;

/// <summary>
/// <c>awa-node</c> <see cref="DebugConfigurationProvider"/> for Node.js and TypeScript files (<c>.ts</c>, <c>.tsx</c>,
/// <c>.mts</c>, <c>.cts</c>, <c>.js</c>, <c>.jsx</c>, <c>.mjs</c>, <c>.cjs</c>), supporting <c>tsx</c>, <c>ts-node</c>,
/// and <c>node</c> launch configurations as well as remote attach and test debugging.
/// </summary>
public sealed class TsDebugManager : DebugConfigurationProvider
{
    public const string DebugType = "awa-node";

    private readonly ITypeScriptHost host;
    private readonly Func<string, IReadOnlyList<string>, string?> resolveCli;

    public TsDebugManager(
        ITypeScriptHost host,
        Func<string, IReadOnlyList<string>, string?>? resolveCli = null)
    {
        this.host = host;
        this.resolveCli = resolveCli ?? (static (name, roots) => TsToolingDetector.ResolveCliExecutable(name, roots));
    }

    public static bool IsTypeScriptFile(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath))
            return false;
        string ext = Path.GetExtension(filePath);
        return ext.Equals(".ts", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tsx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mts", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cts", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Selects the runtime executable and runtime arguments for launching <paramref name="filePath"/>:
    /// TypeScript files prefer <c>tsx</c>, then <c>ts-node</c>, then <c>node --experimental-strip-types</c>;
    /// JavaScript files use <c>node</c>.
    /// </summary>
    public (string RuntimeExecutable, IReadOnlyList<string> RuntimeArgs) ResolveRuntimeForFile(
        string? filePath,
        IReadOnlyList<string> workspaceRoots)
    {
        if (IsTypeScriptFile(filePath))
        {
            if (resolveCli("tsx", workspaceRoots) is { Length: > 0 } tsx)
                return (tsx, []);
            if (resolveCli("ts-node", workspaceRoots) is { Length: > 0 } tsNode)
                return (tsNode, []);
            string nodeFallback = resolveCli("node", workspaceRoots) ?? "node";
            return (nodeFallback, ["--experimental-strip-types"]);
        }

        string node = resolveCli("node", workspaceRoots) ?? "node";
        return (node, []);
    }

    public JsonObject BuildFileLaunchConfiguration(string filePath, IReadOnlyList<string>? extraArgs = null)
    {
        string absFile = Path.GetFullPath(filePath);
        var roots = host.GetWorkspaceRoots();
        string cwd = roots.FirstOrDefault() ?? Path.GetDirectoryName(absFile) ?? Directory.GetCurrentDirectory();
        var (runtimeExe, runtimeArgs) = ResolveRuntimeForFile(absFile, roots);

        var config = new JsonObject
        {
            ["name"] = $"Node.js / TypeScript: Debug {Path.GetFileName(absFile)}",
            ["type"] = DebugType,
            ["request"] = "launch",
            ["program"] = absFile,
            ["runtimeExecutable"] = runtimeExe,
            ["cwd"] = cwd,
            ["args"] = JsJson.StringArray(extraArgs ?? []),
            ["console"] = "integratedTerminal",
            ["sourceMaps"] = true,
            ["skipFiles"] = JsJson.StringArray(["<node_internals>/**"]),
        };
        if (runtimeArgs.Count > 0)
            config["runtimeArgs"] = JsJson.StringArray(runtimeArgs);
        return config;
    }

    public JsonObject BuildTestDebugConfiguration(string runner, string filePath, string? testName = null, string? workspaceRoot = null)
    {
        string absFile = Path.GetFullPath(filePath);
        var roots = host.GetWorkspaceRoots();
        string cwd = !string.IsNullOrEmpty(workspaceRoot)
            ? NodePath.Resolve(workspaceRoot)
            : (roots.FirstOrDefault() ?? Path.GetDirectoryName(absFile) ?? Directory.GetCurrentDirectory());

        string label = !string.IsNullOrEmpty(testName)
            ? $"Node.js / TypeScript: Debug Test ({testName})"
            : $"Node.js / TypeScript: Debug Tests ({Path.GetFileName(absFile)})";

        if (runner == "vitest")
        {
            string? localVitest = resolveCli("vitest", roots);
            var args = new List<string> { "run", absFile };
            if (!string.IsNullOrEmpty(testName))
                args.AddRange(["-t", testName]);

            var cfg = new JsonObject
            {
                ["name"] = label,
                ["type"] = DebugType,
                ["request"] = "launch",
                ["runtimeExecutable"] = localVitest ?? "npx",
                ["args"] = JsJson.StringArray(args),
                ["cwd"] = cwd,
                ["console"] = "integratedTerminal",
                ["sourceMaps"] = true,
                ["skipFiles"] = JsJson.StringArray(["<node_internals>/**"]),
            };
            if (localVitest is null)
                cfg["runtimeArgs"] = JsJson.StringArray(["vitest"]);
            return cfg;
        }

        if (runner == "jest")
        {
            string? localJest = resolveCli("jest", roots);
            var args = new List<string> { "--runInBand", absFile };
            if (!string.IsNullOrEmpty(testName))
                args.AddRange(["-t", testName]);

            var cfg = new JsonObject
            {
                ["name"] = label,
                ["type"] = DebugType,
                ["request"] = "launch",
                ["runtimeExecutable"] = localJest ?? "npx",
                ["args"] = JsJson.StringArray(args),
                ["cwd"] = cwd,
                ["console"] = "integratedTerminal",
                ["sourceMaps"] = true,
                ["skipFiles"] = JsJson.StringArray(["<node_internals>/**"]),
            };
            if (localJest is null)
                cfg["runtimeArgs"] = JsJson.StringArray(["jest"]);
            return cfg;
        }

        // node --test runner
        var (nodeExe, baseRuntimeArgs) = ResolveRuntimeForFile(absFile, roots);
        var nodeRuntimeArgs = new List<string>(baseRuntimeArgs) { "--test" };
        if (!string.IsNullOrEmpty(testName))
            nodeRuntimeArgs.Add($"--test-name-pattern={testName}");

        return new JsonObject
        {
            ["name"] = label,
            ["type"] = DebugType,
            ["request"] = "launch",
            ["program"] = absFile,
            ["runtimeExecutable"] = nodeExe,
            ["runtimeArgs"] = JsJson.StringArray(nodeRuntimeArgs),
            ["cwd"] = cwd,
            ["console"] = "integratedTerminal",
            ["sourceMaps"] = true,
            ["skipFiles"] = JsJson.StringArray(["<node_internals>/**"]),
        };
    }

    public override Task<IReadOnlyList<JsonObject>> ProvideDebugConfigurationsAsync(WorkspaceFolder? folder, CancellationToken cancellation)
    {
        IReadOnlyList<JsonObject> configs =
        [
            new JsonObject
            {
                ["name"] = "Node.js / TypeScript: Launch Current File",
                ["type"] = DebugType,
                ["request"] = "launch",
                ["program"] = "${file}",
                ["cwd"] = "${workspaceFolder}",
                ["console"] = "integratedTerminal",
                ["sourceMaps"] = true,
                ["skipFiles"] = JsJson.StringArray(["<node_internals>/**"]),
            },
            new JsonObject
            {
                ["name"] = "Node.js / TypeScript: Launch with tsx",
                ["type"] = DebugType,
                ["request"] = "launch",
                ["program"] = "${file}",
                ["runtimeExecutable"] = "tsx",
                ["cwd"] = "${workspaceFolder}",
                ["console"] = "integratedTerminal",
                ["sourceMaps"] = true,
                ["skipFiles"] = JsJson.StringArray(["<node_internals>/**"]),
            },
            new JsonObject
            {
                ["name"] = "Node.js / TypeScript: Attach by Port",
                ["type"] = DebugType,
                ["request"] = "attach",
                ["address"] = "127.0.0.1",
                ["port"] = 9229,
                ["localRoot"] = "${workspaceFolder}",
                ["sourceMaps"] = true,
            },
        ];
        return Task.FromResult(configs);
    }

    public override Task<JsonObject?> ResolveDebugConfigurationAsync(WorkspaceFolder? folder, JsonObject configuration, CancellationToken cancellation)
    {
        var roots = host.GetWorkspaceRoots();
        string workspaceRoot = (folder?.Uri is { IsFile: true } uri ? uri.LocalPath : null)
            ?? roots.FirstOrDefault()
            ?? Directory.GetCurrentDirectory();
        string? activeFile = host.ActiveEditorFileName;

        string request = StringOf(configuration["request"]) == "attach" ? "attach" : "launch";
        var resolved = (JsonObject)configuration.DeepClone();
        string? name = StringOf(configuration["name"]);
        bool sourceMaps = !(configuration["sourceMaps"] is JsonValue sm && sm.GetValueKind() == JsonValueKind.False);

        resolved["type"] = DebugType;
        resolved["name"] = !string.IsNullOrWhiteSpace(name)
            ? name
            : (request == "attach" ? "Node.js / TypeScript: Attach" : "Node.js / TypeScript: Launch");
        resolved["request"] = request;
        resolved["sourceMaps"] = sourceMaps;

        if (request == "launch")
        {
            if (!Truthy(resolved["cwd"]))
                resolved["cwd"] = workspaceRoot;
            if (!Truthy(resolved["console"]))
                resolved["console"] = "integratedTerminal";
            if (!Truthy(resolved["skipFiles"]))
                resolved["skipFiles"] = JsJson.StringArray(["<node_internals>/**"]);

            string? program = StringOf(resolved["program"]);
            if ((string.IsNullOrEmpty(program) || program == "${file}") && !string.IsNullOrEmpty(activeFile))
            {
                program = activeFile;
                resolved["program"] = activeFile;
            }

            if (!Truthy(resolved["runtimeExecutable"]))
            {
                var (runtimeExe, runtimeArgs) = ResolveRuntimeForFile(program, roots);
                resolved["runtimeExecutable"] = runtimeExe;
                if (runtimeArgs.Count > 0 && !Truthy(resolved["runtimeArgs"]))
                    resolved["runtimeArgs"] = JsJson.StringArray(runtimeArgs);
            }
        }
        else
        {
            if (!Truthy(resolved["port"]) && !Truthy(resolved["processId"]))
            {
                if (!Truthy(resolved["address"]))
                    resolved["address"] = "127.0.0.1";
                resolved["port"] = 9229;
            }
            if (!Truthy(resolved["localRoot"]))
                resolved["localRoot"] = workspaceRoot;
        }

        return Task.FromResult<JsonObject?>(resolved);
    }

    public async Task<string> BuildLaunchJsonContentAsync(WorkspaceFolder? folder = null, CancellationToken cancellation = default)
    {
        var configs = await ProvideDebugConfigurationsAsync(folder, cancellation).ConfigureAwait(false);
        var root = new JsonObject
        {
            ["version"] = "0.2.0",
            ["configurations"] = new JsonArray([.. configs.Select(static c => (JsonNode)c.DeepClone())]),
        };

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            root.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";
    }

    public static (TsDebugManager Manager, bool Registered) Register(ITypeScriptHost host)
    {
        var manager = new TsDebugManager(host);
        return (manager, host.RegisterDebugConfigurationProvider(DebugType, manager) is not null);
    }

    private static string? StringOf(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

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
}
