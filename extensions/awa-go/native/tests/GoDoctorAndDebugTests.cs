using System.Text.Json.Nodes;

namespace AwaGo.Tests;

// Port of awa-go.test.mjs test 4 ("Read-only Go Doctor & awa-delve DebugConfigurationProvider") plus hermetic tool
// detection (fake executables in a temp layout) and the resolveDebugConfiguration defaults.
public sealed class GoDoctorAndDebugTests
{
    private static void AssertJson(string expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), actual), $"Expected:\n{expected}\nActual:\n{actual?.ToJsonString()}");

    /// <summary>Empty environment: nothing on PATH, no GOROOT/GOPATH, a temp HOME and no well-known dirs.</summary>
    internal static GoToolEnvironment EmptyEnvironment(string home) => new()
    {
        PathVariable = "",
        Home = home,
        IsWindows = OperatingSystem.IsWindows(),
        WellKnownBinDirs = [],
    };

    private static string WriteScript(TempDir temp, string relative, string body)
    {
        string path = temp.Write(relative, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Fact]
    public async Task RealDoctorReportsEveryTool()
    {
        var platform = new FakeGoPlatform(full: true);
        using var core = await GoExtensionCore.ActivateAsync(platform, cancellation: CancellationToken.None);

        var report = await core.RunDoctorAsync(CancellationToken.None);
        Assert.Contains(report.Health, (string[])["healthy", "degraded", "missing-go"]);
        foreach (string label in (string[])["go:", "gopls:", "dlv:", "staticcheck:", "golangci-lint:", "gofmt:"])
            Assert.Contains(report.SummaryLines, l => l.Contains(label, StringComparison.Ordinal));
        Assert.StartsWith($"AwA Go Doctor — status: {report.Health.ToUpperInvariant()} ({GoDetector.NodePlatform}/{GoDetector.NodeArch})", report.SummaryLines[0]);
        if (report.Tooling.Go.Available)
        {
            Assert.True(Path.IsPathFullyQualified(report.Tooling.Go.Path!));
            Assert.StartsWith("go version go", report.Tooling.Go.Version);
            Assert.Equal("installed", report.Tooling.Gofmt.Version);
        }
        Assert.Equal(report.Health switch { "healthy" => "Go Doctor ✓", "degraded" => $"Go Doctor ⚠ {report.Recommendations.Count}", _ => "Go Doctor ⊗" },
            core.StatusBar.GetSnapshot().DoctorText);

        var json = report.ToJson();
        Assert.Equal(["health", "tooling", "workspace", "recommendations", "summaryLines"], json.Select(p => p.Key));
        Assert.Equal(["platform", "arch", "go", "gofmt", "gopls", "dlv", "staticcheck", "golangciLint"], json["tooling"]!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public async Task DebugProviderProvidesAndResolvesConfigurations()
    {
        var platform = new FakeGoPlatform(full: true);
        using var core = await GoExtensionCore.ActivateAsync(platform, cancellation: CancellationToken.None);

        Assert.True(platform.DebugProviders.ContainsKey("awa-delve"));
        var provider = platform.DebugProviders["awa-delve"];
        var initial = await provider.ProvideDebugConfigurationsAsync(null, CancellationToken.None);
        Assert.Equal(3, initial.Count);
        Assert.Equal("awa-delve", initial[0]["type"]!.GetValue<string>());
        Assert.Equal("Go: Launch package (Delve)", initial[0]["name"]!.GetValue<string>());

        var attach = await provider.ResolveDebugConfigurationAsync(null, new JsonObject { ["type"] = "awa-delve", ["name"] = "Attach", ["request"] = "attach" }, CancellationToken.None);
        Assert.Equal("remote", attach!["mode"]!.GetValue<string>());
        Assert.Equal(2345, attach["port"]!.GetValue<int>());
        Assert.Equal("127.0.0.1", attach["host"]!.GetValue<string>());
    }

    [Fact]
    public void BuildLaunchConfigurationsMatchesTs()
    {
        var snap = new GoWorkspaceSnapshot { PrimaryModule = new ParsedGoMod { ModulePath = "github.com/acme/svc-a" } };
        var configs = GoDebugConfigurationProvider.BuildGoLaunchConfigurations(snap);
        AssertJson("""
            [
              {"name":"Go: Launch svc-a (Delve)","type":"awa-delve","request":"launch","mode":"auto","program":"${fileDirname}","args":[],"cwd":"${workspaceFolder}","env":{}},
              {"name":"Go: Debug Current Test Package (Delve)","type":"awa-delve","request":"launch","mode":"test","program":"${fileDirname}","args":[],"cwd":"${workspaceFolder}"},
              {"name":"Go: Attach Remote Delve","type":"awa-delve","request":"attach","mode":"remote","host":"127.0.0.1","port":2345}
            ]
            """, new JsonArray([.. configs]));
        Assert.Equal(["name", "type", "request", "mode", "program", "args", "cwd", "env"], configs[0].Select(p => p.Key));
    }

    [Fact]
    public void ResolveDebugConfigurationDefaults()
    {
        // Empty config: launch defaults appended in TS spread order.
        var empty = GoDebugConfigurationProvider.Resolve(new JsonObject(), "/go/bin/dlv");
        Assert.Equal("""{"type":"awa-delve","name":"Go: Launch Package (Delve)","request":"launch","mode":"auto","program":"${fileDirname}","dlvToolPath":"/go/bin/dlv"}""",
            empty.ToJsonString());

        // Existing keys keep their position; falsy values are replaced; explicit dlvToolPath wins.
        var custom = GoDebugConfigurationProvider.Resolve(
            JsonNode.Parse("""{"request":"launch","name":"","program":"./cmd","mode":"","dlvToolPath":"/custom/dlv","type":"awa-delve"}""")!.AsObject(),
            "/go/bin/dlv");
        Assert.Equal("""{"request":"launch","name":"Go: Launch Package (Delve)","program":"./cmd","mode":"auto","dlvToolPath":"/custom/dlv","type":"awa-delve"}""",
            custom.ToJsonString());

        // Attach local: no host/port defaults; port 0 is falsy for remote.
        var local = GoDebugConfigurationProvider.Resolve(JsonNode.Parse("""{"type":"awa-delve","name":"L","request":"attach","mode":"local","processId":42}""")!.AsObject(), null);
        Assert.Equal("""{"type":"awa-delve","name":"L","request":"attach","mode":"local","processId":42}""", local.ToJsonString());
        var remote = GoDebugConfigurationProvider.Resolve(JsonNode.Parse("""{"type":"awa-delve","name":"R","request":"attach","port":0}""")!.AsObject(), null);
        Assert.Equal("""{"type":"awa-delve","name":"R","request":"attach","port":2345,"mode":"remote","host":"127.0.0.1"}""", remote.ToJsonString());
    }

    [Fact]
    public async Task DetectsToolsFromEverySourceWithoutRelativePaths()
    {
        if (OperatingSystem.IsWindows()) return; // shell-script fakes
        using var temp = new TempDir("awa-go-detect-");
        string home = Path.Join(temp.Path, "home");
        Directory.CreateDirectory(home);
        string configured = WriteScript(temp, "custom/mygo", "echo 'go version go9.9.9 custom'");
        WriteScript(temp, "pathbin/gopls", "printf 'golang.org/x/tools/gopls v0.99.0\\n    build info\\n'");
        WriteScript(temp, "goroot/bin/go", "echo 'go version go1.0.0 goroot'");
        WriteScript(temp, "goroot/bin/gofmt", "exit 0");
        WriteScript(temp, "gopath/bin/dlv", "echo 'Delve Debugger'; echo 'Version: 1.99.0'");
        WriteScript(temp, "home/.awacode/tools/staticcheck/staticcheck", "exit 3");
        // A relative PATH entry must never be searched.
        WriteScript(temp, "golangci-lint", "echo nope");

        var env = EmptyEnvironment(home) with
        {
            PathVariable = string.Join(':', ".", Path.Join(temp.Path, "pathbin"), "relative/dir"),
            Goroot = Path.Join(temp.Path, "goroot"),
            Gopath = Path.Join(temp.Path, "gopath"),
        };
        var settings = new GoExtensionSettings { GoPath = configured };
        var tooling = await GoDetector.DetectGoToolingAsync(settings, env, CancellationToken.None);

        Assert.Equal(new DetectedGoTool(true, configured, "go version go9.9.9 custom", "config"), tooling.Go);
        Assert.Equal(new DetectedGoTool(true, Path.Join(temp.Path, "pathbin", "gopls"), "golang.org/x/tools/gopls v0.99.0", "path"), tooling.Gopls);
        Assert.Equal(new DetectedGoTool(true, Path.Join(temp.Path, "goroot", "bin", "gofmt"), "installed", "goroot"), tooling.Gofmt);
        Assert.Equal(new DetectedGoTool(true, Path.Join(temp.Path, "gopath", "bin", "dlv"), "Delve Debugger", "gopath"), tooling.Dlv);
        // Found but the version probe exits non-zero → version null.
        Assert.Equal(new DetectedGoTool(true, Path.Join(home, ".awacode", "tools", "staticcheck", "staticcheck"), null, "awacode-tools"), tooling.Staticcheck);
        Assert.Equal(DetectedGoTool.NotFound, tooling.GolangciLint);

        // Relative configured path is ignored; GOROOT wins next.
        var relative = await GoDetector.DetectGoAsync(new GoExtensionSettings { GoPath = "custom/mygo" }, env, cancellation: CancellationToken.None);
        Assert.Equal("goroot", relative.Source);
        Assert.Equal("go version go1.0.0 goroot", relative.Version);

        // settings.goroot / settings.gopath are searched before the environment ones.
        WriteScript(temp, "settings-root/bin/dlv", "echo 'dlv from settings goroot'");
        var dlv = await GoDetector.DetectDlvAsync(new GoExtensionSettings { Goroot = Path.Join(temp.Path, "settings-root") }, env, cancellation: CancellationToken.None);
        Assert.Equal(Path.Join(temp.Path, "settings-root", "bin", "dlv"), dlv.Path);
        Assert.Equal("goroot", dlv.Source);

        var report = GoDetector.BuildGoDoctorReport(tooling, null);
        Assert.Equal("healthy", report.Health);
        Assert.Empty(report.Recommendations);
        Assert.Equal($"  dlv: Delve Debugger ({Path.Join(temp.Path, "gopath", "bin", "dlv")})", report.SummaryLines[4]);
        Assert.Equal($"  staticcheck: ok ({Path.Join(home, ".awacode", "tools", "staticcheck", "staticcheck")})", report.SummaryLines[5]);
        Assert.Equal("  workspace: 0 module(s), 0 go.work file(s)", report.SummaryLines[7]);
    }

    [Fact]
    public void DoctorReportHealthAndRecommendations()
    {
        var missing = DetectedGoTool.NotFound;
        var found = new DetectedGoTool(true, "/x", null, "path");
        var none = new GoToolingStatus("linux", "x64", missing, missing, missing, missing, missing, missing);
        var report = GoDetector.BuildGoDoctorReport(none, new GoWorkspaceSnapshot
        {
            Roots = ["/ws"],
            Modules = [new ParsedGoMod { ModulePath = "example.com/m", GoVersion = "1.22" }],
            PrimaryModule = new ParsedGoMod { ModulePath = "example.com/m", GoVersion = "1.22" },
        });
        Assert.Equal("missing-go", report.Health);
        Assert.Equal(
            [
                "AwA Go Doctor — status: MISSING-GO (linux/x64)",
                "  go: not found",
                "  gofmt: not found",
                "  gopls: not found",
                "  dlv: not found",
                "  staticcheck: not found",
                "  golangci-lint: not found",
                "  workspace: 1 module(s), 0 go.work file(s), primary=example.com/m (go 1.22)",
                "Recommendations:",
                "  - Install the Go toolchain (https://go.dev/dl/) or set `awacode.go.goPath`.",
                "  - Install `gopls` (`go install golang.org/x/tools/gopls@latest`) for full Go LSP IntelliSense.",
                "  - Install Delve (`go install github.com/go-delve/delve/cmd/dlv@latest`) to enable `awa-delve` debugging.",
                "  - Install `staticcheck` (`go install honnef.co/go/tools/cmd/staticcheck@latest`) or `golangci-lint` for extended linting.",
            ],
            report.SummaryLines);
        AssertJson("""{"roots":["/ws"],"moduleCount":1,"workFileCount":0,"primaryModule":"example.com/m","primaryGoVersion":"1.22"}""", report.ToJson()["workspace"]);

        var degraded = GoDetector.BuildGoDoctorReport(none with { Go = found, GolangciLint = found }, null);
        Assert.Equal("degraded", degraded.Health);
        Assert.Equal(2, degraded.Recommendations.Count);
        Assert.Equal("  go: ok (/x)", degraded.SummaryLines[1]);
    }

    [Fact]
    public async Task StatusBarReflectsDoctorHealth()
    {
        using var temp = new TempDir("awa-go-sb-");
        var platform = new FakeGoPlatform(full: true, temp.Path);
        using var core = await GoExtensionCore.ActivateAsync(platform, EmptyEnvironment(temp.Path), CancellationToken.None);

        var report = await core.Commands.DoctorAsync(CancellationToken.None);
        Assert.Equal("missing-go", report.Health);
        var doctorItem = platform.StatusBarItems.Single(i => i.Id == "doctor");
        Assert.Equal("Go Doctor ⊗", doctorItem.Text);
        Assert.Equal("statusBarItem.errorBackground", doctorItem.BackgroundColor);
        Assert.Equal("awacode.go.doctor", doctorItem.Command);
        Assert.Equal(97, doctorItem.Priority);
        Assert.Equal((NotifyLevel.Error, "Go Doctor: missing-go (go=missing, gopls=missing, dlv=missing)"), platform.Messages[^1]);

        core.StatusBar.UpdateFromDoctor(GoDetector.BuildGoDoctorReport(report.Tooling with { Go = new DetectedGoTool(true, "/go", "v", "path") }, null));
        Assert.Equal("Go Doctor ⚠ 3", doctorItem.Text);
        Assert.Equal("statusBarItem.warningBackground", doctorItem.BackgroundColor);
        Assert.Equal("degraded", core.StatusBar.GetSnapshot().Health);
    }
}
