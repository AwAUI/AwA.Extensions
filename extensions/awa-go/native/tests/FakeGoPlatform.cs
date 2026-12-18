using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaGo.Tests;

internal sealed class FakeDocument(string filePath, string text, string languageId) : IGoDocument
{
    public string Text { get; set; } = text;

    public int Version { get; set; } = 1;

    public string Uri => "file://" + filePath.Replace('\\', '/');

    public string FileName => filePath;

    public string LanguageId => languageId;

    public string GetText() => Text;
}

internal sealed class FakeStatusBarItem(string id, double priority) : IGoStatusBarItem
{
    public string Id => id;

    public double Priority => priority;

    public string Text { get; set; } = "";

    public string? Tooltip { get; set; }

    public string? Command { get; set; }

    public string? BackgroundColor { get; set; }

    public bool Visible { get; private set; }

    public void Show() => Visible = true;

    public void Dispose() => Visible = false;
}

internal sealed class FakeOutputChannel(string name) : IGoOutputChannel
{
    public string Name => name;

    public List<string> Lines { get; } = [];

    public bool Disposed { get; private set; }

    public void AppendLine(string value) => Lines.Add(value);

    public void Dispose() => Disposed = true;
}

internal sealed class FakeTreeView(string viewId) : IGoTreeView
{
    public string ViewId => viewId;

    public string? Message { get; set; }

    public int RefreshCount { get; private set; }

    public bool Disposed { get; private set; }

    public void Refresh() => RefreshCount++;

    public void Dispose() => Disposed = true;
}

/// <summary>
/// In-memory host (port of the TS tests' <c>createMockVsCodeHost</c>). <c>full</c> implements every optional API;
/// strict-minimal mimics a bridge where messages, output channels, status bar and debug registration all throw
/// "Unsupported MainThread RPC".
/// </summary>
internal sealed class FakeGoPlatform(bool full, string? workspaceRoot = null, IReadOnlyDictionary<string, JsonNode?>? config = null, bool trusted = true) : IGoPlatform
{
    private readonly Dictionary<string, FakeDocument> documents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonNode?> configValues = new(config ?? new Dictionary<string, JsonNode?>(), StringComparer.Ordinal);

