using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaRust;

/// <summary>
/// JavaScript semantics the TS sources relied on (truthiness, <c>typeof</c> checks, <c>JSON.stringify</c>) implemented
/// over <see cref="JsonElement"/> / <see cref="JsonNode"/> without reflection.
/// </summary>
public static class Js
{
    /// <summary><c>typeof args[index] === 'string' ? args[index] : undefined</c>.</summary>
    public static string? StringArg(IReadOnlyList<JsonElement> args, int index) =>
        index < args.Count && args[index].ValueKind == JsonValueKind.String ? args[index].GetString() : null;

    /// <summary><c>typeof args[index] === 'number' ? args[index] : undefined</c> (truncated to a line index).</summary>
    public static int? NumberArg(IReadOnlyList<JsonElement> args, int index) =>
        index < args.Count && args[index].ValueKind == JsonValueKind.Number && args[index].TryGetDouble(out double d) && !double.IsNaN(d)
            ? (int)Math.Clamp(Math.Truncate(d), int.MinValue, int.MaxValue)
            : null;

    /// <summary><c>args[index] === true</c>.</summary>
    public static bool IsTrue(IReadOnlyList<JsonElement> args, int index) =>
        index < args.Count && args[index].ValueKind == JsonValueKind.True;

    /// <summary><c>args[index] === undefined</c> (a JSON <c>null</c> is not undefined).</summary>
    public static bool IsUndefined(IReadOnlyList<JsonElement> args, int index) =>
        index >= args.Count || args[index].ValueKind == JsonValueKind.Undefined;

    /// <summary>JS truthiness of a JSON value.</summary>
    public static bool Truthy(JsonElement? value) => value switch
    {
        null => false,
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.String } s => s.GetString()!.Length > 0,
        { ValueKind: JsonValueKind.Number } n => n.TryGetDouble(out double d) && d != 0 && !double.IsNaN(d),
        { ValueKind: JsonValueKind.Object or JsonValueKind.Array } => true,
        _ => false,
    };

    /// <summary>JS truthiness of a JSON node (<see langword="null"/> is <c>null</c>/<c>undefined</c>).</summary>
    public static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonObject or JsonArray => true,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            JsonValueKind.Number => !v.TryGetValue(out double d) || (d != 0 && !double.IsNaN(d)),
            _ => false,
        },
        _ => false,
    };

    /// <summary>Converts a state value (<see cref="JsonNode"/>) to a detached <see cref="JsonElement"/>.</summary>
    public static JsonElement ToElement(JsonNode? node)
    {
        using var doc = JsonDocument.Parse(node?.ToJsonString() ?? "null");
        return doc.RootElement.Clone();
    }

    /// <summary>Strings of a JSON array that are non-blank (<c>.filter(a =&gt; typeof a === 'string' &amp;&amp; a.trim().length &gt; 0)</c>).</summary>
    public static List<string> NonBlankStrings(JsonElement array)
    {
        var list = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s && s.Trim().Length > 0)
                list.Add(s);
        }
        return list;
    }

    public static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string v in values)
            array.Add((JsonNode?)JsonValue.Create(v));
        return array;
    }

    /// <summary><c>{ ...source }</c> appended to <paramref name="target"/> (existing keys are overwritten in place).</summary>
    public static JsonObject Spread(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
            target[key] = value?.DeepClone();
        return target;
    }

    /// <summary><c>JSON.stringify(node, null, 2)</c>: two-space indent, LF newlines, no HTML/non-ASCII escaping.</summary>
    public static string Stringify(JsonNode? node)
    {
        if (node is null) return "null";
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

    /// <summary>JSON value of a <c>string | null</c>.</summary>
    public static JsonNode? Str(string? value) => value is null ? null : JsonValue.Create(value);

    /// <summary>JSON value of a <c>number | null</c>.</summary>
    public static JsonNode? Num(int? value) => value is null ? null : JsonValue.Create(value.Value);
}
