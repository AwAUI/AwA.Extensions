// Port of src/env/pythonEnvironmentDetector.ts: Python Virtual Environment & Interpreter Detector + pyproject.toml /
// requirements.txt parser (read-only scanning, workspaceState active interpreter persistence).

using System.Text.RegularExpressions;

namespace AwaPython;

/// <summary>A discovered interpreter. <see cref="Kind"/>: <c>venv</c> | <c>conda</c> | <c>pyenv</c> | <c>uv</c> | <c>configured</c> | <c>system</c>.</summary>
public sealed record PythonInterpreterInfo
{
    public required string Id { get; init; }
    public required string Path { get; init; }
    public required string EnvName { get; init; }
    public string? EnvDir { get; init; }
    public required string Kind { get; init; }
    public string? Version { get; init; }
    public required string DisplayLabel { get; init; }
    public bool IsVirtualEnv { get; init; }
}

public sealed record PythonDependencyInfo
{
    public required string Name { get; init; }
    public required string Specifier { get; init; }
    public IReadOnlyList<string> Extras { get; init; } = [];
    public required string Group { get; init; }
    public required string SourceFile { get; init; }
}

public sealed record ParsedPyprojectToml
{
    public required string FilePath { get; init; }
    public string? ProjectName { get; init; }
    public string? Version { get; init; }
    public string? RequiresPython { get; init; }
    public IReadOnlyList<PythonDependencyInfo> Dependencies { get; init; } = [];
    /// <summary>Groups in declaration order (a JS object keyed by group name).</summary>
    public IReadOnlyList<KeyValuePair<string, IReadOnlyList<PythonDependencyInfo>>> OptionalDependencies { get; init; } = [];
    public IReadOnlyList<string> PytestAddopts { get; init; } = [];
    public IReadOnlyList<string> PytestTestpaths { get; init; } = [];
    public string? PyrightTypeCheckingMode { get; init; }
}

public sealed record PyvenvCfg(string? Version, string? Prompt, string? Home);

public sealed record PythonWorkspaceSnapshot
{
    public IReadOnlyList<string> Roots { get; init; } = [];
    public IReadOnlyList<PythonInterpreterInfo> Interpreters { get; init; } = [];
    public PythonInterpreterInfo? ActiveInterpreter { get; init; }
    public ParsedPyprojectToml? Pyproject { get; init; }
    public IReadOnlyList<string> RequirementFiles { get; init; } = [];
    public IReadOnlyList<PythonDependencyInfo> Dependencies { get; init; } = [];
    public bool HasPyrightConfig { get; init; }
    public bool HasPytestIni { get; init; }
}

public sealed record InterpreterDetectionOptions
{
    public string? DefaultInterpreterPath { get; init; }
    public bool ProbeSystem { get; init; } = true;
    /// <summary>Environment lookups (tests override them); defaults to the process environment.</summary>
    public Func<string, string?> GetEnvironmentVariable { get; init; } = Environment.GetEnvironmentVariable;
    /// <summary>Home directory for pyenv / uv lookups; defaults to the user profile.</summary>
    public string? HomeDirectory { get; init; }
}

public sealed record WorkspaceScanOptions
{
    public IStateStore? WorkspaceState { get; init; }
    public string? DefaultInterpreterPath { get; init; }
}

public static partial class PythonEnvironmentDetector
{
    public const string StateActiveInterpreter = "awacode.python.activeInterpreterPath";

    private static readonly TimeSpan VersionProbeTimeout = TimeSpan.FromMilliseconds(3000);

    [GeneratedRegex(@"\s+#.*\z")]
    private static partial Regex TrailingCommentRegex();

    [GeneratedRegex(@"^-e\s+")]
    private static partial Regex EditablePrefixRegex();

    [GeneratedRegex(@"^([A-Za-z0-9_.-]+)(?:\[([^\]]+)\])?\s*(.*)\z")]
    private static partial Regex Pep508Regex();

