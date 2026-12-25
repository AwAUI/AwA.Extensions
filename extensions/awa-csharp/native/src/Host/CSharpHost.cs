using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>An open document plus the editor showing it, when it is the active one.</summary>
public sealed record ActiveDocument(TextDocument Document, TextEditor? Editor);

/// <summary>Result of <see cref="CSharpHost.OpenAndShowFileAsync"/>.</summary>
public sealed record OpenFileResult(bool Opened, bool Shown, string? Uri);

/// <summary>Result of <see cref="CSharpHost.UpdateSettingAsync"/>.</summary>
public sealed record SettingUpdateResult(bool PersistedViaConfig, bool PersistedViaState);

/// <summary>
/// Host services shared by every module (port of <c>HostRuntime</c> from host/vscodeSafe.ts): logging to the
/// "AwA C# (.NET &amp; Roslyn)" output channel, notifications, settings with workspace-state overrides, workspace
/// roots, document helpers and guarded registration of status bar / tree view / CodeLens / debug features.
/// All members are used from the extension thread.
/// </summary>
public sealed class CSharpHost : IDisposable
{
    public const string ConfigSection = "awacode.csharp";
    public const int MaxLogEntries = 600;
    /// <summary>Prefix of settings persisted in global/workspace state (AwA.Code has no configuration write API).</summary>
    public const string StateConfigPrefix = "awacode.csharp.override.";

    private readonly List<string> logs = [];
    private readonly List<IDisposable> owned = [];
    private readonly OutputChannel? output;

