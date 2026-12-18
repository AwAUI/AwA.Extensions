// Workspace parser for package.json, tsconfig.json / jsconfig.json, lockfile package manager detection,
// and TypeScript version discovery. Port of src/workspace/packageWorkspace.ts.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AwaTypeScript;

/// <summary>One entry of <see cref="ParsedPackageJson.AllDependencies"/>; <c>Section</c> is the package.json field.</summary>
public sealed record PackageDependencyInfo(string Name, string Version, string Section)
{
    public JsonObject ToJson() => new() { ["name"] = Name, ["version"] = Version, ["section"] = Section };
}

/// <summary>An ordered string record (<c>Record&lt;string, string&gt;</c> with JavaScript key order).</summary>
public sealed class StringRecord : List<KeyValuePair<string, string>>
{
    public StringRecord()
    {
    }

    public StringRecord(IEnumerable<KeyValuePair<string, string>> items) : base(items)
    {
    }

    public string? this[string key]
    {
        get
        {
            foreach (var (k, v) in this)
            {
                if (k == key) return v;
            }
            return null;
        }
    }

    public bool ContainsKey(string key) => this[key] is not null;

    public IEnumerable<string> Keys => this.Select(static kv => kv.Key);

    public JsonObject ToJson() => JsJson.StringRecord(this);

    /// <summary><c>toStringRecord(obj)</c>: the string-valued properties of an object, else empty.</summary>
    public static StringRecord FromJson(JsonElement? obj)
    {
        var result = new StringRecord();
        if (obj is { ValueKind: JsonValueKind.Object } o)
        {
            foreach (var (k, v) in JsJson.Entries(o))
            {
                if (v.ValueKind == JsonValueKind.String)
                    result.Add(new(k, v.GetString()!));
            }
        }
        return result;
    }
}

