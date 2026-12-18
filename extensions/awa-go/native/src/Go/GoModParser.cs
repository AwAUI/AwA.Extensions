using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AwaGo;

// Port of go/goModParser.ts: parser for Go module (`go.mod`) and Go workspace (`go.work`) files. Supports module,
// go version, toolchain, single-line and parenthesized blocks for require (with // indirect tracking), replace,
// exclude, retract, and go.work use directives. Line numbers are 1-based.

public sealed record GoModRequire(string Path, string Version, bool Indirect, int Line)
{
    public JsonObject ToJson() => new() { ["path"] = Path, ["version"] = Version, ["indirect"] = Indirect, ["line"] = Line };
}

public sealed record GoModReplace(string OldPath, string? OldVersion, string NewPath, string? NewVersion, bool IsLocal, int Line)
{
    public JsonObject ToJson() => new()
    {
        ["oldPath"] = OldPath,
        ["oldVersion"] = OldVersion,
        ["newPath"] = NewPath,
        ["newVersion"] = NewVersion,
        ["isLocal"] = IsLocal,
        ["line"] = Line,
    };
}

public sealed record GoModExclude(string Path, string Version, int Line)
{
    public JsonObject ToJson() => new() { ["path"] = Path, ["version"] = Version, ["line"] = Line };
}

public sealed record GoModRetract(string Low, string? High, string? Rationale, int Line)
{
    public JsonObject ToJson() => new() { ["low"] = Low, ["high"] = High, ["rationale"] = Rationale, ["line"] = Line };
}

public sealed class ParsedGoMod
{
    public string? FilePath { get; init; }
    public string? Dir { get; init; }
    public string? ModulePath { get; set; }
    public string? GoVersion { get; set; }
    public string? Toolchain { get; set; }
    public List<GoModRequire> Requires { get; } = [];
    public List<GoModReplace> Replaces { get; } = [];
    public List<GoModExclude> Excludes { get; } = [];
    public List<GoModRetract> Retracts { get; } = [];

    public JsonObject ToJson() => new()
    {
        ["filePath"] = FilePath,
        ["dir"] = Dir,
        ["modulePath"] = ModulePath,
        ["goVersion"] = GoVersion,
        ["toolchain"] = Toolchain,
        ["requires"] = new JsonArray([.. Requires.Select(static r => (JsonNode)r.ToJson())]),
        ["replaces"] = new JsonArray([.. Replaces.Select(static r => (JsonNode)r.ToJson())]),
        ["excludes"] = new JsonArray([.. Excludes.Select(static r => (JsonNode)r.ToJson())]),
        ["retracts"] = new JsonArray([.. Retracts.Select(static r => (JsonNode)r.ToJson())]),
    };
}

public sealed record GoWorkUse(string Dir, string? ResolvedDir, int Line)
{
    public JsonObject ToJson() => new() { ["dir"] = Dir, ["resolvedDir"] = ResolvedDir, ["line"] = Line };
}

public sealed class ParsedGoWork
{
    public string? FilePath { get; init; }
    public string? Dir { get; init; }
    public string? GoVersion { get; set; }
    public string? Toolchain { get; set; }
    public List<GoWorkUse> Uses { get; } = [];
    public List<GoModReplace> Replaces { get; } = [];

    public JsonObject ToJson() => new()
    {
        ["filePath"] = FilePath,
        ["dir"] = Dir,
        ["goVersion"] = GoVersion,
        ["toolchain"] = Toolchain,
        ["uses"] = new JsonArray([.. Uses.Select(static u => (JsonNode)u.ToJson())]),
        ["replaces"] = new JsonArray([.. Replaces.Select(static r => (JsonNode)r.ToJson())]),
    };
}

public sealed class GoWorkspaceSnapshot
{
    public IReadOnlyList<string> Roots { get; init; } = [];
    public IReadOnlyList<ParsedGoWork> WorkFiles { get; init; } = [];
    public IReadOnlyList<ParsedGoMod> Modules { get; init; } = [];
    public ParsedGoMod? PrimaryModule { get; init; }

    public JsonObject ToJson() => new()
    {
        ["roots"] = Js.StringArray(Roots),
        ["workFiles"] = new JsonArray([.. WorkFiles.Select(static w => (JsonNode)w.ToJson())]),
        ["modules"] = new JsonArray([.. Modules.Select(static m => (JsonNode)m.ToJson())]),
        ["primaryModule"] = PrimaryModule?.ToJson(),
    };
}

