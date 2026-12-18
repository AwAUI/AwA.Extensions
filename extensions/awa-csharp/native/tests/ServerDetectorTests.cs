using AwaCSharp;

namespace AwaCSharp.Tests;

public class ServerDetectorTests
{
    [Fact]
    public void ParseNetCoreDbgVersion_Variants()
    {
        Assert.Equal("3.2.0-1 (9744e1f, Release)", ServerDetector.ParseNetCoreDbgVersion("NET Core debugger 3.2.0-1 (9744e1f, Release)\n\nCopyright Samsung"));
        Assert.Equal("3.1.2-1054", ServerDetector.ParseNetCoreDbgVersion("\r\n  netcoredbg 3.1.2-1054 built\r\n"));
        Assert.Equal("unknown build", ServerDetector.ParseNetCoreDbgVersion("unknown build\n1.2.3"));
        Assert.Null(ServerDetector.ParseNetCoreDbgVersion(" \n \r\n"));
    }

    [Fact]
    public void ParseDotnetListOutputs()
    {
        var sdks = ServerDetector.ParseDotnetListSdks("10.0.100 [/usr/local/share/dotnet/sdk]\r\n11.0.100-preview.1 [/usr/local/share/dotnet/sdk]\ngarbage\n");
        Assert.Equal([new DotnetSdkInfo("10.0.100", "/usr/local/share/dotnet/sdk"), new DotnetSdkInfo("11.0.100-preview.1", "/usr/local/share/dotnet/sdk")], sdks);

        var runtimes = ServerDetector.ParseDotnetListRuntimes("Microsoft.AspNetCore.App 10.0.0 [/d/shared/Microsoft.AspNetCore.App]\nMicrosoft.NETCore.App 11.0.0 [C:\\Program Files\\dotnet\\shared]\n10.0.0 [x]");
        Assert.Equal(2, runtimes.Count);
        Assert.Equal(new DotnetRuntimeInfo("Microsoft.NETCore.App", "11.0.0", "C:\\Program Files\\dotnet\\shared"), runtimes[1]);
    }

    [Fact]
    public void CompareSemverLike_Ordering()
    {
        Assert.True(ServerDetector.CompareSemverLike("10.0.100", "9.0.300") > 0);
        Assert.True(ServerDetector.CompareSemverLike("2.70.1", "2.8.0") > 0);
        Assert.Equal(0, ServerDetector.CompareSemverLike("1.0", "1.0.0"));
        Assert.True(ServerDetector.CompareSemverLike("11.0.100-preview.1", "11.0.100") > 0); // "preview" vs 0 → localeCompare("preview", "0")
        Assert.True(ServerDetector.CompareSemverLike("1.0.0-alpha", "1.0.0-beta") < 0);
    }

    private static CSharpToolingStatus Tooling(bool dotnet = true, int sdkCount = 1, string backend = "roslyn", bool netcoredbg = true, string? dbgVersion = "3.1.2") => new()
    {
        Platform = "darwin",
        Arch = "arm64",
        Dotnet = new DotnetToolInfo
        {
            Available = dotnet,
            Path = dotnet ? "/usr/local/share/dotnet/dotnet" : null,
            Source = dotnet ? "path" : "not-found",
            Sdks = Enumerable.Range(0, sdkCount).Select(i => new DotnetSdkInfo($"1{i}.0.100", "/sdk")).ToList(),
            Runtimes = [new DotnetRuntimeInfo("Microsoft.NETCore.App", "11.0.0", "/rt")],
            LatestSdk = sdkCount > 0 ? "10.0.100" : null,
        },
        Roslyn = new DetectedToolInfo { Available = backend == "roslyn", Path = backend == "roslyn" ? "/tools/Microsoft.CodeAnalysis.LanguageServer" : null, Source = backend == "roslyn" ? "dotnet-tools" : "not-found", Args = ["--stdio"] },
        CsharpLs = new DetectedToolInfo { Available = false, Source = "not-found", Args = [] },
        Netcoredbg = new DetectedToolInfo { Available = netcoredbg, Path = netcoredbg ? "/home/u/.awacode/tools/netcoredbg/netcoredbg" : null, Source = netcoredbg ? "awacode-tools" : "not-found", Version = netcoredbg ? dbgVersion : null },
        SelectedBackend = backend,
        ConfiguredBackend = "auto",
    };

