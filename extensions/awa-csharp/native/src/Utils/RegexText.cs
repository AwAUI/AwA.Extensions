using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AwaCSharp;

/// <summary>
/// <c>regex.Replace(input, "literal"[, count])</c> without the replacement-pattern parser. The string overloads of
/// <see cref="Regex.Replace(string, string, int)"/> parse the replacement with <c>RegexParser.ParseReplacement</c>
/// (plus <c>RegexNode</c> reduction), which keeps part of the regex parser in the NativeAOT image even when every
/// pattern is a <c>[GeneratedRegex]</c>. <see cref="Regex.EnumerateMatches(string)"/> yields exactly the matches
/// Replace would substitute (same left-to-right scan, same empty-match bump-along).
/// </summary>
internal static class RegexText
{
    /// <param name="literal">Inserted verbatim; must not contain '$' (substitutions are not supported).</param>
    /// <param name="count">Maximum number of replacements; -1 replaces every match (like Regex.Replace).</param>
    internal static string ReplaceLiteral(this Regex regex, string input, string literal, int count = -1)
    {
        Debug.Assert(!literal.Contains('$'), "ReplaceLiteral does not implement $ substitutions.");
        Debug.Assert((regex.Options & RegexOptions.RightToLeft) == 0, "ReplaceLiteral only supports left-to-right regexes.");
        if (count == 0) return input;

        StringBuilder? sb = null;
        int copied = 0;
        foreach (ValueMatch m in regex.EnumerateMatches(input))
        {
            sb ??= new StringBuilder(input.Length);
            sb.Append(input, copied, m.Index - copied).Append(literal);
            copied = m.Index + m.Length;
            if (--count == 0) break;
        }
        if (sb is null) return input;
        return sb.Append(input, copied, input.Length - copied).ToString();
    }
}
