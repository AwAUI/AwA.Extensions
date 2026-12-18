// Port of the awa-lldb DebugConfigurationProvider and buildRustLaunchConfigurations (src/extension.ts).

using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaRust;

public sealed class RustDebugConfigurationProvider(Func<CargoWorkspaceSnapshot?> getWorkspace) : DebugConfigurationProvider
{
    public const string DebugType = "awa-lldb";
    private const string WorkspaceFolderBasename = "${workspaceFolderBasename}";

    /// <summary>Launch configurations for the primary crate's first binary and its unit tests.</summary>
    public static List<JsonObject> BuildRustLaunchConfigurations(CargoWorkspaceSnapshot? workspace)
    {
        var primary = workspace?.PrimaryCrate;
        string pkgName = primary?.Package?.Name ?? WorkspaceFolderBasename;
        string binName = (primary?.Bins.Count > 0 ? primary.Bins[0].Name : null) ?? primary?.Package?.DefaultRun ?? pkgName;
        return
        [
            new JsonObject
            {
                ["name"] = $"Rust: Debug {binName} (LLDB)",
                ["type"] = DebugType,
                ["request"] = "launch",
                ["cargo"] = new JsonObject
                {
                    ["args"] = Js.StringArray(["build", $"--bin={binName}", $"--package={pkgName}"]),
                    ["filter"] = new JsonObject { ["name"] = binName, ["kind"] = "bin" },
                },
                ["args"] = new JsonArray(),
                ["cwd"] = "${workspaceFolder}",
                ["sourceLanguages"] = Js.StringArray(["rust"]),
            },
            new JsonObject
            {
                ["name"] = $"Rust: Debug Unit Tests in {pkgName} (LLDB)",
                ["type"] = DebugType,
                ["request"] = "launch",
                ["cargo"] = new JsonObject
                {
                    ["args"] = Js.StringArray(["test", "--no-run", "--lib", $"--package={pkgName}"]),
                    ["filter"] = new JsonObject { ["name"] = pkgName, ["kind"] = "lib" },
                },
                ["args"] = new JsonArray(),
                ["cwd"] = "${workspaceFolder}",
                ["sourceLanguages"] = Js.StringArray(["rust"]),
            },
        ];
    }

    /// <summary><c>resolveDebugConfiguration</c>: fills type/name/request, LLDB source languages, a Cargo build and cwd.</summary>
    public static JsonObject Resolve(JsonObject config, CargoWorkspaceSnapshot? workspace)
    {
        // { ...config, type: config.type || 'awa-lldb', name: config.name || ..., request: config.request || 'launch' }
        var next = (JsonObject)config.DeepClone();
        next["type"] = Js.Truthy(config["type"]) ? config["type"]!.DeepClone() : DebugType;
        next["name"] = Js.Truthy(config["name"]) ? config["name"]!.DeepClone() : "Rust: Debug Binary (LLDB)";
        next["request"] = Js.Truthy(config["request"]) ? config["request"]!.DeepClone() : "launch";

        if (!Js.Truthy(next["sourceLanguages"]))
            next["sourceLanguages"] = Js.StringArray(["rust"]);

        bool isLaunch = next["request"] is JsonValue r && r.GetValueKind() == System.Text.Json.JsonValueKind.String && r.GetValue<string>() == "launch";
        if (isLaunch && !Js.Truthy(next["program"]) && !Js.Truthy(next["cargo"]))
        {
            string pkgName = workspace?.PrimaryCrate?.Package?.Name ?? WorkspaceFolderBasename;
            next["cargo"] = new JsonObject
            {
                ["args"] = Js.StringArray(["build", $"--bin={pkgName}", $"--package={pkgName}"]),
                ["filter"] = new JsonObject { ["name"] = pkgName, ["kind"] = "bin" },
            };
        }
        if (isLaunch && !Js.Truthy(next["cwd"]))
            next["cwd"] = "${workspaceFolder}";
        return next;
    }

    public override Task<IReadOnlyList<JsonObject>> ProvideDebugConfigurationsAsync(WorkspaceFolder? folder, CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<JsonObject>>(BuildRustLaunchConfigurations(getWorkspace()));

    public override Task<JsonObject?> ResolveDebugConfigurationAsync(WorkspaceFolder? folder, JsonObject configuration, CancellationToken cancellation) =>
        Task.FromResult<JsonObject?>(Resolve(configuration, getWorkspace()));
}
