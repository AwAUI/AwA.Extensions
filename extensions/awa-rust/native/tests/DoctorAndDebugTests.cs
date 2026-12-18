using System.Text.Json.Nodes;
using AwaRust;

namespace AwaRust.Tests;

// Port of test 4 of test/awa-rust.test.mjs (read-only Rust Doctor & awa-lldb DebugConfigurationProvider) plus detector
// and report edge cases.
public sealed class DoctorAndDebugTests
{
    [Fact]
    public async Task DoctorReportsEveryToolOnTheRealMachine()
    {
        var host = new FakeRustHost(strictMinimal: false);
        var statusBar = new RustStatusBarManager(host);
        var commands = new RustCommands(host, statusBar, CargoWorkspaceSnapshot.Empty);

        var (report, _) = await commands.RunDoctorAsync(CancellationToken.None);
        Assert.Contains(report.Health, new[] { "healthy", "degraded", "missing-rustc" });
        foreach (string label in new[] { "rustc:", "cargo:", "rust-analyzer:", "rustfmt:", "cargo-clippy:", "debugger (lldb/codelldb):" })
            Assert.Contains(report.SummaryLines, l => l.Contains(label, StringComparison.Ordinal));
        Assert.StartsWith($"AwA Rust Doctor — status: {report.Health.ToUpperInvariant()} ({RustDetector.NodePlatform}/{RustDetector.NodeArch})", report.SummaryLines[0]);

        var json = (JsonObject)(await commands.ExecuteAsync("awacode.rust.doctor", [], CancellationToken.None))!;
        Assert.Equal(["health", "tooling", "workspace", "recommendations", "summaryLines"], json.Select(p => p.Key));
        Assert.Equal(["platform", "arch", "rustc", "cargo", "rustAnalyzer", "rustfmt", "clippy", "debugger"], json["tooling"]!.AsObject().Select(p => p.Key));
        Assert.Equal(["available", "path", "version", "source", "debuggerKind"], json["tooling"]!["debugger"]!.AsObject().Select(p => p.Key));
        Assert.Contains(host.Notifications, n => n.Message.StartsWith($"Rust Doctor: {report.Health} (rustc=", StringComparison.Ordinal));
        Assert.Contains(host.Logs, l => l.Contains("rust-analyzer:", StringComparison.Ordinal));
        Assert.NotEqual("Rust Doctor", statusBar.GetSnapshot().DoctorText);
    }

    private static RustToolingStatus Tooling(bool rustc = true, bool cargo = true, bool ra = true, bool fmt = true, bool clippy = true, bool dbg = true)
    {
        static DetectedRustTool T(bool ok, string name) => ok ? new(true, $"/bin/{name}", $"{name} 1.0", "path") : DetectedRustTool.NotFound;
        return new RustToolingStatus("darwin", "arm64", T(rustc, "rustc"), T(cargo, "cargo"), T(ra, "rust-analyzer"), T(fmt, "rustfmt"), T(clippy, "cargo-clippy"),
            dbg ? new DetectedRustDebugger(true, "/usr/bin/lldb", null, "path", "lldb") : new DetectedRustDebugger(false, null, null, "not-found", null));
    }

    [Fact]
    public void DoctorHealthRecommendationsAndSummaryLines()
    {
        var healthy = RustDetector.BuildRustDoctorReport(Tooling(), null);
        Assert.Equal("healthy", healthy.Health);
        Assert.Empty(healthy.Recommendations);
        Assert.Equal(
        [
            "AwA Rust Doctor — status: HEALTHY (darwin/arm64)",
            "  rustc: rustc 1.0 (/bin/rustc)",
            "  cargo: cargo 1.0 (/bin/cargo)",
            "  rust-analyzer: rust-analyzer 1.0 (/bin/rust-analyzer)",
            "  rustfmt: rustfmt 1.0 (/bin/rustfmt)",
            "  cargo-clippy: cargo-clippy 1.0 (/bin/cargo-clippy)",
            "  debugger (lldb/codelldb): lldb ok (/usr/bin/lldb)",
            "  workspace: 0 Cargo.toml manifest(s)",
        ], healthy.SummaryLines);

        var degraded = RustDetector.BuildRustDoctorReport(Tooling(ra: false, dbg: false), null);
        Assert.Equal("degraded", degraded.Health);
        Assert.Equal(2, degraded.Recommendations.Count);
        Assert.Equal("Recommendations:", degraded.SummaryLines[8]);
        Assert.Equal("  debugger (lldb/codelldb): not found", degraded.SummaryLines[6]);

        var missing = RustDetector.BuildRustDoctorReport(Tooling(cargo: false, fmt: false, clippy: false), null);
        Assert.Equal("missing-rustc", missing.Health);
        Assert.StartsWith("Install the Rust toolchain via rustup", missing.Recommendations[0]);
        Assert.Equal(3, missing.Recommendations.Count);

        var snap = new CargoWorkspaceSnapshot
        {
            Roots = ["/ws"],
            Manifests = [CargoTomlParser.ParseCargoToml("[workspace]\nmembers = [\"a\"]\n[workspace.package]\nedition = \"2024\"", "/ws/Cargo.toml")],
        };
        var withWs = RustDetector.BuildRustDoctorReport(Tooling(), new CargoWorkspaceSnapshot
        {
            Roots = snap.Roots,
            Manifests = snap.Manifests,
            WorkspaceManifest = snap.Manifests[0],
            PrimaryCrate = snap.Manifests[0],
        });
        Assert.Equal("  workspace: 1 Cargo.toml manifest(s) (edition 2024)", withWs.SummaryLines[^1]);
        Assert.True(withWs.Workspace.HasWorkspace);
        Assert.Equal(1, withWs.Workspace.MemberCount);
        Assert.Null(withWs.Workspace.PrimaryCrate);
        Assert.Equal("2024", withWs.Workspace.Edition);
    }

