using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaRust;

public enum RustCodeLensTargetKind
{
    Test,
    Main,
}

/// <summary>A discovered Rust test or <c>fn main()</c> target (0-based line numbers).</summary>
public sealed record RustCodeLensTarget(
    RustCodeLensTargetKind Kind,
    string Name,
    string FullPath,
    int Line,
    int FnLine,
    bool IsAsync);

/// <summary>
/// Zero-Regex span/line CodeLens provider for Rust <c>.rs</c> files: emits Run/Debug CodeLenses for
/// <c>#[test]</c>, <c>#[tokio::test]</c>, <c>#[async_std::test]</c> functions and <c>fn main()</c>.
/// </summary>
public sealed class RustCodeLensProvider
{
    public static bool IsRustFile(string? fileName) =>
        !string.IsNullOrEmpty(fileName) && fileName.EndsWith(".rs", StringComparison.OrdinalIgnoreCase);

    public Task<IReadOnlyList<CodeLens>> ProvideCodeLensesAsync(TextDocument document, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return Task.FromResult(ProvideCodeLenses(document.LanguageId, document.FileName, document.GetText()));
    }

    public IReadOnlyList<CodeLens> ProvideCodeLenses(string languageId, string fileName, string text)
    {
        if (!string.Equals(languageId, "rust", StringComparison.Ordinal) || !IsRustFile(fileName))
            return [];

        var targets = ScanTargets(text.AsSpan());
        if (targets.Count == 0)
            return [];

        var lenses = new List<CodeLens>(targets.Count * 2);
        foreach (var target in targets)
        {
            var range = new TextRange(target.Line, 0, target.Line, 0);
            if (target.Kind == RustCodeLensTargetKind.Test)
            {
                lenses.Add(new CodeLens(range, new Command(
                    "awacode.rust.runTest",
                    "▶ Run Test",
                    [JsonValue.Create(fileName), JsonValue.Create(target.FullPath)])));
                lenses.Add(new CodeLens(range, new Command(
                    "awacode.rust.debugTest",
                    "🐞 Debug Test",
                    [JsonValue.Create(fileName), JsonValue.Create(target.FullPath)])));
            }
            else
            {
                lenses.Add(new CodeLens(range, new Command(
                    "awacode.rust.run",
                    "▶ Run",
                    [JsonValue.Create(fileName)])));
                lenses.Add(new CodeLens(range, new Command(
                    "awacode.rust.debugBin",
                    "🐞 Debug",
                    [JsonValue.Create(fileName)])));
            }
        }

        return lenses;
    }

    /// <summary>Zero-Regex scan returning only discovered test functions (used by the Explorer TreeView).</summary>
    public static List<RustCodeLensTarget> ScanTests(ReadOnlySpan<char> source)
    {
        var all = ScanTargets(source);
        var tests = new List<RustCodeLensTarget>();
        foreach (var t in all)
        {
            if (t.Kind == RustCodeLensTargetKind.Test)
                tests.Add(t);
        }
        return tests;
    }

