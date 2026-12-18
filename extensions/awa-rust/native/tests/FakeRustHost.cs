using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaRust;

namespace AwaRust.Tests;

/// <summary>In-memory <see cref="IRustDocument"/> (the TS tests' mock <c>makeDocument</c>).</summary>
public sealed class FakeDocument(string fileName, string text, string languageId = "rust") : IRustDocument
{
    public string FileName { get; } = fileName;
    public string LanguageId { get; } = languageId;
    public string Text { get; set; } = text;
    public int Version { get; private set; } = 1;
    public string GetText() => Text;

    public void SetText(string next)
    {
        Text = next;
        Version++;
    }
}

public sealed class FakeStatusBarItem(string id, double priority) : IStatusBarItemView
{
    public string Id { get; } = id;
    public double Priority { get; } = priority;
    public string Text { get; set; } = "";
    public string? Tooltip { get; set; }
    public string? Command { get; set; }
    public string? BackgroundColor { get; set; }
    public bool Visible { get; private set; }
    public void Show() => Visible = true;
    public void Dispose() => Visible = false;
}

public sealed class FakeRustTreeView(string viewId) : IRustTreeView
{
    public string ViewId { get; } = viewId;
    public string? Message { get; set; }
    public int RefreshCount { get; private set; }
    public bool Disposed { get; private set; }
    public void Refresh() => RefreshCount++;
    public void Dispose() => Disposed = true;
}

/// <summary>
/// Port of the TS tests' <c>createMockVsCodeHost</c>: <c>strictMinimal</c> mimics a host where optional UI (status bar,
/// output channel, notifications) is unavailable; full mode records status bar items and notifications.
/// </summary>
public sealed class FakeRustHost(string? workspaceRoot = null, bool strictMinimal = true, bool trusted = true) : IRustHost
{
    private readonly List<string> logs = [];
    private FakeDocument? activeDocument;
    private int activeLine;

    public Dictionary<string, JsonElement> Config { get; } = new(StringComparer.Ordinal);
    public List<FakeDocument> OpenDocuments { get; } = [];
    public List<FakeStatusBarItem> CreatedStatusBarItems { get; } = [];
    public List<(NotifyLevel Level, string Message)> Notifications { get; } = [];
    public List<string> OpenedFiles { get; } = [];
    public List<(IReadOnlyList<DocumentFilter> Selector, CodeLensProvider Provider)> CodeLensProviders { get; } = [];
    public Dictionary<string, FakeRustTreeView> TreeViews { get; } = new(StringComparer.Ordinal);
    public List<(LanguageServerOptions Options, bool Disposed)> LanguageServerRegistrations { get; } = [];
    public List<JsonObject> StartedDebugConfigurations { get; } = [];
    public int AppliedEditCount { get; private set; }

    public HostCapabilities Capabilities { get; } = new() { OutputChannel = !strictMinimal };
    public bool IsWorkspaceTrusted { get; set; } = trusted;
    public IReadOnlyList<string> Logs => logs;

    public void SetConfig(string key, string json)
    {
        using var doc = JsonDocument.Parse(json);
        Config[key] = doc.RootElement.Clone();
    }

    public FakeDocument MakeDocument(string filePath, string content, string languageId = "rust")
    {
        var doc = new FakeDocument(filePath, content, languageId);
        OpenDocuments.RemoveAll(d => d.FileName == filePath);
        OpenDocuments.Add(doc);
        return doc;
    }

    public void SetActiveDocument(FakeDocument doc, int line = 0)
    {
        activeDocument = doc;
        activeLine = line;
    }

    public void Log(string message) => logs.Add($"[AwA Rust] {message}");

    public Task NotifyAsync(NotifyLevel level, string message)
    {
        Log($"[{level.ToString().ToUpperInvariant()}] {message}");
        // In strict-minimal mode the message service is unavailable; the log buffer keeps the message.
        if (!strictMinimal) Notifications.Add((level, message));
        return Task.CompletedTask;
    }

    public RustExtensionSettings GetSettings() =>
        RustExtensionSettings.Read((key, _) => Config.TryGetValue($"awacode.rust.{key}", out var v) ? v : null);

    public IReadOnlyList<string> GetWorkspaceRoots() => workspaceRoot is null ? [] : [workspaceRoot];

    public string? ActiveEditorFileName => activeDocument?.FileName;