public sealed class ParsedPackageJson
{
    public required string FilePath { get; init; }
    public required string DirPath { get; init; }
    public required string RelativeDir { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public bool Private { get; init; }
    /// <summary><c>module</c> | <c>commonjs</c> | <c>unspecified</c>.</summary>
    public string ModuleType { get; init; } = "unspecified";
    public string? PackageManagerField { get; init; }
    public StringRecord Scripts { get; init; } = [];
    public StringRecord Dependencies { get; init; } = [];
    public StringRecord DevDependencies { get; init; } = [];
    public StringRecord PeerDependencies { get; init; } = [];
    public StringRecord OptionalDependencies { get; init; } = [];
    public IReadOnlyList<PackageDependencyInfo> AllDependencies { get; init; } = [];
    public IReadOnlyList<string> Workspaces { get; init; } = [];
    public StringRecord Engines { get; init; } = [];
    public string? TsconfigPath { get; init; }
    public string? JsconfigPath { get; init; }

    public JsonObject ToJson() => new()
    {
        ["filePath"] = FilePath,
        ["dirPath"] = DirPath,
        ["relativeDir"] = RelativeDir,
        ["name"] = Name,
        ["version"] = Version,
        ["private"] = Private,
        ["moduleType"] = ModuleType,
        ["packageManagerField"] = PackageManagerField,
        ["scripts"] = Scripts.ToJson(),
        ["dependencies"] = Dependencies.ToJson(),
        ["devDependencies"] = DevDependencies.ToJson(),
        ["peerDependencies"] = PeerDependencies.ToJson(),
        ["optionalDependencies"] = OptionalDependencies.ToJson(),
        ["allDependencies"] = new JsonArray([.. AllDependencies.Select(static d => (JsonNode)d.ToJson())]),
        ["workspaces"] = JsJson.StringArray(Workspaces),
        ["engines"] = Engines.ToJson(),
        ["tsconfigPath"] = TsconfigPath,
        ["jsconfigPath"] = JsconfigPath,
    };

    /// <summary>
    /// Reads back the object <see cref="ToJson"/> produced (tree items pass their package as a command argument, like
    /// the TS tree nodes did). Null when <paramref name="json"/> has no <c>dirPath</c> / <c>filePath</c>.
    /// </summary>
    public static ParsedPackageJson? FromJson(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return null;
        string? filePath = JsJson.GetString(json, "filePath");
        string? dirPath = JsJson.GetString(json, "dirPath") ?? (filePath is null ? null : NodePath.Dirname(filePath));
        if (dirPath is null) return null;
        var allDeps = new List<PackageDependencyInfo>();
        if (JsJson.Get(json, "allDependencies") is { ValueKind: JsonValueKind.Array } arr)
        {
            foreach (var d in arr.EnumerateArray())
            {
                if (JsJson.GetString(d, "name") is { } n)
                    allDeps.Add(new PackageDependencyInfo(n, JsJson.GetString(d, "version") ?? "", JsJson.GetString(d, "section") ?? "dependencies"));
            }
        }
        var workspaces = new List<string>();
        if (JsJson.Get(json, "workspaces") is { ValueKind: JsonValueKind.Array } ws)
        {
            foreach (var w in ws.EnumerateArray())
            {
                if (w.ValueKind == JsonValueKind.String) workspaces.Add(w.GetString()!);
            }
        }
        return new ParsedPackageJson
        {
            FilePath = filePath ?? Path.Join(dirPath, "package.json"),
            DirPath = dirPath,
            RelativeDir = JsJson.GetString(json, "relativeDir") ?? ".",
            Name = JsJson.GetString(json, "name") ?? NodePath.Basename(dirPath),
            Version = JsJson.GetString(json, "version") ?? "0.0.0",
            Private = JsJson.Truthy(JsJson.Get(json, "private")),
            ModuleType = JsJson.GetString(json, "moduleType") ?? "unspecified",
            PackageManagerField = JsJson.GetString(json, "packageManagerField"),
            Scripts = StringRecord.FromJson(JsJson.Get(json, "scripts")),
            Dependencies = StringRecord.FromJson(JsJson.Get(json, "dependencies")),
            DevDependencies = StringRecord.FromJson(JsJson.Get(json, "devDependencies")),
            PeerDependencies = StringRecord.FromJson(JsJson.Get(json, "peerDependencies")),
            OptionalDependencies = StringRecord.FromJson(JsJson.Get(json, "optionalDependencies")),
            AllDependencies = allDeps,
            Workspaces = workspaces,
            Engines = StringRecord.FromJson(JsJson.Get(json, "engines")),
            TsconfigPath = JsJson.GetString(json, "tsconfigPath"),
            JsconfigPath = JsJson.GetString(json, "jsconfigPath"),
        };
    }
}

public sealed class ParsedTsConfig
{
    public required string FilePath { get; init; }
    public required string DirPath { get; init; }
    /// <summary>A string, a string array or null (TS <c>string | string[] | null</c>).</summary>
    public JsonNode? Extends { get; init; }
    /// <summary>The raw <c>compilerOptions</c> object.</summary>
    public JsonObject CompilerOptions { get; init; } = [];
    public IReadOnlyList<string> Include { get; init; } = [];
    public IReadOnlyList<string> Exclude { get; init; } = [];
    public IReadOnlyList<string> References { get; init; } = [];

    public JsonObject ToJson() => new()
    {
        ["filePath"] = FilePath,
        ["dirPath"] = DirPath,
        ["extends"] = Extends?.DeepClone(),
        ["compilerOptions"] = CompilerOptions.DeepClone(),
        ["include"] = JsJson.StringArray(Include),
        ["exclude"] = JsJson.StringArray(Exclude),
        ["references"] = JsJson.StringArray(References),
    };
}

/// <summary><c>Source</c>: <c>setting</c> | <c>lockfile</c> | <c>packageManager-field</c> | <c>default</c>.</summary>
public sealed record LockfileDetection(string PackageManager, string Source, string? LockfilePath)
{
    public JsonObject ToJson() => new()
    {
        ["packageManager"] = PackageManager,
        ["source"] = Source,
        ["lockfilePath"] = LockfilePath,
    };
}

public sealed class TsWorkspaceSnapshot
{
    public IReadOnlyList<string> Roots { get; init; } = [];
    public IReadOnlyList<ParsedPackageJson> Packages { get; init; } = [];
    public IReadOnlyList<ParsedTsConfig> Tsconfigs { get; init; } = [];
    public required LockfileDetection PackageManager { get; init; }
    public string? TypescriptVersion { get; init; }
    /// <summary><c>tsdk</c> | <c>local-node-modules</c> | <c>package-json</c> | <c>none</c>.</summary>
    public string TypescriptSource { get; init; } = "none";