    [Fact]
    public void BuildDoctorReport_HealthySummaryLines()
    {
        var snapshot = new WorkspaceModelSnapshot
        {
            WorkspaceRoots = ["/ws"],
            Solutions = [new ParsedSolution { FilePath = "/ws/App.slnx", Name = "App" }],
            ActiveSolution = new ParsedSolution { FilePath = "/ws/App.slnx", Name = "App" },
            Projects = [new ParsedProject { Name = "App" }, new ParsedProject { Name = "App.Tests", IsTestProject = true }],
            DirectoryPackagesProps = [new DirectoryPackagesPropsInfo { FilePath = "/ws/Directory.Packages.props", ManagePackageVersionsCentrally = true }],
            GlobalJson = new GlobalJsonInfo { FilePath = "/ws/global.json", SdkVersion = "11.0.100" },
            SelectedConfiguration = "Release",
            SelectedTargetFramework = "net11.0",
        };
        var report = ServerDetector.BuildDoctorReport(Tooling(), snapshot);

        Assert.Equal("healthy", report.Health);
        Assert.Empty(report.Recommendations);
        Assert.Equal(
        [
            "AwA C# Doctor — Status: HEALTHY (darwin/arm64)",
            "  .NET CLI     : /usr/local/share/dotnet/dotnet (Latest SDK: 10.0.100, 1 SDKs, 1 runtimes)",
            "  Roslyn LS    : /tools/Microsoft.CodeAnalysis.LanguageServer [dotnet-tools]",
            "  csharp-ls    : not detected",
            "  Active LSP   : roslyn (configured: auto)",
            "  netcoredbg   : /home/u/.awacode/tools/netcoredbg/netcoredbg (v3.1.2) [awacode-tools]",
            "  Workspace    : /ws/App.slnx (2 projects, 1 test projects, CPM: on)",
        ], report.SummaryLines);
        Assert.Equal(["/ws"], report.Workspace.Roots);
        Assert.Equal(1, report.Workspace.SolutionCount);
        Assert.Equal("/ws/App.slnx", report.Workspace.ActiveSolution);
        Assert.Equal(2, report.Workspace.ProjectCount);
        Assert.Equal(1, report.Workspace.TestProjectCount);
        Assert.Equal("11.0.100", report.Workspace.GlobalJsonSdk);
        Assert.True(report.Workspace.CpmEnabled);
        Assert.Equal("Release", report.Workspace.Configuration);
        Assert.Equal("net11.0", report.Workspace.TargetFramework);
    }

    [Fact]
    public void BuildDoctorReport_DegradedAndMissingSdk()
    {
        var degraded = ServerDetector.BuildDoctorReport(Tooling(backend: "none", netcoredbg: false), new WorkspaceModelSnapshot { WorkspaceRoots = ["/empty"] });
        Assert.Equal("degraded", degraded.Health);
        Assert.Equal(
        [
            "Install csharp-ls (`dotnet tool install -g csharp-ls`) or configure Microsoft.CodeAnalysis.LanguageServer in awacode.csharp.server.path.",
            "Optional: install netcoredbg and set awacode.csharp.netcoredbgPath to enable CoreCLR debugging.",
            "No .slnx, .sln, or .csproj files detected in workspace. Run \"New .NET Project...\" to scaffold one.",
        ], degraded.Recommendations);
        Assert.Contains("  netcoredbg   : not detected (optional)", degraded.SummaryLines);
        Assert.Contains("  Workspace    : none (0 projects, 0 test projects, CPM: off)", degraded.SummaryLines);
        Assert.Equal("  Recommendations:", degraded.SummaryLines[7]);
        Assert.Equal("    - Optional: install netcoredbg and set awacode.csharp.netcoredbgPath to enable CoreCLR debugging.", degraded.SummaryLines[9]);

        var noSdks = ServerDetector.BuildDoctorReport(Tooling(sdkCount: 0, dbgVersion: null), null);
        Assert.Equal("missing-sdk", noSdks.Health);
        Assert.Equal(["dotnet host found, but no .NET SDKs were reported by `dotnet --list-sdks`."], noSdks.Recommendations);
        Assert.Contains("  .NET CLI     : /usr/local/share/dotnet/dotnet (Latest SDK: unknown, 0 SDKs, 1 runtimes)", noSdks.SummaryLines);
        Assert.Contains("  netcoredbg   : /home/u/.awacode/tools/netcoredbg/netcoredbg [awacode-tools]", noSdks.SummaryLines);
        Assert.Empty(noSdks.Workspace.Roots);
        Assert.Equal("Debug", noSdks.Workspace.Configuration);

        var noDotnet = ServerDetector.BuildDoctorReport(Tooling(dotnet: false, sdkCount: 0), null);
        Assert.Equal("missing-sdk", noDotnet.Health);
        Assert.StartsWith("AwA C# Doctor — Status: MISSING-SDK", noDotnet.SummaryLines[0]);
        Assert.Equal("  .NET CLI     : NOT FOUND", noDotnet.SummaryLines[1]);
        Assert.Equal("Install .NET SDK (8/10/11) and configure awacode.csharp.dotnetPath if outside PATH.", noDotnet.Recommendations[0]);
    }

