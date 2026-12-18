// Port of src/utils/csharpAstLite.ts.
// Zero-dependency C# 1..15 lexer & AST-lite structural parser.
// Accurately skips // comments, /// XML doc comments, /* */ comments, normal strings,
// verbatim @"..." strings, interpolated $"..." / $@"..." strings, and C# 11+ raw string literals """...""".
//
// JS → .NET regex notes (all patterns keep the exact TS semantics):
//   * JS `\s` is spelled out as JsWs (the ECMAScript WhiteSpace + LineTerminator set; .NET `\s` differs: it has U+0085, lacks U+FEFF).
//   * JS `\w` / `\b` are ASCII-only; .NET's are Unicode, so `\w` → [A-Za-z0-9_] and `\b` → ASCII look-arounds.
//   * JS `.` excludes \n \r U+2028 U+2029 (.NET only excludes \n) → JsDot.
//   * JS `$` (no /m) only matches at the very end; .NET `$` also matches before a final \n → `\z`.
//   * JS String.prototype.trim() uses the same JS whitespace set → JsTrim.

using System.Text;
using System.Text.RegularExpressions;

namespace AwaCSharp;

public sealed record CSharpUsingDirective
{
    public string Raw { get; init; } = "";
    public int LineStart { get; init; }
    public int LineEnd { get; init; }
    public int OffsetStart { get; init; }
    public int OffsetEnd { get; init; }
    public bool IsGlobal { get; init; }
    public bool IsStatic { get; init; }
    public string? Alias { get; init; }
    public string Target { get; init; } = "";
}

public sealed record CSharpNamespaceDecl
{
    /// <summary>'file-scoped' | 'block-scoped'.</summary>
    public string Kind { get; init; } = "file-scoped";
    public string Name { get; init; } = "";
    public int LineStart { get; init; }
    public int LineEnd { get; init; }
    public int HeaderOffsetStart { get; init; }
    public int HeaderOffsetEnd { get; init; }
    public int? OpenBraceOffset { get; init; }
    public int? CloseBraceOffset { get; init; }
    public int? CloseBraceLine { get; init; }
}

public sealed record CSharpParameterInfo
{
    public string Raw { get; init; } = "";
    public IReadOnlyList<string> Modifiers { get; init; } = [];
    public string Type { get; init; } = "";
    public string Name { get; init; } = "";
    public string? DefaultValue { get; init; }
}

public sealed record CSharpMemberInfo
{
    /// <summary>'field' | 'property' | 'method' | 'constructor' | 'event' | 'constant'.</summary>
    public string Kind { get; init; } = "field";
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public IReadOnlyList<string> Modifiers { get; init; } = [];
    public bool IsPublic { get; init; }
    public bool IsStatic { get; init; }
    public bool IsAsync { get; init; }
    public IReadOnlyList<string> TypeParameters { get; init; } = [];
    public IReadOnlyList<CSharpParameterInfo> Parameters { get; init; } = [];
    public string Signature { get; init; } = "";
    public int LineStart { get; init; }
    public int LineEnd { get; init; }
    public int OffsetStart { get; init; }
    public int OffsetEnd { get; init; }
    public string Indent { get; init; } = "";
}

public sealed record CSharpTypeDecl
{
    /// <summary>'class' | 'struct' | 'record' | 'record struct' | 'record class' | 'interface' | 'enum' | 'union'.</summary>
    public string Kind { get; init; } = "class";
    public string Name { get; init; } = "";
    public IReadOnlyList<string> Modifiers { get; init; } = [];
    public IReadOnlyList<string> TypeParameters { get; init; } = [];
    public IReadOnlyList<string> BaseTypes { get; init; } = [];
    public int LineStart { get; init; }
    public int LineEnd { get; init; }
    public int HeaderOffsetStart { get; init; }
    public int HeaderOffsetEnd { get; init; }
    public int? OpenBraceOffset { get; init; }
    public int? CloseBraceOffset { get; init; }
    public string Indent { get; init; } = "";
    public IReadOnlyList<CSharpMemberInfo> Members { get; init; } = [];
}

