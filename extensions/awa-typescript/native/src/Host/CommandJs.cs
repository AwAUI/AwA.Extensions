using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaTypeScript;

/// <summary>JavaScript semantics for command arguments and results (<c>typeof arg</c>, <c>'pkg' in arg</c>, result objects).</summary>
public static class CommandJs
{
    /// <summary>Argument <paramref name="index"/> unless missing / <c>undefined</c> / <c>null</c>.</summary>
    public static JsonElement? Arg(IReadOnlyList<JsonElement> args, int index) =>
        index < args.Count && args[index].ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ? args[index] : null;

    /// <summary><c>typeof arg === 'string' ? arg : undefined</c>.</summary>
    public static string? StringArg(IReadOnlyList<JsonElement> args, int index) =>
        Arg(args, index) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    /// <summary><c>typeof arg === 'number' ? arg : undefined</c> (truncated to a line index).</summary>
    public static int? NumberArg(IReadOnlyList<JsonElement> args, int index) =>
        Arg(args, index) is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out double d) && double.IsFinite(d)
            ? (int)Math.Clamp(Math.Truncate(d), int.MinValue, int.MaxValue)
            : null;

    /// <summary><c>arg &amp;&amp; typeof arg === 'object'</c>.</summary>
    public static JsonElement? ObjectArg(IReadOnlyList<JsonElement> args, int index) =>
        Arg(args, index) is { ValueKind: JsonValueKind.Object or JsonValueKind.Array } o ? o : null;

    /// <summary><c>'name' in obj</c>.</summary>
    public static bool Has(JsonElement? obj, string name) =>
        obj is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out _);

    /// <summary>The package of a tree-node argument (<c>arg.pkg</c>), when it is an object with a directory.</summary>
    public static ParsedPackageJson? PackageArg(JsonElement? obj) =>
        obj is { ValueKind: JsonValueKind.Object } o && JsJson.Get(o, "pkg") is { ValueKind: JsonValueKind.Object } pkg
            ? ParsedPackageJson.FromJson(pkg)
            : null;

    public static JsonObject Cancelled() => new() { ["ok"] = false, ["cancelled"] = true };

    /// <summary><c>{ ok, command, exitCode, stdout, stderr, cwd }</c> (TS <c>CommandRunOutcome</c>).</summary>
    public static JsonObject Outcome(ProcessResult result, string executable, IReadOnlyList<string> args, string cwd) => new()
    {
        ["ok"] = result.Ok,
        ["command"] = string.Join(' ', [executable, .. args]),
        ["exitCode"] = result.ExitCode,
        ["stdout"] = result.Stdout,
        ["stderr"] = result.Stderr,
        ["cwd"] = cwd,
    };
}
