using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AwaGo;

// Port of go/goAstLite.ts: Go AST-lite analyzer & code transformer:
// - Go struct & field parser + automatic Struct Tags generator (`json:"snake_case"`, etc.)
// - Go test/benchmark/fuzz/subtest discovery & enclosing test lookup for testAtCursor
// All line numbers are 0-based.

public sealed record GoStructField(
    string Name,
    string TypeExpr,
    string? RawTag,
    bool HasTag,
    int Line,
    bool IsEmbedded,
    bool IsExported,
    string TrailingComment);

public sealed record GoStructInfo(string Name, int StartLine, int EndLine, IReadOnlyList<GoStructField> Fields);

/// <summary>Options of <see cref="GoAstLite.AddStructTagsToText"/> (unset members follow the TS defaults).</summary>
public sealed record AddStructTagsOptions
{
    public int? CursorLine { get; init; }
    public string? TagKey { get; init; }
    /// <summary><c>snake_case</c> | <c>camelCase</c> | <c>pascalCase</c> | <c>kebab-case</c> (anything else → PascalCase).</summary>
    public string? Style { get; init; }
    public bool Omitempty { get; init; }
    public bool IncludeUnexported { get; init; }
    public bool OverwriteExisting { get; init; }
    public bool AllStructs { get; init; }
}

public sealed record AddedStructTagEntry(string StructName, string FieldName, string TagKey, string TagValue, int Line)
{
    public JsonObject ToJson() => new()
    {
        ["structName"] = StructName,
        ["fieldName"] = FieldName,
        ["tagKey"] = TagKey,
        ["tagValue"] = TagValue,
        ["line"] = Line,
    };
}

public sealed record AddStructTagsResult(
    bool Changed,
    string Text,
    int UpdatedFields,
    IReadOnlyList<string> StructsUpdated,
    IReadOnlyList<AddedStructTagEntry> Fields)
{
    /// <summary>Writes the result keys onto <paramref name="target"/> (<c>{ ...target, ...result }</c>).</summary>
    public JsonObject SpreadInto(JsonObject target)
    {
        target["changed"] = Changed;
        target["text"] = Text;
        target["updatedFields"] = UpdatedFields;
        target["structsUpdated"] = Js.StringArray(StructsUpdated);
        target["fields"] = new JsonArray([.. Fields.Select(static f => (JsonNode)f.ToJson())]);
        return target;
    }
}

public sealed record GoSubtestInfo(string Name, int StartLine, int EndLine);

public sealed record GoTestFunctionInfo(string Name, string Kind, int StartLine, int EndLine, IReadOnlyList<GoSubtestInfo> Subtests);

public sealed record GoTestAtCursorResult(GoTestFunctionInfo Test, GoSubtestInfo? Subtest, string RunPattern);

public static partial class GoAstLite
{
    [GeneratedRegex("([A-Z]+)([A-Z][a-z])")]
    private static partial Regex AcronymBoundaryRegex();

    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex CamelBoundaryRegex();

    [GeneratedRegex(@"[-\s]+")]
    private static partial Regex DashOrSpaceRegex();

    [GeneratedRegex(@"^(.*?)(\s+`[^`]*`)$")]
    private static partial Regex TrailingTagRegex();

    [GeneratedRegex(@"^([A-Za-z_][A-Za-z0-9_]*)\s+(.+)$")]
    private static partial Regex FieldRegex();

    [GeneratedRegex(@"\[.*\]$")]
    private static partial Regex TrailingTypeArgsRegex();

    [GeneratedRegex(@"^\s*(?:type\s+)?([A-Za-z_][A-Za-z0-9_]*)(?:\s*\[[^\]]+\])?\s+struct\s*\{")]
    private static partial Regex StructHeaderRegex();

    [GeneratedRegex(@"^\s*type\s+")]
    private static partial Regex ExplicitTypeRegex();

    [GeneratedRegex(@"^\s*type\s*\(")]
    private static partial Regex TypeGroupRegex();

