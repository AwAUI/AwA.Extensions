using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaGo;

/// <summary><see cref="IGoPlatform"/> over the AwA.Code native extension SDK.</summary>
public sealed class AwaPlatform(ExtensionContext context) : IGoPlatform
{
    private sealed class Document(TextDocument document) : IGoDocument
    {
        public TextDocument Inner { get; } = document;

        public string Uri => Inner.Uri.IsFile ? Inner.Uri.AbsoluteUri : Inner.Uri.ToString();

        public string FileName => Inner.FileName;

        public string LanguageId => Inner.LanguageId;

        public string GetText() => Inner.GetText();
    }

    private sealed class StatusItem(StatusBarItem item) : IGoStatusBarItem
    {
        public string Text { get => item.Text; set => item.Text = value; }

        public string? Tooltip { get => item.Tooltip; set => item.Tooltip = value; }

        public string? Command { get => item.Command; set => item.Command = value; }

        public string? BackgroundColor { get => item.BackgroundColor; set => item.BackgroundColor = value; }

        public void Show() => item.Show();

        public void Dispose() => item.Dispose();
    }

    private sealed class Output(OutputChannel channel) : IGoOutputChannel
    {
        public void AppendLine(string value) => channel.AppendLine(value);

        public void Dispose() => channel.Dispose();
    }

    private sealed class TreeViewAdapter<T>(TreeView<T> inner) : IGoTreeView where T : notnull
    {
        public string ViewId => inner.ViewId;

        public string? Message { get => inner.Message; set => inner.Message = value; }

        public void Refresh() => inner.Refresh();

        public void Dispose() => inner.Dispose();
    }

    public IReadOnlyList<string> WorkspaceFolderPaths =>
        [.. context.Workspace.Folders.Select(static f => f.Uri.IsFile ? f.Uri.LocalPath : f.Uri.AbsolutePath)];

    public bool IsWorkspaceTrusted => context.Workspace.IsTrusted;

    public IReadOnlyList<IGoDocument> TextDocuments =>
        [.. context.Workspace.TextDocuments.Select(static d => (IGoDocument)new Document(d))];

    public GoEditor? ActiveEditor =>
        context.Window.ActiveTextEditor is { } editor
            ? new GoEditor(new Document(editor.Document), editor.Selection.Active.Line)
            : null;

    public JsonNode? GetState(SettingScope scope, string key) =>
        (scope == SettingScope.Global ? context.GlobalState : context.WorkspaceState).Get(key);

    public bool TryGetSetting(string key, out JsonElement value) => context.Workspace.TryGetSetting(key, out value);

    public event Action? ConfigurationChanged
    {
        add => context.Workspace.ConfigurationChanged += value;
        remove => context.Workspace.ConfigurationChanged -= value;
    }

    public event Action? TrustGranted
    {
        add => context.Workspace.TrustGranted += value;
        remove => context.Workspace.TrustGranted -= value;
    }

    public IDisposable RegisterCommand(string command, GoCommandHandler handler) =>
        context.Commands.Register(command, (args, ct) =>
        {
            var list = new JsonElement[args.Count];
            for (int i = 0; i < list.Length; i++)
                list[i] = args[i];
            return handler(list, ct);
        });

    public IGoOutputChannel CreateOutputChannel(string name) => new Output(context.Window.CreateOutputChannel(name));

    public IGoStatusBarItem CreateStatusBarItem(string id, double priority) =>
        new StatusItem(context.Window.CreateStatusBarItem(id, StatusBarAlignment.Left, priority));

    public IDisposable RegisterDebugConfigurationProvider(string debugType, DebugConfigurationProvider provider) =>
        context.Debug.RegisterDebugConfigurationProvider(debugType, provider);

    public IDisposable RegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider) =>
        context.Languages.RegisterCodeLensProvider(selector, provider);

    public IGoTreeView CreateTreeView<T>(string viewId, TreeDataProvider<T> provider, TreeViewOptions? options = null) where T : notnull =>
        new TreeViewAdapter<T>(context.Window.CreateTreeView(viewId, provider, options));

    public Task<IDisposable> RegisterLanguageServerAsync(LanguageServerOptions options, CancellationToken cancellation) =>
        context.Languages.RegisterLanguageServerAsync(options, cancellation);

    public Task<bool> StartDebuggingAsync(JsonObject configuration, CancellationToken cancellation) =>
        context.Debug.StartDebuggingAsync(configuration);

    public Task ShowMessageAsync(NotifyLevel level, string message) => level switch
    {
        NotifyLevel.Error => context.Window.ShowErrorMessageAsync(message),
        NotifyLevel.Warning => context.Window.ShowWarningMessageAsync(message),
        _ => context.Window.ShowInformationMessageAsync(message),
    };

    public async Task<IGoDocument> OpenTextDocumentAsync(string target, CancellationToken cancellation)
    {
        var uri = target.Contains("://", StringComparison.Ordinal) ? new Uri(target) : new Uri(Path.GetFullPath(target));
        return new Document(await context.Workspace.OpenTextDocumentAsync(uri, cancellation));
    }

    public async Task<bool> ApplyFullDocumentEditAsync(IGoDocument document, string newText, CancellationToken cancellation)
    {
        var doc = ((Document)document).Inner;
        int lastLine = Math.Max(0, doc.LineCount - 1);
        var end = new Position(lastLine, doc.LineAt(lastLine).Text.Length);
        var edit = new WorkspaceEdit();
        edit.Replace(doc.Uri, new TextRange(new Position(0, 0), end), newText);
        return await context.Workspace.ApplyEditAsync(edit, cancellation);
    }

    public async Task ShowTextDocumentAsync(IGoDocument document, int? line, CancellationToken cancellation)
    {
        var options = line is { } l
            ? new ShowTextDocumentOptions { Selection = new TextRange(new Position(l, 0), new Position(l, 0)) }
            : null;
        await context.Window.ShowTextDocumentAsync(((Document)document).Inner, options, cancellation);
    }
}
