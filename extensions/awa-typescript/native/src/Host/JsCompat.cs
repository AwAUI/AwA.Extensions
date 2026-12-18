using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaTypeScript;

/// <summary>
/// <c>String.prototype.localeCompare</c> (ICU root collation) for the identifiers, module specifiers, script names and
/// paths the TS sorted with it: whitespace &lt; punctuation/symbols &lt; digits &lt; letters, accents at the secondary and
/// case (lower first) at the tertiary level. Pure and culture independent (the host runs with invariant globalization).
/// </summary>
public static class JsCollator
{
    // CLDR root order of the ASCII whitespace, punctuation and symbols (all sort before digits and letters).
    private const string AsciiSymbolOrder = "\t\n\u000B\f\r _-,;:!?.'\"()[]{}@*/\\&#%`^+<=>|~$";
    private const int DigitBase = 100;
    private const int LetterBase = 200;
    private const int OtherBase = 0x10000;

    public static readonly Comparer<string> Comparer = Comparer<string>.Create(Compare);

    public static int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        a ??= "undefined";
        b ??= "undefined";
        var ka = Keys(a);
        var kb = Keys(b);
        int c = CompareLevel(ka, kb, static k => k.Primary);
        if (c != 0) return c;
        c = CompareLevel(ka, kb, static k => k.Secondary);
        if (c != 0) return c;
        return CompareLevel(ka, kb, static k => k.Tertiary);
    }

    /// <summary>Stable sort (<c>Array.prototype.sort</c> is stable; <see cref="List{T}.Sort()"/> is not).</summary>
    public static List<T> StableSorted<T>(IEnumerable<T> items, Comparison<T> comparison) =>
        [.. items.OrderBy(static x => x, Comparer<T>.Create(comparison))];

    private readonly record struct CollationKey(int Primary, int Secondary, int Tertiary);

    private static int CompareLevel(List<CollationKey> a, List<CollationKey> b, Func<CollationKey, int> level)
    {
        int n = Math.Min(a.Count, b.Count);
        for (int i = 0; i < n; i++)
        {
            int c = level(a[i]).CompareTo(level(b[i]));
            if (c != 0) return c < 0 ? -1 : 1;
        }
        return a.Count.CompareTo(b.Count) switch { < 0 => -1, > 0 => 1, _ => 0 };
    }

    private static List<CollationKey> Keys(string s)
    {
        var keys = new List<CollationKey>(s.Length);
        foreach (char ch in s)
        {
            int sym = AsciiSymbolOrder.IndexOf(ch);
            if (sym >= 0)
            {
                keys.Add(new CollationKey(1 + sym, 0, 0));
            }
            else if (ch is >= '0' and <= '9')
            {
                keys.Add(new CollationKey(DigitBase + (ch - '0'), 0, 0));
            }
            else if (ch is >= 'a' and <= 'z')
            {
                keys.Add(new CollationKey(LetterBase + (ch - 'a'), 0, 0));
            }
            else if (ch is >= 'A' and <= 'Z')
            {
                keys.Add(new CollationKey(LetterBase + (ch - 'A'), 0, 1));
            }
            else if (ch < 0x80)
            {
                // Remaining ASCII control characters are ignorable in ICU.
            }
            else if (DecomposeLatin1(ch) is { } decomposed)
            {
                bool upper = char.IsUpper(ch);
                for (int i = 0; i < decomposed.Base.Length; i++)
                {
                    char b = decomposed.Base[i];
                    keys.Add(new CollationKey(LetterBase + (b - 'a'), i == 0 ? decomposed.Accent : 0, upper ? 1 : 0));
                }
            }
            else
            {
                char lower = char.ToLowerInvariant(ch);
                keys.Add(new CollationKey(OtherBase + lower, 0, lower != ch ? 1 : 0));
            }
        }
        return keys;
    }

    private static (string Base, int Accent)? DecomposeLatin1(char ch)
    {
        const string groups = "àáâãäå|ç|èéêë|ìíîï|ñ|òóôõöø|ùúûü|ýÿ";
        const string bases = "aceinouy";
        char lower = char.ToLowerInvariant(ch);
        if (lower == 'ß') return ("ss", 0);
        if (lower == 'æ') return ("ae", 0);
        int groupIndex = 0;
        int accent = 0;
        foreach (char g in groups)
        {
            if (g == '|')
            {
                groupIndex++;
                accent = 0;
                continue;
            }
            accent++;
            if (g == lower)
                return (bases[groupIndex].ToString(), accent);
        }
        return null;
    }
}