    [GeneratedRegex(@"^\s*func\s+(Test[A-Z0-9_][A-Za-z0-9_]*|Benchmark[A-Z0-9_][A-Za-z0-9_]*|Fuzz[A-Z0-9_][A-Za-z0-9_]*|Example[A-Za-z0-9_]*)\s*\(([^)]*)\)")]
    private static partial Regex TestFuncRegex();

    [GeneratedRegex(@"\*testing\.T\b")]
    private static partial Regex TestingTRegex();

    [GeneratedRegex(@"\*testing\.B\b")]
    private static partial Regex TestingBRegex();

    [GeneratedRegex(@"\*testing\.F\b")]
    private static partial Regex TestingFRegex();

    [GeneratedRegex(@"\b[A-Za-z_][A-Za-z0-9_]*\.Run\s*\(\s*""([^""]+)""\s*,")]
    private static partial Regex SubtestRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRunRegex();

    public static IReadOnlyList<string> SplitGoIdentifierWords(string name)
    {
        string cleaned = name.TrimStart('_').TrimEnd('_');
        if (cleaned.Length == 0) return [];
        string separated = AcronymBoundaryRegex().Replace(cleaned, "$1_$2");
        separated = CamelBoundaryRegex().Replace(separated, "$1_$2");
        separated = DashOrSpaceRegex().Replace(separated, "_");
        return [.. separated
            .Split('_')
            .Select(static w => w.Trim().ToLowerInvariant())
            .Where(static w => w.Length > 0)];
    }

    public static string ToSnakeCase(string name) => string.Join('_', SplitGoIdentifierWords(name));

    private static string Capitalize(string w) => char.ToUpperInvariant(w[0]) + w[1..];

    public static string ConvertFieldName(string name, string style = "snake_case")
    {
        var words = SplitGoIdentifierWords(name);
        if (words.Count == 0) return name.ToLowerInvariant();
        return style switch
        {
            "snake_case" => string.Join('_', words),
            "kebab-case" => string.Join('-', words),
            "camelCase" => words[0] + string.Concat(words.Skip(1).Select(Capitalize)),
            _ => string.Concat(words.Select(Capitalize)), // pascalCase
        };
    }