    /// <summary>TS test 4: real detection on this machine; machine-dependent checks are guarded.</summary>
    [Fact]
    public void DetectCSharpTooling_RealMachine_Guarded()
    {
        var tooling = ServerDetector.DetectCSharpTooling(new ExtensionSettings());
        var report = ServerDetector.BuildDoctorReport(tooling, null);

        Assert.NotEmpty(report.SummaryLines);
        Assert.Contains(report.Health, new[] { "healthy", "degraded", "missing-sdk" });
        Assert.Equal(ServerDetector.NodePlatform, tooling.Platform);
        Assert.Equal("auto", tooling.ConfiguredBackend);
        Assert.Equal(["--stdio"], tooling.Roslyn.Args);
        Assert.NotNull(tooling.CsharpLs.Args);
        if (tooling.Dotnet.Available)
        {
            Assert.NotNull(tooling.Dotnet.Path);
            Assert.NotEmpty(tooling.Dotnet.Sdks);
            Assert.NotNull(tooling.Dotnet.LatestSdk);
        }
        if (tooling.Netcoredbg.Available)
        {
            Assert.False(string.IsNullOrEmpty(tooling.Netcoredbg.Version), "netcoredbg --version should be parsed");
            Assert.Contains(report.SummaryLines, l => l.Contains("netcoredbg", StringComparison.Ordinal) && l.Contains(tooling.Netcoredbg.Version!, StringComparison.Ordinal));
        }
        if (tooling.Dotnet.Available && tooling.CsharpLs.Available && tooling.Roslyn.Available && tooling.Netcoredbg.Available)
            Assert.Equal("healthy", report.Health);
    }

    [Fact]
    public void DetectCSharpTooling_ConfiguredPaths()
    {
        using var temp = new SolutionTempDir("awa-tools-");
        string fakeServer = temp.Write("custom-server", "");
        string fakeLanguageServer = temp.Write(Path.Combine("roslyn", "Microsoft.CodeAnalysis.LanguageServer"), "");

        var custom = ServerDetector.DetectCSharpTooling(new ExtensionSettings { ServerBackend = "custom", ServerPath = fakeServer });
        Assert.Equal("custom", custom.SelectedBackend);
        Assert.Equal("custom", custom.ConfiguredBackend);

        var missingCustom = ServerDetector.DetectCSharpTooling(new ExtensionSettings { ServerBackend = "custom", ServerPath = Path.Combine(temp.PathName, "nope") });
        Assert.Equal("none", missingCustom.SelectedBackend);

        var roslyn = ServerDetector.DetectCSharpTooling(new ExtensionSettings { ServerBackend = "roslyn", ServerPath = "  " + fakeLanguageServer + " " });
        Assert.True(roslyn.Roslyn.Available);
        Assert.Equal("config", roslyn.Roslyn.Source);
        Assert.Equal(fakeLanguageServer, roslyn.Roslyn.Path);
        Assert.Equal("roslyn", roslyn.SelectedBackend);
    }
}