    [Fact]
    public async Task DetectorFollowsConfigPathCargoHomeAndAwacodeToolsOrder()
    {
        using var temp = new TempDir("awa-rust-detect-");
        string configured = temp.Write("custom/my-cargo", "");
        string cargoHomeTool = temp.Write("cargohome/bin/rust-analyzer", "");
        string homeCargoTool = temp.Write("home/.cargo/bin/rustfmt", "");
        string awaTool = temp.Write("home/.awacode/tools/codelldb/codelldb", "");
        string pathTool = temp.Write("pathdir/cargo", "");
        var env = new RustDetectorEnvironment(
            string.Join(Path.PathSeparator, ".", "relative/dir", Path.Join(temp.Path, "pathdir")),
            Path.Join(temp.Path, "cargohome"),
            Path.Join(temp.Path, "home"));
        var ct = CancellationToken.None;

        var fromConfig = await RustDetector.DetectRustToolAsync("cargo", ["--version"], configured, env, ct, probeVersion: false);
        Assert.Equal((true, configured, "config"), (fromConfig.Available, fromConfig.Path, fromConfig.Source));

        // Relative configured paths are never resolved against the working directory: PATH wins.
        var relative = await RustDetector.DetectRustToolAsync("cargo", ["--version"], "custom/my-cargo", env, ct, probeVersion: false);
        Assert.Equal((pathTool, "path"), (relative.Path, relative.Source));

        var fromCargoHome = await RustDetector.DetectRustToolAsync("rust-analyzer", ["--version"], "", env, ct, probeVersion: false);
        Assert.Equal((cargoHomeTool, "cargo-home"), (fromCargoHome.Path, fromCargoHome.Source));

        var fromHomeCargo = await RustDetector.DetectRustToolAsync("rustfmt", ["--version"], null, env, ct, probeVersion: false);
        Assert.Equal((homeCargoTool, "cargo-home"), (fromHomeCargo.Path, fromHomeCargo.Source));

        var fromAwa = await RustDetector.DetectRustToolAsync("codelldb", ["--version"], null, env, ct, probeVersion: false);
        Assert.Equal((awaTool, "awacode-tools"), (fromAwa.Path, fromAwa.Source));

        var missing = await RustDetector.DetectRustToolAsync("rustc", ["--version"], null, env, ct);
        Assert.Equal(DetectedRustTool.NotFound, missing);

        // Not executable / empty file: the version probe fails gracefully (null version, still available).
        var probed = await RustDetector.DetectRustToolAsync("cargo", ["--version"], configured, env, ct);
        Assert.True(probed.Available);
        Assert.Null(probed.Version);

        var tooling = await RustDetector.DetectRustToolingAsync(new RustExtensionSettings(), env, ct);
        Assert.Equal("codelldb", tooling.Debugger.DebuggerKind);
        Assert.False(tooling.Rustc.Available);
    }