    public CSharpHost(ExtensionContext context)
    {
        Context = context;
        WorkspaceStore = new MementoStateStore(context.WorkspaceState);
        GlobalStore = new MementoStateStore(context.GlobalState);
        try
        {
            output = context.Window.CreateOutputChannel("AwA C# (.NET & Roslyn)");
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
    public ExtensionLanguages Languages => Context.Languages;
    public ExtensionDebug Debug => Context.Debug;
    public CommandRegistry Commands => Context.Commands;
    public Memento WorkspaceState => Context.WorkspaceState;
    public Memento GlobalState => Context.GlobalState;
    /// <summary><see cref="WorkspaceState"/> as an <see cref="IStateStore"/> (what the workspace model persists to).</summary>
    public IStateStore WorkspaceStore { get; private set; } = null!;
    public IStateStore GlobalStore { get; private set; } = null!;
    public HostCapabilities Capabilities { get; } = new();
    public IReadOnlyList<string> Logs
    {
        get { lock (logs) return [.. logs]; }
    }

    /// <summary>Thread-safe: background process readers (hot reload, test runs) log from pool threads.</summary>
    public void Log(string message)
    {
        string line = $"[AwA C#] {message}";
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

    /// <summary>Streams raw child process output to the output channel. Thread-safe.</summary>
    public void AppendOutput(string text)
    {
        try
        {
            output?.Append(text);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // The caller still has the captured output.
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
            // AwA.Code may be closing; the log buffer preserves the message.
        }
    }

    public Task NotifyAsync(string message) => NotifyAsync(NotifyLevel.Info, message);

    // ---------------------------------------------------------------- settings

    /// <summary>Reads <c>awacode.csharp.&lt;key&gt;</c>: state override first, then configuration, then the default.</summary>
    public JsonElement? ReadConfigOrState(string key, SettingScope scope = SettingScope.Workspace)
    {
        var store = scope == SettingScope.Global ? GlobalState : WorkspaceState;
        if (store.Get(StateConfigPrefix + key) is { } overridden)
        {
            using var doc = JsonDocument.Parse(overridden.ToJsonString());
            return doc.RootElement.Clone();
        }
        return Workspace.TryGetSetting($"{ConfigSection}.{key}", out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;
    }

    public string ReadString(string key, string fallback, SettingScope scope = SettingScope.Workspace) =>
        ReadConfigOrState(key, scope) is { ValueKind: JsonValueKind.String } e ? e.GetString() ?? fallback : fallback;

    public bool ReadBool(string key, bool fallback, SettingScope scope = SettingScope.Workspace) =>
        ReadConfigOrState(key, scope) switch
        {
            { ValueKind: JsonValueKind.True } => true,
            { ValueKind: JsonValueKind.False } => false,
            _ => fallback,
        };

    public ExtensionSettings GetSettings()
    {
        string backend = ReadString("server.backend", "auto");
        string trace = ReadString("server.trace", "off");
        return new ExtensionSettings
        {
            ServerBackend = backend is "roslyn" or "csharp-ls" or "custom" ? backend : "auto",
            ServerPath = ReadString("server.path", "", SettingScope.Global),
            ServerTrace = trace is "messages" or "verbose" ? trace : "off",
            DefaultSolution = ReadString("defaultSolution", ""),
            StartupProject = ReadString("startupProject", ""),
            BuildConfiguration = ReadString("buildConfiguration", "Debug") == "Release" ? "Release" : "Debug",
            TargetFramework = ReadString("targetFramework", ""),
            UseFileScopedNamespaces = ReadBool("useFileScopedNamespaces", true),
            SortSystemUsingsFirst = ReadBool("sortSystemUsingsFirst", true),
            RemoveUnusedUsingsOnOrganize = ReadBool("removeUnusedUsingsOnOrganize", true),
            InsertXmlDocHeaders = ReadBool("insertXmlDocHeaders", true),
            GenerateNullChecksInConstructors = ReadBool("generateNullChecksInConstructors", true),
            EnableCodeLensReferences = ReadBool("enableCodeLensReferences", true),
            EnableTestCodeLens = ReadBool("testing.enableCodeLens", true),
            InlayHints = new InlayHintSettings
            {
                EnableInlayHintsForParameters = ReadBool("inlayHints.enableInlayHintsForParameters", ReadBool("enableInlayHintsForParameters", true)),
                EnableInlayHintsForLiteralParameters = ReadBool("inlayHints.enableInlayHintsForLiteralParameters", true),
                EnableInlayHintsForObjectCreationParameters = ReadBool("inlayHints.enableInlayHintsForObjectCreationParameters", true),
                EnableInlayHintsForTypes = ReadBool("inlayHints.enableInlayHintsForTypes", ReadBool("enableInlayHintsForTypes", true)),
                EnableInlayHintsForImplicitVariableTypes = ReadBool("inlayHints.enableInlayHintsForImplicitVariableTypes", true),
                EnableInlayHintsForLambdaParameterTypes = ReadBool("inlayHints.enableInlayHintsForLambdaParameterTypes", true),
            },
            EnableRoslynAnalyzers = ReadBool("enableRoslynAnalyzers", true),
            FormatOnSave = ReadBool("formatOnSave", false),
            DotnetPath = ReadString("dotnetPath", "", SettingScope.Global),
            NetcoredbgPath = ReadString("netcoredbgPath", "", SettingScope.Global),
            NugetSearchUrl = ReadString("nuget.searchUrl", ""),
            NugetFlatContainerUrl = ReadString("nuget.flatContainerUrl", ""),
            EnableNugetCodeLens = ReadBool("nuget.enableCodeLens", true),
        };
    }

    /// <summary>
    /// Persists a setting override in workspace/global state (AwA.Code's native protocol has no configuration
    /// write; the Node build tried <c>WorkspaceConfiguration.update</c> too, which AwA.Code rejects as well).
    /// </summary>
    public async Task<SettingUpdateResult> UpdateSettingAsync(string key, JsonNode? value, SettingScope scope = SettingScope.Workspace)
    {
        var store = scope == SettingScope.Global ? GlobalState : WorkspaceState;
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

    public Task<SettingUpdateResult> UpdateSettingAsync(string key, string value, SettingScope scope = SettingScope.Workspace) =>
        UpdateSettingAsync(key, JsonValue.Create(value), scope);

    // ---------------------------------------------------------------- workspace and documents

    public IReadOnlyList<string> GetWorkspaceRoots()
    {
        var roots = new List<string>();
        foreach (var folder in Workspace.Folders)
        {
            string path = folder.Uri.IsFile ? folder.Uri.LocalPath : folder.Uri.AbsolutePath;
            if (path.Length > 1)
                path = path.TrimEnd('/', '\\');
            if (path.Length > 0 && !roots.Contains(path, StringComparer.Ordinal))
                roots.Add(path);
        }
        return roots;
    }

    /// <summary>
    /// The document a command should act on: <paramref name="target"/> (uri or path; opened when needed), else the
    /// active editor, else the first open C# document.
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
                var uri = target.Contains("://", StringComparison.Ordinal) ? new Uri(target) : new Uri(Path.GetFullPath(target));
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

        var firstCSharp = Workspace.TextDocuments.FirstOrDefault(static d => d.LanguageId == "csharp");
        return firstCSharp is null ? null : new ActiveDocument(firstCSharp, null);
    }

    /// <summary>Replaces the whole document text with <paramref name="newText"/> (no-op when unchanged).</summary>
    public async Task<bool> ApplyFullDocumentEditAsync(TextDocument document, string newText)
    {
        if (document.GetText() == newText)
            return true;
        int lastLine = Math.Max(0, document.LineCount - 1);
        var end = new Position(lastLine, document.LineAt(lastLine).Text.Length);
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
            var options = line is >= 1
                ? new ShowTextDocumentOptions { Selection = new TextRange(new Position(line.Value - 1, 0), new Position(line.Value - 1, 0)) }
                : null;
            await Window.ShowTextDocumentAsync(uri, options);
            return new OpenFileResult(true, true, uri.AbsoluteUri);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            try
            {
                await Workspace.OpenTextDocumentAsync(uri);
                return new OpenFileResult(true, false, uri.AbsoluteUri);
            }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                Log($"Could not open {filePath}: {ex.Message}");
                return new OpenFileResult(false, false, null);
            }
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
            Log($"CodeLens unavailable: {ex.Message}");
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

    /// <summary>
    /// Registers a resolved C# stdio language server with AwA.Code's built-in LSP client.
    /// Caller owns disposal of the returned handle so it can unregister/replace servers on config or trust changes.
    /// </summary>
    public async Task<IDisposable?> RegisterLanguageServerAsync(
        CSharpLanguageServerLaunch launch,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(launch);
        try
        {
            var options = new LanguageServerOptions(launch.ServerId, ["csharp"], launch.Command)
            {
                Args = launch.Args,
                RootMarkers = launch.RootMarkers,
            };
            var registration = await Languages.RegisterLanguageServerAsync(options, cancellation).ConfigureAwait(false);
            Capabilities.LanguageServer = true;
            return registration;
        }
        catch (ExtensionProtocolException ex)
        {
            Log($"Language server '{launch.ServerId}' rejected: {ex.Message}");
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
        {
            Log($"Language server '{launch.ServerId}' unavailable: {ex.Message}");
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

    /// <summary>Runs another command (this extension's or AwA.Code's) and returns its JSON result.</summary>
    public async Task<JsonElement?> ExecuteCommandAsync(string command, params JsonNode?[] args)
    {
        try
        {
            return await Commands.ExecuteAsync(command, args);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"Command {command} failed: {ex.Message}");
            return null;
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
