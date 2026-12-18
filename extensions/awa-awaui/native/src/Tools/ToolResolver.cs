using System.Text.Json;

namespace AwaUiStudio.Tools;

/// <summary>File system and environment seen by <see cref="ToolResolver"/> (replaceable in tests).</summary>
public sealed class ToolEnvironment
{
    public static ToolEnvironment Default { get; } = new();

    public Func<string, string?> GetVariable { get; init; } = Environment.GetEnvironmentVariable;
    public Func<string, bool> FileExists { get; init; } = File.Exists;
    public Func<string, string?> ReadText { get; init; } = static path =>
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    };
    public Func<string, DateTime> LastWriteTimeUtc { get; init; } = File.GetLastWriteTimeUtc;
    public string HomeDirectory { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public bool IsWindows { get; init; } = OperatingSystem.IsWindows();
    public bool IsMacOS { get; init; } = OperatingSystem.IsMacOS();

    public string Executable(string name) => IsWindows ? name + ".exe" : name;
}

/// <summary>An executable plus the arguments that precede the caller's own (for example <c>dotnet awaui</c>).</summary>
public sealed record ToolCommand(string FileName, IReadOnlyList<string> PrefixArgs, string Source)
{
    public IReadOnlyList<string> With(params IEnumerable<string> args) => [.. PrefixArgs, .. args];

    public string Display => PrefixArgs.Count == 0 ? FileName : FileName + " " + string.Join(' ', PrefixArgs);
}

/// <summary>Where the AwAUI language server came from.</summary>
public enum LanguageServerSource
{
    Setting,
    Bundled,
    Repository,
}

/// <summary>
/// An absolute command line for awaui-lsp. AwA.Code never resolves language server commands via PATH, so a
/// framework-dependent <c>awaui-lsp.dll</c> runs through an absolute <c>dotnet</c>.
/// </summary>
public sealed record LanguageServerLaunch(string Command, IReadOnlyList<string> Args, string ServerPath, LanguageServerSource Source);

/// <summary>Finds dotnet, the awaui CLI and the AwAUI language server without running anything.</summary>
public static class ToolResolver
{
    private static readonly string[] LspFrameworks = ["net11.0", "net10.0"];
    private static readonly string[] LspConfigurations = ["Release", "Debug"];

    /// <summary>
    /// <paramref name="configured"/> (<c>awaui.dotnetPath</c>) → <c>DOTNET_HOST_PATH</c> → <c>DOTNET_ROOT</c> → the default
    /// install locations → <c>PATH</c>.
    /// </summary>
    public static string? FindDotnet(string? configured, ToolEnvironment env)
    {
        if (IsUsableFile(configured, env))
            return configured;

        string exe = env.Executable("dotnet");
        foreach (var candidate in DotnetCandidates(env, exe))
        {
            if (IsUsableFile(candidate, env))
                return candidate;
        }
        return FindOnPath(exe, env);
    }

    private static IEnumerable<string> DotnetCandidates(ToolEnvironment env, string exe)
    {
        if (env.GetVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath)
            yield return hostPath;
        foreach (var variable in (string[])["DOTNET_ROOT", "DOTNET_ROOT_ARM64", "DOTNET_ROOT_X64"])
        {
            if (env.GetVariable(variable) is { Length: > 0 } root)
                yield return Path.Combine(root, exe);
        }
        if (env.IsWindows)
        {
            if (env.GetVariable("ProgramFiles") is { Length: > 0 } programFiles)
                yield return Path.Combine(programFiles, "dotnet", exe);
            if (env.GetVariable("LOCALAPPDATA") is { Length: > 0 } local)
                yield return Path.Combine(local, "Microsoft", "dotnet", exe);
        }
        else
        {
            yield return "/usr/local/share/dotnet/" + exe;
            if (!env.IsMacOS)
            {
                yield return "/usr/share/dotnet/" + exe;
                yield return "/usr/lib/dotnet/" + exe;
            }
            else
            {
                yield return "/opt/homebrew/share/dotnet/" + exe;
            }
        }
        if (env.HomeDirectory.Length > 0)
            yield return Path.Combine(env.HomeDirectory, ".dotnet", exe);
    }

    /// <summary>
    /// <paramref name="configured"/> (<c>awaui.cliPath</c>) → the global tool in <c>~/.dotnet/tools</c> → <c>PATH</c> →
    /// a local tool manifest above <paramref name="workspaceRoot"/> (<c>dotnet awaui</c>).
    /// </summary>
    public static ToolCommand? FindCli(string? configured, string? workspaceRoot, string? dotnet, ToolEnvironment env)
    {
        if (IsUsableFile(configured, env))
            return new ToolCommand(configured!, [], "awaui.cliPath");

        string exe = env.Executable("awaui");
        if (env.HomeDirectory.Length > 0 && Path.Combine(env.HomeDirectory, ".dotnet", "tools", exe) is var global && env.FileExists(global))
            return new ToolCommand(global, [], "~/.dotnet/tools");
        if (FindOnPath(exe, env) is { } onPath)
            return new ToolCommand(onPath, [], "PATH");
        if (dotnet is not null && workspaceRoot is not null && FindLocalToolManifest(workspaceRoot, env) is { } manifest)
            return new ToolCommand(dotnet, ["awaui"], manifest);
        return null;
    }