    [Fact]
    public async Task DebugProviderProvidesAndResolvesAwaLldbConfigurations()
    {
        var provider = new RustDebugConfigurationProvider(() => CargoWorkspaceSnapshot.Empty);
        var initial = await provider.ProvideDebugConfigurationsAsync(null, CancellationToken.None);
        Assert.Equal(2, initial.Count);
        Assert.Equal("awa-lldb", initial[0]["type"]!.GetValue<string>());
        Assert.Equal("Rust: Debug ${workspaceFolderBasename} (LLDB)", initial[0]["name"]!.GetValue<string>());
        Assert.Equal("Rust: Debug Unit Tests in ${workspaceFolderBasename} (LLDB)", initial[1]["name"]!.GetValue<string>());

        var resolved = await provider.ResolveDebugConfigurationAsync(null,
            new JsonObject { ["type"] = "awa-lldb", ["name"] = "Debug", ["request"] = "launch" }, CancellationToken.None);
        Assert.NotNull(resolved);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""["rust"]"""), resolved!["sourceLanguages"]));
        Assert.NotNull(resolved["cargo"]);
        Assert.Equal("""
            {"type":"awa-lldb","name":"Debug","request":"launch","sourceLanguages":["rust"],"cargo":{"args":["build","--bin=${workspaceFolderBasename}","--package=${workspaceFolderBasename}"],"filter":{"name":"${workspaceFolderBasename}","kind":"bin"}},"cwd":"${workspaceFolder}"}
            """, resolved.ToJsonString());

        // F5 without launch.json: an empty configuration gets every default.
        var empty = RustDebugConfigurationProvider.Resolve(new JsonObject(), CargoWorkspaceSnapshot.Empty);
        Assert.Equal(["type", "name", "request", "sourceLanguages", "cargo", "cwd"], empty.Select(p => p.Key));
        Assert.Equal("Rust: Debug Binary (LLDB)", empty["name"]!.GetValue<string>());

        // Attach and program-based launches keep their shape.
        var attach = RustDebugConfigurationProvider.Resolve(new JsonObject { ["request"] = "attach", ["pid"] = 42 }, CargoWorkspaceSnapshot.Empty);
        Assert.Null(attach["cargo"]);
        Assert.Null(attach["cwd"]);
        var program = RustDebugConfigurationProvider.Resolve(new JsonObject { ["program"] = "/x/app", ["cwd"] = "/x", ["sourceLanguages"] = new JsonArray("rust", "c") }, null);
        Assert.Null(program["cargo"]);
        Assert.Equal("/x", program["cwd"]!.GetValue<string>());
        Assert.Equal(2, program["sourceLanguages"]!.AsArray().Count);
    }

    [Fact]
    public void LaunchConfigurationsUseThePrimaryCrateBinOrDefaultRun()
    {
        var withBin = CargoTomlParser.ParseCargoToml("[package]\nname = \"pkg\"\ndefault-run = \"dr\"\n[[bin]]\nname = \"tool\"", "/w/Cargo.toml");
        var snap = new CargoWorkspaceSnapshot { Roots = ["/w"], Manifests = [withBin], PrimaryCrate = withBin };
        var configs = RustDebugConfigurationProvider.BuildRustLaunchConfigurations(snap);
        Assert.Equal("""
            {"name":"Rust: Debug tool (LLDB)","type":"awa-lldb","request":"launch","cargo":{"args":["build","--bin=tool","--package=pkg"],"filter":{"name":"tool","kind":"bin"}},"args":[],"cwd":"${workspaceFolder}","sourceLanguages":["rust"]}
            """, configs[0].ToJsonString());
        Assert.Equal("""
            {"name":"Rust: Debug Unit Tests in pkg (LLDB)","type":"awa-lldb","request":"launch","cargo":{"args":["test","--no-run","--lib","--package=pkg"],"filter":{"name":"pkg","kind":"lib"}},"args":[],"cwd":"${workspaceFolder}","sourceLanguages":["rust"]}
            """, configs[1].ToJsonString());

        var defaultRun = CargoTomlParser.ParseCargoToml("[package]\nname = \"pkg\"\ndefault-run = \"dr\"", "/w/Cargo.toml");
        var drConfigs = RustDebugConfigurationProvider.BuildRustLaunchConfigurations(
            new CargoWorkspaceSnapshot { Roots = ["/w"], Manifests = [defaultRun], PrimaryCrate = defaultRun });
        Assert.Equal("Rust: Debug dr (LLDB)", drConfigs[0]["name"]!.GetValue<string>());

        var resolved = RustDebugConfigurationProvider.Resolve(new JsonObject(), snap);
        Assert.Equal("--bin=pkg", resolved["cargo"]!["args"]![1]!.GetValue<string>());
    }

    [Fact]
    public async Task ProcessRunnerFeedsStdinAndKillsOnTimeout()
    {
        var echoed = await ProcessRunner.RunAsync("/bin/cat", [], null, TimeSpan.FromSeconds(10), "héllo\nwörld");
        Assert.True(echoed.Ok);
        Assert.Equal("héllo\nwörld", echoed.Stdout);

        var started = DateTime.UtcNow;
        var slow = await ProcessRunner.RunAsync("/bin/sleep", ["30"], null, TimeSpan.FromMilliseconds(300));
        Assert.True(slow.TimedOut);
        Assert.False(slow.Ok);
        Assert.Null(slow.ExitCode);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessRunner.RunAsync("/bin/sleep", ["30"], null, TimeSpan.FromSeconds(30), cancellation: cts.Token));

        var missing = await ProcessRunner.RunAsync("/definitely/not/here", [], null, TimeSpan.FromSeconds(5));
        Assert.False(missing.Started);
        Assert.NotNull(missing.Error);

        // stdin is never inherited: a child reading stdin sees EOF immediately.
        var noInput = await ProcessRunner.RunAsync("/bin/cat", [], null, TimeSpan.FromSeconds(10));
        Assert.True(noInput.Ok);
        Assert.Equal("", noInput.Stdout);
    }
}
