using System.Text.Json;
using System.Text.Json.Nodes;
using AwaCSharp;

namespace AwaCSharp.Tests;

// Port of test "6." in test/csharp-extension.test.mjs: Properties/launchSettings.json JSONC parsing, the zero-config
// F5 awa-coreclr DebugConfigurationProvider, launch profile selection, Hot Reload and the tooling manager, driven
// through the real native host (protocol v2) instead of the mock vscode module.
public sealed class DebugAndHotReloadTests
{
    private const string LaunchSettings = """
        {
          // JSONC comments + URLs containing // + trailing commas must parse cleanly!
          "profiles": {
            "https": {
              "commandName": "Project",
              "dotnetRunMessages": true,
              "launchBrowser": true,
              "launchUrl": "swagger",
              "applicationUrl": "https://localhost:7042;http://localhost:5042",
              "commandLineArgs": "--urls \"https://localhost:7042\" --verbose",
              "environmentVariables": {
                "ASPNETCORE_ENVIRONMENT": "Development",
              },
            },
            "ProductionSim": {
              "commandName": "Project",
              "applicationUrl": "http://localhost:8080",
              "environmentVariables": {
                "ASPNETCORE_ENVIRONMENT": "Production"
              }
            }
          }
        }
        """;

    [Fact]
    public async Task Test6_LaunchSettingsDebugProviderHotReloadAndTooling()
    {
        using var temp = new SolutionTempDir("awa-debug-");
        string csprojPath = temp.Write(Path.Combine("src", "WebApi", "WebApi.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <AssemblyName>Acme.WebApi</AssemblyName>
              </PropertyGroup>
            </Project>
            """);
        temp.Write(Path.Combine("src", "WebApi", "Properties", "launchSettings.json"), LaunchSettings);

        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        var ext = host.Extension;

        // The awa-coreclr provider is registered with AwA.Code.
        Assert.True(ext.Host!.Capabilities.DebugProvider);
        Assert.Contains(host.EventsNamed("debugTypesRegistered"),
            e => e.Params.GetProperty("debugTypes").EnumerateArray().Any(t => t.GetString() == "awa-coreclr"));

        var parsedLs = LaunchSettingsParser.LoadProjectLaunchSettings(csprojPath);
        Assert.True(parsedLs.Exists);
        Assert.Null(parsedLs.Error);
        Assert.Equal(2, parsedLs.Profiles.Count);
        Assert.Equal(["https://localhost:7042", "http://localhost:5042"], parsedLs.Profiles[0].ApplicationUrls);

        // Select the ProductionSim profile; F5 resolution then merges it.
        var profRes = await host.ExecuteCommandAsync("awacode.csharp.selectLaunchProfile", new JsonObject
        {
            ["projectPath"] = csprojPath,
            ["profileName"] = "ProductionSim",
        });
        Assert.True(profRes.GetProperty("ok").GetBoolean());
        Assert.Equal("ProductionSim", profRes.GetProperty("profile").GetProperty("name").GetString());

        var resolved = await ext.DebugManager!.ResolveDebugConfigurationAsync(null, new JsonObject
        {
            ["type"] = "awa-coreclr",
            ["name"] = "F5 Launch",
            ["request"] = "launch",
        }, CancellationToken.None);
        Assert.NotNull(resolved);
        Assert.EndsWith(Path.Combine("bin", "Debug", "net11.0", "Acme.WebApi.dll"), resolved["program"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("dotnet: build", resolved["preLaunchTask"]!.GetValue<string>());
        Assert.Equal("Production", resolved["env"]!["ASPNETCORE_ENVIRONMENT"]!.GetValue<string>());
        Assert.Equal("http://localhost:8080", resolved["env"]!["ASPNETCORE_URLS"]!.GetValue<string>());
        Assert.Equal("ProductionSim", resolved["launchProfile"]!.GetValue<string>());
        Assert.Equal("F5 Launch", resolved["name"]!.GetValue<string>());

        // Hot Reload builds the exact `dotnet watch run --non-interactive` invocation without launching it.
        var hrRes = await host.ExecuteCommandAsync("awacode.csharp.hotReload", new JsonObject
        {
            ["projectPath"] = csprojPath,
            ["launch"] = false,
        });
        Assert.True(hrRes.GetProperty("ok").GetBoolean());
        Assert.False(hrRes.GetProperty("launched").GetBoolean());
        var hrArgs = hrRes.GetProperty("args").EnumerateArray().Select(static a => a.GetString()).ToList();
        Assert.Contains("watch", hrArgs);
        Assert.Contains("--non-interactive", hrArgs);
        Assert.Contains("--launch-profile", hrArgs);
        Assert.Contains("ProductionSim", hrArgs);
        Assert.Equal("ProductionSim", hrRes.GetProperty("launchProfile").GetString());

        // The tooling guide runs read-only without mutating global state.
        var toolsRes = await host.ExecuteCommandAsync("awacode.csharp.manageTools", new JsonObject { ["nonInteractive"] = true });
        Assert.True(toolsRes.GetProperty("ok").GetBoolean());
        Assert.Equal(4, toolsRes.GetProperty("tools").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, toolsRes.GetProperty("configuredTool").ValueKind);
        Assert.DoesNotContain(host.CallbacksNamed("showQuickPick"), static _ => true);
    }
}
