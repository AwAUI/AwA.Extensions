using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaGo;

// Port of host/vscodeTypes.ts: the slice of the editor API awacode.go uses. Production code implements it over
// AwA.Code.Extensibility (AwaPlatform); tests implement it in memory (the TS tests used a mock `vscode` module), in a
// "full" mode and a "strict-minimal" mode where every optional UI registration throws.

/// <summary>An open text document (<c>vscode.TextDocument</c> subset).</summary>
public interface IGoDocument
{
    /// <summary><c>uri.toString()</c>.</summary>
    string Uri { get; }

    string FileName { get; }

    string LanguageId { get; }

    string GetText();
}

/// <summary>The active editor: its document and the (0-based) line of the primary cursor.</summary>
public sealed record GoEditor(IGoDocument Document, int CursorLine);

/// <summary>A status bar entry (<c>vscode.StatusBarItem</c> subset).</summary>
public interface IGoStatusBarItem : IDisposable
{
    string Text { get; set; }

    string? Tooltip { get; set; }

    string? Command { get; set; }

    /// <summary>Theme color id (<c>statusBarItem.errorBackground</c> / <c>statusBarItem.warningBackground</c>) or null.</summary>
    string? BackgroundColor { get; set; }

    void Show();
}

/// <summary>An output channel (<c>vscode.OutputChannel</c> subset).</summary>
public interface IGoOutputChannel : IDisposable
{
    void AppendLine(string value);
}

/// <summary>A tree view handle (<c>TreeView&lt;T&gt;</c> subset).</summary>
public interface IGoTreeView : IDisposable
{
    string ViewId { get; }

    string? Message { get; set; }

    void Refresh();
}

/// <summary>A command handler: receives the raw JSON arguments and returns the JSON result (or null).</summary>
public delegate Task<JsonNode?> GoCommandHandler(IReadOnlyList<JsonElement> args, CancellationToken cancellation);

/// <summary>Editor API surface used by the extension. Optional UI members may throw on minimal hosts.</summary>
public interface IGoPlatform
{
    /// <summary>File-system paths of the workspace folders (<c>folder.uri.fsPath</c>).</summary>
    IReadOnlyList<string> WorkspaceFolderPaths { get; }

    bool IsWorkspaceTrusted { get; }

    IReadOnlyList<IGoDocument> TextDocuments { get; }

    GoEditor? ActiveEditor { get; }

    /// <summary><c>context.globalState</c> / <c>context.workspaceState</c> lookup.</summary>
    JsonNode? GetState(SettingScope scope, string key);

    /// <summary>Reads a configuration value by full key (e.g. <c>awacode.go.test.flags</c>).</summary>
    bool TryGetSetting(string key, out JsonElement value);

    /// <summary>Raised when the configuration changed (AwA.Code does not scope the event by section).</summary>
    event Action? ConfigurationChanged;

    /// <summary>Raised when the user grants Workspace Trust.</summary>
    event Action? TrustGranted;

    IDisposable RegisterCommand(string command, GoCommandHandler handler);

    IGoOutputChannel CreateOutputChannel(string name);

    IGoStatusBarItem CreateStatusBarItem(string id, double priority);

    IDisposable RegisterDebugConfigurationProvider(string debugType, DebugConfigurationProvider provider);

    IDisposable RegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider);

    IGoTreeView CreateTreeView<T>(string viewId, TreeDataProvider<T> provider, TreeViewOptions? options = null) where T : notnull;

    Task<IDisposable> RegisterLanguageServerAsync(LanguageServerOptions options, CancellationToken cancellation);

    Task<bool> StartDebuggingAsync(JsonObject configuration, CancellationToken cancellation);

    Task ShowMessageAsync(NotifyLevel level, string message);

    /// <summary>Opens a document by uri (<c>scheme://…</c>) or absolute file path.</summary>
    Task<IGoDocument> OpenTextDocumentAsync(string target, CancellationToken cancellation);

    /// <summary>Replaces the whole text of <paramref name="document"/> in one edit.</summary>
    Task<bool> ApplyFullDocumentEditAsync(IGoDocument document, string newText, CancellationToken cancellation);

    /// <summary>Shows <paramref name="document"/> in an editor, optionally selecting the start of a 0-based line.</summary>
    Task ShowTextDocumentAsync(IGoDocument document, int? line, CancellationToken cancellation);
}