    /// <summary>
    /// Zero-Regex span/line scanner for Rust <c>#[test]</c>/<c>#[tokio::test]</c>/<c>#[async_std::test]</c>
    /// functions (including nested <c>mod name { ... }</c> paths) and top-level <c>fn main()</c>.
    /// </summary>
    public static List<RustCodeLensTarget> ScanTargets(ReadOnlySpan<char> source)
    {
        var targets = new List<RustCodeLensTarget>();
        var modStack = new List<(string Name, int CloseAtDepth)>();

        int blockCommentDepth = 0;
        int rawStringHashes = -1; // -1 = not inside raw string
        int braceDepth = 0;

        bool pendingTest = false;
        int pendingAttrLine = -1;
        bool pendingAttrBlock = false;

        int lineNumber = 0;
        int pos = 0;

        while (pos <= source.Length)
        {
            int lineStart = pos;
            int nlRel = source[pos..].IndexOf('\n');
            int lineEnd = nlRel >= 0 ? pos + nlRel : source.Length;
            int trimmedEnd = lineEnd > lineStart && source[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
            var line = source[lineStart..trimmedEnd];

            bool outsideMultiline = blockCommentDepth == 0 && rawStringHashes < 0;
            int depthBefore = braceDepth;

            if (outsideMultiline)
            {
                var trimmed = line.Trim();

                if (TryParseInlineMod(trimmed, out string modName))
                {
                    modStack.Add((modName, depthBefore));
                    pendingTest = false;
                    pendingAttrLine = -1;
                    pendingAttrBlock = false;
                }
                else if (trimmed.StartsWith("#[", StringComparison.Ordinal))
                {
                    if (IsTestAttribute(trimmed))
                    {
                        if (!pendingAttrBlock)
                            pendingAttrLine = lineNumber;
                        pendingTest = true;
                        pendingAttrBlock = true;
                    }
                    else
                    {
                        if (!pendingAttrBlock)
                            pendingAttrLine = lineNumber;
                        pendingAttrBlock = true;
                    }
                }
                else if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    // Keep pending attribute across doc comments or blank lines.
                    if (trimmed.Length == 0 && !pendingTest)
                    {
                        pendingAttrBlock = false;
                        pendingAttrLine = -1;
                    }
                }
                else if (TryParseFnHeader(trimmed, out string fnName, out bool isAsync))
                {
                    if (pendingTest)
                    {
                        string fullPath = modStack.Count > 0
                            ? string.Join("::", modStack.Select(static m => m.Name)) + "::" + fnName
                            : fnName;
                        targets.Add(new RustCodeLensTarget(
                            RustCodeLensTargetKind.Test,
                            fnName,
                            fullPath,
                            pendingAttrLine >= 0 ? pendingAttrLine : lineNumber,
                            lineNumber,
                            isAsync));
                    }
                    else if (depthBefore == 0 && string.Equals(fnName, "main", StringComparison.Ordinal))
                    {
                        targets.Add(new RustCodeLensTarget(
                            RustCodeLensTargetKind.Main,
                            "main",
                            "main",
                            pendingAttrBlock && pendingAttrLine >= 0 ? pendingAttrLine : lineNumber,
                            lineNumber,
                            isAsync));
                    }
                    pendingTest = false;
                    pendingAttrLine = -1;
                    pendingAttrBlock = false;
                }
                else
                {
                    pendingTest = false;
                    pendingAttrLine = -1;
                    pendingAttrBlock = false;
                }
            }

            var (opens, closes) = ScanRustBraces(line, ref blockCommentDepth, ref rawStringHashes);
            braceDepth = Math.Max(0, braceDepth + opens - closes);

            while (modStack.Count > 0 && braceDepth <= modStack[^1].CloseAtDepth)
                modStack.RemoveAt(modStack.Count - 1);

            if (nlRel < 0)
                break;
            pos = lineEnd + 1;
            lineNumber++;
        }

        return targets;
    }

