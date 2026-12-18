// Port of src/cargo/cargoTomlParser.ts: parser for Rust Cargo.toml manifests and Cargo workspaces.
// Supports [package], [workspace] members/exclude/resolver, [workspace.package], [workspace.dependencies],
// [dependencies], [dev-dependencies], [build-dependencies], [features], [[bin]], and [lib].

using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AwaRust;

public sealed class CargoPackageInfo
{
    public string? Name { get; set; }
    public string? Version { get; set; }
    public string? Edition { get; set; }
    public string? RustVersion { get; set; }
    public string? License { get; set; }
    public string? Description { get; set; }
    public string? DefaultRun { get; set; }
    public bool VersionWorkspace { get; set; }
    public bool EditionWorkspace { get; set; }

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["version"] = Version,
        ["edition"] = Edition,
        ["rustVersion"] = RustVersion,
        ["license"] = License,
        ["description"] = Description,
        ["defaultRun"] = DefaultRun,
        ["versionWorkspace"] = VersionWorkspace,
        ["editionWorkspace"] = EditionWorkspace,
    };
}

public sealed class CargoWorkspaceSection
{
    public List<string> Members { get; set; } = [];
    public List<string> Exclude { get; set; } = [];
    public string? Resolver { get; set; }
    public string? PackageEdition { get; set; }
    public string? PackageVersion { get; set; }
    public string? PackageRustVersion { get; set; }

    public JsonObject ToJson() => new()
    {
        ["members"] = Js.StringArray(Members),
        ["exclude"] = Js.StringArray(Exclude),
        ["resolver"] = Resolver,
        ["packageEdition"] = PackageEdition,
        ["packageVersion"] = PackageVersion,
        ["packageRustVersion"] = PackageRustVersion,
    };
}

public sealed class CargoDependency
{
    public required string Name { get; init; }
    /// <summary><c>normal</c> | <c>dev</c> | <c>build</c> | <c>workspace</c>.</summary>
    public required string Kind { get; init; }
    public string? Version { get; set; }
    public string? Path { get; set; }
    public string? Git { get; set; }
    public List<string> Features { get; set; } = [];
    public bool Optional { get; set; }
    public bool Workspace { get; set; }
    public bool? DefaultFeatures { get; set; }

    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["kind"] = Kind,
        ["version"] = Version,
        ["path"] = Path,
        ["git"] = Git,
        ["features"] = Js.StringArray(Features),
        ["optional"] = Optional,
        ["workspace"] = Workspace,
        ["defaultFeatures"] = DefaultFeatures,
    };
}

public sealed class CargoBinTarget
{
    public string? Name { get; set; }
    public string? Path { get; set; }

    public JsonObject ToJson() => new() { ["name"] = Name, ["path"] = Path };
}

public sealed class ParsedCargoToml
{
    public string? FilePath { get; init; }
    public string? Dir { get; init; }
    public CargoPackageInfo? Package { get; set; }
    public CargoWorkspaceSection? Workspace { get; set; }
    public List<CargoDependency> Dependencies { get; } = [];
    public List<CargoDependency> DevDependencies { get; } = [];
    public List<CargoDependency> BuildDependencies { get; } = [];
    public List<CargoDependency> WorkspaceDependencies { get; } = [];
    /// <summary>Features in declaration order (a redeclared feature keeps its first position, like a JS object).</summary>
    public OrderedDictionary<string, List<string>> Features { get; } = new(StringComparer.Ordinal);
    public List<CargoBinTarget> Bins { get; } = [];
    public bool HasLib { get; set; }

    public JsonObject ToJson()
    {
        var features = new JsonObject();
        foreach (var (name, values) in Features)
            features[name] = Js.StringArray(values);
        return new JsonObject
        {
            ["filePath"] = FilePath,
            ["dir"] = Dir,
            ["package"] = Package?.ToJson(),
            ["workspace"] = Workspace?.ToJson(),
            ["dependencies"] = DepsJson(Dependencies),
            ["devDependencies"] = DepsJson(DevDependencies),
            ["buildDependencies"] = DepsJson(BuildDependencies),
            ["workspaceDependencies"] = DepsJson(WorkspaceDependencies),
            ["features"] = features,
            ["bins"] = new JsonArray([.. Bins.Select(b => (JsonNode?)b.ToJson())]),
            ["hasLib"] = HasLib,
        };
    }

