using System.Net;
using System.Text;

namespace AwaCSharp;

/// <summary>An attribute and the bounds of its (still escaped) value in the source text.</summary>
internal sealed record XmlSpanAttribute(string Name, int Start, int ValueStart, int ValueEnd, string Value);

/// <summary>An element and where it sits in the source text.</summary>
internal sealed class XmlSpanElement
{
    public required string Name { get; init; }
    public required int Start { get; init; }
    /// <summary>Index after the '&gt;' of the open tag.</summary>
    public required int OpenEnd { get; init; }
    public required bool SelfClosing { get; init; }
    public required XmlSpanElement? Parent { get; init; }
    public required IReadOnlyList<XmlSpanAttribute> Attributes { get; init; }
    public List<XmlSpanElement> Children { get; } = [];
    /// <summary>Index of the '&lt;' of the close tag (<see cref="OpenEnd"/> when self-closing).</summary>
    public int CloseStart { get; set; }
    public int End { get; set; }

    public bool Is(string name) => Name.Equals(name, StringComparison.OrdinalIgnoreCase);

    public XmlSpanAttribute? Attribute(string name) =>
        Attributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public string? this[string attribute] => Attribute(attribute)?.Value;

    public IEnumerable<XmlSpanElement> ChildrenNamed(string name) => Children.Where(c => c.Is(name));

    /// <summary>True when this element or an ancestor carries an MSBuild <c>Condition</c>.</summary>
    public bool IsConditional
    {
        get
        {
            for (var e = this; e is not null; e = e.Parent)
            {
                if (!string.IsNullOrWhiteSpace(e["Condition"]) || e.Is("When") || e.Is("Otherwise"))
                    return true;
            }
            return false;
        }
    }
}

/// <summary>
/// Minimal XML reader that keeps source positions, so project and solution files are edited in place: comments,
/// indentation, attribute order and line endings outside the edited span never change. Edits return the new text;
/// parse again before the next one. Reflection-free and without <c>System.Private.Xml</c> (NativeAOT size).
/// </summary>
internal sealed class XmlSpanDocument
{
    private XmlSpanDocument(string text, List<XmlSpanElement> all, XmlSpanElement root)
    {
        Text = text;
        All = all;
        Root = root;
        Eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
    }

    public string Text { get; }
    public string Eol { get; }
    public XmlSpanElement Root { get; }
    /// <summary>Every element in document order.</summary>
    public IReadOnlyList<XmlSpanElement> All { get; }

    public IEnumerable<XmlSpanElement> Named(string name) => All.Where(e => e.Is(name));

    public string InnerText(XmlSpanElement e) =>
        e.SelfClosing ? "" : WebUtility.HtmlDecode(Text[e.OpenEnd..e.CloseStart]).Trim();

    public static bool TryParse(string text, out XmlSpanDocument document, out string error)
    {
        try
        {
            document = Parse(text);
            error = "";
            return true;
        }
        catch (FormatException ex)
        {
            document = null!;
            error = ex.Message;
            return false;
        }
    }

