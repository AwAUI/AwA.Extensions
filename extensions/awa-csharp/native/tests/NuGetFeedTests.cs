using System.Collections.Concurrent;
using System.Net;
using System.Text;
using AwaCSharp;

namespace AwaCSharp.Tests;

/// <summary>nuget.config merging, the multi-feed v3 client and the package manager's file edits.</summary>
public sealed class NuGetFeedTests
{
    private static NuGetFeedConfiguration Load(SolutionTempDir temp, string relative) =>
        NuGetFeedConfiguration.Load(Path.Join(temp.PathName, relative), Path.Join(temp.PathName, "user"));

    [Fact]
    public void ConfigsAreMergedFromUserLevelDownToTheProject()
    {
        using var temp = new SolutionTempDir("awa-feeds-");
        temp.Write("user/NuGet.Config", """
            <configuration><packageSources>
              <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
              <add key="Company" value="https://old.example/index.json" />
            </packageSources></configuration>
            """);
        temp.Write("w/nuget.config", """
            <configuration>
              <packageSources>
                <add key="company" value="https://pkgs.example/v3/index.json" />
                <add key="My Feed" value="local-packages" />
              </packageSources>
              <disabledPackageSources><add key="nuget.org" value="false" /></disabledPackageSources>
              <packageSourceCredentials><company>
                <add key="Username" value="u" /><add key="ClearTextPassword" value="p&amp;w" />
              </company><My_x0020_Feed><add key="Username" value="u" /><add key="Password" value="encrypted" /></My_x0020_Feed></packageSourceCredentials>
              <packageSourceMapping>
                <packageSource key="company"><package pattern="Contoso.*" /></packageSource>
                <packageSource key="My Feed"><package pattern="*" /><package pattern="Contoso.Local" /></packageSource>
              </packageSourceMapping>
            </configuration>
            """);
        var config = Load(temp, "w/src/App");
        Assert.Equal(["nuget.org", "company", "My Feed"], config.Feeds.Select(static f => f.Name));
        Assert.Equal([false, true, true], config.Feeds.Select(static f => f.Enabled));
        Assert.Equal("https://pkgs.example/v3/index.json", config.Feeds[1].Url);
        Assert.Equal(Convert.ToBase64String("u:p&w"u8), config.Feeds[1].Credential!.BasicParameter);
        Assert.DoesNotContain("p&w", config.Feeds[1].ToString(), StringComparison.Ordinal);
        Assert.Equal(Path.Join(temp.PathName, "w", "local-packages"), config.Feeds[2].Url);
        Assert.NotNull(config.Feeds[2].CredentialProblem);

        Assert.Equal(["company"], config.FeedsFor("Contoso.Http").Select(static f => f.Name));
        Assert.Equal(["My Feed"], config.FeedsFor("Contoso.Local").Select(static f => f.Name));
        Assert.Equal(["My Feed"], config.FeedsFor("Serilog").Select(static f => f.Name));

        temp.Write("w/src/nuget.config", """<configuration><packageSources><clear /><add key="only" value="https://only.example/index.json" /></packageSources></configuration>""");
        Assert.Equal("only", Assert.Single(Load(temp, "w/src/App").Feeds).Name);
    }

