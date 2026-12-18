// Port of src/server/pythonToolingDetector.ts: read-only Python tooling detector (python3, active venv,
// pyright-langserver, debugpy, pytest, ruff, black). Never modifies user environments or global packages.

using System.Runtime.InteropServices;

namespace AwaPython;

/// <summary>One detected tool. <see cref="Source"/>: <c>active-venv</c> | <c>config</c> | <c>path</c> | <c>awacode-tools</c> | <c>python-module</c> | <c>not-found</c>.</summary>
public sealed record DetectedPythonTool
{
    public bool Available { get; init; }
    public string? Path { get; init; }
    public string? Version { get; init; }
    public string Source { get; init; } = "not-found";

    public static DetectedPythonTool NotFound { get; } = new();
}

public sealed record ActiveVenvInfo(bool Active, string? Name, string? Path);

public sealed record PythonToolingStatus
{
    /// <summary>Node-style platform: <c>darwin</c> | <c>linux</c> | <c>win32</c> ….</summary>
    public string Platform { get; init; } = "";
    /// <summary>Node-style arch: <c>arm64</c> | <c>x64</c> ….</summary>
    public string Arch { get; init; } = "";
    public DetectedPythonTool Python { get; init; } = DetectedPythonTool.NotFound;
    public ActiveVenvInfo ActiveVenv { get; init; } = new(false, null, null);
    public DetectedPythonTool Pyright { get; init; } = DetectedPythonTool.NotFound;
    public DetectedPythonTool Debugpy { get; init; } = DetectedPythonTool.NotFound;
    public DetectedPythonTool Pytest { get; init; } = DetectedPythonTool.NotFound;
    public DetectedPythonTool Ruff { get; init; } = DetectedPythonTool.NotFound;
    public DetectedPythonTool Black { get; init; } = DetectedPythonTool.NotFound;
}

public sealed record PythonDoctorWorkspaceInfo
{
    public IReadOnlyList<string> Roots { get; init; } = [];
    public int InterpreterCount { get; init; }
    public string? ActiveInterpreter { get; init; }
    public int DependencyCount { get; init; }
    public bool HasPyproject { get; init; }
    public int RequirementFiles { get; init; }
}

public sealed record PythonDoctorReport
{
    /// <summary><c>healthy</c> | <c>degraded</c> | <c>missing-python</c>.</summary>
    public string Health { get; init; } = "healthy";
    public PythonToolingStatus Tooling { get; init; } = new();
    public PythonDoctorWorkspaceInfo Workspace { get; init; } = new();
    public IReadOnlyList<string> Recommendations { get; init; } = [];
    public IReadOnlyList<string> SummaryLines { get; init; } = [];
}

