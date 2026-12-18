// Read-only TypeScript & Node.js tooling detector (node, npm/pnpm/yarn/bun, tsc, typescript-language-server).
// Never modifies global tools or user configuration. Port of src/server/tsToolingDetector.ts.

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace AwaTypeScript;

/// <summary><c>Source</c>: <c>config</c> | <c>workspace-node-modules</c> | <c>path</c> | <c>awacode-tools</c> | <c>not-found</c>.</summary>
public sealed record DetectedTsTool(bool Available, string? Path, string? Version, string Source)
{
    public static readonly DetectedTsTool NotFound = new(false, null, null, "not-found");

    public JsonObject ToJson() => new()
    {
        ["available"] = Available,
        ["path"] = Path,
        ["version"] = Version,
        ["source"] = Source,
    };
}

public sealed record TypeScriptToolingStatus(
    string Platform,
    string Arch,
    DetectedTsTool Node,
    DetectedTsTool Npm,
    DetectedTsTool Pnpm,
    DetectedTsTool Yarn,
    DetectedTsTool Bun,
    DetectedTsTool Tsc,
    DetectedTsTool LanguageServer)
{
    /// <summary><c>tooling[pm]</c> for a package manager id.</summary>
    public DetectedTsTool? ForPackageManager(string pm) => pm switch
    {
        "npm" => Npm,
        "pnpm" => Pnpm,
        "yarn" => Yarn,
        "bun" => Bun,
        _ => null,
    };

    public JsonObject ToJson() => new()
    {
        ["platform"] = Platform,
        ["arch"] = Arch,
        ["node"] = Node.ToJson(),
        ["npm"] = Npm.ToJson(),
        ["pnpm"] = Pnpm.ToJson(),
        ["yarn"] = Yarn.ToJson(),
        ["bun"] = Bun.ToJson(),
        ["tsc"] = Tsc.ToJson(),
        ["languageServer"] = LanguageServer.ToJson(),
    };
}

public sealed record DoctorWorkspaceSummary(
    IReadOnlyList<string> Roots,
    int PackageCount,
    int TsconfigCount,
    int ScriptCount,
    string PackageManager,
    string PackageManagerSource,
    string? TypescriptVersion)
{
    public JsonObject ToJson() => new()
    {
        ["roots"] = JsJson.StringArray(Roots),
        ["packageCount"] = PackageCount,
        ["tsconfigCount"] = TsconfigCount,
        ["scriptCount"] = ScriptCount,
        ["packageManager"] = PackageManager,
        ["packageManagerSource"] = PackageManagerSource,
        ["typescriptVersion"] = TypescriptVersion,
    };
}

/// <summary><c>Health</c>: <c>healthy</c> | <c>degraded</c> | <c>missing-runtime</c>.</summary>
public sealed record TypeScriptDoctorReport(
    string Health,
    TypeScriptToolingStatus Tooling,
    DoctorWorkspaceSummary Workspace,
    IReadOnlyList<string> Recommendations,
    IReadOnlyList<string> SummaryLines)
{
    public JsonObject ToJson() => new()
    {
        ["health"] = Health,
        ["tooling"] = Tooling.ToJson(),
        ["workspace"] = Workspace.ToJson(),
        ["recommendations"] = JsJson.StringArray(Recommendations),
        ["summaryLines"] = JsJson.StringArray(SummaryLines),
    };
}

public static class TsToolingDetector
{
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromMilliseconds(4000);

    /// <summary><c>process.platform</c>.</summary>
    public static string NodePlatform =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "win32"
        : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "darwin"
        : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "linux"
        : RuntimeInformation.IsOSPlatform(OSPlatform.FreeBSD) ? "freebsd"
        : RuntimeInformation.OSDescription.ToLowerInvariant();

