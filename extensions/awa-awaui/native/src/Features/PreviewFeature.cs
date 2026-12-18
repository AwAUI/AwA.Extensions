using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaUiStudio.Preview;

namespace AwaUiStudio.Features;

/// <summary>
/// Interactive side-by-side Live Preview panel for <c>.awaui</c> components, backed by <c>awaui-lsp</c>'s
/// <c>PreviewOrchestrator</c> + <c>AwAUI.PreviewWorker</c>:
/// <list type="bullet">
///   <item>Live in-memory hot-patching as you edit or save <c>.awaui</c> and <c>.css</c> files.</item>
///   <item>Interactive pointer, wheel, keyboard and text input forwarded directly into the rendered component.</item>
///   <item>Theme (Dark/Light), viewport presets, zoom, <c>[AwAuiPreview]</c> variants and Safe Mode toggle.</item>
/// </list>
/// </summary>
public sealed class PreviewFeature : IDisposable
{
    public const string ViewType = "awaui.livePreview";
    private static readonly TimeSpan EditDebounce = TimeSpan.FromMilliseconds(150);

    private readonly StudioHost host;
    private readonly IStudioLspBackend backend;
    private readonly SynchronizationContext? extensionContext;
    private readonly Dictionary<string, PreviewSessionState> sessions = new(StringComparer.Ordinal);
    private readonly Lock debounceLock = new();
    private volatile bool disposed;

    public PreviewFeature(StudioHost host, IStudioLspBackend backend, SynchronizationContext? extensionContext)
    {
        this.host = host;
        this.backend = backend;
        this.extensionContext = extensionContext;
        host.Workspace.DidChangeTextDocument += OnDocumentChanged;
        host.Workspace.DidSaveTextDocument += OnDocumentSaved;
    }

    public int OpenSessionCount => sessions.Count;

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

    private string? ReadLatestDocumentText(string filePath)
    {
        string normalized = Path.GetFullPath(filePath);
        foreach (var doc in host.Workspace.TextDocuments)
        {
            if (doc.Uri.IsFile && string.Equals(Path.GetFullPath(doc.FileName), normalized, StringComparison.Ordinal))
                return doc.GetText();
        }
        return File.Exists(normalized) ? File.ReadAllText(normalized) : null;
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
            if (disposed || state.Panel.IsDisposed)
                return;

            state.VariantId = variantId;
            state.DisableProjectCode = disableProjectCode;
            long seq = state.NextRenderSequence();
            PostStatus(state, Text.L("Rendering preview…", "正在渲染预览…"), loading: true);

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
            ForwardBackendReply(state, reply, seq);

            // Apply current viewport/theme if WebView already reported non-default values.
            if (state.HasCustomEnv)
            {
                long envSeq = state.NextRenderSequence();
                var envReply = await backend.RequestAsync("awaui/preview/command", state.BuildEnvCommand(), cancellation);
                ForwardBackendReply(state, envReply, envSeq);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            host.Log($"Preview open failed ({state.FileName}): {ex.Message}");
            PostError(state, ex.Message);
        }
        finally
        {
            state.RequestGate.Release();
        }
    }

