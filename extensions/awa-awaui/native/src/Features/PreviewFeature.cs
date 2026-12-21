using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaUiStudio.Preview;

namespace AwaUiStudio.Features;

/// <summary>
/// Interactive side-by-side Live Preview panel for single <c>.awaui</c> components, backed by <c>awaui-lsp</c>'s
/// <c>PreviewOrchestrator</c> + <c>AwAUI.PreviewWorker</c>:
/// <list type="bullet">
///   <item>Automatic real-time hot-reload patching as you edit or save <c>.awaui</c> and <c>.css</c> files (preserving component state).</item>
///   <item>Interactive pointer, wheel, keyboard, IME and paste input forwarded directly into the rendered component in logical DIPs.</item>
///   <item>Retina/HiDPI aware sizing, Fit/manual zoom, Dark/Light theme sync, viewport presets, <c>[AwAuiPreview]</c> variants, Pin/Follow and Safe Mode.</item>
/// </list>
/// </summary>
public sealed class PreviewFeature : IDisposable
{
    public const string ViewType = "awaui.livePreview";
    private static readonly TimeSpan EditDebounce = TimeSpan.FromMilliseconds(120);
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private readonly StudioHost host;
    private readonly IStudioLspBackend backend;
    private readonly SynchronizationContext? extensionContext;
    private readonly Dictionary<string, PreviewSessionState> sessions = new(PathComparer);
    private readonly Lock debounceLock = new();
    private volatile bool disposed;

    public PreviewFeature(StudioHost host, IStudioLspBackend backend, SynchronizationContext? extensionContext)
    {
        this.host = host;
        this.backend = backend;
        this.extensionContext = extensionContext;
        host.Workspace.DidChangeTextDocument += OnDocumentChanged;
        host.Workspace.DidSaveTextDocument += OnDocumentSaved;
        host.Window.DidChangeActiveTextEditor += OnActiveEditorChanged;
    }

    public int OpenSessionCount => sessions.Count;

    /// <summary>Marks all open sessions for clean re-mount after the preview backend restarts.</summary>
    public void ResetBackendState()
    {
        foreach (var state in sessions.Values)
            state.IsBackendOpen = false;
    }

    private bool LiveUpdateSettingEnabled => host.Flag("awaui.preview.liveUpdate", true);
    private bool FollowActiveEditorSettingEnabled => host.Flag("awaui.preview.followActiveEditor", true);

    /// <summary>Command <c>awaui.preview.open</c>: opens or reveals the live preview for a <c>.awaui</c> document.</summary>
    public async Task OpenAsync(string? pathOrUri, CancellationToken cancellation)
    {
        if (disposed)
            return;

        string? filePath = await ResolveTargetAwauiFileAsync(pathOrUri, cancellation);
        if (filePath is null)
            return;

        string normalized = Path.GetFullPath(filePath);
        string uri = new Uri(normalized).AbsoluteUri;
        string sessionKey = normalized;

        if (sessions.TryGetValue(sessionKey, out var existing) && !existing.Panel.IsDisposed)
        {
            existing.Panel.Reveal(preserveFocus: true);
            await RefreshSessionAsync(existing, ReadLatestDocumentText(normalized), cancellation);
            return;
        }

        if (FollowActiveEditorSettingEnabled && FindUnpinnedSession() is { } reusable)
        {
            reusable.Panel.Reveal(preserveFocus: true);
            await RetargetSessionAsync(reusable, normalized, ReadLatestDocumentText(normalized), cancellation);
            return;
        }

        if (!host.Workspace.IsTrusted)
        {
            await host.Window.ShowWarningMessageAsync(Text.L(
                "AwAUI Live Preview requires a trusted workspace.",
                "AwAUI 实时预览需要先信任当前工作区。"));
            return;
        }

        string fileName = Path.GetFileName(normalized);
        string sessionId = Guid.NewGuid().ToString("N");
        var panel = host.Window.CreateWebviewPanel(
            ViewType,
            Text.L($"Preview {fileName}", $"预览 {fileName}"),
            new WebviewPanelOptions
            {
                ViewColumn = WebviewViewColumn.Beside,
                PreserveFocus = true,
                EnableScripts = true,
                RetainContextWhenHidden = true,
            });

        var state = new PreviewSessionState(sessionKey, sessionId, normalized, uri, panel);
        sessions[sessionKey] = state;

        panel.DidReceiveMessage += msg => _ = HandleWebviewMessageAsync(state, msg);
        panel.DidDispose += () => OnSessionPanelDisposed(state);
        panel.Html = BuildPreviewHtml(fileName);

        host.Log($"Opened AwAUI live preview for {fileName} (session {sessionId}).");
        await OpenInBackendAsync(state, ReadLatestDocumentText(normalized), variantId: null, disableProjectCode: false, cancellation);
    }

    private async Task<string?> ResolveTargetAwauiFileAsync(string? pathOrUri, CancellationToken cancellation)
    {
        if (!string.IsNullOrWhiteSpace(pathOrUri))
        {
            if (Uri.TryCreate(pathOrUri, UriKind.Absolute, out var parsedUri) && parsedUri.IsFile)
                return parsedUri.LocalPath;
            if (File.Exists(pathOrUri))
                return Path.GetFullPath(pathOrUri);
        }

        if (host.Window.ActiveTextEditor?.Document is { Uri.IsFile: true } active &&
            active.FileName.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
        {
            return active.FileName;
        }

        var found = await Task.Run(() => FindWorkspaceAwauiFiles(host.WorkspaceRoots, cancellation), cancellation);
        if (found.Count == 0)
        {
            await host.Window.ShowInformationMessageAsync(Text.L(
                "No .awaui file found in the workspace. Open a .awaui component file first.",
                "工作区中未找到 .awaui 文件，请先打开一个 .awaui 组件文件。"));
            return null;
        }
        if (found.Count == 1)
            return found[0];

        var items = found.Select(path => new QuickPickItem(Path.GetFileName(path))
        {
            Detail = path,
        }).ToArray();
        var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
        {
            Title = Text.L("AwAUI: Open Live Preview", "AwAUI：打开实时预览"),
            PlaceHolder = Text.L("Select a .awaui file to preview", "选择要预览的 .awaui 文件"),
            MatchOnDetail = true,
        }, cancellation);
        return picked?.Detail;
    }

    internal static IReadOnlyList<string> FindWorkspaceAwauiFiles(IReadOnlyList<string> roots, CancellationToken cancellation)
    {
        var results = new List<string>();
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", "node_modules", ".vs", "artifacts" };
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, ReturnSpecialDirectories = false };