public static class PythonToolingDetector
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(4000);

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

    /// <summary>First trimmed stdout line of <c>exe args</c>; null on failure (TS <c>safeExecFirstLine</c>).</summary>
    public static async Task<string?> SafeExecFirstLineAsync(string exe, IReadOnlyList<string> args, CancellationToken cancellation)
    {
        var result = await ProcessRunner.RunAsync(exe, args, timeout: ProbeTimeout, cancellation: cancellation).ConfigureAwait(false);
        if (!result.Ok) return null;
        string output = result.Stdout.Trim();
        int nl = output.IndexOf('\n', StringComparison.Ordinal);
        string first = (nl >= 0 ? output[..nl] : output).TrimEnd('\r').Trim();
        return first.Length > 0 ? first : null;
    }

    private static string[] ExeNames(string baseName) =>
        OperatingSystem.IsWindows() ? [$"{baseName}.exe", $"{baseName}.cmd", baseName] : [baseName];

    private static IReadOnlyList<string> CandidateVenvBinDirs(PythonInterpreterInfo? active)
    {
        if (active is null || !active.IsVirtualEnv)
            return [];

        var dirs = new List<string>(3);
        void AddDir(string? dir)
        {
            if (!string.IsNullOrEmpty(dir) && !dirs.Contains(dir, StringComparer.Ordinal))
                dirs.Add(dir);
        }

        if (!string.IsNullOrEmpty(active.Path))
            AddDir(Path.GetDirectoryName(active.Path));
        if (!string.IsNullOrEmpty(active.EnvDir))
        {
            AddDir(Path.Join(active.EnvDir, OperatingSystem.IsWindows() ? "Scripts" : "bin"));
            AddDir(Path.Join(active.EnvDir, OperatingSystem.IsWindows() ? "bin" : "Scripts"));
        }
        return dirs;
    }

    /// <summary>
    /// Resolves <c>pyright-langserver</c> without spawning a probe process: configured <c>awacode.python.server.path</c>,
    /// then active virtual environment (<c>bin/pyright-langserver</c> or <c>Scripts/pyright-langserver.exe</c>),
    /// then <c>PATH</c>, then <c>~/.awacode/tools/pyright-langserver</c>.
    /// </summary>
    public static (string? Path, string Source) ResolvePyrightPath(
        PythonExtensionSettings? settings,
        PythonWorkspaceSnapshot? workspace,
        Func<string, bool>? isFile = null,
        Func<IReadOnlyList<string>, string?>? searchPath = null,
        string? homeDirectory = null)
    {
        isFile ??= FileSystem.IsFile;
        searchPath ??= ProcessRunner.SearchPath;

        if (settings?.ServerPath?.Trim() is { Length: > 0 } configured && Path.IsPathFullyQualified(configured))
        {
            string abs = Path.GetFullPath(configured);
            if (isFile(abs))
                return (abs, "config");
        }

        string[] names = ExeNames("pyright-langserver");
        string[] scriptsNames = OperatingSystem.IsWindows()
            ? names
            : ["pyright-langserver", "pyright-langserver.exe", "pyright-langserver.cmd"];

        foreach (string dir in CandidateVenvBinDirs(workspace?.ActiveInterpreter))
        {
            bool isScriptsDir = string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(dir)), "Scripts", StringComparison.OrdinalIgnoreCase);
            foreach (string name in isScriptsDir ? scriptsNames : names)
            {
                string candidate = Path.Join(dir, name);
                if (isFile(candidate))
                    return (Path.GetFullPath(candidate), "active-venv");
            }
        }

        if (searchPath(names) is { Length: > 0 } fromPath)
            return (Path.GetFullPath(fromPath), "path");

        string home = homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0)
        {
            foreach (string name in names)
            {
                string candidate = Path.Join(home, ".awacode", "tools", "pyright-langserver", name);
                if (isFile(candidate))
                    return (Path.GetFullPath(candidate), "awacode-tools");
            }
        }

        return (null, "not-found");
    }

    public sealed record CliToolOptions
    {
        public string? ConfiguredPath { get; init; }
        public string? VenvBinDir { get; init; }
        public bool CheckAwaTools { get; init; }
        public string? HomeDirectory { get; init; }
    }

    public static async Task<DetectedPythonTool> DetectCliToolAsync(
        string baseName,
        IReadOnlyList<string> versionArgs,
        CliToolOptions? options,
        CancellationToken cancellation)
    {
        // Configured paths must be absolute: a relative path is never resolved against the host's working directory.
        if (options?.ConfiguredPath?.Trim() is { Length: > 0 } configured && Path.IsPathFullyQualified(configured))
        {
            string abs = Path.GetFullPath(configured);
            if (FileSystem.IsFile(abs))
            {
                return new DetectedPythonTool
                {
                    Available = true,
                    Path = abs,
                    Version = await SafeExecFirstLineAsync(abs, versionArgs, cancellation).ConfigureAwait(true),
                    Source = "config",
                };
            }
        }

        var names = ExeNames(baseName);
        if (!string.IsNullOrEmpty(options?.VenvBinDir))
        {
            foreach (var name in names)
            {
                string venvCandidate = Path.Join(options.VenvBinDir, name);
                if (FileSystem.IsFile(venvCandidate))
                {
                    return new DetectedPythonTool
                    {
                        Available = true,
                        Path = venvCandidate,
                        Version = await SafeExecFirstLineAsync(venvCandidate, versionArgs, cancellation).ConfigureAwait(true),
                        Source = "active-venv",
                    };
                }
            }
        }

        if (ProcessRunner.SearchPath(names) is { } fromPath)
        {
            return new DetectedPythonTool
            {
                Available = true,
                Path = fromPath,
                Version = await SafeExecFirstLineAsync(fromPath, versionArgs, cancellation).ConfigureAwait(true),
                Source = "path",
            };
        }

        if (options?.CheckAwaTools == true)
        {
            string home = options.HomeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length > 0)
            {
                foreach (var name in names)
                {
                    string candidate = Path.Join(home, ".awacode", "tools", baseName, name);
                    if (FileSystem.IsFile(candidate))
                    {
                        return new DetectedPythonTool
                        {
                            Available = true,
                            Path = candidate,
                            Version = await SafeExecFirstLineAsync(candidate, versionArgs, cancellation).ConfigureAwait(true),
                            Source = "awacode-tools",
                        };
                    }
                }
            }
        }

        return DetectedPythonTool.NotFound;
    }

    public static async Task<DetectedPythonTool> DetectPythonModuleAsync(string? pythonPath, string moduleName, CancellationToken cancellation)
    {
        if (string.IsNullOrEmpty(pythonPath) || !FileSystem.IsFile(pythonPath))
            return DetectedPythonTool.NotFound;
        string? output = await SafeExecFirstLineAsync(pythonPath, [
            "-c",
            $"import {moduleName}; print(getattr({moduleName}, '__version__', 'installed'))",
        ], cancellation).ConfigureAwait(true);
        return output is not null
            ? new DetectedPythonTool { Available = true, Path = pythonPath, Version = output, Source = "python-module" }
            : DetectedPythonTool.NotFound;
    }

    public static async Task<PythonToolingStatus> DetectPythonToolingAsync(
        PythonExtensionSettings? settings,
        PythonWorkspaceSnapshot? workspace,
        CancellationToken cancellation = default)
    {
        var active = workspace?.ActiveInterpreter;
        string? activeExe = !string.IsNullOrEmpty(active?.Path) && FileSystem.IsFile(active.Path) ? active.Path : null;
        DetectedPythonTool systemPython;
        if (activeExe is not null)
        {
            systemPython = new DetectedPythonTool
            {
                Available = true,
                Path = activeExe,
                Version = active!.Version ?? await SafeExecFirstLineAsync(activeExe, ["--version"], cancellation).ConfigureAwait(true),
                Source = active.IsVirtualEnv ? "active-venv" : "path",
            };
        }
        else
        {
            string? configuredPath = settings?.DefaultInterpreterPath is { Length: > 0 } cfg &&
                cfg is not ("python3" or "python")
                ? cfg
                : null;
            systemPython = await DetectCliToolAsync("python3", ["--version"], new CliToolOptions
            {
                ConfiguredPath = configuredPath,
            }, cancellation).ConfigureAwait(true);
            if (!systemPython.Available)
            {
                systemPython = await DetectCliToolAsync("python", ["--version"], null, cancellation).ConfigureAwait(true);
            }
        }

        string? venvBinDir = active?.IsVirtualEnv == true && activeExe is not null ? Path.GetDirectoryName(activeExe) : null;

        var pyright = await DetectCliToolAsync("pyright-langserver", ["--version"], new CliToolOptions
        {
            ConfiguredPath = settings?.ServerPath,
            VenvBinDir = venvBinDir,
            CheckAwaTools = true,
        }, cancellation).ConfigureAwait(true);

        var pytestCli = await DetectCliToolAsync("pytest", ["--version"], new CliToolOptions { VenvBinDir = venvBinDir }, cancellation).ConfigureAwait(true);
        var pytest = pytestCli.Available ? pytestCli : await DetectPythonModuleAsync(systemPython.Path, "pytest", cancellation).ConfigureAwait(true);
        var debugpy = await DetectPythonModuleAsync(systemPython.Path, "debugpy", cancellation).ConfigureAwait(true);
        var ruff = await DetectCliToolAsync("ruff", ["--version"], new CliToolOptions { VenvBinDir = venvBinDir }, cancellation).ConfigureAwait(true);
        var black = await DetectCliToolAsync("black", ["--version"], new CliToolOptions { VenvBinDir = venvBinDir }, cancellation).ConfigureAwait(true);

        bool venvActive = active?.IsVirtualEnv == true;
        return new PythonToolingStatus
        {
            Platform = NodePlatform,
            Arch = NodeArch,
            Python = systemPython,
            ActiveVenv = new ActiveVenvInfo(venvActive, venvActive ? active!.EnvName : null, venvActive ? active!.EnvDir : null),
            Pyright = pyright,
            Debugpy = debugpy,
            Pytest = pytest,
            Ruff = ruff,
            Black = black,
        };
    }

    private static string Describe(DetectedPythonTool tool) =>
        tool.Available ? $"{tool.Version ?? "ok"} ({tool.Path})" : "not found";

    public static PythonDoctorReport BuildPythonDoctorReport(PythonToolingStatus tooling, PythonWorkspaceSnapshot? workspace)
    {
        var recommendations = new List<string>();

        if (!tooling.Python.Available)
            recommendations.Add("Install Python 3.12+ (https://www.python.org) or configure awacode.python.defaultInterpreterPath.");
        if (!tooling.ActiveVenv.Active)
            recommendations.Add("Create a project virtual environment (`.venv`) via \"Create Virtual Environment\" to isolate dependencies.");
        if (!tooling.Pyright.Available)
            recommendations.Add("Install `pyright` (`npm i -g pyright` or `pip install pyright`) so `pyright-langserver --stdio` provides full LSP IntelliSense.");
        if (!tooling.Pytest.Available)
            recommendations.Add("Install `pytest` (`pip install pytest`) for rich test discovery & execution.");
        if (!tooling.Debugpy.Available)
            recommendations.Add("Install `debugpy` (`pip install debugpy`) to enable `awa-debugpy` interactive debugging.");
        if (!tooling.Ruff.Available && !tooling.Black.Available)
            recommendations.Add("Install `ruff` (`pip install ruff`) or `black` for fast linting and formatting.");

        string health = !tooling.Python.Available
            ? "missing-python"
            : (!tooling.Pyright.Available || !tooling.Pytest.Available) ? "degraded" : "healthy";

        var summaryLines = new List<string>
        {
            $"AwA Python Doctor — status: {health.ToUpperInvariant()} ({tooling.Platform}/{tooling.Arch})",
            $"  python: {Describe(tooling.Python)}",
            $"  active venv: {(tooling.ActiveVenv.Active ? $"{tooling.ActiveVenv.Name} ({tooling.ActiveVenv.Path})" : "none (using system interpreter)")}",
            $"  pyright-langserver: {Describe(tooling.Pyright)}",
            $"  debugpy: {Describe(tooling.Debugpy)}",
            $"  pytest: {Describe(tooling.Pytest)}",
            $"  ruff: {Describe(tooling.Ruff)}",
            $"  black: {Describe(tooling.Black)}",
            $"  workspace: {workspace?.Interpreters.Count ?? 0} interpreter(s), {workspace?.Dependencies.Count ?? 0} dependency(ies), pyproject={(workspace?.Pyproject is not null ? "yes" : "no")}",
        };

        if (recommendations.Count > 0)
        {
            summaryLines.Add("Recommendations:");
            foreach (var rec in recommendations)
                summaryLines.Add($"  - {rec}");
        }

        return new PythonDoctorReport
        {
            Health = health,
            Tooling = tooling,
            Workspace = new PythonDoctorWorkspaceInfo
            {
                Roots = workspace?.Roots ?? [],
                InterpreterCount = workspace?.Interpreters.Count ?? 0,
                ActiveInterpreter = workspace?.ActiveInterpreter?.Path,
                DependencyCount = workspace?.Dependencies.Count ?? 0,
                HasPyproject = workspace?.Pyproject is not null,
                RequirementFiles = workspace?.RequirementFiles.Count ?? 0,
            },
            Recommendations = recommendations,
            SummaryLines = summaryLines,
        };
    }
}
