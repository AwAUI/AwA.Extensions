using System.Globalization;
using AwA.Code.Extensibility;
using AwaUiStudio.Agent;

namespace AwaUiStudio.Features;

/// <summary>
/// Verify-on-save: the first edit records the live window's revision; after a save of a .awaui/.css/.cs file the
/// window must render a hot-reloaded frame newer than that revision. The status bar shows the result.
/// </summary>
public sealed class VerifyFeature : IDisposable
{
    private static readonly string[] WatchedExtensions = [".awaui", ".css", ".cs"];

    private readonly StudioHost host;
    private readonly SessionsFeature sessions;
    private readonly StatusBarItem status;
    private readonly Dictionary<string, int> baselines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<int?>> pendingBaselines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CancellationTokenSource> inflight = new(StringComparer.Ordinal);
    private bool showingResult;

    public VerifyFeature(StudioHost host, SessionsFeature sessions)
    {
        this.host = host;
        this.sessions = sessions;
        status = host.Window.CreateStatusBarItem("status", StatusBarAlignment.Left, priority: 50);
        status.Name = "AwAUI";
        sessions.Changed += OnSessionsChanged;
        host.Workspace.DidChangeTextDocument += OnDocumentChanged;
        host.Workspace.DidSaveTextDocument += OnDocumentSaved;
        ShowIdle();
        status.Show();
    }

    /// <summary>Last verification, for tests and Doctor.</summary>
    public VerifyResult? LastResult { get; private set; }

    /// <summary>Completes when the most recent save-triggered verification finishes.</summary>
    public Task LastVerification { get; private set; } = Task.CompletedTask;

