// Port of src/rust/rustAstLite.ts: Rust AST-lite analyzer & refactoring engine.
// - Enclosing #[test] / #[tokio::test] / nested mod test discovery for testAtCursor
// - Struct/enum declaration lookup & #[derive(...)] insertion / deduplicating merge
// - Macro & procedural derive invocation inspection for expandMacroHint

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AwaRust;

public sealed record RustTestInfo(
    string Name,
    string FullPath,
    IReadOnlyList<string> ModulePath,
    string Attribute,
    bool IsAsync,
    bool Ignored,
    int AttrStartLine, // 0-based
    int FnLine,        // 0-based
    int EndLine)       // 0-based
{
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["fullPath"] = FullPath,
        ["modulePath"] = Js.StringArray(ModulePath),
        ["attribute"] = Attribute,
        ["isAsync"] = IsAsync,
        ["ignored"] = Ignored,
        ["attrStartLine"] = AttrStartLine,
        ["fnLine"] = FnLine,
        ["endLine"] = EndLine,
    };
}

public sealed record RustDeriveAttr(int StartLine, int EndLine, string Raw, IReadOnlyList<string> Traits)
{
    public JsonObject ToJson() => new()
    {
        ["startLine"] = StartLine,
        ["endLine"] = EndLine,
        ["raw"] = Raw,
        ["traits"] = Js.StringArray(Traits),
    };
}

public sealed record RustTypeDeclInfo(
    string Name,
    string Kind,      // 'struct' | 'enum'
    int DeclLine,     // 0-based line of `struct` / `enum`
    int StartLine,    // 0-based first attribute line (or declLine)
    int EndLine,      // 0-based closing `}` or `;`
    string Indent,
    RustDeriveAttr? DeriveAttr)
{
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["kind"] = Kind,
        ["declLine"] = DeclLine,
        ["startLine"] = StartLine,
        ["endLine"] = EndLine,
        ["indent"] = Indent,
        ["deriveAttr"] = DeriveAttr?.ToJson(),
    };
}

public sealed record DeriveInsertResult(
    bool Changed,
    string Text,
    string? TargetName,
    string? TargetKind,
    int? Line,
    bool Merged,
    IReadOnlyList<string> AddedTraits,
    IReadOnlyList<string> FinalTraits)
{
    public JsonObject ToJson() => new()
    {
        ["changed"] = Changed,
        ["text"] = Text,
        ["targetName"] = TargetName,
        ["targetKind"] = TargetKind,
        ["line"] = Js.Num(Line),
        ["merged"] = Merged,
        ["addedTraits"] = Js.StringArray(AddedTraits),
        ["finalTraits"] = Js.StringArray(FinalTraits),
    };
}

public sealed record MacroHintInfo(
    bool Found,
    string Kind, // 'function-like' | 'derive' | 'attribute' | 'macro_rules' | 'none'
    string? Name,
    int Line,    // 0-based
    string? EnclosingItem,
    string CargoExpandCommand,
    string Summary,
    IReadOnlyList<string> Details)
{
    public JsonObject ToJson() => new()
    {
        ["found"] = Found,
        ["kind"] = Kind,
        ["name"] = Name,
        ["line"] = Line,
        ["enclosingItem"] = EnclosingItem,
        ["cargoExpandCommand"] = CargoExpandCommand,
        ["summary"] = Summary,
        ["details"] = Js.StringArray(Details),
    };
}

public static partial class RustAstLite
{
    public static readonly IReadOnlyList<string> DefaultDeriveTraits = ["Debug", "Clone", "PartialEq", "Eq"];

    private sealed class RustLexState
    {
        public int BlockCommentDepth;
        public int? RawStringHashes; // null = not inside raw string
    }

