using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwaCSharp;

namespace AwaCSharp.Tests;

/// <summary>The solution / NuGet manager through the real extension: commands, panel protocol, file edits and dotnet.</summary>
public sealed class ManagerTests
{
    private const string Lib = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
          </PropertyGroup>
        </Project>

        """;

    private static SolutionTempDir Workspace()
    {
        var temp = new SolutionTempDir("awa-manager-");
        // Offline and independent of the machine: one local feed, no user-level sources.
        Directory.CreateDirectory(Path.Join(temp.PathName, "feed"));
        temp.Write("nuget.config", """<configuration><packageSources><clear /><add key="local" value="feed" /></packageSources></configuration>""");
        temp.Write("App.slnx", "<Solution>\n  <Folder Name=\"/src/\">\n    <Project Path=\"src/Core/Core.csproj\" />\n  </Folder>\n</Solution>\n");
        temp.Write("src/Core/Core.csproj", Lib);
        temp.Write("src/Web/Web.csproj", Lib);
        temp.Write("README.md", "# hi");
        return temp;
    }

    private static JsonElement Args(JsonObject o) => JsonDocument.Parse(o.ToJsonString()).RootElement.Clone();

    private static Task<JsonNode?> Call(NativeHostHarness host, string method, JsonObject? p = null) =>
        host.Extension.Manager!.HandleAsync(method, p is null ? null : Args(p), CancellationToken.None);

    private static async Task Fails(string fragment, Func<Task> action) =>
        Assert.Contains(fragment, (await Assert.ThrowsAsync<SolutionEditException>(action)).Message, StringComparison.Ordinal);

    [Fact]
    public async Task PanelEditsTheSolutionStructure()
    {
        using var temp = Workspace();
        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        string sln = Path.Join(temp.PathName, "App.slnx"), core = Path.Join(temp.PathName, "src/Core/Core.csproj"), web = Path.Join(temp.PathName, "src/Web/Web.csproj");

        await Call(host, "folder.add", new JsonObject { ["folder"] = "/", ["name"] = "apps" });
        await Call(host, "project.add", new JsonObject { ["project"] = web, ["folder"] = "/apps/" });
        await Call(host, "folder.rename", new JsonObject { ["folder"] = "/src/", ["name"] = "libs" });
        Assert.Equal(["README.md", "nuget.config"], (await Call(host, "item.candidates"))!.AsArray().Select(static x => x!.GetValue<string>()).Order(StringComparer.Ordinal));
        await Call(host, "item.add", new JsonObject { ["folder"] = "/apps/", ["path"] = "README.md" });
        await Fails("文件不存在", () => Call(host, "item.add", new JsonObject { ["folder"] = "/apps/", ["path"] = "nope.md" }));

        var state = (await Call(host, "ready"))!;
        Assert.Equal(["/apps/", "/libs/"], state["folders"]!.AsArray().Select(static f => f!.GetValue<string>()));
        Assert.Equal(["/libs/", "/apps/"], state["projects"]!.AsArray().Select(static p => p!["folder"]!.GetValue<string>()));
        Assert.Equal("README.md", state["items"]![0]!["path"]!.GetValue<string>());

        await Call(host, "reference.add", new JsonObject { ["project"] = web, ["target"] = core });
        Assert.Contains(@"..\Core\Core.csproj", File.ReadAllText(web), StringComparison.Ordinal);
        await Fails("循环引用", () => Call(host, "reference.add", new JsonObject { ["project"] = core, ["target"] = web }));
        await Call(host, "reference.remove", new JsonObject { ["project"] = web, ["target"] = core });
        Assert.Equal(Lib, File.ReadAllText(web));

        await Call(host, "properties.set", new JsonObject { ["project"] = core, ["values"] = new JsonObject { ["Nullable"] = "enable" } });
        var properties = (await Call(host, "properties.get", new JsonObject { ["project"] = core }))!.AsArray();
        Assert.Equal("enable", properties.Single(static p => p!["name"]!.GetValue<string>() == "Nullable")!["value"]!.GetValue<string>());
        await Fails("不支持的属性", () => Call(host, "properties.set", new JsonObject { ["project"] = core, ["values"] = new JsonObject { ["PreBuildEvent"] = "rm" } }));

        await Call(host, "solution.filter", new JsonObject { ["name"] = "Web", ["projects"] = new JsonArray(web) });
        string filter = Path.Join(temp.PathName, "Web.slnf");
        await Call(host, "solution.activate", new JsonObject { ["path"] = filter });
        await Call(host, "project.add", new JsonObject { ["project"] = core, ["folder"] = "/" });
        Assert.Contains("Core.csproj", File.ReadAllText(filter), StringComparison.Ordinal);
        await Call(host, "project.remove", new JsonObject { ["project"] = web });
        Assert.DoesNotContain("Web.csproj", File.ReadAllText(filter), StringComparison.Ordinal);
        Assert.Contains("Web.csproj", File.ReadAllText(sln), StringComparison.Ordinal);

        await Fails("只能打开工作区中的文件", () => Call(host, "open.file", new JsonObject { ["path"] = "/etc/passwd" }));
        await Fails("https", () => Call(host, "open.url", new JsonObject { ["url"] = "file:///etc/passwd" }));
        await Fails("不支持的命令", () => Call(host, "command", new JsonObject { ["name"] = "../x" }));
        await Fails("没有项目", () => Call(host, "reference.add", new JsonObject { ["project"] = "/tmp/other.csproj", ["target"] = core }));
    }

    /// <summary>A minimal real package, so that restore works offline.</summary>
    private static void Pack(SolutionTempDir temp, string id, string version)
    {
        using var file = File.Create(Path.Join(temp.PathName, "feed", $"{id}.{version}.nupkg"));
        using var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry($"{id}.nuspec").Open(), new UTF8Encoding(false));
        writer.Write($"""<?xml version="1.0"?><package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata><id>{id}</id><version>{version}</version><authors>awa</authors><description>demo {version}</description></metadata></package>""");
    }

    [Fact]
    public async Task PanelInstallsUpdatesAndRemovesPackagesWithARealRestore()
    {
        using var temp = Workspace();
        string id = "Awa.Test." + Guid.NewGuid().ToString("N");
        Pack(temp, id, "1.0.0");
        Pack(temp, id, "1.1.0");
        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        string core = Path.Join(temp.PathName, "src/Core/Core.csproj");

        var page = (await Call(host, "nuget.search", new JsonObject { ["query"] = "awa.test" }))!;
        Assert.Equal((id, "1.1.0"), (page["hits"]![0]!["id"]!.GetValue<string>(), page["hits"]![0]!["version"]!.GetValue<string>()));
        JsonObject Install(string version) => new() { ["packages"] = new JsonArray(new JsonObject { ["id"] = id, ["version"] = version, ["projects"] = new JsonArray(core) }) };
        var installed = (await Call(host, "nuget.install", Install("1.0.0")))!;
        Assert.Null(installed["restoreError"]);
        Assert.Contains($"\"{id}/1.0.0\"", File.ReadAllText(Path.Join(temp.PathName, "src/Core/obj/project.assets.json")), StringComparison.Ordinal);

        var status = (await Call(host, "nuget.check"))!.AsArray().Single()!;
        Assert.Equal("1.1.0", status["latest"]!.GetValue<string>());
        Assert.Equal(core, status["outdated"]![0]!.GetValue<string>());
        var metadata = (await Call(host, "nuget.metadata", new JsonObject { ["id"] = id }))!;
        Assert.Equal(["1.1.0", "1.0.0"], metadata["versions"]!.AsArray().Select(static v => v!["version"]!.GetValue<string>()));

        // A version that does not exist is written but reported, not silently accepted.
        Assert.Contains(id, (await Call(host, "nuget.install", Install("9.9.9")))!["restoreError"]!.GetValue<string>(), StringComparison.Ordinal);
        var upgraded = await host.ExecuteCommandAsync("awacode.csharp.nuget.upgradeFromLens", new JsonObject { ["filePath"] = core, ["packageId"] = id, ["version"] = "1.1.0" });
        Assert.True(upgraded.GetProperty("ok").GetBoolean());
        await Call(host, "nuget.uninstall", new JsonObject { ["id"] = id, ["projects"] = new JsonArray(core) });
        Assert.Equal(Lib, File.ReadAllText(core));
    }

    [Fact]
    public async Task CommandOpensThePanelAndThePageGetsItsState()
    {
        using var temp = Workspace();
        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        Assert.True((await host.ExecuteCommandAsync("awacode.csharp.nuget.manage", new JsonObject { ["packageId"] = "Serilog" })).GetProperty("ok").GetBoolean());
        await NativeHostHarness.WaitUntilAsync(() => host.EventsNamed("ui/webview").Any(static e => e.Params.GetProperty("action").GetString() == "html"), "the page is sent");
        var create = host.EventsNamed("ui/webview").First();
        Assert.True(create.Params.GetProperty("scripts").GetBoolean());
        string html = host.EventsNamed("ui/webview").First(static e => e.Params.GetProperty("action").GetString() == "html").Params.GetProperty("html").GetString()!;
        Assert.DoesNotContain("{{nonce}}", html, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", html, StringComparison.Ordinal);

        await host.RequestAsync("webview/action", new JsonObject
        {
            ["handle"] = create.Params.GetProperty("handle").GetString(), ["action"] = "message", ["message"] = """{"id":1,"method":"ready"}""",
        });
        HostEvent? Reply() => host.EventsNamed("ui/webview").FirstOrDefault(static e => e.Params.GetProperty("action").GetString() == "post");
        await NativeHostHarness.WaitUntilAsync(() => Reply() is not null, "the page receives its state");
        var reply = JsonNode.Parse(Reply()!.Params.GetProperty("message").GetString()!)!;
        Assert.Equal(1, reply["id"]!.GetValue<int>());
        Assert.Equal("Serilog", reply["result"]!["navigate"]!["packageId"]!.GetValue<string>());
        Assert.Equal("App.slnx", reply["result"]!["solution"]!["file"]!.GetValue<string>());
        Assert.Equal("local", reply["result"]!["feeds"]![0]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task UntrustedWorkspacesAreReadOnlyAndTheirFeedsAreIgnored()
    {
        using var temp = Workspace();
        await using var host = await NativeHostHarness.StartAsync(temp.PathName, isWorkspaceTrusted: false);
        string before = File.ReadAllText(Path.Join(temp.PathName, "App.slnx"));
        await Fails("未受信任", () => Call(host, "folder.add", new JsonObject { ["folder"] = "/", ["name"] = "x" }));
        await Fails("未受信任", () => Call(host, "nuget.audit"));
        var result = await host.ExecuteCommandAsync("awacode.csharp.solution.addFolder", new JsonObject { ["name"] = "x" });
        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Equal(before, File.ReadAllText(Path.Join(temp.PathName, "App.slnx")));
        var state = (await Call(host, "ready"))!;
        Assert.False(state["trusted"]!.GetValue<bool>());
        Assert.DoesNotContain(state["feeds"]!.AsArray(), static f => f!["name"]!.GetValue<string>() == "local");
        Assert.False((await host.ExecuteCommandAsync("awacode.csharp.solutionExplorer.runProject",
            new JsonObject { ["projectPath"] = Path.Join(temp.PathName, "src/Core/Core.csproj") })).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task MigratingToSlnxKeepsTheOldFileAndActivatesTheNewOne()
    {
        using var temp = Workspace();
        File.Delete(Path.Join(temp.PathName, "App.slnx"));
        temp.Write("Old.sln", """

            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Core", "src\Core\Core.csproj", "{33333333-3333-3333-3333-333333333333}"
            EndProject
            Global
            EndGlobal

