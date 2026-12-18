using System.Globalization;

namespace AwaCSharp;

/// <summary>
/// Regex-free building blocks for the XML edits/lookups whose patterns used to be assembled at runtime from a
/// dynamic value (tag name, package id, project path, folder name). Every remaining regex in the host is a
/// <c>[GeneratedRegex]</c>, which lets NativeAOT drop the regex parser, interpreter and NonBacktracking engine.
/// The helpers reproduce .NET backtracking semantics of the original patterns under
/// <c>RegexOptions.IgnoreCase | RegexOptions.CultureInvariant</c> exactly; the tests compare them with the old
/// dynamic regexes.
/// </summary>
internal static class CiXmlScanner
{
    private static readonly System.Buffers.SearchValues<char> JsLineTerminators =
        System.Buffers.SearchValues.Create("\n\r\u2028\u2029");

    /// <summary>
    /// Literal equivalence of <c>RegexOptions.IgnoreCase | RegexOptions.CultureInvariant</c>. With
    /// InvariantGlobalization (the published host) the regex case-equivalence table is exactly "same
    /// <see cref="char.ToLowerInvariant"/>" for every UTF-16 code unit (e.g. <c>k</c> ~ <c>K</c> ~ U+212A KELVIN SIGN,
    /// but not <c>s</c> ~ U+017F). '&lt;', '&gt;', '/', '"', '=', ' ' and '\t' have no equivalents, so ordinal
    /// searches for them are exact.
    /// </summary>
    internal static bool CharEquals(char input, char pattern) =>
        input == pattern || char.ToLowerInvariant(input) == char.ToLowerInvariant(pattern);

    /// <summary>Whether <paramref name="literal"/> matches case-insensitively (regex semantics) at <paramref name="index"/>.</summary>
    internal static bool MatchesAt(string s, int index, string literal)
    {
        if ((uint)index > (uint)s.Length || literal.Length > s.Length - index) return false;
        for (int k = 0; k < literal.Length; k++)
        {
            if (!CharEquals(s[index + k], literal[k])) return false;
        }
        return true;
    }

    /// <summary>The JS <c>\s</c> class spelled out as <c>[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]</c>.</summary>
    internal static bool IsJsWhiteSpace(char c) =>
        c is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00a0' or '\u1680' or (>= '\u2000' and <= '\u200a')
            or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';

    /// <summary><c>(?-i:[A-Za-z0-9_])</c>: the JS (non-unicode) <c>\w</c> tested on the raw character.</summary>
    internal static bool IsAsciiWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private const int BoundaryWordCategories =
        1 << (int)UnicodeCategory.UppercaseLetter |
        1 << (int)UnicodeCategory.LowercaseLetter |
        1 << (int)UnicodeCategory.TitlecaseLetter |
        1 << (int)UnicodeCategory.ModifierLetter |
        1 << (int)UnicodeCategory.OtherLetter |
        1 << (int)UnicodeCategory.NonSpacingMark |
        1 << (int)UnicodeCategory.DecimalDigitNumber |
        1 << (int)UnicodeCategory.ConnectorPunctuation;

    /// <summary>A word character for the .NET <c>\b</c> anchor (<c>\w</c> without <c>\p{Mc}</c>, plus U+200C/U+200D).</summary>
    internal static bool IsBoundaryWordChar(char c) =>
        (BoundaryWordCategories & (1 << (int)CharUnicodeInfo.GetUnicodeCategory(c))) != 0 || c == '\u200C' || c == '\u200D';

    /// <summary>The .NET <c>\b</c> anchor at <paramref name="index"/>.</summary>
    internal static bool IsWordBoundary(string s, int index) =>
        (index > 0 && IsBoundaryWordChar(s[index - 1])) != (index < s.Length && IsBoundaryWordChar(s[index]));

    /// <summary><c>(?:^|(?&lt;=[\n\r\u2028\u2029]))</c>: JS multiline <c>^</c>.</summary>
    internal static bool IsJsLineStart(string s, int index) =>
        index == 0 || s[index - 1] is '\n' or '\r' or '\u2028' or '\u2029';

    /// <summary>Index of the next JS line start strictly after <paramref name="index"/>, or -1.</summary>
    internal static int NextJsLineStart(string s, int index)
    {
        int i = index < s.Length ? s.AsSpan(index).IndexOfAny(JsLineTerminators) : -1;
        return i < 0 ? -1 : index + i + 1;
    }

    /// <summary>Greedy <c>[ \t]*</c>.</summary>
    internal static int SkipSpacesAndTabs(string s, int i)
    {
        while (i < s.Length && s[i] is ' ' or '\t') i++;
        return i;
    }

    /// <summary>Greedy <c>[ \t]*\r?\n?</c> (always succeeds).</summary>
    internal static int SkipTrailingLineBreak(string s, int i)
    {
        i = SkipSpacesAndTabs(s, i);
        if (i < s.Length && s[i] == '\r') i++;
        if (i < s.Length && s[i] == '\n') i++;
        return i;
    }

    /// <summary>Index of <paramref name="c"/> at or after <paramref name="from"/>, or <c>s.Length</c> — the end of a <c>[^c]*</c> run.</summary>
    internal static int IndexOfOrEnd(string s, char c, int from)
    {
        int i = s.IndexOf(c, from);
        return i < 0 ? s.Length : i;
    }

    /// <summary>
    /// <c>&lt;name(?!(?-i:[A-Za-z0-9_]))</c> at <paramref name="lt"/> (which must hold '&lt;'); returns the index after the
    /// name, or -1.
    /// </summary>
    internal static int MatchOpenTagName(string s, int lt, string name)
    {
        if (!MatchesAt(s, lt + 1, name)) return -1;
        int after = lt + 1 + name.Length;
        return after < s.Length && IsAsciiWordChar(s[after]) ? -1 : after;
    }

    /// <summary><c>attr JsWs* = JsWs* "</c> at <paramref name="i"/>; returns the index after the opening quote, or -1.</summary>
    /// <remarks>Greedy <c>JsWs*</c> followed by a non-whitespace literal never needs to backtrack.</remarks>
    internal static int MatchAttrOpenQuote(string s, int i, string attr)
    {
        if (!MatchesAt(s, i, attr)) return -1;
        i += attr.Length;
        while (i < s.Length && IsJsWhiteSpace(s[i])) i++;
        if (i >= s.Length || s[i] != '=') return -1;
        i++;
        while (i < s.Length && IsJsWhiteSpace(s[i])) i++;
        if (i >= s.Length || s[i] != '"') return -1;
        return i + 1;
    }

    /// <summary><c>attr JsWs* = JsWs* "value"</c> (value matched as an escaped literal); returns the index after the closing quote, or -1.</summary>
    internal static int MatchQuotedAttr(string s, int i, string attr, string value)
    {
        int v = MatchAttrOpenQuote(s, i, attr);
        if (v < 0 || !MatchesAt(s, v, value)) return -1;
        int close = v + value.Length;
        return close < s.Length && s[close] == '"' ? close + 1 : -1;
    }

    /// <summary>First index at or after <paramref name="from"/> where <c>&lt;/name&gt;</c> matches case-insensitively, or -1.</summary>
    internal static int IndexOfCloseTag(string s, int from, string name)
    {
        while (from <= s.Length)
        {
            int k = s.IndexOf("</", from, StringComparison.Ordinal);
            if (k < 0) return -1;
            int gt = k + 2 + name.Length;
            if (gt < s.Length && s[gt] == '>' && MatchesAt(s, k + 2, name)) return k;
            from = k + 1;
        }
        return -1;
    }
}
