using System.Text.Json.Nodes;

namespace AwaTypeScript.Tests;

/// <summary>Read-only TypeScript Doctor on the real toolchain (former Node test 4) and report parity.</summary>
public sealed class DoctorTests
{
    [Fact]
    public async Task RealToolingIsDetectedReadOnly()
    {
        var tooling = await TsToolingDetector.DetectTypeScriptToolingAsync(new TypeScriptExtensionSettings(), [], CancellationToken.None);
        Assert.True(tooling.Node.Available, "Expected real node runtime to be detected");
        Assert.StartsWith("v", tooling.Node.Version, StringComparison.Ordinal);
        Assert.Equal("path", tooling.Node.Source);
        Assert.True(Path.IsPathFullyQualified(tooling.Node.Path!));
        Assert.True(tooling.Npm.Available, "Expected real npm to be detected");
        Assert.Matches(@"^\d+\.\d+", tooling.Npm.Version);

        var report = TsToolingDetector.BuildTypeScriptDoctorReport(tooling, null);
        Assert.Contains(report.Health, new[] { "healthy", "degraded" });
        Assert.Contains(report.SummaryLines, static l => l.Contains("node:", StringComparison.Ordinal));
        Assert.Contains(report.SummaryLines, static l => l.Contains("typescript-language-server:", StringComparison.Ordinal));
        Assert.Equal($"AwA TypeScript Doctor — status: {report.Health.ToUpperInvariant()} ({TsToolingDetector.NodePlatform}/{TsToolingDetector.NodeArch})", report.SummaryLines[0]);
    }