    [GeneratedRegex(@"""((?:\\.|[^""\\])*)""|'((?:\\.|[^'\\])*)'")]
    private static partial Regex TomlQuotedStringRegex();

    [GeneratedRegex(@"^\[([^\]]+)\]\z")]
    private static partial Regex TomlHeaderRegex();

    [GeneratedRegex(@"^['""]|['""]\z")]
    private static partial Regex EdgeQuotesRegex();

    [GeneratedRegex(@"#.*\z")]
    private static partial Regex HashCommentRegex();

    [GeneratedRegex(@"^[""']([\s\S]*)[""']\z")]
    private static partial Regex UnquoteRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^\s*([A-Za-z0-9_.-]+)\s*=\s*(.+?)\s*\z")]
    private static partial Regex CfgLineRegex();

    [GeneratedRegex(@"([0-9]+\.[0-9]+(?:\.[0-9]+)?)")]
    private static partial Regex VersionNumberRegex();

    [GeneratedRegex(@"Python\s+([0-9]+\.[0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex PythonVersionRegex();

    [GeneratedRegex(@"^[0-9]+\.[0-9]+")]
    private static partial Regex LeadingVersionRegex();

    [GeneratedRegex(@"([0-9]+\.[0-9]+\.[0-9]+)")]
    private static partial Regex FullVersionRegex();

    internal static string[] SplitLines(string raw) => raw.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    public static PythonDependencyInfo? ParseRequirementSpec(string rawLine, string group, string sourceFile)
    {
        string noComment = TrailingCommentRegex().Replace(rawLine, "", 1).Trim();
        if (noComment.Length == 0 || noComment.StartsWith('#')) return null;
        if (noComment.StartsWith("-r ", StringComparison.Ordinal) || noComment.StartsWith("--requirement", StringComparison.Ordinal) ||
            noComment.StartsWith("-c ", StringComparison.Ordinal) || noComment.StartsWith("--", StringComparison.Ordinal))
        {
            return null;
        }
        string cleaned = EditablePrefixRegex().Replace(noComment, "", 1).Trim();
        // Split optional environment marker `; python_version >= "3.11"`
        string trimmedPkg = cleaned.Split(';')[0].Trim();
        if (trimmedPkg.Length == 0) return null;

        // Match PEP 508: name[extra1,extra2] specifier
        var m = Pep508Regex().Match(trimmedPkg);
        if (!m.Success) return null;

        var extras = m.Groups[2].Success
            ? m.Groups[2].Value.Split(',').Select(static s => s.Trim()).Where(static s => s.Length > 0).ToArray()
            : [];
        return new PythonDependencyInfo
        {
            Name = m.Groups[1].Value,
            Specifier = m.Groups[3].Value.Trim(),
            Extras = extras,
            Group = group,
            SourceFile = sourceFile,
        };
    }

    public static IReadOnlyList<PythonDependencyInfo> ParseRequirementsTxt(string raw, string filePath, string group = "requirements")
    {
        var deps = new List<PythonDependencyInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in SplitLines(raw))
        {
            if (ParseRequirementSpec(line, group, filePath) is { } parsed && seen.Add($"{parsed.Name.ToLowerInvariant()}::{parsed.Group}"))
                deps.Add(parsed);
        }
        return deps;
    }

    private static List<string> ExtractTomlQuotedStrings(string rawArray)
    {
        var output = new List<string>();
        foreach (Match m in TomlQuotedStringRegex().Matches(rawArray))
            output.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : "");
        return output;
    }

    private static int Count(string text, char c)
    {
        int n = 0;
        foreach (char ch in text)
        {
            if (ch == c) n++;
        }
        return n;
    }

    /// <summary>Lightweight TOML subset parser for PEP 621 / Poetry / Pytest / Pyright pyproject.toml.</summary>
    public static ParsedPyprojectToml ParsePyprojectToml(string raw, string filePath)
    {
        string absPath = Path.GetFullPath(filePath);
        var lines = SplitLines(raw);

        string section = "";
        string? projectName = null;
        string? version = null;
        string? requiresPython = null;
        var dependencies = new List<PythonDependencyInfo>();
        var optionalDependencies = new OrderedDictionary<string, IReadOnlyList<PythonDependencyInfo>>(StringComparer.Ordinal);
        var pytestAddopts = new List<string>();
        var pytestTestpaths = new List<string>();
        string? pyrightTypeCheckingMode = null;

        static string Unquote(string val)
        {
            var m = UnquoteRegex().Match(val);
            return m.Success ? m.Groups[1].Value : val;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            var headerMatch = TomlHeaderRegex().Match(trimmed);
            if (headerMatch.Success)
            {
                section = headerMatch.Groups[1].Value.Trim();
                continue;
            }

            // Accumulate multi-line array values `key = [ ... ]`
            int eqIdx = trimmed.IndexOf('=', StringComparison.Ordinal);
            if (eqIdx < 0) continue;
            string key = EdgeQuotesRegex().Replace(trimmed[..eqIdx].Trim(), "");
            string valuePart = trimmed[(eqIdx + 1)..].Trim();

            if (valuePart.StartsWith('['))
            {
                int bracketBalance = Count(valuePart, '[') - Count(valuePart, ']');
                while (bracketBalance > 0 && i + 1 < lines.Length)
                {
                    i++;
                    string next = HashCommentRegex().Replace(lines[i], "", 1);
                    valuePart += "\n" + next;
                    bracketBalance += Count(next, '[') - Count(next, ']');
                }
            }
            else
            {
                valuePart = TrailingCommentRegex().Replace(valuePart, "", 1).Trim();
            }

            if (section == "project")
            {
                if (key == "name") projectName = Unquote(valuePart);
                else if (key == "version") version = Unquote(valuePart);
                else if (key == "requires-python") requiresPython = Unquote(valuePart);
                else if (key == "dependencies" && valuePart.StartsWith('['))
                {
                    foreach (var item in ExtractTomlQuotedStrings(valuePart))
                    {
                        if (ParseRequirementSpec(item, "main", absPath) is { } parsed) dependencies.Add(parsed);
                    }
                }
            }
            else if (section == "project.optional-dependencies" && valuePart.StartsWith('['))
            {
                var groupList = new List<PythonDependencyInfo>();
                foreach (var item in ExtractTomlQuotedStrings(valuePart))
                {
                    if (ParseRequirementSpec(item, key, absPath) is { } parsed) groupList.Add(parsed);
                }
                optionalDependencies[key] = groupList;
            }
            else if (section == "tool.poetry")
            {
                if (key == "name" && string.IsNullOrEmpty(projectName)) projectName = Unquote(valuePart);
                else if (key == "version" && string.IsNullOrEmpty(version)) version = Unquote(valuePart);
            }
            else if (section == "tool.poetry.dependencies")
            {
                if (key.Equals("python", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(requiresPython)) requiresPython = Unquote(valuePart);
                }
                else
                {
                    dependencies.Add(new PythonDependencyInfo { Name = key, Specifier = Unquote(valuePart), Extras = [], Group = "poetry", SourceFile = absPath });
                }
            }
            else if (section == "tool.pytest.ini_options")
            {
                if (key == "addopts")
                    pytestAddopts.AddRange(WhitespaceRegex().Split(Unquote(valuePart)).Where(static s => s.Length > 0));
                else if (key == "testpaths" && valuePart.StartsWith('['))
                    pytestTestpaths.AddRange(ExtractTomlQuotedStrings(valuePart));
            }
            else if (section == "tool.pyright")
            {
                if (key == "typeCheckingMode")
                    pyrightTypeCheckingMode = Unquote(valuePart);
            }
        }

        return new ParsedPyprojectToml
        {
            FilePath = absPath,
            ProjectName = projectName,
            Version = version,
            RequiresPython = requiresPython,
            Dependencies = dependencies,
            OptionalDependencies = [.. optionalDependencies],
            PytestAddopts = pytestAddopts,
            PytestTestpaths = pytestTestpaths,
            PyrightTypeCheckingMode = pyrightTypeCheckingMode,
        };
    }

    public static PyvenvCfg ParsePyvenvCfg(string raw)
    {
        string? version = null;
        string? prompt = null;
        string? home = null;
        foreach (var line in SplitLines(raw))
        {
            var m = CfgLineRegex().Match(line);
            if (!m.Success) continue;
            string key = m.Groups[1].Value.ToLowerInvariant();
            string val = m.Groups[2].Value.Trim();
            if (key is "version" or "version_info")
            {
                var verMatch = VersionNumberRegex().Match(val);
                if (verMatch.Success && version is null) version = verMatch.Groups[1].Value;
            }
            else if (key == "prompt")
            {
                prompt = EdgeQuotesRegex().Replace(val, "");
            }
            else if (key == "home")
            {
                home = val;
            }
        }
        return new PyvenvCfg(version, prompt, home);
    }

    /// <summary><c>python --version</c>; null when the probe fails (stdout only, like <c>execFileSync</c>).</summary>
    public static async Task<string?> ProbePythonVersionAsync(string pythonPath, CancellationToken cancellation)
    {
        var result = await ProcessRunner.RunAsync(pythonPath, ["--version"], timeout: VersionProbeTimeout, cancellation: cancellation).ConfigureAwait(false);
        if (!result.Ok) return null;
        string output = result.Stdout.Trim();
        var m = PythonVersionRegex().Match(output);
        return m.Success ? m.Groups[1].Value : (output.Length > 0 ? output : null);
    }

    public static string? ResolveVenvPythonExecutable(string venvDir)
    {
        string[] candidates = OperatingSystem.IsWindows()
            ? [Path.Join(venvDir, "Scripts", "python.exe"), Path.Join(venvDir, "python.exe")]
            : [Path.Join(venvDir, "bin", "python3"), Path.Join(venvDir, "bin", "python")];
        foreach (var c in candidates)
        {
            if (FileSystem.IsFile(c)) return c;
        }
        return null;
    }

    public static async Task<PythonInterpreterInfo> MakeInterpreterEntryAsync(
        string pythonPath,
        string kind,
        string envName,
        string? envDir,
        string? knownVersion,
        CancellationToken cancellation)
    {
        string abs = Path.GetFullPath(pythonPath);
        string? version = knownVersion ?? await ProbePythonVersionAsync(abs, cancellation).ConfigureAwait(true);
        string shortVer = !string.IsNullOrEmpty(version) ? string.Join('.', version.Split('.').Take(3)) : "3.x";
        string displayLabel = envName.Length > 0 ? $"Python {shortVer} ({envName})" : $"Python {shortVer}";
        return new PythonInterpreterInfo
        {
            Id = $"{kind}:{abs}",
            Path = abs,
            EnvName = envName,
            EnvDir = envDir,
            Kind = kind,
            Version = version,
            DisplayLabel = displayLabel,
            IsVirtualEnv = kind is "venv" or "conda",
        };
    }

    private static string[] SortedEntries(string dir)
    {
        try
        {
            var names = Directory.GetFileSystemEntries(dir).Select(static p => Path.GetFileName(p)).ToArray();
            Array.Sort(names, StringComparer.Ordinal);
            return names;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static async Task<IReadOnlyList<PythonInterpreterInfo>> DetectPythonInterpretersAsync(
        IReadOnlyList<string> roots,
        InterpreterDetectionOptions? options = null,
        CancellationToken cancellation = default)
    {
        options ??= new InterpreterDetectionOptions();
        var env = options.GetEnvironmentVariable;
        var found = new List<PythonInterpreterInfo>();
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);

        void PushIfNew(PythonInterpreterInfo info)
        {
            if (seenPaths.Add(info.Path.ToLowerInvariant()))
                found.Add(info);
        }

        // 1. Workspace local virtual environments (.venv, venv, env, .env)
        string[] localVenvNames = [".venv", "venv", "env", ".env"];
        foreach (var root in roots)
        {
            string absRoot = Path.GetFullPath(root);
            foreach (var folderName in localVenvNames)
            {
                string venvDir = Path.Join(absRoot, folderName);
                if (!FileSystem.IsDir(venvDir)) continue;
                string? pyExe = ResolveVenvPythonExecutable(venvDir);
                string cfgPath = Path.Join(venvDir, "pyvenv.cfg");
                string? cfgVersion = null;
                string? cfgPrompt = null;
                if (FileSystem.IsFile(cfgPath) && FileSystem.TryReadText(cfgPath) is { } cfgText)
                {
                    var parsed = ParsePyvenvCfg(cfgText);
                    cfgVersion = parsed.Version;
                    cfgPrompt = parsed.Prompt;
                }
                string envName = !string.IsNullOrEmpty(cfgPrompt) ? cfgPrompt : folderName;
                if (pyExe is not null)
                {
                    PushIfNew(await MakeInterpreterEntryAsync(pyExe, "venv", envName, venvDir, cfgVersion, cancellation).ConfigureAwait(true));
                }
                else if (FileSystem.IsFile(cfgPath))
                {
                    // Synthetic or minimal venv layout with pyvenv.cfg present
                    string fallbackExe = Path.GetFullPath(OperatingSystem.IsWindows()
                        ? Path.Join(venvDir, "Scripts", "python.exe")
                        : Path.Join(venvDir, "bin", "python"));
                    PushIfNew(new PythonInterpreterInfo
                    {
                        Id = $"venv:{fallbackExe}",
                        Path = fallbackExe,
                        EnvName = envName,
                        EnvDir = venvDir,
                        Kind = "venv",
                        Version = cfgVersion,
                        DisplayLabel = $"Python {cfgVersion ?? "3.x"} ({envName})",
                        IsVirtualEnv = true,
                    });
                }
            }
        }

        // 2. Active VIRTUAL_ENV or CONDA_PREFIX environment variables
        if (env("VIRTUAL_ENV") is { Length: > 0 } virtualEnv && FileSystem.IsDir(virtualEnv) &&
            ResolveVenvPythonExecutable(virtualEnv) is { } venvExe)
        {
            PushIfNew(await MakeInterpreterEntryAsync(venvExe, "venv", Path.GetFileName(virtualEnv.TrimEnd('/', '\\')), virtualEnv, null, cancellation).ConfigureAwait(true));
        }
        if (env("CONDA_PREFIX") is { Length: > 0 } condaPrefix && FileSystem.IsDir(condaPrefix) &&
            ResolveVenvPythonExecutable(condaPrefix) is { } condaExe)
        {
            PushIfNew(await MakeInterpreterEntryAsync(condaExe, "conda", $"conda:{Path.GetFileName(condaPrefix.TrimEnd('/', '\\'))}", condaPrefix, null, cancellation).ConfigureAwait(true));
        }

        // 3. Configured defaultInterpreterPath (absolute paths only; bare names are resolved via PATH below)
        string? cfgInterp = options.DefaultInterpreterPath?.Trim();
        if (!string.IsNullOrEmpty(cfgInterp) && cfgInterp is not "python3" and not "python" &&
            Path.IsPathFullyQualified(cfgInterp) && FileSystem.IsFile(Path.GetFullPath(cfgInterp)))
        {
            PushIfNew(await MakeInterpreterEntryAsync(Path.GetFullPath(cfgInterp), "configured", "configured", null, null, cancellation).ConfigureAwait(true));
        }

        // 4. pyenv & uv standard home installations
        string home = options.HomeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string pyenvRoot = env("PYENV_ROOT") is { Length: > 0 } pr ? pr : Path.Join(home, ".pyenv");
        string pyenvVersionsDir = Path.Join(pyenvRoot, "versions");
        if (home.Length > 0 && FileSystem.IsDir(pyenvVersionsDir))
        {
            foreach (var ver in SortedEntries(pyenvVersionsDir))
            {
                string verDir = Path.Join(pyenvVersionsDir, ver);
                if (ResolveVenvPythonExecutable(verDir) is { } pyExe)
                    PushIfNew(await MakeInterpreterEntryAsync(pyExe, "pyenv", $"pyenv:{ver}", verDir, LeadingVersionRegex().IsMatch(ver) ? ver : null, cancellation).ConfigureAwait(true));
            }
        }

        string uvPythonDir = Path.Join(home, ".local", "share", "uv", "python");
        if (home.Length > 0 && FileSystem.IsDir(uvPythonDir))
        {
            foreach (var entry in SortedEntries(uvPythonDir))
            {
                string dir = Path.Join(uvPythonDir, entry);
                if (ResolveVenvPythonExecutable(dir) is { } pyExe)
                {
                    var verMatch = FullVersionRegex().Match(entry);
                    PushIfNew(await MakeInterpreterEntryAsync(pyExe, "uv", $"uv:{entry}", dir, verMatch.Success ? verMatch.Groups[1].Value : null, cancellation).ConfigureAwait(true));
                }
            }
        }

        // 5. System python3 / python on PATH
        if (options.ProbeSystem)
        {
            string[] names = OperatingSystem.IsWindows() ? ["python.exe", "python3.exe"] : ["python3", "python"];
            foreach (var dir in (env("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (dir.Length == 0 || !Path.IsPathFullyQualified(dir)) continue;
                foreach (var name in names)
                {
                    string candidate = Path.Join(dir, name);
                    if (FileSystem.IsFile(candidate))
                    {
                        PushIfNew(await MakeInterpreterEntryAsync(candidate, "system", "system", null, null, cancellation).ConfigureAwait(true));
                        break;
                    }
                }
            }
        }

        return found;
    }
}

/// <summary>Holds the latest workspace snapshot (port of <c>PythonWorkspaceModel</c>). Scans are serialized.</summary>
public sealed class PythonWorkspaceModel
{
    private readonly SemaphoreSlim scanGate = new(1, 1);
    private PythonWorkspaceSnapshot? snapshot;

    /// <summary>Detection options used by every scan (tests pin the environment / home directory).</summary>
    public InterpreterDetectionOptions DetectionOptions { get; init; } = new();

    public PythonWorkspaceSnapshot? GetSnapshot() => snapshot;

    public async Task<PythonWorkspaceSnapshot> ScanAsync(IReadOnlyList<string> roots, WorkspaceScanOptions? options = null, CancellationToken cancellation = default)
    {
        await scanGate.WaitAsync(cancellation).ConfigureAwait(true);
        try
        {
            return await ScanCoreAsync(roots, options, cancellation).ConfigureAwait(true);
        }
        finally
        {
            scanGate.Release();
        }
    }

    private async Task<PythonWorkspaceSnapshot> ScanCoreAsync(IReadOnlyList<string> roots, WorkspaceScanOptions? options, CancellationToken cancellation)
    {
        var normalizedRoots = roots.Select(static r => Path.GetFullPath(r)).Where(static r => Path.Exists(r)).ToList();
        var interpreters = (await PythonEnvironmentDetector.DetectPythonInterpretersAsync(
            normalizedRoots,
            DetectionOptions with { DefaultInterpreterPath = options?.DefaultInterpreterPath },
            cancellation).ConfigureAwait(true)).ToList();

        string? persistedPath = options?.WorkspaceState?.GetString(PythonEnvironmentDetector.StateActiveInterpreter);
        PythonInterpreterInfo? activeInterpreter = null;
        if (!string.IsNullOrEmpty(persistedPath) && Path.IsPathFullyQualified(persistedPath))
        {
            string resolvedPersisted = Path.GetFullPath(persistedPath);
            activeInterpreter = interpreters.FirstOrDefault(i => Path.GetFullPath(i.Path) == resolvedPersisted);
            if (activeInterpreter is null && FileSystem.IsFile(persistedPath))
            {
                activeInterpreter = await PythonEnvironmentDetector.MakeInterpreterEntryAsync(persistedPath, "configured", "selected", null, null, cancellation).ConfigureAwait(true);
                interpreters.Insert(0, activeInterpreter);
            }
        }
        activeInterpreter ??= interpreters.FirstOrDefault();

        ParsedPyprojectToml? pyproject = null;
        var requirementFiles = new List<string>();
        var allDependencies = new List<PythonDependencyInfo>();
        bool hasPyrightConfig = false;
        bool hasPytestIni = false;

        foreach (var root in normalizedRoots)
        {
            string pyprojPath = Path.Join(root, "pyproject.toml");
            if (pyproject is null && FileSystem.IsFile(pyprojPath) && FileSystem.TryReadText(pyprojPath) is { } pyprojText)
            {
                pyproject = PythonEnvironmentDetector.ParsePyprojectToml(pyprojText, pyprojPath);
                allDependencies.AddRange(pyproject.Dependencies);
                foreach (var (_, groupDeps) in pyproject.OptionalDependencies)
                    allDependencies.AddRange(groupDeps);
            }

            foreach (var reqName in (ReadOnlySpan<string>)["requirements.txt", "requirements-dev.txt", "requirements-test.txt"])
            {
                string reqPath = Path.Join(root, reqName);
                if (!FileSystem.IsFile(reqPath)) continue;
                requirementFiles.Add(reqPath);
                if (FileSystem.TryReadText(reqPath) is { } reqText)
                {
                    string group = reqName == "requirements.txt" ? "requirements" : reqName[..^".txt".Length];
                    allDependencies.AddRange(PythonEnvironmentDetector.ParseRequirementsTxt(reqText, reqPath, group));
                }
            }

            if (FileSystem.IsFile(Path.Join(root, "pyrightconfig.json"))) hasPyrightConfig = true;
            if (FileSystem.IsFile(Path.Join(root, "pytest.ini"))) hasPytestIni = true;
        }

        var snap = new PythonWorkspaceSnapshot
        {
            Roots = normalizedRoots,
            Interpreters = interpreters,
            ActiveInterpreter = activeInterpreter,
            Pyproject = pyproject,
            RequirementFiles = requirementFiles,
            Dependencies = allDependencies,
            HasPyrightConfig = hasPyrightConfig,
            HasPytestIni = hasPytestIni,
        };
        snapshot = snap;
        return snap;
    }
}
