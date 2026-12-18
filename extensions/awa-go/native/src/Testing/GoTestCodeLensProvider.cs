using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaGo;

/// <summary>A discovered Go test, benchmark, fuzz, or example function (0-based line).</summary>
public sealed record GoDiscoveredTest(string Name, string Kind, int Line);

/// <summary>
/// Zero-Regex span/line CodeLens provider for Go <c>*_test.go</c> files: emits Run and Debug CodeLenses above every
/// <c>func TestXxx</c>, <c>func BenchmarkXxx</c>, <c>func FuzzXxx</c>, and <c>func ExampleXxx</c> declaration.
/// </summary>
public sealed class GoTestCodeLensProvider
{
    public static bool IsGoTestFile(string? fileName) =>
        !string.IsNullOrEmpty(fileName) && fileName.EndsWith("_test.go", StringComparison.OrdinalIgnoreCase);

    public Task<IReadOnlyList<CodeLens>> ProvideCodeLensesAsync(TextDocument document, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return Task.FromResult(ProvideCodeLenses(document.LanguageId, document.FileName, document.GetText()));
    }

    public IReadOnlyList<CodeLens> ProvideCodeLenses(string languageId, string fileName, string text)
    {
        if (!string.Equals(languageId, "go", StringComparison.Ordinal) || !IsGoTestFile(fileName))
            return [];

        var targets = ScanGoTests(text.AsSpan());
        if (targets.Count == 0)
            return [];

        var lenses = new List<CodeLens>(targets.Count * 2);
        foreach (var target in targets)
        {
            var range = new TextRange(target.Line, 0, target.Line, 0);
            string runTitle = target.Kind switch
            {
                "benchmark" => "▶ Run Benchmark",
                "fuzz" => "▶ Run Fuzz",
                "example" => "▶ Run Example",
                _ => "▶ Run Test",
            };
            string debugTitle = target.Kind switch
            {
                "benchmark" => "🐞 Debug Benchmark",
                "fuzz" => "🐞 Debug Fuzz",
                _ => "🐞 Debug Test",
            };

            lenses.Add(new CodeLens(range, new Command(
                "awacode.go.runTest",
                runTitle,
                [JsonValue.Create(fileName), JsonValue.Create(target.Name), JsonValue.Create(target.Kind)])));
            lenses.Add(new CodeLens(range, new Command(
                "awacode.go.debugTest",
                debugTitle,
                [JsonValue.Create(fileName), JsonValue.Create(target.Name), JsonValue.Create(target.Kind)])));
        }

        return lenses;
    }

