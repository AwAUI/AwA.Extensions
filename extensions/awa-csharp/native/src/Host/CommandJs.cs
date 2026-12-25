using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>
/// JS semantics for command arguments and results shared by the command ports: <c>rawArgs</c> objects, truthiness,
/// <c>{ ok: false, cancelled: true }</c> and JSON building without reflection.
/// </summary>
public static class CommandJs
{
    /// <summary><c>rawArgs &amp;&amp; typeof rawArgs === 'object' ? rawArgs : undefined</c>.</summary>
    public static JsonElement? ObjectArg(CommandArgs args) =>
        args.Count > 0 && args[0].ValueKind == JsonValueKind.Object ? args[0] : null;

    /// <summary>The first argument whatever its kind (string path, object, number...).</summary>
    public static JsonElement? FirstArg(CommandArgs args) =>
        args.Count > 0 && args[0].ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ? args[0] : null;

    /// <summary>
    /// A path from the first argument: a plain path, a <c>file://</c> URI (what AwA.Code's explorer and editor title
    /// menus pass), or one of <paramref name="properties"/> of an object argument.
    /// </summary>
    public static string? PathArg(JsonElement? arg, params ReadOnlySpan<string> properties)
    {
        string? raw = arg is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;
        foreach (string property in properties)
        {
            if (string.IsNullOrEmpty(raw)) raw = Str(arg, property);
        }
        if (string.IsNullOrEmpty(raw)) return null;
        return raw.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(raw, UriKind.Absolute, out var uri) && uri.IsFile
            ? uri.LocalPath
            : raw;
    }

    public static bool IsProjectFile(string path) =>
        path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);

    public static JsonElement? Prop(JsonElement? obj, string name) =>
        obj is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Undefined ? v : null;

    public static string? Str(JsonElement? obj, string name) =>
        Prop(obj, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static int? Int(JsonElement? obj, string name) =>
        Prop(obj, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var d) && !double.IsNaN(d) ? (int)Math.Truncate(d) : null;

    public static bool? Bool(JsonElement? obj, string name) => Prop(obj, name) switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        _ => null,
    };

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

    public static IReadOnlyList<string> StringList(JsonElement? obj, string name)
    {
        var list = new List<string>();
        if (Prop(obj, name) is { ValueKind: JsonValueKind.Array } arr)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                    list.Add(item.GetString()!);
            }
        }
        return list;
    }

    public static JsonObject Cancelled() => new() { ["ok"] = false, ["cancelled"] = true };

    public static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string v in values)
            array.Add((JsonNode?)JsonValue.Create(v));
        return array;
    }

    public static JsonArray Array(IEnumerable<JsonNode?> values)
    {
        var array = new JsonArray();
        foreach (var v in values)
            array.Add(v);
        return array;
    }

    public static JsonObject ToJson(this SettingUpdateResult r) => new()
    {
        ["persistedViaConfig"] = r.PersistedViaConfig,
        ["persistedViaState"] = r.PersistedViaState,
    };

    /// <summary><c>{ ...result, ...opened }</c> with <c>{ opened, shown, uri? }</c>.</summary>
    public static JsonObject SpreadOpened(JsonObject result, OpenFileResult opened)
    {
        result["opened"] = opened.Opened;
        result["shown"] = opened.Shown;
        if (opened.Uri is not null)
            result["uri"] = opened.Uri;
        return result;
    }

    /// <summary>Index of the chosen quick pick item instance (items are records, so compare references).</summary>
    public static int IndexOfReference(IReadOnlyList<QuickPickItem> items, QuickPickItem? picked)
    {
        if (picked is null) return -1;
        for (int i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], picked)) return i;
        }
        return -1;
    }

    /// <summary>Workspace scan with the settings the TS passes everywhere.</summary>
    public static WorkspaceModelSnapshot ScanWorkspace(
        CSharpHost host,
        CSharpWorkspaceModel model,
        IReadOnlyList<string>? roots = null,
        CancellationToken cancellation = default)
    {
        var settings = host.GetSettings();
        return model.Scan(roots ?? host.GetWorkspaceRoots(), new WorkspaceScanOptions
        {
            WorkspaceState = host.WorkspaceStore,
            DefaultSolutionSetting = settings.DefaultSolution,
            DefaultConfiguration = settings.BuildConfiguration,
            DefaultTargetFramework = settings.TargetFramework,
        }, cancellation);
    }

    /// <summary><c>JSON.stringify(node, null, 2)</c>: two-space indent, LF newlines, no HTML/non-ASCII escaping.</summary>
    public static string Stringify(JsonNode node)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new System.Text.Json.Utf8JsonWriter(buffer, new System.Text.Json.JsonWriterOptions
        {
            Indented = true,
            IndentSize = 2,
            NewLine = "\n",
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            node.WriteTo(w);
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
