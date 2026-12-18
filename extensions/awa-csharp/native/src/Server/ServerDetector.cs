// Port of src/server/serverDetector.ts: zero-config C# & .NET tooling detector (dotnet SDKs/runtimes, Roslyn
// Language Server, csharp-ls, netcoredbg). Strictly read-only inspection: never modifies ~/.vscode or global tools.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace AwaCSharp;

/// <summary>An installed .NET SDK (<c>dotnet --list-sdks</c>).</summary>
public sealed record DotnetSdkInfo(string Version, string Path);

/// <summary>An installed .NET runtime (<c>dotnet --list-runtimes</c>).</summary>
public sealed record DotnetRuntimeInfo(string Name, string Version, string Path);

/// <summary>Detection result for one tool.</summary>
public sealed record DetectedToolInfo
{
    public bool Available { get; init; }
    public string? Path { get; init; }
    /// <summary><c>config</c> | <c>path</c> | <c>awacode-tools</c> | <c>dotnet-tools</c> | <c>standard-location</c> | <c>vscode-bundle-readonly</c> | <c>not-found</c>.</summary>
    public string Source { get; init; } = "not-found";
    public string? Version { get; init; }
    /// <summary>Server arguments; null when the TS object had no <c>args</c>.</summary>
    public IReadOnlyList<string>? Args { get; init; }
}

/// <summary>The dotnet host detection result (TS <c>DetectedToolInfo &amp; { sdks, runtimes, latestSdk }</c>).</summary>
public sealed record DotnetToolInfo
{
    public bool Available { get; init; }
    public string? Path { get; init; }
    public string Source { get; init; } = "not-found";
    public string? Version { get; init; }
    public IReadOnlyList<string>? Args { get; init; }
    public IReadOnlyList<DotnetSdkInfo> Sdks { get; init; } = [];
    public IReadOnlyList<DotnetRuntimeInfo> Runtimes { get; init; } = [];
    public string? LatestSdk { get; init; }
}

/// <summary>All detected tooling and the selected language server backend.</summary>
public sealed record CSharpToolingStatus
{
    /// <summary>Node-style platform: <c>darwin</c> | <c>linux</c> | <c>win32</c> | <c>freebsd</c> ….</summary>
    public string Platform { get; init; } = "";
    /// <summary>Node-style arch: <c>arm64</c> | <c>x64</c> | <c>ia32</c> | <c>arm</c> ….</summary>
    public string Arch { get; init; } = "";
    public DotnetToolInfo Dotnet { get; init; } = new();
    public DetectedToolInfo Roslyn { get; init; } = new();
    public DetectedToolInfo CsharpLs { get; init; } = new();
    public DetectedToolInfo Netcoredbg { get; init; } = new();
    /// <summary><c>roslyn</c> | <c>csharp-ls</c> | <c>custom</c> | <c>none</c>.</summary>
    public string SelectedBackend { get; init; } = "none";
    public string ConfiguredBackend { get; init; } = "auto";
}

/// <summary>Workspace part of the doctor report.</summary>
public sealed record CSharpDoctorWorkspaceInfo
{
    public IReadOnlyList<string> Roots { get; init; } = [];
    public int SolutionCount { get; init; }
    public string? ActiveSolution { get; init; }
    public int ProjectCount { get; init; }
    public int TestProjectCount { get; init; }
    public string? GlobalJsonSdk { get; init; }
    public bool CpmEnabled { get; init; }
    /// <summary><c>Debug</c> | <c>Release</c>.</summary>
    public string Configuration { get; init; } = "Debug";
    public string TargetFramework { get; init; } = "";
}

/// <summary>Result of the C# doctor.</summary>
public sealed record CSharpDoctorReport
{
    /// <summary><c>healthy</c> | <c>degraded</c> | <c>missing-sdk</c>.</summary>
    public string Health { get; init; } = "healthy";
    public CSharpToolingStatus Tooling { get; init; } = new();
    public CSharpDoctorWorkspaceInfo Workspace { get; init; } = new();
    public IReadOnlyList<string> Recommendations { get; init; } = [];
    public IReadOnlyList<string> SummaryLines { get; init; } = [];
}

