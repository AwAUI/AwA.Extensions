using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace AwaGo;

// Port of go/goDetector.ts: read-only Go toolchain & companion tools detector (go, gopls, dlv, staticcheck,
// golangci-lint, gofmt). Never modifies user environments, GOPATH, or installed binaries.

/// <summary>One detected tool. <see cref="Source"/>: <c>config</c> | <c>path</c> | <c>gopath</c> | <c>goroot</c> | <c>awacode-tools</c> | <c>not-found</c>.</summary>
public sealed record DetectedGoTool(bool Available, string? Path, string? Version, string Source)
{
    public static DetectedGoTool NotFound { get; } = new(false, null, null, "not-found");

    public JsonObject ToJson() => new() { ["available"] = Available, ["path"] = Path, ["version"] = Version, ["source"] = Source };
}

public sealed record GoToolingStatus(
    string Platform,
    string Arch,
    DetectedGoTool Go,
    DetectedGoTool Gofmt,
    DetectedGoTool Gopls,
    DetectedGoTool Dlv,
    DetectedGoTool Staticcheck,
    DetectedGoTool GolangciLint)
{
    public JsonObject ToJson() => new()
    {
        ["platform"] = Platform,
        ["arch"] = Arch,
        ["go"] = Go.ToJson(),
        ["gofmt"] = Gofmt.ToJson(),
        ["gopls"] = Gopls.ToJson(),
        ["dlv"] = Dlv.ToJson(),
        ["staticcheck"] = Staticcheck.ToJson(),
        ["golangciLint"] = GolangciLint.ToJson(),
    };
}

public sealed record GoDoctorWorkspace(IReadOnlyList<string> Roots, int ModuleCount, int WorkFileCount, string? PrimaryModule, string? PrimaryGoVersion)
{
    public JsonObject ToJson() => new()
    {
        ["roots"] = Js.StringArray(Roots),
        ["moduleCount"] = ModuleCount,
        ["workFileCount"] = WorkFileCount,
        ["primaryModule"] = PrimaryModule,
        ["primaryGoVersion"] = PrimaryGoVersion,
    };
}

/// <summary><see cref="Health"/>: <c>healthy</c> | <c>degraded</c> | <c>missing-go</c>.</summary>
public sealed record GoDoctorReport(
    string Health,
    GoToolingStatus Tooling,
    GoDoctorWorkspace Workspace,
    IReadOnlyList<string> Recommendations,
    IReadOnlyList<string> SummaryLines)
{
    public JsonObject ToJson() => new()
    {
        ["health"] = Health,
        ["tooling"] = Tooling.ToJson(),
        ["workspace"] = Workspace.ToJson(),
        ["recommendations"] = Js.StringArray(Recommendations),
        ["summaryLines"] = Js.StringArray(SummaryLines),
    };
}

/// <summary>Process environment the detector reads (injectable so tests can use a hermetic layout).</summary>
public sealed record GoToolEnvironment
{
    public string? PathVariable { get; init; }
    public string? Goroot { get; init; }
    public string? Gobin { get; init; }
    public string? Gopath { get; init; }
    public string Home { get; init; } = "";
    public bool IsWindows { get; init; }
    /// <summary>Extra well-known GOROOT bin dirs searched on non-Windows hosts.</summary>
    public IReadOnlyList<string> WellKnownBinDirs { get; init; } = ["/usr/local/go/bin", "/opt/homebrew/bin"];

    public static GoToolEnvironment FromProcess() => new()
    {
        PathVariable = Environment.GetEnvironmentVariable("PATH"),
        Goroot = Environment.GetEnvironmentVariable("GOROOT"),
        Gobin = Environment.GetEnvironmentVariable("GOBIN"),
        Gopath = Environment.GetEnvironmentVariable("GOPATH"),
        Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        IsWindows = OperatingSystem.IsWindows(),
    };
}

public static class GoDetector
{
    public static readonly TimeSpan VersionProbeTimeout = TimeSpan.FromSeconds(4);

    /// <summary>Node's <c>process.platform</c>.</summary>
    public static string NodePlatform =>
        OperatingSystem.IsWindows() ? "win32"
        : OperatingSystem.IsMacOS() ? "darwin"
        : OperatingSystem.IsLinux() ? "linux"
        : OperatingSystem.IsFreeBSD() ? "freebsd"
        : RuntimeInformation.OSDescription.ToLowerInvariant();

