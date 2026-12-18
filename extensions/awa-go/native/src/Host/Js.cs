using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaGo;

/// <summary>JavaScript / Node semantics the port relies on: truthiness, argument typing, JSON.stringify and paths.</summary>
public static class Js
{
    public static string Bool(bool value) => value ? "true" : "false";

    /// <summary>JS truthiness of a JSON value (<c>Boolean(x)</c>).</summary>
    public static bool Truthy(JsonElement? value) => value switch
    {
        null => false,
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.String } s => s.GetString()!.Length > 0,
        { ValueKind: JsonValueKind.Number } n => n.TryGetDouble(out var d) && d != 0 && !double.IsNaN(d),
        { ValueKind: JsonValueKind.Object or JsonValueKind.Array } => true,
        _ => false,
    };

    /// <summary>JS truthiness of a <see cref="JsonNode"/> value.</summary>
    public static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonObject or JsonArray => true,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            JsonValueKind.Number => double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d) && d != 0,
            _ => false,
        },
        _ => false,
    };

    /// <summary><c>typeof args[i] === 'string' ? args[i] : undefined</c>.</summary>
    public static string? StringArg(IReadOnlyList<JsonElement> args, int index) =>
        index < args.Count && args[index].ValueKind == JsonValueKind.String ? args[index].GetString() : null;

    /// <summary><c>typeof args[i] === 'number' ? args[i] : undefined</c> (truncated to an int line number).</summary>
    public static int? NumberArg(IReadOnlyList<JsonElement> args, int index) =>
        index < args.Count && args[index].ValueKind == JsonValueKind.Number && args[index].TryGetDouble(out var d) && double.IsFinite(d)
            ? (int)Math.Clamp(Math.Truncate(d), int.MinValue, int.MaxValue)
            : null;

    /// <summary><c>x &amp;&amp; typeof x === 'object'</c> (objects only; arrays carry no named options).</summary>
    public static JsonElement? ObjectArg(IReadOnlyList<JsonElement> args, int index) =>
        index < args.Count && args[index].ValueKind == JsonValueKind.Object ? args[index] : null;

    public static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string v in values)
            array.Add((JsonNode?)JsonValue.Create(v));
        return array;
    }

    /// <summary><c>JSON.stringify(node, null, 2)</c>: two-space indent, LF newlines, no HTML/non-ASCII escaping.</summary>
    public static string Stringify(JsonNode node)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = true,
            IndentSize = 2,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            node.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Approximation of ICU <c>String.prototype.localeCompare</c> for paths: case-insensitive first, lower case first on ties.</summary>
    public static int LocaleCompare(string a, string b)
    {
        int c = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        if (c != 0) return c;
        return -string.CompareOrdinal(a, b);
    }

    // ------------------------------------------------------------------ node:path

    /// <summary><c>path.resolve(p)</c>: absolute, normalized, without a trailing separator (except the root).</summary>
    public static string Resolve(string path) => TrimTrailingSeparators(Path.GetFullPath(path));

    /// <summary><c>path.resolve(baseDir, p)</c>.</summary>
    public static string Resolve(string baseDir, string path) => TrimTrailingSeparators(Path.GetFullPath(path, Path.GetFullPath(baseDir)));

    /// <summary><c>path.dirname(p)</c>.</summary>
    public static string Dirname(string path)
    {
        string trimmed = TrimTrailingSeparators(path);
        string? dir = Path.GetDirectoryName(trimmed);
        if (dir is null) return trimmed; // root
        return dir.Length == 0 ? "." : dir;
    }

    /// <summary><c>path.relative(from, to)</c> (empty string when equal).</summary>
    public static string Relative(string from, string to)
    {
        string rel = Path.GetRelativePath(Resolve(from), Resolve(to));
        return rel == "." ? "" : rel;
    }

    private static string TrimTrailingSeparators(string path)
    {
        string root = Path.GetPathRoot(path) ?? "";
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length < root.Length ? root : trimmed;
    }
}
