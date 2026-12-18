// Pure TypeScript / JavaScript AST-lite refactoring engine (port of src/refactor/tsRefactorEngine.ts):
// - OrganizeImportsText: deduplicates, merges, and groups ESM imports (side-effect, node:*, external, aliased, relative)
// - ConvertToArrowFunctionText: converts function declarations at cursor to arrow functions
// - ToggleAsyncAwaitText: toggles async keyword & Promise<T> return type annotation
// - BuildTsConfigTemplate: generates clean modern tsconfig.json presets
//
// Regular expressions are the TS ones with JavaScript semantics spelled out: `.` excludes line terminators, `$` is
// end of input (\z), \w / \d are ASCII.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AwaTypeScript;

public sealed record OrganizeImportsOptions
{
    public bool? SingleQuote { get; init; }
    /// <summary><c>ignore</c> | <c>insert</c> | <c>remove</c>.</summary>
    public string? Semicolons { get; init; }
}

public sealed record ArrowConversionResult(string Text, bool Changed, string? FunctionName = null);

public sealed record AsyncToggleResult(string Text, bool Changed, bool? IsAsync = null);

public static partial class TsRefactorEngine
{
    public static readonly IReadOnlyList<string> TsConfigPresets = ["node-esm", "react-app", "library", "strict-ts5"];

    private sealed class ParsedNamedSpecifier(string imported, string local, bool isType)
    {
        public string Imported { get; } = imported;
        public string Local { get; } = local;
        public bool IsType { get; set; } = isType;
    }

    private sealed class ParsedImportStmt
    {
        /// <summary><c>side-effect</c> | <c>standard</c>.</summary>
        public required string Kind { get; init; }
        public required string ModuleSpecifier { get; init; }
        public bool IsTypeOnly { get; init; }
        public string? DefaultImport { get; set; }
        public string? NamespaceImport { get; init; }
        public List<ParsedNamedSpecifier> NamedSpecifiers { get; init; } = [];
        public int OriginalIndex { get; init; }

        public ParsedImportStmt CloneShallow() => new()
        {
            Kind = Kind,
            ModuleSpecifier = ModuleSpecifier,
            IsTypeOnly = IsTypeOnly,
            DefaultImport = DefaultImport,
            NamespaceImport = NamespaceImport,
            NamedSpecifiers = [.. NamedSpecifiers],
            OriginalIndex = OriginalIndex,
        };
    }