    public Task<ActiveRustDocument?> GetActiveDocumentAsync(string? target, CancellationToken cancellation)
    {
        if (!string.IsNullOrEmpty(target))
        {
            var found = OpenDocuments.Find(d => d.FileName == target || "file://" + d.FileName == target);
            if (found is not null)
                return Task.FromResult<ActiveRustDocument?>(new(found, ReferenceEquals(found, activeDocument) ? activeLine : null));
            if (!File.Exists(target))
                return Task.FromResult<ActiveRustDocument?>(null);
            string lang = target.EndsWith(".rs", StringComparison.Ordinal) ? "rust" : target.EndsWith(".toml", StringComparison.Ordinal) ? "toml" : "json";
            return Task.FromResult<ActiveRustDocument?>(new(MakeDocument(target, File.ReadAllText(target), lang), null));
        }
        if (activeDocument is not null)
            return Task.FromResult<ActiveRustDocument?>(new(activeDocument, activeLine));
        var firstRust = OpenDocuments.Find(d => d.LanguageId == "rust" || d.FileName.EndsWith(".rs", StringComparison.Ordinal));
        return Task.FromResult<ActiveRustDocument?>(firstRust is null ? null : new(firstRust, null));
    }

    public Task<bool> ApplyFullDocumentEditAsync(IRustDocument document, string newText, CancellationToken cancellation)
    {
        if (document is not FakeDocument doc || !OpenDocuments.Contains(doc))
            return Task.FromResult(false);
        doc.SetText(newText);
        AppliedEditCount++;
        return Task.FromResult(true);
    }

    public Task<OpenFileResult> OpenAndShowFileAsync(string filePath, int? line, CancellationToken cancellation)
    {
        OpenedFiles.Add(filePath);
        return Task.FromResult(new OpenFileResult(true, !strictMinimal, new Uri(filePath).AbsoluteUri));
    }

    public IStatusBarItemView? CreateStatusBarItem(string id, double priority)
    {
        if (strictMinimal) return null;
        var item = new FakeStatusBarItem(id, priority);
        CreatedStatusBarItems.Add(item);
        Capabilities.StatusBar = true;
        return item;
    }

    public IDisposable? RegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider)
    {
        if (strictMinimal) return null;
        var entry = (selector, provider);
        CodeLensProviders.Add(entry);
        return new Disposable(() => CodeLensProviders.Remove(entry));
    }

    public IRustTreeView? CreateTreeView<T>(string viewId, TreeDataProvider<T> provider, TreeViewOptions? options = null) where T : notnull
    {
        if (strictMinimal) return null;
        var view = new FakeRustTreeView(viewId);
        TreeViews[viewId] = view;
        return view;
    }

    public Task<IDisposable> RegisterLanguageServerAsync(LanguageServerOptions options, CancellationToken cancellation)
    {
        if (strictMinimal)
            throw new InvalidOperationException("Unsupported in strictMinimal host");
        int idx = LanguageServerRegistrations.Count;
        LanguageServerRegistrations.Add((options, false));
        return Task.FromResult<IDisposable>(new Disposable(() =>
        {
            var cur = LanguageServerRegistrations[idx];
            LanguageServerRegistrations[idx] = (cur.Options, true);
        }));
    }

    public Task<bool> StartDebuggingAsync(JsonObject configuration, CancellationToken cancellation)
    {
        if (strictMinimal) return Task.FromResult(false);
        StartedDebugConfigurations.Add((JsonObject)configuration.DeepClone());
        return Task.FromResult(true);
    }

    /// <summary>JSON command arguments from CLR values (string, int, bool, string[] or null).</summary>
    public static JsonElement[] Args(params object?[] values)
    {
        var array = new JsonArray();
        foreach (var v in values)
        {
            array.Add(v switch
            {
                null => null,
                string s => JsonValue.Create(s),
                int i => JsonValue.Create(i),
                bool b => JsonValue.Create(b),
                string[] list => Js.StringArray(list),
                _ => throw new ArgumentException($"Unsupported argument {v.GetType()}"),
            });
        }
        using var doc = JsonDocument.Parse(array.ToJsonString());
        return [.. doc.RootElement.EnumerateArray().Select(e => e.Clone())];
    }
}

/// <summary>Temporary directory removed on dispose.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir(string prefix)
    {
        // Resolve symlinks (/var -> /private/var on macOS) so paths compare equal to discovered ones.
        Path = RealPath(Directory.CreateTempSubdirectory(prefix).FullName);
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

    private static string RealPath(string path)
    {
        // Resolve a symlinked ancestor (macOS /var -> /private/var).
        string full = System.IO.Path.GetFullPath(path);
        string? root = System.IO.Path.GetPathRoot(full);
        string current = root ?? "/";
        foreach (string segment in full[(root?.Length ?? 0)..].Split(System.IO.Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = System.IO.Path.Join(current, segment);
            var info = new DirectoryInfo(current);
            if (info.LinkTarget is not null && info.ResolveLinkTarget(true) is { } target)
                current = target.FullName;
        }
        return current;
    }
}