    public JsonObject ToJson() => new()
    {
        ["roots"] = JsJson.StringArray(Roots),
        ["packages"] = new JsonArray([.. Packages.Select(static p => (JsonNode)p.ToJson())]),
        ["tsconfigs"] = new JsonArray([.. Tsconfigs.Select(static t => (JsonNode)t.ToJson())]),
        ["packageManager"] = PackageManager.ToJson(),
        ["typescriptVersion"] = TypescriptVersion,
        ["typescriptSource"] = TypescriptSource,
    };
}

public sealed record WorkspaceScanOptions
{
    public string PackageManagerSetting { get; init; } = "auto";
    public string? Tsdk { get; init; }
    public int MaxDepth { get; init; } = 3;
}

public static partial class PackageWorkspace
{
    private static readonly HashSet<string> SkipDirs = new(StringComparer.Ordinal)
    {
        "node_modules", ".git", ".hg", ".svn", "dist", "build", "out", ".next", ".nuxt", ".turbo", ".cache",
        "coverage", "__pycache__", ".venv", "artifacts",
    };

    /// <summary>Strips single-line comments, block comments, and trailing commas for JSONC (tsconfig.json / jsconfig.json).</summary>
    public static string StripJsonCommentsAndTrailingCommas(string raw)
    {
        var outSb = new StringBuilder(raw.Length);
        int i = 0;
        int len = raw.Length;
        bool inString = false;
        while (i < len)
        {
            char ch = raw[i];
            if (inString)
            {
                outSb.Append(ch);
                if (ch == '\\' && i + 1 < len)
                {
                    outSb.Append(raw[i + 1]);
                    i += 2;
                    continue;
                }
                if (ch == '"')
                    inString = false;
                i++;
                continue;
            }
            if (ch == '"')
            {
                inString = true;
                outSb.Append(ch);
                i++;
                continue;
            }
            if (ch == '/' && i + 1 < len && raw[i + 1] == '/')
            {
                i += 2;
                while (i < len && raw[i] != '\n') i++;
                continue;
            }
            if (ch == '/' && i + 1 < len && raw[i + 1] == '*')
            {
                i += 2;
                while (i < len && !(raw[i] == '*' && i + 1 < len && raw[i + 1] == '/')) i++;
                i = Math.Min(len, i + 2);
                continue;
            }
            outSb.Append(ch);
            i++;
        }

        // Remove trailing commas before } or ] outside strings
        string o = outSb.ToString();
        var cleaned = new StringBuilder(o.Length);
        inString = false;
        for (int k = 0; k < o.Length; k++)
        {
            char c = o[k];
            if (inString)
            {
                cleaned.Append(c);
                if (c == '\\' && k + 1 < o.Length)
                {
                    cleaned.Append(o[k + 1]);
                    k++;
                    continue;
                }
                if (c == '"') inString = false;
                continue;
            }
            if (c == '"')
            {
                inString = true;
                cleaned.Append(c);
                continue;
            }
            if (c == ',')
            {
                int look = k + 1;
                while (look < o.Length && IsJsWhitespace(o[look])) look++;
                if (look < o.Length && (o[look] == '}' || o[look] == ']'))
                    continue;
            }
            cleaned.Append(c);
        }
        return cleaned.ToString();
    }

    /// <summary>JavaScript <c>\s</c>.</summary>
    internal static bool IsJsWhitespace(char c) =>
        c is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00A0' or '\u1680' or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF'
        || c is >= '\u2000' and <= '\u200A';

