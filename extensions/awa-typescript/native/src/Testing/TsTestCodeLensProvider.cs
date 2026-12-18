using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaTypeScript;

/// <summary>
/// Provides "▶ Run Test" and "🐞 Debug Test" CodeLenses above <c>describe</c>/<c>suite</c> and <c>test</c>/<c>it</c>
/// blocks in TypeScript and JavaScript test files (<c>*.test.*</c>, <c>*.spec.*</c>).
/// </summary>
public sealed class TsTestCodeLensProvider
{
    public const string RunTestItemCommand = "awacode.ts.runTestItem";
    public const string DebugTestItemCommand = "awacode.ts.debugTestItem";

    private static readonly HashSet<string> SupportedLanguageIds = new(StringComparer.Ordinal)
    {
        "typescript",
        "typescriptreact",
        "javascript",
        "javascriptreact",
    };

    private static readonly IReadOnlyList<DocumentFilter> Selector =
    [
        DocumentFilter.ForLanguage("typescript"),
        DocumentFilter.ForLanguage("typescriptreact"),
        DocumentFilter.ForLanguage("javascript"),
        DocumentFilter.ForLanguage("javascriptreact"),
    ];

    private readonly ITypeScriptHost host;
    private readonly TsWorkspaceModel workspaceModel;

    public TsTestCodeLensProvider(ITypeScriptHost host, TsWorkspaceModel workspaceModel)
    {
        this.host = host;
        this.workspaceModel = workspaceModel;
    }

    public Task<IReadOnlyList<CodeLens>> ProvideCodeLensesAsync(TextDocument document, CancellationToken cancellation) =>
        Task.FromResult(ProvideCodeLenses(document.LanguageId, document.FileName, document.GetText()));

    public IReadOnlyList<CodeLens> ProvideCodeLenses(string languageId, string fileName, string text)
    {
        if (!SupportedLanguageIds.Contains(languageId))
            return [];
        if (!TsTestDiscovery.IsTestFileName(fileName))
            return [];

        var settings = host.GetSettings();
        var snap = workspaceModel.GetSnapshot();
        string runner = TsTestDiscovery.DetectTestRunner(snap, settings.TestRunner);
        string? workspaceRoot = host.GetWorkspaceRoots().FirstOrDefault();

        var discovered = TsTestDiscovery.DiscoverTestsInTsSource(text, fileName, workspaceRoot, runner);
        if (discovered.Suites.Count == 0 && discovered.Tests.Count == 0)
            return [];

        var lenses = new List<CodeLens>((discovered.Suites.Count + discovered.Tests.Count) * 2);

        foreach (var suite in discovered.Suites)
        {
            int lineZero = Math.Max(0, suite.Line - 1);
            var range = new TextRange(lineZero, 0, lineZero, 0);
            lenses.Add(Lens(range, "▶ Run Test", RunTestItemCommand, discovered.FilePath, suite.Name, suite.Name, "suite", runner, suite.Line));
            lenses.Add(Lens(range, "🐞 Debug Test", DebugTestItemCommand, discovered.FilePath, suite.Name, suite.Name, "suite", runner, suite.Line));
        }

        foreach (var test in discovered.Tests)
        {
            int lineZero = Math.Max(0, test.Line - 1);
            var range = new TextRange(lineZero, 0, lineZero, 0);
            lenses.Add(Lens(range, "▶ Run Test", RunTestItemCommand, test.FilePath, test.Name, test.FullName, test.Kind, runner, test.Line));
            lenses.Add(Lens(range, "🐞 Debug Test", DebugTestItemCommand, test.FilePath, test.Name, test.FullName, test.Kind, runner, test.Line));
        }

        return lenses;
    }

    private static CodeLens Lens(
        TextRange range,
        string title,
        string command,
        string filePath,
        string testName,
        string fullName,
        string kind,
        string runner,
        int line) =>
        new(range, new Command(command, title,
        [
            new JsonObject
            {
                ["filePath"] = filePath,
                ["testName"] = testName,
                ["fullName"] = fullName,
                ["kind"] = kind,
                ["runner"] = runner,
                ["line"] = line,
            },
        ]));

    public static (TsTestCodeLensProvider Provider, bool Registered) Register(ITypeScriptHost host, TsWorkspaceModel workspaceModel)
    {
        var provider = new TsTestCodeLensProvider(host, workspaceModel);
        var reg = host.RegisterCodeLensProvider(Selector, provider.ProvideCodeLensesAsync);
        return (provider, reg is not null);
    }
}
