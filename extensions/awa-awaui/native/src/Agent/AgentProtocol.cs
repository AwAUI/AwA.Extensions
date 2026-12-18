using System.Buffers;
using System.Text.Json;

namespace AwaUiStudio.Agent;

/// <summary>
/// A window started with <c>awaui dev --agent</c>: marker <c>&lt;id&gt;.json</c> in the debug directory, log
/// <c>&lt;run&gt;.log</c> and named pipe <c>awaui-&lt;id&gt;</c> (AwAUI <c>src/AwAUI.UI/DevTools/AgentProtocol.cs</c>).
/// </summary>
public sealed record AgentWindow(string Id, string Run, int Pid, string Project)
{
    /// <summary><c>LocalApplicationData/AwAUI/debug-v1</c>, resolved exactly like the AwAUI runtime and CLI do.</summary>
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AwAUI", "debug-v1");

    public string PipeName => "awaui-" + Id;

    public string ProjectName => Path.GetFileNameWithoutExtension(Project);

    public string ProjectDirectory => Path.GetDirectoryName(Project) ?? Project;

    /// <summary>Parses a marker file; <see langword="null"/> when it is not a well-formed window marker.</summary>
    public static AgentWindow? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            string? id = ReadString(root, "id");
            string? run = ReadString(root, "run");
            string? project = ReadString(root, "project");
            if (id is null || run is null || project is null ||
                !root.TryGetProperty("pid", out var pidElement) || !pidElement.TryGetInt32(out int pid) || pid <= 0)
            {
                return null;
            }
            if (!Guid.TryParseExact(id, "N", out _) || !Guid.TryParseExact(run, "N", out _) || !Path.IsPathFullyQualified(project))
                return null;
            return new AgentWindow(id, run, pid, project);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>One request per pipe connection. <see cref="Since"/> is the revision a <c>verify</c> must exceed.</summary>
public sealed record AgentRequest(string Command, string? Target = null, int Since = -1, bool Screenshot = false)
{
    /// <summary>The server rejects requests above 8 KiB.</summary>
    public const int MaxBytes = 8192;

    /// <summary>camelCase JSON matching the server's source-generated <c>AgentRequest</c>.</summary>
    public byte[] ToUtf8()
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("command", Command);
            if (Target is not null)
                writer.WriteString("target", Target);
            writer.WriteNumber("since", Since);
            writer.WriteBoolean("screenshot", Screenshot);
            writer.WriteNumber("baselineId", 0);
            writer.WriteNumber("currentId", 0);
            writer.WriteNumber("deltaY", 0);
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }
}

public sealed record AgentNode(
    string Ref,
    string? Parent,
    string? Tag,
    string? Id,
    string? Classes,
    string? Text,
    string? Component,
    string? Source,
    float? Width,
    float? Height,
    int Depth)
{
    /// <summary><c>Button#save.primary "Save" 120x32</c>, like <c>awaui debug snapshot</c>.</summary>
    public string Describe()
    {
        var label = Tag ?? "text";
        if (Id is not null)
            label += "#" + Id;
        if (Classes is not null)
            label += "." + Classes.Replace(' ', '.');
        if (Text is not null)
            label += " " + JsonSerializer.Serialize(Text, AgentJsonContext.Default.String);
        if (Width is { } w && Height is { } h)
            label += FormattableString.Invariant($" {w:0.#}x{h:0.#}");
        if (Component is not null)
            label += " " + Component;
        return label;
    }
}

public sealed record AgentFrameMetrics(long FrameId, bool Rendered, double TotalMs, double BuildMs, double StyleMs, double LayoutMs, double PaintMs, double RasterMs);

public sealed record AgentMemoryMetrics(long ManagedBytes, long? WorkingSetBytes, int? ElementCount, int? ComponentCount);

public sealed record AgentMetrics(AgentFrameMetrics LastFrame, long DroppedFrames, AgentMemoryMetrics? Memory);

/// <summary>The server's reply (bare JSON, read to the end of the pipe).</summary>
public sealed class AgentReply
{
    public string? Error { get; init; }
    public string? ErrorCode { get; init; }
    public int Revision { get; init; }
    public long Frame { get; init; }
    public bool Pending { get; init; }
    public IReadOnlyList<AgentNode> Nodes { get; init; } = [];
    public bool Truncated { get; init; }
    public IReadOnlyDictionary<string, string> Styles { get; init; } = new Dictionary<string, string>();
    public bool? InputEnabled { get; init; }
    public AgentMetrics? Metrics { get; init; }
    public byte[]? Png { get; init; }