public static partial class GoModParser
{
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.Ordinal)
    {
        ".git", "node_modules", "vendor", "dist", "build", "bin", ".idea", ".vscode", "target",
    };

    [GeneratedRegex(@"^[A-Za-z]:[\\/]")]
    private static partial Regex WindowsAbsolutePathRegex();

    [GeneratedRegex(@"^\[\s*([^,\s]+)\s*,\s*([^\]\s]+)\s*\]$")]
    private static partial Regex RetractRangeRegex();

    [GeneratedRegex(@"\bindirect\b", RegexOptions.IgnoreCase)]
    private static partial Regex IndirectRegex();

    [GeneratedRegex(@"^(require|replace|exclude|retract)\s*\(\s*(.*)$")]
    private static partial Regex ModBlockRegex();

    [GeneratedRegex(@"^(use|replace)\s*\(\s*(.*)$")]
    private static partial Regex WorkBlockRegex();

    private static string UnquoteGoToken(string token)
    {
        string trimmed = token.Trim();
        if (trimmed.Length >= 2 &&
            ((trimmed[0] == '"' && trimmed[^1] == '"') || (trimmed[0] == '`' && trimmed[^1] == '`')))
        {
            return trimmed[1..^1];
        }
        return trimmed;
    }

    private static (string Code, string Comment) SplitLineAndComment(string rawLine)
    {
        bool inDouble = false;
        bool inRaw = false;
        for (int i = 0; i < rawLine.Length; i++)
        {
            char ch = rawLine[i];
            if (inDouble)
            {
                if (ch == '\\')
                {
                    i++;
                    continue;
                }
                if (ch == '"') inDouble = false;
                continue;
            }
            if (inRaw)
            {
                if (ch == '`') inRaw = false;
                continue;
            }
            if (ch == '"')
            {
                inDouble = true;
                continue;
            }
            if (ch == '`')
            {
                inRaw = true;
                continue;
            }
            if (ch == '/' && i + 1 < rawLine.Length && rawLine[i + 1] == '/')
                return (rawLine[..i].Trim(), rawLine[(i + 2)..].Trim());
        }
        return (rawLine.Trim(), "");
    }

    private static bool IsJsSpace(char c) => char.IsWhiteSpace(c) || c == '﻿';

    internal static List<string> TokenizeDirectiveArgs(string text)
    {
        var tokens = new List<string>();
        int i = 0;
        int len = text.Length;
        while (i < len)
        {
            while (i < len && IsJsSpace(text[i])) i++;
            if (i >= len) break;
            char ch = text[i];
            if (ch is '"' or '`')
            {
                char quote = ch;
                int start = i;
                i++;
                while (i < len)
                {
                    if (quote == '"' && text[i] == '\\')
                    {
                        i += 2;
                        continue;
                    }
                    if (text[i] == quote)
                    {
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.Add(text[start..Math.Min(i, len)]);
                continue;
            }
            if (ch == '=' && i + 1 < len && text[i + 1] == '>')
            {
                tokens.Add("=>");
                i += 2;
                continue;
            }
            int s = i;
            while (i < len && !IsJsSpace(text[i]))
            {
                if (text[i] == '=' && i + 1 < len && text[i + 1] == '>') break;
                i++;
            }
            tokens.Add(text[s..i]);
        }
        return tokens;
    }

    private static GoModReplace? ParseReplaceEntry(string body, int lineNumber)
    {
        var tokens = TokenizeDirectiveArgs(body);
        int arrowIdx = tokens.IndexOf("=>");
        if (arrowIdx < 1 || arrowIdx >= tokens.Count - 1)
            return null;
        var left = tokens.GetRange(0, arrowIdx);
        var right = tokens.GetRange(arrowIdx + 1, tokens.Count - arrowIdx - 1);
        string oldPath = UnquoteGoToken(left[0]);
        string? oldVersion = left.Count >= 2 ? UnquoteGoToken(left[1]) : null;
        string newPath = UnquoteGoToken(right[0]);
        string? newVersion = right.Count >= 2 ? UnquoteGoToken(right[1]) : null;
        bool isLocal = string.IsNullOrEmpty(newVersion) && (
            newPath.StartsWith("./", StringComparison.Ordinal) ||
            newPath.StartsWith("../", StringComparison.Ordinal) ||
            newPath.StartsWith('/') ||
            WindowsAbsolutePathRegex().IsMatch(newPath));
        return new GoModReplace(oldPath, oldVersion, newPath, newVersion, isLocal, lineNumber);
    }

    private static GoModRetract? ParseRetractEntry(string body, string comment, int lineNumber)
    {
        string trimmed = body.Trim();
        if (trimmed.Length == 0) return null;
        var range = RetractRangeRegex().Match(trimmed);
        if (range.Success)
        {
            return new GoModRetract(
                UnquoteGoToken(range.Groups[1].Value),
                UnquoteGoToken(range.Groups[2].Value),
                comment.Length > 0 ? comment : null,
                lineNumber);
        }
        var tokens = TokenizeDirectiveArgs(trimmed);
        if (tokens.Count >= 1)
            return new GoModRetract(UnquoteGoToken(tokens[0]), null, comment.Length > 0 ? comment : null, lineNumber);
        return null;
    }

    private static string[] SplitLines(string content) => content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static void AddModEntry(ParsedGoMod result, string kind, string entry, string comment, int lineNumber)
    {
        switch (kind)
        {
            case "require":
            {
                var tokens = TokenizeDirectiveArgs(entry);
                if (tokens.Count >= 2)
                    result.Requires.Add(new GoModRequire(UnquoteGoToken(tokens[0]), UnquoteGoToken(tokens[1]), IndirectRegex().IsMatch(comment), lineNumber));
                break;
            }
            case "replace":
                if (ParseReplaceEntry(entry, lineNumber) is { } rep) result.Replaces.Add(rep);
                break;
            case "exclude":
            {
                var tokens = TokenizeDirectiveArgs(entry);
                if (tokens.Count >= 2)
                    result.Excludes.Add(new GoModExclude(UnquoteGoToken(tokens[0]), UnquoteGoToken(tokens[1]), lineNumber));
                break;
            }
            case "retract":
                if (ParseRetractEntry(entry, comment, lineNumber) is { } ret) result.Retracts.Add(ret);
                break;
        }
    }

    public static ParsedGoMod ParseGoMod(string content, string? filePath = null)
    {
        var result = new ParsedGoMod
        {
            FilePath = filePath,
            Dir = filePath is not null ? Js.Dirname(filePath) : null,
        };

        var lines = SplitLines(content);
        string? activeBlock = null;

        for (int idx = 0; idx < lines.Length; idx++)
        {
            int lineNumber = idx + 1;
            var (code, comment) = SplitLineAndComment(lines[idx]);
            if (code.Length == 0) continue;

            if (activeBlock is not null)
            {
                if (code == ")")
                {
                    activeBlock = null;
                    continue;
                }
                string cleanEntry = code.EndsWith(')') ? code[..^1].Trim() : code;
                if (cleanEntry.Length > 0)
                    AddModEntry(result, activeBlock, cleanEntry, comment, lineNumber);
                if (code.EndsWith(')'))
                    activeBlock = null;
                continue;
            }

            // Block opener: require ( / replace ( / exclude ( / retract (
            var blockMatch = ModBlockRegex().Match(code);
            if (blockMatch.Success)
            {
                string kind = blockMatch.Groups[1].Value;
                string trailing = blockMatch.Groups[2].Value.Trim();
                if (trailing == ")")
                    continue;
                activeBlock = kind;
                if (trailing.Length > 0)
                {
                    bool closesInline = trailing.EndsWith(')');
                    string inner = closesInline ? trailing[..^1].Trim() : trailing;
                    if (inner.Length > 0)
                        AddModEntry(result, kind, inner, comment, lineNumber);
                    if (closesInline)
                        activeBlock = null;
                }
                continue;
            }

            // Single-line directives
            var tokens = TokenizeDirectiveArgs(code);
            if (tokens.Count == 0) continue;
            string kw = tokens[0];
            if (kw == "module" && tokens.Count >= 2)
                result.ModulePath = UnquoteGoToken(tokens[1]);
            else if (kw == "go" && tokens.Count >= 2)
                result.GoVersion = UnquoteGoToken(tokens[1]);
            else if (kw == "toolchain" && tokens.Count >= 2)
                result.Toolchain = UnquoteGoToken(tokens[1]);
            else if (kw == "require" && tokens.Count >= 3)
                result.Requires.Add(new GoModRequire(UnquoteGoToken(tokens[1]), UnquoteGoToken(tokens[2]), IndirectRegex().IsMatch(comment), lineNumber));
            else if (kw == "replace")
            {
                if (ParseReplaceEntry(code["replace".Length..].Trim(), lineNumber) is { } rep) result.Replaces.Add(rep);
            }
            else if (kw == "exclude" && tokens.Count >= 3)
                result.Excludes.Add(new GoModExclude(UnquoteGoToken(tokens[1]), UnquoteGoToken(tokens[2]), lineNumber));
            else if (kw == "retract")
            {
                if (ParseRetractEntry(code["retract".Length..].Trim(), comment, lineNumber) is { } ret) result.Retracts.Add(ret);
            }
        }

        return result;
    }

    public static ParsedGoWork ParseGoWork(string content, string? filePath = null)
    {
        string? dir = filePath is not null ? Js.Dirname(filePath) : null;
        var result = new ParsedGoWork { FilePath = filePath, Dir = dir };

        var lines = SplitLines(content);
        string? activeBlock = null;

        void PushUse(string rawDir, int lineNumber)
        {
            string cleaned = UnquoteGoToken(rawDir);
            if (cleaned.Length == 0) return;
            string? resolved = null;
            if (!string.IsNullOrEmpty(dir))
            {
                try { resolved = Js.Resolve(dir, cleaned); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { resolved = null; }
            }
            result.Uses.Add(new GoWorkUse(cleaned, resolved, lineNumber));
        }

        void AddEntry(string kind, string entry, int lineNumber)
        {
            if (kind == "use")
            {
                var tokens = TokenizeDirectiveArgs(entry);
                if (tokens.Count >= 1) PushUse(tokens[0], lineNumber);
            }
            else if (kind == "replace" && ParseReplaceEntry(entry, lineNumber) is { } rep)
            {
                result.Replaces.Add(rep);
            }
        }

        for (int idx = 0; idx < lines.Length; idx++)
        {
            int lineNumber = idx + 1;
            var (code, _) = SplitLineAndComment(lines[idx]);
            if (code.Length == 0) continue;

            if (activeBlock is not null)
            {
                if (code == ")")
                {
                    activeBlock = null;
                    continue;
                }
                string cleanEntry = code.EndsWith(')') ? code[..^1].Trim() : code;
                if (cleanEntry.Length > 0)
                    AddEntry(activeBlock, cleanEntry, lineNumber);
                if (code.EndsWith(')'))
                    activeBlock = null;
                continue;
            }

            var blockMatch = WorkBlockRegex().Match(code);
            if (blockMatch.Success)
            {
                string kind = blockMatch.Groups[1].Value;
                string trailing = blockMatch.Groups[2].Value.Trim();
                if (trailing == ")") continue;
                activeBlock = kind;
                if (trailing.Length > 0)
                {
                    bool closesInline = trailing.EndsWith(')');
                    string inner = closesInline ? trailing[..^1].Trim() : trailing;
                    if (inner.Length > 0)
                        AddEntry(kind, inner, lineNumber);
                    if (closesInline) activeBlock = null;
                }
                continue;
            }

            var tokens = TokenizeDirectiveArgs(code);
            if (tokens.Count == 0) continue;
            string kw = tokens[0];
            if (kw == "go" && tokens.Count >= 2)
                result.GoVersion = UnquoteGoToken(tokens[1]);
            else if (kw == "toolchain" && tokens.Count >= 2)
                result.Toolchain = UnquoteGoToken(tokens[1]);
            else if (kw == "use" && tokens.Count >= 2)
                PushUse(tokens[1], lineNumber);
            else if (kw == "replace" && ParseReplaceEntry(code["replace".Length..].Trim(), lineNumber) is { } rep)
                result.Replaces.Add(rep);
        }

        return result;
    }

    private static List<string> WalkForFiles(string root, IReadOnlySet<string> targetNames, CancellationToken cancellation, int maxDepth = 4)
    {
        var found = new List<string>();

        void Visit(string dir, int depth)
        {
            if (depth > maxDepth) return;
            cancellation.ThrowIfCancellationRequested();
            string[] entries;
            try
            {
                entries = [.. Directory.EnumerateFileSystemEntries(dir).Select(static e => Path.GetFileName(e))];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return;
            }
            Array.Sort(entries, StringComparer.Ordinal);
            foreach (string name in entries)
            {
                string full = Path.Join(dir, name);
                // statSync follows symlinks; File/Directory.Exists do too.
                if (File.Exists(full))
                {
                    if (targetNames.Contains(name)) found.Add(full);
                }
                else if (Directory.Exists(full) && !IgnoredDirs.Contains(name) && !name.StartsWith('.'))
                {
                    Visit(full, depth + 1);
                }
            }
        }

        Visit(root, 0);
        return found;
    }

    private static readonly HashSet<string> GoModuleFileNames = new(StringComparer.Ordinal) { "go.work", "go.mod" };

    public static GoWorkspaceSnapshot DiscoverGoWorkspace(IReadOnlyList<string> roots, CancellationToken cancellation = default)
    {
        var workFiles = new List<ParsedGoWork>();
        var modules = new List<ParsedGoMod>();
        var seenModules = new HashSet<string>(StringComparer.Ordinal);

        foreach (string root in roots)
        {
            if (!Path.Exists(root)) continue;
            foreach (string filePath in WalkForFiles(root, GoModuleFileNames, cancellation))
            {
                try
                {
                    string raw = File.ReadAllText(filePath);
                    if (filePath.EndsWith("go.work", StringComparison.Ordinal))
                    {
                        var parsed = ParseGoWork(raw, filePath);
                        workFiles.Add(parsed);
                        foreach (var u in parsed.Uses)
                        {
                            if (u.ResolvedDir is null) continue;
                            string modPath = Path.Join(u.ResolvedDir, "go.mod");
                            if (Path.Exists(modPath) && seenModules.Add(modPath))
                                modules.Add(ParseGoMod(File.ReadAllText(modPath), modPath));
                        }
                    }
                    else if (filePath.EndsWith("go.mod", StringComparison.Ordinal) && seenModules.Add(filePath))
                    {
                        modules.Add(ParseGoMod(raw, filePath));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable files.
                }
            }
        }

        // Prefer the shallowest go.mod as primary module (stable sort like Array.prototype.sort).
        static int Depth(ParsedGoMod m) => m.FilePath is { } p ? p.Split('/', '\\').Length : 999;
        var sorted = modules
            .Order(Comparer<ParsedGoMod>.Create(static (a, b) =>
            {
                int ad = Depth(a), bd = Depth(b);
                return ad != bd ? ad - bd : Js.LocaleCompare(a.FilePath ?? "", b.FilePath ?? "");
            }))
            .ToList();

        return new GoWorkspaceSnapshot
        {
            Roots = [.. roots],
            WorkFiles = workFiles,
            Modules = sorted,
            PrimaryModule = sorted.Count > 0 ? sorted[0] : null,
        };
    }

    public static ParsedGoMod? FindEnclosingGoModule(string filePath, IReadOnlyList<string>? roots = null)
    {
        string current = Directory.Exists(filePath) ? Js.Resolve(filePath) : Js.Dirname(Js.Resolve(filePath));
        var normalizedRoots = (roots ?? []).Select(static r => Js.Resolve(r)).ToList();

        while (true)
        {
            string candidate = Path.Join(current, "go.mod");
            if (Path.Exists(candidate))
            {
                try
                {
                    return ParseGoMod(File.ReadAllText(candidate), candidate);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return null;
                }
            }
            string parent = Js.Dirname(current);
            if (parent == current) break;
            if (normalizedRoots.Count > 0 && normalizedRoots.Contains(current, StringComparer.Ordinal))
                break;
            current = parent;
        }
        return null;
    }

    public static List<string> FormatGoModuleSummary(GoWorkspaceSnapshot snapshot)
    {
        var lines = new List<string>();
        foreach (var wf in snapshot.WorkFiles)
        {
            lines.Add($"go.work ({wf.FilePath ?? "in-memory"}): go {wf.GoVersion ?? "unspecified"}, {wf.Uses.Count} module(s)");
            foreach (var u in wf.Uses)
                lines.Add($"  use {u.Dir}");
        }
        foreach (var mod in snapshot.Modules)
        {
            int directCount = mod.Requires.Count(static r => !r.Indirect);
            int indirectCount = mod.Requires.Count(static r => r.Indirect);
            string relPath = mod.FilePath is { } fp && snapshot.Roots.Count > 0 && snapshot.Roots[0].Length > 0
                ? (Js.Relative(snapshot.Roots[0], fp) is { Length: > 0 } rel ? rel : "go.mod")
                : (mod.FilePath ?? "go.mod");
            lines.Add(
                $"module {mod.ModulePath ?? "(unnamed)"} [{relPath}] — go {mod.GoVersion ?? "?"}" +
                (string.IsNullOrEmpty(mod.Toolchain) ? "" : $" ({mod.Toolchain})") +
                $" · requires: {directCount} direct, {indirectCount} indirect · replaces: {mod.Replaces.Count} · excludes: {mod.Excludes.Count}");
        }
        if (lines.Count == 0)
            lines.Add("No go.mod or go.work files found in workspace.");
        return lines;
    }
}
