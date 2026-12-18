using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaUiStudio.Agent;
using AwaUiStudio.Tools;

namespace AwaUiStudio;

/// <summary>Services shared by every feature: settings, tools, sessions, logging and file output.</summary>
public sealed class StudioHost : IDisposable
{
    private readonly OutputChannel output;

    public StudioHost(ExtensionContext context, SessionDiscovery? discovery = null, IAgentTransport? transport = null, ToolEnvironment? environment = null)
    {
        Context = context;
        output = context.Window.CreateOutputChannel("AwAUI Studio");
        Discovery = discovery ?? new SessionDiscovery(AgentWindow.DefaultDirectory);
        Agent = new AgentClient(transport ?? NamedPipeAgentTransport.Instance);
        Environment = environment ?? ToolEnvironment.Default;
        StorageDirectory = Path.Combine(
            context.GlobalStoragePath ?? Path.Combine(Path.GetTempPath(), "awaui-studio"),
            "awaui-studio");
    }

    public ExtensionContext Context { get; }
    public ExtensionWindow Window => Context.Window;
    public ExtensionWorkspace Workspace => Context.Workspace;
    public SessionDiscovery Discovery { get; }
    public AgentClient Agent { get; }
    public ToolEnvironment Environment { get; }
    /// <summary>Generated reports, snapshots and screenshots.</summary>
    public string StorageDirectory { get; }

    public IReadOnlyList<string> WorkspaceRoots =>
        [.. Workspace.Folders.Where(static f => f.Uri.IsFile).Select(static f => f.Uri.LocalPath)];

    public string? Setting(string key)
    {
        var value = Workspace.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public bool Flag(string key, bool fallback) => Workspace.GetBoolean(key, fallback);

    public int Number(string key, int fallback, int min, int max)
    {
        double value = Workspace.GetNumber(key, fallback);
        return double.IsFinite(value) ? (int)Math.Clamp(value, min, max) : fallback;
    }

    public TimeSpan VerifyTimeout => TimeSpan.FromMilliseconds(Number("awaui.verify.timeoutMs", 10000, 1000, 120000));

    public string? FindDotnet() => ToolResolver.FindDotnet(Setting("awaui.dotnetPath"), Environment);

    public ToolCommand? FindCli() =>
        ToolResolver.FindCli(Setting("awaui.cliPath"), WorkspaceRoots.FirstOrDefault(), FindDotnet(), Environment);

    /// <summary>Workspace sessions after optionally removing stale markers (<c>awaui.sessions.autoClean</c>).</summary>
    public IReadOnlyList<AgentSession> ScanSessions()
    {
        var sessions = Discovery.Scan(WorkspaceRoots);
        if (Flag("awaui.sessions.autoClean", true) && sessions.Any(static s => !s.Alive))
        {
            int removed = Discovery.CleanStale(sessions);
            if (removed > 0)
                Log($"Removed {removed} stale session marker(s).");
            sessions = [.. sessions.Where(static s => s.Alive)];
        }
        return sessions;
    }

    public IReadOnlyList<AgentSession> LiveSessions() => [.. ScanSessions().Where(static s => s.Alive && s.InWorkspace)];

    /// <summary>
    /// The session a command argument names (a session id, a tree handle <c>id:&lt;id&gt;</c>, or an object with
    /// <c>id</c>), the only live session, or the user's pick.
    /// </summary>
    public async Task<AgentSession?> ResolveSessionAsync(string? requested, CancellationToken cancellation)
    {
        var live = LiveSessions();
        if (requested is not null)
            return live.FirstOrDefault(s => s.Window.Id == requested);
        if (live.Count == 1)
            return live[0];
        if (live.Count == 0)
        {
            await NotifyNoSessionAsync();
            return null;
        }
        var items = live.Select(static s => new QuickPickItem(s.Window.ProjectName)
        {
            Description = $"pid {s.Window.Pid}",
            Detail = s.Window.Project,
        }).ToArray();
        var picked = await Window.ShowQuickPickAsync(items, new QuickPickOptions
        {
            Title = "AwAUI",
            PlaceHolder = Text.L("Select a running window", "选择一个运行中的窗口"),
        }, cancellation);
        return picked is null ? null : live.FirstOrDefault(s => s.Window.Project == picked.Detail && $"pid {s.Window.Pid}" == picked.Description);
    }

    /// <summary>The session id named by the first command argument, if any.</summary>
    public static string? SessionIdFrom(CommandArgs args) => args.Count > 0 ? ReadSessionId(args[0]) : null;

    internal static string? ReadSessionId(JsonElement arg)
    {
        string? raw = arg.ValueKind switch
        {
            JsonValueKind.String => arg.GetString(),
            JsonValueKind.Object when arg.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String => id.GetString(),
            JsonValueKind.Object when arg.TryGetProperty("handle", out var h) && h.ValueKind == JsonValueKind.String => h.GetString(),
            _ => null,
        };
        if (raw is null)
            return null;
        if (raw.StartsWith("id:", StringComparison.Ordinal))
            raw = raw[3..];
        if (raw.StartsWith("session:", StringComparison.Ordinal))
            raw = raw["session:".Length..];
        return Guid.TryParseExact(raw, "N", out _) ? raw : null;
    }

    public async Task NotifyNoSessionAsync()
    {
        string run = Text.L("Run with Hot Reload", "热重载运行");
        var answer = await Window.ShowInformationMessageAsync(
            Text.L("No running AwAUI window in this workspace. Start one with awaui dev --agent.",
                "当前工作区没有运行中的 AwAUI 窗口。请用 awaui dev --agent 启动。"),
            run);
        if (answer == run && RunRequested is { } start)
            await start();
    }

    /// <summary>Starts <c>awaui.run</c> (set by the extension once the run feature exists).</summary>
    public Func<Task>? RunRequested { get; set; }

    public void Log(string message)
    {
        try
        {
            output.AppendLine($"[{DateTime.Now:HH:mm:ss}] {message}");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    /// <summary>Writes <paramref name="content"/> under <see cref="StorageDirectory"/> and opens it in an editor.</summary>
    public async Task OpenGeneratedAsync(string fileName, string content, CancellationToken cancellation)
    {
        Directory.CreateDirectory(StorageDirectory);
        var path = Path.Combine(StorageDirectory, fileName);
        await File.WriteAllTextAsync(path, content, cancellation);
        await OpenFileAsync(path, cancellation);
    }

    public async Task OpenFileAsync(string path, CancellationToken cancellation)
    {
        try
        {
            var document = await Workspace.OpenTextDocumentAsync(path, cancellation);
            await Window.ShowTextDocumentAsync(document, cancellation: cancellation);
        }
        catch (ExtensionProtocolException ex)
        {
            Log($"Could not open {path}: {ex.Message}");
            await Window.ShowInformationMessageAsync(path);
        }
    }

    /// <summary>Opens any file (images included) with AwA.Code's default editor.</summary>
    public async Task RevealFileAsync(string path)
    {
        try
        {
            await Context.Commands.ExecuteAsync("vscode.open", [JsonValue.Create(new Uri(path).AbsoluteUri)]);
        }
        catch (ExtensionProtocolException ex)
        {
            Log($"vscode.open failed for {path}: {ex.Message}");
            await Window.ShowInformationMessageAsync(path);
        }
    }

    public void Dispose() => output.Dispose();
}