public sealed record ParsedCSharpDocument
{
    public string Source { get; init; } = "";
    /// <summary>"\r\n" | "\n".</summary>
    public string Eol { get; init; } = "\n";
    public IReadOnlyList<CSharpUsingDirective> Usings { get; init; } = [];
    public CSharpNamespaceDecl? NamespaceDecl { get; init; }
    public IReadOnlyList<CSharpTypeDecl> Types { get; init; } = [];
    public IReadOnlySet<string> CodeIdentifiers { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

public static partial class CSharpAstLite
{
    // ---- JS-compatible regex building blocks (compile-time constants so they can feed [GeneratedRegex]) ----
    internal const string JsWs = "[\\t\\n\\v\\f\\r \\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff]";
    internal const string JsWordChar = "[A-Za-z0-9_]";
    internal const string JsDot = "[^\\n\\r\\u2028\\u2029]";
    internal const string WordStart = "(?<!" + JsWordChar + ")";
    internal const string WordEnd = "(?!" + JsWordChar + ")";
    private const string Ident = "[A-Za-z_@][A-Za-z0-9_]*";

    private static readonly HashSet<string> CSharpModifiers = new(StringComparer.Ordinal)
    {
        "public", "private", "protected", "internal", "static", "readonly", "const",
        "volatile", "extern", "virtual", "override", "abstract", "sealed", "partial",
        "async", "unsafe", "safe", "file", "required", "scoped", "closed", "new", "ref",
    };

    private static readonly HashSet<string> NonMemberKeywords = new(StringComparer.Ordinal)
    {
        "if", "else", "for", "foreach", "while", "do", "switch", "case", "default",
        "return", "yield", "throw", "try", "catch", "finally", "using", "lock",
        "checked", "unchecked", "fixed", "namespace", "class", "struct", "interface",
        "enum", "record", "union", "get", "set", "init", "add", "remove",
    };

    [GeneratedRegex("^" + JsWs + "*(?:\\[[^\\]]*\\]" + JsWs + "*)+")]
    private static partial Regex LeadingAttributesRegex();

    [GeneratedRegex("^(this|params|ref" + JsWs + "+readonly|ref|out|in|scoped)" + JsWs + "+")]
    private static partial Regex ParamModifierRegex();

    [GeneratedRegex(JsWs + "+")]
    internal static partial Regex JsWhitespaceRunRegex();

    [GeneratedRegex("^(?:in|out)" + JsWs + "+")]
    private static partial Regex GenericVarianceRegex();

    [GeneratedRegex(WordStart + "(class|struct|interface|enum|record|union|delegate)" + WordEnd)]
    private static partial Regex NestedTypeKeywordRegex();

    [GeneratedRegex("^" + JsWs + "*(?:///?[^\\n]*\\n" + JsWs + "*|/\\*[\\s\\S]*?\\*/" + JsWs + "*)+")]
    private static partial Regex LeadingCommentsRegex();

    [GeneratedRegex("^event" + JsWs + "+(" + JsDot + "+?)" + JsWs + "+(" + Ident + ")\\z")]
    private static partial Regex EventMemberRegex();

    [GeneratedRegex("^" + JsWs + "*:" + JsWs + "*(?:base|this)")]
    private static partial Regex CtorInitializerRegex();

    [GeneratedRegex("^(" + JsDot + "+?)" + JsWs + "+(" + Ident + ")(?:<([^>]+)>)?" + JsWs + "*\\(([\\s\\S]*?)\\)(?:" + JsWs + "+where" + WordEnd + "[\\s\\S]*)?\\z")]
    private static partial Regex MethodMemberRegex();

    [GeneratedRegex("^(" + JsDot + "+?)" + JsWs + "+(" + Ident + ")\\z")]
    private static partial Regex TypeAndNameRegex();

    [GeneratedRegex(WordStart + "get" + WordEnd)]
    private static partial Regex GetWordRegex();

    [GeneratedRegex(WordStart + "set" + WordEnd)]
    internal static partial Regex SetWordRegex();

    [GeneratedRegex(WordStart + "private" + JsWs + "+set" + WordEnd)]
    private static partial Regex PrivateSetRegex();

    [GeneratedRegex(WordStart + "init" + WordEnd)]
    internal static partial Regex InitWordRegex();

    // The TS line-start patterns are `/(^|\n)…/g` (the leading '\n' is consumed and skipped via m[1].length).
    // `(?m)^…` yields the same match starts (none of these matches can end in '\n', so no line start is ever
    // shadowed by a previous match) and lets .NET jump between line starts instead of trying every offset.
    [GeneratedRegex("^[ \\t]*(?:(global)[ \\t]+)?using[ \\t]+(?:(static)[ \\t]+)?(?:(" + Ident + ")[ \\t]*=[ \\t]*)?([A-Za-z_@][A-Za-z0-9_.<>, ?\\[\\]]*)[ \\t]*;", RegexOptions.Multiline)]
    private static partial Regex UsingDirectiveRegex();

    [GeneratedRegex(JsWs + "+" + Ident + JsWs + "*=")]
    private static partial Regex LocalUsingDeclarationRegex();

    [GeneratedRegex("^[ \\t]*namespace[ \\t]+([A-Za-z_@][A-Za-z0-9_.]*)" + JsWs + "*(;|\\{)", RegexOptions.Multiline)]
    private static partial Regex NamespaceRegex();

    [GeneratedRegex(
        "^([ \\t]*)((?:(?:public|private|protected|internal|static|abstract|sealed|partial|readonly|ref|file|closed|unsafe|new)" + JsWs + "+)*)"
        + "(record" + JsWs + "+struct|record" + JsWs + "+class|class|struct|interface|enum|record|union)" + JsWs + "+(" + Ident + ")"
        + "(?:<([^>]+)>)?(?:" + JsWs + "*\\([^)]*\\))?(?:" + JsWs + "*:" + JsWs + "*([^{;]+?))?" + JsWs + "*(\\{|;)", RegexOptions.Multiline)]
    private static partial Regex TypeDeclRegex();

    [GeneratedRegex(WordStart + "where" + WordEnd + "[\\s\\S]*\\z")]
    private static partial Regex WhereClauseTailRegex();

    [GeneratedRegex("\\([^)]*\\)\\z")]
    private static partial Regex TrailingParenArgsRegex();

    [GeneratedRegex(WordStart + "[A-Za-z_][A-Za-z0-9_]*" + WordEnd)]
    private static partial Regex IdentifierRegex();

    // ---- JS string helpers ----

    /// <summary>JS <c>\s</c> / <c>String.prototype.trim</c> whitespace set.</summary>
    internal static bool IsJsWhitespace(char c) => (int)c is 0x09 or 0x0A or 0x0B or 0x0C or 0x0D or 0x20 or 0xA0 or 0x1680
        or (>= 0x2000 and <= 0x200A) or 0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000 or 0xFEFF;

    /// <summary>JS <c>String.prototype.trim()</c>.</summary>
    internal static string JsTrim(string s)
    {
        int start = 0;
        int end = s.Length;
        while (start < end && IsJsWhitespace(s[start])) start++;
        while (end > start && IsJsWhitespace(s[end - 1])) end--;
        return start == 0 && end == s.Length ? s : s[start..end];
    }

    /// <summary>JS <c>String.prototype.trimEnd()</c> (equivalent to <c>.replace(/\s+$/, '')</c>).</summary>
    internal static string JsTrimEnd(string s)
    {
        int end = s.Length;
        while (end > 0 && IsJsWhitespace(s[end - 1])) end--;
        return end == s.Length ? s : s[..end];
    }

    /// <summary>JS <c>String.prototype.slice(start, end)</c> for non-negative arguments (clamped, empty when end &lt;= start).</summary>
    internal static string JsSlice(string s, int start, int end)
    {
        start = Math.Clamp(start, 0, s.Length);
        end = Math.Clamp(end, 0, s.Length);
        return end <= start ? "" : s[start..end];
    }

    /// <summary>JS <c>source.split(/\r?\n/)</c>.</summary>
    internal static string[] SplitLines(string source)
    {
        var parts = source.Split('\n');
        for (int k = 0; k < parts.Length - 1; k++)
        {
            string p = parts[k];
            if (p.Length > 0 && p[^1] == '\r')
            {
                parts[k] = p[..^1];
            }
        }
        return parts;
    }

    /// <summary>The JS <c>m[0]</c> of a <c>/(^|\n)…/</c> match found by the equivalent <c>(?m)^…</c> regex (includes the consumed '\n').</summary>
    private static string JsMatchText(string input, Match m) => m.Index > 0 ? input.Substring(m.Index - 1, m.Length + 1) : m.Value;

    /// <summary>JS <c>(line.match(/^[ \t]*/)?.[0] ?? '')</c>.</summary>
    internal static string LeadingIndent(string? line)
    {
        if (line is null) return "";
        int end = 0;
        while (end < line.Length && (line[end] == ' ' || line[end] == '\t')) end++;
        return line[..end];
    }

    // ---- Public API ----

    public static string DetectEol(string source) => source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    public static IReadOnlyList<int> BuildLineStarts(string source)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }
        return starts;
    }

