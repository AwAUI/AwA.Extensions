using System.Globalization;
using System.Text.RegularExpressions;

namespace AwaCSharp;

// Port of src/testing/trxParser.ts: Visual Studio TRX XML test result parser + .NET stack trace file:line frame
// extractor. Regexes mirror the JS originals; JS-specific classes are spelled out so .NET matches identically:
//   \s  -> JsWs (JS whitespace + line terminators; .NET \s differs on U+0085 / U+FEFF)
//   \d  -> [0-9], \w -> [A-Za-z0-9_], \b next to a literal word char -> ASCII look-around
//   .   -> [^\n\r\u2028\u2029], multiline ^/$ -> look-arounds on JS line terminators, non-multiline $ -> \z

/// <summary>String values of the TS <c>TestOutcomeState</c> union.</summary>
public static class TestOutcomeState
{
    public const string Passed = "passed";
    public const string Failed = "failed";
    public const string Skipped = "skipped";
    public const string Running = "running";
    public const string NotRun = "notRun";
}

public sealed record ParsedStackFrame(string Method, string FilePath, int Line, string Raw);

public sealed record TrxTestCaseResult(
    string TestId,
    string TestName,
    string Fqn,
    string Outcome,
    long DurationMs,
    string? ErrorMessage,
    string? StackTrace,
    IReadOnlyList<ParsedStackFrame> StackFrames,
    string? Stdout);

public sealed record ParsedTrxReport(
    string Outcome,
    int Total,
    int Executed,
    int Passed,
    int Failed,
    int Skipped,
    IReadOnlyList<TrxTestCaseResult> Results);

