using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaGo;

/// <summary>
/// Port of the <c>awa-delve</c> DebugConfigurationProvider and <c>buildGoLaunchConfigurations</c> (extension.ts).
/// Configurations are <see cref="JsonObject"/>s with the TS key order.
/// </summary>
public sealed class GoDebugConfigurationProvider(GoHost host, Func<GoWorkspaceSnapshot?> workspace, GoToolEnvironment? environment = null)
    : DebugConfigurationProvider
{
    public const string DebugType = "awa-delve";

    public static List<JsonObject> BuildGoLaunchConfigurations(GoWorkspaceSnapshot? workspace)
    {
        string? modulePath = workspace?.PrimaryModule?.ModulePath;
        string modName = modulePath is not null ? modulePath[(modulePath.LastIndexOf('/') + 1)..] : "package";
        return
        [
            new JsonObject
            {
                ["name"] = $"Go: Launch {modName} (Delve)",
                ["type"] = DebugType,
                ["request"] = "launch",
                ["mode"] = "auto",
                ["program"] = "${fileDirname}",
                ["args"] = new JsonArray(),
                ["cwd"] = "${workspaceFolder}",
                ["env"] = new JsonObject(),
            },
            new JsonObject
            {
                ["name"] = "Go: Debug Current Test Package (Delve)",
                ["type"] = DebugType,
                ["request"] = "launch",
                ["mode"] = "test",
                ["program"] = "${fileDirname}",
                ["args"] = new JsonArray(),
                ["cwd"] = "${workspaceFolder}",
            },
            new JsonObject
            {
                ["name"] = "Go: Attach Remote Delve",
                ["type"] = DebugType,
                ["request"] = "attach",
                ["mode"] = "remote",
                ["host"] = "127.0.0.1",
                ["port"] = 2345,
            },
        ];
    }

    public override Task<IReadOnlyList<JsonObject>> ProvideDebugConfigurationsAsync(WorkspaceFolder? folder, CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<JsonObject>>(BuildGoLaunchConfigurations(workspace()));

    public override async Task<JsonObject?> ResolveDebugConfigurationAsync(WorkspaceFolder? folder, JsonObject configuration, CancellationToken cancellation)
    {
        var settings = host.GetSettings();
        var dlv = await GoDetector.DetectDlvAsync(settings, environment, probeVersion: false, cancellation);
        return Resolve(configuration, dlv.Path);
    }

    /// <summary><c>resolveDebugConfiguration</c> defaults; <paramref name="dlvPath"/> is the detected <c>dlv</c> (or null).</summary>
    public static JsonObject Resolve(JsonObject configuration, string? dlvPath)
    {
        var next = (JsonObject)configuration.DeepClone();
        next["type"] = Js.Truthy(configuration["type"]) ? configuration["type"]!.DeepClone() : DebugType;
        next["name"] = Js.Truthy(configuration["name"]) ? configuration["name"]!.DeepClone() : "Go: Launch Package (Delve)";
        next["request"] = Js.Truthy(configuration["request"]) ? configuration["request"]!.DeepClone() : "launch";

        string? request = AsString(next["request"]);
        if (request == "launch")
        {
            if (!Js.Truthy(next["mode"])) next["mode"] = "auto";
            if (!Js.Truthy(next["program"])) next["program"] = "${fileDirname}";
        }
        else if (request == "attach")
        {
            if (!Js.Truthy(next["mode"])) next["mode"] = "remote";
            if (AsString(next["mode"]) == "remote")
            {
                if (!Js.Truthy(next["host"])) next["host"] = "127.0.0.1";
                if (!Js.Truthy(next["port"])) next["port"] = 2345;
            }
        }
        if (!Js.Truthy(next["dlvToolPath"]) && !string.IsNullOrEmpty(dlvPath))
            next["dlvToolPath"] = dlvPath;
        return next;
    }

    private static string? AsString(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
}
