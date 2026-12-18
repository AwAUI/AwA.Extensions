using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaRust;

/// <summary>A text document a command acts on (the <c>TextDocument</c> subset the TS commands use).</summary>
public interface IRustDocument
{
    /// <summary>File system path (or the URI string of non-file documents).</summary>
    string FileName { get; }

    string LanguageId { get; }

    string GetText();
}

/// <summary>
/// A document plus the cursor line of the editor showing it (<c>editor?.selection?.active?.line</c>), or
/// <see langword="null"/> when the document is not the active editor.
/// </summary>
public sealed record ActiveRustDocument(IRustDocument Document, int? CursorLine);

/// <summary>Result of <see cref="IRustHost.OpenAndShowFileAsync"/>.</summary>
public sealed record OpenFileResult(bool Opened, bool Shown, string? Uri);

/// <summary>The <c>StatusBarItem</c> members the status bar manager drives.</summary>
public interface IStatusBarItemView : IDisposable
{
    string Text { get; set; }
    string? Tooltip { get; set; }
    string? Command { get; set; }
    /// <summary>Theme color id (<c>statusBarItem.errorBackground</c> / <c>statusBarItem.warningBackground</c>) or null.</summary>
    string? BackgroundColor { get; set; }
    void Show();
}

/// <summary>A tree view handle (<c>TreeView&lt;T&gt;</c> subset).</summary>
public interface IRustTreeView : IDisposable
{
    string ViewId { get; }
    string? Message { get; set; }
    void Refresh();
}

/// <summary>
/// Host services used by the commands (port of <c>HostRuntime</c> from host/vscodeSafe.ts). <see cref="RustHost"/>
/// implements it over AwA.Code.Extensibility; tests use an in-memory implementation.
/// </summary>
public interface IRustHost
{
    HostCapabilities Capabilities { get; }

    bool IsWorkspaceTrusted { get; }

    /// <summary>The last <see cref="RustHost.MaxLogEntries"/> log lines.</summary>
    IReadOnlyList<string> Logs { get; }

    void Log(string message);

    /// <summary>Logs and shows a notification; never throws.</summary>
    Task NotifyAsync(NotifyLevel level, string message);

    RustExtensionSettings GetSettings();

    IReadOnlyList<string> GetWorkspaceRoots();

    /// <summary>File name of the active editor's document (<c>window.activeTextEditor?.document?.fileName</c>).</summary>
    string? ActiveEditorFileName { get; }

    /// <summary>
    /// <paramref name="target"/> (uri or path, opened when needed), else the active editor, else the first open Rust
    /// document.
    /// </summary>
    Task<ActiveRustDocument?> GetActiveDocumentAsync(string? target, CancellationToken cancellation);

    /// <summary>Replaces the whole document text (no-op when unchanged).</summary>
    Task<bool> ApplyFullDocumentEditAsync(IRustDocument document, string newText, CancellationToken cancellation);

    /// <summary>Opens and reveals a file; <paramref name="line"/> is 1-based.</summary>
    Task<OpenFileResult> OpenAndShowFileAsync(string filePath, int? line, CancellationToken cancellation);

    /// <summary>Creates a left-aligned status bar item, or null when the host has no status bar.</summary>
    IStatusBarItemView? CreateStatusBarItem(string id, double priority);

    /// <summary>Registers a CodeLens provider, or returns null when unsupported.</summary>
    IDisposable? RegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider);

    /// <summary>Creates a tree view, or returns null when unsupported.</summary>
    IRustTreeView? CreateTreeView<T>(string viewId, TreeDataProvider<T> provider, TreeViewOptions? options = null) where T : notnull;

    /// <summary>Registers a language server with AwA.Code's built-in LSP client.</summary>
    Task<IDisposable> RegisterLanguageServerAsync(LanguageServerOptions options, CancellationToken cancellation);

    /// <summary>Launches a debug session using the given configuration.</summary>
    Task<bool> StartDebuggingAsync(JsonObject configuration, CancellationToken cancellation);
}