    [Fact]
    public async Task WorkspaceAndConfiguredToolsWinOverPath()
    {
        using var dir = new TempDir("awa-ts-tools-");
        string tsc = dir.Write("node_modules/.bin/tsc", "#!/bin/sh\necho 'Version 9.9.9'\n");
        string ls = dir.Write("bin/tsls", "#!/bin/sh\necho '4.4.4'\nexit 0\n");
        string sdkTsc = dir.Write("sdk/bin/tsc", "#!/bin/sh\necho 'Version 7.7.7'\n");
        Directory.CreateDirectory(Path.Join(dir.Path, "sdk", "lib"));
        if (!OperatingSystem.IsWindows())
        {
            foreach (var f in new[] { tsc, ls, sdkTsc })
                File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var local = await TsToolingDetector.DetectTypeScriptToolingAsync(
            new TypeScriptExtensionSettings { ServerPath = "bin/tsls" }, [dir.Path], CancellationToken.None);
        Assert.Equal(new DetectedTsTool(true, tsc, "Version 9.9.9", "workspace-node-modules"), local.Tsc);
        Assert.Equal(new DetectedTsTool(true, ls, "4.4.4", "config"), local.LanguageServer);

        var tsdk = await TsToolingDetector.DetectTypeScriptToolingAsync(
            new TypeScriptExtensionSettings { Tsdk = Path.Join(dir.Path, "sdk", "lib") }, [dir.Path], CancellationToken.None);
        Assert.Equal(new DetectedTsTool(true, sdkTsc, "Version 7.7.7", "config"), tsdk.Tsc);
    }

    [Fact]
    public void WindowsTsdkResolvesTscJsAndInvokesViaNode()
    {
        using var dir = new TempDir("awa-ts-win-tsdk-");
        string unixBin = dir.Write("sdk/bin/tsc", "#!/usr/bin/env node\n");
        string tscJs = dir.Write("sdk/lib/tsc.js", "console.log('Version 5.9.0');\n");
        string tsdkDir = Path.Join(dir.Path, "sdk", "lib");

        // On Windows, never resolve extensionless ../bin/tsc; prefer tsc.js and run it via node.
        Assert.Equal(tscJs, TsToolingDetector.ResolveTsdkTscPath(tsdkDir, isWindows: true));
        Assert.Equal(unixBin, TsToolingDetector.ResolveTsdkTscPath(tsdkDir, isWindows: false));

        // When only extensionless ../bin/tsc exists, Windows must return null rather than an unexecutable POSIX script.
        File.Delete(tscJs);
        Assert.Null(TsToolingDetector.ResolveTsdkTscPath(tsdkDir, isWindows: true));

        var (exe, runArgs) = TsToolingDetector.BuildToolInvocation(tscJs, ["--noEmit"], "/usr/bin/node");
        Assert.Equal("/usr/bin/node", exe);
        Assert.Equal([tscJs, "--noEmit"], runArgs);
    }

    private static DetectedTsTool Tool(JsonNode? n) => new(
        n!["available"]!.GetValue<bool>(),
        n["path"]?.GetValue<string>(),
        n["version"]?.GetValue<string>(),
        n["source"]!.GetValue<string>());

    [Fact]
    public void DoctorReportMatchesNode()
    {
        var pkgA = PackageWorkspace.ParsePackageJsonContent("""{"name":"a","scripts":{"x":"1","y":"2"}}""", "/nonexistent-ws/package.json", "/nonexistent-ws");
        var pkgB = PackageWorkspace.ParsePackageJsonContent("""{"name":"b","scripts":{"z":"3"}}""", "/nonexistent-ws/b/package.json", "/nonexistent-ws");
        var snapPnpm = new TsWorkspaceSnapshot
        {
            Roots = ["/nonexistent-ws"],
            Packages = [pkgA, pkgB],
            Tsconfigs = [new ParsedTsConfig { FilePath = "/nonexistent-ws/tsconfig.json", DirPath = "/nonexistent-ws" }],
            PackageManager = new LockfileDetection("pnpm", "lockfile", "/nonexistent-ws/pnpm-lock.yaml"),
            TypescriptVersion = "5.8.2",
            TypescriptSource = "package-json",
        };
        var snapNoTs = new TsWorkspaceSnapshot
        {
            Roots = snapPnpm.Roots,
            Packages = snapPnpm.Packages,
            Tsconfigs = [],
            PackageManager = new LockfileDetection("npm", "default", null),
            TypescriptVersion = null,
            TypescriptSource = "package-json",
        };
        var snaps = new Dictionary<string, TsWorkspaceSnapshot?> { ["full-pnpm"] = snapPnpm, ["nols-nots"] = snapNoTs, ["nonode-null"] = null };

        foreach (var c in Parity.Array("doctor"))
        {
            var expected = c!["report"]!;
            var t = expected["tooling"]!;
            var tooling = new TypeScriptToolingStatus(
                Parity.Str(t["platform"]), Parity.Str(t["arch"]),
                Tool(t["node"]), Tool(t["npm"]), Tool(t["pnpm"]), Tool(t["yarn"]), Tool(t["bun"]), Tool(t["tsc"]), Tool(t["languageServer"]));
            var report = TsToolingDetector.BuildTypeScriptDoctorReport(tooling, snaps[Parity.Str(c["name"])]);
            Parity.AssertJson(expected, report.ToJson(), Parity.Str(c["name"]));
        }
    }

    [Fact]
    public void StatusBarFollowsDoctorHealth()
    {
        using var host = new FakeHost(full: true);
        var bar = new TypeScriptStatusBarManager(host);
        Assert.Equal("TS · npm", bar.GetSnapshot().RuntimeText);
        Assert.Equal("TS Doctor", host.StatusItems[1].Text);

        var tool = new DetectedTsTool(true, "/x", "1", "path");
        var missing = DetectedTsTool.NotFound;
        var degraded = TsToolingDetector.BuildTypeScriptDoctorReport(
            new TypeScriptToolingStatus("darwin", "arm64", tool, tool, missing, missing, missing, new DetectedTsTool(true, "/tsc", "Version 5.1.0", "path"), missing), null);
        bar.UpdateFromDoctor(degraded);
        var snap = bar.GetSnapshot();
        Assert.Equal("TS Doctor ⚠ 1", snap.DoctorText);
        Assert.Equal("degraded", snap.DoctorHealth);
        Assert.Equal("TS Version 5.1.0 (npm)", snap.RuntimeText);
        Assert.Equal("statusBarItem.warningBackground", host.StatusItems[1].BackgroundColor);

        var broken = TsToolingDetector.BuildTypeScriptDoctorReport(
            new TypeScriptToolingStatus("linux", "x64", missing, missing, missing, missing, missing, missing, missing), null);
        bar.UpdateFromDoctor(broken);
        Assert.Equal("TS Doctor ⊗", bar.GetSnapshot().DoctorText);
        Assert.Equal("statusBarItem.errorBackground", host.StatusItems[1].BackgroundColor);

        var healthy = TsToolingDetector.BuildTypeScriptDoctorReport(
            new TypeScriptToolingStatus("linux", "x64", tool, tool, tool, tool, tool, tool, tool), null);
        bar.UpdateFromDoctor(healthy);
        Assert.Equal("TS Doctor ✓", bar.GetSnapshot().DoctorText);
        Assert.Null(host.StatusItems[1].BackgroundColor);
    }
}
