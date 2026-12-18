using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaTypeScript;

namespace AwaTypeScript.Tests;

/// <summary>
/// In-memory <see cref="ITypeScriptHost"/> mirroring the mock VS Code host of the former Node tests: "strict-minimal"
/// (no output channel, status bar or tree views; notifications unsupported) and "full" (everything available).
/// </summary>
internal sealed class FakeHost : ITypeScriptHost, IDisposable
{
    private readonly List<string> logs = [];
    private readonly List<IDisposable> subscriptions = [];
    private readonly List<Action> configListeners = [];
    private readonly List<Action> trustListeners = [];
    private readonly bool full;

    public FakeHost(string? workspaceRoot = null, bool full = false, bool trusted = true)
    {
        WorkspaceRoot = workspaceRoot;
        this.full = full;
        IsWorkspaceTrusted = trusted;
        Capabilities.OutputChannel = full;
    }

    public string? WorkspaceRoot { get; }
    public HostCapabilities Capabilities { get; } = new();
    public IReadOnlyList<string> Logs => logs;
    public Dictionary<string, TsCommandHandler> Commands { get; } = new(StringComparer.Ordinal);
    /// <summary>Configuration values by full key (e.g. <c>awacode.typescript.testRunner</c>).</summary>
    public Dictionary<string, JsonNode?> Config { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, JsonNode?> WorkspaceState { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, JsonNode?> GlobalState { get; } = new(StringComparer.Ordinal);
    public Queue<Func<IReadOnlyList<QuickPickItem>, int>> QuickPickResponses { get; } = new();
    public List<(QuickPickOptions Options, IReadOnlyList<QuickPickItem> Items)> QuickPicks { get; } = [];
    public List<(NotifyLevel Level, string Message)> Notifications { get; } = [];
    public List<FakeDocument> Documents { get; } = [];
    public FakeDocument? ActiveDocument { get; private set; }
    public int ActiveLine { get; private set; }
    public List<FakeStatusItem> StatusItems { get; } = [];
    public Dictionary<string, object> TreeViews { get; } = new(StringComparer.Ordinal);
    public int TreeRefreshCount { get; private set; }
    public List<string> OpenedFiles { get; } = [];
    public int AppliedEditCount { get; private set; }
    public int ShowOutputCount { get; private set; }
    public bool IsWorkspaceTrusted { get; private set; }
    public string? ActiveEditorFileName => ActiveDocument?.FileName;
    public List<LanguageServerOptions> RegisteredLanguageServers { get; } = [];
    public int DisposedLanguageServerCount { get; private set; }
    public bool RejectLanguageServer { get; set; }
    public Dictionary<string, DebugConfigurationProvider> DebugProviders { get; } = new(StringComparer.Ordinal);
    public List<JsonObject> StartedDebugConfigs { get; } = [];
    public List<(IReadOnlyList<DocumentFilter> Selector, CodeLensProvider Provider)> CodeLensProviders { get; } = [];

    public void Log(string message) => logs.Add($"[AwA TypeScript] {message}");

    public bool ShowOutput()
    {
        if (!full) return false;
        ShowOutputCount++;
        return true;
    }

    public Task NotifyAsync(NotifyLevel level, string message)
    {
        Log($"[{level.ToString().ToUpperInvariant()}] {message}");
        // Minimal hosts reject the message RPC; the log buffer retains the output.
        if (full) Notifications.Add((level, message));
        return Task.CompletedTask;
    }

    private JsonElement? Read(string key, SettingScope scope)
    {
        var state = scope == SettingScope.Global ? GlobalState : WorkspaceState;
        if (state.TryGetValue(TypeScriptHost.StateConfigPrefix + key, out var overridden) && overridden is not null)
            return JsonDocument.Parse(overridden.ToJsonString()).RootElement.Clone();
        return Config.TryGetValue($"{TypeScriptExtensionSettings.ConfigSection}.{key}", out var value) && value is not null
            ? JsonDocument.Parse(value.ToJsonString()).RootElement.Clone()
            : null;
    }

    public TypeScriptExtensionSettings GetSettings() => TypeScriptExtensionSettings.Resolve(Read);

    public Task<SettingUpdateResult> UpdateSettingAsync(string key, string value, SettingScope scope)
    {
        var state = scope == SettingScope.Global ? GlobalState : WorkspaceState;
        state[TypeScriptHost.StateConfigPrefix + key] = JsonValue.Create(value);
        // Like the minimal AwA.Code bridge, configuration writes are only accepted by the full host.
        if (full) Config[$"{TypeScriptExtensionSettings.ConfigSection}.{key}"] = JsonValue.Create(value);
        return Task.FromResult(new SettingUpdateResult(full, true));
    }

    public IReadOnlyList<string> GetWorkspaceRoots() => WorkspaceRoot is null ? [] : [WorkspaceRoot];

    public FakeDocument AddDocument(string filePath, string text, string languageId = "typescript")
    {
        var doc = new FakeDocument(filePath, text, languageId);
        Documents.Add(doc);
        return doc;
    }

    public void SetActive(FakeDocument doc, int line)
    {
        ActiveDocument = doc;
        ActiveLine = line;
    }

    private HostDocument ToHost(FakeDocument doc) =>
        new(doc.FileName, new Uri(doc.FileName).AbsoluteUri, doc.LanguageId, doc.Text, ReferenceEquals(doc, ActiveDocument) ? ActiveLine : null)
        {
            Native = doc,
        };

    public Task<HostDocument?> GetActiveDocumentAsync(string? target, CancellationToken cancellation)
    {
        if (!string.IsNullOrEmpty(target))
        {
            var found = Documents.FirstOrDefault(d => d.FileName == target || new Uri(d.FileName).AbsoluteUri == target);
            if (found is not null)
                return Task.FromResult<HostDocument?>(ToHost(found));
            string path = target.StartsWith("file://", StringComparison.Ordinal) ? new Uri(target).LocalPath : target;
            if (!File.Exists(path))
                return Task.FromResult<HostDocument?>(null);
            var opened = AddDocument(path, File.ReadAllText(path));
            return Task.FromResult<HostDocument?>(new HostDocument(opened.FileName, new Uri(path).AbsoluteUri, opened.LanguageId, opened.Text, null) { Native = opened });
        }
        if (ActiveDocument is not null)
            return Task.FromResult<HostDocument?>(ToHost(ActiveDocument));
        var firstTs = Documents.FirstOrDefault(static d => d.LanguageId is "typescript" or "typescriptreact" or "javascript" or "javascriptreact");
        return Task.FromResult(firstTs is null ? null : (HostDocument?)ToHost(firstTs));
    }

    public Task<bool> ApplyFullDocumentEditAsync(HostDocument document, string newText, CancellationToken cancellation)
    {
        if (document.Native is not FakeDocument doc || !Documents.Contains(doc))
            return Task.FromResult(false);
        if (doc.Text != newText)
        {
            doc.Text = newText;
            AppliedEditCount++;
        }
        return Task.FromResult(true);
    }

    public Task<OpenFileResult> OpenAndShowFileAsync(string filePath, int? line, CancellationToken cancellation)
    {
        if (!File.Exists(filePath))
            return Task.FromResult(new OpenFileResult(false, false, null));
        OpenedFiles.Add(filePath);
        var doc = Documents.FirstOrDefault(d => d.FileName == filePath) ?? AddDocument(filePath, File.ReadAllText(filePath), filePath.EndsWith(".json", StringComparison.Ordinal) ? "json" : "typescript");
        SetActive(doc, line is >= 1 ? line.Value - 1 : 0);
        return Task.FromResult(new OpenFileResult(true, true, new Uri(filePath).AbsoluteUri));
    }

    public Task<int> ShowQuickPickAsync(IReadOnlyList<QuickPickItem> items, QuickPickOptions options, CancellationToken cancellation)
    {
        QuickPicks.Add((options, items));
        if (QuickPickResponses.Count > 0)
            return Task.FromResult(QuickPickResponses.Dequeue()(items));
        return Task.FromResult(items.Count > 0 ? 0 : -1);
    }

    public IStatusItem? CreateStatusBarItem(string id, double priority)
    {
        if (!full) return null;
        var item = new FakeStatusItem(id, priority);
        StatusItems.Add(item);
        Capabilities.StatusBar = true;
        return item;
    }

    public Action? RegisterTreeView<T>(string viewId, TreeDataProvider<T> provider, bool showCollapseAll) where T : notnull
    {
        if (!full) return null;
        TreeViews[viewId] = provider;
        Capabilities.TreeViews = true;
        return () => TreeRefreshCount++;
    }

    public void RegisterCommand(string command, TsCommandHandler handler)
    {
        if (!Commands.TryAdd(command, handler))
            throw new InvalidOperationException($"Command '{command}' is already registered.");
    }

    public void OnConfigurationChanged(Action handler) => configListeners.Add(handler);

    public void FireConfigurationChanged()
    {
        foreach (var listener in configListeners.ToArray()) listener();
    }

    public void OnTrustGranted(Action handler) => trustListeners.Add(handler);

    public void FireTrustGranted()
    {
        IsWorkspaceTrusted = true;
        foreach (var listener in trustListeners.ToArray()) listener();
    }

    public Task<IDisposable> RegisterLanguageServerAsync(LanguageServerOptions options, CancellationToken cancellation)
    {
        if (RejectLanguageServer)
            throw new ExtensionProtocolException("LANGUAGE_SERVER_REJECTED", "Rejected by FakeHost");
        RegisteredLanguageServers.Add(options);
        return Task.FromResult<IDisposable>(new Disposable(() => DisposedLanguageServerCount++));
    }

    public IDisposable? RegisterDebugConfigurationProvider(string debugType, DebugConfigurationProvider provider)
    {
        if (!full) return null;
        DebugProviders[debugType] = provider;
        Capabilities.DebugProvider = true;
        return new Disposable(() => DebugProviders.Remove(debugType));
    }

    public Task<bool> StartDebuggingAsync(JsonObject configuration, CancellationToken cancellation = default)
    {
        StartedDebugConfigs.Add((JsonObject)configuration.DeepClone());
        return Task.FromResult(full);
    }

    public IDisposable? RegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider)
    {
        if (!full) return null;
        var entry = (selector, provider);
        CodeLensProviders.Add(entry);
        Capabilities.CodeLens = true;
        return new Disposable(() => CodeLensProviders.Remove(entry));
    }

    public void AddSubscription(IDisposable disposable) => subscriptions.Add(disposable);

    /// <summary>Runs a registered command with JSON arguments (what AwA.Code sends).</summary>
    public async Task<JsonNode?> ExecuteAsync(string command, params JsonNode?[] args)
    {
        if (!Commands.TryGetValue(command, out var handler))
            throw new InvalidOperationException($"Unknown command: {command}");
        var elements = args.Select(static a => a is null
            ? JsonDocument.Parse("null").RootElement.Clone()
            : JsonDocument.Parse(a.ToJsonString()).RootElement.Clone()).ToArray();
        return await handler(elements, CancellationToken.None);
    }

    public async Task<JsonObject> ExecuteObjectAsync(string command, params JsonNode?[] args) =>
        Assert.IsType<JsonObject>(await ExecuteAsync(command, args));

    public void Dispose()
    {
        for (int i = subscriptions.Count - 1; i >= 0; i--)
            subscriptions[i].Dispose();
        subscriptions.Clear();
        Commands.Clear();
    }
}

internal sealed class FakeDocument(string fileName, string text, string languageId)
{
    public string FileName { get; } = fileName;
    public string Text { get; set; } = text;
    public string LanguageId { get; } = languageId;
}

internal sealed class FakeStatusItem(string id, double priority) : IStatusItem
{
    public string Id { get; } = id;
    public double Priority { get; } = priority;
    public string Text { get; set; } = "";
    public string? Tooltip { get; set; }
    public string? Command { get; set; }
    public string? BackgroundColor { get; set; }
    public bool Visible { get; private set; }
    public bool Disposed { get; private set; }
    public void Show() => Visible = true;
    public void Dispose()
    {
        Visible = false;
        Disposed = true;
    }
}

/// <summary>Temporary directory removed on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir(string prefix)
    {
        Path = Directory.CreateTempSubdirectory(prefix).FullName.TrimEnd('/', '\\');
    }

    public string Path { get; }

    public string Write(string relative, string content)
    {
        string full = System.IO.Path.Join(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