    [Fact]
    public void EnvironmentReferencesAndEncodedNamesAreDecoded()
    {
        Assert.Equal("a%NOPE_AWA%b", NuGetFeedConfiguration.ExpandEnvironment("a%NOPE_AWA%b"));
        Assert.Equal($"[{Environment.GetEnvironmentVariable("PATH")}]", NuGetFeedConfiguration.ExpandEnvironment("[%PATH%]"));
        Assert.Equal("My Feed", NuGetFeedConfiguration.DecodeXmlName("My_x0020_Feed"));
        Assert.Equal("a_x00", NuGetFeedConfiguration.DecodeXmlName("a_x00"));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, (HttpStatusCode, string)> respond) : HttpMessageHandler
    {
        public ConcurrentQueue<(string Url, string? Authorization)> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString()));
            var (status, body) = respond(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static readonly NuGetFeed Private = new("private", "https://pkgs.example/v3/index.json", true, null) { Credential = new NuGetFeedCredential("u", "p") };
    private static readonly NuGetFeed Broken = new("broken", "https://broken.example/v3/index.json", true, null);

    private static StubHandler Server() => new(static request => request.RequestUri!.AbsoluteUri switch
    {
        "https://pkgs.example/v3/index.json" => (HttpStatusCode.OK, """
            {"version":"3.0.0","resources":[
              {"@id":"https://pkgs.example/query","@type":"SearchQueryService"},
              {"@id":"https://cdn.example/reg/","@type":["RegistrationsBaseUrl/3.6.0"]}]}
            """),
        var u when u.StartsWith("https://pkgs.example/query", StringComparison.Ordinal) => (HttpStatusCode.OK, """
            {"totalHits":1,"data":[{"id":"Contoso.Http","version":"2.0.0+sha","description":"d","authors":["a","b"],"totalDownloads":12,"verified":true,"iconUrl":"http://insecure.example/i.png"}]}
            """),
        "https://cdn.example/reg/contoso.http/index.json" => (HttpStatusCode.OK, """
            {"items":[
              {"@id":"https://cdn.example/reg/contoso.http/page/1.json"},
              {"items":[
                {"catalogEntry":{"id":"Contoso.Http","version":"2.0.0","listed":true,"licenseExpression":"MIT","projectUrl":"javascript:alert(1)",
                  "dependencyGroups":[{"targetFramework":"net10.0","dependencies":[{"id":"Dep","range":"[1.0.0, )"}]}]}},
                {"catalogEntry":{"id":"Contoso.Http","version":"3.0.0-beta.1","listed":true}},
                {"catalogEntry":{"id":"Contoso.Http","version":"2.5.0","published":"1900-01-01T00:00:00+00:00"}}]}]}
            """),
        "https://cdn.example/reg/contoso.http/page/1.json" => (HttpStatusCode.OK, """
            {"items":[{"catalogEntry":{"id":"Contoso.Http","version":"1.0.0","listed":true,
              "vulnerabilities":[{"advisoryUrl":"https://github.com/advisories/x","severity":"2"}],
              "deprecation":{"reasons":["Legacy"],"message":"old","alternatePackage":{"id":"Contoso.Next"}}}}]}
            """),
        var u when u.StartsWith("https://broken.example", StringComparison.Ordinal) => (HttpStatusCode.ServiceUnavailable, "down"),
        _ => (HttpStatusCode.NotFound, ""),
    });

    [Fact]
    public async Task SearchMergesFeedsAndReportsTheFailingOne()
    {
        var server = Server();
        using var client = new NuGetFeedClient(server);
        var page = await client.SearchAsync([Broken, Private], "http & more", 0, 20, false, default);
        var hit = Assert.Single(page.Hits);
        Assert.Equal(("Contoso.Http", "2.0.0", "a, b", "private"), (hit.Id, hit.Version, hit.Authors, hit.Feed));
        Assert.Null(hit.IconUrl);
        Assert.Equal("broken", Assert.Single(page.Errors).Feed);
        Assert.Contains(server.Requests, static r => r.Url.Contains("q=http%20%26%20more", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MetadataReadsPagesAndCredentialsStayOnTheFeedHost()
    {
        var server = Server();
        using var client = new NuGetFeedClient(server);
        var metadata = (await client.GetMetadataAsync([Private], "contoso.http", default))!;
        Assert.Equal("Contoso.Http", metadata.Id);
        Assert.Equal(["1.0.0", "2.0.0", "2.5.0", "3.0.0-beta.1"], metadata.Versions.Select(static v => v.Version));
        Assert.Equal("2.0.0", metadata.Latest(false));
        Assert.Equal("3.0.0-beta.1", metadata.Latest(true));
        var old = metadata.Find("1.0.0")!;
        Assert.Equal("High", Assert.Single(old.Vulnerabilities).Severity);
        Assert.Equal("Contoso.Next", old.Deprecation!.AlternateId);
        Assert.Null(metadata.Find("2.0.0")!.ProjectUrl);
        Assert.Equal(("Dep", "[1.0.0, )"), Assert.Single(metadata.Find("2.0.0")!.DependencyGroups[0].Dependencies));

        Assert.All(server.Requests, static r => Assert.Equal(r.Url.StartsWith("https://pkgs.example/", StringComparison.Ordinal), r.Authorization is not null));
        int before = server.Requests.Count;
        await client.GetMetadataAsync([Private], "Contoso.Http", default);
        Assert.Equal(before, server.Requests.Count);

        Assert.False(NuGetFeedClient.MaySendCredential(Private with { Url = "http://pkgs.example/index.json" }, new Uri("http://pkgs.example/x")));
        Assert.True(NuGetFeedClient.MaySendCredential(Private with { Url = "http://localhost:5000/index.json" }, new Uri("http://localhost:5000/x")));
    }

    [Fact]
    public async Task AnOutageIsNotReportedAsAMissingPackage()
    {
        using var client = new NuGetFeedClient(Server());
        Assert.Null(await client.GetMetadataAsync([Private], "Nope", default));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetMetadataAsync([Private, Broken], "Nope", default));
        Assert.NotNull(await client.GetMetadataAsync([Private, Broken], "Contoso.Http", default));
    }

    [Fact]
    public async Task LocalFolderFeedsAreSearchable()
    {
        using var temp = new SolutionTempDir("awa-localfeed-");
        foreach (string name in (string[])["Contoso.Http2.1.0.0", "Contoso.Http2.1.1.0-rc.1", "Other.3.0.0", "Other.3.0.0.symbols"]) temp.Write($"{name}.nupkg", "not a zip");
        var feed = new NuGetFeed("local", temp.PathName, true, null);
        using var client = new NuGetFeedClient(Server());
        var page = await client.SearchAsync([feed], "contoso", 0, 20, false, default);
        Assert.Equal(("Contoso.Http2", "1.0.0"), (Assert.Single(page.Hits).Id, page.Hits[0].Version));
        Assert.Equal("1.1.0-rc.1", (await client.GetMetadataAsync([feed], "contoso.http2", default))!.Latest(true));
        Assert.Single((await client.SearchAsync([feed with { Url = temp.PathName + "/none" }], "", 0, 20, false, default)).Errors);
    }

    // ------------------------------------------------------------------ package manager

    private static (SolutionTempDir Temp, string Props, string A, string B, string Inline) Workspace()
    {
        var temp = new SolutionTempDir("awa-pm-");
        string props = temp.Write("cpm/Directory.Packages.props", """
            <Project>
              <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Serilog" Version="4.2.0" />
                <PackageVersion Include="Xunit" Version="2.9.0" />
              </ItemGroup>
            </Project>
            """);
        string a = temp.Write("cpm/A/A.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="Serilog" />
              </ItemGroup>
            </Project>
            """);
        string b = temp.Write("cpm/B/B.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="Serilog" VersionOverride="4.0.0" />
              </ItemGroup>
            </Project>
            """);
        string inline = temp.Write("plain/C/C.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="Serilog" Version="$(SerilogVersion)" />
              </ItemGroup>
            </Project>
            """);
        return (temp, props, a, b, inline);
    }

    [Fact]
    public void InstallUpdatesCentralVersionsAndOverridesWhereTheyAreDeclared()
    {
        var (temp, props, a, b, inline) = Workspace();
        using var _ = temp;
        var snapshot = new CSharpWorkspaceModel().Scan([temp.PathName]);
        var cpm = snapshot.Projects.Where(static p => p.Name is "A" or "B").ToList();

        var changes = PackageManager.Install(snapshot, cpm, "Serilog", "4.3.0");
        Assert.Equal(["4.2.0", "4.0.0"], changes.OrderBy(static c => c.File, StringComparer.Ordinal).Select(static c => c.FromVersion));
        Assert.Contains("Include=\"Serilog\" Version=\"4.3.0\"", File.ReadAllText(props), StringComparison.Ordinal);
        Assert.Contains("<PackageReference Include=\"Serilog\" />", File.ReadAllText(a), StringComparison.Ordinal);
        Assert.Contains("VersionOverride=\"4.3.0\"", File.ReadAllText(b), StringComparison.Ordinal);

        // One project of the batch is refused: nothing at all is written.
        string before = File.ReadAllText(props);
        Assert.Throws<SolutionEditException>(() => PackageManager.Install(snapshot, snapshot.Projects, "Serilog", "5.0.0"));
        Assert.Equal(before, File.ReadAllText(props));
        Assert.Contains("$(SerilogVersion)", File.ReadAllText(inline), StringComparison.Ordinal);
        Assert.Throws<SolutionEditException>(() => PackageManager.Install(snapshot, cpm, "Bad Id", "1.0.0"));
        Assert.Throws<SolutionEditException>(() => PackageManager.Install(snapshot, cpm, "Serilog", "1.*"));
    }

    [Fact]
    public void UninstallPrunesACentralVersionOnlyWhenNobodyUsesIt()
    {
        var (temp, props, _, _, _) = Workspace();
        using var __ = temp;
        var model = new CSharpWorkspaceModel();
        var snapshot = model.Scan([temp.PathName]);
        PackageManager.Uninstall(snapshot, [snapshot.Projects.Single(static p => p.Name == "A")], "serilog");
        Assert.Contains("Serilog", File.ReadAllText(props), StringComparison.Ordinal);
        snapshot = model.Scan([temp.PathName]);
        PackageManager.Uninstall(snapshot, [snapshot.Projects.Single(static p => p.Name == "B")], "Serilog");
        Assert.DoesNotContain("Serilog", File.ReadAllText(props), StringComparison.Ordinal);
        Assert.Contains("Xunit", File.ReadAllText(props), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StatusSkipsVersionsThatAreNotPlain()
    {
        var (temp, _, _, _, _) = Workspace();
        using var __ = temp;
        var installed = PackageManager.Installed(new CSharpWorkspaceModel().Scan([temp.PathName]));
        var package = Assert.Single(installed);
        Assert.Equal(3, package.References.Count);
        using var client = new NuGetFeedClient(new StubHandler(static r => (HttpStatusCode.OK, r.RequestUri!.AbsolutePath.EndsWith("/v3/index.json", StringComparison.Ordinal)
            ? """{"resources":[{"@id":"https://f.example/flat/","@type":"PackageBaseAddress/3.0.0"}]}"""
            : """{"versions":["4.0.0","4.2.0","4.3.0","5.0.0-dev"]}""")));
        var config = Load(temp, "none");
        var status = Assert.Single(await new PackageManager(client).CheckAsync(installed, config, false, null, default));
        Assert.Equal("4.3.0", status.LatestVersion);
        Assert.Equal(["A", "B"], status.Outdated.Select(static r => r.Project.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void LensUpgradesTouchOnlyOlderPlainVersions()
    {
        const string xml = """
            <Project>
              <ItemGroup>
                <PackageVersion Include="A" Version="1.0.0" />
                <PackageVersion Include="A" Version="3.0.0" Condition="'$(TFM)' == 'x'" />
                <PackageVersion Include="A" Version="$(AVersion)" />
                <PackageVersion Include="B" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """;
        string result = ProjectFileEditor.UpgradeDeclarations(xml, "a", "2.0.0");
        Assert.Equal(xml.Replace("Include=\"A\" Version=\"1.0.0\"", "Include=\"A\" Version=\"2.0.0\"", StringComparison.Ordinal), result);
    }

    [Fact]
    public void AuditReportIsFlattened()
    {
        const string json = """
            noise before
            {"version":1,"projects":[{"path":"/w/A.csproj","frameworks":[{"framework":"net10.0",
              "topLevelPackages":[{"id":"Old","requestedVersion":"1.0.0","resolvedVersion":"1.0.0","deprecationReasons":["Legacy"],"alternativePackage":{"id":"New","versionRange":">= 0"}}],
              "transitivePackages":[{"id":"Bad","resolvedVersion":"2.0.0","vulnerabilities":[{"severity":"High","advisoryurl":"https://x"},{"severity":"Low","advisoryurl":"https://y"}]}]}]},
              {"path":"/w/B.csproj"}]}
            """;
        var findings = PackageManager.ParseAudit(json);
        Assert.Equal(3, findings.Count);
        Assert.Equal(("Old", "deprecated", "New", false), (findings[0].Id, findings[0].Kind, findings[0].Detail, findings[0].Transitive));
        Assert.Equal(("Bad", "High", true), (findings[1].Id, findings[1].Severity, findings[1].Transitive));
        // A failed check must never look like "no findings".
        Assert.Throws<SolutionEditException>(() => PackageManager.ParseAudit("error: nothing"));
        Assert.Throws<SolutionEditException>(() => PackageManager.ParseAudit("""{"version":1,"problems":[{"level":"error","text":"no assets"}],"projects":[]}"""));
    }
}
