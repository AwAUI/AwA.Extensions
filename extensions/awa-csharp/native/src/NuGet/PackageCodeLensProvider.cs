using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>
/// "↑ newer version", "⚠ known vulnerability" and "deprecated" above package versions in project files and
/// Directory.Packages.props. Up-to-date packages and versions that are not plain (ranges, <c>$(…)</c>) get no lens.
/// </summary>
internal sealed class PackageCodeLensProvider(WorkspaceOperations operations)
{
    private const int MaxPackages = 200;

    public async Task<IReadOnlyList<CodeLens>> ProvideCodeLensesAsync(TextDocument document, CancellationToken cancellation)
    {
        // Merely opening a file of an untrusted workspace must not talk to any server.
        if (!operations.Host.Workspace.IsTrusted || !operations.Host.GetSettings().EnableNugetCodeLens || !document.Uri.IsFile) return [];
        var feeds = operations.FeedConfiguration(await operations.SnapshotAsync().ConfigureAwait(true));
        return await ProvideCodeLensesAsync(document.GetText(), document.Uri.LocalPath, feeds, cancellation).ConfigureAwait(true);
    }

    public async Task<IReadOnlyList<CodeLens>> ProvideCodeLensesAsync(string text, string file, NuGetFeedConfiguration feeds, CancellationToken cancellation)
    {
        if (!XmlSpanDocument.TryParse(text, out var doc, out _) || !doc.Root.Is("Project")) return [];
        var declarations = ProjectFileEditor.VersionDeclarations(doc).Where(static d => ProjectFileEditor.IsPlainVersion(d.Version)).Take(MaxPackages).ToList();
        using var limit = new SemaphoreSlim(8);
        var metadata = await Task.WhenAll(declarations.Select(async d =>
        {
            await limit.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                return await operations.Feeds.GetMetadataAsync(feeds.FeedsFor(d.Id), d.Id, cancellation).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or JsonException or IOException or TimeoutException)
            {
                // Offline or a broken feed: hints are optional.
                return null;
            }
            finally
            {
                limit.Release();
            }
        })).ConfigureAwait(false);

        var lenses = new List<CodeLens>();
        for (int i = 0; i < declarations.Count; i++)
        {
            if (metadata[i] is not { } package) continue;
            var (element, id, _, version) = declarations[i];
            int line = text.AsSpan(0, element.Start).Count('\n');
            var range = new TextRange(line, 0, line, 0);
            var show = new JsonObject { ["packageId"] = id };
            var current = package.Find(version);
            if (current?.Vulnerabilities is { Count: > 0 } vulnerabilities)
                lenses.Add(new CodeLens(range, new Command("awacode.csharp.nuget.manage", $"⚠ {vulnerabilities.Count} 个已知漏洞（{Worst(vulnerabilities)}）", [show.DeepClone()])));
            if (current?.Deprecation is { } deprecation)
                lenses.Add(new CodeLens(range, new Command("awacode.csharp.nuget.manage",
                    deprecation.AlternateId is { Length: > 0 } other ? $"已弃用，建议改用 {other}" : "已弃用", [show.DeepClone()])));
            if (package.Latest(NuGetClient.IsPrereleaseVersion(version)) is { } latest && NuGetClient.CompareNuGetVersions(version, latest) < 0)
                lenses.Add(new CodeLens(range, new Command("awacode.csharp.nuget.upgradeFromLens", $"↑ 升级到 {latest}",
                    [new JsonObject { ["filePath"] = file, ["packageId"] = id, ["version"] = latest }])));
        }
        return lenses;
    }

    private static string Worst(IReadOnlyList<NuGetVulnerability> vulnerabilities) =>
        ((string[])["Critical", "High", "Moderate", "Low"]).FirstOrDefault(s => vulnerabilities.Any(v => v.Severity.Equals(s, StringComparison.OrdinalIgnoreCase)))
        ?? vulnerabilities[0].Severity;
}
