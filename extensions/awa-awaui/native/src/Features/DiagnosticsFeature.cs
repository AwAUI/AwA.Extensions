using AwA.Code.Extensibility;
using AwaUiStudio.Diagnostics;

namespace AwaUiStudio.Features;

/// <summary>
/// The AW diagnostics encyclopedia: a hover on any <c>AWxxxx</c> code in .awaui, CSS or C# files (pragma lines, comments,
/// suppressions) and the <c>awaui.explainDiagnostic</c> command.
/// </summary>
public sealed class DiagnosticsFeature : IDisposable
{
    private readonly StudioHost host;
    private readonly ProviderRegistration hover;

    public DiagnosticsFeature(StudioHost host)
    {
        this.host = host;
        DocumentFilter[] selector = [DocumentFilter.ForLanguage("awaui"), DocumentFilter.ForLanguage("css"), DocumentFilter.ForLanguage("csharp")];
        hover = host.Context.Languages.RegisterHoverProvider(selector, ProvideHover);
    }

    public static Task<Hover?> ProvideHover(TextDocument document, Position position, CancellationToken cancellation)
    {
        if (position.Line >= document.LineCount)
            return Task.FromResult<Hover?>(null);
        var line = document.LineAt(position.Line);
        if (DiagnosticCatalog.FindAt(line.Text, position.Character) is not { } found)
            return Task.FromResult<Hover?>(null);
        return Task.FromResult<Hover?>(new Hover(found.Entry.ToMarkdown(heading: false),
            new TextRange(position.Line, found.Start, position.Line, found.End)));
    }

    public async Task ExplainAsync(string? code, CancellationToken cancellation)
    {
        var entry = DiagnosticCatalog.Find(code);
        if (entry is null)
        {
            var all = new QuickPickItem(Text.L("All diagnostics", "全部诊断")) { Description = Text.L("Open the whole encyclopedia", "打开完整百科"), AlwaysShow = true };
            var items = DiagnosticCatalog.All.Select(static e => new QuickPickItem(e.Code) { Description = e.Title, Detail = e.OriginLabel }).Prepend(all).ToArray();
            var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
            {
                Title = Text.L("AwAUI diagnostics", "AwAUI 诊断代码"),
                PlaceHolder = Text.L("Type a code (AW4008) or words from the title", "输入代码（如 AW4008）或标题关键词"),
                MatchOnDescription = true,
            }, cancellation);
            if (picked is null)
                return;
            if (picked == all)
            {
                await host.OpenGeneratedAsync("awaui-diagnostics.md", DiagnosticCatalog.ToMarkdownDocument(), cancellation);
                return;
            }
            entry = DiagnosticCatalog.Find(picked.Label);
            if (entry is null)
                return;
        }
        await host.OpenGeneratedAsync($"{entry.Code}.md", entry.ToMarkdown(), cancellation);
    }

    public void Dispose() => hover.Dispose();
}