    /// <exception cref="FormatException">The text is not well-formed enough to edit safely.</exception>
    public static XmlSpanDocument Parse(string text)
    {
        var all = new List<XmlSpanElement>();
        XmlSpanElement? root = null, current = null;
        int i = 0;
        while (true)
        {
            int lt = text.IndexOf('<', i);
            if (lt < 0) break;
            if (At(text, lt, "<!--")) { i = After(text, lt + 4, "-->"); continue; }
            if (At(text, lt, "<![CDATA[")) { i = After(text, lt + 9, "]]>"); continue; }
            if (At(text, lt, "<?")) { i = After(text, lt + 2, "?>"); continue; }
            if (At(text, lt, "<!")) { i = After(text, lt + 2, ">"); continue; }

            if (At(text, lt, "</"))
            {
                int gt = text.IndexOf('>', lt);
                string closing = gt < 0 ? "" : text[(lt + 2)..gt].Trim();
                if (current is null || !current.Is(closing))
                    throw new FormatException($"Unexpected closing tag '</{closing}>' at offset {lt}.");
                current.CloseStart = lt;
                current.End = gt + 1;
                current = current.Parent;
                i = gt + 1;
                continue;
            }

            int p = lt + 1;
            while (p < text.Length && !char.IsWhiteSpace(text[p]) && text[p] is not ('>' or '/')) p++;
            string name = text[(lt + 1)..p];
            if (name.Length == 0) throw new FormatException($"Invalid tag at offset {lt}.");
            var attributes = new List<XmlSpanAttribute>();
            bool selfClosing = false;
            while (true)
            {
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                if (p >= text.Length) throw new FormatException($"Unterminated tag '<{name}'.");
                if (text[p] == '>') { p++; break; }
                if (text[p] == '/') { selfClosing = true; p++; continue; }
                int nameStart = p;
                while (p < text.Length && !char.IsWhiteSpace(text[p]) && text[p] is not ('=' or '>' or '/')) p++;
                string attribute = text[nameStart..p];
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                if (attribute.Length == 0 || p >= text.Length || text[p] != '=')
                    throw new FormatException($"Attribute without a value in '<{name}'.");
                p++;
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                if (p >= text.Length || text[p] is not ('"' or '\'')) throw new FormatException($"Unquoted attribute in '<{name}'.");
                int close = text.IndexOf(text[p], p + 1);
                if (close < 0) throw new FormatException($"Unterminated attribute in '<{name}'.");
                attributes.Add(new XmlSpanAttribute(attribute, nameStart, p + 1, close, WebUtility.HtmlDecode(text[(p + 1)..close])));
                p = close + 1;
            }

            var element = new XmlSpanElement
            {
                Name = name,
                Start = lt,
                OpenEnd = p,
                SelfClosing = selfClosing,
                Parent = current,
                Attributes = attributes,
                CloseStart = p,
                End = p,
            };
            all.Add(element);
            if (current is not null) current.Children.Add(element);
            else if (root is null) root = element;
            else throw new FormatException("More than one root element.");
            if (!selfClosing) current = element;
            i = p;
        }
        if (current is not null) throw new FormatException($"Missing closing tag for '<{current.Name}>'.");
        return new XmlSpanDocument(text, all, root ?? throw new FormatException("The file has no root element."));
    }

    // ------------------------------------------------------------------ edits

    public static string Escape(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);

    /// <summary>The element's source including its own indentation and line break when it is alone on its lines.</summary>
    public (int Start, int End) LineSpan(XmlSpanElement e)
    {
        int start = e.Start, end = e.End;
        while (start > 0 && Text[start - 1] is ' ' or '\t') start--;
        while (end < Text.Length && Text[end] is ' ' or '\t') end++;
        bool ownStart = start == 0 || Text[start - 1] is '\n' or '\r';
        bool ownEnd = end == Text.Length || Text[end] is '\n' or '\r';
        if (!ownStart || !ownEnd) return (e.Start, e.End);
        if (end < Text.Length && Text[end] == '\r') end++;
        if (end < Text.Length && Text[end] == '\n') end++;
        return (start, end);
    }

    public string Source(XmlSpanElement e) => Text[e.Start..e.End];

    public string Remove(XmlSpanElement e)
    {
        var (start, end) = LineSpan(e);
        return string.Concat(Text.AsSpan(0, start), Text.AsSpan(end));
    }

    public string SetAttribute(XmlSpanElement e, string name, string value)
    {
        if (e.Attribute(name) is { } existing)
            return string.Concat(Text.AsSpan(0, existing.ValueStart), Escape(value), Text.AsSpan(existing.ValueEnd));
        int at = e.Start + 1 + e.Name.Length;
        if (e.Attributes.Count > 0) at = e.Attributes[^1].ValueEnd + 1;
        return string.Concat(Text.AsSpan(0, at), $" {name}=\"{Escape(value)}\"", Text.AsSpan(at));
    }

    public string RemoveAttribute(XmlSpanElement e, string name)
    {
        if (e.Attribute(name) is not { } existing) return Text;
        int start = existing.Start;
        while (start > 0 && char.IsWhiteSpace(Text[start - 1])) start--;
        return string.Concat(Text.AsSpan(0, start), Text.AsSpan(existing.ValueEnd + 1));
    }

