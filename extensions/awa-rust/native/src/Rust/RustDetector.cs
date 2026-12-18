// Port of src/rust/rustDetector.ts: read-only Rust toolchain & companion tools detector:
// rustc, cargo, rust-analyzer, rustfmt, cargo-clippy, and lldb / codelldb.
// Never modifies user toolchains, rustup settings, or installed binaries.

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace AwaRust;

public sealed record DetectedRustTool(bool Available, string? Path, string? Version, string Source)
{
    public static DetectedRustTool NotFound { get; } = new(false, null, null, "not-found");

    public JsonObject ToJson() => new()
    {
        ["available"] = Available,
        ["path"] = Path,
        ["version"] = Version,
        ["source"] = Source,
    };
}

public sealed record DetectedRustDebugger(bool Available, string? Path, string? Version, string Source, string? DebuggerKind)
{
    public JsonObject ToJson() => new()
    {
        ["available"] = Available,
        ["path"] = Path,
        ["version"] = Version,
        ["source"] = Source,
        ["debuggerKind"] = DebuggerKind,
    };
}

public sealed record RustToolingStatus(
    string Platform,
    string Arch,
    DetectedRustTool Rustc,
    DetectedRustTool Cargo,
    DetectedRustTool RustAnalyzer,
    DetectedRustTool Rustfmt,
    DetectedRustTool Clippy,
    DetectedRustDebugger Debugger)
{
    public JsonObject ToJson() => new()
    {
        ["platform"] = Platform,
        ["arch"] = Arch,
        ["rustc"] = Rustc.ToJson(),
        ["cargo"] = Cargo.ToJson(),
        ["rustAnalyzer"] = RustAnalyzer.ToJson(),
        ["rustfmt"] = Rustfmt.ToJson(),
        ["clippy"] = Clippy.ToJson(),
        ["debugger"] = Debugger.ToJson(),
    };
}

public sealed record RustDoctorWorkspace(
    IReadOnlyList<string> Roots,
    int ManifestCount,
    bool HasWorkspace,
    int MemberCount,
    string? PrimaryCrate,
    string? Edition)
{
    public JsonObject ToJson() => new()
    {
        ["roots"] = Js.StringArray(Roots),
        ["manifestCount"] = ManifestCount,
        ["hasWorkspace"] = HasWorkspace,
        ["memberCount"] = MemberCount,
        ["primaryCrate"] = PrimaryCrate,
        ["edition"] = Edition,
    };
}