    /// <summary>
    /// Zero-Regex span/line scan for top-level Go <c>Test*</c>, <c>Benchmark*</c>, <c>Fuzz*</c>, and <c>Example*</c>
    /// functions. Tracks <c>/* ... */</c> block comments and raw backtick strings across lines.
    /// </summary>
    public static List<GoDiscoveredTest> ScanGoTests(ReadOnlySpan<char> source)
    {
        var results = new List<GoDiscoveredTest>();
        bool inBlockComment = false;
        bool inRawString = false;
        int lineNumber = 0;
        int pos = 0;

        while (pos <= source.Length)
        {
            int lineStart = pos;
            int nlRel = source[pos..].IndexOf('\n');
            int lineEnd = nlRel >= 0 ? pos + nlRel : source.Length;
            int trimmedEnd = lineEnd > lineStart && source[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
            var line = source[lineStart..trimmedEnd];

            if (!inBlockComment && !inRawString)
            {
                var code = StripLineComment(line);
                if (TryParseGoTestFuncHeader(code, out string name, out string kind))
                    results.Add(new GoDiscoveredTest(name, kind, lineNumber));
            }

            AdvanceMultiLineState(line, ref inBlockComment, ref inRawString);

            if (nlRel < 0)
                break;
            pos = lineEnd + 1;
            lineNumber++;
        }

        return results;
    }

    private static ReadOnlySpan<char> StripLineComment(ReadOnlySpan<char> line)
    {
        bool inDouble = false;
        bool inRaw = false;
        bool inRune = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inDouble)
            {
                if (c == '\\') { i++; continue; }
                if (c == '"') inDouble = false;
                continue;
            }
            if (inRaw)
            {
                if (c == '`') inRaw = false;
                continue;
            }
            if (inRune)
            {
                if (c == '\\') { i++; continue; }
                if (c == '\'') inRune = false;
                continue;
            }
            if (c == '"') { inDouble = true; continue; }
            if (c == '`') { inRaw = true; continue; }
            if (c == '\'') { inRune = true; continue; }
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
                return line[..i];
        }
        return line;
    }

    private static void AdvanceMultiLineState(ReadOnlySpan<char> line, ref bool inBlockComment, ref bool inRawString)
    {
        bool inDouble = false;
        bool inRune = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            char next = i + 1 < line.Length ? line[i + 1] : '\0';

            if (inBlockComment)
            {
                if (c == '*' && next == '/')
                {
                    inBlockComment = false;
                    i++;
                }
                continue;
            }
            if (inRawString)
            {
                if (c == '`')
                    inRawString = false;
                continue;
            }
            if (inDouble)
            {
                if (c == '\\') { i++; continue; }
                if (c == '"') inDouble = false;
                continue;
            }
            if (inRune)
            {
                if (c == '\\') { i++; continue; }
                if (c == '\'') inRune = false;
                continue;
            }
            if (c == '/' && next == '/')
                break;
            if (c == '/' && next == '*')
            {
                inBlockComment = true;
                i++;
                continue;
            }
            if (c == '"') { inDouble = true; continue; }
            if (c == '`') { inRawString = true; continue; }
            if (c == '\'') { inRune = true; continue; }
        }
    }

    private static bool TryParseGoTestFuncHeader(ReadOnlySpan<char> code, out string name, out string kind)
    {
        name = "";
        kind = "";

        var s = code.TrimStart();
        if (!s.StartsWith("func", StringComparison.Ordinal) || s.Length <= 4 || !IsAsciiSpace(s[4]))
            return false;

        s = s[4..].TrimStart();
        // Top-level test functions cannot have a receiver (`func (r *Recv) ...`).
        if (s.Length == 0 || s[0] == '(')
            return false;

        int idEnd = 0;
        while (idEnd < s.Length && IsGoIdentChar(s[idEnd]))
            idEnd++;
        if (idEnd == 0)
            return false;

        var fnName = s[..idEnd];
        var afterName = s[idEnd..].TrimStart();
        if (afterName.Length == 0 || afterName[0] != '(')
            return false;

        int closeParen = afterName.IndexOf(')');
        if (closeParen < 0)
            return false;
        var paramSpan = afterName[1..closeParen].Trim();

        if (fnName.StartsWith("Test", StringComparison.Ordinal))
        {
            if (fnName.Length == 4 || !IsGoExportedSuffixStart(fnName[4]))
                return false;
            if (!ContainsPointerType(paramSpan, "*testing.T"))
                return false;
            kind = "test";
        }
        else if (fnName.StartsWith("Benchmark", StringComparison.Ordinal))
        {
            if (fnName.Length == 9 || !IsGoExportedSuffixStart(fnName[9]))
                return false;
            if (!ContainsPointerType(paramSpan, "*testing.B"))
                return false;
            kind = "benchmark";
        }
        else if (fnName.StartsWith("Fuzz", StringComparison.Ordinal))
        {
            if (fnName.Length == 4 || !IsGoExportedSuffixStart(fnName[4]))
                return false;
            if (!ContainsPointerType(paramSpan, "*testing.F"))
                return false;
            kind = "fuzz";
        }
        else if (fnName.StartsWith("Example", StringComparison.Ordinal))
        {
            if (fnName.Length > 7 && !IsGoExportedSuffixStart(fnName[7]))
                return false;
            if (paramSpan.Length != 0)
                return false;
            kind = "example";
        }
        else
        {
            return false;
        }

        name = fnName.ToString();
        return true;
    }

    private static bool ContainsPointerType(ReadOnlySpan<char> paramSpan, ReadOnlySpan<char> typeToken)
    {
        int idx = paramSpan.IndexOf(typeToken, StringComparison.Ordinal);
        if (idx < 0)
            return false;
        int after = idx + typeToken.Length;
        return after == paramSpan.Length || !IsGoIdentChar(paramSpan[after]);
    }

    private static bool IsAsciiSpace(char c) => c is ' ' or '\t';

    private static bool IsGoIdentChar(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_';

    private static bool IsGoExportedSuffixStart(char c) =>
        c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';
}