    /// <summary>The nearest <c>.config/dotnet-tools.json</c> (or <c>dotnet-tools.json</c>) that lists the AwAUI CLI.</summary>
    public static string? FindLocalToolManifest(string start, ToolEnvironment env)
    {
        for (var dir = start; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            foreach (var candidate in (string[])[Path.Combine(dir, ".config", "dotnet-tools.json"), Path.Combine(dir, "dotnet-tools.json")])
            {
                if (env.FileExists(candidate) && ManifestListsAwaUi(env.ReadText(candidate)))
                    return candidate;
            }
        }
        return null;
    }

    private static bool ManifestListsAwaUi(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (!document.RootElement.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Object)
                return false;
            foreach (var tool in tools.EnumerateObject())
            {
                if (tool.Value.TryGetProperty("commands", out var commands) && commands.ValueKind == JsonValueKind.Array &&
                    commands.EnumerateArray().Any(static c => c.ValueKind == JsonValueKind.String && c.GetString() == "awaui"))
                {
                    return true;
                }
            }
        }
        catch (JsonException)
        {
        }
        return false;
    }

    /// <summary>
    /// <paramref name="configured"/> (<c>awaui.lsp.path</c>) → <c>server/</c> bundled in the extension → the newest dev build
    /// of <c>src/tools/AwAUI.LanguageServer</c> in an AwAUI checkout (<paramref name="repositories"/>).
    /// </summary>
    public static LanguageServerLaunch? FindLanguageServer(
        string? configured,
        string extensionPath,
        IEnumerable<string> repositories,
        string? dotnet,
        ToolEnvironment env)
    {
        if (IsUsableFile(configured, env) && Launch(configured!, LanguageServerSource.Setting, dotnet) is { } fromSetting)
            return fromSetting;

        foreach (var bundled in (string[])[Path.Combine(extensionPath, "server", "awaui-lsp.dll"), Path.Combine(extensionPath, "server", env.Executable("awaui-lsp"))])
        {
            if (env.FileExists(bundled) && Launch(bundled, LanguageServerSource.Bundled, dotnet) is { } launch)
                return launch;
        }

        string? newest = null;
        DateTime newestTime = DateTime.MinValue;
        foreach (var repository in repositories.Where(static r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.Ordinal))
        {
            foreach (var configuration in LspConfigurations)
            {
                foreach (var framework in LspFrameworks)
                {
                    var dll = Path.Combine(repository, "src", "tools", "AwAUI.LanguageServer", "bin", configuration, framework, "awaui-lsp.dll");
                    if (!env.FileExists(dll))
                        continue;
                    var time = env.LastWriteTimeUtc(dll);
                    if (newest is null || time > newestTime)
                    {
                        newest = dll;
                        newestTime = time;
                    }
                }
            }
        }
        return newest is null ? null : Launch(newest, LanguageServerSource.Repository, dotnet);
    }

    /// <summary>
    /// AwAUI checkouts worth probing for a dev build: <c>awaui.repoPath</c>, plus each workspace folder and its ancestors
    /// that contain <c>src/tools/AwAUI.LanguageServer</c> (working on AwAUI itself or one of its samples).
    /// </summary>
    public static IReadOnlyList<string> CandidateRepositories(string? configuredRepo, IEnumerable<string> workspaceRoots, Func<string, bool> directoryExists)
    {
        var result = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredRepo) && Path.IsPathFullyQualified(configuredRepo))
            result.Add(configuredRepo);
        foreach (var root in workspaceRoots)
        {
            for (var dir = root; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                if (directoryExists(Path.Combine(dir, "src", "tools", "AwAUI.LanguageServer")))
                {
                    result.Add(dir);
                    break;
                }
            }
        }
        return result;
    }

    private static LanguageServerLaunch? Launch(string server, LanguageServerSource source, string? dotnet)
    {
        if (server.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return dotnet is null ? null : new LanguageServerLaunch(dotnet, [server], server, source);
        return new LanguageServerLaunch(server, [], server, source);
    }

    public static string? FindOnPath(string executable, ToolEnvironment env)
    {
        if (env.GetVariable("PATH") is not { Length: > 0 } path)
            return null;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Path.IsPathFullyQualified(dir))
                continue; // Relative PATH entries would resolve against an arbitrary working directory.
            var candidate = Path.Combine(dir, executable);
            if (env.FileExists(candidate))
                return candidate;
        }
        return null;
    }

    private static bool IsUsableFile(string? path, ToolEnvironment env) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && env.FileExists(path);
}