    /// <summary><c>process.arch</c>.</summary>
    public static string NodeArch => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "ia32",
        Architecture.Arm64 => "arm64",
        Architecture.Arm => "arm",
        Architecture.LoongArch64 => "loong64",
        Architecture.RiscV64 => "riscv64",
        Architecture.S390x => "s390x",
        Architecture.Ppc64le => "ppc64",
        var other => other.ToString().ToLowerInvariant(),
    };

    /// <summary>True when <paramref name="path"/> is a Node.js script that must be launched via <c>node</c>.</summary>
    public static bool IsNodeScript(string path) =>
        path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Builds the process invocation for a detected TypeScript tool: <c>.js</c>/<c>.mjs</c>/<c>.cjs</c> entry points
    /// (such as Windows <c>tsdk/tsc.js</c>) are executed via <c>node</c>, while native/shim binaries run directly.
    /// </summary>
    public static (string Executable, IReadOnlyList<string> Args) BuildToolInvocation(
        string toolPath,
        IReadOnlyList<string> args,
        string? nodePath = null)
    {
        if (IsNodeScript(toolPath))
        {
            string node = !string.IsNullOrEmpty(nodePath) ? nodePath : "node";
            return (node, [toolPath, .. args]);
        }
        return (toolPath, args);
    }

    /// <summary>
    /// Resolves the <c>tsc</c> entry point from a configured <c>tsdk</c> directory. On Windows, never returns the
    /// extensionless POSIX script <c>../bin/tsc</c>; resolves <c>tsc.js</c> (run via <c>node</c>) or <c>tsc.cmd</c>.
    /// </summary>
    internal static string? ResolveTsdkTscPath(string tsdk, bool isWindows, Func<string, bool>? isFile = null)
    {
        isFile ??= ToolPaths.IsFile;
        if (isWindows)
        {
            string tscJs = NodePath.Resolve(Path.Join(tsdk, "tsc.js"));
            if (isFile(tscJs))
                return tscJs;
            string binCmd = NodePath.Resolve(Path.Join(tsdk, "..", "bin", "tsc.cmd"));
            if (isFile(binCmd))
                return binCmd;
            string dotBinCmd = NodePath.Resolve(Path.Join(tsdk, "..", "..", ".bin", "tsc.cmd"));
            if (isFile(dotBinCmd))
                return dotBinCmd;
            return null;
        }

        string unixBin = NodePath.Resolve(Path.Join(tsdk, "..", "bin", "tsc"));
        if (isFile(unixBin))
            return unixBin;
        string unixTscJs = NodePath.Resolve(Path.Join(tsdk, "tsc.js"));
        if (isFile(unixTscJs))
            return unixTscJs;
        return null;
    }

    /// <summary><c>safeVersionExec</c>: first non-empty output line of a successful run, else null.</summary>
    private static async Task<string?> SafeVersionExecAsync(string executable, IReadOnlyList<string> args, CancellationToken cancellation)
    {
        var (exe, runArgs) = BuildToolInvocation(executable, args);
        var result = await ProcessRunner.RunAsync(exe, runArgs, cwd: null, VersionTimeout, cancellation).ConfigureAwait(false);
        if (!result.Ok)
            return null;
        string trimmed = result.Stdout.Trim();
        int nl = trimmed.IndexOf('\n');
        string first = (nl >= 0 ? trimmed[..nl] : trimmed).Trim();
        return first.Length > 0 ? first : null;
    }

    private static (string? Path, string Source) ResolveBinaryPath(
        string baseName,
        string? configuredPath,
        IReadOnlyList<string>? workspaceRoots,
        bool checkAwaTools,
        Func<string, bool>? isFile = null,
        Func<IReadOnlyList<string>, string?>? searchPath = null,
        string? homeDirectory = null)
    {
        isFile ??= ToolPaths.IsFile;
        searchPath ??= ToolPaths.SearchPath;

        if (configuredPath is { Length: > 0 } && isFile(configuredPath))
            return (Path.GetFullPath(configuredPath), "config");

        var names = ToolPaths.ExeNames(baseName);
        if (workspaceRoots is not null)
        {
            foreach (string root in workspaceRoots)
            {
                foreach (string name in names)
                {
                    string localBin = Path.Join(NodePath.Resolve(root), "node_modules", ".bin", name);
                    if (isFile(localBin))
                        return (Path.GetFullPath(localBin), "workspace-node-modules");
                }
            }
        }

        if (searchPath(names) is { Length: > 0 } fromPath)
            return (Path.GetFullPath(fromPath), "path");

        if (checkAwaTools)
        {
            string home = homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home.Length > 0)
            {
                foreach (string name in names)
                {
                    string candidate = Path.Join(home, ".awacode", "tools", baseName, name);
                    if (isFile(candidate))
                        return (Path.GetFullPath(candidate), "awacode-tools");
                }
            }
        }

        return (null, "not-found");
    }

    /// <summary>
    /// Resolves <c>typescript-language-server</c> without spawning a probe process: configured
    /// <c>awacode.typescript.server.path</c>, workspace <c>node_modules/.bin</c>, <c>PATH</c>, then <c>~/.awacode/tools</c>.
    /// </summary>
    public static (string? Path, string Source) ResolveLanguageServerPath(
        TypeScriptExtensionSettings? settings,
        IReadOnlyList<string>? workspaceRoots,
        Func<string, bool>? isFile = null,
        Func<IReadOnlyList<string>, string?>? searchPath = null,
        string? homeDirectory = null)
    {
        workspaceRoots ??= [];
        string? serverPath = settings?.ServerPath is { Length: > 0 } sp ? NodePath.ResolveUserPath(sp, workspaceRoots) : null;
        return ResolveBinaryPath("typescript-language-server", serverPath, workspaceRoots, checkAwaTools: true, isFile, searchPath, homeDirectory);
    }

    /// <summary>Resolves a Node CLI tool (e.g. <c>tsx</c>, <c>ts-node</c>, <c>node</c>) from workspace <c>node_modules/.bin</c> then <c>PATH</c>.</summary>
    public static string? ResolveCliExecutable(
        string baseName,
        IReadOnlyList<string>? workspaceRoots = null,
        Func<string, bool>? isFile = null,
        Func<IReadOnlyList<string>, string?>? searchPath = null)
    {
        var (path, _) = ResolveBinaryPath(baseName, null, workspaceRoots, checkAwaTools: false, isFile, searchPath);
        return path;
    }

    private static async Task<DetectedTsTool> DetectBinaryAsync(
        string baseName,
        IReadOnlyList<string> versionArgs,
        string? configuredPath,
        IReadOnlyList<string>? workspaceRoots,
        bool checkAwaTools,
        CancellationToken cancellation)
    {
        var (path, source) = ResolveBinaryPath(baseName, configuredPath, workspaceRoots, checkAwaTools);
        if (path is null)
            return DetectedTsTool.NotFound;
        return new DetectedTsTool(true, path, await SafeVersionExecAsync(path, versionArgs, cancellation).ConfigureAwait(false), source);
    }

    /// <summary>
    /// Detects the TypeScript toolchain. <c>tsdk</c> and <c>server.path</c> are absolute or relative to the first workspace
    /// root. Version probes run concurrently.
    /// </summary>
    public static async Task<TypeScriptToolingStatus> DetectTypeScriptToolingAsync(
        TypeScriptExtensionSettings? settings,
        IReadOnlyList<string>? workspaceRoots,
        CancellationToken cancellation)
    {
        workspaceRoots ??= [];
        string? tsdkTscPath = null;
        if (settings?.Tsdk is { } tsdkRaw && NodePath.ResolveUserPath(tsdkRaw, workspaceRoots) is { } tsdk)
        {
            tsdkTscPath = ResolveTsdkTscPath(tsdk, ToolPaths.IsWindows);
        }
        string? serverPath = settings?.ServerPath is { } sp ? NodePath.ResolveUserPath(sp, workspaceRoots) : null;

        var node = DetectBinaryAsync("node", ["-v"], null, null, false, cancellation);
        var npm = DetectBinaryAsync("npm", ["-v"], null, null, false, cancellation);
        var pnpm = DetectBinaryAsync("pnpm", ["-v"], null, null, false, cancellation);
        var yarn = DetectBinaryAsync("yarn", ["-v"], null, null, false, cancellation);
        var bun = DetectBinaryAsync("bun", ["-v"], null, null, false, cancellation);
        var tsc = DetectBinaryAsync("tsc", ["-v"], tsdkTscPath, workspaceRoots, false, cancellation);
        var ls = DetectBinaryAsync("typescript-language-server", ["--version"], serverPath, workspaceRoots, true, cancellation);
        await Task.WhenAll(node, npm, pnpm, yarn, bun, tsc, ls).ConfigureAwait(false);

        return new TypeScriptToolingStatus(
            NodePlatform,
            NodeArch,
            await node,
            await npm,
            await pnpm,
            await yarn,
            await bun,
            await tsc,
            await ls);
    }

    private static string Describe(DetectedTsTool tool) =>
        tool.Available ? $"{tool.Version ?? "ok"} ({tool.Path})" : "not found";

    public static TypeScriptDoctorReport BuildTypeScriptDoctorReport(TypeScriptToolingStatus tooling, TsWorkspaceSnapshot? workspace)
    {
        var recommendations = new List<string>();

        if (!tooling.Node.Available)
            recommendations.Add("Install Node.js LTS (https://nodejs.org) so TypeScript tooling and scripts can run.");
        if (!tooling.Tsc.Available)
            recommendations.Add("Install TypeScript locally (`npm i -D typescript`) or globally (`npm i -g typescript`) to enable `tsc --noEmit`.");
        if (!tooling.LanguageServer.Available)
            recommendations.Add("Install `typescript-language-server` (`npm i -g typescript-language-server typescript`) for full LSP IntelliSense.");

        string pm = workspace?.PackageManager.PackageManager ?? "npm";
        if (tooling.ForPackageManager(pm) is { Available: false })
            recommendations.Add($"Detected package manager '{pm}' is not on PATH; install '{pm}' or switch awacode.typescript.packageManager.");

        string health = !tooling.Node.Available
            ? "missing-runtime"
            : (!tooling.LanguageServer.Available || !tooling.Tsc.Available)
                ? "degraded"
                : "healthy";

        int scriptCount = workspace?.Packages.Sum(static p => p.Scripts.Count) ?? 0;

        var summaryLines = new List<string>
        {
            $"AwA TypeScript Doctor — status: {health.ToUpperInvariant()} ({tooling.Platform}/{tooling.Arch})",
            $"  node: {Describe(tooling.Node)}",
            $"  npm: {Describe(tooling.Npm)}",
            $"  pnpm: {Describe(tooling.Pnpm)}",
            $"  yarn: {Describe(tooling.Yarn)}",
            $"  bun: {Describe(tooling.Bun)}",
            $"  tsc: {Describe(tooling.Tsc)}",
            $"  typescript-language-server: {Describe(tooling.LanguageServer)}",
            $"  workspace: {workspace?.Packages.Count ?? 0} package(s), {workspace?.Tsconfigs.Count ?? 0} tsconfig(s), {scriptCount} script(s), pm={pm} ({workspace?.PackageManager.Source ?? "default"})",
        };

        if (recommendations.Count > 0)
        {
            summaryLines.Add("Recommendations:");
            foreach (string rec in recommendations)
                summaryLines.Add($"  - {rec}");
        }

        return new TypeScriptDoctorReport(
            health,
            tooling,
            new DoctorWorkspaceSummary(
                workspace?.Roots ?? [],
                workspace?.Packages.Count ?? 0,
                workspace?.Tsconfigs.Count ?? 0,
                scriptCount,
                pm,
                workspace?.PackageManager.Source ?? "default",
                workspace?.TypescriptVersion ?? tooling.Tsc.Version),
            recommendations,
            summaryLines);
    }
}
