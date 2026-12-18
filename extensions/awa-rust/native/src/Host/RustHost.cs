using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaRust;

/// <summary>
/// AwA.Code implementation of <see cref="IRustHost"/> (port of <c>createHostRuntime</c> from host/vscodeSafe.ts):
/// "AwA Rust" output channel with an in-memory log buffer, notifications, settings with workspace/global state
/// overrides, workspace roots, document helpers and guarded registration of status bar items and the debug provider.
/// </summary>
public sealed class RustHost : IRustHost, IDisposable
{
    public const string ConfigSection = "awacode.rust";
    public const int MaxLogEntries = 600;
    /// <summary>Prefix of setting overrides persisted in workspace/global state.</summary>
    public const string StateConfigPrefix = "awacode.rust.override.";

    private readonly List<string> logs = [];
    private readonly List<IDisposable> owned = [];
    private readonly OutputChannel? output;

    public RustHost(ExtensionContext context)
    {
        Context = context;
        try
        {
            output = context.Window.CreateOutputChannel("AwA Rust");
            Capabilities.OutputChannel = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            output = null;
        }
    }

    public ExtensionContext Context { get; }
    public HostCapabilities Capabilities { get; } = new();
    public bool IsWorkspaceTrusted => Context.Workspace.IsTrusted;

    public IReadOnlyList<string> Logs
    {
        get { lock (logs) return [.. logs]; }
    }

    public void Log(string message)
    {
        string line = $"[AwA Rust] {message}";
        lock (logs)
        {
            logs.Add(line);
            if (logs.Count > MaxLogEntries)
                logs.RemoveAt(0);
        }
        try
        {
            output?.AppendLine(line);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // The log buffer keeps the line.
        }
    }

    public async Task NotifyAsync(NotifyLevel level, string message)
    {
        Log($"[{level.ToString().ToUpperInvariant()}] {message}");
        try
        {
            switch (level)
            {
                case NotifyLevel.Error: await Context.Window.ShowErrorMessageAsync(message); break;
                case NotifyLevel.Warning: await Context.Window.ShowWarningMessageAsync(message); break;
                default: await Context.Window.ShowInformationMessageAsync(message); break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // AwA.Code may be closing; the log buffer preserves the message.
        }
    }

    /// <summary><c>readConfigOrState</c>: state override first, then the <c>awacode.rust.*</c> configuration value.</summary>
    public JsonElement? ReadConfigOrState(string key, SettingScope scope)
    {
        var store = scope == SettingScope.Global ? Context.GlobalState : Context.WorkspaceState;
        if (store.Get(StateConfigPrefix + key) is { } overridden)
            return Js.ToElement(overridden);
        return Context.Workspace.TryGetSetting($"{ConfigSection}.{key}", out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;
    }

    public RustExtensionSettings GetSettings() => RustExtensionSettings.Read(ReadConfigOrState);

    public IReadOnlyList<string> GetWorkspaceRoots()
    {
        var roots = new List<string>();
        foreach (var folder in Context.Workspace.Folders)
        {
            string path = folder.Uri.IsFile ? folder.Uri.LocalPath : folder.Uri.AbsolutePath;
            path = Path.TrimEndingDirectorySeparator(path);
            if (path.Length > 0 && !roots.Contains(path, StringComparer.Ordinal))
                roots.Add(path);
        }
        return roots;
    }

    public string? ActiveEditorFileName => Context.Window.ActiveTextEditor?.Document.FileName;

    public async Task<ActiveRustDocument?> GetActiveDocumentAsync(string? target, CancellationToken cancellation)
    {
        var window = Context.Window;
        if (!string.IsNullOrEmpty(target))
        {
            foreach (var doc in Context.Workspace.TextDocuments)
            {
                if (doc.Uri.AbsoluteUri == target || doc.Uri.ToString() == target || doc.FileName == target ||
                    (doc.Uri.IsFile && string.Equals(doc.Uri.LocalPath, target, StringComparison.Ordinal)))
                {
                    var active = window.ActiveTextEditor;
                    bool isActive = active is not null && active.Document.Uri == doc.Uri;
                    return new ActiveRustDocument(new MirroredDocument(doc), isActive ? active!.Selection.Active.Line : null);
                }
            }
            try
            {
                var uri = target.Contains("://", StringComparison.Ordinal) ? new Uri(target) : new Uri(Path.GetFullPath(target));
                var opened = await Context.Workspace.OpenTextDocumentAsync(uri, cancellation);
                return new ActiveRustDocument(new MirroredDocument(opened), null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return null;
            }
        }

        if (window.ActiveTextEditor is { } editor)
            return new ActiveRustDocument(new MirroredDocument(editor.Document), editor.Selection.Active.Line);

        var firstRust = Context.Workspace.TextDocuments.FirstOrDefault(
            static d => d.LanguageId == "rust" || d.FileName.EndsWith(".rs", StringComparison.Ordinal));
        return firstRust is null ? null : new ActiveRustDocument(new MirroredDocument(firstRust), null);
    }

    public async Task<bool> ApplyFullDocumentEditAsync(IRustDocument document, string newText, CancellationToken cancellation)
    {
        if (document.GetText() == newText)
            return true;
        if (document is not MirroredDocument { Document: var doc })
            return false;
        int lastLine = Math.Max(0, doc.LineCount - 1);
        var end = new Position(lastLine, doc.LineAt(lastLine).Text.Length);
        var edit = new WorkspaceEdit();
        edit.Replace(doc.Uri, new TextRange(new Position(0, 0), end), newText);
        try
        {
            return await Context.Workspace.ApplyEditAsync(edit, cancellation);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"applyEdit failed for {doc.FileName}: {ex.Message}");
            return false;
        }
    }

    public async Task<OpenFileResult> OpenAndShowFileAsync(string filePath, int? line, CancellationToken cancellation)
    {
        Uri uri;
        try
        {
            uri = new Uri(Path.GetFullPath(filePath));
        }
        catch (Exception ex) when (ex is ArgumentException or UriFormatException or NotSupportedException or PathTooLongException)
        {
            return new OpenFileResult(false, false, null);
        }

        try
        {
            var options = line is >= 1
                ? new ShowTextDocumentOptions { Selection = new TextRange(new Position(line.Value - 1, 0), new Position(line.Value - 1, 0)) }
                : null;
            await Context.Window.ShowTextDocumentAsync(uri, options, cancellation);
            return new OpenFileResult(true, true, uri.AbsoluteUri);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            try
            {
                await Context.Workspace.OpenTextDocumentAsync(uri, cancellation);
                return new OpenFileResult(true, false, uri.AbsoluteUri);
            }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                Log($"Could not open {filePath}: {ex.Message}");
                return new OpenFileResult(false, false, null);
            }
        }
    }

    public IStatusBarItemView? CreateStatusBarItem(string id, double priority)
    {
        try
        {
            var item = Context.Window.CreateStatusBarItem(id, StatusBarAlignment.Left, priority);
            Capabilities.StatusBar = true;
            owned.Add(item);
            return new StatusBarItemView(item);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log($"Status bar unavailable: {ex.Message}");
            return null;
        }
    }

    /// <summary><c>safeRegisterDebugConfigurationProvider</c>.</summary>
    public bool RegisterDebugConfigurationProvider(string debugType, DebugConfigurationProvider provider)
    {
        try
        {
            owned.Add(Context.Debug.RegisterDebugConfigurationProvider(debugType, provider));
            Capabilities.DebugProvider = true;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log($"Debug provider {debugType} unavailable: {ex.Message}");
            return false;
        }
    }

    public IDisposable? RegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider)
    {
        try
        {
            var reg = Context.Languages.RegisterCodeLensProvider(selector, provider);
            owned.Add(reg);
            return reg;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Log($"CodeLens provider unavailable: {ex.Message}");
            return null;
        }
    }