    private static (string Code, string Comment) SplitCodeAndLineComment(string line)
    {
        bool inDouble = false;
        bool inRaw = false;
        bool inRune = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (inDouble)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == '"') inDouble = false;
                continue;
            }
            if (inRaw)
            {
                if (ch == '`') inRaw = false;
                continue;
            }
            if (inRune)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == '\'') inRune = false;
                continue;
            }
            if (ch == '"') { inDouble = true; continue; }
            if (ch == '`') { inRaw = true; continue; }
            if (ch == '\'') { inRune = true; continue; }
            if (ch == '/' && i + 1 < line.Length && line[i + 1] == '/')
                return (line[..i], line[i..]);
        }
        return (line, "");
    }

    private sealed class LexState
    {
        public bool InBlockComment;
        public bool InRawString;
    }

    private static (int Opens, int Closes) CountBracesOutsideLiterals(string line, LexState state)
    {
        int opens = 0;
        int closes = 0;
        bool inDouble = false;
        bool inRune = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            char next = i + 1 < line.Length ? line[i + 1] : '\0';

            if (state.InBlockComment)
            {
                if (ch == '*' && next == '/')
                {
                    state.InBlockComment = false;
                    i++;
                }
                continue;
            }
            if (state.InRawString)
            {
                if (ch == '`') state.InRawString = false;
                continue;
            }
            if (inDouble)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == '"') inDouble = false;
                continue;
            }
            if (inRune)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == '\'') inRune = false;
                continue;
            }

            if (ch == '/' && next == '/')
                break;
            if (ch == '/' && next == '*')
            {
                state.InBlockComment = true;
                i++;
                continue;
            }
            if (ch == '"') { inDouble = true; continue; }
            if (ch == '`') { state.InRawString = true; continue; }
            if (ch == '\'') { inRune = true; continue; }
            if (ch == '{') opens++;
            else if (ch == '}') closes++;
        }
        return (opens, closes);
    }

    private static int FindMatchingClosingBraceLine(string[] lines, int startLine)
    {
        var state = new LexState();
        int depth = 0;
        bool sawOpen = false;
        for (int i = startLine; i < lines.Length; i++)
        {
            var (opens, closes) = CountBracesOutsideLiterals(lines[i], state);
            if (opens > 0) sawOpen = true;
            depth += opens - closes;
            if (sawOpen && depth <= 0)
                return i;
        }
        return lines.Length - 1;
    }

    private static bool StartsWithUpperAscii(string s) => s.Length > 0 && s[0] is >= 'A' and <= 'Z';

    private static GoStructField? ParseStructFieldLine(string lineText, int lineIndex)
    {
        var (code, comment) = SplitCodeAndLineComment(lineText);
        string trimmed = code.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith("/*", StringComparison.Ordinal) || trimmed.StartsWith('*') || trimmed == "{" || trimmed == "}")
            return null;

        // Extract optional trailing backtick struct tag
        string? rawTag = null;
        string withoutTag = trimmed;
        var tagMatch = TrailingTagRegex().Match(trimmed);
        if (tagMatch.Success)
        {
            withoutTag = tagMatch.Groups[1].Value.Trim();
            rawTag = tagMatch.Groups[2].Value.Trim();
        }

        var fieldMatch = FieldRegex().Match(withoutTag);
        if (!fieldMatch.Success)
        {
            // Embedded / anonymous field: `BaseModel`, `*sync.Mutex`, `pkg.Type[T]`
            string noStar = withoutTag.StartsWith('*') ? withoutTag[1..] : withoutTag;
            string lastSegment = noStar[(noStar.LastIndexOf('.') + 1)..];
            string embeddedName = TrailingTypeArgsRegex().Replace(lastSegment, "", 1);
            return new GoStructField(embeddedName, withoutTag, rawTag, rawTag is not null, lineIndex, IsEmbedded: true,
                StartsWithUpperAscii(embeddedName), comment.Trim());
        }

        string namePart = fieldMatch.Groups[1].Value;
        string typePart = fieldMatch.Groups[2].Value.Trim();
        // Multi-name field declarations like `First, Last string` -> skip direct single-field tagging
        if (namePart.Contains(',') || typePart.StartsWith(','))
            return null;

        return new GoStructField(namePart, typePart, rawTag, rawTag is not null, lineIndex, IsEmbedded: false,
            StartsWithUpperAscii(namePart), comment.Trim());
    }

    private static string[] SplitLines(string source) => source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    public static IReadOnlyList<GoStructInfo> ParseGoStructs(string source)
    {
        var lines = SplitLines(source);
        var structs = new List<GoStructInfo>();

        for (int i = 0; i < lines.Length; i++)
        {
            var (code, _) = SplitCodeAndLineComment(lines[i]);
            var header = StructHeaderRegex().Match(code);
            if (!header.Success) continue;

            // Ensure this is a `type Name struct {` or inside a `type ( ... )` block
            bool isExplicitType = ExplicitTypeRegex().IsMatch(code);
            bool isTypeGroupEntry = false;
            if (!isExplicitType && i > 0)
            {
                for (int k = Math.Max(0, i - 15); k < i && !isTypeGroupEntry; k++)
                    isTypeGroupEntry = TypeGroupRegex().IsMatch(lines[k]);
            }
            if (!isExplicitType && !isTypeGroupEntry) continue;

            string name = header.Groups[1].Value;
            int endLine = FindMatchingClosingBraceLine(lines, i);
            var fields = new List<GoStructField>();

            // Parse direct top-level fields of this struct (depth === 1)
            var state = new LexState();
            var headerDelta = CountBracesOutsideLiterals(lines[i], state);
            int depth = headerDelta.Opens - headerDelta.Closes;

            for (int j = i + 1; j < endLine; j++)
            {
                int beforeDepth = depth;
                var delta = CountBracesOutsideLiterals(lines[j], state);
                if (beforeDepth == 1 && !state.InBlockComment && ParseStructFieldLine(lines[j], j) is { } field)
                    fields.Add(field);
                depth += delta.Opens - delta.Closes;
            }

            structs.Add(new GoStructInfo(name, i, endLine, fields));
        }

        return structs;
    }

    /// <summary>JS <c>escapeRegExp</c>: escapes <c>.*+?^${}()|[]\</c> with a backslash.</summary>
    public static string EscapeRegExp(string str)
    {
        var sb = new StringBuilder(str.Length + 8);
        foreach (char c in str)
        {
            if (c is '.' or '*' or '+' or '?' or '^' or '$' or '{' or '}' or '(' or ')' or '|' or '[' or ']' or '\\')
                sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static string InnerTag(string rawTag) =>
        rawTag.Length >= 2 && rawTag[0] == '`' && rawTag[^1] == '`' ? rawTag[1..^1] : rawTag;

    /// <summary>
    /// First match of <c>/((?:^|\s))KEY:"[^"]*"/</c> in <paramref name="inner"/> without building a runtime regex
    /// (a dynamic pattern would link the whole regex engine into the NativeAOT host). Returns the match start, its
    /// length and the length of the captured leading whitespace (0 or 1).
    /// </summary>
    private static (int Start, int Length, int Prefix)? FindTagKey(string inner, string tagKey)
    {
        string head = tagKey + ":\"";
        for (int k = inner.IndexOf(head, StringComparison.Ordinal); k >= 0; k = inner.IndexOf(head, k + 1, StringComparison.Ordinal))
        {
            if (k > 0 && !char.IsWhiteSpace(inner[k - 1]))
                continue;
            int close = inner.IndexOf('"', k + head.Length);
            if (close < 0)
                return null;
            int prefix = k > 0 ? 1 : 0;
            return (k - prefix, close + 1 - (k - prefix), prefix);
        }
        return null;
    }

    private static bool HasTagKey(string rawTag, string tagKey) => FindTagKey(InnerTag(rawTag), tagKey) is not null;

    private static string? MergeOrReplaceTag(string rawTag, string tagKey, string tagValue, bool overwriteExisting)
    {
        string inner = InnerTag(rawTag);
        if (FindTagKey(inner, tagKey) is { } match)
        {
            if (!overwriteExisting)
                return null;
            string replaced = string.Concat(
                inner.AsSpan(0, match.Start + match.Prefix),
                $"{tagKey}:\"{tagValue}\"",
                inner.AsSpan(match.Start + match.Length));
            return $"`{replaced.Trim()}`";
        }
        string combined = inner.Trim().Length > 0 ? $"{inner.Trim()} {tagKey}:\"{tagValue}\"" : $"{tagKey}:\"{tagValue}\"";
        return $"`{combined}`";
    }

    public static AddStructTagsResult AddStructTagsToText(string source, AddStructTagsOptions? options = null)
    {
        options ??= new AddStructTagsOptions();
        string eol = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized.Split('\n');
        string tagKey = (options.TagKey ?? "json").Trim() is { Length: > 0 } k ? k : "json";
        string style = options.Style ?? "snake_case";

        var allStructs = ParseGoStructs(normalized);
        if (allStructs.Count == 0)
            return new AddStructTagsResult(false, source, 0, [], []);

        IReadOnlyList<GoStructInfo> targetStructs = allStructs;
        if (!options.AllStructs && options.CursorLine is { } cursor)
        {
            var enclosing = allStructs.Where(s => cursor >= s.StartLine && cursor <= s.EndLine).ToList();
            if (enclosing.Count > 0)
                targetStructs = enclosing;
        }

        var addedFields = new List<AddedStructTagEntry>();
        var updatedStructs = new List<string>(); // insertion-ordered set

        foreach (var st in targetStructs)
        {
            foreach (var field in st.Fields)
            {
                if (field.IsEmbedded) continue;
                if (!field.IsExported && !options.IncludeUnexported) continue;

                string baseVal = ConvertFieldName(field.Name, style);
                string tagValue = options.Omitempty ? $"{baseVal},omitempty" : baseVal;
                var (code, comment) = SplitCodeAndLineComment(lines[field.Line]);
                string codeTrimmedEnd = code.TrimEnd();
                string commentPart = comment.Length > 0 ? $" {comment.Trim()}" : "";

                if (field.RawTag is { } rawTag)
                {
                    if (HasTagKey(rawTag, tagKey) && !options.OverwriteExisting)
                        continue;
                    string? nextTag = MergeOrReplaceTag(rawTag, tagKey, tagValue, options.OverwriteExisting);
                    if (nextTag is null) continue;
                    int tagIdx = codeTrimmedEnd.LastIndexOf(rawTag, StringComparison.Ordinal);
                    if (tagIdx < 0) continue;
                    lines[field.Line] = $"{codeTrimmedEnd[..tagIdx]}{nextTag}{commentPart}";
                }
                else
                {
                    lines[field.Line] = $"{codeTrimmedEnd} `{tagKey}:\"{tagValue}\"`{commentPart}";
                }
                if (!updatedStructs.Contains(st.Name)) updatedStructs.Add(st.Name);
                addedFields.Add(new AddedStructTagEntry(st.Name, field.Name, tagKey, tagValue, field.Line));
            }
        }

        bool changed = addedFields.Count > 0;
        return new AddStructTagsResult(changed, changed ? string.Join(eol, lines) : source, addedFields.Count, updatedStructs, addedFields);
    }

    public static IReadOnlyList<GoTestFunctionInfo> DiscoverGoTests(string source)
    {
        var lines = SplitLines(source);
        var tests = new List<GoTestFunctionInfo>();

        for (int i = 0; i < lines.Length; i++)
        {
            var (code, _) = SplitCodeAndLineComment(lines[i]);
            var match = TestFuncRegex().Match(code);
            if (!match.Success) continue;

            string name = match.Groups[1].Value;
            string parameters = match.Groups[2].Value.Trim();
            string kind;
            if (name.StartsWith("Test", StringComparison.Ordinal))
            {
                if (!TestingTRegex().IsMatch(parameters)) continue;
                kind = "test";
            }
            else if (name.StartsWith("Benchmark", StringComparison.Ordinal))
            {
                if (!TestingBRegex().IsMatch(parameters)) continue;
                kind = "benchmark";
            }
            else if (name.StartsWith("Fuzz", StringComparison.Ordinal))
            {
                if (!TestingFRegex().IsMatch(parameters)) continue;
                kind = "fuzz";
            }
            else
            {
                kind = "example";
            }

            int endLine = FindMatchingClosingBraceLine(lines, i);
            var subtests = new List<GoSubtestInfo>();
            for (int j = i + 1; j < endLine; j++)
            {
                var sub = SubtestRegex().Match(lines[j]);
                if (sub.Success)
                {
                    int subEnd = FindMatchingClosingBraceLine(lines, j);
                    subtests.Add(new GoSubtestInfo(sub.Groups[1].Value, j, Math.Min(subEnd, endLine)));
                }
            }

            tests.Add(new GoTestFunctionInfo(name, kind, i, endLine, subtests));
        }

        return tests;
    }

    public static GoTestAtCursorResult? FindGoTestAtLine(string source, int lineZeroBased)
    {
        var tests = DiscoverGoTests(source);
        if (tests.Count == 0) return null;

        var enclosing = tests.FirstOrDefault(t => lineZeroBased >= t.StartLine && lineZeroBased <= t.EndLine);
        if (enclosing is null)
            return null;

        var subtest = enclosing.Subtests.FirstOrDefault(st => lineZeroBased >= st.StartLine && lineZeroBased <= st.EndLine);
        string escapedTest = EscapeRegExp(enclosing.Name);
        string runPattern = subtest is not null
            ? $"^{escapedTest}$/^{EscapeRegExp(WhitespaceRunRegex().Replace(subtest.Name, "_"))}$"
            : $"^{escapedTest}$";

        return new GoTestAtCursorResult(enclosing, subtest, runPattern);
    }
}
