using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaTypeScript;

/// <summary>
/// <see cref="ITypeScriptHost"/> on top of AwA.Code.Extensibility (port of <c>createHostRuntime</c> from
/// host/vscodeSafe.ts): logging to the "AwA TypeScript &amp; JavaScript" output channel, notifications, settings with
/// workspace/global state overrides, workspace roots, document helpers and guarded status bar / tree view registration.
/// </summary>
public sealed class TypeScriptHost : ITypeScriptHost, IDisposable
{
    public const int MaxLogEntries = 600;
    /// <summary>Prefix of settings persisted in workspace/global state (AwA.Code has no configuration write API).</summary>
    public const string StateConfigPrefix = "awacode.typescript.override.";
    public const string OutputChannelName = "AwA TypeScript & JavaScript";

    private static readonly HashSet<string> TsLanguageIds = new(StringComparer.Ordinal)
    {
        "typescript",
        "typescriptreact",
        "javascript",
        "javascriptreact",
    };

    private readonly ExtensionContext context;
    private readonly List<string> logs = [];
    private readonly List<IDisposable> owned = [];
    private readonly OutputChannel? output;

    public TypeScriptHost(ExtensionContext context)
    {
        this.context = context;
        try
        {
            output = context.Window.CreateOutputChannel(OutputChannelName);
            Capabilities.OutputChannel = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            output = null;
        }
    }

    public HostCapabilities Capabilities { get; } = new();

    public IReadOnlyList<string> Logs
    {
        get { lock (logs) return [.. logs]; }
    }