    private async Task RefreshSessionAsync(PreviewSessionState state, string? text, CancellationToken cancellation)
    {
        if (disposed || state.Panel.IsDisposed)
            return;
        await state.RequestGate.WaitAsync(cancellation);
        try
        {
            if (disposed || state.Panel.IsDisposed || !state.IsBackendOpen)
                return;
            long seq = state.NextRenderSequence();
            var req = new JsonObject
            {
                ["sessionId"] = state.SessionId,
                ["uri"] = state.Uri,
            };
            if (text is not null)
                req["text"] = text;
            var reply = await backend.RequestAsync("awaui/preview/update", req, cancellation);
            ForwardBackendReply(state, reply, seq);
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
                    await state.RequestGate.WaitAsync(CancellationToken.None);
                    try
                    {
                        if (disposed || state.Panel.IsDisposed || !state.IsBackendOpen)
                            break;
                        long seq = state.NextRenderSequence();
                        var cmdObj = CloneAsJsonObject(msg);
                        cmdObj["sessionId"] = state.SessionId;
                        cmdObj["cmd"] = type;
                        cmdObj.Remove("type");
                        var reply = await backend.RequestAsync("awaui/preview/command", cmdObj, CancellationToken.None);
                        ForwardBackendReply(state, reply, seq);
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
            state.Width = width;
            changed = true;
        }
        if (msg.TryGetProperty("height", out var h) && h.TryGetInt32(out int height) && height > 0)
        {
            state.Height = height;
            changed = true;
        }
        if (msg.TryGetProperty("scale", out var s) && s.TryGetDouble(out double scale) && scale > 0)
        {
            state.Scale = scale;
            changed = true;
        }
        if (msg.TryGetProperty("dark", out var d) && d.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            state.Dark = d.GetBoolean();
            changed = true;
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
            ForwardBackendReply(state, reply, seq);
        }
        finally
        {
            state.RequestGate.Release();
        }
    }

    private void OnDocumentChanged(TextDocumentChangeEvent e)
    {
        if (disposed || sessions.Count == 0 || !e.Document.Uri.IsFile)
            return;
        ScheduleEditUpdate(e.Document.FileName, e.Document.GetText(), immediate: false);
    }

    private void OnDocumentSaved(TextDocument document)
    {
        if (disposed || sessions.Count == 0 || !document.Uri.IsFile)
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

        // Match exact .awaui session, or any open session in the same directory when editing .css.
        string fileDir = Path.GetDirectoryName(normalized) ?? "";
        string fileUri = new Uri(normalized).AbsoluteUri;
        foreach (var state in sessions.Values.ToArray())
        {
            if (state.Panel.IsDisposed)
                continue;
            bool matches = isAwaui
                ? string.Equals(state.FilePath, normalized, StringComparison.Ordinal)
                : string.Equals(Path.GetDirectoryName(state.FilePath), fileDir, StringComparison.Ordinal) ||
                  normalized.StartsWith(state.FilePath, StringComparison.OrdinalIgnoreCase);
            if (!matches)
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
        await state.RequestGate.WaitAsync(CancellationToken.None);
        try
        {
            if (disposed || state.Panel.IsDisposed || !state.IsBackendOpen)
                return;
            long seq = state.NextRenderSequence();
            var req = new JsonObject
            {
                ["sessionId"] = state.SessionId,
                ["uri"] = editedUri,
                ["text"] = text,
            };
            var reply = await backend.RequestAsync("awaui/preview/update", req, CancellationToken.None);
            ForwardBackendReply(state, reply, seq);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            host.Log($"Live preview patch failed: {ex.Message}");
        }
        finally
        {
            state.RequestGate.Release();
        }
    }

    private void ForwardBackendReply(PreviewSessionState state, JsonElement reply, long sequence)
    {
        if (disposed || state.Panel.IsDisposed || reply.ValueKind != JsonValueKind.Object)
            return;
        if (!state.TryAcceptRenderSequence(sequence))
            return;
        string raw = reply.GetRawText();
        if (reply.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "frame")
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
        string lblVariant = System.Net.WebUtility.HtmlEncode(Text.L("Variant", "变体"));
        string lblTheme = System.Net.WebUtility.HtmlEncode(Text.L("Theme", "主题"));
        string lblDark = System.Net.WebUtility.HtmlEncode(Text.L("Dark", "深色"));
        string lblLight = System.Net.WebUtility.HtmlEncode(Text.L("Light", "浅色"));
        string lblSafe = System.Net.WebUtility.HtmlEncode(Text.L("Safe Mode", "安全模式"));
        string lblRefresh = System.Net.WebUtility.HtmlEncode(Text.L("Refresh", "刷新"));
        string lblLoading = System.Net.WebUtility.HtmlEncode(Text.L("Starting AwAUI Live Preview…", "正在启动 AwAUI 实时预览…"));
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
                display: flex; align-items: center; gap: 6px; padding: 6px 10px;
                background: var(--vscode-editorGroupHeader-tabsBackground, #252526);
                border-bottom: 1px solid var(--vscode-panel-border, #333333);
                flex-shrink: 0; flex-wrap: wrap;
              }
              .title { font-weight: 600; margin-right: 4px; opacity: 0.92; }
              .spacer { flex: 1; }
              .badge {
                font-variant-numeric: tabular-nums;
                padding: 2px 6px; border-radius: 4px;
                background: var(--vscode-badge-background, #3a3d41);
                color: var(--vscode-badge-foreground, #ffffff);
                font-size: 11px;
              }
              select, button {
                height: 24px; padding: 0 8px; border-radius: 4px;
                border: 1px solid var(--vscode-dropdown-border, #3c3c3c);
                background: var(--vscode-dropdown-background, #2d2d30);
                color: var(--vscode-dropdown-foreground, #cccccc);
                font-size: 11px; cursor: pointer;
              }
              button:hover, select:hover { background: var(--vscode-toolbar-hoverBackground, #3a3d41); }
              button.active {
                background: var(--vscode-button-background, #0e639c);
                color: var(--vscode-button-foreground, #ffffff);
                border-color: transparent;
              }
              .error-banner {
                display: none; padding: 8px 12px; font-family: var(--vscode-editor-font-family, monospace);
                font-size: 11px; white-space: pre-wrap; max-height: 140px; overflow: auto;
                background: rgba(241, 76, 76, 0.14); color: #f48771;
                border-bottom: 1px solid rgba(241, 76, 76, 0.45);
                user-select: text;
              }
              .error-banner.visible { display: block; }
              .stage {
                flex: 1; min-height: 0; overflow: auto;
                display: flex; align-items: center; justify-content: center;
                padding: 16px; position: relative;
                background-image: radial-gradient(rgba(128,128,128,0.16) 1px, transparent 1px);
                background-size: 16px 16px;
              }
              .frame-wrap {
                position: relative; display: inline-flex;
                border-radius: 6px; overflow: hidden;
                box-shadow: 0 8px 28px rgba(0, 0, 0, 0.35);
                border: 1px solid var(--vscode-panel-border, rgba(128,128,128,0.28));
                background: #141414;
                outline: none;
              }
              #canvas {
                display: block; max-width: none; image-rendering: auto;
              }
              .empty {
                padding: 24px 32px; opacity: 0.78; font-size: 12px; text-align: center;
              }
              #variantSelect { display: none; }
            </style>
            </head>
            <body>
              <div class="toolbar">
                <span class="title">{{safeTitle}}</span>
                <select id="viewportSelect" title="{{lblViewport}}">
                  <option value="auto" selected>{{lblAuto}}</option>
                  <option value="1024x720">{{lblDesktop}} 1024×720</option>
                  <option value="640x480">{{lblCompact}} 640×480</option>
                  <option value="390x844">{{lblMobile}} 390×844</option>
                </select>
                <select id="zoomSelect" title="{{lblZoom}}">
                  <option value="0.75">75%</option>
                  <option value="1" selected>100%</option>
                  <option value="1.25">125%</option>
                  <option value="1.5">150%</option>
                </select>
                <select id="variantSelect" title="{{lblVariant}}"></select>
                <button id="themeBtn" title="{{lblTheme}}">{{lblDark}}</button>
                <button id="safeBtn" title="{{lblSafe}}">{{lblSafe}}</button>
                <button id="refreshBtn" title="{{lblRefresh}}">↻ {{lblRefresh}}</button>
                <span class="spacer"></span>
                <span id="statusBadge" class="badge">{{lblLoading}}</span>
              </div>
              <div id="errorBanner" class="error-banner"></div>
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
                const statusBadge = document.getElementById('statusBadge');
                const viewportSelect = document.getElementById('viewportSelect');
                const zoomSelect = document.getElementById('zoomSelect');
                const variantSelect = document.getElementById('variantSelect');
                const themeBtn = document.getElementById('themeBtn');
                const safeBtn = document.getElementById('safeBtn');
                const refreshBtn = document.getElementById('refreshBtn');

                let dark = document.body.dataset.vscodeThemeKind !== 'vscode-light';
                let themeOverride = false;
                let safeMode = false;
                let logicalW = 640, logicalH = 480, zoom = 1;
                let moveTimer = null, lastMove = null;
                let resizeTimer = null, lastSentW = 0, lastSentH = 0;

                function updateThemeBtn() {
                  themeBtn.textContent = dark ? '{{lblDark}}' : '{{lblLight}}';
                  frameWrap.style.background = dark ? '#141414' : '#ffffff';
                }
                updateThemeBtn();

                function currentViewport() {
                  const v = viewportSelect.value;
                  if (v === 'auto') {
                    const rect = stage.getBoundingClientRect();
                    return {
                      width: Math.max(320, Math.min(1280, Math.floor(rect.width - 36))),
                      height: Math.max(240, Math.min(900, Math.floor(rect.height - 36)))
                    };
                  }
                  const [w, h] = v.split('x').map(Number);
                  return { width: w || 640, height: h || 480 };
                }

                function sendEnv() {
                  const vp = currentViewport();
                  lastSentW = vp.width;
                  lastSentH = vp.height;
                  vscode.postMessage({ type: 'env', width: vp.width, height: vp.height, scale: Math.min(2, window.devicePixelRatio || 1), dark });
                }

                function showError(text) {
                  if (!text) {
                    errorBanner.textContent = '';
                    errorBanner.classList.remove('visible');
                  } else {
                    errorBanner.textContent = text;
                    errorBanner.classList.add('visible');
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

                canvas.addEventListener('pointerdown', e => {
                  frameWrap.focus();
                  const pt = toLogical(e);
                  vscode.postMessage({ type: 'pointer', kind: 'down', x: pt.x, y: pt.y, button: e.button, buttons: e.buttons, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
                });
                canvas.addEventListener('pointerup', e => {
                  const pt = toLogical(e);
                  vscode.postMessage({ type: 'pointer', kind: 'up', x: pt.x, y: pt.y, button: e.button, buttons: e.buttons, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
                });
                canvas.addEventListener('pointermove', e => {
                  const pt = toLogical(e);
                  lastMove = { type: 'pointer', kind: 'move', x: pt.x, y: pt.y, button: -1, buttons: e.buttons, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey };
                  if (!moveTimer) {
                    moveTimer = setTimeout(() => {
                      moveTimer = null;
                      if (lastMove) { vscode.postMessage(lastMove); lastMove = null; }
                    }, 32);
                  }
                });
                canvas.addEventListener('wheel', e => {
                  e.preventDefault();
                  const pt = toLogical(e);
                  vscode.postMessage({ type: 'wheel', x: pt.x, y: pt.y, deltaX: e.deltaX, deltaY: e.deltaY, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
                }, { passive: false });
                frameWrap.addEventListener('keydown', e => {
                  e.preventDefault();
                  vscode.postMessage({ type: 'key', kind: 'down', key: e.key, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
                  if (e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey) {
                    vscode.postMessage({ type: 'text', text: e.key });
                  }
                });
                frameWrap.addEventListener('keyup', e => {
                  e.preventDefault();
                  vscode.postMessage({ type: 'key', kind: 'up', key: e.key, shift: e.shiftKey, ctrl: e.ctrlKey, alt: e.altKey, meta: e.metaKey });
                });

                viewportSelect.addEventListener('change', sendEnv);
                zoomSelect.addEventListener('change', () => {
                  zoom = Number(zoomSelect.value) || 1;
                  canvas.style.width = Math.round(logicalW * zoom) + 'px';
                  canvas.style.height = Math.round(logicalH * zoom) + 'px';
                });
                themeBtn.addEventListener('click', () => { themeOverride = true; dark = !dark; updateThemeBtn(); sendEnv(); });
                safeBtn.addEventListener('click', () => {
                  safeMode = !safeMode;
                  safeBtn.classList.toggle('active', safeMode);
                  vscode.postMessage({ type: 'toggleSafeMode', enabled: safeMode });
                });
                refreshBtn.addEventListener('click', () => vscode.postMessage({ type: 'refresh' }));
                variantSelect.addEventListener('change', () => vscode.postMessage({ type: 'selectVariant', variantId: variantSelect.value }));

                if (typeof ResizeObserver !== 'undefined') {
                  new ResizeObserver(() => {
                    if (viewportSelect.value !== 'auto') return;
                    clearTimeout(resizeTimer);
                    resizeTimer = setTimeout(() => {
                      const vp = currentViewport();
                      if (Math.abs(vp.width - lastSentW) >= 8 || Math.abs(vp.height - lastSentH) >= 8) sendEnv();
                    }, 120);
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
                  if (msg.type === 'status') {
                    statusBadge.textContent = msg.message || '';
                    return;
                  }
                  if (msg.type === 'error' || msg.type === 'compileError') {
                    showError(msg.error || '{{lblError}}');
                    statusBadge.textContent = msg.type === 'compileError' ? '{{lblCompileError}}' : '{{lblError}}';
                    return;
                  }
                  if (msg.type === 'frame') {
                    showError(msg.error || '');
                    if (msg.pngBase64) {
                      logicalW = msg.width || logicalW;
                      logicalH = msg.height || logicalH;
                      canvas.src = 'data:image/png;base64,' + msg.pngBase64;
                      canvas.style.width = Math.round(logicalW * zoom) + 'px';
                      canvas.style.height = Math.round(logicalH * zoom) + 'px';
                      if (msg.cursor) canvas.style.cursor = msg.cursor;
                      empty.style.display = 'none';
                      frameWrap.style.display = 'inline-flex';
                    }
                    const ms = typeof msg.frameMs === 'number' ? msg.frameMs.toFixed(1) + ' ms' : '{{lblReady}}';
                    statusBadge.textContent = `${logicalW}×${logicalH} · ${ms}`;
                    if (Array.isArray(msg.variants) && msg.variants.length > 0) {
                      const prev = variantSelect.value;
                      variantSelect.innerHTML = '';
                      for (const v of msg.variants) {
                        const opt = document.createElement('option');
                        opt.value = v.id || v.name || '';
                        opt.textContent = v.name || v.id || 'Default';
                        variantSelect.appendChild(opt);
                      }
                      if (prev) variantSelect.value = prev;
                      variantSelect.style.display = msg.variants.length > 1 ? 'inline-block' : 'none';
                    }
                  }
                });

                const initVp = currentViewport();
                lastSentW = initVp.width;
                lastSentH = initVp.height;
                vscode.postMessage({ type: 'ready', width: initVp.width, height: initVp.height, scale: Math.min(2, window.devicePixelRatio || 1), dark });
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
        foreach (var state in sessions.Values.ToArray())
        {
            state.CancelPendingDebounce(debounceLock);
            state.Panel.Dispose();
        }
        sessions.Clear();
    }

    internal sealed class PreviewSessionState(string key, string sessionId, string filePath, string uri, WebviewPanel panel)
    {
        private Timer? debounceTimer;
        private Action? pendingCallback;
        private long renderSequence;
        private long acceptedSequence;

        public string Key { get; } = key;
        public string SessionId { get; } = sessionId;
        public string FilePath { get; } = filePath;
        public string FileName { get; } = Path.GetFileName(filePath);
        public string Uri { get; } = uri;
        public WebviewPanel Panel { get; } = panel;
        public SemaphoreSlim RequestGate { get; } = new(1, 1);
        public bool IsBackendOpen { get; set; }
        public string? VariantId { get; set; }
        public bool DisableProjectCode { get; set; }
        public string? LastReplyJson { get; set; }
        public bool HasCustomEnv { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        public double? Scale { get; set; }
        public bool? Dark { get; set; }

        public long NextRenderSequence() => Interlocked.Increment(ref renderSequence);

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