    private static bool IsTestAttribute(ReadOnlySpan<char> trimmed)
    {
        if (!trimmed.StartsWith("#[", StringComparison.Ordinal))
            return false;

        var inner = trimmed[2..].TrimStart();
        int end = 0;
        while (end < inner.Length && (IsIdentChar(inner[end]) || inner[end] == ':'))
            end++;
        if (end == 0)
            return false;

        var attrPath = inner[..end];
        var after = inner[end..].TrimStart();
        if (after.Length > 0 && after[0] is not ('(' or ']'))
            return false;

        // Matches `test`, `tokio::test`, `async_std::test`, `actix_rt::test`, `core::prelude::v1::test`,
        // `rstest`, `rstest::rstest`, `test_case`.
        if (attrPath.Equals("test", StringComparison.Ordinal) ||
            attrPath.EndsWith("::test", StringComparison.Ordinal) ||
            attrPath.Equals("rstest", StringComparison.Ordinal) ||
            attrPath.StartsWith("rstest::", StringComparison.Ordinal) ||
            attrPath.Equals("test_case", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static bool TryParseInlineMod(ReadOnlySpan<char> trimmed, out string modName)
    {
        modName = "";
        var s = SkipVisibility(trimmed);
        if (!TryConsumeKeyword(s, "mod", out s))
            return false;

        int idEnd = ReadIdent(s);
        if (idEnd == 0)
            return false;

        var nameSpan = s[..idEnd];
        var rest = s[idEnd..].TrimStart();
        if (rest.Length == 0 || rest[0] != '{')
            return false;

        modName = nameSpan.ToString();
        return true;
    }

    private static bool TryParseFnHeader(ReadOnlySpan<char> trimmed, out string fnName, out bool isAsync)
    {
        fnName = "";
        isAsync = false;

        var s = SkipVisibility(trimmed);
        if (TryConsumeKeyword(s, "default", out var afterDefault))
            s = afterDefault;
        if (TryConsumeKeyword(s, "const", out var afterConst))
            s = afterConst;
        if (TryConsumeKeyword(s, "async", out var afterAsync))
        {
            isAsync = true;
            s = afterAsync;
        }
        if (TryConsumeKeyword(s, "unsafe", out var afterUnsafe))
            s = afterUnsafe;
        if (TryConsumeKeyword(s, "extern", out var afterExtern))
        {
            s = afterExtern;
            if (s.Length > 0 && s[0] == '"')
            {
                int q = s[1..].IndexOf('"');
                if (q >= 0) s = s[(q + 2)..].TrimStart();
            }
        }
        if (!TryConsumeKeyword(s, "fn", out s))
            return false;

        int idEnd = ReadIdent(s);
        if (idEnd == 0)
            return false;

        var nameSpan = s[..idEnd];
        var rest = s[idEnd..].TrimStart();
        // Skip optional generic parameters `<...>`
        if (rest.Length > 0 && rest[0] == '<')
        {
            int depth = 0;
            int idx = 0;
            while (idx < rest.Length)
            {
                if (rest[idx] == '<') depth++;
                else if (rest[idx] == '>')
                {
                    depth--;
                    if (depth == 0)
                    {
                        idx++;
                        break;
                    }
                }
                idx++;
            }
            if (depth != 0)
                return false;
            rest = rest[idx..].TrimStart();
        }

        if (rest.Length == 0 || rest[0] != '(')
            return false;

        fnName = nameSpan.ToString();
        return true;
    }

    private static ReadOnlySpan<char> SkipVisibility(ReadOnlySpan<char> s)
    {
        if (!s.StartsWith("pub", StringComparison.Ordinal))
            return s;
        if (s.Length == 3)
            return s;

        var afterPub = s[3..];
        if (afterPub[0] == '(')
        {
            int close = afterPub.IndexOf(')');
            if (close < 0)
                return s;
            var afterScope = afterPub[(close + 1)..];
            return afterScope.Length > 0 && char.IsWhiteSpace(afterScope[0]) ? afterScope.TrimStart() : s;
        }
        return char.IsWhiteSpace(afterPub[0]) ? afterPub.TrimStart() : s;
    }

    private static bool TryConsumeKeyword(ReadOnlySpan<char> s, ReadOnlySpan<char> keyword, out ReadOnlySpan<char> rest)
    {
        if (s.StartsWith(keyword, StringComparison.Ordinal) && s.Length > keyword.Length && char.IsWhiteSpace(s[keyword.Length]))
        {
            rest = s[keyword.Length..].TrimStart();
            return true;
        }
        rest = s;
        return false;
    }

    private static int ReadIdent(ReadOnlySpan<char> s)
    {
        if (s.Length == 0 || !IsIdentStart(s[0]))
            return 0;
        int i = 1;
        while (i < s.Length && IsIdentChar(s[i]))
            i++;
        return i;
    }

    private static bool IsIdentStart(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_';

    private static bool IsIdentChar(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_';

    private static (int Opens, int Closes) ScanRustBraces(ReadOnlySpan<char> line, ref int blockCommentDepth, ref int rawStringHashes)
    {
        int opens = 0;
        int closes = 0;
        bool inDouble = false;
        int len = line.Length;

        for (int i = 0; i < len; i++)
        {
            char ch = line[i];
            char next = i + 1 < len ? line[i + 1] : '\0';

            if (blockCommentDepth > 0)
            {
                if (ch == '/' && next == '*')
                {
                    blockCommentDepth++;
                    i++;
                }
                else if (ch == '*' && next == '/')
                {
                    blockCommentDepth--;
                    i++;
                }
                continue;
            }

            if (rawStringHashes >= 0)
            {
                if (ch == '"')
                {
                    int hashes = 0;
                    while (i + 1 + hashes < len && line[i + 1 + hashes] == '#' && hashes < rawStringHashes)
                        hashes++;
                    if (hashes == rawStringHashes)
                    {
                        i += hashes;
                        rawStringHashes = -1;
                    }
                }
                continue;
            }

            if (inDouble)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == '"') inDouble = false;
                continue;
            }

            if (ch == '/' && next == '/')
                break;
            if (ch == '/' && next == '*')
            {
                blockCommentDepth++;
                i++;
                continue;
            }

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
                        rawStringHashes = h;
                        i = rIdx + 1 + h;
                        continue;
                    }
                }
            }

            if (ch == '"')
            {
                inDouble = true;
                continue;
            }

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
                continue;
            }

            if (ch == '{') opens++;
            else if (ch == '}') closes++;
        }

        return (opens, closes);
    }
}