    public string SetInnerText(XmlSpanElement e, string value) => e.SelfClosing
        ? string.Concat(Text.AsSpan(0, e.Start), $"<{e.Name}>{Escape(value)}</{e.Name}>", Text.AsSpan(e.End))
        : string.Concat(Text.AsSpan(0, e.OpenEnd), Escape(value), Text.AsSpan(e.CloseStart));

    /// <summary>
    /// Inserts <paramref name="source"/> (one element, first line unindented) after <paramref name="after"/>, or as the
    /// last child of <paramref name="parent"/>, using the file's indentation.
    /// </summary>
    public string InsertChild(XmlSpanElement parent, string source, XmlSpanElement? after = null)
    {
        string parentIndent = IndentOf(parent.Start);
        string indent = parent.Children.Count > 0 && IsFirstOnLine(parent.Children[0].Start)
            ? IndentOf(parent.Children[0].Start)
            : parentIndent + IndentUnit;
        string body = indent + source.ReplaceLineEndings("\n").Replace("\n", Eol + indent, StringComparison.Ordinal) + Eol;

        if (parent.SelfClosing)
        {
            int slash = Text.LastIndexOf('/', parent.OpenEnd - 1);
            string open = Text[parent.Start..slash].TrimEnd() + ">";
            return string.Concat(Text.AsSpan(0, parent.Start), $"{open}{Eol}{body}{parentIndent}</{parent.Name}>", Text.AsSpan(parent.End));
        }

        if (after is not null && LineSpan(after) is var (_, afterEnd) && afterEnd > after.End && Text[afterEnd - 1] == '\n')
            return string.Concat(Text.AsSpan(0, afterEnd), body, Text.AsSpan(afterEnd));

        // Before the close tag, keeping its indentation on its own line.
        int closeLine = parent.CloseStart;
        while (closeLine > parent.OpenEnd && Text[closeLine - 1] is ' ' or '\t') closeLine--;
        bool closeOnOwnLine = closeLine > parent.OpenEnd && Text[closeLine - 1] == '\n';
        return closeOnOwnLine
            ? string.Concat(Text.AsSpan(0, closeLine), body, Text.AsSpan(closeLine))
            : string.Concat(Text.AsSpan(0, parent.CloseStart), Eol + body + parentIndent, Text.AsSpan(parent.CloseStart));
    }

    private string IndentUnit
    {
        get
        {
            foreach (var child in Root.Children)
            {
                if (IsFirstOnLine(child.Start) && IndentOf(child.Start) is { Length: > 0 } unit) return unit;
            }
            return "  ";
        }
    }

    private bool IsFirstOnLine(int index)
    {
        while (index > 0 && Text[index - 1] is ' ' or '\t') index--;
        return index == 0 || Text[index - 1] == '\n';
    }

    private string IndentOf(int index)
    {
        int lineStart = index == 0 ? 0 : Text.LastIndexOf('\n', index - 1) + 1;
        int end = lineStart;
        while (end < index && Text[end] is ' ' or '\t') end++;
        return Text[lineStart..end];
    }

    private static bool At(string text, int index, string value) => string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

    private static int After(string text, int from, string terminator)
    {
        int k = text.IndexOf(terminator, from, StringComparison.Ordinal);
        return k < 0 ? throw new FormatException($"Missing '{terminator}'.") : k + terminator.Length;
    }
}

/// <summary>Reads and writes project-system files without changing their UTF-8 byte order mark.</summary>
internal static class TextFile
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <exception cref="InvalidDataException">The file is not UTF-8, so rewriting it would corrupt it.</exception>
    public static (string Text, bool Bom) Read(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        bool bom = bytes is [0xEF, 0xBB, 0xBF, ..];
        try
        {
            return (Strict.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)), bom);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} is not UTF-8 encoded; convert it before editing it here.");
        }
    }

    /// <summary>Applies <paramref name="edit"/> and writes the file only when the text changed.</summary>
    public static bool Edit(string path, Func<string, string> edit)
    {
        var (text, bom) = Read(path);
        string next = edit(text);
        if (string.Equals(next, text, StringComparison.Ordinal)) return false;
        Write(path, next, bom);
        return true;
    }

    public static void Write(string path, string text, bool bom = false) =>
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: bom));
}