/// <summary>JSON helpers with <c>JSON.parse</c> / plain-object semantics.</summary>
public static class JsJson
{
    /// <summary>
    /// The own enumerable properties of a parsed object in JavaScript order: array-index keys ascending first, then
    /// string keys in insertion order; a duplicate key keeps its first position and takes the last value.
    /// </summary>
    public static List<KeyValuePair<string, JsonElement>> Entries(JsonElement obj)
    {
        var order = new List<string>();
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in obj.EnumerateObject())
            {
                if (!values.ContainsKey(p.Name)) order.Add(p.Name);
                values[p.Name] = p.Value;
            }
        }
        var indexKeys = order.Where(IsArrayIndex).OrderBy(static k => uint.Parse(k, CultureInfo.InvariantCulture));
        var stringKeys = order.Where(static k => !IsArrayIndex(k));
        return [.. indexKeys.Concat(stringKeys).Select(k => new KeyValuePair<string, JsonElement>(k, values[k]))];
    }

    private static bool IsArrayIndex(string key) =>
        key.Length > 0 && key.Length <= 10 && (key == "0" || key[0] != '0') && key.All(char.IsAsciiDigit) &&
        ulong.Parse(key, CultureInfo.InvariantCulture) < uint.MaxValue;

    /// <summary><c>obj[name]</c> (last duplicate wins) or null when missing / not an object.</summary>
    public static JsonElement? Get(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        JsonElement? found = null;
        foreach (var p in obj.EnumerateObject())
        {
            if (p.NameEquals(name)) found = p.Value;
        }
        return found;
    }

    public static string? GetString(JsonElement obj, string name) =>
        Get(obj, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    /// <summary>JavaScript truthiness of a parsed JSON value (missing = <c>undefined</c> = falsy).</summary>
    public static bool Truthy(JsonElement? value) => value switch
    {
        null => false,
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.String } s => s.GetString()!.Length > 0,
        { ValueKind: JsonValueKind.Number } n => n.TryGetDouble(out var d) && d != 0 && !double.IsNaN(d),
        { ValueKind: JsonValueKind.Object or JsonValueKind.Array } => true,
        _ => false,
    };

    /// <summary>Deep copy of a parsed value with JavaScript object semantics (key order, last duplicate wins).</summary>
    public static JsonNode? ToNode(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var obj = new JsonObject();
                foreach (var (key, value) in Entries(element))
                    obj[key] = ToNode(value);
                return obj;
            case JsonValueKind.Array:
                var arr = new JsonArray();
                foreach (var item in element.EnumerateArray())
                    arr.Add(ToNode(item));
                return arr;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            default:
                return JsonValue.Create(element.Clone());
        }
    }

    public static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string v in values)
            array.Add((JsonNode?)JsonValue.Create(v));
        return array;
    }

    public static JsonObject StringRecord(IEnumerable<KeyValuePair<string, string>> values)
    {
        var obj = new JsonObject();
        foreach (var (k, v) in values)
            obj[k] = v;
        return obj;
    }

    /// <summary><c>JSON.stringify(node, null, 2)</c>: two-space indent, LF newlines, no HTML/non-ASCII escaping.</summary>
    public static string Stringify(JsonNode node)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = true,
            IndentSize = 2,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            node.WriteTo(w);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Parses <c>JSON.parse</c>-strict JSON (no comments, no trailing commas).</summary>
    public static JsonDocument Parse(string raw) => JsonDocument.Parse(raw, new JsonDocumentOptions
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 512,
    });
}

/// <summary>Node <c>path</c> / <c>fs</c> helpers used by the TS modules.</summary>
public static class NodePath
{
    /// <summary><c>fs.existsSync</c>: true for files and directories.</summary>
    public static bool Exists(string path)
    {
        try
        {
            return File.Exists(path) || Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary><c>path.resolve(p)</c> for an absolute or cwd-relative path.</summary>
    public static string Resolve(string path) => TrimTrailingSeparator(Path.GetFullPath(path));

    /// <summary><c>path.relative(from, to)</c> with forward slashes: empty when both are the same directory.</summary>
    public static string Relative(string from, string to)
    {
        string rel = Path.GetRelativePath(from, to).Replace('\\', '/');
        return rel == "." ? "" : rel;
    }

    public static string Basename(string path) => Path.GetFileName(TrimTrailingSeparator(path));

    public static string Dirname(string path) => Path.GetDirectoryName(path) ?? path;

    private static string TrimTrailingSeparator(string path)
    {
        string root = Path.GetPathRoot(path) ?? "";
        return path.Length > root.Length ? path.TrimEnd('/', '\\') : path;
    }

    /// <summary>
    /// Resolves a user-supplied path setting: absolute paths as is; relative ones against the first workspace root
    /// (never against the host process directory). Null when it cannot be anchored.
    /// </summary>
    public static string? ResolveUserPath(string value, IReadOnlyList<string>? workspaceRoots)
    {
        string trimmed = value.Trim();
        if (trimmed.Length == 0) return null;
        try
        {
            if (Path.IsPathFullyQualified(trimmed))
                return Resolve(trimmed);
            if (workspaceRoots is { Count: > 0 })
                return Resolve(Path.Join(workspaceRoots[0], trimmed));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }
        return null;
    }
}