    public static AgentReply Parse(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = 64 });
        using var document = JsonDocument.ParseValue(ref reader);
        return Parse(document.RootElement);
    }

    public static AgentReply Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("Debug reply is not a JSON object.");

        var nodes = new List<AgentNode>();
        if (root.TryGetProperty("nodes", out var nodesElement) && nodesElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var n in nodesElement.EnumerateArray())
            {
                if (n.ValueKind != JsonValueKind.Object || AgentWindow.ReadString(n, "ref") is not { } reference)
                    continue;
                nodes.Add(new AgentNode(
                    reference,
                    AgentWindow.ReadString(n, "parent"),
                    AgentWindow.ReadString(n, "tag"),
                    AgentWindow.ReadString(n, "id"),
                    AgentWindow.ReadString(n, "classes"),
                    AgentWindow.ReadString(n, "text"),
                    AgentWindow.ReadString(n, "component"),
                    AgentWindow.ReadString(n, "source"),
                    ReadSingle(n, "width"),
                    ReadSingle(n, "height"),
                    n.TryGetProperty("depth", out var d) && d.TryGetInt32(out int depth) ? depth : 0));
            }
        }

        var styles = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("styles", out var stylesElement) && stylesElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var style in stylesElement.EnumerateObject())
            {
                if (style.Value.ValueKind == JsonValueKind.String)
                    styles[style.Name] = style.Value.GetString()!;
            }
        }

        byte[]? png = null;
        if (root.TryGetProperty("png", out var pngElement) && pngElement.ValueKind == JsonValueKind.String && pngElement.TryGetBytesFromBase64(out var bytes))
            png = bytes;

        return new AgentReply
        {
            Error = AgentWindow.ReadString(root, "error"),
            ErrorCode = AgentWindow.ReadString(root, "errorCode"),
            Revision = root.TryGetProperty("revision", out var r) && r.TryGetInt32(out int revision) ? revision : 0,
            Frame = root.TryGetProperty("frame", out var f) && f.TryGetInt64(out long frame) ? frame : 0,
            Pending = root.TryGetProperty("pending", out var p) && p.ValueKind == JsonValueKind.True,
            Nodes = nodes,
            Truncated = root.TryGetProperty("truncated", out var t) && t.ValueKind == JsonValueKind.True,
            Styles = styles,
            InputEnabled = root.TryGetProperty("inputEnabled", out var ie) && ie.ValueKind is JsonValueKind.True or JsonValueKind.False ? ie.GetBoolean() : null,
            Metrics = ParseMetrics(root),
            Png = png,
        };
    }

    private static AgentMetrics? ParseMetrics(JsonElement root)
    {
        if (!root.TryGetProperty("metrics", out var m) || m.ValueKind != JsonValueKind.Object ||
            !m.TryGetProperty("lastFrame", out var lf) || lf.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var frame = new AgentFrameMetrics(
            ReadInt64(lf, "frameId") ?? 0,
            lf.TryGetProperty("rendered", out var rendered) && rendered.ValueKind == JsonValueKind.True,
            ReadDouble(lf, "totalMs"), ReadDouble(lf, "buildMs"), ReadDouble(lf, "styleMs"),
            ReadDouble(lf, "layoutMs"), ReadDouble(lf, "paintMs"), ReadDouble(lf, "rasterMs"));
        AgentMemoryMetrics? memory = null;
        if (m.TryGetProperty("memory", out var mem) && mem.ValueKind == JsonValueKind.Object)
        {
            memory = new AgentMemoryMetrics(
                ReadInt64(mem, "managedBytes") ?? 0,
                ReadInt64(mem, "workingSetBytes"),
                mem.TryGetProperty("elementCount", out var ec) && ec.TryGetInt32(out int elements) ? elements : null,
                mem.TryGetProperty("componentCount", out var cc) && cc.TryGetInt32(out int components) ? components : null);
        }
        return new AgentMetrics(frame, ReadInt64(m, "droppedFrames") ?? 0, memory);
    }

    private static float? ReadSingle(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out float f) ? f : null;

    private static double ReadDouble(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? d : 0;

    private static long? ReadInt64(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : null;
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class AgentJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
