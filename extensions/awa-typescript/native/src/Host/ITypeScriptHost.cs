using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaTypeScript;

/// <summary>Command handler: the (cloned) JSON arguments and the request cancellation; returns the JSON result.</summary>
public delegate Task<JsonNode?> TsCommandHandler(IReadOnlyList<JsonElement> args, CancellationToken cancellation);

/// <summary>
/// A document a command acts on: the text at the time of the request plus the active cursor line when the document
/// is shown in the active editor (TS <c>{ document, editor? }</c>). <see cref="Native"/> is the host's document handle.
/// </summary>
public sealed record HostDocument(string FileName, string Uri, string LanguageId, string Text, int? CursorLine)
{
    public object? Native { get; init; }
}

/// <summary>A status bar entry (the <c>StatusBarItem</c> subset the status bar manager drives).</summary>
public interface IStatusItem : IDisposable
{
    string Text { get; set; }
    string? Tooltip { get; set; }
    string? Command { get; set; }
    /// <summary>Theme color id (e.g. <c>statusBarItem.errorBackground</c>) or null for the default.</summary>
    string? BackgroundColor { get; set; }
    void Show();
}

/// <summary>
/// Host services every module uses (port of <c>HostRuntime</c> from host/vscodeSafe.ts). <see cref="TypeScriptHost"/>
/// implements it on top of AwA.Code.Extensibility; tests use an in-memory implementation. All members are called from
/// the extension thread.
/// </summary>
public interface ITypeScriptHost
{
    HostCapabilities Capabilities { get; }

    IReadOnlyList<string> Logs { get; }

    void Log(string message);

    /// <summary>Reveals the output channel; false when there is none.</summary>
    bool ShowOutput();

    /// <summary>Logs and shows a notification. Never throws.</summary>
    Task NotifyAsync(NotifyLevel level, string message);

    TypeScriptExtensionSettings GetSettings();

    Task<SettingUpdateResult> UpdateSettingAsync(string key, string value, SettingScope scope);

    IReadOnlyList<string> GetWorkspaceRoots();

    /// <summary><paramref name="target"/> (uri or path), else the active editor, else the first open TS/JS document.</summary>
    Task<HostDocument?> GetActiveDocumentAsync(string? target, CancellationToken cancellation);

    Task<bool> ApplyFullDocumentEditAsync(HostDocument document, string newText, CancellationToken cancellation);

    /// <summary>Opens and reveals <paramref name="filePath"/>; <paramref name="line"/> is 1-based.</summary>
    Task<OpenFileResult> OpenAndShowFileAsync(string filePath, int? line, CancellationToken cancellation);

    /// <summary>Single-selection quick pick: the index of the chosen item, or -1 when cancelled.</summary>
    Task<int> ShowQuickPickAsync(IReadOnlyList<QuickPickItem> items, QuickPickOptions options, CancellationToken cancellation);

    /// <summary>A left-aligned status bar item, or null when the host has no status bar.</summary>
    IStatusItem? CreateStatusBarItem(string id, double priority);

    /// <summary>Registers a tree view; returns its refresh action, or null when the host has no tree views.</summary>
    Action? RegisterTreeView<T>(string viewId, TreeDataProvider<T> provider, bool showCollapseAll) where T : notnull;

    void RegisterCommand(string command, TsCommandHandler handler);

    /// <summary>Raised when any configuration changes (AwA.Code does not scope the event by section).</summary>
    void OnConfigurationChanged(Action handler);

    /// <summary>Whether the current workspace is trusted.</summary>
    bool IsWorkspaceTrusted { get; }

    /// <summary>Raised when the user grants Workspace Trust.</summary>
    void OnTrustGranted(Action handler);

    /// <summary>File path of the active text editor document, or null.</summary>
    string? ActiveEditorFileName { get; }

    /// <summary>Registers a language server with AwA.Code's built-in LSP client.</summary>
    Task<IDisposable> RegisterLanguageServerAsync(LanguageServerOptions options, CancellationToken cancellation);

    /// <summary>Registers a <see cref="DebugConfigurationProvider"/> for <paramref name="debugType"/>.</summary>
    IDisposable? RegisterDebugConfigurationProvider(string debugType, DebugConfigurationProvider provider);

    /// <summary>Starts a debug session with the given launch/attach configuration.</summary>
    Task<bool> StartDebuggingAsync(JsonObject configuration, CancellationToken cancellation = default);

    /// <summary>Registers a CodeLens provider; returns its registration disposable, or null when unavailable.</summary>
    IDisposable? RegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider);

    /// <summary>Disposed when the extension deactivates.</summary>
    void AddSubscription(IDisposable disposable);
}