/// <summary>Resolved stdio C# language server launch ready for <c>Languages.RegisterLanguageServerAsync</c>.</summary>
public sealed record CSharpLanguageServerLaunch(
    string ServerId,
    string Command,
    IReadOnlyList<string> Args,
    string Source,
    IReadOnlyList<string> RootMarkers)
{
    public bool Matches(CSharpLanguageServerLaunch? other) =>
        other is not null
        && string.Equals(ServerId, other.ServerId, StringComparison.Ordinal)
        && string.Equals(Command, other.Command, StringComparison.Ordinal)
        && Args.SequenceEqual(other.Args, StringComparer.Ordinal)
        && RootMarkers.SequenceEqual(other.RootMarkers, StringComparer.Ordinal);
}

/// <summary>Tooling detection and doctor report (port of serverDetector.ts).</summary>
public static partial class ServerDetector
{
    public const string RoslynServerId = "roslyn";
    public const string CSharpLsServerId = "csharp-ls";
    private const string RoslynServerName = "Microsoft.CodeAnalysis.LanguageServer";
    public static readonly IReadOnlyList<string> DefaultLanguageServerRootMarkers = ["*.slnx", "*.sln", "*.csproj", "global.json"];

    [GeneratedRegex(@"\r?\n")]
    private static partial Regex LineSplitRegex();

    [GeneratedRegex(@"[-.+]")]
    private static partial Regex SemverSplitRegex();