        void Walk(string dir, int depth)
        {
            cancellation.ThrowIfCancellationRequested();
            if (depth > 8 || results.Count >= 200)
                return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.awaui", opts))
                {
                    results.Add(file);
                    if (results.Count >= 200)
                        return;
                }
                foreach (var sub in Directory.EnumerateDirectories(dir, "*", opts))
                {
                    var name = Path.GetFileName(sub);
                    if (string.IsNullOrEmpty(name) || name[0] == '.' || ignored.Contains(name))
                        continue;
                    Walk(sub, depth + 1);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        foreach (var root in roots)
        {
            if (Directory.Exists(root))
                Walk(root, 0);
        }
        results.Sort(StringComparer.Ordinal);
        return results;
    }

    internal static string ResolveProjectScopeDirectory(string filePath)
    {
        string normalized = Path.GetFullPath(filePath);
        string? dir = Path.GetDirectoryName(normalized);
        if (string.IsNullOrEmpty(dir))
            return "";

        string? cur = dir;
        for (int depth = 0; !string.IsNullOrEmpty(cur) && depth < 10; depth++)
        {
            try
            {
                if (Directory.EnumerateFiles(cur, "*.csproj", SearchOption.TopDirectoryOnly).Any())
                    return cur;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                break;
            }
            string? parent = Path.GetDirectoryName(cur);
            if (string.Equals(parent, cur, StringComparison.Ordinal))
                break;
            cur = parent;
        }
        return dir;
    }

    internal static bool MatchesPreviewSession(PreviewSessionState state, string normalizedFilePath, bool isAwaui, bool isCss)
    {
        if (!isAwaui && !isCss)
            return false;
        if (PathComparer.Equals(state.FilePath, normalizedFilePath))
            return true;
        if (isCss && normalizedFilePath.StartsWith(state.FilePath + ".", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrEmpty(state.ProjectScopeDir) &&
            VerifyFeature.IsUnder(normalizedFilePath, state.ProjectScopeDir))
        {
            return true;
        }
        string? sessionDir = Path.GetDirectoryName(state.FilePath);
        string? editedDir = Path.GetDirectoryName(normalizedFilePath);
        return !string.IsNullOrEmpty(sessionDir) &&
               PathComparer.Equals(sessionDir, editedDir);
    }

    private PreviewSessionState? FindUnpinnedSession()
    {
        foreach (var state in sessions.Values)
        {
            if (!state.Panel.IsDisposed && !state.IsPinned)
                return state;
        }
        return null;
    }

    private string? ReadLatestDocumentText(string filePath)
    {
        string normalized = Path.GetFullPath(filePath);
        foreach (var doc in host.Workspace.TextDocuments)
        {
            if (doc.Uri.IsFile && PathComparer.Equals(Path.GetFullPath(doc.FileName), normalized))
                return doc.GetText();
        }
        try
        {
            return File.Exists(normalized) ? File.ReadAllText(normalized) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task OpenInBackendAsync(
        PreviewSessionState state,
        string? text,
        string? variantId,
        bool disableProjectCode,
        CancellationToken cancellation)
    {
        await state.RequestGate.WaitAsync(cancellation);
        try
        {
            await OpenInBackendLockedAsync(state, text, variantId, disableProjectCode, cancellation);
        }
        finally
        {
            state.RequestGate.Release();
        }
    }

    private async Task OpenInBackendLockedAsync(
        PreviewSessionState state,
        string? text,
        string? variantId,
        bool disableProjectCode,
        CancellationToken cancellation)
    {
        try
        {
            if (disposed || state.Panel.IsDisposed)
                return;

            state.VariantId = variantId;
            state.DisableProjectCode = disableProjectCode;
            long seq = state.NextRenderSequence();
            PostStatus(state, Text.L("Compiling & rendering preview…", "正在编译并渲染预览…"), loading: true);

            var req = new JsonObject
            {
                ["sessionId"] = state.SessionId,
                ["uri"] = state.Uri,
                ["disableProjectCode"] = disableProjectCode,
            };
            if (!string.IsNullOrEmpty(variantId))
                req["variantId"] = variantId;
            if (text is not null)
                req["text"] = text;

            var reply = await backend.RequestAsync("awaui/preview/open", req, cancellation);
            state.IsBackendOpen = true;
            ForwardBackendReply(state, reply, seq, isHotReload: false, patchElapsedMs: null);

            // Apply current viewport/theme if WebView already reported non-default values.
            if (state.HasCustomEnv)
            {
                long envSeq = state.NextRenderSequence();
                var envReply = await backend.RequestAsync("awaui/preview/command", state.BuildEnvCommand(), cancellation);
                ForwardBackendReply(state, envReply, envSeq, isHotReload: false, patchElapsedMs: null);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            host.Log($"Preview open failed ({state.FileName}): {ex.Message}");
            PostError(state, ex.Message);
        }
    }

    private async Task RefreshSessionAsync(PreviewSessionState state, string? text, CancellationToken cancellation)
    {
        if (disposed || state.Panel.IsDisposed)
            return;
        await state.RequestGate.WaitAsync(cancellation);
        try
        {
            if (disposed || state.Panel.IsDisposed)
                return;
            if (!state.IsBackendOpen || !backend.IsRunning)
            {
                await OpenInBackendLockedAsync(state, text, state.VariantId, state.DisableProjectCode, cancellation);
                return;
            }
            long seq = state.NextRenderSequence();
            var sw = Stopwatch.StartNew();
            var req = new JsonObject
            {
                ["sessionId"] = state.SessionId,
                ["uri"] = state.Uri,
            };
            if (text is not null)
                req["text"] = text;
            var reply = await backend.RequestAsync("awaui/preview/update", req, cancellation);
            sw.Stop();
            ForwardBackendReply(state, reply, seq, isHotReload: true, patchElapsedMs: sw.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            host.Log($"Preview update failed ({state.FileName}): {ex.Message}");
            PostError(state, ex.Message);
        }
        finally
        {
            state.RequestGate.Release();
        }
    }

    private async Task RetargetSessionAsync(
        PreviewSessionState state,
        string normalizedFilePath,
        string? text,
        CancellationToken cancellation = default)
    {
        if (disposed || state.Panel.IsDisposed)
            return;

        string uri = new Uri(normalizedFilePath).AbsoluteUri;
        string oldKey = state.Key;
        if (sessions.TryGetValue(oldKey, out var existing) && ReferenceEquals(existing, state))
            sessions.Remove(oldKey);

        state.CancelPendingDebounce(debounceLock);
        state.ClearQueuedEdit();
        state.UpdateTarget(normalizedFilePath, uri);
        sessions[state.Key] = state;

        state.Panel.Title = Text.L($"Preview {state.FileName}", $"预览 {state.FileName}");
        _ = state.Panel.PostMessageAsync(new JsonObject
        {
            ["type"] = "targetChanged",
            ["fileName"] = state.FileName,
        });

        host.Log($"Live preview switched to {state.FileName} (session {state.SessionId}).");
        await OpenInBackendAsync(state, text ?? ReadLatestDocumentText(normalizedFilePath), variantId: null, state.DisableProjectCode, cancellation);
    }

    private async Task HandleWebviewMessageAsync(PreviewSessionState state, JsonElement msg)
    {
        if (disposed || state.Panel.IsDisposed || msg.ValueKind != JsonValueKind.Object)
            return;

        string? type = msg.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        try
        {
            switch (type)
            {
                case "ready":
                {
                    bool envProvided = TryApplyEnvFromMessage(state, msg);
                    if (envProvided && state.IsBackendOpen)
                    {
                        await SendEnvToBackendAsync(state);
                    }
                    else if (state.LastReplyJson is { Length: > 0 } cached)
                    {
                        _ = state.Panel.PostMessageJsonAsync(cached);
                    }
                    break;
                }

                case "refresh":
                    await OpenInBackendAsync(state, ReadLatestDocumentText(state.FilePath), state.VariantId, state.DisableProjectCode, CancellationToken.None);
                    break;

                case "selectVariant":
                {
                    string? variant = msg.TryGetProperty("variantId", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    await OpenInBackendAsync(state, ReadLatestDocumentText(state.FilePath), string.IsNullOrEmpty(variant) ? null : variant, state.DisableProjectCode, CancellationToken.None);
                    break;
                }

                case "toggleSafeMode":
                {
                    bool safe = msg.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
                    await OpenInBackendAsync(state, ReadLatestDocumentText(state.FilePath), state.VariantId, safe, CancellationToken.None);
                    break;
                }

                case "togglePin":
                {
                    state.IsPinned = msg.TryGetProperty("pinned", out var p) && p.ValueKind == JsonValueKind.True;
                    break;
                }

                case "env":
                {
                    if (TryApplyEnvFromMessage(state, msg) && state.IsBackendOpen)
                        await SendEnvToBackendAsync(state);
                    break;
                }

                case "pointer":
                case "wheel":
                case "key":
                case "text":
                {
                    if (!state.IsBackendOpen)
                        break;

                    bool isPointerMove = type == "pointer" &&
                        msg.TryGetProperty("kind", out var k) &&
                        k.ValueKind == JsonValueKind.String &&
                        string.Equals(k.GetString(), "move", StringComparison.Ordinal);
                    long moveSeq = isPointerMove ? state.NextPointerMoveSequence() : 0;

                    await state.RequestGate.WaitAsync(CancellationToken.None);
                    try
                    {
                        if (disposed || state.Panel.IsDisposed || !state.IsBackendOpen)
                            break;
                        if (isPointerMove && !state.IsLatestPointerMove(moveSeq))
                            break;

                        long seq = state.NextRenderSequence();
                        var cmdObj = CloneAsJsonObject(msg);
                        cmdObj["sessionId"] = state.SessionId;
                        cmdObj["cmd"] = type;
                        cmdObj.Remove("type");
                        var reply = await backend.RequestAsync("awaui/preview/command", cmdObj, CancellationToken.None);
                        ForwardBackendReply(state, reply, seq, isHotReload: false, patchElapsedMs: null);
                    }
                    finally
                    {
                        state.RequestGate.Release();
                    }
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            host.Log($"Preview command '{type}' failed: {ex.Message}");
            PostError(state, ex.Message);
        }
    }

    private static bool TryApplyEnvFromMessage(PreviewSessionState state, JsonElement msg)
    {
        bool changed = false;
        if (msg.TryGetProperty("width", out var w) && w.TryGetInt32(out int width) && width > 0)
        {
            if (state.Width != width) { state.Width = width; changed = true; }
        }
        if (msg.TryGetProperty("height", out var h) && h.TryGetInt32(out int height) && height > 0)
        {
            if (state.Height != height) { state.Height = height; changed = true; }
        }
        if (msg.TryGetProperty("scale", out var s) && s.TryGetDouble(out double scale) && scale > 0)
        {
            if (state.Scale is null || Math.Abs(state.Scale.Value - scale) > 0.001) { state.Scale = scale; changed = true; }
        }
        if (msg.TryGetProperty("dark", out var d) && d.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            bool dark = d.GetBoolean();
            if (state.Dark != dark) { state.Dark = dark; changed = true; }
        }
        if (changed)
            state.HasCustomEnv = true;
        return changed;
    }

    private async Task SendEnvToBackendAsync(PreviewSessionState state)
    {
        await state.RequestGate.WaitAsync(CancellationToken.None);
        try
        {
            if (disposed || state.Panel.IsDisposed || !state.IsBackendOpen)
                return;
            long seq = state.NextRenderSequence();
            var reply = await backend.RequestAsync("awaui/preview/command", state.BuildEnvCommand(), CancellationToken.None);
            ForwardBackendReply(state, reply, seq, isHotReload: false, patchElapsedMs: null);
        }
        finally
        {
            state.RequestGate.Release();
        }
    }

    private void OnActiveEditorChanged(TextEditor? editor)
    {
        if (disposed || sessions.Count == 0 || !FollowActiveEditorSettingEnabled)
            return;
        if (editor?.Document is not { Uri.IsFile: true } doc ||
            !doc.FileName.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string normalized = Path.GetFullPath(doc.FileName);
        if (sessions.ContainsKey(normalized))
            return;

        if (FindUnpinnedSession() is { } followCandidate)
        {
            _ = RetargetSessionAsync(followCandidate, normalized, doc.GetText());
        }
    }

    private void OnDocumentChanged(TextDocumentChangeEvent e)
    {
        if (disposed || sessions.Count == 0 || !LiveUpdateSettingEnabled || !e.Document.Uri.IsFile)
            return;
        ScheduleEditUpdate(e.Document.FileName, e.Document.GetText(), immediate: false);
    }

    private void OnDocumentSaved(TextDocument document)
    {
        if (disposed || sessions.Count == 0 || !LiveUpdateSettingEnabled || !document.Uri.IsFile)
            return;
        ScheduleEditUpdate(document.FileName, document.GetText(), immediate: true);
    }

    private void ScheduleEditUpdate(string filePath, string text, bool immediate)
    {
        string normalized = Path.GetFullPath(filePath);
        bool isCss = normalized.EndsWith(".css", StringComparison.OrdinalIgnoreCase);
        bool isAwaui = normalized.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase);
        if (!isAwaui && !isCss)
            return;

        string fileUri = new Uri(normalized).AbsoluteUri;
        foreach (var state in sessions.Values.ToArray())
        {
            if (state.Panel.IsDisposed)
                continue;
            if (!MatchesPreviewSession(state, normalized, isAwaui, isCss))
                continue;

            if (immediate)
            {
                state.CancelPendingDebounce(debounceLock);
                _ = PushLiveEditAsync(state, fileUri, text);
            }
            else
            {
                state.ScheduleDebounce(debounceLock, EditDebounce, () =>
                {
                    void Run()
                    {
                        string latest = ReadLatestDocumentText(normalized) ?? text;
                        _ = PushLiveEditAsync(state, fileUri, latest);
                    }
                    if (extensionContext is not null)
                        extensionContext.Post(_ => Run(), null);
                    else
                        Run();
                });
            }
        }
    }

    private async Task PushLiveEditAsync(PreviewSessionState state, string editedUri, string text)
    {
        if (disposed || state.Panel.IsDisposed)
            return;

        long targetGen = state.TargetGeneration;
        if (!state.TryBeginOrQueueEdit(editedUri, text, targetGen))
            return;

        try
        {
            while (state.TryTakeNextQueuedEditOrEnd(out string? nextUri, out string? nextText, out long queuedGen))
            {
                if (disposed || state.Panel.IsDisposed)
                    return;
                if (queuedGen != state.TargetGeneration)
                    continue;

                await state.RequestGate.WaitAsync(CancellationToken.None);
                try
                {
                    if (disposed || state.Panel.IsDisposed || queuedGen != state.TargetGeneration)
                        continue;

                    if (!state.IsBackendOpen || !backend.IsRunning)
                    {
                        await OpenInBackendLockedAsync(
                            state,
                            ReadLatestDocumentText(state.FilePath),
                            state.VariantId,
                            state.DisableProjectCode,
                            CancellationToken.None);
                        continue;
                    }

                    long seq = state.NextRenderSequence();
                    var sw = Stopwatch.StartNew();
                    var req = new JsonObject
                    {
                        ["sessionId"] = state.SessionId,
                        ["uri"] = nextUri,
                        ["text"] = nextText,
                    };
                    var reply = await backend.RequestAsync("awaui/preview/update", req, CancellationToken.None);
                    sw.Stop();
                    if (queuedGen == state.TargetGeneration)
                        ForwardBackendReply(state, reply, seq, isHotReload: true, patchElapsedMs: sw.ElapsedMilliseconds);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    host.Log($"Live preview hot reload failed ({state.FileName}): {ex.Message}");
                    PostError(state, ex.Message);
                }
                finally
                {
                    state.RequestGate.Release();
                }
            }
        }
        finally
        {
            state.EnsureEditDrainEnded();
        }
    }

    private void ForwardBackendReply(
        PreviewSessionState state,
        JsonElement reply,
        long sequence,
        bool isHotReload,
        long? patchElapsedMs)
    {
        if (disposed || state.Panel.IsDisposed || reply.ValueKind != JsonValueKind.Object)
            return;
        if (!state.TryAcceptRenderSequence(sequence))
            return;

        string? replyType = reply.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString()
            : null;

        if (replyType == "frame")
        {
            int revision = isHotReload ? state.IncrementHotReloadRevision() : state.HotReloadRevision;
            if (JsonNode.Parse(reply.GetRawText()) is JsonObject obj)
            {
                obj["hotReload"] = isHotReload;
                obj["revision"] = revision;
                if (patchElapsedMs is { } ms)
                    obj["patchMs"] = ms;
                string enriched = obj.ToJsonString();
                state.LastReplyJson = enriched;
                _ = state.Panel.PostMessageJsonAsync(enriched);
                return;
            }
        }

        string raw = reply.GetRawText();
        if (replyType is "frame" or "error" or "compileError")
            state.LastReplyJson = raw;
        _ = state.Panel.PostMessageJsonAsync(raw);
    }

    private void PostStatus(PreviewSessionState state, string text, bool loading)
    {
        if (disposed || state.Panel.IsDisposed)
            return;
        var msg = new JsonObject
        {
            ["type"] = "status",
            ["message"] = text,
            ["loading"] = loading,
        };
        _ = state.Panel.PostMessageAsync(msg);
    }

    private void PostError(PreviewSessionState state, string message)
    {
        if (disposed || state.Panel.IsDisposed)
            return;
        var msg = new JsonObject
        {
            ["type"] = "error",
            ["error"] = message,
        };
        _ = state.Panel.PostMessageAsync(msg);
    }

    private void OnSessionPanelDisposed(PreviewSessionState state)
    {
        state.CancelPendingDebounce(debounceLock);
        if (sessions.TryGetValue(state.Key, out var current) && ReferenceEquals(current, state))
            sessions.Remove(state.Key);
        if (backend.IsRunning)
        {
            _ = CloseBackendSessionSafelyAsync(state.SessionId);
        }
    }

    private async Task CloseBackendSessionSafelyAsync(string sessionId)
    {
        try
        {
            await backend.RequestAsync("awaui/preview/close", new JsonObject { ["sessionId"] = sessionId }, CancellationToken.None);
        }
        catch
        {
        }
    }

    private static JsonObject CloneAsJsonObject(JsonElement element)
    {
        var parsed = JsonNode.Parse(element.GetRawText());
        return parsed as JsonObject ?? new JsonObject();
    }

    internal static string BuildPreviewHtml(string fileName)
    {
        string safeTitle = System.Net.WebUtility.HtmlEncode(fileName);
        string lblViewport = System.Net.WebUtility.HtmlEncode(Text.L("Viewport", "视口"));
        string lblAuto = System.Net.WebUtility.HtmlEncode(Text.L("Auto", "自适应"));
        string lblDesktop = System.Net.WebUtility.HtmlEncode(Text.L("Desktop", "桌面"));
        string lblCompact = System.Net.WebUtility.HtmlEncode(Text.L("Compact", "紧凑"));
        string lblMobile = System.Net.WebUtility.HtmlEncode(Text.L("Mobile", "移动端"));
        string lblZoom = System.Net.WebUtility.HtmlEncode(Text.L("Zoom", "缩放"));
        string lblFit = System.Net.WebUtility.HtmlEncode(Text.L("Fit", "适应"));
        string lblVariant = System.Net.WebUtility.HtmlEncode(Text.L("Variant", "变体"));
        string lblTheme = System.Net.WebUtility.HtmlEncode(Text.L("Toggle preview theme", "切换预览深浅色主题"));
        string lblDark = System.Net.WebUtility.HtmlEncode(Text.L("Dark", "深色"));
        string lblLight = System.Net.WebUtility.HtmlEncode(Text.L("Light", "浅色"));
        string lblPinTitle = System.Net.WebUtility.HtmlEncode(Text.L("Pin preview to this file instead of following the active editor", "固定当前文件预览，不随活动编辑器切换"));
        string lblSafe = System.Net.WebUtility.HtmlEncode(Text.L("Safe Mode", "安全模式"));
        string lblSafeTitle = System.Net.WebUtility.HtmlEncode(Text.L("Preview single file without executing project code", "单文件安全模式（不加载项目代码）"));
        string lblTrySafe = System.Net.WebUtility.HtmlEncode(Text.L("Try Safe Mode (Single-File Preview)", "切换到单文件安全模式"));
        string lblRefreshTitle = System.Net.WebUtility.HtmlEncode(Text.L("Refresh preview", "刷新预览"));
        string lblLoading = System.Net.WebUtility.HtmlEncode(Text.L("Starting AwAUI Live Preview…", "正在启动 AwAUI 实时预览…"));
        string lblErrorHint = System.Net.WebUtility.HtmlEncode(Text.L("Fix the error to auto-reload, or click Refresh / Safe Mode above.", "修复错误后将自动热更新预览，或点击上方刷新 / 安全模式。"));
        string lblCompileError = System.Net.WebUtility.HtmlEncode(Text.L("Compile Error", "编译错误"));
        string lblError = System.Net.WebUtility.HtmlEncode(Text.L("Error", "错误"));
        string lblReady = System.Net.WebUtility.HtmlEncode(Text.L("Ready", "就绪"));

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width,initial-scale=1" />
            <title>AwAUI Preview - {{safeTitle}}</title>
            <style>
              * { box-sizing: border-box; }
              html, body {
                margin: 0; padding: 0; width: 100%; height: 100%; overflow: hidden;
                display: flex; flex-direction: column;
                font-family: var(--vscode-font-family, -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif);
                font-size: 12px;
                background: var(--vscode-editor-background, #1e1e1e);
                color: var(--vscode-foreground, #cccccc);
                user-select: none;
              }
              .toolbar {
                display: flex; align-items: center; gap: 5px; padding: 5px 8px;
                background: var(--vscode-editorGroupHeader-tabsBackground, #252526);
                border-bottom: 1px solid var(--vscode-panel-border, #333333);
                flex-shrink: 0; flex-wrap: nowrap; overflow-x: auto;
                scrollbar-width: none;
              }
              .toolbar::-webkit-scrollbar { display: none; }
              .spacer { flex: 1; min-width: 6px; }
              .badge {
                font-variant-numeric: tabular-nums;
                white-space: nowrap; flex-shrink: 0;
                padding: 2px 7px; border-radius: 4px;
                background: var(--vscode-badge-background, #3a3d41);
                color: var(--vscode-badge-foreground, #ffffff);
                font-size: 11px;
                transition: background-color 220ms ease, box-shadow 220ms ease;
              }
              .badge.pulse {
                background: #238636;
                color: #ffffff;
                box-shadow: 0 0 0 2px rgba(46, 160, 67, 0.35);
              }
              select, button {
                height: 24px; padding: 0 7px; border-radius: 4px;
                border: 1px solid var(--vscode-dropdown-border, #3c3c3c);
                background: var(--vscode-dropdown-background, #2d2d30);
                color: var(--vscode-dropdown-foreground, #cccccc);
                font-size: 11px; cursor: pointer;
                white-space: nowrap; flex-shrink: 0;
                display: inline-flex; align-items: center; justify-content: center; gap: 3px;
              }
              button.icon-btn { width: 26px; padding: 0; }
              button:hover, select:hover { background: var(--vscode-toolbar-hoverBackground, #3a3d41); }
              button.active {
                background: var(--vscode-button-background, #0e639c);
                color: var(--vscode-button-foreground, #ffffff);
                border-color: transparent;
              }
              .error-banner {
                display: none; padding: 8px 12px; font-family: var(--vscode-editor-font-family, monospace);
                font-size: 11px; white-space: pre-wrap; max-height: 160px; overflow: auto;
                background: rgba(241, 76, 76, 0.14); color: #f48771;
                border-bottom: 1px solid rgba(241, 76, 76, 0.45);
                user-select: text;
              }
              .error-banner.visible { display: flex; align-items: flex-start; gap: 10px; justify-content: space-between; }
              .error-text { flex: 1; min-width: 0; }
              .error-actions { display: none; flex-shrink: 0; }
              .error-actions.visible { display: flex; gap: 6px; }
              .stage {
                flex: 1; min-height: 0; width: 100%; overflow: auto;
                display: flex; padding: 12px; position: relative;
                background-image: radial-gradient(rgba(128,128,128,0.16) 1px, transparent 1px);
                background-size: 16px 16px;
              }
              .frame-wrap {
                position: relative; display: inline-flex; margin: auto; flex-shrink: 0;
                border-radius: 6px; overflow: hidden;
                box-shadow: 0 8px 28px rgba(0, 0, 0, 0.35);
                border: 1px solid var(--vscode-panel-border, rgba(128,128,128,0.28));
                background: #141414;
                outline: none;
              }
              #canvas {
                display: block; max-width: none; image-rendering: auto;
                touch-action: none;
              }
              .empty {
                margin: auto; padding: 24px 32px; opacity: 0.78; font-size: 12px; text-align: center;
              }
              #variantSelect { display: none; }
            </style>
            </head>
            <body>
              <div class="toolbar">
                <select id="viewportSelect" title="{{lblViewport}}">
                  <option value="auto" selected>{{lblAuto}}</option>
                  <option value="1024x720">{{lblDesktop}} 1024×720</option>
                  <option value="640x480">{{lblCompact}} 640×480</option>
                  <option value="390x844">{{lblMobile}} 390×844</option>
                </select>
                <select id="zoomSelect" title="{{lblZoom}}">
                  <option value="fit" selected>{{lblFit}}</option>
                  <option value="0.5">50%</option>
                  <option value="0.75">75%</option>
                  <option value="1">100%</option>
                  <option value="1.25">125%</option>
                  <option value="1.5">150%</option>
                  <option value="2">200%</option>
                </select>
                <select id="variantSelect" title="{{lblVariant}}"></select>
                <button id="themeBtn" title="{{lblTheme}}">{{lblDark}}</button>
                <button id="pinBtn" class="icon-btn" title="{{lblPinTitle}}">📌</button>
                <button id="safeBtn" title="{{lblSafeTitle}}">{{lblSafe}}</button>
                <button id="refreshBtn" class="icon-btn" title="{{lblRefreshTitle}}">↻</button>
                <span class="spacer"></span>
                <span id="statusBadge" class="badge">{{lblLoading}}</span>
              </div>
              <div id="errorBanner" class="error-banner">
                <div id="errorText" class="error-text"></div>
                <div id="errorActions" class="error-actions">
                  <button id="trySafeBtn">{{lblTrySafe}}</button>
                </div>
              </div>
              <div id="stage" class="stage">
                <div id="empty" class="empty">{{lblLoading}}</div>
                <div id="frameWrap" class="frame-wrap" tabindex="0" style="display:none">
                  <img id="canvas" alt="AwAUI Live Preview" draggable="false" />
                </div>
              </div>
              <script>
              (() => {
                const vscode = acquireVsCodeApi();
                const stage = document.getElementById('stage');
                const frameWrap = document.getElementById('frameWrap');
                const canvas = document.getElementById('canvas');
                const empty = document.getElementById('empty');
                const errorBanner = document.getElementById('errorBanner');
                const errorText = document.getElementById('errorText');
                const errorActions = document.getElementById('errorActions');
                const trySafeBtn = document.getElementById('trySafeBtn');
                const statusBadge = document.getElementById('statusBadge');
                const viewportSelect = document.getElementById('viewportSelect');
                const zoomSelect = document.getElementById('zoomSelect');
                const variantSelect = document.getElementById('variantSelect');
                const themeBtn = document.getElementById('themeBtn');
                const pinBtn = document.getElementById('pinBtn');
                const safeBtn = document.getElementById('safeBtn');
                const refreshBtn = document.getElementById('refreshBtn');

                let dark = document.body.dataset.vscodeThemeKind !== 'vscode-light';
                let themeOverride = false;
                let pinned = false;
                let safeMode = false;
                let logicalW = 640, logicalH = 420, currentScale = Math.min(2, window.devicePixelRatio || 1);
                let zoomMode = 'fit', currentZoom = 1;
                let isPointerDown = false;
                let moveInFlight = false, pendingMove = null;
                let resizeTimer = null, lastSentW = 0, lastSentH = 0;
                let pulseTimer = null;

                function updateThemeBtn() {
                  themeBtn.textContent = dark ? '{{lblDark}}' : '{{lblLight}}';
                  frameWrap.style.background = dark ? '#141414' : '#ffffff';
                }
                updateThemeBtn();

                function currentViewport() {
                  const v = viewportSelect.value;
                  if (v === 'auto') {
                    const availW = Math.max(240, Math.min(1600, Math.floor(stage.clientWidth - 28)));
                    const availH = Math.max(200, Math.min(1200, Math.floor(stage.clientHeight - 28)));
                    return { width: availW, height: availH };
                  }
                  const [w, h] = v.split('x').map(Number);
                  return { width: w || 640, height: h || 480 };
                }

                function applyZoom() {
                  if (zoomMode === 'fit') {
                    const availW = Math.max(120, stage.clientWidth - 28);
                    const availH = Math.max(120, stage.clientHeight - 28);
                    const fit = Math.min(1.0, availW / Math.max(1, logicalW), availH / Math.max(1, logicalH));
                    currentZoom = Math.max(0.2, Math.min(4.0, fit));
                  }
                  canvas.style.width = Math.round(logicalW * currentZoom) + 'px';
                  canvas.style.height = Math.round(logicalH * currentZoom) + 'px';
                }

                function setManualZoom(z) {
                  zoomMode = 'manual';
                  currentZoom = Math.max(0.2, Math.min(4.0, z));
                  const exact = Array.from(zoomSelect.options).find(o => o.value !== 'fit' && Math.abs(Number(o.value) - currentZoom) < 0.01);
                  if (exact) {
                    zoomSelect.value = exact.value;
                  } else {
                    let custom = zoomSelect.querySelector('option[data-custom="1"]');
                    if (!custom) {
                      custom = document.createElement('option');
                      custom.dataset.custom = '1';
                      zoomSelect.appendChild(custom);
                    }
                    custom.value = String(currentZoom);
                    custom.textContent = Math.round(currentZoom * 100) + '%';
                    zoomSelect.value = custom.value;
                  }
                  applyZoom();
                }

                function sendEnv() {
                  const vp = currentViewport();
                  const scale = Math.min(2, window.devicePixelRatio || 1);
                  lastSentW = vp.width;
                  lastSentH = vp.height;
                  vscode.postMessage({ type: 'env', width: vp.width, height: vp.height, scale, dark });
                }

                function showError(text, needsBuild) {
                  if (!text) {
                    errorText.textContent = '';
                    errorBanner.classList.remove('visible');
                    errorActions.classList.remove('visible');
                  } else {
                    errorText.textContent = text;
                    errorBanner.classList.add('visible');
                    errorActions.classList.toggle('visible', Boolean(needsBuild) && !safeMode);
                  }
                }

                function flashHotReloadBadge() {
                  statusBadge.classList.add('pulse');
                  clearTimeout(pulseTimer);
                  pulseTimer = setTimeout(() => statusBadge.classList.remove('pulse'), 450);
                }

                function releaseMoveInFlight() {
                  if (!moveInFlight) return;
                  moveInFlight = false;
                  if (pendingMove) {
                    const next = pendingMove;
                    pendingMove = null;
                    moveInFlight = true;
                    vscode.postMessage(next);
                  }
                }

                function toLogical(e) {
                  const rect = canvas.getBoundingClientRect();
                  const sx = rect.width > 0 ? logicalW / rect.width : 1;
                  const sy = rect.height > 0 ? logicalH / rect.height : 1;
                  return {
                    x: Math.max(0, Math.min(logicalW, (e.clientX - rect.left) * sx)),
                    y: Math.max(0, Math.min(logicalH, (e.clientY - rect.top) * sy))
                  };
                }

                canvas.addEventListener('contextmenu', e => e.preventDefault());

                canvas.addEventListener('mousedown', e => {
                  e.preventDefault();
                  frameWrap.focus();
                  isPointerDown = true;
                  pendingMove = null;
                  const pt = toLogical(e);
                  vscode.postMessage({ type: 'pointer', kind: 'down', x: pt.x, y: pt.y, button: e.button, buttons: e.buttons, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
                });

                window.addEventListener('mouseup', e => {
                  if (!isPointerDown) return;
                  isPointerDown = false;
                  pendingMove = null;
                  const pt = toLogical(e);
                  vscode.postMessage({ type: 'pointer', kind: 'up', x: pt.x, y: pt.y, button: e.button, buttons: e.buttons, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
                });

                canvas.addEventListener('mousemove', e => {
                  const pt = toLogical(e);
                  const payload = { type: 'pointer', kind: 'move', x: pt.x, y: pt.y, button: -1, buttons: e.buttons, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey };
                  if (moveInFlight) {
                    pendingMove = payload;
                    return;
                  }
                  moveInFlight = true;
                  vscode.postMessage(payload);
                });

                canvas.addEventListener('mouseleave', () => {
                  pendingMove = null;
                  if (!isPointerDown) {
                    vscode.postMessage({ type: 'pointer', kind: 'leave', x: 0, y: 0, button: -1, buttons: 0 });
                  }
                });

                stage.addEventListener('wheel', e => {
                  if (e.ctrlKey || e.metaKey) {
                    e.preventDefault();
                    setManualZoom(currentZoom * (e.deltaY < 0 ? 1.15 : 1 / 1.15));
                  }
                }, { passive: false });

                canvas.addEventListener('wheel', e => {
                  if (e.ctrlKey || e.metaKey) return;
                  e.preventDefault();
                  const pt = toLogical(e);
                  vscode.postMessage({ type: 'wheel', x: pt.x, y: pt.y, deltaX: e.deltaX, deltaY: e.deltaY, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
                }, { passive: false });

                frameWrap.addEventListener('keydown', e => {
                  if (e.isComposing || e.key === 'Process') return;
                  e.preventDefault();
                  if (e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey) {
                    vscode.postMessage({ type: 'text', text: e.key });
                  } else {
                    vscode.postMessage({ type: 'key', kind: 'down', key: e.key, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
                  }
                });

                frameWrap.addEventListener('keyup', e => {
                  if (e.isComposing || e.key === 'Process') return;
                  if (!(e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey)) {
                    e.preventDefault();
                    vscode.postMessage({ type: 'key', kind: 'up', key: e.key, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
                  }
                });

                frameWrap.addEventListener('compositionend', e => {
                  if (e.data) vscode.postMessage({ type: 'text', text: e.data });
                });

                window.addEventListener('paste', e => {
                  if (document.activeElement !== frameWrap) return;
                  const text = e.clipboardData && e.clipboardData.getData('text/plain');
                  if (text) {
                    e.preventDefault();
                    vscode.postMessage({ type: 'text', text });
                  }
                });

                viewportSelect.addEventListener('change', () => {
                  sendEnv();
                  applyZoom();
                });
                zoomSelect.addEventListener('change', () => {
                  if (zoomSelect.value === 'fit') {
                    zoomMode = 'fit';
                  } else {
                    zoomMode = 'manual';
                    currentZoom = Number(zoomSelect.value) || 1;
                  }
                  applyZoom();
                });
                themeBtn.addEventListener('click', () => { themeOverride = true; dark = !dark; updateThemeBtn(); sendEnv(); });
                pinBtn.addEventListener('click', () => {
                  pinned = !pinned;
                  pinBtn.classList.toggle('active', pinned);
                  vscode.postMessage({ type: 'togglePin', pinned });
                });
                safeBtn.addEventListener('click', () => {
                  safeMode = !safeMode;
                  safeBtn.classList.toggle('active', safeMode);
                  vscode.postMessage({ type: 'toggleSafeMode', enabled: safeMode });
                });
                trySafeBtn.addEventListener('click', () => {
                  safeMode = true;
                  safeBtn.classList.add('active');
                  vscode.postMessage({ type: 'toggleSafeMode', enabled: true });
                });
                refreshBtn.addEventListener('click', () => vscode.postMessage({ type: 'refresh' }));
                variantSelect.addEventListener('change', () => vscode.postMessage({ type: 'selectVariant', variantId: variantSelect.value }));

                if (typeof ResizeObserver !== 'undefined') {
                  new ResizeObserver(() => {
                    if (zoomMode === 'fit') applyZoom();
                    if (viewportSelect.value !== 'auto') return;
                    clearTimeout(resizeTimer);
                    resizeTimer = setTimeout(() => {
                      const vp = currentViewport();
                      if (Math.abs(vp.width - lastSentW) >= 6 || Math.abs(vp.height - lastSentH) >= 6) sendEnv();
                    }, 100);
                  }).observe(stage);
                }

                if (typeof MutationObserver !== 'undefined') {
                  new MutationObserver(() => {
                    if (themeOverride) return;
                    const nextDark = document.body.dataset.vscodeThemeKind !== 'vscode-light';
                    if (nextDark !== dark) {
                      dark = nextDark;
                      updateThemeBtn();
                      sendEnv();
                    }
                  }).observe(document.body, { attributes: true, attributeFilter: ['data-vscode-theme-kind'] });
                }

                window.addEventListener('message', event => {
                  const msg = event.data;
                  if (!msg || typeof msg !== 'object') return;
                  if (msg.type === 'frame' || msg.type === 'error' || msg.type === 'compileError' || msg.type === 'noop') {
                    releaseMoveInFlight();
                  }
                  if (msg.type === 'targetChanged') {
                    if (msg.fileName) {
                      document.title = 'AwAUI Preview - ' + msg.fileName;
                    }
                    variantSelect.style.display = 'none';
                    variantSelect.innerHTML = '';
                    return;
                  }
                  if (msg.type === 'status') {
                    statusBadge.textContent = msg.message || '';
                    return;
                  }
                  if (msg.type === 'error' || msg.type === 'compileError') {
                    showError(msg.error || '{{lblError}}', msg.needsBuild);
                    statusBadge.textContent = msg.type === 'compileError' ? '{{lblCompileError}}' : '{{lblError}}';
                    if (frameWrap.style.display === 'none') {
                      empty.textContent = '{{lblErrorHint}}';
                    }
                    return;
                  }
                  if (msg.type === 'frame') {
                    showError(msg.error || '', false);
                    const scale = Number(msg.scale) || currentScale || 1;
                    currentScale = scale;
                    if (msg.width) logicalW = Math.max(1, Math.round(msg.width / scale));
                    if (msg.height) logicalH = Math.max(1, Math.round(msg.height / scale));
                    if (msg.pngBase64) {
                      canvas.src = 'data:image/png;base64,' + msg.pngBase64;
                      applyZoom();
                      if (msg.cursor) canvas.style.cursor = msg.cursor;
                      empty.style.display = 'none';
                      frameWrap.style.display = 'inline-flex';
                    } else {
                      applyZoom();
                    }
                    const timingMs = typeof msg.patchMs === 'number'
                      ? msg.patchMs + ' ms'
                      : (typeof msg.frameMs === 'number' ? msg.frameMs.toFixed(1) + ' ms' : '{{lblReady}}');
                    const revPrefix = msg.hotReload && typeof msg.revision === 'number' ? `⚡ r${msg.revision} · ` : '';
                    statusBadge.textContent = `${revPrefix}${logicalW}×${logicalH} · ${timingMs}`;
                    if (msg.hotReload) flashHotReloadBadge();
                    if (Array.isArray(msg.variants) && msg.variants.length > 0) {
                      const prev = variantSelect.value;
                      variantSelect.innerHTML = '';
                      for (const v of msg.variants) {
                        const vid = v.id ?? v.Id ?? v.name ?? v.Name ?? '';
                        const vname = v.name ?? v.Name ?? v.id ?? v.Id ?? 'Default';
                        const opt = document.createElement('option');
                        opt.value = vid;
                        opt.textContent = vname;
                        variantSelect.appendChild(opt);
                      }
                      if (prev && Array.from(variantSelect.options).some(o => o.value === prev)) {
                        variantSelect.value = prev;
                      }
                      variantSelect.style.display = msg.variants.length > 1 ? 'inline-block' : 'none';
                    }
                  }
                });

                function notifyReady() {
                  const initVp = currentViewport();
                  lastSentW = initVp.width;
                  lastSentH = initVp.height;
                  vscode.postMessage({ type: 'ready', width: initVp.width, height: initVp.height, scale: Math.min(2, window.devicePixelRatio || 1), dark });
                }
                if (typeof requestAnimationFrame === 'function') {
                  requestAnimationFrame(notifyReady);
                } else {
                  notifyReady();
                }
              })();
              </script>
            </body>
            </html>
            """;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        host.Workspace.DidChangeTextDocument -= OnDocumentChanged;
        host.Workspace.DidSaveTextDocument -= OnDocumentSaved;
        host.Window.DidChangeActiveTextEditor -= OnActiveEditorChanged;
        foreach (var state in sessions.Values.ToArray())
        {
            state.CancelPendingDebounce(debounceLock);
            state.Panel.Dispose();
        }
        sessions.Clear();
    }

    internal sealed class PreviewSessionState(string key, string sessionId, string filePath, string uri, WebviewPanel panel)
    {
        private readonly Lock editQueueLock = new();
        private Timer? debounceTimer;
        private Action? pendingCallback;
        private long renderSequence;
        private long acceptedSequence;
        private long targetGeneration;
        private long pointerMoveSequence;
        private int hotReloadRevision;
        private bool drainingEdits;
        private (string Uri, string Text, long TargetGeneration)? queuedEdit;

        public string Key { get; private set; } = key;
        public string SessionId { get; } = sessionId;
        public string FilePath { get; private set; } = filePath;
        public string FileName { get; private set; } = Path.GetFileName(filePath);
        public string ProjectScopeDir { get; private set; } = ResolveProjectScopeDirectory(filePath);
        public string Uri { get; private set; } = uri;
        public WebviewPanel Panel { get; } = panel;
        public SemaphoreSlim RequestGate { get; } = new(1, 1);
        public bool IsBackendOpen { get; set; }
        public bool IsPinned { get; set; }
        public string? VariantId { get; set; }
        public bool DisableProjectCode { get; set; }
        public string? LastReplyJson { get; set; }
        public bool HasCustomEnv { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        public double? Scale { get; set; }
        public bool? Dark { get; set; }
        public int HotReloadRevision => Volatile.Read(ref hotReloadRevision);
        public long TargetGeneration => Volatile.Read(ref targetGeneration);

        public void UpdateTarget(string normalizedFilePath, string newUri)
        {
            Interlocked.Increment(ref targetGeneration);
            Key = normalizedFilePath;
            FilePath = normalizedFilePath;
            FileName = Path.GetFileName(normalizedFilePath);
            ProjectScopeDir = ResolveProjectScopeDirectory(normalizedFilePath);
            Uri = newUri;
            VariantId = null;
            LastReplyJson = null;
            Interlocked.Exchange(ref hotReloadRevision, 0);
        }

        public void ClearQueuedEdit()
        {
            lock (editQueueLock)
                queuedEdit = null;
        }

        public int IncrementHotReloadRevision() => Interlocked.Increment(ref hotReloadRevision);

        public long NextRenderSequence() => Interlocked.Increment(ref renderSequence);

        public long NextPointerMoveSequence() => Interlocked.Increment(ref pointerMoveSequence);

        public bool IsLatestPointerMove(long seq) => Volatile.Read(ref pointerMoveSequence) == seq;

        public bool TryAcceptRenderSequence(long sequence)
        {
            while (true)
            {
                long current = Volatile.Read(ref acceptedSequence);
                if (sequence < current)
                    return false;
                if (Interlocked.CompareExchange(ref acceptedSequence, sequence, current) == current)
                    return true;
            }
        }

        public bool TryBeginOrQueueEdit(string editedUri, string text, long generation)
        {
            lock (editQueueLock)
            {
                queuedEdit = (editedUri, text, generation);
                if (drainingEdits)
                    return false;
                drainingEdits = true;
                return true;
            }
        }

        public bool TryTakeNextQueuedEditOrEnd(out string uri, out string text, out long generation)
        {
            lock (editQueueLock)
            {
                if (queuedEdit is { } next)
                {
                    queuedEdit = null;
                    uri = next.Uri;
                    text = next.Text;
                    generation = next.TargetGeneration;
                    return true;
                }
                drainingEdits = false;
                uri = "";
                text = "";
                generation = 0;
                return false;
            }
        }

        public void EnsureEditDrainEnded()
        {
            lock (editQueueLock)
            {
                drainingEdits = false;
            }
        }

        public JsonObject BuildEnvCommand()
        {
            var obj = new JsonObject
            {
                ["sessionId"] = SessionId,
                ["cmd"] = "env",
            };
            if (Width is { } w) obj["width"] = w;
            if (Height is { } h) obj["height"] = h;
            if (Scale is { } s) obj["scale"] = s;
            if (Dark is { } d) obj["dark"] = d;
            return obj;
        }

        public void ScheduleDebounce(Lock gate, TimeSpan delay, Action callback)
        {
            lock (gate)
            {
                pendingCallback = callback;
                if (debounceTimer is null)
                {
                    debounceTimer = new Timer(_ =>
                    {
                        Action? toRun;
                        lock (gate)
                        {
                            toRun = pendingCallback;
                            pendingCallback = null;
                            debounceTimer?.Dispose();
                            debounceTimer = null;
                        }
                        toRun?.Invoke();
                    }, null, delay, Timeout.InfiniteTimeSpan);
                }
                else
                {
                    debounceTimer.Change(delay, Timeout.InfiniteTimeSpan);
                }
            }
        }

        public void CancelPendingDebounce(Lock gate)
        {
            lock (gate)
            {
                pendingCallback = null;
                debounceTimer?.Dispose();
                debounceTimer = null;
            }
        }
    }
}