    /// <summary>Parses a package.json (strict JSON). Throws <see cref="JsonException"/> on invalid JSON or a <c>null</c> document.</summary>
    public static ParsedPackageJson ParsePackageJsonContent(string raw, string filePath, string? workspaceRoot = null)
    {
        using var doc = JsJson.Parse(raw);
        var parsed = doc.RootElement;
        if (parsed.ValueKind == JsonValueKind.Null)
            throw new JsonException("Cannot read properties of null");
        string absPath = NodePath.Resolve(filePath);
        string dirPath = NodePath.Dirname(absPath);
        string relDir = workspaceRoot is { Length: > 0 }
            ? NodePath.Relative(NodePath.Resolve(workspaceRoot), dirPath) is { Length: > 0 } r ? r : "."
            : NodePath.Basename(dirPath);

        var dependencies = StringRecord.FromJson(JsJson.Get(parsed, "dependencies"));
        var devDependencies = StringRecord.FromJson(JsJson.Get(parsed, "devDependencies"));
        var peerDependencies = StringRecord.FromJson(JsJson.Get(parsed, "peerDependencies"));
        var optionalDependencies = StringRecord.FromJson(JsJson.Get(parsed, "optionalDependencies"));

        var allDependencies = new List<PackageDependencyInfo>();
        void PushSection(StringRecord rec, string section)
        {
            foreach (var name in rec.Keys.OrderBy(static k => k, StringComparer.Ordinal))
                allDependencies.Add(new PackageDependencyInfo(name, rec[name]!, section));
        }
        PushSection(dependencies, "dependencies");
        PushSection(devDependencies, "devDependencies");
        PushSection(peerDependencies, "peerDependencies");
        PushSection(optionalDependencies, "optionalDependencies");

        var workspaces = new List<string>();
        if (JsJson.Get(parsed, "workspaces") is { } ws)
        {
            JsonElement? list = ws.ValueKind == JsonValueKind.Array ? ws : (ws.ValueKind == JsonValueKind.Object ? JsJson.Get(ws, "packages") : null);
            if (list is { ValueKind: JsonValueKind.Array } arr)
            {
                foreach (var w in arr.EnumerateArray())
                {
                    if (w.ValueKind == JsonValueKind.String) workspaces.Add(w.GetString()!);
                }
            }
        }

        string tsconfigCandidate = Path.Join(dirPath, "tsconfig.json");
        string jsconfigCandidate = Path.Join(dirPath, "jsconfig.json");
        string? type = JsJson.GetString(parsed, "type");

        return new ParsedPackageJson
        {
            FilePath = absPath,
            DirPath = dirPath,
            RelativeDir = relDir,
            Name = JsJson.GetString(parsed, "name") is { } n && n.Trim().Length > 0 ? n.Trim() : NodePath.Basename(dirPath),
            Version = JsJson.GetString(parsed, "version") ?? "0.0.0",
            Private = JsJson.Truthy(JsJson.Get(parsed, "private")),
            ModuleType = type == "module" ? "module" : (type == "commonjs" ? "commonjs" : "unspecified"),
            PackageManagerField = JsJson.GetString(parsed, "packageManager"),
            Scripts = StringRecord.FromJson(JsJson.Get(parsed, "scripts")),
            Dependencies = dependencies,
            DevDependencies = devDependencies,
            PeerDependencies = peerDependencies,
            OptionalDependencies = optionalDependencies,
            AllDependencies = allDependencies,
            Workspaces = workspaces,
            Engines = StringRecord.FromJson(JsJson.Get(parsed, "engines")),
            TsconfigPath = NodePath.Exists(tsconfigCandidate) ? tsconfigCandidate : null,
            JsconfigPath = NodePath.Exists(jsconfigCandidate) ? jsconfigCandidate : null,
        };
    }

    /// <summary>Parses a JSONC tsconfig.json. Throws <see cref="JsonException"/> when the cleaned text is not valid JSON.</summary>
    public static ParsedTsConfig ParseTsConfigContent(string raw, string filePath)
    {
        string cleaned = StripJsonCommentsAndTrailingCommas(raw);
        using var doc = JsJson.Parse(cleaned);
        var parsed = doc.RootElement;
        if (parsed.ValueKind == JsonValueKind.Null)
            throw new JsonException("Cannot read properties of null");
        string absPath = NodePath.Resolve(filePath);

        var compilerOptions = JsJson.Get(parsed, "compilerOptions") is { ValueKind: JsonValueKind.Object } co
            ? (JsonObject)JsJson.ToNode(co)!
            : new JsonObject();

        JsonNode? ext = null;
        if (JsJson.Get(parsed, "extends") is { } e)
        {
            if (e.ValueKind == JsonValueKind.String)
                ext = JsonValue.Create(e.GetString());
            else if (e.ValueKind == JsonValueKind.Array)
                ext = JsJson.StringArray(e.EnumerateArray().Where(static x => x.ValueKind == JsonValueKind.String).Select(static x => x.GetString()!));
        }

        static List<string> Strings(JsonElement? value) =>
            value is { ValueKind: JsonValueKind.Array } a
                ? [.. a.EnumerateArray().Where(static x => x.ValueKind == JsonValueKind.String).Select(static x => x.GetString()!)]
                : [];

        var references = new List<string>();
        if (JsJson.Get(parsed, "references") is { ValueKind: JsonValueKind.Array } refs)
        {
            foreach (var r in refs.EnumerateArray())
            {
                if (r.ValueKind == JsonValueKind.Object && JsJson.GetString(r, "path") is { } p)
                    references.Add(p);
            }
        }

        return new ParsedTsConfig
        {
            FilePath = absPath,
            DirPath = NodePath.Dirname(absPath),
            Extends = ext,
            CompilerOptions = compilerOptions,
            Include = Strings(JsJson.Get(parsed, "include")),
            Exclude = Strings(JsJson.Get(parsed, "exclude")),
            References = references,
        };
    }

