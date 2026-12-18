using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaPython;

/// <summary>An open document plus the editor showing it, when it is the active one.</summary>
public sealed record ActiveDocument(TextDocument Document, TextEditor? Editor);

/// <summary>Result of <see cref="PythonHost.OpenAndShowFileAsync"/>.</summary>
public sealed record OpenFileResult(bool Opened, bool Shown, string? Uri);

/// <summary>Result of <see cref="PythonHost.UpdateSettingAsync"/>.</summary>
public sealed record SettingUpdateResult(bool PersistedViaConfig, bool PersistedViaState);

/// <summary>
/// Host services shared by every module (port of <c>HostRuntime</c> from host/vscodeSafe.ts): logging to the
/// "AwA Python &amp; Pytest" output channel, notifications, settings with workspace-state overrides, workspace roots,
/// document helpers and guarded registration of status bar / tree view / debug features. Used from the extension thread.
/// </summary>
public sealed class PythonHost : IPythonRuntime, IDisposable
{
    public const string ConfigSection = "awacode.python";
    public const string OutputChannelName = "AwA Python & Pytest";
    public const int MaxLogEntries = 600;
    /// <summary>Prefix of settings persisted in global/workspace state.</summary>
    public const string StateConfigPrefix = "awacode.python.override.";

    private readonly List<string> logs = [];
    private readonly List<IDisposable> owned = [];
    private readonly OutputChannel? output;

