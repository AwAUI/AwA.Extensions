using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaPython;

/// <summary>JS semantics for command arguments: <c>typeof arg === 'string'</c>, object property reads and truthiness.</summary>
public static class CommandJs
{
    /// <summary>Argument <paramref name="index"/> (undefined/null → null).</summary>
    public static JsonElement? Arg(CommandArgs args, int index) =>
        index < args.Count && args[index].ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ? args[index] : null;

    /// <summary><c>typeof arg === 'string' ? arg : undefined</c>.</summary>
    public static string? StringArg(CommandArgs args, int index) =>
        Arg(args, index) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    /// <summary><c>typeof arg === 'string' &amp;&amp; arg.trim() ? arg.trim() : undefined</c>.</summary>
    public static string? TrimmedStringArg(CommandArgs args, int index) =>
        StringArg(args, index)?.Trim() is { Length: > 0 } s ? s : null;

    /// <summary><c>typeof arg === 'number' ? arg : undefined</c> (truncated to an int line index).</summary>
    public static int? NumberArg(CommandArgs args, int index) =>
        Arg(args, index) is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out var d) && !double.IsNaN(d) && !double.IsInfinity(d)
            ? (int)Math.Clamp(Math.Truncate(d), int.MinValue, int.MaxValue)
            : null;

    /// <summary><c>arg &amp;&amp; typeof arg === 'object'</c>.</summary>
    public static JsonElement? ObjectArg(CommandArgs args, int index) =>
        Arg(args, index) is { ValueKind: JsonValueKind.Object or JsonValueKind.Array } o ? o : null;

    public static JsonElement? Prop(JsonElement? obj, string name) =>
        obj is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind is not JsonValueKind.Undefined ? v : null;

    public static bool Has(JsonElement? obj, string name) =>
        obj is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out _);

    public static string? Str(JsonElement? obj, string name) =>
        Prop(obj, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static int? Int(JsonElement? obj, string name) =>
        Prop(obj, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var d) && !double.IsNaN(d) && !double.IsInfinity(d)
            ? (int)Math.Clamp(Math.Truncate(d), int.MinValue, int.MaxValue)
            : null;

    /// <summary>JS truthiness of <c>obj[name]</c>.</summary>
    public static bool Truthy(JsonElement? obj, string name) => Prop(obj, name) switch
    {
        null => false,
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.String } s => s.GetString()!.Length > 0,
        { ValueKind: JsonValueKind.Number } n => n.TryGetDouble(out var d) && d != 0 && !double.IsNaN(d),
        { ValueKind: JsonValueKind.Object or JsonValueKind.Array } => true,
        _ => false,
    };

    public static JsonObject Cancelled() => new() { ["ok"] = false, ["cancelled"] = true };

    /// <summary><c>{ ...target, ...source }</c> for JSON objects.</summary>
    public static JsonObject Spread(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
            target[key] = value?.DeepClone();
        return target;
    }
}