            """);
        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        var result = await host.ExecuteCommandAsync("awacode.csharp.solution.migrateToSlnx");
        Assert.True(result.GetProperty("ok").GetBoolean(), result.ToString());
        Assert.True(File.Exists(Path.Join(temp.PathName, "Old.sln")));
        Assert.Equal(Path.Join(temp.PathName, "Old.slnx"), host.Extension.WorkspaceModel!.GetSnapshot()!.ActiveSolution!.FilePath);
    }

    [Fact]
    public async Task EditorAndExplorerUrisResolveToTheOwningProject()
    {
        using var temp = Workspace();
        string source = temp.Write("src/Core/Sub/A.cs", "class A;");
        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        await host.ExecuteCommandAsync("awacode.csharp.solutionExplorer.runProject", JsonValue.Create(new Uri(source).AbsoluteUri));
        await NativeHostHarness.WaitUntilAsync(() => host.Events.Any(static e => e.Params.ToString().Contains("--project", StringComparison.Ordinal)), "a terminal is created");
        string terminal = host.Events.First(static e => e.Params.ToString().Contains("--project", StringComparison.Ordinal)).Params.ToString();
        Assert.Contains("Core.csproj", terminal, StringComparison.Ordinal);
        Assert.DoesNotContain("A.cs", terminal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OutdatedCommandLeavesRangesAndPropertiesAlone()
    {
        using var temp = Workspace();
        using var server = new LoopbackNuGetServer();
        string xml = Lib.Replace("</Project>", "  <ItemGroup>\n    <PackageReference Include=\"Serilog\" Version=\"$(SerilogVersion)\" />\n  </ItemGroup>\n</Project>", StringComparison.Ordinal);
        string core = temp.Write("src/Core/Core.csproj", xml);
        await using var host = await NativeHostHarness.StartAsync(temp.PathName, new Dictionary<string, JsonNode?>
        {
            ["awacode.csharp.nuget.searchUrl"] = server.SearchUrl, ["awacode.csharp.nuget.flatContainerUrl"] = server.FlatContainerUrl,
        });
        await host.ExecuteCommandAsync("awacode.csharp.nuget.checkOutdated", new JsonObject { ["upgradeAll"] = true, ["nonInteractive"] = true, ["useDotnetCli"] = false });
        Assert.Equal(xml, File.ReadAllText(core));
    }

    private sealed class Flat(string versions) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(versions) });
    }

    [Fact]
    public async Task CodeLensesOfferNewerVersionsForPlainVersionsOnly()
    {
        using var temp = Workspace();
        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        using var operations = new WorkspaceOperations(host.Extension.Host!, host.Extension.WorkspaceModel!, static _ => { }, new NuGetFeedClient(new Flat("""{"versions":["1.0.0","1.2.0","2.0.0-rc.1"]}""")));
        var feeds = new NuGetFeedConfiguration().WithOverrides("https://f.example/query", "https://f.example/flat");
        const string xml = "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"A\" Version=\"1.0.0\" />\n    <PackageReference Include=\"B\" Version=\"1.2.0\" />\n    <PackageReference Include=\"C\" Version=\"$(C)\" />\n    <PackageReference Include=\"D\" />\n  </ItemGroup>\n</Project>";
        var lens = Assert.Single(await new PackageCodeLensProvider(operations).ProvideCodeLensesAsync(xml, "/x.csproj", feeds, default));
        Assert.Equal(("↑ 升级到 1.2.0", 2), (lens.Command!.Title, lens.Range.Start.Line));
        Assert.Empty(await new PackageCodeLensProvider(operations).ProvideCodeLensesAsync("<Project><", "/x.csproj", feeds, default));
    }
}