public sealed record RustDoctorReport(
    string Health, // 'healthy' | 'degraded' | 'missing-rustc'
    RustToolingStatus Tooling,
    RustDoctorWorkspace Workspace,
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

/// <summary>Environment the detector reads (process environment by default; tests substitute it).</summary>
public sealed record RustDetectorEnvironment(string? PathVariable, string? CargoHome, string HomeDirectory)
{
    public static RustDetectorEnvironment FromProcess() => new(
        Environment.GetEnvironmentVariable("PATH"),
        Environment.GetEnvironmentVariable("CARGO_HOME"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
}

public static class RustDetector
{
    private static readonly TimeSpan VersionProbeTimeout = TimeSpan.FromMilliseconds(4000);

    /// <summary><c>process.platform</c>.</summary>
    public static string NodePlatform =>
        OperatingSystem.IsWindows() ? "win32" :
        OperatingSystem.IsMacOS() ? "darwin" :
        OperatingSystem.IsLinux() ? "linux" :
        OperatingSystem.IsFreeBSD() ? "freebsd" :
        RuntimeInformation.OSDescription.ToLowerInvariant();

    /// <summary><c>process.arch</c>.</summary>
    public static string NodeArch => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "ia32",
        Architecture.Arm => "arm",
        var other => other.ToString().ToLowerInvariant(),
    };

    private static bool IsFile(string filePath)
    {
        try
        {
            return File.Exists(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string[] ExeNames(string baseName) =>
        OperatingSystem.IsWindows() ? [$"{baseName}.exe", $"{baseName}.cmd", baseName] : [baseName];

    /// <summary><c>safeExecFirstLine</c>: first line of trimmed stdout of a successful run, else null.</summary>
    public static async Task<string?> SafeExecFirstLineAsync(string exe, IReadOnlyList<string> args, CancellationToken cancellation)
    {
        var res = await ProcessRunner.RunAsync(exe, args, cwd: null, VersionProbeTimeout, cancellation: cancellation).ConfigureAwait(false);
        if (!res.Ok) return null;
        string first = res.Stdout.Trim().Split('\n')[0].TrimEnd('\r').Trim();
        return first.Length > 0 ? first : null;
    }

    /// <summary>
    /// First existing file among <paramref name="names"/> in <paramref name="dirs"/>. Relative directories (e.g. an
    /// empty or <c>.</c> PATH entry) are skipped: tools are never resolved relative to the working directory.
    /// </summary>
    private static string? SearchDirs(IEnumerable<string> dirs, string[] names)
    {
        foreach (string dir in dirs)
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

    /// <summary>
    /// <c>detectRustTool</c>: configured absolute path, then PATH, then <c>$CARGO_HOME/bin</c> and <c>~/.cargo/bin</c>,
    /// then <c>~/.awacode/tools/&lt;name&gt;</c>. <paramref name="probeVersion"/> = false skips the <c>--version</c> run
    /// when only the path is needed.
    /// </summary>
    public static async Task<DetectedRustTool> DetectRustToolAsync(
        string baseName,
        IReadOnlyList<string> versionArgs,
        string? configuredPath,
        RustDetectorEnvironment env,
        CancellationToken cancellation,
        bool probeVersion = true)
    {
        string[] names = ExeNames(baseName);

        async Task<DetectedRustTool> Found(string path, string source) =>
            new(true, path, probeVersion ? await SafeExecFirstLineAsync(path, versionArgs, cancellation).ConfigureAwait(false) : null, source);

        if (configuredPath is { } configured && configured.Trim().Length > 0)
        {
            // Settings are documented as absolute paths; a relative value is never resolved against the cwd.
            string trimmed = configured.Trim();
            if (Path.IsPathFullyQualified(trimmed))
            {
                string abs = PathUtil.Resolve(trimmed);
                if (IsFile(abs))
                    return await Found(abs, "config").ConfigureAwait(false);
            }
        }

        var pathDirs = (env.PathVariable ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        if (SearchDirs(pathDirs, names) is { } fromPath)
            return await Found(fromPath, "path").ConfigureAwait(false);

        var cargoHomeBins = new List<string>();
        if (!string.IsNullOrEmpty(env.CargoHome)) cargoHomeBins.Add(Path.Join(env.CargoHome, "bin"));
        if (!string.IsNullOrEmpty(env.HomeDirectory)) cargoHomeBins.Add(Path.Join(env.HomeDirectory, ".cargo", "bin"));
        if (SearchDirs(cargoHomeBins, names) is { } fromCargoHome)
            return await Found(fromCargoHome, "cargo-home").ConfigureAwait(false);

        if (!string.IsNullOrEmpty(env.HomeDirectory) &&
            SearchDirs([Path.Join(env.HomeDirectory, ".awacode", "tools", baseName)], names) is { } fromAwa)
        {
            return await Found(fromAwa, "awacode-tools").ConfigureAwait(false);
        }

        return DetectedRustTool.NotFound;
    }

    public static async Task<DetectedRustTool> DetectRustAnalyzerAsync(
        RustExtensionSettings? settings,
        RustDetectorEnvironment? env = null,
        bool probeVersion = true,
        CancellationToken cancellation = default)
    {
        var resolvedEnv = env ?? RustDetectorEnvironment.FromProcess();
        var detected = await DetectRustToolAsync("rust-analyzer", ["--version"], settings?.RustAnalyzerPath, resolvedEnv, cancellation, probeVersion)
            .ConfigureAwait(false);
        if (detected.Available)
            return detected;

        // Fallback: scan rustup toolchain bin directories if present.
        string? rustupHome = Environment.GetEnvironmentVariable("RUSTUP_HOME");
        if (string.IsNullOrEmpty(rustupHome) && !string.IsNullOrEmpty(resolvedEnv.HomeDirectory))
            rustupHome = Path.Join(resolvedEnv.HomeDirectory, ".rustup");
        if (!string.IsNullOrEmpty(rustupHome) && Path.IsPathFullyQualified(rustupHome))
        {
            string toolchainsDir = Path.Join(rustupHome, "toolchains");
            if (Directory.Exists(toolchainsDir))
            {
                try
                {
                    string[] binDirs = [.. Directory.EnumerateDirectories(toolchainsDir)
                        .OrderBy(static d => d, StringComparer.Ordinal)
                        .Select(static d => Path.Join(d, "bin"))];
                    if (SearchDirs(binDirs, ExeNames("rust-analyzer")) is { } fromRustup)
                    {
                        string? version = probeVersion
                            ? await SafeExecFirstLineAsync(fromRustup, ["--version"], cancellation).ConfigureAwait(false)
                            : null;
                        return new DetectedRustTool(true, fromRustup, version, "rustup");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Ignore unreadable rustup directory.
                }
            }
        }

        return DetectedRustTool.NotFound;
    }

    public static Task<RustToolingStatus> DetectRustToolingAsync(RustExtensionSettings? settings, CancellationToken cancellation) =>
        DetectRustToolingAsync(settings, RustDetectorEnvironment.FromProcess(), cancellation);

    public static async Task<RustToolingStatus> DetectRustToolingAsync(
        RustExtensionSettings? settings,
        RustDetectorEnvironment env,
        CancellationToken cancellation)
    {
        string[] versionArgs = ["--version"];
        // The probes are independent; run them concurrently (the TS ran them one after another).
        var rustcTask = DetectRustToolAsync("rustc", versionArgs, settings?.RustcPath, env, cancellation);
        var cargoTask = DetectRustToolAsync("cargo", versionArgs, settings?.CargoPath, env, cancellation);
        var raTask = DetectRustToolAsync("rust-analyzer", versionArgs, settings?.RustAnalyzerPath, env, cancellation);
        var rustfmtTask = DetectRustToolAsync("rustfmt", versionArgs, null, env, cancellation);
        var clippyTask = DetectRustToolAsync("cargo-clippy", versionArgs, null, env, cancellation);
        var debuggerTask = DetectDebuggerAsync(versionArgs, env, cancellation);
        await Task.WhenAll(rustcTask, cargoTask, raTask, rustfmtTask, clippyTask, debuggerTask).ConfigureAwait(false);

        var cargo = await cargoTask.ConfigureAwait(false);
        var clippy = await clippyTask.ConfigureAwait(false);
        if (!clippy.Available && cargo.Available && cargo.Path is { } cargoPath)
        {
            string? clippyVer = await SafeExecFirstLineAsync(cargoPath, ["clippy", "--version"], cancellation).ConfigureAwait(false);
            if (clippyVer is not null)
                clippy = new DetectedRustTool(true, cargoPath, clippyVer, "cargo-subcommand");
        }

        return new RustToolingStatus(
            NodePlatform,
            NodeArch,
            await rustcTask.ConfigureAwait(false),
            cargo,
            await raTask.ConfigureAwait(false),
            await rustfmtTask.ConfigureAwait(false),
            clippy,
            await debuggerTask.ConfigureAwait(false));
    }

    private static async Task<DetectedRustDebugger> DetectDebuggerAsync(string[] versionArgs, RustDetectorEnvironment env, CancellationToken cancellation)
    {
        var codelldb = await DetectRustToolAsync("codelldb", versionArgs, null, env, cancellation).ConfigureAwait(false);
        if (codelldb.Available)
            return new DetectedRustDebugger(true, codelldb.Path, codelldb.Version, codelldb.Source, "codelldb");
        var lldb = await DetectRustToolAsync("lldb", versionArgs, null, env, cancellation).ConfigureAwait(false);
        if (lldb.Available)
            return new DetectedRustDebugger(true, lldb.Path, lldb.Version, lldb.Source, "lldb");
        return new DetectedRustDebugger(false, null, null, "not-found", null);
    }

    public static RustDoctorReport BuildRustDoctorReport(RustToolingStatus tooling, CargoWorkspaceSnapshot? workspace)
    {
        var recommendations = new List<string>();

        if (!tooling.Rustc.Available || !tooling.Cargo.Available)
            recommendations.Add("Install the Rust toolchain via rustup (https://rustup.rs) or configure `awacode.rust.cargoPath` / `awacode.rust.rustcPath`.");
        if (!tooling.RustAnalyzer.Available)
            recommendations.Add("Install `rust-analyzer` (`rustup component add rust-analyzer`) for full Rust LSP IntelliSense and macro expansion.");
        if (!tooling.Rustfmt.Available)
            recommendations.Add("Install `rustfmt` (`rustup component add rustfmt`) for automatic formatting.");
        if (!tooling.Clippy.Available)
            recommendations.Add("Install `clippy` (`rustup component add clippy`) for idiomatic Rust linting.");
        if (!tooling.Debugger.Available)
            recommendations.Add("Install `lldb` or `codelldb` to enable `awa-lldb` native Rust debugging.");

        string health = (!tooling.Rustc.Available || !tooling.Cargo.Available)
            ? "missing-rustc"
            : (!tooling.RustAnalyzer.Available || !tooling.Clippy.Available || !tooling.Rustfmt.Available)
                ? "degraded"
                : "healthy";

        var primary = workspace?.PrimaryCrate;
        var wsSection = workspace?.WorkspaceManifest?.Workspace;
        string? edition = primary?.Package?.Edition ?? wsSection?.PackageEdition;
        int manifestCount = workspace?.Manifests.Count ?? 0;

        static string Describe(DetectedRustTool t) => t.Available ? $"{t.Version ?? "ok"} ({t.Path})" : "not found";

        var summaryLines = new List<string>
        {
            $"AwA Rust Doctor — status: {health.ToUpperInvariant()} ({tooling.Platform}/{tooling.Arch})",
            $"  rustc: {Describe(tooling.Rustc)}",
            $"  cargo: {Describe(tooling.Cargo)}",
            $"  rust-analyzer: {Describe(tooling.RustAnalyzer)}",
            $"  rustfmt: {Describe(tooling.Rustfmt)}",
            $"  cargo-clippy: {Describe(tooling.Clippy)}",
            $"  debugger (lldb/codelldb): {(tooling.Debugger.Available ? $"{tooling.Debugger.DebuggerKind} {tooling.Debugger.Version ?? "ok"} ({tooling.Debugger.Path})" : "not found")}",
            $"  workspace: {manifestCount} Cargo.toml manifest(s)" +
                (primary?.Package?.Name is { Length: > 0 } primaryName ? $", primary={primaryName}" : "") +
                (edition is { Length: > 0 } ? $" (edition {edition})" : ""),
        };

        if (recommendations.Count > 0)
        {
            summaryLines.Add("Recommendations:");
            foreach (string rec in recommendations)
                summaryLines.Add($"  - {rec}");
        }

        return new RustDoctorReport(
            health,
            tooling,
            new RustDoctorWorkspace(
                workspace?.Roots ?? [],
                manifestCount,
                wsSection is not null,
                wsSection?.Members.Count ?? 0,
                primary?.Package?.Name,
                edition),
            recommendations,
            summaryLines);
    }
}