    private static readonly (string File, string Pm)[] LockfileChecks =
    [
        ("pnpm-lock.yaml", "pnpm"),
        ("yarn.lock", "yarn"),
        ("bun.lockb", "bun"),
        ("bun.lock", "bun"),
        ("package-lock.json", "npm"),
        ("npm-shrinkwrap.json", "npm"),
    ];

    public static LockfileDetection DetectPackageManagerForRoot(string rootDir, string configured = "auto", ParsedPackageJson? rootPackage = null) =>
        DetectPackageManagerForRoot(rootDir, configured, rootPackage?.PackageManagerField);

    public static LockfileDetection DetectPackageManagerForRoot(string rootDir, string configured, string? packageManagerField)
    {
        if (configured != "auto")
            return new LockfileDetection(configured, "setting", null);

        string resolvedRoot = NodePath.Resolve(rootDir);
        foreach (var (file, pm) in LockfileChecks)
        {
            string candidate = Path.Join(resolvedRoot, file);
            if (NodePath.Exists(candidate))
                return new LockfileDetection(pm, "lockfile", candidate);
        }

        if (!string.IsNullOrEmpty(packageManagerField))
        {
            string lower = packageManagerField.ToLowerInvariant();
            if (lower.StartsWith("pnpm", StringComparison.Ordinal)) return new LockfileDetection("pnpm", "packageManager-field", null);
            if (lower.StartsWith("yarn", StringComparison.Ordinal)) return new LockfileDetection("yarn", "packageManager-field", null);
            if (lower.StartsWith("bun", StringComparison.Ordinal)) return new LockfileDetection("bun", "packageManager-field", null);
            if (lower.StartsWith("npm", StringComparison.Ordinal)) return new LockfileDetection("npm", "packageManager-field", null);
        }

        return new LockfileDetection("npm", "default", null);
    }

    public static (string Executable, IReadOnlyList<string> Args) BuildScriptCommandArgs(string pm, string scriptName, IReadOnlyList<string>? extraArgs = null)
    {
        extraArgs ??= [];
        if (pm is "yarn" or "pnpm" or "bun")
            return (pm, ["run", scriptName, .. extraArgs]);
        IReadOnlyList<string> tail = extraArgs.Count > 0 ? ["--", .. extraArgs] : [];
        return ("npm", ["run", scriptName, .. tail]);
    }