    [GeneratedRegex(@"^[0-9]+$")]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"^([^\s]+)\s+\[([^\n\r\u2028\u2029]+)\]$")]
    private static partial Regex ListSdksLineRegex();

    [GeneratedRegex(@"^([^\s]+)\s+([^\s]+)\s+\[([^\n\r\u2028\u2029]+)\]$")]
    private static partial Regex ListRuntimesLineRegex();

    [GeneratedRegex(@"^ms-dotnettools\.csharp-([0-9]+(?:\.[0-9]+)*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VsCodeCSharpExtensionDirRegex();

    [GeneratedRegex(@"NET Core debugger\s+([^\n\r\u2028\u2029]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NetCoreDbgBannerRegex();

    [GeneratedRegex(@"\b([0-9]+\.[0-9]+\.[0-9]+(?:[-+.A-Za-z0-9_]*)?(?:\s*\([^)]+\))?)")]
    private static partial Regex SemverInLineRegex();

    // ------------------------------------------------------------------ helpers

    /// <summary>Node <c>process.platform</c>.</summary>
    public static string NodePlatform =>
        OperatingSystem.IsWindows() ? "win32"
        : OperatingSystem.IsMacOS() ? "darwin"
        : OperatingSystem.IsLinux() ? "linux"
        : OperatingSystem.IsFreeBSD() ? "freebsd"
        : RuntimeInformation.OSDescription.ToLowerInvariant();

    /// <summary>Node <c>process.arch</c>.</summary>
    public static string NodeArch => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "ia32",
        Architecture.Arm64 => "arm64",
        Architecture.Arm => "arm",
        Architecture.S390x => "s390x",
        Architecture.Ppc64le => "ppc64",
        Architecture.LoongArch64 => "loong64",
        Architecture.RiscV64 => "riscv64",
        var other => other.ToString().ToLowerInvariant(),
    };

    private static string HomeDir() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static bool IsExecutableFile(string filePath) => File.Exists(filePath);

    private static string? SearchPath(IReadOnlyList<string> executableNames)
    {
        string rawPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in rawPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string name in executableNames)
            {
                string candidate = SolutionNodeCompat.Join(dir, name);
                if (IsExecutableFile(candidate))
                    return candidate;
            }
        }
        return null;
    }

    private static (bool Ok, string Stdout, string Stderr) SafeExec(string command, IReadOnlyList<string> args, int timeoutMs = 8000)
    {
        var res = ProcessRunner.Run(command, args, timeout: TimeSpan.FromMilliseconds(timeoutMs));
        // execFileSync only exposes stderr on failure.
        return res.Ok ? (true, res.Stdout, "") : (false, res.Stdout, res.Stderr);
    }

    private readonly record struct SemverPart(bool IsNumber, double Number, string Text)
    {
        public string AsJsString() => IsNumber ? Number.ToString("0", CultureInfo.InvariantCulture) : Text;
    }

    private static List<SemverPart> SemverParts(string v) =>
        SemverSplitRegex().Split(v)
            .Select(s => DigitsRegex().IsMatch(s)
                ? new SemverPart(true, double.Parse(s, CultureInfo.InvariantCulture), "")
                : new SemverPart(false, 0, s))
            .ToList();

    /// <summary>Port of <c>compareSemverLike</c> (numeric parts compare numerically, others via localeCompare).</summary>
    internal static int CompareSemverLike(string a, string b)
    {
        var pa = SemverParts(a);
        var pb = SemverParts(b);
        int len = Math.Max(pa.Count, pb.Count);
        var zero = new SemverPart(true, 0, "");
        for (int i = 0; i < len; i++)
        {
            var va = i < pa.Count ? pa[i] : zero;
            var vb = i < pb.Count ? pb[i] : zero;
            if (va.IsNumber == vb.IsNumber && (va.IsNumber ? va.Number == vb.Number : va.Text == vb.Text))
                continue;
            if (va.IsNumber && vb.IsNumber)
                return va.Number.CompareTo(vb.Number);
            return SolutionNodeCompat.LocaleCompare(va.AsJsString(), vb.AsJsString());
        }
        return 0;
    }

    public static IReadOnlyList<DotnetSdkInfo> ParseDotnetListSdks(string output)
    {
        var sdks = new List<DotnetSdkInfo>();
        foreach (string rawLine in LineSplitRegex().Split(output))
        {
            var m = ListSdksLineRegex().Match(SolutionNodeCompat.JsTrim(rawLine));
            if (m.Success)
                sdks.Add(new DotnetSdkInfo(m.Groups[1].Value, m.Groups[2].Value));
        }
        return sdks;
    }

    public static IReadOnlyList<DotnetRuntimeInfo> ParseDotnetListRuntimes(string output)
    {
        var runtimes = new List<DotnetRuntimeInfo>();
        foreach (string rawLine in LineSplitRegex().Split(output))
        {
            var m = ListRuntimesLineRegex().Match(SolutionNodeCompat.JsTrim(rawLine));
            if (m.Success)
                runtimes.Add(new DotnetRuntimeInfo(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value));
        }
        return runtimes;
    }

    private static (string? Path, string Source) DetectDotnetExecutable(string? configuredPath)
    {
        if (!string.IsNullOrEmpty(configuredPath) && SolutionNodeCompat.JsTrim(configuredPath).Length > 0)
        {
            string resolved = SolutionNodeCompat.Resolve(SolutionNodeCompat.JsTrim(configuredPath));
            if (IsExecutableFile(resolved))
                return (resolved, "config");
        }
        string[] exeNames = OperatingSystem.IsWindows() ? ["dotnet.exe", "dotnet"] : ["dotnet"];
        if (SearchPath(exeNames) is { } fromPath)
            return (fromPath, "path");

        string home = HomeDir();
        string[] standardCandidates = OperatingSystem.IsWindows()
            ?
            [
                SolutionNodeCompat.Join(Environment.GetEnvironmentVariable("ProgramFiles") ?? "C:\\Program Files", "dotnet", "dotnet.exe"),
                SolutionNodeCompat.Join(home, ".dotnet", "dotnet.exe"),
            ]
            :
            [
                SolutionNodeCompat.Join(home, ".local", "bin", "dotnet"),
                SolutionNodeCompat.Join(home, ".dotnet", "dotnet"),
                "/usr/local/share/dotnet/dotnet",
                "/opt/homebrew/bin/dotnet",
                "/usr/bin/dotnet",
            ];
        foreach (string candidate in standardCandidates)
        {
            if (IsExecutableFile(candidate))
                return (candidate, "standard-location");
        }
        return (null, "not-found");
    }

    private static DetectedToolInfo DetectRoslynLanguageServer(string? configuredServerPath)
    {
        string exeName = OperatingSystem.IsWindows() ? RoslynServerName + ".exe" : RoslynServerName;
        IReadOnlyList<string> stdio = ["--stdio"];

        if (!string.IsNullOrEmpty(configuredServerPath) && SolutionNodeCompat.JsTrim(configuredServerPath).Length > 0)
        {
            string resolved = SolutionNodeCompat.Resolve(SolutionNodeCompat.JsTrim(configuredServerPath));
            if (IsExecutableFile(resolved) && resolved.ToLowerInvariant().Contains("language", StringComparison.Ordinal))
                return new DetectedToolInfo { Available = true, Path = resolved, Source = "config", Args = stdio };
        }

        if (SearchPath([exeName, RoslynServerName]) is { } fromPath)
            return new DetectedToolInfo { Available = true, Path = fromPath, Source = "path", Args = stdio };

        string home = HomeDir();
        string dotnetToolsCandidate = SolutionNodeCompat.Join(home, ".dotnet", "tools", exeName);
        if (IsExecutableFile(dotnetToolsCandidate))
            return new DetectedToolInfo { Available = true, Path = dotnetToolsCandidate, Source = "dotnet-tools", Args = stdio };

        // Read-only discovery of the Microsoft Roslyn Language Server bundled with existing IDE extensions.
        string[] extParents =
        [
            SolutionNodeCompat.Join(home, ".vscode", "extensions"),
            SolutionNodeCompat.Join(home, ".vscode-insiders", "extensions"),
            SolutionNodeCompat.Join(home, ".cursor", "extensions"),
            SolutionNodeCompat.Join(home, ".windsurf", "extensions"),
        ];

        var discovered = new List<(string Version, string Path)>();
        foreach (string parent in extParents)
        {
            if (!Path.Exists(parent))
                continue;
            List<string> dirs;
            try
            {
                dirs = Directory.EnumerateFileSystemEntries(parent).Select(e => System.IO.Path.GetFileName(e)).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (string entry in dirs)
            {
                var m = VsCodeCSharpExtensionDirRegex().Match(entry);
                if (!m.Success)
                    continue;
                string version = m.Groups[1].Value;
                string extRoot = SolutionNodeCompat.Join(parent, entry);
                string[] candidates =
                [
                    SolutionNodeCompat.Join(extRoot, ".roslyn", exeName),
                    SolutionNodeCompat.Join(extRoot, ".roslyn", RoslynServerName + ".dll"),
                    SolutionNodeCompat.Join(extRoot, "content", "LanguageServer", "osx-arm64", exeName),
                    SolutionNodeCompat.Join(extRoot, "content", "LanguageServer", "osx-x64", exeName),
                    SolutionNodeCompat.Join(extRoot, "content", "LanguageServer", "linux-x64", exeName),
                    SolutionNodeCompat.Join(extRoot, "content", "LanguageServer", "win-x64", exeName),
                    SolutionNodeCompat.Join(extRoot, "content", "LanguageServer", "neutral", RoslynServerName + ".dll"),
                ];
                foreach (string c in candidates)
                {
                    if (IsExecutableFile(c))
                    {
                        discovered.Add((version, c));
                        break;
                    }
                }
            }
        }

        if (discovered.Count > 0)
        {
            var best = discovered
                .OrderBy(d => d, Comparer<(string Version, string Path)>.Create((a, b) => CompareSemverLike(b.Version, a.Version)))
                .First();
            return new DetectedToolInfo
            {
                Available = true,
                Path = best.Path,
                Source = "vscode-bundle-readonly",
                Version = best.Version,
                Args = stdio,
            };
        }

        return new DetectedToolInfo { Available = false, Path = null, Source = "not-found", Args = stdio };
    }

    private static DetectedToolInfo DetectCSharpLs()
    {
        string exeName = OperatingSystem.IsWindows() ? "csharp-ls.exe" : "csharp-ls";
        if (SearchPath([exeName, "csharp-ls"]) is { } fromPath)
            return new DetectedToolInfo { Available = true, Path = fromPath, Source = "path", Args = [] };
        string toolCandidate = SolutionNodeCompat.Join(HomeDir(), ".dotnet", "tools", exeName);
        if (IsExecutableFile(toolCandidate))
            return new DetectedToolInfo { Available = true, Path = toolCandidate, Source = "dotnet-tools", Args = [] };
        return new DetectedToolInfo { Available = false, Path = null, Source = "not-found", Args = [] };
    }

    public static string? ParseNetCoreDbgVersion(string output)
    {
        foreach (string rawLine in LineSplitRegex().Split(output))
        {
            string line = SolutionNodeCompat.JsTrim(rawLine);
            if (line.Length == 0)
                continue;
            var m = NetCoreDbgBannerRegex().Match(line);
            if (m.Success)
                return SolutionNodeCompat.JsTrim(m.Groups[1].Value);
            var semverMatch = SemverInLineRegex().Match(line);
            if (semverMatch.Success)
                return SolutionNodeCompat.JsTrim(semverMatch.Groups[1].Value);
            return line;
        }
        return null;
    }

    private static string? QueryNetCoreDbgVersion(string executablePath)
    {
        var res = SafeExec(executablePath, ["--version"], 5000);
        string combined = SolutionNodeCompat.JsTrim($"{res.Stdout}\n{res.Stderr}");
        return combined.Length > 0 ? ParseNetCoreDbgVersion(combined) : null;
    }

    private static DetectedToolInfo DetectNetCoreDbg(string? configuredPath)
    {
        string exeName = OperatingSystem.IsWindows() ? "netcoredbg.exe" : "netcoredbg";
        if (!string.IsNullOrEmpty(configuredPath) && SolutionNodeCompat.JsTrim(configuredPath).Length > 0)
        {
            string resolved = SolutionNodeCompat.Resolve(SolutionNodeCompat.JsTrim(configuredPath));
            if (IsExecutableFile(resolved))
                return new DetectedToolInfo { Available = true, Path = resolved, Source = "config", Version = QueryNetCoreDbgVersion(resolved) };
        }

        string home = HomeDir();
        string awacodeManagedCandidate = SolutionNodeCompat.Join(home, ".awacode", "tools", "netcoredbg", exeName);
        if (IsExecutableFile(awacodeManagedCandidate))
            return new DetectedToolInfo { Available = true, Path = awacodeManagedCandidate, Source = "awacode-tools", Version = QueryNetCoreDbgVersion(awacodeManagedCandidate) };

        if (SearchPath([exeName, "netcoredbg"]) is { } fromPath)
            return new DetectedToolInfo { Available = true, Path = fromPath, Source = "path", Version = QueryNetCoreDbgVersion(fromPath) };

        string[] candidates =
        [
            SolutionNodeCompat.Join(home, ".local", "bin", exeName),
            SolutionNodeCompat.Join(home, ".dotnet", "tools", exeName),
            "/opt/homebrew/bin/netcoredbg",
            "/usr/local/bin/netcoredbg",
            "/usr/bin/netcoredbg",
        ];
        foreach (string c in candidates)
        {
            if (IsExecutableFile(c))
                return new DetectedToolInfo { Available = true, Path = c, Source = "standard-location", Version = QueryNetCoreDbgVersion(c) };
        }
        return new DetectedToolInfo { Available = false, Path = null, Source = "not-found", Version = null };
    }

    public static CSharpToolingStatus DetectCSharpTooling(ExtensionSettings? settings = null)
    {
        var dotnetFound = DetectDotnetExecutable(settings?.DotnetPath);
        IReadOnlyList<DotnetSdkInfo> sdks = [];
        IReadOnlyList<DotnetRuntimeInfo> runtimes = [];
        string? dotnetVersion = null;

        if (dotnetFound.Path is { } dotnetPath)
        {
            var sdkRes = SafeExec(dotnetPath, ["--list-sdks"]);
            if (sdkRes.Ok)
                sdks = ParseDotnetListSdks(sdkRes.Stdout);
            var rtRes = SafeExec(dotnetPath, ["--list-runtimes"]);
            if (rtRes.Ok)
                runtimes = ParseDotnetListRuntimes(rtRes.Stdout);
            var verRes = SafeExec(dotnetPath, ["--version"]);
            if (verRes.Ok)
                dotnetVersion = SolutionNodeCompat.JsTrim(verRes.Stdout) is { Length: > 0 } v ? v : null;
        }

        var sortedSdks = sdks
            .OrderBy(s => s, Comparer<DotnetSdkInfo>.Create((a, b) => CompareSemverLike(b.Version, a.Version)))
            .ToList();
        string? latestSdk = sortedSdks.Count > 0 ? sortedSdks[0].Version : dotnetVersion;

        var roslyn = DetectRoslynLanguageServer(settings?.ServerPath);
        var csharpLs = DetectCSharpLs();
        var netcoredbg = DetectNetCoreDbg(settings?.NetcoredbgPath);

        string configuredBackend = settings?.ServerBackend ?? "auto";
        string selectedBackend = "none";
        if (configuredBackend == "custom" && !string.IsNullOrEmpty(settings?.ServerPath) && IsExecutableFile(SolutionNodeCompat.Resolve(settings.ServerPath)))
            selectedBackend = "custom";
        else if (configuredBackend == "roslyn" && roslyn.Available)
            selectedBackend = "roslyn";
        else if (configuredBackend == "csharp-ls" && csharpLs.Available)
            selectedBackend = "csharp-ls";
        else if (configuredBackend == "auto")
        {
            if (roslyn.Available)
                selectedBackend = "roslyn";
            else if (csharpLs.Available)
                selectedBackend = "csharp-ls";
        }

        return new CSharpToolingStatus
        {
            Platform = NodePlatform,
            Arch = NodeArch,
            Dotnet = new DotnetToolInfo
            {
                Available = dotnetFound.Path is not null,
                Path = dotnetFound.Path,
                Source = dotnetFound.Source,
                Version = dotnetVersion,
                Sdks = sdks,
                Runtimes = runtimes,
                LatestSdk = latestSdk,
            },
            Roslyn = roslyn,
            CsharpLs = csharpLs,
            Netcoredbg = netcoredbg,
            SelectedBackend = selectedBackend,
            ConfiguredBackend = configuredBackend,
        };
    }

    /// <summary>
    /// Fast, filesystem-only resolution of the C# language server launch (no subprocess invocations).
    /// Returns <see langword="null"/> when no absolute, existing executable can be resolved for the active backend.
    /// </summary>
    public static CSharpLanguageServerLaunch? ResolveLanguageServerLaunch(ExtensionSettings? settings = null)
    {
        var effective = settings ?? new ExtensionSettings();
        string? safeConfiguredPath = TryValidateAbsoluteExecutablePath(effective.ServerPath, IsExecutableFile, out string validated)
            ? validated
            : null;
        var roslyn = DetectRoslynLanguageServer(safeConfiguredPath);
        var csharpLs = DetectCSharpLs();
        string? cachedDotnetPath = null;
        bool dotnetLookedUp = false;

        string? ResolveDotnet()
        {
            if (!dotnetLookedUp)
            {
                cachedDotnetPath = DetectDotnetExecutable(effective.DotnetPath).Path;
                dotnetLookedUp = true;
            }
            return cachedDotnetPath;
        }

        return ResolveLanguageServerLaunchCore(effective, roslyn, csharpLs, ResolveDotnet, IsExecutableFile);
    }

    /// <summary>Deterministic overload for unit tests (uses supplied tool detection results and file-existence probe).</summary>
    public static CSharpLanguageServerLaunch? ResolveLanguageServerLaunch(
        ExtensionSettings settings,
        DetectedToolInfo roslyn,
        DetectedToolInfo csharpLs,
        string? dotnetPath,
        Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(roslyn);
        ArgumentNullException.ThrowIfNull(csharpLs);
        return ResolveLanguageServerLaunchCore(settings, roslyn, csharpLs, () => dotnetPath, fileExists ?? IsExecutableFile);
    }

    private static CSharpLanguageServerLaunch? ResolveLanguageServerLaunchCore(
        ExtensionSettings settings,
        DetectedToolInfo roslyn,
        DetectedToolInfo csharpLs,
        Func<string?> resolveDotnet,
        Func<string, bool> fileExists)
    {
        string configuredBackend = settings.ServerBackend;
        string configuredPath = SolutionNodeCompat.JsTrim(settings.ServerPath);

        if (configuredBackend == "custom")
        {
            if (configuredPath.Length == 0)
                return null;
            string fileName = Path.GetFileName(configuredPath);
            bool isCSharpLs = fileName.Contains("csharp-ls", StringComparison.OrdinalIgnoreCase);
            string serverId = isCSharpLs ? CSharpLsServerId : RoslynServerId;
            IReadOnlyList<string> baseArgs = isCSharpLs ? [] : ["--stdio"];
            return TryBuildLaunch(serverId, configuredPath, "config", baseArgs, resolveDotnet, fileExists);
        }

        if (configuredBackend == "roslyn")
        {
            if (configuredPath.Length > 0 &&
                TryBuildLaunch(RoslynServerId, configuredPath, "config", ["--stdio"], resolveDotnet, fileExists) is { } explicitRoslyn)
            {
                return explicitRoslyn;
            }
            return roslyn.Available
                ? TryBuildLaunch(RoslynServerId, roslyn.Path, roslyn.Source, roslyn.Args ?? ["--stdio"], resolveDotnet, fileExists)
                : null;
        }

        if (configuredBackend == "csharp-ls")
        {
            if (configuredPath.Length > 0 &&
                TryBuildLaunch(CSharpLsServerId, configuredPath, "config", [], resolveDotnet, fileExists) is { } explicitCSharpLs)
            {
                return explicitCSharpLs;
            }
            return csharpLs.Available
                ? TryBuildLaunch(CSharpLsServerId, csharpLs.Path, csharpLs.Source, csharpLs.Args ?? [], resolveDotnet, fileExists)
                : null;
        }

        // auto: prefer Roslyn (native or dll via dotnet), fallback to csharp-ls.
        if (roslyn.Available &&
            TryBuildLaunch(RoslynServerId, roslyn.Path, roslyn.Source, roslyn.Args ?? ["--stdio"], resolveDotnet, fileExists) is { } autoRoslyn)
        {
            return autoRoslyn;
        }

        if (csharpLs.Available &&
            TryBuildLaunch(CSharpLsServerId, csharpLs.Path, csharpLs.Source, csharpLs.Args ?? [], resolveDotnet, fileExists) is { } autoCSharpLs)
        {
            return autoCSharpLs;
        }

        return null;
    }

    private static CSharpLanguageServerLaunch? TryBuildLaunch(
        string serverId,
        string? rawPath,
        string source,
        IReadOnlyList<string> baseArgs,
        Func<string?> resolveDotnet,
        Func<string, bool> fileExists)
    {
        if (!TryValidateAbsoluteExecutablePath(rawPath, fileExists, out string targetPath))
            return null;

        if (targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryValidateAbsoluteExecutablePath(resolveDotnet(), fileExists, out string dotnetCommand))
                return null;

            string[] dllArgs = [targetPath, .. baseArgs];
            return new CSharpLanguageServerLaunch(serverId, dotnetCommand, dllArgs, source, DefaultLanguageServerRootMarkers);
        }

        string[] nativeArgs = baseArgs.Count == 0 ? [] : [.. baseArgs];
        return new CSharpLanguageServerLaunch(serverId, targetPath, nativeArgs, source, DefaultLanguageServerRootMarkers);
    }

    internal static bool TryValidateAbsoluteExecutablePath(string? rawPath, Func<string, bool> fileExists, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string trimmed = SolutionNodeCompat.JsTrim(rawPath);
        if (trimmed.Length == 0 || trimmed.IndexOfAny(['\0', '\r', '\n']) >= 0 || !Path.IsPathFullyQualified(trimmed))
            return false;

        if (HasParentTraversalSegment(trimmed))
            return false;

        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        return fileExists(fullPath);
    }

    private static bool HasParentTraversalSegment(string path)
    {
        int i = 0;
        while (i < path.Length)
        {
            int sep = path.IndexOfAny(['/', '\\'], i);
            int end = sep < 0 ? path.Length : sep;
            if (end - i == 2 && path[i] == '.' && path[i + 1] == '.')
                return true;
            if (sep < 0)
                break;
            i = sep + 1;
        }
        return false;
    }

    public static CSharpDoctorReport BuildDoctorReport(CSharpToolingStatus tooling, WorkspaceModelSnapshot? workspaceSnapshot)
    {
        var recommendations = new List<string>();
        if (!tooling.Dotnet.Available)
            recommendations.Add("Install .NET SDK (8/10/11) and configure awacode.csharp.dotnetPath if outside PATH.");
        else if (tooling.Dotnet.Sdks.Count == 0)
            recommendations.Add("dotnet host found, but no .NET SDKs were reported by `dotnet --list-sdks`.");

        if (tooling.SelectedBackend == "none")
            recommendations.Add("Install csharp-ls (`dotnet tool install -g csharp-ls`) or configure Microsoft.CodeAnalysis.LanguageServer in awacode.csharp.server.path.");

        if (!tooling.Netcoredbg.Available)
            recommendations.Add("Optional: install netcoredbg and set awacode.csharp.netcoredbgPath to enable CoreCLR debugging.");

        IReadOnlyList<ParsedProject> projects = workspaceSnapshot?.Projects ?? [];
        int testProjectCount = projects.Count(p => p.IsTestProject);
        bool cpmEnabled = (workspaceSnapshot?.DirectoryPackagesProps ?? []).Any(d => d.ManagePackageVersionsCentrally);

        if (workspaceSnapshot is not null && workspaceSnapshot.WorkspaceRoots.Count > 0 && projects.Count == 0)
            recommendations.Add("No .slnx, .sln, or .csproj files detected in workspace. Run \"New .NET Project...\" to scaffold one.");

        string health = "healthy";
        if (!tooling.Dotnet.Available || tooling.Dotnet.Sdks.Count == 0)
            health = "missing-sdk";
        else if (tooling.SelectedBackend == "none")
            health = "degraded";

        var d = tooling.Dotnet;
        var n = tooling.Netcoredbg;
        var summaryLines = new List<string>
        {
            $"AwA C# Doctor — Status: {health.ToUpperInvariant()} ({tooling.Platform}/{tooling.Arch})",
            $"  .NET CLI     : {(d.Available ? $"{d.Path} (Latest SDK: {d.LatestSdk ?? "unknown"}, {d.Sdks.Count} SDKs, {d.Runtimes.Count} runtimes)" : "NOT FOUND")}",
            $"  Roslyn LS    : {(tooling.Roslyn.Available ? $"{tooling.Roslyn.Path} [{tooling.Roslyn.Source}]" : "not detected")}",
            $"  csharp-ls    : {(tooling.CsharpLs.Available ? $"{tooling.CsharpLs.Path} [{tooling.CsharpLs.Source}]" : "not detected")}",
            $"  Active LSP   : {tooling.SelectedBackend} (configured: {tooling.ConfiguredBackend})",
            $"  netcoredbg   : {(n.Available ? $"{n.Path}{(!string.IsNullOrEmpty(n.Version) ? $" (v{n.Version})" : "")} [{n.Source}]" : "not detected (optional)")}",
            $"  Workspace    : {(workspaceSnapshot?.ActiveSolution is { } active ? active.FilePath : "none")} ({projects.Count} projects, {testProjectCount} test projects, CPM: {(cpmEnabled ? "on" : "off")})",
        };

        if (recommendations.Count > 0)
        {
            summaryLines.Add("  Recommendations:");
            foreach (string rec in recommendations)
                summaryLines.Add($"    - {rec}");
        }

        return new CSharpDoctorReport
        {
            Health = health,
            Tooling = tooling,
            Workspace = new CSharpDoctorWorkspaceInfo
            {
                Roots = workspaceSnapshot?.WorkspaceRoots ?? [],
                SolutionCount = workspaceSnapshot?.Solutions.Count ?? 0,
                ActiveSolution = workspaceSnapshot?.ActiveSolution?.FilePath,
                ProjectCount = projects.Count,
                TestProjectCount = testProjectCount,
                GlobalJsonSdk = workspaceSnapshot?.GlobalJson?.SdkVersion,
                CpmEnabled = cpmEnabled,
                Configuration = workspaceSnapshot?.SelectedConfiguration ?? "Debug",
                TargetFramework = workspaceSnapshot?.SelectedTargetFramework ?? "",
            },
            Recommendations = recommendations,
            SummaryLines = summaryLines,
        };
    }
}