    [GeneratedRegex(@"^#\[\s*(?:(?:[A-Za-z_][A-Za-z0-9_]*::)*test|rstest(?:::[A-Za-z_][A-Za-z0-9_]*)?|test_case)\s*(?:\(|\]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex TestAttributeRegex();

    [GeneratedRegex(@"^(?:pub(?:\s*\([^)]*\))?\s+)?mod\s+([A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.CultureInvariant)]
    private static partial Regex ModRegex();

    [GeneratedRegex(@"^#\[\s*ignore\b", RegexOptions.CultureInvariant)]
    private static partial Regex IgnoreAttrRegex();

    [GeneratedRegex(@"^(?:pub(?:\s*\([^)]*\))?\s+)?(async\s+)?(?:unsafe\s+)?fn\s+([A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^>]*>)?\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex FnRegex();

    [GeneratedRegex(@"^(\s*)(?:pub(?:\s*\([^)]*\))?\s+)?(struct|enum)\s+([A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.CultureInvariant)]
    private static partial Regex DeclRegex();

    [GeneratedRegex(@"^#\[\s*derive\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex DeriveStartRegex();

    [GeneratedRegex(@"\bmacro_rules!\s+([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    private static partial Regex MacroRulesRegex();

    [GeneratedRegex(@"^#\[\s*derive\s*\(([^)]*)\)\s*\]", RegexOptions.CultureInvariant)]
    private static partial Regex DeriveAttrRegex();

    [GeneratedRegex(@"^#\[\s*([A-Za-z_][A-Za-z0-9_:]*)(\([^)]*\))?\s*\]", RegexOptions.CultureInvariant)]
    private static partial Regex AttributeMacroRegex();

    [GeneratedRegex(@"\b([A-Za-z_][A-Za-z0-9_]*(?:::[A-Za-z_][A-Za-z0-9_]*)*)!\s*[(\[{]", RegexOptions.CultureInvariant)]
    private static partial Regex FunctionMacroRegex();

    private static string[] SplitLines(string source) => source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static bool IsIdentChar(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_';

    private static (int Opens, int Closes) ScanRustLineBraces(string line, RustLexState state)
    {
        int opens = 0;
        int closes = 0;
        bool inDouble = false;
        int len = line.Length;
        char At(int i) => i >= 0 && i < len ? line[i] : '\0';

        for (int i = 0; i < len; i++)
        {
            char ch = line[i];
            char next = At(i + 1);

            if (state.BlockCommentDepth > 0)
            {
                if (ch == '/' && next == '*')
                {
                    state.BlockCommentDepth++;
                    i++;
                }
                else if (ch == '*' && next == '/')
                {
                    state.BlockCommentDepth--;
                    i++;
                }
                continue;
            }

            if (state.RawStringHashes is { } wanted)
            {
                if (ch == '"')
                {
                    int hashes = 0;
                    while (i + 1 + hashes < len && line[i + 1 + hashes] == '#' && hashes < wanted)
                        hashes++;
                    if (hashes == wanted)
                    {
                        i += hashes;
                        state.RawStringHashes = null;
                    }
                }
                continue;
            }

            if (inDouble)
            {
                if (ch == '\\')
                {
                    i++;
                    continue;
                }
                if (ch == '"')
                    inDouble = false;
                continue;
            }

            // Line comment
            if (ch == '/' && next == '/')
                break;
            // Nested block comment
            if (ch == '/' && next == '*')
            {
                state.BlockCommentDepth++;
                i++;
                continue;
            }
            // Raw string: r"...", r#"..."#, br#"..."#, cr#"..."#
            if (ch == 'r' || ((ch == 'b' || ch == 'c') && next == 'r'))
            {
                int rIdx = ch == 'r' ? i : i + 1;
                bool boundaryOk = i == 0 || !IsIdentChar(line[i - 1]);
                if (boundaryOk)
                {
                    int h = 0;
                    while (rIdx + 1 + h < len && line[rIdx + 1 + h] == '#') h++;
                    if (rIdx + 1 + h < len && line[rIdx + 1 + h] == '"')
                    {
                        state.RawStringHashes = h;
                        i = rIdx + 1 + h;
                        continue;
                    }
                }
            }
            // Normal string
            if (ch == '"')
            {
                inDouble = true;
                continue;
            }
            // Char literal vs lifetime: `'a'` or `'\''` or `'\u{1234}'` (do NOT confuse with lifetime `'a`)
            if (ch == '\'')
            {
                if (next == '\\')
                {
                    int j = i + 2;
                    while (j < len && line[j] != '\'') j++;
                    if (j < len && line[j] == '\'')
                    {
                        i = j;
                        continue;
                    }
                }
                else if (i + 2 < len && line[i + 2] == '\'')
                {
                    i += 2;
                    continue;
                }
                // Otherwise it's a lifetime like `'a` or `'static` -> do nothing special
                continue;
            }

            if (ch == '{') opens++;
            else if (ch == '}') closes++;
        }

        return (opens, closes);
    }

    private static int FindMatchingClosingBraceLine(string[] lines, int startLine)
    {
        var state = new RustLexState();
        int depth = 0;
        bool sawOpen = false;
        for (int i = startLine; i < lines.Length; i++)
        {
            var (opens, closes) = ScanRustLineBraces(lines[i], state);
            if (opens > 0) sawOpen = true;
            depth += opens - closes;
            if (sawOpen && depth <= 0)
                return i;
        }
        return lines.Length - 1;
    }

    private static bool IsTestAttribute(string trimmed) => TestAttributeRegex().IsMatch(trimmed);

    private sealed class PendingTestAttr
    {
        public int StartLine;
        public string Attr = "";
        public bool Ignored;
    }

    public static List<RustTestInfo> DiscoverRustTests(string source)
    {
        string[] lines = SplitLines(source);
        var tests = new List<RustTestInfo>();

        // Track inline `mod name { ... }` scopes via brace depth stack
        var modStack = new List<(string Name, int CloseAtDepth)>();
        var state = new RustLexState();
        int braceDepth = 0;
        PendingTestAttr? pending = null;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.Trim();
            int depthBefore = braceDepth;

            // Detect inline `mod foo {`
            var modMatch = ModRegex().Match(trimmed);
            if (modMatch.Success)
            {
                modStack.Add((modMatch.Groups[1].Value, depthBefore));
                pending = null;
            }

            if (trimmed.StartsWith("#[", StringComparison.Ordinal))
            {
                if (IsTestAttribute(trimmed))
                {
                    pending = new PendingTestAttr
                    {
                        StartLine = pending?.StartLine ?? i,
                        Attr = trimmed,
                        Ignored = pending?.Ignored ?? false,
                    };
                }
                else if (pending is not null)
                {
                    if (IgnoreAttrRegex().IsMatch(trimmed))
                        pending.Ignored = true;
                }
                else if (IgnoreAttrRegex().IsMatch(trimmed))
                {
                    // Could appear before #[test]
                    pending = new PendingTestAttr { StartLine = i, Attr = "", Ignored = true };
                }
            }
            else if (pending is not null && (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal)))
            {
                // Allow doc comments or blank lines between attributes and fn
            }
            else if (pending is not null)
            {
                var fnMatch = FnRegex().Match(trimmed);
                if (fnMatch.Success && pending.Attr.Length > 0)
                {
                    bool isAsync = fnMatch.Groups[1].Success && fnMatch.Groups[1].Length > 0;
                    string name = fnMatch.Groups[2].Value;
                    int endLine = FindMatchingClosingBraceLine(lines, i);
                    var modulePath = modStack.Select(static m => m.Name).ToList();
                    string fullPath = modulePath.Count > 0 ? $"{string.Join("::", modulePath)}::{name}" : name;
                    tests.Add(new RustTestInfo(name, fullPath, modulePath, pending.Attr, isAsync, pending.Ignored, pending.StartLine, i, endLine));
                }
                pending = null;
            }

            var (opens, closes) = ScanRustLineBraces(line, state);
            braceDepth = Math.Max(0, braceDepth + opens - closes);

            while (modStack.Count > 0 && braceDepth <= modStack[^1].CloseAtDepth)
                modStack.RemoveAt(modStack.Count - 1);
        }

        return tests;
    }

    public static RustTestInfo? FindRustTestAtLine(string source, int lineZeroBased) =>
        DiscoverRustTests(source).Find(t => lineZeroBased >= t.AttrStartLine && lineZeroBased <= t.EndLine);

    private static List<string> ParseDeriveTraitList(string rawAttr)
    {
        int openIdx = rawAttr.IndexOf('(');
        int closeIdx = rawAttr.LastIndexOf(')');
        if (openIdx < 0 || closeIdx <= openIdx) return [];
        return [.. rawAttr[(openIdx + 1)..closeIdx].Split(',').Select(static s => s.Trim()).Where(static s => s.Length > 0)];
    }

    private static int FindTypeDeclEndLine(string[] lines, int declLine)
    {
        // Tuple struct or unit struct ending with `;` before `{`
        for (int i = declLine; i < lines.Length; i++)
        {
            string code = lines[i];
            int commentIdx = code.IndexOf("//", StringComparison.Ordinal);
            if (commentIdx >= 0) code = code[..commentIdx];
            int braceIdx = code.IndexOf('{');
            int semiIdx = code.IndexOf(';');
            if (semiIdx >= 0 && (braceIdx < 0 || semiIdx < braceIdx))
                return i;
            if (braceIdx >= 0)
                return FindMatchingClosingBraceLine(lines, declLine);
        }
        return declLine;
    }

    public static List<RustTypeDeclInfo> DiscoverRustTypeDecls(string source)
    {
        string[] lines = SplitLines(source);
        var decls = new List<RustTypeDeclInfo>();

        for (int i = 0; i < lines.Length; i++)
        {
            var match = DeclRegex().Match(lines[i]);
            if (!match.Success) continue;

            string indent = match.Groups[1].Value;
            string kind = match.Groups[2].Value;
            string name = match.Groups[3].Value;
            int endLine = FindTypeDeclEndLine(lines, i);

            // Walk upwards over contiguous attributes and doc comments
            int startLine = i;
            RustDeriveAttr? deriveAttr = null;
            int j = i - 1;
            while (j >= 0)
            {
                string t = lines[j].Trim();
                if (t.Length == 0)
                {
                    // Stop scanning attributes on blank line
                    break;
                }
                if (t.StartsWith("//", StringComparison.Ordinal))
                {
                    startLine = j;
                    j--;
                    continue;
                }
                if (t.StartsWith("#[", StringComparison.Ordinal))
                {
                    startLine = j;
                    if (DeriveStartRegex().IsMatch(t) && deriveAttr is null)
                        deriveAttr = new RustDeriveAttr(j, j, t, ParseDeriveTraitList(t));
                    j--;
                    continue;
                }
                // Check for multi-line attribute ending with `)]` or `]`
                if (t.EndsWith(']'))
                {
                    int attrStart = j;
                    while (attrStart >= 0 && !lines[attrStart].Trim().StartsWith("#[", StringComparison.Ordinal))
                        attrStart--;
                    if (attrStart >= 0 && lines[attrStart].Trim().StartsWith("#[", StringComparison.Ordinal))
                    {
                        string joined = string.Join(' ', lines[attrStart..(j + 1)].Select(static l => l.Trim()));
                        startLine = attrStart;
                        if (DeriveStartRegex().IsMatch(joined) && deriveAttr is null)
                            deriveAttr = new RustDeriveAttr(attrStart, j, joined, ParseDeriveTraitList(joined));
                        j = attrStart - 1;
                        continue;
                    }
                }
                break;
            }

            decls.Add(new RustTypeDeclInfo(name, kind, i, startLine, endLine, indent, deriveAttr));
        }

        return decls;
    }

    public static RustTypeDeclInfo? FindRustTypeDeclAtLine(string source, int lineZeroBased) =>
        DiscoverRustTypeDecls(source).Find(d => lineZeroBased >= d.StartLine && lineZeroBased <= d.EndLine);

    private static string LastSegment(string path)
    {
        int idx = path.LastIndexOf("::", StringComparison.Ordinal);
        return idx < 0 ? path : path[(idx + 2)..];
    }

    private static bool HasTraitAlready(List<string> existingTraits, string candidate)
    {
        string candShort = LastSegment(candidate);
        return existingTraits.Exists(t => t == candidate || LastSegment(t) == candShort);
    }

    public static DeriveInsertResult InsertOrMergeDeriveTraits(string source, int cursorLine, IReadOnlyList<string>? traits = null)
    {
        traits ??= DefaultDeriveTraits;
        string eol = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized.Split('\n').ToList();

        var decl = FindRustTypeDeclAtLine(normalized, cursorLine);
        if (decl is null)
            return new DeriveInsertResult(false, source, null, null, null, false, [], []);

        var desired = traits.Select(static t => t.Trim()).Where(static t => t.Length > 0).ToList();
        if (desired.Count == 0)
            return new DeriveInsertResult(false, source, decl.Name, decl.Kind, decl.DeclLine, false, [], decl.DeriveAttr?.Traits ?? []);

        if (decl.DeriveAttr is { } derive)
        {
            var existing = derive.Traits.ToList();
            var added = new List<string>();
            foreach (string tr in desired)
            {
                if (!HasTraitAlready(existing, tr))
                {
                    existing.Add(tr);
                    added.Add(tr);
                }
            }
            if (added.Count == 0)
                return new DeriveInsertResult(false, source, decl.Name, decl.Kind, derive.StartLine, true, [], existing);

            string attrLine = lines[derive.StartLine];
            string attrIndent = attrLine[..(attrLine.Length - attrLine.TrimStart().Length)];
            lines.RemoveRange(derive.StartLine, derive.EndLine - derive.StartLine + 1);
            lines.Insert(derive.StartLine, $"{attrIndent}#[derive({string.Join(", ", existing)})]");
            return new DeriveInsertResult(true, string.Join(eol, lines), decl.Name, decl.Kind, derive.StartLine, true, added, existing);
        }

        // Insert right before first non-doc attribute (or directly before the struct/enum declaration)
        int insertAt = decl.DeclLine;
        for (int k = decl.StartLine; k < decl.DeclLine; k++)
        {
            if (lines[k].Trim().StartsWith("#[", StringComparison.Ordinal))
            {
                insertAt = k;
                break;
            }
        }

        lines.Insert(insertAt, $"{decl.Indent}#[derive({string.Join(", ", desired)})]");
        return new DeriveInsertResult(true, string.Join(eol, lines), decl.Name, decl.Kind, insertAt, false, desired, desired);
    }

    public static MacroHintInfo FindMacroInvocationAtLine(string source, int lineZeroBased)
    {
        string[] lines = SplitLines(source);
        string line = lineZeroBased >= 0 && lineZeroBased < lines.Length ? lines[lineZeroBased] : "";
        string trimmed = line.Trim();
        var enclosingType = FindRustTypeDeclAtLine(source, lineZeroBased);

        // 1. macro_rules! definition
        var rulesMatch = MacroRulesRegex().Match(trimmed);
        if (rulesMatch.Success)
        {
            string name = rulesMatch.Groups[1].Value;
            return new MacroHintInfo(
                true, "macro_rules", name, lineZeroBased, name, "cargo expand",
                $"Declarative macro definition `macro_rules! {name}`",
                [
                    $"Macro: {name}! (declarative macro_rules!)",
                    "Tip: Invoke `cargo expand` (install via `cargo install cargo-expand`) or rust-analyzer \"Expand macro recursively\" at a call site.",
                ]);
        }

        // 2. #[derive(...)] attribute
        if (DeriveAttrRegex().IsMatch(trimmed))
        {
            var traits = ParseDeriveTraitList(trimmed);
            string joined = string.Join(", ", traits);
            string? target = enclosingType?.Name;
            string cmd = target is not null ? $"cargo expand {target}" : "cargo expand";
            return new MacroHintInfo(
                true, "derive", joined.Length > 0 ? joined : "derive", lineZeroBased, target, cmd,
                $"Derive macro #[derive({joined})]" + (target is not null ? $" on {enclosingType!.Kind} {target}" : ""),
                [
                    $"Traits: {joined}",
                    $"Target: {target ?? "following item"}",
                    $"CLI expansion: {cmd}",
                    "LSP action: rust-analyzer `rust-analyzer/expandMacro`",
                ]);
        }

        // 3. Attribute proc-macro like #[tokio::main], #[async_trait], #[serde(...)]
        var attrMatch = AttributeMacroRegex().Match(trimmed);
        if (attrMatch.Success)
        {
            string attrName = attrMatch.Groups[1].Value;
            string? target = enclosingType?.Name;
            string cmd = target is not null ? $"cargo expand {target}" : "cargo expand";
            return new MacroHintInfo(
                true, "attribute", attrName, lineZeroBased, target, cmd,
                $"Attribute macro #[{attrName}]",
                [
                    $"Attribute: #[{attrName}{(attrMatch.Groups[2].Success ? attrMatch.Groups[2].Value : "")}]",
                    $"CLI expansion: {cmd}",
                    "LSP action: rust-analyzer `rust-analyzer/expandMacro`",
                ]);
        }

        // 4. Function-like macro invocation: println!(...), vec![...], format!(...), path::my_macro!(...)
        var fnMacroMatch = FunctionMacroRegex().Match(trimmed);
        if (fnMacroMatch.Success)
        {
            string macroName = fnMacroMatch.Groups[1].Value;
            var enclosingTest = FindRustTestAtLine(source, lineZeroBased);
            string? itemPath = enclosingTest?.FullPath ?? enclosingType?.Name;
            string cmd = itemPath is not null ? $"cargo expand {itemPath}" : "cargo expand";
            return new MacroHintInfo(
                true, "function-like", $"{macroName}!", lineZeroBased, itemPath, cmd,
                $"Macro invocation `{macroName}!` at line {lineZeroBased + 1}",
                [
                    $"Macro: {macroName}!",
                    $"CLI expansion: {cmd}",
                    "LSP action: Use rust-analyzer `Expand macro recursively` for live expansion.",
                ]);
        }

        return new MacroHintInfo(
            false, "none", null, lineZeroBased, enclosingType?.Name,
            enclosingType is not null ? $"cargo expand {enclosingType.Name}" : "cargo expand",
            $"No macro invocation detected on line {lineZeroBased + 1}.",
            [
                "Place cursor on a `macro!(...)`, `#[derive(...)]`, or attribute macro line.",
                "You can still inspect crate-wide macro expansion with `cargo expand`.",
            ]);
    }
}