    public void Log(string message)
    {
        string line = $"[AwA TypeScript] {message}";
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

    /// <summary>
    /// The SDK's <see cref="OutputChannel"/> cannot reveal itself; the closest workbench command toggles the Output panel.
    /// </summary>
    public bool ShowOutput()
    {
        if (output is null)
            return false;
        _ = RunDetachedAsync(() => context.Commands.ExecuteAsync("workbench.action.output.toggleOutput"));
        return true;
    }

    public async Task NotifyAsync(NotifyLevel level, string message)
    {
        Log($"[{level.ToString().ToUpperInvariant()}] {message}");
        try
        {
            switch (level)
            {
                case NotifyLevel.Error: await context.Window.ShowErrorMessageAsync(message); break;
                case NotifyLevel.Warning: await context.Window.ShowWarningMessageAsync(message); break;
                default: await context.Window.ShowInformationMessageAsync(message); break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // AwA.Code may be closing; the log buffer preserves the message.
        }
    }

    // ---------------------------------------------------------------- settings

    /// <summary>Raw <c>awacode.typescript.&lt;key&gt;</c>: state override first, then configuration; null when unset.</summary>
    public JsonElement? ReadConfigOrState(string key, SettingScope scope)
    {
        var store = scope == SettingScope.Global ? context.GlobalState : context.WorkspaceState;
        if (store.Get(StateConfigPrefix + key) is { } overridden)
        {
            using var doc = JsonDocument.Parse(overridden.ToJsonString());
            return doc.RootElement.Clone();
        }
        return context.Workspace.TryGetSetting($"{TypeScriptExtensionSettings.ConfigSection}.{key}", out var value) &&
            value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? value
            : null;
    }

    public TypeScriptExtensionSettings GetSettings() => TypeScriptExtensionSettings.Resolve(ReadConfigOrState);

    /// <summary>
    /// Persists a setting override in workspace/global state. AwA.Code's native protocol has no configuration write, so
    /// <c>persistedViaConfig</c> is always false (the Node build's <c>WorkspaceConfiguration.update</c> path).
    /// </summary>
    public async Task<SettingUpdateResult> UpdateSettingAsync(string key, string value, SettingScope scope)
    {
        var store = scope == SettingScope.Global ? context.GlobalState : context.WorkspaceState;
        try
        {
            await store.UpdateAsync(StateConfigPrefix + key, JsonValue.Create(value));
            return new SettingUpdateResult(PersistedViaConfig: false, PersistedViaState: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log($"Could not persist setting {key}: {ex.Message}");
            return new SettingUpdateResult(false, false);
        }
    }

    // ---------------------------------------------------------------- workspace and documents

    public IReadOnlyList<string> GetWorkspaceRoots()
    {
        var roots = new List<string>();
        foreach (var folder in context.Workspace.Folders)
        {
            string path = folder.Uri.IsFile ? folder.Uri.LocalPath : folder.Uri.AbsolutePath;
            path = Path.TrimEndingDirectorySeparator(path);
            if (path.Length > 0 && !roots.Contains(path, StringComparer.Ordinal))
                roots.Add(path);
        }
        return roots;
    }

    public async Task<HostDocument?> GetActiveDocumentAsync(string? target, CancellationToken cancellation)
    {
        var active = context.Window.ActiveTextEditor;
        if (!string.IsNullOrEmpty(target))
        {
            foreach (var doc in context.Workspace.TextDocuments)
            {
                if (doc.Uri.AbsoluteUri == target || doc.Uri.ToString() == target || doc.FileName == target ||
                    (doc.Uri.IsFile && string.Equals(doc.Uri.LocalPath, target, StringComparison.Ordinal)))
                {
                    return ToHostDocument(doc, active is not null && active.Document.Uri == doc.Uri ? active : null);
                }
            }
            try
            {
                var uri = target.Contains("://", StringComparison.Ordinal) ? new Uri(target) : new Uri(Path.GetFullPath(target));
                var opened = await context.Workspace.OpenTextDocumentAsync(uri, cancellation);
                return ToHostDocument(opened, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return null;
            }
        }

        if (active is not null)
            return ToHostDocument(active.Document, active);

        var firstTs = context.Workspace.TextDocuments.FirstOrDefault(static d => TsLanguageIds.Contains(d.LanguageId));
        return firstTs is null ? null : ToHostDocument(firstTs, null);
    }

    private static HostDocument ToHostDocument(TextDocument doc, TextEditor? editor) =>
        new(doc.FileName, doc.Uri.AbsoluteUri, doc.LanguageId, doc.GetText(), editor?.Selection.Active.Line)
        {
            Native = doc,
        };

    public async Task<bool> ApplyFullDocumentEditAsync(HostDocument document, string newText, CancellationToken cancellation)
    {
        if (document.Native is not TextDocument doc)
            return false;
        if (doc.GetText() == newText)
            return true;
        int lastLine = Math.Max(0, doc.LineCount - 1);
        var end = new Position(lastLine, doc.LineAt(lastLine).Text.Length);
        var edit = new WorkspaceEdit();
        edit.Replace(doc.Uri, new TextRange(new Position(0, 0), end), newText);
        try
        {
            return await context.Workspace.ApplyEditAsync(edit, cancellation);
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
            await context.Workspace.OpenTextDocumentAsync(uri, cancellation);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"Could not open {filePath}: {ex.Message}");
            return new OpenFileResult(false, false, null);
        }

        bool shown;
        try
        {
            var options = line is >= 1
                ? new ShowTextDocumentOptions { Selection = new TextRange(new Position(line.Value - 1, 0), new Position(line.Value - 1, 0)) }
                : null;
            await context.Window.ShowTextDocumentAsync(uri, options, cancellation);
            shown = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            shown = false;
        }
        return new OpenFileResult(true, shown, uri.AbsoluteUri);
    }

    public async Task<int> ShowQuickPickAsync(IReadOnlyList<QuickPickItem> items, QuickPickOptions options, CancellationToken cancellation)
    {
        var picked = await context.Window.ShowQuickPickAsync(items, options, cancellation);
        if (picked is null) return -1;
        for (int i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], picked)) return i;
        }
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] == picked) return i;
        }
        return -1;
    }

    // ---------------------------------------------------------------- guarded registrations

    public IStatusItem? CreateStatusBarItem(string id, double priority)
    {
        try
        {
            var item = context.Window.CreateStatusBarItem(id, StatusBarAlignment.Left, priority);
            Capabilities.StatusBar = true;
            owned.Add(item);
            return new StatusItemAdapter(item);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log($"Status bar unavailable: {ex.Message}");
            return null;
        }
    }

    public Action? RegisterTreeView<T>(string viewId, TreeDataProvider<T> provider, bool showCollapseAll) where T : notnull
    {
        try
        {
            var view = context.Window.CreateTreeView(viewId, provider, new TreeViewOptions { ShowCollapseAll = showCollapseAll });
            Capabilities.TreeViews = true;
            owned.Add(view);
            return view.Refresh;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log($"Tree view {viewId} unavailable: {ex.Message}");
            return null;
        }
    }

    public void RegisterCommand(string command, TsCommandHandler handler)
    {
        context.Subscriptions.Add(context.Commands.Register(command, (args, cancellation) =>
        {
            // Request payload elements are only valid until the handler first awaits: clone them up front.
            var copy = new JsonElement[args.Count];
            for (int i = 0; i < args.Count; i++)
                copy[i] = args[i].Clone();
            return handler(copy, cancellation);
        }));
    }

    public void OnConfigurationChanged(Action handler)
    {
        context.Workspace.ConfigurationChanged += handler;
        context.Subscriptions.Add(new Disposable(() => context.Workspace.ConfigurationChanged -= handler));
    }

    public bool IsWorkspaceTrusted => context.Workspace.IsTrusted;

    public void OnTrustGranted(Action handler)
    {
        context.Workspace.TrustGranted += handler;
        context.Subscriptions.Add(new Disposable(() => context.Workspace.TrustGranted -= handler));
    }

    public string? ActiveEditorFileName => context.Window.ActiveTextEditor?.Document.FileName;

    public Task<IDisposable> RegisterLanguageServerAsync(LanguageServerOptions options, CancellationToken cancellation) =>
        context.Languages.RegisterLanguageServerAsync(options, cancellation);

    public IDisposable? RegisterDebugConfigurationProvider(string debugType, DebugConfigurationProvider provider)
    {
        try
        {
            var registration = context.Debug.RegisterDebugConfigurationProvider(debugType, provider);
            Capabilities.DebugProvider = true;
            owned.Add(registration);
            return registration;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log($"Debug provider {debugType} unavailable: {ex.Message}");
            return null;
        }
    }

    public async Task<bool> StartDebuggingAsync(JsonObject configuration, CancellationToken cancellation = default)
    {
        try
        {
            return await context.Debug.StartDebuggingAsync(configuration, context.Workspace.Folders.FirstOrDefault());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"startDebugging failed: {ex.Message}");
            return false;
        }
    }

    public IDisposable? RegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider)
    {
        try
        {
            var registration = context.Languages.RegisterCodeLensProvider(selector, provider);
            Capabilities.CodeLens = true;
            owned.Add(registration);
            return registration;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log($"CodeLens provider unavailable: {ex.Message}");
            return null;
        }
    }

    public void AddSubscription(IDisposable disposable) => context.Subscriptions.Add(disposable);

    private async Task RunDetachedAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            Log($"Background request failed: {ex.Message}");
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

    private sealed class StatusItemAdapter(StatusBarItem item) : IStatusItem
    {
        public string Text { get => item.Text; set => item.Text = value; }
        public string? Tooltip { get => item.Tooltip; set => item.Tooltip = value; }
        public string? Command { get => item.Command; set => item.Command = value; }
        public string? BackgroundColor { get => item.BackgroundColor; set => item.BackgroundColor = value; }
        public void Show() => item.Show();
        public void Dispose() => item.Dispose();
    }
}