    public static int OffsetToLine(IReadOnlyList<int> lineStarts, int offset)
    {
        int lo = 0;
        int hi = lineStarts.Count - 1;
        while (lo <= hi)
        {
            int mid = (int)((uint)(lo + hi) >> 1);
            if (lineStarts[mid] <= offset)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return Math.Max(0, hi);
    }

    public static string LineIndentAt(string source, IReadOnlyList<int> lineStarts, int line)
    {
        int start = line >= 0 && line < lineStarts.Count ? lineStarts[line] : 0;
        int end = start;
        while (end < source.Length && (source[end] == ' ' || source[end] == '\t'))
        {
            end++;
        }
        return JsSlice(source, start, end);
    }

    private static bool IsIdentStart(char ch) => (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch == '_';

    private static bool IsIdentPart(char ch) => IsIdentStart(ch) || (ch >= '0' && ch <= '9');

    /// <summary>
    /// Produces a same-length masked string where comments and string/char literal contents
    /// are replaced with spaces (preserving '\n' so line numbers &amp; offsets match 1:1).
    /// For interpolated strings, code inside <c>{ ... }</c> expressions is preserved.
    /// </summary>
    public static string MaskCommentsAndStrings(string source)
    {
        var chars = source.ToCharArray();
        int len = source.Length;
        int i = 0;

        // JS `source[k]` yields undefined out of range; '\0' never equals any delimiter compared below.
        char At(int k) => k >= 0 && k < len ? source[k] : '\0';

        bool StartsWithAt(string needle, int at) =>
            at >= 0 && at <= len && source.AsSpan(at).StartsWith(needle.AsSpan(), StringComparison.Ordinal);

        void BlankRange(int start, int end)
        {
            end = Math.Min(end, len);
            for (int k = start; k < end; k++)
            {
                if (chars[k] != '\n' && chars[k] != '\r')
                {
                    chars[k] = ' ';
                }
            }
        }

        int ScanSimpleString(int startQuote)
        {
            BlankRange(startQuote, startQuote + 1);
            int cur = startQuote + 1;
            while (cur < len)
            {
                char c = source[cur];
                if (c == '\\')
                {
                    BlankRange(cur, Math.Min(len, cur + 2));
                    cur += 2;
                    continue;
                }
                BlankRange(cur, cur + 1);
                cur++;
                if (c == '"') break;
            }
            return cur;
        }

        int ScanCharLiteral(int startQuote)
        {
            BlankRange(startQuote, startQuote + 1);
            int cur = startQuote + 1;
            while (cur < len)
            {
                char c = source[cur];
                if (c == '\\')
                {
                    BlankRange(cur, Math.Min(len, cur + 2));
                    cur += 2;
                    continue;
                }
                BlankRange(cur, cur + 1);
                cur++;
                if (c == '\'') break;
            }
            return cur;
        }

        int ScanInterpolated(int startIdx, bool isVerbatim)
        {
            int cur = startIdx;
            while (cur < len)
            {
                char c = source[cur];
                if (isVerbatim)
                {
                    if (c == '"' && At(cur + 1) == '"')
                    {
                        BlankRange(cur, cur + 2);
                        cur += 2;
                        continue;
                    }
                    if (c == '"')
                    {
                        BlankRange(cur, cur + 1);
                        return cur + 1;
                    }
                }
                else
                {
                    if (c == '\\')
                    {
                        BlankRange(cur, Math.Min(len, cur + 2));
                        cur += 2;
                        continue;
                    }
                    if (c == '"')
                    {
                        BlankRange(cur, cur + 1);
                        return cur + 1;
                    }
                }
                if (c == '{' && At(cur + 1) == '{')
                {
                    BlankRange(cur, cur + 2);
                    cur += 2;
                    continue;
                }
                if (c == '}' && At(cur + 1) == '}')
                {
                    BlankRange(cur, cur + 2);
                    cur += 2;
                    continue;
                }
                if (c == '{')
                {
                    BlankRange(cur, cur + 1);
                    cur++;
                    int depth = 1;
                    while (cur < len && depth > 0)
                    {
                        char ic = source[cur];
                        if (ic == '"')
                        {
                            // nested normal string inside interpolation
                            cur = ScanSimpleString(cur);
                            continue;
                        }
                        if (ic == '\'')
                        {
                            cur = ScanCharLiteral(cur);
                            continue;
                        }
                        if (ic == '{')
                        {
                            depth++;
                        }
                        else if (ic == '}')
                        {
                            depth--;
                            if (depth == 0)
                            {
                                BlankRange(cur, cur + 1);
                                cur++;
                                break;
                            }
                        }
                        cur++;
                    }
                    continue;
                }
                BlankRange(cur, cur + 1);
                cur++;
            }
            return cur;
        }

        while (i < len)
        {
            char c = source[i];
            char next = At(i + 1);

            // Line comment (// or ///)
            if (c == '/' && next == '/')
            {
                int start = i;
                i += 2;
                while (i < len && source[i] != '\n') i++;
                BlankRange(start, i);
                continue;
            }

            // Block comment (/* ... */)
            if (c == '/' && next == '*')
            {
                int start = i;
                i += 2;
                while (i < len && !(source[i] == '*' && At(i + 1) == '/')) i++;
                i = Math.Min(len, i + 2);
                BlankRange(start, i);
                continue;
            }

            // Raw interpolated string: $+ followed by """+
            if (c == '$')
            {
                int dollarCount = 0;
                while (At(i + dollarCount) == '$') dollarCount++;
                int quoteStart = i + dollarCount;
                int quoteCount = 0;
                while (At(quoteStart + quoteCount) == '"') quoteCount++;
                if (quoteCount >= 3)
                {
                    int openEnd = quoteStart + quoteCount;
                    BlankRange(i, openEnd);
                    string closingQuotes = new('"', quoteCount);
                    string openBraceSeq = new('{', dollarCount);
                    string closeBraceSeq = new('}', dollarCount);
                    int cur = openEnd;
                    while (cur < len)
                    {
                        if (StartsWithAt(closingQuotes, cur))
                        {
                            BlankRange(cur, cur + quoteCount);
                            cur += quoteCount;
                            break;
                        }
                        if (StartsWithAt(openBraceSeq, cur))
                        {
                            BlankRange(cur, cur + dollarCount);
                            cur += dollarCount;
                            while (cur < len && !StartsWithAt(closeBraceSeq, cur))
                            {
                                cur++;
                            }
                            if (StartsWithAt(closeBraceSeq, cur))
                            {
                                BlankRange(cur, cur + dollarCount);
                                cur += dollarCount;
                            }
                            continue;
                        }
                        BlankRange(cur, cur + 1);
                        cur++;
                    }
                    i = cur;
                    continue;
                }
                // $@"..."
                if (dollarCount == 1 && At(i + 1) == '@' && At(i + 2) == '"')
                {
                    BlankRange(i, i + 3);
                    i = ScanInterpolated(i + 3, true);
                    continue;
                }
                // $"..."
                if (dollarCount == 1 && At(i + 1) == '"')
                {
                    BlankRange(i, i + 2);
                    i = ScanInterpolated(i + 2, false);
                    continue;
                }
            }

            // @$"..."
            if (c == '@' && next == '$' && At(i + 2) == '"')
            {
                BlankRange(i, i + 3);
                i = ScanInterpolated(i + 3, true);
                continue;
            }

            // Verbatim string @"..."
            if (c == '@' && next == '"')
            {
                BlankRange(i, i + 2);
                i += 2;
                while (i < len)
                {
                    if (source[i] == '"' && At(i + 1) == '"')
                    {
                        BlankRange(i, i + 2);
                        i += 2;
                        continue;
                    }
                    char ch = source[i];
                    BlankRange(i, i + 1);
                    i++;
                    if (ch == '"') break;
                }
                continue;
            }

            // Raw non-interpolated string """..."""
            if (c == '"' && next == '"' && At(i + 2) == '"')
            {
                int quoteCount = 3;
                while (At(i + quoteCount) == '"') quoteCount++;
                string closing = new('"', quoteCount);
                int start = i;
                i += quoteCount;
                int closeIdx = i <= len ? source.IndexOf(closing, i, StringComparison.Ordinal) : -1;
                i = closeIdx >= 0 ? closeIdx + quoteCount : len;
                BlankRange(start, i);
                continue;
            }

            // Normal string "..."
            if (c == '"')
            {
                i = ScanSimpleString(i);
                continue;
            }

            // Char literal '...'
            if (c == '\'')
            {
                i = ScanCharLiteral(i);
                continue;
            }

            i++;
        }

        return new string(chars);
    }

    public static int FindMatchingBrace(string masked, int openBraceOffset)
    {
        int depth = 0;
        for (int i = Math.Max(0, openBraceOffset); i < masked.Length; i++)
        {
            char c = masked[i];
            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static List<string> SplitTopLevelCommas(string text)
    {
        var parts = new List<string>();
        var cur = new StringBuilder();
        int angle = 0;
        int paren = 0;
        int bracket = 0;
        int brace = 0;
        foreach (char c in text)
        {
            if (c == '<') angle++;
            else if (c == '>') angle = Math.Max(0, angle - 1);
            else if (c == '(') paren++;
            else if (c == ')') paren = Math.Max(0, paren - 1);
            else if (c == '[') bracket++;
            else if (c == ']') bracket = Math.Max(0, bracket - 1);
            else if (c == '{') brace++;
            else if (c == '}') brace = Math.Max(0, brace - 1);
            else if (c == ',' && angle == 0 && paren == 0 && bracket == 0 && brace == 0)
            {
                string piece = JsTrim(cur.ToString());
                if (piece.Length > 0) parts.Add(piece);
                cur.Clear();
                continue;
            }
            cur.Append(c);
        }
        string last = JsTrim(cur.ToString());
        if (last.Length > 0) parts.Add(last);
        return parts;
    }

    public static IReadOnlyList<CSharpParameterInfo> ParseParameters(string rawParams)
    {
        if (JsTrim(rawParams).Length == 0) return [];
        var parts = SplitTopLevelCommas(rawParams);
        var result = new List<CSharpParameterInfo>();

        foreach (string part in parts)
        {
            // Remove leading attributes [NotNull] etc.
            string cleaned = JsTrim(LeadingAttributesRegex().ReplaceLiteral(part, "", 1));
            if (cleaned.Length == 0) continue;

            string? defaultValue = null;
            string beforeEq = cleaned;
            // Find top-level '='
            int angle = 0;
            int paren = 0;
            for (int i = 0; i < cleaned.Length; i++)
            {
                char c = cleaned[i];
                if (c == '<') angle++;
                else if (c == '>') angle = Math.Max(0, angle - 1);
                else if (c == '(') paren++;
                else if (c == ')') paren = Math.Max(0, paren - 1);
                else if (c == '=' && (i + 1 >= cleaned.Length || cleaned[i + 1] != '>') && angle == 0 && paren == 0)
                {
                    beforeEq = JsTrim(cleaned[..i]);
                    defaultValue = JsTrim(cleaned[(i + 1)..]);
                    break;
                }
            }

            var modifiers = new List<string>();
            string rest = beforeEq;
            Match mm;
            while ((mm = ParamModifierRegex().Match(rest)).Success)
            {
                modifiers.Add(JsWhitespaceRunRegex().ReplaceLiteral(mm.Groups[1].Value, " "));
                rest = JsTrim(rest[mm.Length..]);
            }

            int lastSpace = rest.LastIndexOf(' ');
            if (lastSpace <= 0)
            {
                continue;
            }
            string type = JsTrim(rest[..lastSpace]);
            string name = JsTrim(rest[(lastSpace + 1)..]);
            result.Add(new CSharpParameterInfo { Raw = part, Modifiers = modifiers, Type = type, Name = name, DefaultValue = defaultValue });
        }
        return result;
    }

    private static List<string> ParseGenericParams(string? rawGeneric)
    {
        if (string.IsNullOrEmpty(rawGeneric)) return [];
        var result = new List<string>();
        foreach (string p in SplitTopLevelCommas(rawGeneric))
        {
            string cleaned = JsTrim(GenericVarianceRegex().ReplaceLiteral(p, "", 1));
            if (cleaned.Length > 0) result.Add(cleaned);
        }
        return result;
    }

    /// <summary>Equivalent of <c>rest.match(new RegExp(`^${typeName}\s*\(([\s\S]*?)\)(?:\s*:\s*(?:base|this)[\s\S]*)?$`))</c>; returns group 1 or null.</summary>
    private static string? MatchConstructor(string rest, string typeName)
    {
        if (!rest.StartsWith(typeName, StringComparison.Ordinal)) return null;
        int p = typeName.Length;
        while (p < rest.Length && IsJsWhitespace(rest[p])) p++;
        if (p >= rest.Length || rest[p] != '(') return null;
        int open = p;
        for (int j = open + 1; j < rest.Length; j++)
        {
            if (rest[j] != ')') continue;
            // Lazy `([\s\S]*?)\)` : first ')' whose remainder is empty or matches `\s*:\s*(?:base|this)[\s\S]*`.
            if (j + 1 == rest.Length || CtorInitializerRegex().IsMatch(rest[(j + 1)..]))
            {
                return rest[(open + 1)..j];
            }
        }
        return null;
    }

    private static List<CSharpMemberInfo> ParseTypeMembers(
        string source,
        string masked,
        IReadOnlyList<int> lineStarts,
        string typeName,
        int bodyStart,
        int bodyEnd)
    {
        var members = new List<CSharpMemberInfo>();
        int i = bodyStart + 1;

        while (i < bodyEnd)
        {
            // Skip whitespace
            while (i < bodyEnd && IsJsWhitespace(masked[i])) i++;
            if (i >= bodyEnd) break;

            // Skip preprocessor directives lines
            if (masked[i] == '#')
            {
                while (i < bodyEnd && masked[i] != '\n') i++;
                continue;
            }

            // Skip attributes at depth 0: [...]
            if (masked[i] == '[')
            {
                int b = 1;
                i++;
                while (i < bodyEnd && b > 0)
                {
                    if (masked[i] == '[') b++;
                    else if (masked[i] == ']') b--;
                    i++;
                }
                continue;
            }

            int stmtStart = i;
            int parenDepth = 0;
            int seenOpenBrace = -1;
            int stmtEnd = -1;

            while (i < bodyEnd)
            {
                char c = masked[i];
                if (c == '(')
                {
                    parenDepth++;
                }
                else if (c == ')')
                {
                    parenDepth = Math.Max(0, parenDepth - 1);
                }
                else if (c == '{' && parenDepth == 0)
                {
                    seenOpenBrace = i;
                    int close = FindMatchingBrace(masked, i);
                    if (close < 0 || close > bodyEnd)
                    {
                        i = bodyEnd;
                        stmtEnd = bodyEnd;
                        break;
                    }
                    i = close + 1;
                    // Property initializer after `{ get; set; } = ...;`
                    int afterWs = i;
                    while (afterWs < bodyEnd && IsJsWhitespace(masked[afterWs])) afterWs++;
                    if (afterWs < masked.Length && masked[afterWs] == '=')
                    {
                        while (afterWs < bodyEnd && masked[afterWs] != ';') afterWs++;
                        i = Math.Min(bodyEnd, afterWs + 1);
                    }
                    stmtEnd = i;
                    break;
                }
                else if (c == ';' && parenDepth == 0)
                {
                    i++;
                    stmtEnd = i;
                    break;
                }
                i++;
            }

            if (stmtEnd <= stmtStart) continue;
            int headerSliceEnd = seenOpenBrace >= 0 ? seenOpenBrace : stmtEnd - 1;
            string headerRaw = JsTrim(JsSlice(source, stmtStart, headerSliceEnd));
            string headerMasked = JsTrim(JsSlice(masked, stmtStart, headerSliceEnd));
            if (headerMasked.Length == 0) continue;

            // Skip nested type declarations in member listing
            if (NestedTypeKeywordRegex().IsMatch(headerMasked))
            {
                continue;
            }

            int lineStart = OffsetToLine(lineStarts, stmtStart);
            int lineEnd = OffsetToLine(lineStarts, Math.Max(stmtStart, stmtEnd - 1));
            string indent = LineIndentAt(source, lineStarts, lineStart);

            // Clean leading comments/attributes from headerRaw for signature parsing
            string cleanHeader = LeadingCommentsRegex().ReplaceLiteral(headerRaw, "");
            cleanHeader = LeadingAttributesRegex().ReplaceLiteral(cleanHeader, "");
            cleanHeader = JsTrim(JsWhitespaceRunRegex().ReplaceLiteral(cleanHeader, " "));
            if (cleanHeader.Length == 0) continue;

            // Extract leading modifiers
            string[] tokens = JsWhitespaceRunRegex().Split(cleanHeader);
            var modifiers = new List<string>();
            int idx = 0;
            while (idx < tokens.Length && CSharpModifiers.Contains(tokens[idx]))
            {
                modifiers.Add(tokens[idx]);
                idx++;
            }
            string rest = string.Join(' ', tokens, idx, tokens.Length - idx);
            if (rest.Length == 0) continue;

            bool isPublic = modifiers.Contains("public");
            bool isStatic = modifiers.Contains("static");
            bool isAsync = modifiers.Contains("async");

            // Event: event Handler Name;
            var eventMatch = EventMemberRegex().Match(rest);
            if (eventMatch.Success)
            {
                string evType = JsTrim(eventMatch.Groups[1].Value);
                members.Add(new CSharpMemberInfo
                {
                    Kind = "event",
                    Name = eventMatch.Groups[2].Value,
                    Type = evType,
                    Modifiers = modifiers,
                    IsPublic = isPublic,
                    IsStatic = isStatic,
                    IsAsync = false,
                    TypeParameters = [],
                    Parameters = [],
                    Signature = $"event {evType} {eventMatch.Groups[2].Value};",
                    LineStart = lineStart,
                    LineEnd = lineEnd,
                    OffsetStart = stmtStart,
                    OffsetEnd = stmtEnd,
                    Indent = indent,
                });
                continue;
            }

            // Constructor: TypeName(...)
            string? ctorParams = MatchConstructor(rest, typeName);
            if (ctorParams is not null && !modifiers.Contains("static"))
            {
                members.Add(new CSharpMemberInfo
                {
                    Kind = "constructor",
                    Name = typeName,
                    Type = typeName,
                    Modifiers = modifiers,
                    IsPublic = isPublic,
                    IsStatic = false,
                    IsAsync = false,
                    TypeParameters = [],
                    Parameters = ParseParameters(ctorParams),
                    Signature = $"{typeName}({JsTrim(ctorParams)})",
                    LineStart = lineStart,
                    LineEnd = lineEnd,
                    OffsetStart = stmtStart,
                    OffsetEnd = stmtEnd,
                    Indent = indent,
                });
                continue;
            }

            // Method: ReturnType Name<T>(params) [where ...] [=> ...]
            string[] exprSplit = rest.Split("=>");
            string beforeArrow = JsTrim(exprSplit[0]);
            var methodMatch = MethodMemberRegex().Match(beforeArrow);
            if (methodMatch.Success && !NonMemberKeywords.Contains(methodMatch.Groups[2].Value) && !beforeArrow.Contains('='))
            {
                string retType = JsTrim(methodMatch.Groups[1].Value);
                string methodName = methodMatch.Groups[2].Value;
                var typeParams = ParseGenericParams(methodMatch.Groups[3].Success ? methodMatch.Groups[3].Value : null);
                var methodParams = ParseParameters(methodMatch.Groups[4].Value);
                string genericSuffix = typeParams.Count > 0 ? $"<{string.Join(", ", typeParams)}>" : "";
                string paramText = JsTrim(methodMatch.Groups[4].Value);
                members.Add(new CSharpMemberInfo
                {
                    Kind = "method",
                    Name = methodName,
                    Type = retType,
                    Modifiers = modifiers,
                    IsPublic = isPublic,
                    IsStatic = isStatic,
                    IsAsync = isAsync,
                    TypeParameters = typeParams,
                    Parameters = methodParams,
                    Signature = $"{retType} {methodName}{genericSuffix}({paramText});",
                    LineStart = lineStart,
                    LineEnd = lineEnd,
                    OffsetStart = stmtStart,
                    OffsetEnd = stmtEnd,
                    Indent = indent,
                });
                continue;
            }

            // Property (block `{ get; set; }` or expression-bodied `Type Prop => expr;`)
            bool isExprProp = exprSplit.Length > 1 && !beforeArrow.Contains('(');
            if (seenOpenBrace >= 0 || isExprProp)
            {
                var propMatch = TypeAndNameRegex().Match(beforeArrow);
                if (propMatch.Success && !NonMemberKeywords.Contains(propMatch.Groups[2].Value))
                {
                    string propType = JsTrim(propMatch.Groups[1].Value);
                    string propName = propMatch.Groups[2].Value;
                    string accessors = "{ get; }";
                    if (seenOpenBrace >= 0)
                    {
                        string bodyText = JsSlice(masked, seenOpenBrace, stmtEnd);
                        bool hasGet = GetWordRegex().IsMatch(bodyText);
                        bool hasSet = SetWordRegex().IsMatch(bodyText) && !PrivateSetRegex().IsMatch(bodyText);
                        bool hasInit = InitWordRegex().IsMatch(bodyText);
                        if (hasGet && hasSet) accessors = "{ get; set; }";
                        else if (hasGet && hasInit) accessors = "{ get; init; }";
                        else if (hasGet) accessors = "{ get; }";
                        else if (hasSet) accessors = "{ set; }";
                    }
                    members.Add(new CSharpMemberInfo
                    {
                        Kind = "property",
                        Name = propName,
                        Type = propType,
                        Modifiers = modifiers,
                        IsPublic = isPublic,
                        IsStatic = isStatic,
                        IsAsync = false,
                        TypeParameters = [],
                        Parameters = [],
                        Signature = $"{propType} {propName} {accessors}",
                        LineStart = lineStart,
                        LineEnd = lineEnd,
                        OffsetStart = stmtStart,
                        OffsetEnd = stmtEnd,
                        Indent = indent,
                    });
                    continue;
                }
            }

            // Field or constant: [modifiers] Type name [= init];
            int eqIdx = beforeArrow.IndexOf('=');
            string fieldBeforeEq = JsTrim(eqIdx >= 0 ? beforeArrow[..eqIdx] : beforeArrow);
            var fieldMatch = TypeAndNameRegex().Match(fieldBeforeEq);
            if (fieldMatch.Success && !NonMemberKeywords.Contains(fieldMatch.Groups[2].Value) && !fieldBeforeEq.Contains('('))
            {
                bool isConst = modifiers.Contains("const");
                string fieldType = JsTrim(fieldMatch.Groups[1].Value);
                members.Add(new CSharpMemberInfo
                {
                    Kind = isConst ? "constant" : "field",
                    Name = fieldMatch.Groups[2].Value,
                    Type = fieldType,
                    Modifiers = modifiers,
                    IsPublic = isPublic,
                    IsStatic = isStatic || isConst,
                    IsAsync = false,
                    TypeParameters = [],
                    Parameters = [],
                    Signature = $"{fieldType} {fieldMatch.Groups[2].Value};",
                    LineStart = lineStart,
                    LineEnd = lineEnd,
                    OffsetStart = stmtStart,
                    OffsetEnd = stmtEnd,
                    Indent = indent,
                });
            }
        }

        return members;
    }

    public static ParsedCSharpDocument ParseCSharpDocument(string source) =>
        ParseCSharpDocumentCore(source, collectCodeIdentifiers: true, out _, out _);

    internal static ParsedCSharpDocument ParseCSharpDocumentForDiscovery(
        string source,
        out string masked,
        out IReadOnlyList<int> lineStarts) =>
        ParseCSharpDocumentCore(source, collectCodeIdentifiers: false, out masked, out lineStarts);

    internal static string SliceLine(string text, IReadOnlyList<int> lineStarts, int lineIndex)
    {
        if ((uint)lineIndex >= (uint)lineStarts.Count)
            return "";
        int start = lineStarts[lineIndex];
        int end = lineIndex + 1 < lineStarts.Count ? lineStarts[lineIndex + 1] - 1 : text.Length;
        if (end > start && text[end - 1] == '\r')
            end--;
        return end <= start ? "" : text[start..end];
    }

    private static ParsedCSharpDocument ParseCSharpDocumentCore(
        string source,
        bool collectCodeIdentifiers,
        out string masked,
        out IReadOnlyList<int> lineStarts)
    {
        string eol = DetectEol(source);
        lineStarts = BuildLineStarts(source);
        masked = MaskCommentsAndStrings(source);

        // 1. Parse top-level using directives (excluding `using var ...` and `using (...)`)
        var usings = new List<CSharpUsingDirective>();
        int braceDepth = 0;
        int braceScanned = 0;
        for (var m = UsingDirectiveRegex().Match(masked); m.Success; m = m.NextMatch())
        {
            int matchStart = m.Index;
            int matchEnd = m.Index + m.Length;
            bool isGlobal = m.Groups[1].Success;
            bool isStatic = m.Groups[2].Success;
            string? alias = m.Groups[3].Success ? m.Groups[3].Value : null;
            string target = JsTrim(m.Groups[4].Value);
            // Exclude `using var x = ...;` or `using Foo x = ...;` (local using declaration inside method)
            if (target == "var" || (LocalUsingDeclarationRegex().IsMatch(JsMatchText(masked, m)) && alias is null))
            {
                continue;
            }
            // Ensure this using is not deeply nested inside a method body (brace depth <= 1 for block namespace)
            for (; braceScanned < matchStart; braceScanned++)
            {
                if (masked[braceScanned] == '{') braceDepth++;
                else if (masked[braceScanned] == '}') braceDepth--;
            }
            if (braceDepth > 1) continue;

            usings.Add(new CSharpUsingDirective
            {
                Raw = JsTrim(JsSlice(source, matchStart, matchEnd)),
                LineStart = OffsetToLine(lineStarts, matchStart),
                LineEnd = OffsetToLine(lineStarts, matchEnd),
                OffsetStart = matchStart,
                OffsetEnd = matchEnd,
                IsGlobal = isGlobal,
                IsStatic = isStatic,
                Alias = alias,
                Target = target,
            });
        }

        // 2. Parse namespace declaration (file-scoped or block-scoped)
        CSharpNamespaceDecl? namespaceDecl = null;
        var nsMatch = NamespaceRegex().Match(masked);
        if (nsMatch.Success)
        {
            int headerOffsetStart = nsMatch.Index;
            int headerOffsetEnd = nsMatch.Index + nsMatch.Length;
            string nsName = nsMatch.Groups[1].Value;
            string delimiter = nsMatch.Groups[2].Value;
            if (delimiter == ";")
            {
                namespaceDecl = new CSharpNamespaceDecl
                {
                    Kind = "file-scoped",
                    Name = nsName,
                    LineStart = OffsetToLine(lineStarts, headerOffsetStart),
                    LineEnd = OffsetToLine(lineStarts, headerOffsetEnd),
                    HeaderOffsetStart = headerOffsetStart,
                    HeaderOffsetEnd = headerOffsetEnd,
                    OpenBraceOffset = null,
                    CloseBraceOffset = null,
                    CloseBraceLine = null,
                };
            }
            else
            {
                int openBraceOffset = headerOffsetEnd - 1;
                int closeBraceOffset = FindMatchingBrace(masked, openBraceOffset);
                namespaceDecl = new CSharpNamespaceDecl
                {
                    Kind = "block-scoped",
                    Name = nsName,
                    LineStart = OffsetToLine(lineStarts, headerOffsetStart),
                    LineEnd = closeBraceOffset >= 0 ? OffsetToLine(lineStarts, closeBraceOffset) : OffsetToLine(lineStarts, headerOffsetEnd),
                    HeaderOffsetStart = headerOffsetStart,
                    HeaderOffsetEnd = headerOffsetEnd,
                    OpenBraceOffset = openBraceOffset,
                    CloseBraceOffset = closeBraceOffset >= 0 ? closeBraceOffset : null,
                    CloseBraceLine = closeBraceOffset >= 0 ? OffsetToLine(lineStarts, closeBraceOffset) : null,
                };
            }
        }

        // 3. Parse type declarations
        var types = new List<CSharpTypeDecl>();
        for (var m = TypeDeclRegex().Match(masked); m.Success; m = m.NextMatch())
        {
            int leadingOffset = m.Index;
            string indent = m.Groups[1].Value;
            string modStr = JsTrim(m.Groups[2].Value);
            IReadOnlyList<string> modifiers = modStr.Length > 0 ? JsWhitespaceRunRegex().Split(modStr) : [];
            string kind = JsWhitespaceRunRegex().ReplaceLiteral(m.Groups[3].Value, " ");
            string name = m.Groups[4].Value;
            var typeParameters = ParseGenericParams(m.Groups[5].Success ? m.Groups[5].Value : null);
            string baseListRaw = m.Groups[6].Success && m.Groups[6].Length > 0
                ? JsTrim(WhereClauseTailRegex().ReplaceLiteral(m.Groups[6].Value, "", 1))
                : "";
            var baseTypes = new List<string>();
            if (baseListRaw.Length > 0)
            {
                foreach (string b in SplitTopLevelCommas(baseListRaw))
                {
                    string cleaned = JsTrim(TrailingParenArgsRegex().ReplaceLiteral(b, "", 1));
                    if (cleaned.Length > 0) baseTypes.Add(cleaned);
                }
            }
            string delim = m.Groups[7].Value;
            int headerOffsetEnd = m.Index + m.Length;
            int lineStart = OffsetToLine(lineStarts, leadingOffset);

            if (delim == "{")
            {
                int openBraceOffset = headerOffsetEnd - 1;
                int closeBraceOffset = FindMatchingBrace(masked, openBraceOffset);
                int endOffset = closeBraceOffset >= 0 ? closeBraceOffset : headerOffsetEnd;
                IReadOnlyList<CSharpMemberInfo> members = closeBraceOffset >= 0
                    ? ParseTypeMembers(source, masked, lineStarts, name, openBraceOffset, closeBraceOffset)
                    : [];
                types.Add(new CSharpTypeDecl
                {
                    Kind = kind,
                    Name = name,
                    Modifiers = modifiers,
                    TypeParameters = typeParameters,
                    BaseTypes = baseTypes,
                    LineStart = lineStart,
                    LineEnd = OffsetToLine(lineStarts, endOffset),
                    HeaderOffsetStart = leadingOffset,
                    HeaderOffsetEnd = headerOffsetEnd,
                    OpenBraceOffset = openBraceOffset,
                    CloseBraceOffset = closeBraceOffset >= 0 ? closeBraceOffset : null,
                    Indent = indent,
                    Members = members,
                });
            }
            else
            {
                types.Add(new CSharpTypeDecl
                {
                    Kind = kind,
                    Name = name,
                    Modifiers = modifiers,
                    TypeParameters = typeParameters,
                    BaseTypes = baseTypes,
                    LineStart = lineStart,
                    LineEnd = OffsetToLine(lineStarts, headerOffsetEnd),
                    HeaderOffsetStart = leadingOffset,
                    HeaderOffsetEnd = headerOffsetEnd,
                    OpenBraceOffset = null,
                    CloseBraceOffset = null,
                    Indent = indent,
                    Members = [],
                });
            }
        }

        // 4. Collect code identifiers outside `using` directives (for unused-using analysis)
        var codeIdentifiers = new HashSet<string>(StringComparer.Ordinal);
        if (collectCodeIdentifiers)
        {
            var maskedChars = masked.ToCharArray();
            foreach (var u in usings)
            {
                for (int k = u.OffsetStart; k < u.OffsetEnd && k < maskedChars.Length; k++)
                {
                    if (maskedChars[k] != '\n') maskedChars[k] = ' ';
                }
            }
            string codeOnly = new(maskedChars);
            for (var m = IdentifierRegex().Match(codeOnly); m.Success; m = m.NextMatch())
            {
                codeIdentifiers.Add(m.Value);
            }
        }

        return new ParsedCSharpDocument
        {
            Source = source,
            Eol = eol,
            Usings = usings,
            NamespaceDecl = namespaceDecl,
            Types = types,
            CodeIdentifiers = codeIdentifiers,
        };
    }

    public static string? ExtractIdentifierAtPosition(string source, int line, int character)
    {
        string[] lines = SplitLines(source);
        string text = line >= 0 && line < lines.Length ? lines[line] : "";
        if (text.Length == 0) return null;
        int pos = Math.Min(Math.Max(0, character), text.Length);
        if (pos > 0 && (pos == text.Length || !IsIdentPart(text[pos])) && IsIdentPart(text[pos - 1]))
        {
            pos--;
        }
        if (pos >= text.Length || !IsIdentPart(text[pos]))
        {
            return null;
        }
        int start = pos;
        while (start > 0 && IsIdentPart(text[start - 1])) start--;
        int end = pos + 1;
        while (end < text.Length && IsIdentPart(text[end])) end++;
        string word = text[start..end];
        return word.Length > 0 && IsIdentStart(word[0]) ? word : null;
    }

    public static CSharpTypeDecl? FindEnclosingType(ParsedCSharpDocument doc, int line)
    {
        CSharpTypeDecl? best = null;
        foreach (var t in doc.Types)
        {
            if (line >= t.LineStart && line <= t.LineEnd)
            {
                if (best is null || (t.LineEnd - t.LineStart) < (best.LineEnd - best.LineStart))
                {
                    best = t;
                }
            }
        }
        return best ?? (doc.Types.Count > 0 ? doc.Types[0] : null);
    }
}
