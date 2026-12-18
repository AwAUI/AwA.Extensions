using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AwaCSharp;

namespace AwaCSharp.Tests;

/// <summary>
/// Loopback NuGet v3 Search + FlatContainer server serving the same fixture JSON as test "9." in
/// test/csharp-extension.test.mjs, plus a slow endpoint for timeout/cancellation tests.
/// </summary>
internal sealed class LoopbackNuGetServer : IDisposable
{
    private static readonly (string Id, string Json)[] Catalog =
    [
        ("Humanizer.Core", """{"id":"Humanizer.Core","version":"2.14.1","description":"Humanizer meets all your .NET needs for manipulating strings and dates","authors":["Mehdi Khalili"],"totalDownloads":95400000,"verified":true,"versions":[{"version":"2.14.0"},{"version":"2.14.1"}]}"""),
        ("Serilog", """{"id":"Serilog","version":"4.3.0","description":"Simple .NET logging with fully-structured events","authors":["Serilog Contributors"],"totalDownloads":1200000000,"verified":true,"versions":[{"version":"4.2.0"},{"version":"4.3.0"}]}"""),
    ];

    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _stop = new();

    public LoopbackNuGetServer()
    {
        for (var attempt = 0; ; attempt++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            try
            {
                _listener.Start();
                break;
            }
            catch (HttpListenerException) when (attempt < 5)
            {
                _listener.Close();
            }
        }
        _ = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public string SearchUrl => $"{BaseUrl}/query";
    public string FlatContainerUrl => $"{BaseUrl}/v3-flatcontainer";
    public ConcurrentQueue<HttpListenerRequest> Requests { get; } = new();
    public Dictionary<string, string> StaticJson { get; } = new(StringComparer.Ordinal);

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (HttpListenerException)
            {
                return;
            }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        Requests.Enqueue(req);
        var res = ctx.Response;
        res.ContentType = "application/json";
        var path = req.Url!.AbsolutePath;
        string body;
        if (path == "/query")
        {
            var q = (req.QueryString["q"] ?? "").ToLowerInvariant();
            body = "{\"data\":[" + string.Join(",", Catalog.Where(p => p.Id.ToLowerInvariant().Contains(q, StringComparison.Ordinal)).Select(p => p.Json)) + "]}";
        }
        else if (path == "/v3-flatcontainer/serilog/index.json")
        {
            body = """{"versions":["4.1.0","4.2.0","4.3.0","5.0.0-preview.1"]}""";
        }
        else if (path == "/v3-flatcontainer/humanizer.core/index.json")
        {
            body = """{"versions":["2.13.14","2.14.1"]}""";
        }
        else if (StaticJson.TryGetValue(path, out var json))
        {
            body = json;
        }
        else if (path.StartsWith("/slow", StringComparison.Ordinal))
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), _stop.Token);
            }
            catch (OperationCanceledException)
            {
            }
            body = """{"versions":[]}""";
        }
        else
        {
            res.StatusCode = 404;
            body = """{"error":"Not Found"}""";
        }
        try
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            res.ContentLength64 = bytes.Length;
            await res.OutputStream.WriteAsync(bytes);
            res.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException)
        {
            // Client went away (timeout / cancellation tests).
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Close();
        _stop.Dispose();
    }
}