    /// <summary>Node's <c>process.arch</c>.</summary>
    public static string NodeArch => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "ia32",
        Architecture.Arm64 => "arm64",
        Architecture.Arm => "arm",
        Architecture.S390x => "s390x",
        Architecture.Ppc64le => "ppc64",
        Architecture.RiscV64 => "riscv64",
        Architecture.LoongArch64 => "loong64",
        var other => other.ToString().ToLowerInvariant(),
    };

    private static bool IsFile(string filePath)
    {
        try
        {
            return File.Exists(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static string[] ExeNames(string baseName, bool isWindows) =>
        isWindows ? [$"{baseName}.exe", $"{baseName}.cmd", baseName] : [baseName];

    private static IEnumerable<string> SplitList(string? value, bool isWindows) =>
        (value ?? "").Split(isWindows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Tools are never resolved through relative directories (e.g. a <c>.</c> PATH entry).</summary>
    private static string? SearchDirs(IEnumerable<string?> dirs, string[] names)
    {
        foreach (string? dir in dirs)
        {
            if (string.IsNullOrEmpty(dir) || !Path.IsPathFullyQualified(dir)) continue;
            foreach (string name in names)
            {
                string candidate = Path.Join(dir, name);
                if (IsFile(candidate)) return candidate;
            }
        }
        return null;
    }

    private static async Task<DetectedGoTool> FoundAsync(string path, IReadOnlyList<string> versionArgs, string source, bool probeVersion, CancellationToken cancellation)
    {
        string? version = versionArgs.Count == 0
            ? "installed"
            : probeVersion ? await ProcessRunner.ExecFirstLineAsync(path, versionArgs, VersionProbeTimeout, cancellation).ConfigureAwait(false) : null;
        return new DetectedGoTool(true, path, version, source);
    }

    /// <summary>
    /// Detects one tool: configured absolute path → PATH → GOROOT/bin (+ well-known dirs) → GOBIN/GOPATH/bin/~/go/bin →
    /// ~/.awacode/tools/&lt;tool&gt;. <paramref name="probeVersion"/> false skips the <c>--version</c> probe (callers that
    /// only need the path).
    /// </summary>
    public static async Task<DetectedGoTool> DetectGoToolAsync(
        string baseName,
        IReadOnlyList<string> versionArgs,
        string? configuredPath = null,
        string? goroot = null,
        string? gopath = null,
        GoToolEnvironment? environment = null,
        bool probeVersion = true,
        CancellationToken cancellation = default)
    {
        var env = environment ?? GoToolEnvironment.FromProcess();
        string[] names = ExeNames(baseName, env.IsWindows);

        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string trimmed = configuredPath.Trim();
            if (Path.IsPathFullyQualified(trimmed))
            {
                string abs = Js.Resolve(trimmed);
                if (IsFile(abs))
                    return await FoundAsync(abs, versionArgs, "config", probeVersion, cancellation).ConfigureAwait(false);
            }
        }

        if (SearchDirs(SplitList(env.PathVariable, env.IsWindows), names) is { } fromPath)
            return await FoundAsync(fromPath, versionArgs, "path", probeVersion, cancellation).ConfigureAwait(false);

        var gorootCandidates = new List<string>();
        if (!string.IsNullOrEmpty(goroot)) gorootCandidates.Add(Path.Join(goroot, "bin"));
        if (!string.IsNullOrEmpty(env.Goroot)) gorootCandidates.Add(Path.Join(env.Goroot, "bin"));
        if (!env.IsWindows) gorootCandidates.AddRange(env.WellKnownBinDirs);
        if (SearchDirs(gorootCandidates, names) is { } fromGoroot)
            return await FoundAsync(fromGoroot, versionArgs, "goroot", probeVersion, cancellation).ConfigureAwait(false);

        var gopathCandidates = new List<string>();
        if (!string.IsNullOrEmpty(env.Gobin)) gopathCandidates.Add(env.Gobin);
        foreach (string entry in SplitList(gopath, env.IsWindows)) gopathCandidates.Add(Path.Join(entry, "bin"));
        foreach (string entry in SplitList(env.Gopath, env.IsWindows)) gopathCandidates.Add(Path.Join(entry, "bin"));
        if (env.Home.Length > 0) gopathCandidates.Add(Path.Join(env.Home, "go", "bin"));
        if (SearchDirs(gopathCandidates, names) is { } fromGopath)
            return await FoundAsync(fromGopath, versionArgs, "gopath", probeVersion, cancellation).ConfigureAwait(false);

        if (env.Home.Length > 0 && SearchDirs([Path.Join(env.Home, ".awacode", "tools", baseName)], names) is { } fromAwa)
            return await FoundAsync(fromAwa, versionArgs, "awacode-tools", probeVersion, cancellation).ConfigureAwait(false);

        return DetectedGoTool.NotFound;
    }

    public static Task<DetectedGoTool> DetectGoAsync(GoExtensionSettings? settings, GoToolEnvironment? environment = null, bool probeVersion = true, CancellationToken cancellation = default) =>
        DetectGoToolAsync("go", ["version"], settings?.GoPath, settings?.Goroot, settings?.Gopath, environment, probeVersion, cancellation);

    public static Task<DetectedGoTool> DetectGofmtAsync(GoExtensionSettings? settings, GoToolEnvironment? environment = null, CancellationToken cancellation = default) =>
        DetectGoToolAsync("gofmt", [], null, settings?.Goroot, settings?.Gopath, environment, true, cancellation);

    public static Task<DetectedGoTool> DetectGoplsAsync(GoExtensionSettings? settings, GoToolEnvironment? environment = null, bool probeVersion = true, CancellationToken cancellation = default) =>
        DetectGoToolAsync("gopls", ["version"], settings?.GoplsPath, settings?.Goroot, settings?.Gopath, environment, probeVersion, cancellation);

    public static Task<DetectedGoTool> DetectDlvAsync(GoExtensionSettings? settings, GoToolEnvironment? environment = null, bool probeVersion = true, CancellationToken cancellation = default) =>
        DetectGoToolAsync("dlv", ["version"], null, settings?.Goroot, settings?.Gopath, environment, probeVersion, cancellation);

    public static async Task<GoToolingStatus> DetectGoToolingAsync(GoExtensionSettings? settings, GoToolEnvironment? environment = null, CancellationToken cancellation = default)
    {
        var env = environment ?? GoToolEnvironment.FromProcess();
        // Probes run concurrently; each is bounded by VersionProbeTimeout.
        var go = DetectGoAsync(settings, env, true, cancellation);
        var gofmt = DetectGofmtAsync(settings, env, cancellation);
        var gopls = DetectGoplsAsync(settings, env, true, cancellation);
        var dlv = DetectDlvAsync(settings, env, true, cancellation);
        var staticcheck = DetectGoToolAsync("staticcheck", ["-version"], null, settings?.Goroot, settings?.Gopath, env, true, cancellation);
        var golangciLint = DetectGoToolAsync("golangci-lint", ["--version"], null, settings?.Goroot, settings?.Gopath, env, true, cancellation);
        await Task.WhenAll(go, gofmt, gopls, dlv, staticcheck, golangciLint).ConfigureAwait(false);

        return new GoToolingStatus(NodePlatform, NodeArch, await go, await gofmt, await gopls, await dlv, await staticcheck, await golangciLint);
    }

    private static string Describe(DetectedGoTool tool) =>
        tool.Available ? $"{tool.Version ?? "ok"} ({tool.Path})" : "not found";

    public static GoDoctorReport BuildGoDoctorReport(GoToolingStatus tooling, GoWorkspaceSnapshot? workspace)
    {
        var recommendations = new List<string>();
        if (!tooling.Go.Available)
            recommendations.Add("Install the Go toolchain (https://go.dev/dl/) or set `awacode.go.goPath`.");
        if (!tooling.Gopls.Available)
            recommendations.Add("Install `gopls` (`go install golang.org/x/tools/gopls@latest`) for full Go LSP IntelliSense.");
        if (!tooling.Dlv.Available)
            recommendations.Add("Install Delve (`go install github.com/go-delve/delve/cmd/dlv@latest`) to enable `awa-delve` debugging.");
        if (!tooling.Staticcheck.Available && !tooling.GolangciLint.Available)
            recommendations.Add("Install `staticcheck` (`go install honnef.co/go/tools/cmd/staticcheck@latest`) or `golangci-lint` for extended linting.");

        string health = !tooling.Go.Available
            ? "missing-go"
            : (!tooling.Gopls.Available || !tooling.Dlv.Available) ? "degraded" : "healthy";

        var primary = workspace?.PrimaryModule;
        var summaryLines = new List<string>
        {
            $"AwA Go Doctor — status: {health.ToUpperInvariant()} ({tooling.Platform}/{tooling.Arch})",
            $"  go: {Describe(tooling.Go)}",
            $"  gofmt: {(tooling.Gofmt.Available ? tooling.Gofmt.Path : "not found")}",
            $"  gopls: {Describe(tooling.Gopls)}",
            $"  dlv: {Describe(tooling.Dlv)}",
            $"  staticcheck: {Describe(tooling.Staticcheck)}",
            $"  golangci-lint: {Describe(tooling.GolangciLint)}",
            $"  workspace: {workspace?.Modules.Count ?? 0} module(s), {workspace?.WorkFiles.Count ?? 0} go.work file(s)" +
                (string.IsNullOrEmpty(primary?.ModulePath) ? "" : $", primary={primary.ModulePath} (go {primary.GoVersion ?? "?"})"),
        };

        if (recommendations.Count > 0)
        {
            summaryLines.Add("Recommendations:");
            foreach (string rec in recommendations)
                summaryLines.Add($"  - {rec}");
        }

        return new GoDoctorReport(
            health,
            tooling,
            new GoDoctorWorkspace(
                workspace?.Roots ?? [],
                workspace?.Modules.Count ?? 0,
                workspace?.WorkFiles.Count ?? 0,
                primary?.ModulePath,
                primary?.GoVersion),
            recommendations,
            summaryLines);
    }
}