    public static bool IsWatched(TextDocument document) =>
        document.Uri.IsFile && WatchedExtensions.Any(e => document.FileName.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private bool Enabled => host.Flag("awaui.verify.onSave", true);

    /// <summary>Live sessions whose project contains <paramref name="file"/>; otherwise every live workspace session.</summary>
    public IReadOnlyList<AgentSession> TargetsFor(string file)
    {
        var live = sessions.Live;
        var owning = live.Where(s => IsUnder(file, s.Window.ProjectDirectory)).ToArray();
        return owning.Length > 0 ? owning : live;
    }

    internal static bool IsUnder(string file, string directory)
    {
        string relative = Path.GetRelativePath(directory, file);
        return !Path.IsPathRooted(relative) &&
               relative != ".." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
               !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }

    private void OnSessionsChanged()
    {
        var live = sessions.Live.Select(static s => s.Window.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in baselines.Keys.Where(id => !live.Contains(id)).ToArray())
            baselines.Remove(id);
        if (!showingResult || live.Count == 0)
            ShowIdle();
    }

    private void OnDocumentChanged(TextDocumentChangeEvent e)
    {
        if (!Enabled || !IsWatched(e.Document))
            return;
        foreach (var session in TargetsFor(e.Document.FileName))
        {
            if (baselines.ContainsKey(session.Window.Id) || pendingBaselines.ContainsKey(session.Window.Id))
                continue;
            pendingBaselines[session.Window.Id] = CaptureBaselineAsync(session);
        }
    }

    private async Task<int?> CaptureBaselineAsync(AgentSession session)
    {
        try
        {
            var reply = await host.Agent.StatusAsync(session.Window, TimeSpan.FromSeconds(5), CancellationToken.None);
            baselines.TryAdd(session.Window.Id, reply.Revision);
            return reply.Revision;
        }
        catch (Exception ex) when (SessionsFeature.IsAgentFailure(ex))
        {
            host.Log($"{session.Window.ProjectName}: could not read the revision before the edit: {ex.Message}");
            return null;
        }
        finally
        {
            pendingBaselines.Remove(session.Window.Id);
        }
    }

    private void OnDocumentSaved(TextDocument document)
    {
        if (!Enabled || !IsWatched(document))
            return;
        var targets = TargetsFor(document.FileName);
        if (targets.Count == 0)
            return;
        LastVerification = Task.WhenAll(targets.Select(s => VerifySessionAsync(s, Path.GetFileName(document.FileName))));
    }

    public async Task<VerifyResult?> VerifySessionAsync(AgentSession session, string? trigger)
    {
        string id = session.Window.Id;
        if (inflight.Remove(id, out var previous))
            SafeCancel(previous); // Its own scope disposes it.
        using var cts = new CancellationTokenSource();
        inflight[id] = cts;
        try
        {
            int? capturedBaseline = null;
            if (baselines.Remove(id, out int recorded))
            {
                capturedBaseline = recorded;
            }
            else if (pendingBaselines.TryGetValue(id, out var pending))
            {
                capturedBaseline = await pending.WaitAsync(cts.Token);
                baselines.Remove(id);
            }

            int since;
            if (capturedBaseline is { } baseline)
            {
                since = baseline;
            }
            else
            {
                // No edit was seen first (for example an external save): the reply's revision is the best baseline.
                try
                {
                    since = (await host.Agent.StatusAsync(session.Window, TimeSpan.FromSeconds(5), cts.Token)).Revision;
                }
                catch (Exception ex) when (SessionsFeature.IsAgentFailure(ex))
                {
                    since = -1;
                }
            }

            ShowResult("$(sync) AwAUI", Text.L($"Waiting for the hot-reloaded frame in {session.Window.ProjectName}…",
                $"正在等待 {session.Window.ProjectName} 的热重载新帧…"), null);
            var result = await host.Agent.VerifyAsync(session.Window, since, host.VerifyTimeout, cts.Token);
            LastResult = result;
            if (result.Verified)
            {
                baselines[id] = result.Revision;
                string ms = ((int)result.Elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
                ShowResult($"$(pass) AwAUI r{result.Revision} · {ms} ms",
                    Text.L($"{trigger} hot-reloaded and rendered in {session.Window.ProjectName} (frame {result.Frame}). Click for details.",
                        $"{trigger} 已热重载并在 {session.Window.ProjectName} 中渲染（第 {result.Frame} 帧）。点击查看详情。"),
                    null);
                host.Log($"verify {session.Window.ProjectName}: revision {since} → {result.Revision}, frame {result.Frame}, {ms} ms ({trigger})");
            }
            else if (Restarted(session) is { } replacement)
            {
                ShowResult("$(sync) AwAUI",
                    Text.L($"{trigger}: the app restarted (the change could not be hot-reloaded). New session pid {replacement.Window.Pid}.",
                        $"{trigger}：应用已重启（该修改无法热重载）。新会话 pid {replacement.Window.Pid}。"),
                    null);
                host.Log($"verify {session.Window.ProjectName}: restarted as pid {replacement.Window.Pid} ({trigger})");
            }
            else
            {
                ShowResult("$(warning) AwAUI",
                    Text.L($"{trigger}: no hot-reloaded frame confirmed in {session.Window.ProjectName}. {result.Error} Click for the session log.",
                        $"{trigger}：未在 {session.Window.ProjectName} 中确认到热重载新帧。{result.Error} 点击查看会话日志。"),
                    "awaui.sessions.logs", id);
                host.Log($"verify {session.Window.ProjectName}: not confirmed after {(int)result.Elapsed.TotalMilliseconds} ms: {result.Error} ({trigger})");
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            return null; // A newer save supersedes this verification.
        }
        finally
        {
            if (inflight.TryGetValue(id, out var current) && current == cts)
                inflight.Remove(id);
        }
    }

    /// <summary>A new live window for the same project that replaced <paramref name="session"/>.</summary>
    private AgentSession? Restarted(AgentSession session)
    {
        sessions.Rescan();
        if (sessions.Live.Any(s => s.Window.Id == session.Window.Id))
            return null;
        return sessions.Live.FirstOrDefault(s => string.Equals(s.Window.Project, session.Window.Project, StringComparison.Ordinal));
    }

    /// <summary><c>awaui.verifyNow</c>: confirm the window responds and show its latest frame and metrics.</summary>
    public async Task VerifyNowAsync(string? sessionId, CancellationToken cancellation)
    {
        if (await host.ResolveSessionAsync(sessionId, cancellation) is not { } session)
            return;
        try
        {
            var reply = await host.Agent.RequestAsync(session.Window, new AgentRequest("metrics"), host.VerifyTimeout, cancellation);
            string message = Text.L(
                $"{session.Window.ProjectName}: revision {reply.Revision}, frame {reply.Frame}.",
                $"{session.Window.ProjectName}：修订 {reply.Revision}，第 {reply.Frame} 帧。");
            if (reply.Metrics is { } m)
            {
                var f = m.LastFrame;
                message += " " + FormattableString.Invariant($"{f.TotalMs:0.##} ms (build {f.BuildMs:0.##} · style {f.StyleMs:0.##} · layout {f.LayoutMs:0.##} · paint {f.PaintMs:0.##} · raster {f.RasterMs:0.##})");
                if (m.Memory is { ElementCount: { } elements })
                    message += Text.L($", {elements} elements", $"，{elements} 个元素");
                if (m.DroppedFrames > 0)
                    message += Text.L($", {m.DroppedFrames} dropped frames", $"，掉帧 {m.DroppedFrames}");
            }
            baselines[session.Window.Id] = reply.Revision;
            ShowResult($"$(pass) AwAUI r{reply.Revision}", message, null);
            await host.Window.ShowInformationMessageAsync(message);
        }
        catch (Exception ex) when (SessionsFeature.IsAgentFailure(ex))
        {
            sessions.Rescan();
            if (sessions.Live.Any(s => s.Window.Id == session.Window.Id))
                ShowResult("$(warning) AwAUI", ex.Message, "awaui.sessions.logs", session.Window.Id);
            else
                ShowIdle();
            await host.Window.ShowWarningMessageAsync($"AwAUI {session.Window.ProjectName}: {ex.Message}");
        }
    }

    /// <summary>Shows instant status feedback when a fast CSS/component hot-reload patch reaches connected apps.</summary>
    public void ShowFastPatch(HotReloadPatchOutcome outcome)
    {
        if (!outcome.Ok || outcome.ClientsNotified <= 0)
            return;
        string kind = outcome.Channel.Contains("css", StringComparison.OrdinalIgnoreCase)
            ? "CSS"
            : Text.L("Patch", "热补丁");
        ShowResult($"$(zap) AwAUI {kind} · {outcome.ElapsedMs} ms",
            Text.L($"Fast hot reload ({outcome.Channel}) applied in {outcome.ElapsedMs} ms ({outcome.ClientsNotified} app(s)).",
                $"快速热重载（{outcome.Channel}）耗时 {outcome.ElapsedMs} ms（已更新 {outcome.ClientsNotified} 个应用）。"),
            null);
    }

    private void ShowIdle()
    {
        showingResult = false;
        var live = sessions.Live;
        status.CommandArguments = null;
        if (live.Count == 0)
        {
            status.Text = "$(circle-slash) AwAUI";
            status.Tooltip = Text.L("No running AwAUI window — click to run with hot reload.", "没有运行中的 AwAUI 窗口，点击热重载运行。");
            status.Command = "awaui.run";
        }
        else
        {
            status.Text = live.Count == 1 ? $"$(pulse) AwAUI: {live[0].Window.ProjectName}" : $"$(pulse) AwAUI: {live.Count}";
            status.Tooltip = Text.L("Hot reload session running. Saving .awaui/.css/.cs files verifies the live window. Click to check now.",
                "热重载会话运行中。保存 .awaui/.css/.cs 文件会自动验证真实窗口。点击立即检查。");
            status.Command = "awaui.verifyNow";
        }
    }

    private void ShowResult(string text, string tooltip, string? command, string? sessionId = null)
    {
        showingResult = true;
        status.Text = text;
        status.Tooltip = tooltip;
        status.Command = command ?? "awaui.verifyNow";
        status.CommandArguments = sessionId is null ? null : [System.Text.Json.Nodes.JsonValue.Create(sessionId)];
    }

    private static void SafeCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        sessions.Changed -= OnSessionsChanged;
        host.Workspace.DidChangeTextDocument -= OnDocumentChanged;
        host.Workspace.DidSaveTextDocument -= OnDocumentSaved;
        foreach (var cts in inflight.Values)
            SafeCancel(cts);
        inflight.Clear();
        status.Dispose();
    }
}