public static partial class TrxParser
{
    private const string JsWs = @"[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]";
    private const string JsLineTerminators = @"\n\r\u2028\u2029";
    // JS (non-unicode) \b tests the raw character, never case-folded, hence (?-i:...).
    private const string NotWordAfter = "(?!(?-i:[A-Za-z0-9_]))";
    private const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex("&#x([0-9a-fA-F]+);")]
    private static partial Regex HexEntityRegex();

    [GeneratedRegex("&#([0-9]+);")]
    private static partial Regex DecEntityRegex();

    [GeneratedRegex("([A-Za-z_][A-Za-z0-9_.:-]*)" + JsWs + "*=" + JsWs + "*(?:\"([^\"]*)\"|'([^']*)')")]
    private static partial Regex XmlAttrRegex();

    [GeneratedRegex(@"^(?:([0-9]+)\.)?([0-9]+):([0-9]+):([0-9]+(?:\.[0-9]+)?)\z")]
    private static partial Regex DurationRegex();

    [GeneratedRegex(
        "(?:^|(?<=[" + JsLineTerminators + "]))" + JsWs + "*at" + JsWs + "+([^" + JsLineTerminators + "]+?)" + JsWs + "+in" + JsWs +
        @"+((?:[A-Za-z]:\\|/)[^:\r\n]+?):line" + JsWs + "+([0-9]+)" + JsWs + "*(?=[" + JsLineTerminators + @"]|\z)")]
    private static partial Regex StackFrameRegex();

    [GeneratedRegex("<UnitTest" + NotWordAfter + @"([^>]*)>([\s\S]*?)</UnitTest>", Ci)]
    private static partial Regex UnitTestRegex();

    [GeneratedRegex("<TestMethod" + NotWordAfter + "([^>]*?)/?>", Ci)]
    private static partial Regex TestMethodRegex();

    [GeneratedRegex("<UnitTestResult" + NotWordAfter + @"([^>]*?)(?:/>|>([\s\S]*?)</UnitTestResult>)", Ci)]
    private static partial Regex UnitTestResultRegex();

    [GeneratedRegex(@"\([^" + JsLineTerminators + @"]*\)\z")]
    private static partial Regex TrailingParensRegex();

    [GeneratedRegex("<ErrorInfo" + NotWordAfter + @"[^>]*>([\s\S]*?)</ErrorInfo>", Ci)]
    private static partial Regex ErrorInfoRegex();

    [GeneratedRegex("<Message" + NotWordAfter + @"[^>]*>([\s\S]*?)</Message>", Ci)]
    private static partial Regex MessageTagRegex();

    [GeneratedRegex("<StackTrace" + NotWordAfter + @"[^>]*>([\s\S]*?)</StackTrace>", Ci)]
    private static partial Regex StackTraceTagRegex();

    [GeneratedRegex("<StdOut" + NotWordAfter + @"[^>]*>([\s\S]*?)</StdOut>", Ci)]
    private static partial Regex StdOutTagRegex();

    [GeneratedRegex("<ResultSummary" + NotWordAfter + "([^>]*)>", Ci)]
    private static partial Regex ResultSummaryRegex();

    [GeneratedRegex("<Counters" + NotWordAfter + "([^>]*?)/?>", Ci)]
    private static partial Regex CountersRegex();

    [GeneratedRegex(@"^[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z")]
    private static partial Regex JsDecimalLiteralRegex();

    private static string DecodeXmlEntities(string str)
    {
        str = HexEntityRegex().Replace(str, m => FromCodePoint(ParseIntOrInfinity(m.Groups[1].Value, 16)));
        str = DecEntityRegex().Replace(str, m => FromCodePoint(ParseIntOrInfinity(m.Groups[1].Value, 10)));
        return str
            .Replace("&quot;", "\"", StringComparison.Ordinal)
            .Replace("&apos;", "'", StringComparison.Ordinal)
            .Replace("&lt;", "<", StringComparison.Ordinal)
            .Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);
    }

    // parseInt over an all-digit string; anything beyond the code point range only needs to stay out of range.
    private static double ParseIntOrInfinity(string digits, int radix)
    {
        double value = 0;
        foreach (var ch in digits)
        {
            value = value * radix + HexDigitValue(ch);
            if (value > 0x10FFFF) return double.PositiveInfinity;
        }
        return value;
    }

    private static int HexDigitValue(char ch) => ch switch
    {
        >= '0' and <= '9' => ch - '0',
        >= 'a' and <= 'f' => ch - 'a' + 10,
        _ => ch - 'A' + 10,
    };

    // String.fromCodePoint: throws RangeError above U+10FFFF, but (unlike char.ConvertFromUtf32) allows lone surrogates.
    private static string FromCodePoint(double codePoint)
    {
        if (codePoint > 0x10FFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(codePoint), "Invalid code point " + codePoint.ToString(CultureInfo.InvariantCulture));
        }
        var cp = (int)codePoint;
        return cp <= 0xFFFF ? ((char)cp).ToString() : char.ConvertFromUtf32(cp);
    }

    private static Dictionary<string, string> ParseXmlAttrs(string raw)
    {
        var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in XmlAttrRegex().Matches(raw))
        {
            var value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : "";
            attrs[m.Groups[1].Value] = DecodeXmlEntities(value);
        }
        return attrs;
    }

    /// <summary>Converts TRX duration format "HH:MM:SS.fffffff" (optionally "D.HH:MM:SS") to milliseconds.</summary>
    public static long ParseTrxDurationMs(string? duration)
    {
        if (string.IsNullOrEmpty(duration)) return 0;
        var m = DurationRegex().Match(JsTrim(duration));
        if (!m.Success) return 0;
        var days = m.Groups[1].Success && m.Groups[1].Length > 0 ? ParseDouble(m.Groups[1].Value) : 0;
        var hours = ParseDouble(m.Groups[2].Value);
        var minutes = ParseDouble(m.Groups[3].Value);
        var seconds = ParseDouble(m.Groups[4].Value);
        // Math.round on a non-negative value == round half away from zero.
        return (long)Math.Round((((days * 24 + hours) * 60 + minutes) * 60 + seconds) * 1000, MidpointRounding.AwayFromZero);
    }

    /// <summary>Extracts clickable filePath:lineNumber frames from .NET stack traces (Unix and Windows paths).</summary>
    public static IReadOnlyList<ParsedStackFrame> ParseStackTraceFrames(string? stackTrace)
    {
        if (string.IsNullOrEmpty(stackTrace)) return [];
        var frames = new List<ParsedStackFrame>();
        foreach (Match m in StackFrameRegex().Matches(stackTrace))
        {
            frames.Add(new ParsedStackFrame(
                Method: JsTrim(m.Groups[1].Value),
                FilePath: JsTrim(m.Groups[2].Value),
                Line: ToInt32Saturating(ParseDouble(m.Groups[3].Value)),
                Raw: JsTrim(m.Value)));
        }
        return frames;
    }

    private static string NormalizeOutcome(string? raw)
    {
        var lower = (raw ?? "").ToLowerInvariant();
        if (lower == "passed") return TestOutcomeState.Passed;
        if (lower is "failed" or "error" or "timeout" or "aborted") return TestOutcomeState.Failed;
        if (lower is "notexecuted" or "skipped" or "inconclusive" or "notrunnable") return TestOutcomeState.Skipped;
        return TestOutcomeState.NotRun;
    }

    private static string? ExtractTagInner(string xml, Regex tagRegex)
    {
        var m = tagRegex.Match(xml);
        return m.Success ? JsTrim(DecodeXmlEntities(m.Groups[1].Value)) : null;
    }

    public static ParsedTrxReport ParseTrxXml(string xml)
    {
        // 1. Index TestDefinitions (<UnitTest id="..."> -> <TestMethod className="..." name="..." />)
        var fqnByTestId = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in UnitTestRegex().Matches(xml))
        {
            var utAttrs = ParseXmlAttrs(m.Groups[1].Value);
            if (!utAttrs.TryGetValue("id", out var id) || id.Length == 0) continue;
            utAttrs.TryGetValue("name", out var utName);
            var tmMatch = TestMethodRegex().Match(m.Groups[2].Value);
            if (tmMatch.Success)
            {
                var tmAttrs = ParseXmlAttrs(tmMatch.Groups[1].Value);
                var className = JsTrim((tmAttrs.GetValueOrDefault("className") ?? "").Split(',')[0]);
                var methodName = JsTrim(tmAttrs.GetValueOrDefault("name") ?? "");
                if (className.Length > 0 && methodName.Length > 0)
                {
                    fqnByTestId[id] = $"{className}.{methodName}";
                }
                else if (!string.IsNullOrEmpty(utName))
                {
                    fqnByTestId[id] = utName;
                }
            }
            else if (!string.IsNullOrEmpty(utName))
            {
                fqnByTestId[id] = utName;
            }
        }

        // 2. Parse <UnitTestResult ...>
        var results = new List<TrxTestCaseResult>();
        foreach (Match m in UnitTestResultRegex().Matches(xml))
        {
            var attrs = ParseXmlAttrs(m.Groups[1].Value);
            var body = m.Groups[2].Success ? m.Groups[2].Value : "";
            var testId = attrs.GetValueOrDefault("testId") ?? "";
            var testName = attrs.GetValueOrDefault("testName") ?? "";
            var fqn = fqnByTestId.TryGetValue(testId, out var known) ? known : TrailingParensRegex().ReplaceLiteral(testName, "", 1);
            var outcome = NormalizeOutcome(attrs.GetValueOrDefault("outcome"));
            var durationMs = ParseTrxDurationMs(attrs.GetValueOrDefault("duration"));

            var errorInfoMatch = ErrorInfoRegex().Match(body);
            var errorBody = errorInfoMatch.Success ? errorInfoMatch.Groups[1].Value : "";
            var errorMessage = errorBody.Length > 0 ? ExtractTagInner(errorBody, MessageTagRegex()) : null;
            var stackTrace = errorBody.Length > 0 ? ExtractTagInner(errorBody, StackTraceTagRegex()) : null;
            var stackFrames = ParseStackTraceFrames(stackTrace);
            var stdout = ExtractTagInner(body, StdOutTagRegex());

            results.Add(new TrxTestCaseResult(testId, testName, fqn, outcome, durationMs, errorMessage, stackTrace, stackFrames, stdout));
        }

        // 3. Parse <ResultSummary> counters (fallback to computed counts)
        var summaryMatch = ResultSummaryRegex().Match(xml);
        var summaryOutcome = summaryMatch.Success
            ? ParseXmlAttrs(summaryMatch.Groups[1].Value).GetValueOrDefault("outcome") ?? "Completed"
            : "Completed";
        var countersMatch = CountersRegex().Match(xml);
        var counters = countersMatch.Success ? ParseXmlAttrs(countersMatch.Groups[1].Value) : new Dictionary<string, string>(StringComparer.Ordinal);

        var passed = counters.TryGetValue("passed", out var passedRaw)
            ? ToInt32Saturating(JsNumber(passedRaw))
            : results.Count(r => r.Outcome == TestOutcomeState.Passed);
        var failed = counters.TryGetValue("failed", out var failedRaw)
            ? ToInt32Saturating(JsNumber(failedRaw))
            : results.Count(r => r.Outcome == TestOutcomeState.Failed);
        var total = counters.TryGetValue("total", out var totalRaw)
            ? ToInt32Saturating(JsNumber(totalRaw))
            : results.Count;
        var executed = counters.TryGetValue("executed", out var executedRaw)
            ? ToInt32Saturating(JsNumber(executedRaw))
            : passed + failed;
        var skipped = Math.Max(0, total - passed - failed);

        return new ParsedTrxReport(summaryOutcome, total, executed, passed, failed, skipped, results);
    }

    // --- JS semantics helpers ---

    // String.prototype.trim(): JS WhiteSpace + LineTerminator (includes U+FEFF, excludes U+0085).
    private static readonly char[] JsTrimChars =
    [
        '\t', '\n', '\v', '\f', '\r', ' ', '\u00a0', '\u1680', '\u2000', '\u2001', '\u2002', '\u2003', '\u2004', '\u2005',
        '\u2006', '\u2007', '\u2008', '\u2009', '\u200a', '\u2028', '\u2029', '\u202f', '\u205f', '\u3000', '\ufeff',
    ];

    private static string JsTrim(string value) => value.Trim(JsTrimChars);

    private static double ParseDouble(string digits) => double.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture);

    // Number(string): trimmed, "" -> 0, decimal / 0x / 0o / 0b / Infinity literals, otherwise NaN.
    private static double JsNumber(string raw)
    {
        var s = JsTrim(raw);
        if (s.Length == 0) return 0;
        if (s.Length > 2 && s[0] == '0' && (char)(s[1] | 0x20) is 'x' or 'o' or 'b')
        {
            var radix = (char)(s[1] | 0x20) switch { 'x' => 16, 'o' => 8, _ => 2 };
            double value = 0;
            for (var i = 2; i < s.Length; i++)
            {
                var ch = s[i];
                var digit = ch switch
                {
                    >= '0' and <= '9' => ch - '0',
                    >= 'a' and <= 'z' => ch - 'a' + 10,
                    >= 'A' and <= 'Z' => ch - 'A' + 10,
                    _ => 99,
                };
                if (digit >= radix) return double.NaN;
                value = value * radix + digit;
            }
            return value;
        }
        if (s is "Infinity" or "+Infinity") return double.PositiveInfinity;
        if (s == "-Infinity") return double.NegativeInfinity;
        return JsDecimalLiteralRegex().IsMatch(s) ? ParseDouble(s) : double.NaN;
    }

    // number -> int for the C# int-typed fields: truncates, saturates, NaN -> 0.
    private static int ToInt32Saturating(double value)
    {
        if (double.IsNaN(value)) return 0;
        if (value >= int.MaxValue) return int.MaxValue;
        if (value <= int.MinValue) return int.MinValue;
        return (int)value;
    }
}
