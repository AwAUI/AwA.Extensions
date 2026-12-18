using System.Text.Json.Nodes;
using AwaCSharp;

namespace AwaCSharp.Tests;

// Port of the command-level part of test "9." in test/csharp-extension.test.mjs: NuGet v3 search & CPM-aware
// install, outdated check with upgrade, and CPM-aware remove, executed as AwA.Code runs the commands against a
// loopback NuGet server (endpoints come from awacode.csharp.nuget.* settings). The client/XML-edit level
// assertions live in NuGetClientTests.
public sealed class NuGetCommandTests
{
    [Fact]
    public async Task Test9_SearchInstallOutdatedUpgradeAndRemoveCommandsAreCpmAware()
    {
        using var server = new LoopbackNuGetServer();
        using var temp = new SolutionTempDir("awa-nuget-cpm-");
        temp.Write("nuget.config", $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="local-mirror" value="http://127.0.0.1:{server.Port}/v3/index.json" />
              </packageSources>
            </configuration>
            """);
        string propsPath = temp.Write("Directory.Packages.props", """
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Serilog" Version="4.2.0" />
              </ItemGroup>
            </Project>

            """.ReplaceLineEndings("\n"));
        string csprojPath = temp.Write(Path.Combine("src", "OrderApi", "OrderApi.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Serilog" />
              </ItemGroup>
            </Project>

            """.ReplaceLineEndings("\n"));

        await using var host = await NativeHostHarness.StartAsync(temp.PathName, new Dictionary<string, JsonNode?>
        {
            ["awacode.csharp.nuget.searchUrl"] = server.SearchUrl,
            ["awacode.csharp.nuget.flatContainerUrl"] = server.FlatContainerUrl,
        });
        string tempWs = temp.PathName;

        // 9a. nuget.config parsing
        var sources = NuGetClient.DiscoverNuGetConfigSources([tempWs]);
        Assert.Equal("local-mirror", Assert.Single(sources.Sources).Name);

        // 9b. Live NuGet v3 search + CPM-aware install of Humanizer.Core
        var installRes = await host.ExecuteCommandAsync("awacode.csharp.nuget.searchAndInstall", new JsonObject
        {
            ["query"] = "Humanizer",
            ["projectPath"] = csprojPath,
            ["workspaceRoot"] = tempWs,
            ["nonInteractive"] = true,
        });
        Assert.True(installRes.GetProperty("ok").GetBoolean());
        Assert.Equal("cpm-xml", installRes.GetProperty("mode").GetString());
        Assert.Equal("Humanizer.Core", installRes.GetProperty("packageId").GetString());
        Assert.Equal("2.14.1", installRes.GetProperty("version").GetString());
        Assert.Equal(Path.Combine(tempWs, "nuget.config"), installRes.GetProperty("nugetConfigPath").GetString());
        Assert.Contains(server.Requests, static r => r.Url!.AbsolutePath == "/query" && r.QueryString["q"] == "Humanizer");

        Assert.Contains("<PackageVersion Include=\"Humanizer.Core\" Version=\"2.14.1\" />", File.ReadAllText(propsPath), StringComparison.Ordinal);
        // CPM .csproj references must stay versionless
        Assert.Contains("<PackageReference Include=\"Humanizer.Core\" />", File.ReadAllText(csprojPath), StringComparison.Ordinal);

        // 9c. Check Outdated -> Serilog 4.2.0 -> 4.3.0 (ignoring 5.0.0-preview.1) and upgrade the CPM version
        var outdatedRes = await host.ExecuteCommandAsync("awacode.csharp.nuget.checkOutdated", new JsonObject
        {
            ["workspaceRoot"] = tempWs,
            ["upgradePackageId"] = "Serilog",
            ["nonInteractive"] = true,
        });
        Assert.True(outdatedRes.GetProperty("ok").GetBoolean());
        Assert.Equal(1, outdatedRes.GetProperty("outdatedCount").GetInt32());
        var outdated = Assert.Single(outdatedRes.GetProperty("outdated").EnumerateArray());
        Assert.Equal("Serilog", outdated.GetProperty("id").GetString());
        Assert.Equal("4.3.0", outdated.GetProperty("latestVersion").GetString());
        Assert.Equal(1, outdatedRes.GetProperty("upgraded").GetArrayLength());
        Assert.Contains("<PackageVersion Include=\"Serilog\" Version=\"4.3.0\" />", File.ReadAllText(propsPath), StringComparison.Ordinal);

        // 9d. CPM-aware remove strips the .csproj reference AND prunes the unused <PackageVersion>
        var rmRes = await host.ExecuteCommandAsync("awacode.csharp.nuget.removePackage", new JsonObject
        {
            ["projectPath"] = csprojPath,
            ["packageId"] = "Humanizer.Core",
            ["workspaceRoot"] = tempWs,
        });
        Assert.True(rmRes.GetProperty("ok").GetBoolean());
        Assert.True(rmRes.GetProperty("removedFromProject").GetBoolean());
        Assert.True(rmRes.GetProperty("prunedFromCpm").GetBoolean());
        Assert.DoesNotContain("Humanizer.Core", File.ReadAllText(csprojPath), StringComparison.Ordinal);
        Assert.DoesNotContain("Humanizer.Core", File.ReadAllText(propsPath), StringComparison.Ordinal);
    }
}