public sealed class NuGetClientTests : IDisposable
{
    private readonly LoopbackNuGetServer _server = new();
    private readonly string _tempWs = Directory.CreateTempSubdirectory("awa-nuget-cpm-").FullName;

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_tempWs, recursive: true);
    }

    private NuGetClientOptions Options => new() { SearchUrl = _server.SearchUrl, FlatContainerUrl = _server.FlatContainerUrl };

    // --- nuget.config ---

    [Fact]
    public void ParseNuGetConfigHonorsClearCommentsAndDisabledSources()
    {
        const string xml = """
            <?xml version="1.0"?>
            <configuration>
              <!-- <packageSources><add key="commented" value="x"/></packageSources> -->
              <packageSources>
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
                <add key=" Private " value=" https://pkgs.example/v3/index.json " />
                <ADD KEY="Upper" VALUE="https://upper/" />
                <add value="no-key"/>
                <clear/>
                <add key="after-clear" value="https://after/" />
                <add key="Disabled" value="https://disabled/" />
                <add key="other" value="https://other/" />
                <addition key="nope" value="x" />
              </packageSources>
              <disabledPackageSources>
                <add key="disabled" value="true" />
                <add key="other" value="false" />
                <add key="after-clear" />
              </disabledPackageSources>
            </configuration>
            """;
        Assert.Equal(
        [
            new NuGetSourceEntry("after-clear", "https://after/", false),
            new NuGetSourceEntry("Disabled", "https://disabled/", false),
            new NuGetSourceEntry("other", "https://other/", true),
        ], NuGetClient.ParseNuGetConfig(xml));

        var trimmed = NuGetClient.ParseNuGetConfig("""<configuration><packageSources><add key=" Private " value=" https://p/ " /><ADD KEY="Upper" VALUE="https://upper/" /></packageSources></configuration>""");
        Assert.Equal([new NuGetSourceEntry("Private", "https://p/", true), new NuGetSourceEntry("Upper", "https://upper/", true)], trimmed);
        Assert.Empty(NuGetClient.ParseNuGetConfig("<configuration/>"));
    }

    [Fact]
    public void DiscoverNuGetConfigSourcesFindsWorkspaceConfigOrFallsBackToNuGetOrg()
    {
        var fallback = NuGetClient.DiscoverNuGetConfigSources([_tempWs]);
        Assert.Null(fallback.ConfigPath);
        Assert.Equal([new NuGetSourceEntry("nuget.org", "https://api.nuget.org/v3/index.json", true)], fallback.Sources);

        var configPath = Path.Join(_tempWs, "nuget.config");
        File.WriteAllText(configPath, $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="local-mirror" value="http://127.0.0.1:{_server.Port}/v3/index.json" />
              </packageSources>
            </configuration>
            """);
        var discovered = NuGetClient.DiscoverNuGetConfigSources([Path.Join(_tempWs, "missing"), _tempWs]);
        Assert.Equal(configPath, discovered.ConfigPath);
        var source = Assert.Single(discovered.Sources);
        Assert.Equal("local-mirror", source.Name);
        Assert.Equal($"http://127.0.0.1:{_server.Port}/v3/index.json", source.Url);
        Assert.True(source.Enabled);
    }

    // --- Versions ---

    [Fact]
    public void CompareNuGetVersionsMatchesTsOrdering()
    {
        Assert.True(NuGetClient.CompareNuGetVersions("4.2.0", "4.3.0") < 0);
        Assert.True(NuGetClient.CompareNuGetVersions("10.0.0", "9.9.9") > 0);
        Assert.Equal(0, NuGetClient.CompareNuGetVersions("1.0", "1.0.0"));
        Assert.Equal(0, NuGetClient.CompareNuGetVersions(" 1.2.3 ", "1.2.3"));
        Assert.True(NuGetClient.CompareNuGetVersions("1.0.0", "1.0.0-rc.1") > 0);
        Assert.True(NuGetClient.CompareNuGetVersions("1.0.0-beta.2", "1.0.0-beta.10") < 0);
        Assert.Equal(0, NuGetClient.CompareNuGetVersions("1.0.0-Beta", "1.0.0-beta"));
        Assert.Equal(0, NuGetClient.CompareNuGetVersions("1.0.0-rc-1", "1.0.0-rc-2")); // split('-', 2) drops "-2"
        Assert.Equal(0, NuGetClient.CompareNuGetVersions("1.0.0-01", "1.0.0-1"));
        Assert.Equal(-1, NuGetClient.CompareNuGetVersions("1.0.0-a_b", "1.0.0-a.b"));
        Assert.Equal(1, NuGetClient.CompareNuGetVersions("1.0.0-a", "1.0.0-1"));

        string[] input = ["1.0.0-beta.2", "1.0.0-beta.10", "1.0.0", "1.0", "1.0.0-alpha", "1.0.0-Beta", "2.0.0-rc-1", "10.0.0", "9.9.9"];
        Assert.Equal(
            ["1.0.0-alpha", "1.0.0-Beta", "1.0.0-beta.2", "1.0.0-beta.10", "1.0.0", "1.0", "2.0.0-rc-1", "9.9.9", "10.0.0"],
            input.Order(Comparer<string>.Create(NuGetClient.CompareNuGetVersions)));

        Assert.True(NuGetClient.IsPrereleaseVersion("5.0.0-preview.1"));
        Assert.False(NuGetClient.IsPrereleaseVersion("5.0.0"));
    }

    [Theory]
    [InlineData(0L, "0")]
    [InlineData(999L, "999")]
    [InlineData(1_250L, "1.3K")]
    [InlineData(1_450_000L, "1.4M")]
    [InlineData(95_400_000L, "95.4M")]
    [InlineData(1_200_000_000L, "1.2B")]
    [InlineData(1_250_000_000L, "1.3B")]
    [InlineData(12_345_678_901L, "12.3B")]
    public void FormatDownloadCountMatchesToFixed(long downloads, string expected) =>
        Assert.Equal(expected, NuGetClient.FormatDownloadCount(downloads));

    // --- HTTP against loopback server ---

    [Fact]
    public async Task SearchNuGetPackagesAgainstLoopbackServer()
    {
        var results = await NuGetClient.SearchNuGetPackagesAsync("  Humanizer ", Options);
        var item = Assert.Single(results);
        Assert.Equal("Humanizer.Core", item.Id);
        Assert.Equal("2.14.1", item.Version);
        Assert.Equal("Humanizer meets all your .NET needs for manipulating strings and dates", item.Description);
        Assert.Equal(["Mehdi Khalili"], item.Authors);
        Assert.Equal(95_400_000, item.TotalDownloads);
        Assert.True(item.Verified);
        Assert.Equal(["2.14.0", "2.14.1"], item.Versions);

        Assert.True(_server.Requests.TryDequeue(out var req));
        Assert.Equal("/query?q=Humanizer&take=20&prerelease=false&semVerLevel=2.0.0", req.RawUrl);
        Assert.Equal("application/json", req.Headers["Accept"]);
        Assert.Equal("AwA.Code-CSharp/0.2.0", req.Headers["User-Agent"]);

        var all = await NuGetClient.SearchNuGetPackagesAsync("", Options with { Take = 5, Prerelease = true });
        Assert.Equal(["Humanizer.Core", "Serilog"], all.Select(p => p.Id));
        Assert.Equal(1_200_000_000, all[1].TotalDownloads);
        Assert.Empty(await NuGetClient.SearchNuGetPackagesAsync("does-not-exist", Options));
    }

    [Fact]
    public async Task SearchNuGetPackagesRebuildsQueryLikeUrlSearchParams()
    {
        await NuGetClient.SearchNuGetPackagesAsync("  Hu manizer \u00e9&=+*~ ", Options with { SearchUrl = $"  {_server.SearchUrl}?foo=bar&q=old&take=1&q=old2&x  " });
        await NuGetClient.SearchNuGetPackagesAsync("x", Options with { SearchUrl = $"{_server.SearchUrl}?a=1+2&b=%20c%zz&&c#frag" });
        await NuGetClient.SearchNuGetPackagesAsync("ser/log", Options with { SearchUrl = $"{_server.SearchUrl}???" });
        // Expected values produced by WHATWG URL + URLSearchParams.set in Node.
        Assert.Equal(
        [
            "/query?foo=bar&q=Hu+manizer+%C3%A9%26%3D%2B*%7E&take=20&x=&prerelease=false&semVerLevel=2.0.0",
            "/query?a=1+2&b=+c%25zz&c=&q=x&take=20&prerelease=false&semVerLevel=2.0.0",
            "/query?q=ser%2Flog&take=20&prerelease=false&semVerLevel=2.0.0",
        ], _server.Requests.Select(r => r.RawUrl));
    }

    [Fact]
    public async Task SearchNuGetPackagesNormalizesLoosePayloads()
    {
        _server.StaticJson["/loose"] = """
            {"data":[
              {"id":""},
              {"version":"1.0"},
              5,
              {"id":"Loose.Pkg","description":"  multi\n\tline   text  ","authors":"Single Author","totalDownloads":"12","verified":1,"versions":[{"version":""},{},{"version":"1.0"}]}
            ]}
            """;
        var item = Assert.Single(await NuGetClient.SearchNuGetPackagesAsync("q", Options with { SearchUrl = $"{_server.BaseUrl}/loose" }));
        Assert.Equal(new NuGetSearchResultItem("Loose.Pkg", "", "multi line text", item.Authors, 0, true, item.Versions), item);
        Assert.Equal(["Single Author"], item.Authors);
        Assert.Equal(["1.0"], item.Versions);

        _server.StaticJson["/empty"] = """{"other":1}""";
        Assert.Empty(await NuGetClient.SearchNuGetPackagesAsync("q", Options with { SearchUrl = $"{_server.BaseUrl}/empty" }));
    }

    [Fact]
    public async Task FetchNuGetPackageVersionsSortsAndPicksLatestStableAndPrerelease()
    {
        var serilog = await NuGetClient.FetchNuGetPackageVersionsAsync(" Serilog ", Options with { FlatContainerUrl = _server.FlatContainerUrl + "//" });
        Assert.Equal("Serilog", serilog.Id);
        Assert.Equal(["4.1.0", "4.2.0", "4.3.0", "5.0.0-preview.1"], serilog.Versions);
        Assert.Equal("4.3.0", serilog.LatestStable);
        Assert.Equal("5.0.0-preview.1", serilog.LatestPrerelease);
        Assert.True(NuGetClient.CompareNuGetVersions("4.2.0", serilog.LatestStable!) < 0);

        var humanizer = await NuGetClient.FetchNuGetPackageVersionsAsync("Humanizer.Core", Options);
        Assert.Equal(["2.13.14", "2.14.1"], humanizer.Versions);
        Assert.Equal("2.14.1", humanizer.LatestStable);

        _server.StaticJson["/v3-flatcontainer/unsorted/index.json"] = """{"versions":["2.0.0-rc.10","1.0","2.0.0-rc.2","1.0.0","2.0.0"]}""";
        var unsorted = await NuGetClient.FetchNuGetPackageVersionsAsync("Unsorted", Options);
        Assert.Equal(["1.0", "1.0.0", "2.0.0-rc.2", "2.0.0-rc.10", "2.0.0"], unsorted.Versions);

        _server.StaticJson["/v3-flatcontainer/none/index.json"] = "{}";
        var none = await NuGetClient.FetchNuGetPackageVersionsAsync("none", Options);
        Assert.Empty(none.Versions);
        Assert.Null(none.LatestStable);
        Assert.Null(none.LatestPrerelease);
    }

    [Fact]
    public async Task FetchNuGetPackageVersionsEncodesIdAndReportsHttpErrors()
    {
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            NuGetClient.FetchNuGetPackageVersionsAsync("Missing Pkg/\u00e9", Options));
        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal($"HTTP 404 Not Found from {_server.FlatContainerUrl}/missing%20pkg%2F%C3%A9/index.json", ex.Message);
        Assert.True(_server.Requests.TryDequeue(out var req));
        Assert.Equal("/v3-flatcontainer/missing%20pkg%2F%C3%A9/index.json", req.RawUrl);
    }

    [Fact]
    public async Task RequestsTimeOutAndHonorCancellation()
    {
        var slow = Options with { FlatContainerUrl = $"{_server.BaseUrl}/slow", TimeoutMs = 150 };
        var timeout = await Assert.ThrowsAsync<TimeoutException>(() => NuGetClient.FetchNuGetPackageVersionsAsync("x", slow));
        Assert.Equal("Request timed out after 150ms", timeout.Message);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var aborted = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NuGetClient.SearchNuGetPackagesAsync("x", Options, cts.Token));
        Assert.Equal("Request aborted", aborted.Message);

        using var midFlight = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            NuGetClient.FetchNuGetPackageVersionsAsync("x", slow with { TimeoutMs = 10_000 }, midFlight.Token));
    }

    // --- CPM-aware XML editing (expected text produced by src/nuget/nugetClient.ts under Node) ---

    private const string CpmProps = """
        <Project>
          <PropertyGroup>
            <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
          </PropertyGroup>
          <ItemGroup>
            <PackageVersion Include="Serilog" Version="4.2.0" />
          </ItemGroup>
        </Project>

        """;

    private const string CpmCsproj = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Serilog" />
          </ItemGroup>
        </Project>

        """;

    [Fact]
    public async Task CpmAddUpgradeRemoveFlowMatchesTs()
    {
        var propsPath = Path.Join(_tempWs, "Directory.Packages.props");
        var csprojPath = Path.Join(_tempWs, "OrderApi.csproj");
        File.WriteAllText(propsPath, CpmProps.ReplaceLineEndings("\n"));
        File.WriteAllText(csprojPath, CpmCsproj.ReplaceLineEndings("\n"));

        // Search + CPM-aware install of Humanizer.Core (props gets the version, csproj stays versionless)
        var pkg = (await NuGetClient.SearchNuGetPackagesAsync("Humanizer", Options))[0];
        var addProps = NuGetClient.UpsertCpmPackageVersion(File.ReadAllText(propsPath), pkg.Id, pkg.Version);
        Assert.Equal(new NuGetXmlEditResult(true,
            "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageVersion Include=\"Serilog\" Version=\"4.2.0\" />\n    <PackageVersion Include=\"Humanizer.Core\" Version=\"2.14.1\" />\n  </ItemGroup>\n</Project>\n",
            "added"), addProps);
        File.WriteAllText(propsPath, addProps.Xml);
        var addProj = NuGetClient.UpsertCsprojPackageReference(File.ReadAllText(csprojPath), pkg.Id, null);
        Assert.Equal(new NuGetXmlEditResult(true,
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Serilog\" />\n    <PackageReference Include=\"Humanizer.Core\" />\n  </ItemGroup>\n</Project>\n",
            "added"), addProj);
        File.WriteAllText(csprojPath, addProj.Xml);

        // Outdated check: Serilog 4.2.0 -> 4.3.0 (ignoring 5.0.0-preview.1) and CPM upgrade
        var latest = (await NuGetClient.FetchNuGetPackageVersionsAsync("Serilog", Options)).LatestStable!;
        Assert.True(NuGetClient.CompareNuGetVersions("4.2.0", latest) < 0);
        var upgrade = NuGetClient.UpsertCpmPackageVersion(File.ReadAllText(propsPath), "Serilog", latest);
        Assert.Equal("updated", upgrade.Action);
        Assert.Contains("<PackageVersion Include=\"Serilog\" Version=\"4.3.0\" />", upgrade.Xml, StringComparison.Ordinal);
        File.WriteAllText(propsPath, upgrade.Xml);
        Assert.Equal(new NuGetXmlEditResult(false, upgrade.Xml, "unchanged"), NuGetClient.UpsertCpmPackageVersion(upgrade.Xml, "serilog", "4.3.0"));

        // CPM-aware remove from csproj and prune from Directory.Packages.props
        var rmProj = NuGetClient.RemoveCsprojPackageReference(File.ReadAllText(csprojPath), "Humanizer.Core");
        Assert.Equal(new NuGetXmlRemoveResult(true, CpmCsproj.ReplaceLineEndings("\n")), rmProj);
        var rmProps = NuGetClient.RemoveCpmPackageVersion(File.ReadAllText(propsPath), "Humanizer.Core");
        Assert.True(rmProps.Changed);
        Assert.Equal(CpmProps.ReplaceLineEndings("\n").Replace("4.2.0", "4.3.0", StringComparison.Ordinal), rmProps.Xml);
        Assert.Equal(new NuGetXmlRemoveResult(false, rmProps.Xml), NuGetClient.RemoveCpmPackageVersion(rmProps.Xml, "Humanizer.Core"));
    }

    private const string CrlfCsproj =
        "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <ItemGroup>\r\n    <PackageReference Include=\"Serilog\" Version=\"4.2.0\" />\r\n    <PackageReference Include=\"Humanizer.Core\" Version=\"2.14.1\">\r\n      <PrivateAssets>all</PrivateAssets>\r\n    </PackageReference>\r\n  </ItemGroup>\r\n</Project>\r\n";

    [Fact]
    public void UpsertCsprojPackageReferenceVariantsMatchTs()
    {
        Assert.Equal(new NuGetXmlEditResult(true, CrlfCsproj.Replace("Version=\"4.2.0\"", "Version=\"4.3.0\"", StringComparison.Ordinal), "updated"),
            NuGetClient.UpsertCsprojPackageReference(CrlfCsproj, "serilog", "4.3.0"));
        Assert.Equal(new NuGetXmlEditResult(true, CrlfCsproj.Replace(" Version=\"4.2.0\"", "", StringComparison.Ordinal), "updated"),
            NuGetClient.UpsertCsprojPackageReference(CrlfCsproj, "Serilog", null));
        Assert.Equal(new NuGetXmlEditResult(false, CrlfCsproj, "unchanged"),
            NuGetClient.UpsertCsprojPackageReference(CrlfCsproj, "Humanizer.Core", "2.14.1"));
        Assert.Equal(new NuGetXmlEditResult(true,
                "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <ItemGroup>\r\n    <PackageReference Include=\"Serilog\" Version=\"4.2.0\" />\r\n    <PackageReference Include=\"Humanizer.Core\" Version=\"2.14.1\">\r\n      <PrivateAssets>all</PrivateAssets>\r\n    </PackageReference>\r\n    <PackageReference Include=\"New.Pkg\" Version=\"1.0.0\" />\r\n  </ItemGroup>\r\n</Project>\r\n",
                "added"),
            NuGetClient.UpsertCsprojPackageReference(CrlfCsproj, "New.Pkg", "1.0.0"));
        Assert.Equal(new NuGetXmlRemoveResult(true,
                "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <ItemGroup>\r\n    <PackageReference Include=\"Serilog\" Version=\"4.2.0\" />\r\n  </ItemGroup>\r\n</Project>\r\n"),
            NuGetClient.RemoveCsprojPackageReference(CrlfCsproj, "humanizer.core"));

        Assert.Equal(new NuGetXmlEditResult(true,
                "<Project Sdk=\"Microsoft.NET.Sdk\">  <ItemGroup>\n    <PackageReference Include=\"A\" Version=\"1\" />\n  </ItemGroup>\n</Project>",
                "added"),
            NuGetClient.UpsertCsprojPackageReference("<Project Sdk=\"Microsoft.NET.Sdk\"></Project>", "A", "1"));
        Assert.Equal(new NuGetXmlEditResult(true,
                "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"AxB\"   Version='1.0' />\n    <PackageReference Include=\"A.B\" Version=\"2.0\" />\n  </ItemGroup>\n</Project>",
                "updated"),
            NuGetClient.UpsertCsprojPackageReference("<Project>\n  <ItemGroup>\n    <PackageReference Include=\"AxB\"   Version='1.0' />\n    <PackageReference Include=\"A.B\" />\n  </ItemGroup>\n</Project>", "A.B", "2.0"));
    }

    [Fact]
    public void UpsertUsesJsReplacementTemplateSemantics()
    {
        // TS inserts via String.prototype.replace with a template string, so "$1"/"$$"/"$&" inside ids expand.
        Assert.Equal(new NuGetXmlEditResult(true,
                "<Project>\n  <PropertyGroup><X>1</X></PropertyGroup>\n  <ItemGroup>\n    <PackageVersion Include=\"We</Project>ird$\" Version=\"</Project>\" />\n  </ItemGroup>\n</Project>",
                "added"),
            NuGetClient.UpsertCpmPackageVersion("<Project>\n  <PropertyGroup><X>1</X></PropertyGroup>\n</Project>", "We$1ird$$", "$&"));
        Assert.Equal(new NuGetXmlEditResult(false, "no project", "unchanged"), NuGetClient.UpsertCpmPackageVersion("no project", "A", "1"));
    }
}