    private static JsonArray DepsJson(List<CargoDependency> deps) => new([.. deps.Select(d => (JsonNode?)d.ToJson())]);
}

public sealed class CargoWorkspaceSnapshot
{
    public static CargoWorkspaceSnapshot Empty { get; } = new() { Roots = [], Manifests = [] };

    public required IReadOnlyList<string> Roots { get; init; }
    public required IReadOnlyList<ParsedCargoToml> Manifests { get; init; }
    public ParsedCargoToml? WorkspaceManifest { get; init; }
    public ParsedCargoToml? PrimaryCrate { get; init; }

    public JsonObject ToJson() => new()
    {
        ["roots"] = Js.StringArray(Roots),
        ["manifests"] = new JsonArray([.. Manifests.Select(m => (JsonNode?)m.ToJson())]),
        ["workspaceManifest"] = WorkspaceManifest?.ToJson(),
        ["primaryCrate"] = PrimaryCrate?.ToJson(),
    };
}

public static partial class CargoTomlParser
{
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.Ordinal)
    {
        ".git", "target", "node_modules", "dist", "build", ".idea", ".vscode",
    };

    [GeneratedRegex(@"^\[\[\s*(.+?)\s*\]\]$", RegexOptions.CultureInvariant)]
    private static partial Regex ArrayHeaderRegex();

    [GeneratedRegex(@"^\[\s*(.+?)\s*\]$", RegexOptions.CultureInvariant)]
    private static partial Regex TableHeaderRegex();

    [GeneratedRegex(@"^target\..+\.dependencies$", RegexOptions.CultureInvariant)]
    private static partial Regex TargetDependenciesRegex();

    [GeneratedRegex(@"^target\..+\.dev-dependencies$", RegexOptions.CultureInvariant)]
    private static partial Regex TargetDevDependenciesRegex();

    [GeneratedRegex(@"^target\..+\.build-dependencies$", RegexOptions.CultureInvariant)]
    private static partial Regex TargetBuildDependenciesRegex();

    internal static string StripTomlComment(string line)
    {
        bool inDouble = false;
        bool inSingle = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (inDouble)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == '"') inDouble = false;
                continue;
            }
            if (inSingle)
            {
                if (ch == '\'') inSingle = false;
                continue;
            }
            if (ch == '"') { inDouble = true; continue; }
            if (ch == '\'') { inSingle = true; continue; }
            if (ch == '#')
                return line[..i];
        }
        return line;
    }

    private static (int BracketDelta, int BraceDelta) CountDelimitersOutsideStrings(string text)
    {
        int bracketDelta = 0;
        int braceDelta = 0;
        bool inDouble = false;
        bool inSingle = false;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inDouble)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == '"') inDouble = false;
                continue;
            }
            if (inSingle)
            {
                if (ch == '\'') inSingle = false;
                continue;
            }
            if (ch == '"') { inDouble = true; continue; }
            if (ch == '\'') { inSingle = true; continue; }
            if (ch == '[') bracketDelta++;
            else if (ch == ']') bracketDelta--;
            else if (ch == '{') braceDelta++;
            else if (ch == '}') braceDelta--;
        }
        return (bracketDelta, braceDelta);
    }

    internal static string UnquoteTomlString(string raw)
    {
        string t = raw.Trim();
        if (t.Length >= 2 && ((t[0] == '"' && t[^1] == '"') || (t[0] == '\'' && t[^1] == '\'')))
            return t[1..^1];
        return t;
    }

    internal static List<string> SplitTopLevelCommas(string text)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        bool inDouble = false;
        bool inSingle = false;
        int bracketDepth = 0;
        int braceDepth = 0;

        void Flush()
        {
            string trimmed = current.ToString().Trim();
            if (trimmed.Length > 0) parts.Add(trimmed);
            current.Clear();
        }

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inDouble)
            {
                current.Append(ch);
                if (ch == '\\' && i + 1 < text.Length)
                {
                    current.Append(text[++i]);
                    continue;
                }
                if (ch == '"') inDouble = false;
                continue;
            }
            if (inSingle)
            {
                current.Append(ch);
                if (ch == '\'') inSingle = false;
                continue;
            }
            switch (ch)
            {
                case '"': inDouble = true; current.Append(ch); continue;
                case '\'': inSingle = true; current.Append(ch); continue;
                case '[': bracketDepth++; current.Append(ch); continue;
                case ']': bracketDepth--; current.Append(ch); continue;
                case '{': braceDepth++; current.Append(ch); continue;
                case '}': braceDepth--; current.Append(ch); continue;
            }
            if (ch == ',' && bracketDepth == 0 && braceDepth == 0)
            {
                Flush();
                continue;
            }
            current.Append(ch);
        }
        Flush();
        return parts;
    }

    internal static List<string> ParseTomlStringArray(string rawValue)
    {
        string t = rawValue.Trim();
        if (!t.StartsWith('[') || !t.EndsWith(']') || t.Length < 2) return [];
        string inner = t[1..^1].Trim();
        if (inner.Length == 0) return [];
        return [.. SplitTopLevelCommas(inner).Select(UnquoteTomlString).Where(static s => s.Length > 0)];
    }

    internal static Dictionary<string, string> ParseInlineTable(string rawValue)
    {
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        string t = rawValue.Trim();
        if (!t.StartsWith('{') || !t.EndsWith('}') || t.Length < 2) return output;
        string inner = t[1..^1].Trim();
        if (inner.Length == 0) return output;
        foreach (string entry in SplitTopLevelCommas(inner))
        {
            int eqIdx = entry.IndexOf('=');
            if (eqIdx <= 0) continue;
            string k = UnquoteTomlString(entry[..eqIdx].Trim());
            output[k] = entry[(eqIdx + 1)..].Trim();
        }
        return output;
    }

    private static CargoDependency ParseDepFromValue(string name, string kind, string rawValue)
    {
        string t = rawValue.Trim();
        if (t.StartsWith('{') && t.EndsWith('}'))
        {
            var table = ParseInlineTable(t);
            string? Get(string key) => table.TryGetValue(key, out string? v) ? v : null;
            // `table.version ? unquote(table.version) : null` — an empty raw value is falsy.
            string? Opt(string key) => Get(key) is { Length: > 0 } v ? UnquoteTomlString(v) : null;
            return new CargoDependency
            {
                Name = name,
                Kind = kind,
                Version = Opt("version"),
                Path = Opt("path"),
                Git = Opt("git"),
                Features = Get("features") is { Length: > 0 } f ? ParseTomlStringArray(f) : [],
                Optional = Get("optional") == "true",
                Workspace = Get("workspace") == "true",
                DefaultFeatures = Get("default-features") is { } df ? df == "true" : null,
            };
        }
        return new CargoDependency { Name = name, Kind = kind, Version = UnquoteTomlString(t) };
    }

    private static CargoDependency FindOrCreateDep(List<CargoDependency> list, string name, string kind)
    {
        var existing = list.Find(d => d.Name == name);
        if (existing is null)
        {
            existing = new CargoDependency { Name = name, Kind = kind };
            list.Add(existing);
        }
        return existing;
    }

    private static void ApplyDepProperty(CargoDependency dep, string prop, string rawVal)
    {
        switch (prop)
        {
            case "version": dep.Version = UnquoteTomlString(rawVal); break;
            case "path": dep.Path = UnquoteTomlString(rawVal); break;
            case "git": dep.Git = UnquoteTomlString(rawVal); break;
            case "features": dep.Features = ParseTomlStringArray(rawVal); break;
            case "optional": dep.Optional = rawVal.Trim() == "true"; break;
            case "workspace": dep.Workspace = rawVal.Trim() == "true"; break;
            case "default-features": dep.DefaultFeatures = rawVal.Trim() == "true"; break;
        }
    }

    public static ParsedCargoToml ParseCargoToml(string content, string? filePath = null)
    {
        var result = new ParsedCargoToml
        {
            FilePath = filePath,
            Dir = filePath is null ? null : PathUtil.Dirname(filePath),
        };

        // Merge multi-line arrays / inline tables into logical statements
        var logicalLines = new List<string>();
        string pending = "";
        int openBrackets = 0;
        int openBraces = 0;

        foreach (string rawLine in content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string cleaned = StripTomlComment(rawLine).Trim();
            if (cleaned.Length == 0) continue;

            if (pending.Length > 0)
            {
                pending += " " + cleaned;
                var d = CountDelimitersOutsideStrings(cleaned);
                openBrackets += d.BracketDelta;
                openBraces += d.BraceDelta;
                if (openBrackets <= 0 && openBraces <= 0)
                {
                    logicalLines.Add(pending);
                    pending = "";
                    openBrackets = 0;
                    openBraces = 0;
                }
                continue;
            }

            // Section headers [foo] or [[bin]] stand alone
            if (cleaned[0] == '[')
            {
                logicalLines.Add(cleaned);
                continue;
            }

            var delta = CountDelimitersOutsideStrings(cleaned);
            if (delta.BracketDelta > 0 || delta.BraceDelta > 0)
            {
                pending = cleaned;
                openBrackets = delta.BracketDelta;
                openBraces = delta.BraceDelta;
            }
            else
            {
                logicalLines.Add(cleaned);
            }
        }
        if (pending.Length > 0)
            logicalLines.Add(pending);

        CargoPackageInfo EnsurePackage() => result.Package ??= new CargoPackageInfo();
        CargoWorkspaceSection EnsureWorkspace() => result.Workspace ??= new CargoWorkspaceSection();

        string currentSection = "";
        CargoBinTarget? currentBin = null;

        foreach (string line in logicalLines)
        {
            var arrayHeader = ArrayHeaderRegex().Match(line);
            if (arrayHeader.Success)
            {
                currentSection = arrayHeader.Groups[1].Value.Trim();
                if (currentSection == "bin")
                {
                    currentBin = new CargoBinTarget();
                    result.Bins.Add(currentBin);
                }
                else
                {
                    currentBin = null;
                }
                continue;
            }

            var tableHeader = TableHeaderRegex().Match(line);
            if (tableHeader.Success)
            {
                currentSection = tableHeader.Groups[1].Value.Trim();
                currentBin = null;
                if (currentSection == "package") EnsurePackage();
                else if (currentSection is "workspace" or "workspace.package") EnsureWorkspace();
                else if (currentSection == "lib") result.HasLib = true;
                continue;
            }

            int eqIdx = line.IndexOf('=');
            if (eqIdx <= 0) continue;
            string key = line[..eqIdx].Trim();
            string value = line[(eqIdx + 1)..].Trim();

            if (currentSection == "package")
            {
                var pkg = EnsurePackage();
                switch (key)
                {
                    case "name": pkg.Name = UnquoteTomlString(value); break;
                    case "version":
                        if (value.StartsWith('{')) pkg.VersionWorkspace = ParseInlineTable(value).GetValueOrDefault("workspace") == "true";
                        else pkg.Version = UnquoteTomlString(value);
                        break;
                    case "version.workspace": pkg.VersionWorkspace = value == "true"; break;
                    case "edition":
                        if (value.StartsWith('{')) pkg.EditionWorkspace = ParseInlineTable(value).GetValueOrDefault("workspace") == "true";
                        else pkg.Edition = UnquoteTomlString(value);
                        break;
                    case "edition.workspace": pkg.EditionWorkspace = value == "true"; break;
                    case "rust-version": pkg.RustVersion = UnquoteTomlString(value); break;
                    case "license": pkg.License = UnquoteTomlString(value); break;
                    case "description": pkg.Description = UnquoteTomlString(value); break;
                    case "default-run": pkg.DefaultRun = UnquoteTomlString(value); break;
                }
            }
            else if (currentSection == "workspace")
            {
                var ws = EnsureWorkspace();
                if (key == "members") ws.Members = ParseTomlStringArray(value);
                else if (key == "exclude") ws.Exclude = ParseTomlStringArray(value);
                else if (key == "resolver") ws.Resolver = UnquoteTomlString(value);
            }
            else if (currentSection == "workspace.package")
            {
                var ws = EnsureWorkspace();
                if (key == "edition") ws.PackageEdition = UnquoteTomlString(value);
                else if (key == "version") ws.PackageVersion = UnquoteTomlString(value);
                else if (key == "rust-version") ws.PackageRustVersion = UnquoteTomlString(value);
            }
            else if (currentSection == "dependencies" || TargetDependenciesRegex().IsMatch(currentSection))
            {
                result.Dependencies.Add(ParseDepFromValue(UnquoteTomlString(key), "normal", value));
            }
            else if (currentSection == "dev-dependencies" || TargetDevDependenciesRegex().IsMatch(currentSection))
            {
                result.DevDependencies.Add(ParseDepFromValue(UnquoteTomlString(key), "dev", value));
            }
            else if (currentSection == "build-dependencies" || TargetBuildDependenciesRegex().IsMatch(currentSection))
            {
                result.BuildDependencies.Add(ParseDepFromValue(UnquoteTomlString(key), "build", value));
            }
            else if (currentSection == "workspace.dependencies")
            {
                result.WorkspaceDependencies.Add(ParseDepFromValue(UnquoteTomlString(key), "workspace", value));
            }
            else if (currentSection.StartsWith("dependencies.", StringComparison.Ordinal))
            {
                string depName = UnquoteTomlString(currentSection["dependencies.".Length..]);
                ApplyDepProperty(FindOrCreateDep(result.Dependencies, depName, "normal"), key, value);
            }
            else if (currentSection.StartsWith("dev-dependencies.", StringComparison.Ordinal))
            {
                string depName = UnquoteTomlString(currentSection["dev-dependencies.".Length..]);
                ApplyDepProperty(FindOrCreateDep(result.DevDependencies, depName, "dev"), key, value);
            }
            else if (currentSection.StartsWith("build-dependencies.", StringComparison.Ordinal))
            {
                string depName = UnquoteTomlString(currentSection["build-dependencies.".Length..]);
                ApplyDepProperty(FindOrCreateDep(result.BuildDependencies, depName, "build"), key, value);
            }
            else if (currentSection.StartsWith("workspace.dependencies.", StringComparison.Ordinal))
            {
                string depName = UnquoteTomlString(currentSection["workspace.dependencies.".Length..]);
                ApplyDepProperty(FindOrCreateDep(result.WorkspaceDependencies, depName, "workspace"), key, value);
            }
            else if (currentSection == "features")
            {
                result.Features[UnquoteTomlString(key)] = ParseTomlStringArray(value);
            }
            else if (currentSection == "bin" && currentBin is not null)
            {
                if (key == "name") currentBin.Name = UnquoteTomlString(value);
                else if (key == "path") currentBin.Path = UnquoteTomlString(value);
            }
        }

        return result;
    }

    private static List<string> WalkForCargoTomls(string root, CancellationToken cancellation, int maxDepth = 4)
    {
        var found = new List<string>();

        void Visit(string dir, int depth)
        {
            if (depth > maxDepth) return;
            cancellation.ThrowIfCancellationRequested();
            string[] names;
            try
            {
                names = [.. Directory.EnumerateFileSystemEntries(dir).Select(static p => System.IO.Path.GetFileName(p))];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return;
            }
            Array.Sort(names, StringComparer.Ordinal);
            foreach (string name in names)
            {
                string full = System.IO.Path.Join(dir, name);
                // statSync follows symlinks.
                if (name == "Cargo.toml" && File.Exists(full))
                    found.Add(full);
                else if (Directory.Exists(full) && !IgnoredDirs.Contains(name) && !name.StartsWith('.'))
                    Visit(full, depth + 1);
            }
        }

        Visit(root, 0);
        return found;
    }

    public static CargoWorkspaceSnapshot DiscoverCargoWorkspace(IReadOnlyList<string> roots, CancellationToken cancellation = default)
    {
        var manifests = new List<ParsedCargoToml>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (string root in roots)
        {
            if (!System.IO.Path.Exists(root)) continue;
            foreach (string filePath in WalkForCargoTomls(root, cancellation))
            {
                if (!seen.Add(filePath)) continue;
                try
                {
                    manifests.Add(ParseCargoToml(File.ReadAllText(filePath), filePath));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable Cargo.toml.
                }
            }
        }

        static int Depth(ParsedCargoToml m) => m.FilePath is null ? 999 : m.FilePath.Split('/', '\\').Length;
        manifests.Sort((a, b) =>
        {
            int aDepth = Depth(a);
            int bDepth = Depth(b);
            if (aDepth != bDepth) return aDepth - bDepth;
            return string.CompareOrdinal(a.FilePath ?? "", b.FilePath ?? "");
        });

        var workspaceManifest = manifests.Find(static m => m.Workspace is not null);
        var primaryCrate = manifests.Find(static m => m.Package is not null) ?? workspaceManifest;

        return new CargoWorkspaceSnapshot
        {
            Roots = [.. roots],
            Manifests = manifests,
            WorkspaceManifest = workspaceManifest,
            PrimaryCrate = primaryCrate,
        };
    }

    public static ParsedCargoToml? FindEnclosingCargoManifest(string filePath, IReadOnlyList<string>? roots = null)
    {
        string abs = PathUtil.Resolve(filePath);
        string current = Directory.Exists(abs) ? abs : PathUtil.Dirname(abs);
        var normalizedRoots = (roots ?? []).Select(PathUtil.Resolve).ToList();

        while (true)
        {
            string candidate = System.IO.Path.Join(current, "Cargo.toml");
            if (File.Exists(candidate))
            {
                try
                {
                    return ParseCargoToml(File.ReadAllText(candidate), candidate);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return null;
                }
            }
            string parent = PathUtil.Dirname(current);
            if (parent == current) break;
            if (normalizedRoots.Count > 0 && normalizedRoots.Contains(current, StringComparer.Ordinal))
                break;
            current = parent;
        }
        return null;
    }

    public static List<string> FormatCargoCrateSummary(CargoWorkspaceSnapshot snapshot)
    {
        var lines = new List<string>();
        foreach (var m in snapshot.Manifests)
        {
            string rel = m.FilePath is not null && snapshot.Roots.Count > 0 && snapshot.Roots[0].Length > 0
                ? PathUtil.Relative(snapshot.Roots[0], m.FilePath) is { Length: > 0 } r ? r : "Cargo.toml"
                : m.FilePath ?? "Cargo.toml";
            if (m.Workspace is { } ws)
            {
                lines.Add(
                    $"[workspace] ({rel}) — members: {ws.Members.Count}" +
                    (ws.Resolver is { Length: > 0 } ? $", resolver={ws.Resolver}" : "") +
                    (ws.PackageEdition is { Length: > 0 } ? $", workspace edition={ws.PackageEdition}" : ""));
                if (ws.Members.Count > 0)
                    lines.Add($"  members: {string.Join(", ", ws.Members)}");
            }
            if (m.Package is { } pkg)
            {
                string ed = pkg.Edition ?? (pkg.EditionWorkspace ? "workspace" : "2021");
                string ver = pkg.Version ?? (pkg.VersionWorkspace ? "workspace" : "0.0.0");
                lines.Add(
                    $"crate {pkg.Name ?? "(unnamed)"}@{ver} [{rel}] — edition {ed} · deps: {m.Dependencies.Count}, dev-deps: {m.DevDependencies.Count}, features: {m.Features.Count}");
            }
        }
        if (lines.Count == 0)
            lines.Add("No Cargo.toml manifests found in workspace.");
        return lines;
    }
}
