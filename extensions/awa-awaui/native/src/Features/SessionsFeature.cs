using System.Text;
using AwA.Code.Extensibility;
using AwaUiStudio.Agent;

namespace AwaUiStudio.Features;

/// <summary>
/// The "AwAUI Sessions" view: windows started with <c>awaui dev --agent</c> for this workspace, refreshed by polling
/// the marker directory, plus snapshot / screenshot / log / clean commands.
/// </summary>
public sealed class SessionsFeature : IDisposable
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly StudioHost host;
    private readonly SessionTree tree = new();
    private readonly TreeView<AgentSession> view;
    private readonly Timer? timer;
    private volatile bool disposed;
    private string signature = "";

    public SessionsFeature(StudioHost host, SynchronizationContext? extensionContext, bool poll = true)
    {
        this.host = host;
        view = host.Window.CreateTreeView("awaui.sessions", tree, new TreeViewOptions());
        Rescan();
        if (poll && extensionContext is not null)
        {
            timer = new Timer(_ =>
            {
                if (!disposed)
                    extensionContext.Post(static s => ((SessionsFeature)s!).Rescan(), this);
            }, null, PollInterval, PollInterval);
        }
    }

    public IReadOnlyList<AgentSession> Sessions { get; private set; } = [];

    public IReadOnlyList<AgentSession> Live => [.. Sessions.Where(static s => s.Alive)];

    /// <summary>Raised on the extension thread when the set of sessions (or their liveness) changes.</summary>
    public event Action? Changed;

    public void Rescan()
    {
        if (disposed)
            return;
        IReadOnlyList<AgentSession> sessions;
        try
        {
            sessions = [.. host.ScanSessions().Where(static s => s.InWorkspace)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if (disposed)
            return;
        string next = string.Join('|', sessions.Select(static s => s.Window.Id + (s.Alive ? "+" : "-")));
        if (next == signature)
            return;
        signature = next;
        Sessions = sessions;
        tree.Items = sessions;
        int live = sessions.Count(static s => s.Alive);
        view.Description = live == 0 ? null : live.ToString(System.Globalization.CultureInfo.InvariantCulture);
        view.Message = sessions.Count == 0
            ? Text.L("No running AwAUI window. Use 'Run with Hot Reload' (▶) to start one with awaui dev --agent.",
                "没有运行中的 AwAUI 窗口。点击“热重载运行”（▶）用 awaui dev --agent 启动。")
            : null;
        view.Refresh();
        Changed?.Invoke();
    }

    public async Task CleanAsync()
    {
        var all = host.Discovery.Scan(host.WorkspaceRoots);
        int removed = host.Discovery.CleanStale(all);
        host.Log($"Removed {removed} stale session marker(s).");
        signature = "";
        Rescan();
        await host.Window.ShowInformationMessageAsync(removed == 0
            ? Text.L("No stale AwAUI sessions.", "没有失效的 AwAUI 会话。")
            : Text.L($"Removed {removed} stale AwAUI session(s).", $"已清理 {removed} 个失效的 AwAUI 会话。"));
    }

    public async Task SnapshotAsync(string? sessionId, CancellationToken cancellation)
    {
        if (await host.ResolveSessionAsync(sessionId, cancellation) is not { } session)
            return;
        try
        {
            var reply = await host.Agent.RequestAsync(session.Window, new AgentRequest("snapshot"), host.VerifyTimeout, cancellation);
            await host.OpenGeneratedAsync($"snapshot-{session.Window.ProjectName}.txt", FormatSnapshot(session, reply), cancellation);
        }
        catch (Exception ex) when (IsAgentFailure(ex))
        {
            await ReportFailureAsync(session, ex);
        }
    }

    public async Task ScreenshotAsync(string? sessionId, CancellationToken cancellation)
    {
        if (await host.ResolveSessionAsync(sessionId, cancellation) is not { } session)
            return;
        try
        {
            var reply = await host.Agent.RequestAsync(session.Window, new AgentRequest("screenshot", Screenshot: true), host.VerifyTimeout, cancellation);
            if (reply.Png is not { Length: > 0 } png)
            {
                await host.Window.ShowWarningMessageAsync(Text.L("The window returned no screenshot.", "窗口没有返回截图。"));
                return;
            }
            Directory.CreateDirectory(host.StorageDirectory);
            var path = Path.Combine(host.StorageDirectory, $"screenshot-{session.Window.ProjectName}-{reply.Frame}.png");
            await File.WriteAllBytesAsync(path, png, cancellation);
            host.Log($"Screenshot of {session.Window.ProjectName} (frame {reply.Frame}): {path}");
            await host.RevealFileAsync(path);
        }
        catch (Exception ex) when (IsAgentFailure(ex))
        {
            await ReportFailureAsync(session, ex);
        }
    }

    public async Task ShowLogAsync(string? sessionId, CancellationToken cancellation)
    {
        if (await host.ResolveSessionAsync(sessionId, cancellation) is not { } session)
            return;
        // The log is still being written: copy a bounded tail instead of reading an arbitrarily huge file.
        string text;
        try
        {
            text = await ReadLogTailAsync(session.LogPath, cancellation: cancellation);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            text = ex.Message;
        }
        await host.OpenGeneratedAsync($"session-{session.Window.ProjectName}.log", text, cancellation);
    }

    internal static async Task<string> ReadLogTailAsync(
        string logPath,
        int maxBytes = 256 * 1024,
        int maxLines = 400,
        CancellationToken cancellation = default)
    {
        await using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        bool truncated = false;
        if (stream.CanSeek && stream.Length > maxBytes)
        {
            stream.Seek(-maxBytes, SeekOrigin.End);
            truncated = true;
        }
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: !truncated);
        var lines = (await reader.ReadToEndAsync(cancellation)).Split('\n');
        IEnumerable<string> slice = truncated && lines.Length > 1 ? lines.Skip(1) : lines;
        return string.Join('\n', slice.TakeLast(maxLines));
    }

    internal static bool IsAgentFailure(Exception ex) =>
        ex is TimeoutException or AgentException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException;

    private async Task ReportFailureAsync(AgentSession session, Exception ex)
    {
        host.Log($"{session.Window.ProjectName}: {ex.Message}");
        Rescan();
        string logs = Text.L("Show Log", "查看日志");
        var answer = await host.Window.ShowWarningMessageAsync($"AwAUI {session.Window.ProjectName}: {ex.Message}", logs);
        if (answer == logs)
            await ShowLogAsync(session.Window.Id, CancellationToken.None);
    }

    public static string FormatSnapshot(AgentSession session, AgentReply reply)
    {
        var sb = new StringBuilder();
        sb.Append(session.Window.ProjectName).Append("  pid ").Append(session.Window.Pid)
          .Append("  revision ").Append(session.Window.Id).Append(':').Append(reply.Revision)
          .Append("  frame ").Append(reply.Frame).Append('\n').Append('\n');
        foreach (var node in reply.Nodes)
        {
            sb.Append(' ', node.Depth * 2).Append('[').Append(node.Ref).Append("] ").Append(node.Describe());
            if (node.Source is not null)
                sb.Append("  ← ").Append(node.Source);
            sb.Append('\n');
        }
        if (reply.Truncated)
            sb.Append('\n').Append(Text.L("(truncated at 256 nodes)", "（已截断：最多 256 个节点）")).Append('\n');
        return sb.ToString();
    }

    public void Dispose()
    {
        disposed = true;
        timer?.Dispose();
        view.Dispose();
    }

    private sealed class SessionTree : TreeDataProvider<AgentSession>
    {
        public IReadOnlyList<AgentSession> Items { get; set; } = [];

        public override Task<IReadOnlyList<AgentSession>> GetRootsAsync(CancellationToken cancellation) => Task.FromResult(Items);

        public override Task<IReadOnlyList<AgentSession>> GetChildrenAsync(AgentSession element, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<AgentSession>>([]);

        public override TreeItem GetTreeItem(AgentSession s) => new(s.Window.ProjectName)
        {
            Id = s.Window.Id,
            Description = s.Alive
                ? $"pid {s.Window.Pid}"
                : Text.L($"pid {s.Window.Pid} · exited", $"pid {s.Window.Pid} · 已退出"),
            Tooltip = $"{s.Window.Project}\n{Text.L("Session", "会话")} {s.Window.Id}\n{Text.L("Started", "启动于")} {s.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
            IconId = s.Alive ? "pulse" : "circle-slash",
            ContextValue = s.Alive ? "awaui.session" : "awaui.session.stale",
            Command = s.Alive ? new Command("awaui.sessions.snapshot", Text.L("Show Element Snapshot", "查看元素快照"), [System.Text.Json.Nodes.JsonValue.Create(s.Window.Id)]) : null,
        };
    }
}