    private static int ClassifyImportGroup(string specifier, bool isSideEffect)
    {
        if (isSideEffect) return 0;
        if (specifier.StartsWith("node:", StringComparison.Ordinal)) return 1;
        if (specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal) || specifier == "." || specifier == "..") return 4;
        if (specifier.StartsWith("@/", StringComparison.Ordinal) || specifier.StartsWith("~/", StringComparison.Ordinal) || specifier.StartsWith('#')) return 3;
        return 2;
    }

    [GeneratedRegex(@"//[^\n]*")]
    private static partial Regex LineCommentRe();

    [GeneratedRegex(@"/\*[\s\S]*?\*/")]
    private static partial Regex BlockCommentRe();

    [GeneratedRegex(@"^type\s+([^\n\r\u2028\u2029]+)\z")]
    private static partial Regex TypePrefixRe();

    [GeneratedRegex(@"^([A-Za-z_$][A-Za-z0-9_$]*)\s+as\s+([A-Za-z_$][A-Za-z0-9_$]*)\z")]
    private static partial Regex AliasRe();

    private static List<ParsedNamedSpecifier> ParseNamedList(string inner)
    {
        string cleaned = BlockCommentRe().Replace(LineCommentRe().Replace(inner, ""), "");
        var items = new List<ParsedNamedSpecifier>();
        foreach (string rawPart in cleaned.Split(','))
        {
            string part = JsTrim(rawPart);
            if (part.Length == 0) continue;
            var typeMatch = TypePrefixRe().Match(part);
            bool isType = typeMatch.Success;
            string body = isType ? JsTrim(typeMatch.Groups[1].Value) : part;
            var aliasMatch = AliasRe().Match(body);
            if (aliasMatch.Success)
                items.Add(new ParsedNamedSpecifier(aliasMatch.Groups[1].Value, aliasMatch.Groups[2].Value, isType));
            else
                items.Add(new ParsedNamedSpecifier(body, body, isType));
        }
        return items;
    }

    [GeneratedRegex(@";\z")]
    private static partial Regex TrailingSemicolonRe();

    [GeneratedRegex(@"^import\s+['""]([^'""]+)['""]\z")]
    private static partial Regex SideEffectImportRe();

    [GeneratedRegex(@"^import\s+(type\s+)?([\s\S]+?)\s+from\s+['""]([^'""]+)['""]\z")]
    private static partial Regex FromImportRe();

    [GeneratedRegex(@"^\*\s+as\s+([A-Za-z_$][A-Za-z0-9_$]*)\z")]
    private static partial Regex NamespaceClauseRe();

    private static ParsedImportStmt? ParseSingleImportStatement(string stmtText, int originalIndex)
    {
        string trimmed = JsTrim(TrailingSemicolonRe().Replace(JsTrim(stmtText), "", 1));
        if (!trimmed.StartsWith("import", StringComparison.Ordinal)) return null;

        // Side-effect import: import 'mod'
        var sideEffect = SideEffectImportRe().Match(trimmed);
        if (sideEffect.Success)
        {
            return new ParsedImportStmt
            {
                Kind = "side-effect",
                ModuleSpecifier = sideEffect.Groups[1].Value,
                OriginalIndex = originalIndex,
            };
        }

        var fromMatch = FromImportRe().Match(trimmed);
        if (!fromMatch.Success) return null;

        bool isTypeOnly = fromMatch.Groups[1].Success;
        string clause = JsTrim(fromMatch.Groups[2].Value);
        string moduleSpecifier = fromMatch.Groups[3].Value;

        string? defaultImport = null;
        string? namespaceImport = null;
        var namedSpecifiers = new List<ParsedNamedSpecifier>();

        if (clause.StartsWith('*'))
        {
            var ns = NamespaceClauseRe().Match(clause);
            if (!ns.Success) return null;
            namespaceImport = ns.Groups[1].Value;
        }
        else if (clause.StartsWith('{'))
        {
            int closeIdx = clause.LastIndexOf('}');
            if (closeIdx < 0) return null;
            namedSpecifiers = ParseNamedList(clause[1..closeIdx]);
        }
        else
        {
            int commaIdx = clause.IndexOf(',');
            if (commaIdx < 0)
            {
                defaultImport = JsTrim(clause);
            }
            else
            {
                defaultImport = JsTrim(clause[..commaIdx]);
                string rest = JsTrim(clause[(commaIdx + 1)..]);
                if (rest.StartsWith('*'))
                {
                    var ns = NamespaceClauseRe().Match(rest);
                    if (ns.Success) namespaceImport = ns.Groups[1].Value;
                }
                else if (rest.StartsWith('{'))
                {
                    int closeIdx = rest.LastIndexOf('}');
                    if (closeIdx >= 0)
                        namedSpecifiers = ParseNamedList(rest[1..closeIdx]);
                }
            }
        }

        return new ParsedImportStmt
        {
            Kind = "standard",
            ModuleSpecifier = moduleSpecifier,
            IsTypeOnly = isTypeOnly,
            DefaultImport = defaultImport,
            NamespaceImport = namespaceImport,
            NamedSpecifiers = namedSpecifiers,
            OriginalIndex = originalIndex,
        };
    }

    private static string FormatImportStatement(ParsedImportStmt stmt, string quote, string semi)
    {
        string mod = $"{quote}{stmt.ModuleSpecifier}{quote}";
        if (stmt.Kind == "side-effect")
            return $"import {mod}{semi}";

        string typePrefix = stmt.IsTypeOnly ? "type " : "";
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(stmt.DefaultImport))
            parts.Add(stmt.DefaultImport);
        if (!string.IsNullOrEmpty(stmt.NamespaceImport))
            parts.Add($"* as {stmt.NamespaceImport}");
        if (stmt.NamedSpecifiers.Count > 0)
        {
            var sorted = JsCollator.StableSorted(stmt.NamedSpecifiers, static (a, b) =>
            {
                if (a.IsType != b.IsType) return a.IsType ? 1 : -1;
                int c = JsCollator.Compare(a.Imported, b.Imported);
                return c != 0 ? c : JsCollator.Compare(a.Local, b.Local);
            });
            var formatted = sorted.Select(sp =>
            {
                string prefix = !stmt.IsTypeOnly && sp.IsType ? "type " : "";
                return sp.Imported == sp.Local ? $"{prefix}{sp.Imported}" : $"{prefix}{sp.Imported} as {sp.Local}";
            });
            parts.Add($"{{ {string.Join(", ", formatted)} }}");
        }

        return $"import {typePrefix}{string.Join(", ", parts)} from {mod}{semi}";
    }

    [GeneratedRegex(@"^['""]use (?:strict|client|server)['""];?\z")]
    private static partial Regex DirectivePrologueRe();

    [GeneratedRegex(@"^import(?:\s|['""{*])")]
    private static partial Regex ImportStartRe();

    [GeneratedRegex(@"^import\s+['""][^'""]+['""]\s*;?\z")]
    private static partial Regex SideEffectTerminatorRe();

    [GeneratedRegex(@"\bfrom\s+['""][^'""]+['""]\s*;?\z")]
    private static partial Regex FromTerminatorRe();

    public static string OrganizeImportsText(string source, OrganizeImportsOptions? options = null)
    {
        string normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');
        string quote = options?.SingleQuote == false ? "\"" : "'";
        string semi = options?.Semicolons == "remove" ? "" : ";";

        // Preserve leading shebang, comments, triple-slash directives, and directive prologues ('use strict', 'use client')
        int idx = 0;
        var headerLines = new List<string>();
        while (idx < lines.Length)
        {
            string trimmed = JsTrim(lines[idx]);
            if (trimmed.Length == 0 ||
                trimmed.StartsWith("#!", StringComparison.Ordinal) ||
                trimmed.StartsWith("//", StringComparison.Ordinal) ||
                DirectivePrologueRe().IsMatch(trimmed))
            {
                headerLines.Add(lines[idx]);
                idx++;
                continue;
            }
            if (trimmed.StartsWith("/*", StringComparison.Ordinal))
            {
                while (idx < lines.Length)
                {
                    headerLines.Add(lines[idx]);
                    bool closed = lines[idx].Contains("*/", StringComparison.Ordinal);
                    idx++;
                    if (closed) break;
                }
                continue;
            }
            break;
        }

        // Collect contiguous top-level import block (allowing blank lines between imports)
        var parsedImports = new List<ParsedImportStmt>();
        int scanIdx = idx;
        int lastImportEnd = idx;
        int orderCounter = 0;

        while (scanIdx < lines.Length)
        {
            string trimmed = JsTrim(lines[scanIdx]);
            if (trimmed.Length == 0)
            {
                scanIdx++;
                continue;
            }
            if (!ImportStartRe().IsMatch(trimmed) || trimmed.StartsWith("import(", StringComparison.Ordinal) || trimmed.StartsWith("import.", StringComparison.Ordinal))
                break;

            // Accumulate multi-line import statement until from '...' or side-effect '...'
            var chunk = new List<string> { lines[scanIdx] };
            int endIdx = scanIdx;
            while (endIdx < lines.Length)
            {
                string joined = JsTrim(string.Join('\n', chunk));
                if (SideEffectTerminatorRe().IsMatch(joined) || FromTerminatorRe().IsMatch(joined))
                    break;
                endIdx++;
                if (endIdx < lines.Length)
                    chunk.Add(lines[endIdx]);
            }

            var parsed = ParseSingleImportStatement(string.Join('\n', chunk), orderCounter++);
            if (parsed is null)
                break;
            parsedImports.Add(parsed);
            scanIdx = endIdx + 1;
            lastImportEnd = scanIdx;
        }

        if (parsedImports.Count == 0)
            return normalized;

        // Deduplicate & merge imports sharing moduleSpecifier + kind + isTypeOnly (when namespace doesn't conflict)
        var sideEffects = new List<ParsedImportStmt>();
        var seenSideEffects = new HashSet<string>(StringComparer.Ordinal);
        var mergedOrder = new List<string>();
        var mergedStandard = new Dictionary<string, ParsedImportStmt>(StringComparer.Ordinal);
        var extraStandard = new List<ParsedImportStmt>();

        foreach (var imp in parsedImports)
        {
            if (imp.Kind == "side-effect")
            {
                if (seenSideEffects.Add(imp.ModuleSpecifier))
                    sideEffects.Add(imp);
                continue;
            }

            if (!string.IsNullOrEmpty(imp.NamespaceImport))
            {
                string nsKey = $"ns|{(imp.IsTypeOnly ? "type" : "val")}|{imp.ModuleSpecifier}|{imp.NamespaceImport}|{imp.DefaultImport ?? ""}";
                if (!mergedStandard.ContainsKey(nsKey))
                {
                    mergedStandard[nsKey] = imp.CloneShallow();
                    mergedOrder.Add(nsKey);
                }
                continue;
            }

            string key = $"std|{(imp.IsTypeOnly ? "type" : "val")}|{imp.ModuleSpecifier}";
            if (!mergedStandard.TryGetValue(key, out var existing))
            {
                mergedStandard[key] = imp.CloneShallow();
                mergedOrder.Add(key);
            }
            else
            {
                if (!string.IsNullOrEmpty(imp.DefaultImport) && string.IsNullOrEmpty(existing.DefaultImport))
                {
                    existing.DefaultImport = imp.DefaultImport;
                }
                else if (!string.IsNullOrEmpty(imp.DefaultImport) && !string.IsNullOrEmpty(existing.DefaultImport) && imp.DefaultImport != existing.DefaultImport)
                {
                    extraStandard.Add(imp);
                    continue;
                }
                foreach (var sp in imp.NamedSpecifiers)
                {
                    var dup = existing.NamedSpecifiers.Find(e => e.Imported == sp.Imported && e.Local == sp.Local);
                    if (dup is null)
                        existing.NamedSpecifiers.Add(sp);
                    else if (!sp.IsType && dup.IsType)
                        dup.IsType = false; // Value import supersedes type-only import of same binding
                }
            }
        }

        var allStandard = JsCollator.StableSorted(
            mergedOrder.Select(k => mergedStandard[k]).Concat(extraStandard),
            static (a, b) =>
            {
                int ga = ClassifyImportGroup(a.ModuleSpecifier, false);
                int gb = ClassifyImportGroup(b.ModuleSpecifier, false);
                if (ga != gb) return ga - gb;
                int modCmp = JsCollator.Compare(a.ModuleSpecifier, b.ModuleSpecifier);
                if (modCmp != 0) return modCmp;
                if (a.IsTypeOnly != b.IsTypeOnly) return a.IsTypeOnly ? 1 : -1;
                return a.OriginalIndex - b.OriginalIndex;
            });

        var groupedBlocks = new List<string>();
        if (sideEffects.Count > 0)
            groupedBlocks.Add(string.Join('\n', sideEffects.Select(s => FormatImportStatement(s, quote, semi))));

        int currentGroup = -1;
        var currentLines = new List<string>();
        foreach (var imp in allStandard)
        {
            int g = ClassifyImportGroup(imp.ModuleSpecifier, false);
            if (g != currentGroup)
            {
                if (currentLines.Count > 0)
                    groupedBlocks.Add(string.Join('\n', currentLines));
                currentGroup = g;
                currentLines = [];
            }
            currentLines.Add(FormatImportStatement(imp, quote, semi));
        }
        if (currentLines.Count > 0)
            groupedBlocks.Add(string.Join('\n', currentLines));

        // Trim trailing blank lines from headerLines
        while (headerLines.Count > 0 && JsTrim(headerLines[^1]).Length == 0)
            headerLines.RemoveAt(headerLines.Count - 1);

        // Skip leading blank lines of remainder
        int restStart = lastImportEnd;
        while (restStart < lines.Length && JsTrim(lines[restStart]).Length == 0)
            restStart++;
        var restLines = lines[Math.Min(restStart, lines.Length)..];

        var outSections = new List<string>();
        if (headerLines.Count > 0)
            outSections.Add(string.Join('\n', headerLines));
        outSections.Add(string.Join("\n\n", groupedBlocks));
        if (restLines.Length > 0)
            outSections.Add(string.Join('\n', restLines));

        string result = string.Join("\n\n", outSections);
        return normalized.EndsWith('\n') && !result.EndsWith('\n') ? $"{result}\n" : result;
    }

    /// <summary>Finds the closing brace matching the '{' at <paramref name="openBraceIdx"/> (skipping strings and comments); -1 when unbalanced.</summary>
    private static int FindMatchingBrace(string source, int openBraceIdx)
    {
        int depth = 0;
        int i = openBraceIdx;
        int len = source.Length;
        bool inSingle = false;
        bool inDouble = false;
        bool inTemplate = false;

        while (i < len)
        {
            char ch = source[i];
            if (inSingle)
            {
                if (ch == '\\') { i += 2; continue; }
                if (ch == '\'') inSingle = false;
                i++;
                continue;
            }
            if (inDouble)
            {
                if (ch == '\\') { i += 2; continue; }
                if (ch == '"') inDouble = false;
                i++;
                continue;
            }
            if (inTemplate)
            {
                if (ch == '\\') { i += 2; continue; }
                if (ch == '`') inTemplate = false;
                i++;
                continue;
            }
            char next = i + 1 < len ? source[i + 1] : '\0';
            if (ch == '/' && next == '/')
            {
                i += 2;
                while (i < len && source[i] != '\n') i++;
                continue;
            }
            if (ch == '/' && next == '*')
            {
                i += 2;
                while (i < len && !(source[i] == '*' && i + 1 < len && source[i + 1] == '/')) i++;
                i = Math.Min(len, i + 2);
                continue;
            }
            if (ch == '\'') { inSingle = true; i++; continue; }
            if (ch == '"') { inDouble = true; i++; continue; }
            if (ch == '`') { inTemplate = true; i++; continue; }
            if (ch == '{')
            {
                depth++;
            }
            else if (ch == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
            i++;
        }
        return -1;
    }

    [GeneratedRegex(@"^(\s*)(export\s+(?:default\s+)?)?(async\s+)?function\s+([A-Za-z_$][A-Za-z0-9_$]*)\s*(<[^>]+>)?\s*\(([^)]*)\)(\s*:\s*[^\{]+?)?\s*\{")]
    private static partial Regex FunctionDeclRe();

    [GeneratedRegex(@"\bdefault\b")]
    private static partial Regex DefaultWordRe();

    /// <summary>Converts a <c>function</c> declaration at or near <paramref name="cursorLine"/> (0-based) into <c>const name = (...) =&gt; { ... };</c>.</summary>
    public static ArrowConversionResult ConvertToArrowFunctionText(string source, int cursorLine = 0)
    {
        string normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');
        int clampedLine = Math.Max(0, Math.Min(cursorLine, Math.Max(0, lines.Length - 1)));

        // Search at cursorLine, then upward up to 10 lines, then downward up to 5 lines
        var candidateOrder = new List<int> { clampedLine };
        for (int d = 1; d <= 10; d++)
        {
            if (clampedLine - d >= 0) candidateOrder.Add(clampedLine - d);
        }
        for (int d = 1; d <= 5; d++)
        {
            if (clampedLine + d < lines.Length) candidateOrder.Add(clampedLine + d);
        }

        int targetLine = -1;
        Match? match = null;
        foreach (int lineIdx in candidateOrder)
        {
            var m = FunctionDeclRe().Match(lines[lineIdx]);
            if (m.Success)
            {
                targetLine = lineIdx;
                match = m;
                break;
            }
        }

        if (targetLine < 0 || match is null)
            return new ArrowConversionResult(normalized, false);

        string indent = match.Groups[1].Value;
        string exportPrefix = match.Groups[2].Value;
        string asyncPrefix = match.Groups[3].Value;
        string fnName = match.Groups[4].Value;
        string generics = match.Groups[5].Value;
        string parameters = match.Groups[6].Value;
        string returnType = JsTrimEnd(match.Groups[7].Value);

        bool isDefaultExport = DefaultWordRe().IsMatch(exportPrefix);
        string effectiveExport = isDefaultExport ? "" : exportPrefix;

        string replacementHeader = $"{indent}{effectiveExport}const {fnName} = {asyncPrefix}{generics}({parameters}){returnType} => {{";

        // Locate opening brace offset in full string so we can append `;` after the matching closing `}`
        int lineStartOffset = 0;
        for (int i = 0; i < targetLine; i++)
            lineStartOffset += lines[i].Length + 1;
        int matchLength = match.Length;
        int openBraceInLine = lines[targetLine].IndexOf('{', matchLength - 1);
        int openBraceGlobal = lineStartOffset + openBraceInLine;
        int closeBraceGlobal = FindMatchingBrace(normalized, openBraceGlobal);

        string beforeHeader = normalized[..lineStartOffset];
        string afterHeader = normalized[(lineStartOffset + matchLength)..];
        string updated = beforeHeader + replacementHeader + afterHeader;

        if (closeBraceGlobal >= 0)
        {
            int delta = replacementHeader.Length - matchLength;
            int adjustedClose = closeBraceGlobal + delta;
            string afterClose = updated[(adjustedClose + 1)..];
            if (!afterClose.StartsWith(';'))
            {
                string suffix = isDefaultExport ? $";\n{indent}export default {fnName};" : ";";
                updated = updated[..(adjustedClose + 1)] + suffix + afterClose;
            }
            else if (isDefaultExport)
            {
                updated = updated[..(adjustedClose + 2)] + $"\n{indent}export default {fnName};" + updated[(adjustedClose + 2)..];
            }
        }

        return new ArrowConversionResult(updated, true, fnName);
    }

    [GeneratedRegex(@"^Promise\s*<")]
    private static partial Regex PromisePrefixRe();

    [GeneratedRegex(@"^Promise\s*<\s*([\s\S]+?)\s*>\z")]
    private static partial Regex PromiseUnwrapRe();

    private static string WrapReturnTypeInPromise(string retType)
    {
        string trimmed = JsTrim(retType);
        if (trimmed.Length == 0) return "";
        if (PromisePrefixRe().IsMatch(trimmed)) return trimmed;
        return $"Promise<{trimmed}>";
    }

    private static string UnwrapReturnTypeFromPromise(string retType)
    {
        string trimmed = JsTrim(retType);
        var m = PromiseUnwrapRe().Match(trimmed);
        return m.Success ? JsTrim(m.Groups[1].Value) : trimmed;
    }

    // 1. Standard function declaration
    [GeneratedRegex(@"^(\s*(?:export\s+(?:default\s+)?)?)(async\s+)?(function\s+[A-Za-z_$][A-Za-z0-9_$]*\s*(?:<[^>]+>)?\s*\([^)]*\))(\s*:\s*([^\{]+?))?(\s*\{[^\n\r\u2028\u2029]*)\z")]
    private static partial Regex ToggleFnDeclRe();

    // 2. Arrow function assignment: const foo = async (...) : Ret =>
    [GeneratedRegex(@"^(\s*(?:export\s+)?(?:const|let|var)\s+[A-Za-z_$][A-Za-z0-9_$]*\s*=\s*)(async\s+)?((?:<[^>]+>)?\s*\([^)]*\))(\s*:\s*([^=]+?))?(\s*=>[^\n\r\u2028\u2029]*)\z")]
    private static partial Regex ToggleArrowRe();

    // 3. Class method: public async fetch(id: string): Promise<User> {
    [GeneratedRegex(@"^(\s*(?:(?:public|private|protected|static|override)\s+)*)(async\s+)?([A-Za-z_$][A-Za-z0-9_$]*\s*(?:<[^>]+>)?\s*\([^)]*\))(\s*:\s*([^\{]+?))?(\s*\{[^\n\r\u2028\u2029]*)\z")]
    private static partial Regex ToggleMethodRe();

    [GeneratedRegex(@"[(<\s]")]
    private static partial Regex MethodNameSplitRe();

    private static readonly HashSet<string> ControlKeywords = new(StringComparer.Ordinal) { "if", "for", "while", "switch", "catch", "with" };

    private static string ToggledLine(Match m, out bool wasAsync)
    {
        wasAsync = m.Groups[2].Success;
        string nextAsync = wasAsync ? "" : "async ";
        string? rawRet = m.Groups[5].Success ? JsTrim(m.Groups[5].Value) : null;
        string nextRet = rawRet is { Length: > 0 }
            ? $": {(wasAsync ? UnwrapReturnTypeFromPromise(rawRet) : WrapReturnTypeInPromise(rawRet))}"
            : "";
        return $"{m.Groups[1].Value}{nextAsync}{m.Groups[3].Value}{nextRet}{m.Groups[6].Value}";
    }

    /// <summary>
    /// Toggles <c>async</c> on a function declaration, arrow function, or class method at/near <paramref name="cursorLine"/>
    /// (0-based), wrapping or unwrapping <c>Promise&lt;T&gt;</c> return types.
    /// </summary>
    public static AsyncToggleResult ToggleAsyncAwaitText(string source, int cursorLine = 0)
    {
        string normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');
        int clampedLine = Math.Max(0, Math.Min(cursorLine, Math.Max(0, lines.Length - 1)));

        var candidateOrder = new List<int> { clampedLine };
        for (int d = 1; d <= 8; d++)
        {
            if (clampedLine - d >= 0) candidateOrder.Add(clampedLine - d);
        }

        foreach (int lineIdx in candidateOrder)
        {
            string line = lines[lineIdx];

            var mFn = ToggleFnDeclRe().Match(line);
            if (mFn.Success)
            {
                lines[lineIdx] = ToggledLine(mFn, out bool wasAsync);
                return new AsyncToggleResult(string.Join('\n', lines), true, !wasAsync);
            }

            var mArrow = ToggleArrowRe().Match(line);
            if (mArrow.Success)
            {
                lines[lineIdx] = ToggledLine(mArrow, out bool wasAsync);
                return new AsyncToggleResult(string.Join('\n', lines), true, !wasAsync);
            }

            var mMethod = ToggleMethodRe().Match(line);
            if (mMethod.Success)
            {
                string nameToken = MethodNameSplitRe().Split(mMethod.Groups[3].Value)[0];
                if (!ControlKeywords.Contains(nameToken) && nameToken != "constructor")
                {
                    lines[lineIdx] = ToggledLine(mMethod, out bool wasAsync);
                    return new AsyncToggleResult(string.Join('\n', lines), true, !wasAsync);
                }
            }
        }

        return new AsyncToggleResult(normalized, false);
    }

    public static bool IsTsConfigPreset(string? preset) => preset is "node-esm" or "react-app" or "library" or "strict-ts5";

    /// <summary><c>JSON.stringify(template, null, 2) + '\n'</c> for one of <see cref="TsConfigPresets"/>.</summary>
    public static string BuildTsConfigTemplate(string preset = "node-esm")
    {
        JsonObject template = preset switch
        {
            "react-app" => new JsonObject
            {
                ["compilerOptions"] = new JsonObject
                {
                    ["target"] = "ES2022",
                    ["module"] = "ESNext",
                    ["moduleResolution"] = "Bundler",
                    ["lib"] = JsJson.StringArray(["ES2022", "DOM", "DOM.Iterable"]),
                    ["jsx"] = "react-jsx",
                    ["strict"] = true,
                    ["noEmit"] = true,
                    ["isolatedModules"] = true,
                    ["skipLibCheck"] = true,
                    ["resolveJsonModule"] = true,
                    ["allowImportingTsExtensions"] = true,
                },
                ["include"] = JsJson.StringArray(["src"]),
                ["exclude"] = JsJson.StringArray(["node_modules", "dist"]),
            },
            "library" => new JsonObject
            {
                ["compilerOptions"] = new JsonObject
                {
                    ["target"] = "ES2022",
                    ["module"] = "NodeNext",
                    ["moduleResolution"] = "NodeNext",
                    ["declaration"] = true,
                    ["declarationMap"] = true,
                    ["sourceMap"] = true,
                    ["strict"] = true,
                    ["verbatimModuleSyntax"] = true,
                    ["isolatedModules"] = true,
                    ["skipLibCheck"] = true,
                    ["outDir"] = "./dist",
                    ["rootDir"] = "./src",
                },
                ["include"] = JsJson.StringArray(["src/**/*.ts"]),
                ["exclude"] = JsJson.StringArray(["node_modules", "dist", "**/*.test.ts"]),
            },
            "strict-ts5" => new JsonObject
            {
                ["compilerOptions"] = new JsonObject
                {
                    ["target"] = "ESNext",
                    ["module"] = "NodeNext",
                    ["moduleResolution"] = "NodeNext",
                    ["strict"] = true,
                    ["erasableSyntaxOnly"] = true,
                    ["verbatimModuleSyntax"] = true,
                    ["noUncheckedIndexedAccess"] = true,
                    ["exactOptionalPropertyTypes"] = true,
                    ["noImplicitOverride"] = true,
                    ["noEmit"] = true,
                    ["skipLibCheck"] = true,
                },
                ["include"] = JsJson.StringArray(["src/**/*.ts", "test/**/*.ts"]),
                ["exclude"] = JsJson.StringArray(["node_modules", "dist"]),
            },
            _ => new JsonObject
            {
                ["compilerOptions"] = new JsonObject
                {
                    ["target"] = "ES2024",
                    ["module"] = "NodeNext",
                    ["moduleResolution"] = "NodeNext",
                    ["lib"] = JsJson.StringArray(["ES2024"]),
                    ["strict"] = true,
                    ["esModuleInterop"] = true,
                    ["skipLibCheck"] = true,
                    ["forceConsistentCasingInFileNames"] = true,
                    ["resolveJsonModule"] = true,
                    ["isolatedModules"] = true,
                    ["noUncheckedIndexedAccess"] = true,
                    ["outDir"] = "./dist",
                    ["rootDir"] = "./src",
                },
                ["include"] = JsJson.StringArray(["src/**/*.ts"]),
                ["exclude"] = JsJson.StringArray(["node_modules", "dist"]),
            },
        };
        return JsJson.Stringify(template) + "\n";
    }

    /// <summary>JavaScript <c>String.prototype.trim</c>.</summary>
    internal static string JsTrim(string s)
    {
        int start = 0;
        int end = s.Length;
        while (start < end && PackageWorkspace.IsJsWhitespace(s[start])) start++;
        while (end > start && PackageWorkspace.IsJsWhitespace(s[end - 1])) end--;
        return start == 0 && end == s.Length ? s : s[start..end];
    }

    internal static string JsTrimEnd(string s)
    {
        int end = s.Length;
        while (end > 0 && PackageWorkspace.IsJsWhitespace(s[end - 1])) end--;
        return end == s.Length ? s : s[..end];
    }
}