    internal static string[] ReadDirSorted(string dir)
    {
        try
        {
            var names = Directory.EnumerateFileSystemEntries(dir).Select(static p => Path.GetFileName(p)).ToArray();
            Array.Sort(names, StringComparer.Ordinal);
            return names;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    private static void WalkForManifests(string dir, int depth, int maxDepth, List<string> pkgFiles, List<string> tsConfigFiles, CancellationToken cancellation)
    {
        if (depth > maxDepth) return;
        cancellation.ThrowIfCancellationRequested();
        foreach (string name in ReadDirSorted(dir))
        {
            if (name == "package.json")
            {
                pkgFiles.Add(Path.Join(dir, name));
                continue;
            }
            if (name == "tsconfig.json")
            {
                tsConfigFiles.Add(Path.Join(dir, name));
                continue;
            }
            if (SkipDirs.Contains(name) || name.StartsWith('.'))
                continue;
            string full = Path.Join(dir, name);
            if (Directory.Exists(full))
                WalkForManifests(full, depth + 1, maxDepth, pkgFiles, tsConfigFiles, cancellation);
        }
    }

    [GeneratedRegex(@"^[^0-9]*")]
    private static partial Regex LeadingNonDigits();

    public static (string? Version, string Source) DetectWorkspaceTypeScriptVersion(
        IReadOnlyList<string> roots,
        IReadOnlyList<ParsedPackageJson> packages,
        string? tsdkSetting = null)
    {
        if (!string.IsNullOrWhiteSpace(tsdkSetting) && NodePath.ResolveUserPath(tsdkSetting, roots) is { } tsdk)
        {
            string tsdkPkg = NodePath.Resolve(Path.Join(tsdk, "..", "package.json"));
            if (ReadVersionField(tsdkPkg) is { } v)
                return (v, "tsdk");
        }

        foreach (string root in roots)
        {
            string localTsPkg = Path.Join(NodePath.Resolve(root), "node_modules", "typescript", "package.json");
            if (ReadVersionField(localTsPkg) is { } v)
                return (v, "local-node-modules");
        }

        foreach (var pkg in packages)
        {
            string? spec = pkg.DevDependencies["typescript"] ?? pkg.Dependencies["typescript"];
            if (spec is not null)
            {
                string stripped = LeadingNonDigits().Replace(spec, "", 1);
                return (stripped.Length > 0 ? stripped : spec, "package-json");
            }
        }

        return (null, "none");
    }

    private static string? ReadVersionField(string packageJsonPath)
    {
        if (!NodePath.Exists(packageJsonPath))
            return null;
        try
        {
            using var doc = JsJson.Parse(File.ReadAllText(packageJsonPath));
            return JsJson.Get(doc.RootElement, "version") switch
            {
                { ValueKind: JsonValueKind.String } s when s.GetString()!.Length > 0 => s.GetString(),
                { ValueKind: JsonValueKind.Number } n when n.TryGetDouble(out double d) && d != 0 => n.GetRawText(),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static TsWorkspaceSnapshot Scan(IReadOnlyList<string> roots, WorkspaceScanOptions options, CancellationToken cancellation)
    {
        var normalizedRoots = roots.Select(NodePath.Resolve).Where(NodePath.Exists).ToList();
        var packages = new List<ParsedPackageJson>();
        var tsconfigs = new List<ParsedTsConfig>();

        foreach (string root in normalizedRoots)
        {
            var pkgFiles = new List<string>();
            var tsFiles = new List<string>();
            WalkForManifests(root, 0, options.MaxDepth, pkgFiles, tsFiles, cancellation);

            foreach (string pkgPath in pkgFiles)
            {
                try
                {
                    packages.Add(ParsePackageJsonContent(File.ReadAllText(pkgPath), pkgPath, root));
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    // Skip invalid package.json cleanly.
                }
            }

            foreach (string tsPath in tsFiles)
            {
                try
                {
                    tsconfigs.Add(ParseTsConfigContent(File.ReadAllText(tsPath), tsPath));
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    // Skip malformed tsconfig.json cleanly.
                }
            }
        }

        // Ensure root package comes first, then lexicographical by relativeDir
        var sortedPackages = JsCollator.StableSorted(packages, static (a, b) =>
        {
            if (a.RelativeDir == "." && b.RelativeDir != ".") return -1;
            if (b.RelativeDir == "." && a.RelativeDir != ".") return 1;
            return JsCollator.Compare(a.RelativeDir, b.RelativeDir);
        });

        string setting = options.PackageManagerSetting;
        string? primaryRoot = normalizedRoots.Count > 0 ? normalizedRoots[0] : null;
        var rootPkg = sortedPackages.FirstOrDefault(static p => p.RelativeDir == ".") ?? sortedPackages.FirstOrDefault();
        var packageManager = primaryRoot is not null
            ? DetectPackageManagerForRoot(primaryRoot, setting, rootPkg)
            : new LockfileDetection(setting != "auto" ? setting : "npm", setting != "auto" ? "setting" : "default", null);

        var tsVer = DetectWorkspaceTypeScriptVersion(normalizedRoots, sortedPackages, options.Tsdk);

        return new TsWorkspaceSnapshot
        {
            Roots = normalizedRoots,
            Packages = sortedPackages,
            Tsconfigs = tsconfigs,
            PackageManager = packageManager,
            TypescriptVersion = tsVer.Version,
            TypescriptSource = tsVer.Source,
        };
    }
}

/// <summary>Holds the last workspace scan (port of the TS <c>TsWorkspaceModel</c> class).</summary>
public sealed class TsWorkspaceModel
{
    private TsWorkspaceSnapshot? snapshot;

    public TsWorkspaceSnapshot? GetSnapshot() => snapshot;

    public TsWorkspaceSnapshot Scan(IReadOnlyList<string> roots, WorkspaceScanOptions? options = null, CancellationToken cancellation = default)
    {
        var snap = PackageWorkspace.Scan(roots, options ?? new WorkspaceScanOptions(), cancellation);
        snapshot = snap;
        return snap;
    }
}