    public PythonHost(ExtensionContext context)
    {
        Context = context;
        WorkspaceStore = new MementoStateStore(context.WorkspaceState);
        GlobalStore = new MementoStateStore(context.GlobalState);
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

    public ExtensionContext Context { get; }
    public ExtensionWindow Window => Context.Window;
    public ExtensionWorkspace Workspace => Context.Workspace;
    public ExtensionDebug Debug => Context.Debug;
    public ExtensionLanguages Languages => Context.Languages;
    public CommandRegistry Commands => Context.Commands;
    public IStateStore WorkspaceStore { get; }
    public IStateStore GlobalStore { get; }
    public HostCapabilities Capabilities { get; } = new();

    public IReadOnlyList<string> Logs
    {
        get { lock (logs) return [.. logs]; }
    }

    public string? ActiveEditorFileName => Window.ActiveTextEditor?.Document.FileName;

    /// <summary>Thread-safe log line (also mirrored to the output channel).</summary>
    public void Log(string message)
    {
        string line = $"[AwA Python] {message}";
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
    /// <c>outputChannel.show(true)</c>. The SDK's <see cref="OutputChannel"/> has no reveal call, so this asks the
    /// workbench to open the Output panel; false when there is no channel or AwA.Code rejected the command.
    /// </summary>
    public async Task<bool> ShowOutputAsync()
    {
        if (output is null)
            return false;
        try
        {
            await Commands.ExecuteAsync("workbench.action.output.toggleOutput");
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Logs and shows a notification. Never throws (notifications are fire-and-forget UI).</summary>
    public async Task NotifyAsync(NotifyLevel level, string message)
    {
        Log($"[{level.ToString().ToUpperInvariant()}] {message}");
        try
        {
            switch (level)
            {
                case NotifyLevel.Error: await Window.ShowErrorMessageAsync(message); break;
                case NotifyLevel.Warning: await Window.ShowWarningMessageAsync(message); break;
                default: await Window.ShowInformationMessageAsync(message); break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Minimal hosts may not implement messages; the log buffer preserves the message.
        }
    }

    // ---------------------------------------------------------------- settings

    /// <summary>Reads <c>awacode.python.&lt;key&gt;</c>: state override first, then configuration (null when unset).</summary>
    public JsonElement? ReadConfigOrState(string key, SettingScope scope = SettingScope.Workspace)
    {
        var store = scope == SettingScope.Global ? GlobalStore : WorkspaceStore;
        if (store.Get(StateConfigPrefix + key) is { } overridden)
        {
            using var doc = JsonDocument.Parse(overridden.ToJsonString());
            return doc.RootElement.Clone();
        }
        return Workspace.TryGetSetting($"{ConfigSection}.{key}", out var value) && value.ValueKind != JsonValueKind.Null
            ? value.Clone()
            : null;
    }

    public PythonExtensionSettings GetSettings() => SettingsReader.Build(ReadConfigOrState);

    /// <summary>
    /// Persists a setting override in workspace/global state (AwA.Code's native protocol has no configuration write;
    /// the Node build also tried <c>WorkspaceConfiguration.update</c>).
    /// </summary>
    public async Task<SettingUpdateResult> UpdateSettingAsync(string key, JsonNode? value, SettingScope scope = SettingScope.Workspace)
    {
        var store = scope == SettingScope.Global ? GlobalStore : WorkspaceStore;
        try
        {
            await store.UpdateAsync(StateConfigPrefix + key, value);
            return new SettingUpdateResult(PersistedViaConfig: false, PersistedViaState: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"Could not persist setting {key}: {ex.Message}");
            return new SettingUpdateResult(false, false);
        }
    }

    // ---------------------------------------------------------------- workspace and documents

    public IReadOnlyList<string> GetWorkspaceRoots()
    {
        var roots = new List<string>();
        foreach (var folder in Workspace.Folders)
        {
            string path = folder.Uri.IsFile ? folder.Uri.LocalPath : folder.Uri.AbsolutePath;
            path = Path.TrimEndingDirectorySeparator(path);
            if (path.Length > 0 && !roots.Contains(path, StringComparer.Ordinal))
                roots.Add(path);
        }
        return roots;
    }

    /// <summary>
    /// The document a command acts on: <paramref name="target"/> (uri or path; opened when needed), else the active
    /// editor, else the first open Python document.
    /// </summary>
    public async Task<ActiveDocument?> GetActiveDocumentAsync(string? target = null)
    {
        if (!string.IsNullOrEmpty(target))
        {
            foreach (var doc in Workspace.TextDocuments)
            {
                if (doc.Uri.AbsoluteUri == target || doc.Uri.ToString() == target || doc.FileName == target ||
                    (doc.Uri.IsFile && string.Equals(doc.Uri.LocalPath, target, StringComparison.Ordinal)))
                {
                    var active = Window.ActiveTextEditor;
                    return new ActiveDocument(doc, active is not null && active.Document.Uri == doc.Uri ? active : null);
                }
            }
            try
            {
                Uri uri;
                if (target.Contains("://", StringComparison.Ordinal))
                    uri = new Uri(target);
                else if (Path.IsPathFullyQualified(target))
                    uri = new Uri(Path.GetFullPath(target));
                else if (GetWorkspaceRoots() is { Count: > 0 } roots)
                    uri = new Uri(FileSystem.ResolveAgainst(roots[0], target));
                else
                    return null;
                var opened = await Workspace.OpenTextDocumentAsync(uri);
                return new ActiveDocument(opened, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return null;
            }
        }

        if (Window.ActiveTextEditor is { } editor)
            return new ActiveDocument(editor.Document, editor);

        var firstPython = Workspace.TextDocuments.FirstOrDefault(static d => d.LanguageId == "python");
        return firstPython is null ? null : new ActiveDocument(firstPython, null);
    }

    /// <summary>Replaces the whole document text with <paramref name="newText"/> (no-op when unchanged).</summary>
    public async Task<bool> ApplyFullDocumentEditAsync(TextDocument document, string newText)
    {
        if (document.GetText() == newText)
            return true;
        int lastLine = Math.Max(0, document.LineCount - 1);
        var end = new Position(lastLine, document.LineCount == 0 ? 0 : document.LineAt(lastLine).Text.Length);
        var edit = new WorkspaceEdit();
        edit.Replace(document.Uri, new TextRange(new Position(0, 0), end), newText);
        try
        {
            return await Workspace.ApplyEditAsync(edit);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"applyEdit failed for {document.FileName}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Opens <paramref name="filePath"/> and reveals it; <paramref name="line"/> is 1-based.</summary>
    public async Task<OpenFileResult> OpenAndShowFileAsync(string filePath, int? line = null)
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
            await Workspace.OpenTextDocumentAsync(uri);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"Could not open {filePath}: {ex.Message}");
            return new OpenFileResult(false, false, null);
        }

        try
        {
            var options = line is >= 1
                ? new ShowTextDocumentOptions { Selection = new TextRange(new Position(line.Value - 1, 0), new Position(line.Value - 1, 0)) }
                : null;
            await Window.ShowTextDocumentAsync(uri, options);
            return new OpenFileResult(true, true, uri.AbsoluteUri);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new OpenFileResult(true, false, uri.AbsoluteUri);
        }
    }

    // ---------------------------------------------------------------- guarded registrations

    public StatusBarItem? CreateStatusBarItem(string id, StatusBarAlignment alignment = StatusBarAlignment.Left, double? priority = null)
    {
        try
        {
            var item = Window.CreateStatusBarItem(id, alignment, priority);
            Capabilities.StatusBar = true;
            owned.Add(item);
            return item;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log($"Status bar unavailable: {ex.Message}");
            return null;
        }
    }

    public TreeView<T>? RegisterTreeView<T>(string viewId, TreeDataProvider<T> provider, bool showCollapseAll = true) where T : notnull
    {
        try
        {
            var view = Window.CreateTreeView(viewId, provider, new TreeViewOptions { ShowCollapseAll = showCollapseAll });
            Capabilities.TreeViews = true;
            owned.Add(view);
            return view;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log($"Tree view {viewId} unavailable: {ex.Message}");
            return null;
        }
    }

    public IDisposable? RegisterDebugConfigurationProvider(string debugType, DebugConfigurationProvider provider)
    {
        try
        {
            var registration = Debug.RegisterDebugConfigurationProvider(debugType, provider);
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

    public ProviderRegistration? RegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider)
    {
        try
        {
            var registration = Languages.RegisterCodeLensProvider(selector, provider);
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

    /// <summary>Starts a debug session in the first workspace folder; false when AwA.Code refused.</summary>
    public async Task<bool> StartDebuggingAsync(JsonObject configuration)
    {
        try
        {
            return await Debug.StartDebuggingAsync(configuration, Workspace.Folders.FirstOrDefault());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"startDebugging failed: {ex.Message}");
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
}

/// <summary>Builds <see cref="PythonExtensionSettings"/> from raw values (TS <c>getSettings</c> coercions).</summary>
public static class SettingsReader
{
    public static PythonExtensionSettings Build(Func<string, SettingScope, JsonElement?> read)
    {
        string Str(string key, string fallback, SettingScope scope = SettingScope.Workspace) =>
            read(key, scope) is { ValueKind: JsonValueKind.String } e ? e.GetString() ?? fallback : fallback;

        // Boolean(readConfigOrState(key, default)): JS truthiness of the stored value.
        bool Bool(string key, bool fallback) => read(key, SettingScope.Workspace) switch
        {
            null => fallback,
            { ValueKind: JsonValueKind.True } => true,
            { ValueKind: JsonValueKind.False } => false,
            { ValueKind: JsonValueKind.String } s => s.GetString()!.Length > 0,
            { ValueKind: JsonValueKind.Number } n => n.TryGetDouble(out var d) && d != 0 && !double.IsNaN(d),
            { ValueKind: JsonValueKind.Object or JsonValueKind.Array } => true,
            _ => false,
        };

        string rawCheck = Str("analysis.typeCheckingMode", "basic");
        string rawDiag = Str("analysis.diagnosticMode", "openFilesOnly");
        string rawFmt = Str("formatting.provider", "ruff");
        string rawCallArgs = Str("inlayHints.callArgumentNames", "partial");

        var pytestArgs = new List<string>();
        if (read("testing.pytestArgs", SettingScope.Workspace) is { ValueKind: JsonValueKind.Array } arr)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                    pytestArgs.Add(item.GetString()!);
            }
        }

        return new PythonExtensionSettings
        {
            DefaultInterpreterPath = Str("defaultInterpreterPath", "python3"),
            TypeCheckingMode = rawCheck is "off" or "standard" or "strict" ? rawCheck : "basic",
            AutoImportCompletions = Bool("analysis.autoImportCompletions", true),
            DiagnosticMode = rawDiag == "workspace" ? "workspace" : "openFilesOnly",
            PytestEnabled = Bool("testing.pytestEnabled", true),
            UnittestEnabled = Bool("testing.unittestEnabled", false),
            PytestArgs = pytestArgs,
            TestingCwd = Str("testing.cwd", ""),
            FormattingProvider = rawFmt is "black" or "autopep8" or "none" ? rawFmt : "ruff",
            InlayHints = new PythonInlayHintSettings
            {
                VariableTypes = Bool("inlayHints.variableTypes", true),
                FunctionReturnTypes = Bool("inlayHints.functionReturnTypes", true),
                CallArgumentNames = rawCallArgs is "off" or "all" ? rawCallArgs : "partial",
                PytestParameters = Bool("inlayHints.pytestParameters", true),
            },
            ServerPath = Str("server.path", "", SettingScope.Global),
        };
    }
}