    public Dictionary<string, GoCommandHandler> Commands { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, DebugConfigurationProvider> DebugProviders { get; } = new(StringComparer.Ordinal);

    public List<(IReadOnlyList<DocumentFilter> Selector, CodeLensProvider Provider)> CodeLensProviders { get; } = [];

    public Dictionary<string, FakeTreeView> TreeViews { get; } = new(StringComparer.Ordinal);

    public List<(LanguageServerOptions Options, bool Disposed)> LanguageServerRegistrations { get; } = [];

    public List<JsonObject> StartedDebugConfigurations { get; } = [];

    public List<FakeStatusBarItem> StatusBarItems { get; } = [];

    public List<FakeOutputChannel> OutputChannels { get; } = [];

    public List<(NotifyLevel Level, string Message)> Messages { get; } = [];

    public Dictionary<string, JsonNode?> WorkspaceState { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, JsonNode?> GlobalState { get; } = new(StringComparer.Ordinal);

    public int AppliedEditCount { get; private set; }

    public GoEditor? ActiveEditor { get; private set; }

    public IReadOnlyList<string> WorkspaceFolderPaths => workspaceRoot is null ? [] : [workspaceRoot];

    public bool IsWorkspaceTrusted { get; private set; } = trusted;

    public IReadOnlyList<IGoDocument> TextDocuments => [.. documents.Values];

    public event Action? ConfigurationChanged;

    public event Action? TrustGranted;

    public void GrantTrust()
    {
        if (IsWorkspaceTrusted) return;
        IsWorkspaceTrusted = true;
        TrustGranted?.Invoke();
    }

    public FakeDocument MakeDocument(string filePath, string content, string languageId = "go")
    {
        var doc = new FakeDocument(filePath, content, languageId);
        documents[doc.Uri] = doc;
        return doc;
    }

    public void SetActiveDocument(FakeDocument doc, int line = 0) => ActiveEditor = new GoEditor(doc, line);

    public void SetConfig(string key, JsonNode? value)
    {
        configValues[key] = value;
        ConfigurationChanged?.Invoke();
    }

    public JsonNode? GetState(SettingScope scope, string key) =>
        (scope == SettingScope.Global ? GlobalState : WorkspaceState).TryGetValue(key, out var v) ? v?.DeepClone() : null;

    public bool TryGetSetting(string key, out JsonElement value)
    {
        if (configValues.TryGetValue(key, out var node) && node is not null)
        {
            using var doc = JsonDocument.Parse(node.ToJsonString());
            value = doc.RootElement.Clone();
            return true;
        }
        value = default;
        return false;
    }

    public IDisposable RegisterCommand(string command, GoCommandHandler handler)
    {
        if (!Commands.TryAdd(command, handler))
            throw new InvalidOperationException($"Command '{command}' is already registered.");
        return new Disposable(() => Commands.Remove(command));
    }

    public IGoOutputChannel CreateOutputChannel(string name)
    {
        if (!full) throw new InvalidOperationException("[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadOutputService.$register");
        var channel = new FakeOutputChannel(name);
        OutputChannels.Add(channel);
        return channel;
    }

    public IGoStatusBarItem CreateStatusBarItem(string id, double priority)
    {
        if (!full) throw new InvalidOperationException("[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadStatusBar.$setEntry");
        var item = new FakeStatusBarItem(id, priority);
        StatusBarItems.Add(item);
        return item;
    }

    public IDisposable RegisterDebugConfigurationProvider(string debugType, DebugConfigurationProvider provider)
    {
        if (!full) throw new InvalidOperationException("[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadDebugService.$registerDebugConfigurationProvider");
        DebugProviders[debugType] = provider;
        return new Disposable(() => DebugProviders.Remove(debugType));
    }

    public IDisposable RegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider)
    {
        if (!full) throw new InvalidOperationException("[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadLanguageFeatures.$registerCodeLens");
        var entry = (selector, provider);
        CodeLensProviders.Add(entry);
        return new Disposable(() => CodeLensProviders.Remove(entry));
    }

    public IGoTreeView CreateTreeView<T>(string viewId, TreeDataProvider<T> provider, TreeViewOptions? options = null) where T : notnull
    {
        if (!full) throw new InvalidOperationException("[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadTreeViews.$register");
        var view = new FakeTreeView(viewId);
        TreeViews[viewId] = view;
        return view;
    }

    public Task<IDisposable> RegisterLanguageServerAsync(LanguageServerOptions options, CancellationToken cancellation)
    {
        if (!full) throw new InvalidOperationException("[AwA.Code Bridge] Unsupported MainThread RPC: registerLanguageServer");
        int index = LanguageServerRegistrations.Count;
        LanguageServerRegistrations.Add((options, false));
        return Task.FromResult<IDisposable>(new Disposable(() =>
        {
            var cur = LanguageServerRegistrations[index];
            LanguageServerRegistrations[index] = (cur.Options, true);
        }));
    }

    public Task<bool> StartDebuggingAsync(JsonObject configuration, CancellationToken cancellation)
    {
        if (!full) return Task.FromResult(false);
        StartedDebugConfigurations.Add((JsonObject)configuration.DeepClone());
        return Task.FromResult(true);
    }

    public Task ShowMessageAsync(NotifyLevel level, string message)
    {
        if (!full) throw new InvalidOperationException("[AwA.Code Bridge] Unsupported MainThread RPC: MainThreadMessageService.$showMessage");
        Messages.Add((level, message));
        return Task.CompletedTask;
    }

    public Task<IGoDocument> OpenTextDocumentAsync(string target, CancellationToken cancellation)
    {
        string fsPath = target.StartsWith("file://", StringComparison.Ordinal) ? target["file://".Length..] : target;
        var key = "file://" + fsPath.Replace('\\', '/');
        if (documents.TryGetValue(key, out var existing))
            return Task.FromResult<IGoDocument>(existing);
        string content = File.Exists(fsPath) ? File.ReadAllText(fsPath) : "";
        string lang = fsPath.EndsWith(".go", StringComparison.Ordinal) ? "go" : fsPath.EndsWith("go.mod", StringComparison.Ordinal) ? "gomod" : "json";
        return Task.FromResult<IGoDocument>(MakeDocument(fsPath, content, lang));
    }

    public Task<bool> ApplyFullDocumentEditAsync(IGoDocument document, string newText, CancellationToken cancellation)
    {
        if (!documents.TryGetValue(document.Uri, out var doc))
            return Task.FromResult(false);
        doc.Text = newText;
        doc.Version++;
        AppliedEditCount++;
        return Task.FromResult(true);
    }

    public Task ShowTextDocumentAsync(IGoDocument document, int? line, CancellationToken cancellation)
    {
        ActiveEditor = new GoEditor(document, line ?? 0);
        return Task.CompletedTask;
    }

    /// <summary><c>vscode.commands.executeCommand(id, ...args)</c> with JSON round-tripped arguments.</summary>
    public async Task<JsonNode?> ExecuteAsync(string command, params JsonNode?[] args)
    {
        if (!Commands.TryGetValue(command, out var handler))
            throw new InvalidOperationException($"Unknown command: {command}");
        var array = new JsonArray();
        foreach (var a in args)
            array.Add(a?.DeepClone());
        using var doc = JsonDocument.Parse(array.ToJsonString());
        var elements = doc.RootElement.EnumerateArray().Select(static e => e.Clone()).ToList();
        var result = await handler(elements, CancellationToken.None);
        // Round-trip like the protocol does, so tests see exactly what AwA.Code would receive.
        return result is null ? null : JsonNode.Parse(result.ToJsonString());
    }
}

/// <summary>Temporary directory deleted on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir(string prefix) => Path = Directory.CreateTempSubdirectory(prefix).FullName.TrimEnd('/', '\\');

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