    public IRustTreeView? CreateTreeView<T>(string viewId, TreeDataProvider<T> provider, TreeViewOptions? options = null) where T : notnull
    {
        try
        {
            var view = new TreeViewAdapter<T>(Context.Window.CreateTreeView(viewId, provider, options));
            owned.Add(view);
            return view;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Log($"TreeView {viewId} unavailable: {ex.Message}");
            return null;
        }
    }

    public Task<IDisposable> RegisterLanguageServerAsync(LanguageServerOptions options, CancellationToken cancellation) =>
        Context.Languages.RegisterLanguageServerAsync(options, cancellation);

    public async Task<bool> StartDebuggingAsync(JsonObject configuration, CancellationToken cancellation)
    {
        try
        {
            return await Context.Debug.StartDebuggingAsync(configuration).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"StartDebugging failed: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        foreach (var d in owned)
        {
            try { d.Dispose(); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
        }
        owned.Clear();
        try { output?.Dispose(); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
    }

    private sealed class MirroredDocument(TextDocument document) : IRustDocument
    {
        public TextDocument Document { get; } = document;
        public string FileName => Document.FileName;
        public string LanguageId => Document.LanguageId;
        public string GetText() => Document.GetText();
    }

    private sealed class StatusBarItemView(StatusBarItem item) : IStatusBarItemView
    {
        public string Text { get => item.Text; set => item.Text = value; }
        public string? Tooltip { get => item.Tooltip; set => item.Tooltip = value; }
        public string? Command { get => item.Command; set => item.Command = value; }
        public string? BackgroundColor { get => item.BackgroundColor; set => item.BackgroundColor = value; }
        public void Show() => item.Show();
        public void Dispose() => item.Dispose();
    }

    private sealed class TreeViewAdapter<T>(TreeView<T> inner) : IRustTreeView where T : notnull
    {
        public string ViewId => inner.ViewId;
        public string? Message { get => inner.Message; set => inner.Message = value; }
        public void Refresh() => inner.Refresh();
        public void Dispose() => inner.Dispose();
    }
}
