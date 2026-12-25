using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

public sealed record OutdatedPackageEntry(
    string Id,
    string InstalledVersion,
    string LatestVersion,
    IReadOnlyList<string> ProjectNames,
    IReadOnlyList<string> ProjectPaths,
    string? CpmPropsPath,
    bool IsOutdated)
{
    public JsonObject ToJson() => new()
    {
        ["id"] = Id,
        ["installedVersion"] = InstalledVersion,
        ["projectNames"] = CommandJs.StringArray(ProjectNames),
        ["projectPaths"] = CommandJs.StringArray(ProjectPaths),
        ["cpmPropsPath"] = CpmPropsPath,
        ["latestVersion"] = LatestVersion,
        ["isOutdated"] = IsOutdated,
    };
}

public sealed record PackageInstallResult(bool Ok, string Mode, string? CpmPropsPath, string ProjectPath, string PackageId, string Version)
{
    public JsonObject ToJson() => new()
    {
        ["ok"] = Ok,
        ["mode"] = Mode,
        ["cpmPropsPath"] = CpmPropsPath,
        ["projectPath"] = ProjectPath,
        ["packageId"] = PackageId,
        ["version"] = Version,
    };
}

/// <summary>
/// Port of commands/nugetCommands.ts: NuGet v3 search and install, outdated package scanner with upgrade, and
/// CPM-aware package removal.
/// </summary>
public static class NuGetCommands
{
    public static string? IsCpmEnabledForProject(ParsedProject project, WorkspaceModelSnapshot snap)
    {
        if (string.IsNullOrEmpty(project.DirectoryPackagesPropsPath)) return null;
        var wanted = SolutionNodeCompat.Resolve(project.DirectoryPackagesPropsPath);
        var found = snap.DirectoryPackagesProps.FirstOrDefault(d => SolutionNodeCompat.Resolve(d.FilePath) == wanted);
        return found is { ManagePackageVersionsCentrally: true } ? found.FilePath : null;
    }

    public static async Task<PackageInstallResult> InstallPackageWithCpmAwarenessAsync(
        ParsedProject project, string packageId, string version, string? cpmPropsPath, string? dotnetPath, bool? useDotnetCli = null,
        CancellationToken cancellation = default)
    {
        if (!string.IsNullOrEmpty(cpmPropsPath) && File.Exists(cpmPropsPath))
        {
            var rawProps = await File.ReadAllTextAsync(cpmPropsPath, cancellation);
            var updatedProps = NuGetClient.UpsertCpmPackageVersion(rawProps, packageId, version);
            if (updatedProps.Changed) await File.WriteAllTextAsync(cpmPropsPath, updatedProps.Xml, cancellation);
            var rawProj = await File.ReadAllTextAsync(project.FilePath, cancellation);
            var updatedProj = NuGetClient.UpsertCsprojPackageReference(rawProj, packageId, null);
            if (updatedProj.Changed) await File.WriteAllTextAsync(project.FilePath, updatedProj.Xml, cancellation);
            return new PackageInstallResult(true, "cpm-xml", cpmPropsPath, project.FilePath, packageId, version);
        }

        if (useDotnetCli != false && !string.IsNullOrEmpty(dotnetPath))
        {
            var res = await ProcessRunner.RunAsync(
                dotnetPath,
                ["add", project.FilePath, "package", packageId, "--version", version, "--no-restore"],
                Path.GetDirectoryName(project.FilePath),
                TimeSpan.FromSeconds(60),
                cancellation: cancellation);
            if (res.Ok)
                return new PackageInstallResult(true, "dotnet-cli", null, project.FilePath, packageId, version);
            // Fall back cleanly to the deterministic XML update below.
        }

        var raw = await File.ReadAllTextAsync(project.FilePath, cancellation);
        var updated = NuGetClient.UpsertCsprojPackageReference(raw, packageId, version);
        if (updated.Changed) await File.WriteAllTextAsync(project.FilePath, updated.Xml, cancellation);
        return new PackageInstallResult(true, "csproj-xml", null, project.FilePath, packageId, version);
    }

    private static QuickPickItem SearchItem(NuGetSearchResultItem pkg) =>
        new($"{(pkg.Verified ? "✓ " : "")}{pkg.Id}")
        {
            Description = $"{pkg.Version} • {NuGetClient.FormatDownloadCount(pkg.TotalDownloads)} downloads",
            Detail = string.IsNullOrEmpty(pkg.Description) ? null : pkg.Description,
        };

    private sealed class InstalledGroup(string id, string installedVersion, string? cpmPropsPath)
    {
        public string Id { get; } = id;
        public string InstalledVersion { get; } = installedVersion;
        public List<string> ProjectNames { get; } = [];
        public List<string> ProjectPaths { get; } = [];
        public string? CpmPropsPath { get; set; } = cpmPropsPath;

        public OutdatedPackageEntry ToEntry(string latest, bool isOutdated) =>
            new(Id, InstalledVersion, latest, ProjectNames, ProjectPaths, CpmPropsPath, isOutdated);
    }

    public static void Register(CSharpHost host, CSharpWorkspaceModel workspaceModel, Action? onMutated = null)
    {
        var subs = host.Context.Subscriptions;

        (string? SearchUrl, string? FlatContainerUrl) GetNuGetEndpoints(System.Text.Json.JsonElement? overrides)
        {
            var settings = host.GetSettings();
            static string? Pick(string? a, string? b) => !string.IsNullOrEmpty(a) ? a : !string.IsNullOrEmpty(b) ? b : null;
            return (Pick(CommandJs.Str(overrides, "searchUrl"), settings.NugetSearchUrl),
                Pick(CommandJs.Str(overrides, "flatContainerUrl"), settings.NugetFlatContainerUrl));
        }

        WorkspaceModelSnapshot Scan(IReadOnlyList<string> roots) =>
            workspaceModel.Scan(roots, new WorkspaceScanOptions
            {
                WorkspaceState = host.WorkspaceStore,
                DefaultSolutionSetting = host.GetSettings().DefaultSolution,
            });

        IReadOnlyList<string> Roots(System.Text.Json.JsonElement? args) =>
            CommandJs.Str(args, "workspaceRoot") is { Length: > 0 } root ? [SolutionNodeCompat.Resolve(root)] : host.GetWorkspaceRoots();

        async Task<NuGetSearchResultItem?> PickPackageInteractivelyAsync(string? searchUrl, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<NuGetSearchResultItem?>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var qp = host.Window.CreateQuickPick();
            qp.Title = "NuGet Search & Install (搜索并安装 NuGet 包)";
            qp.Placeholder = "Type NuGet package name (e.g. Serilog, Humanizer, Dapper)...";
            qp.MatchOnDescription = true;
            qp.MatchOnDetail = true;

            CancellationTokenSource? activeAbort = null;
            CancellationTokenSource? debounce = null;
            var packagesByItem = new Dictionary<QuickPickItem, NuGetSearchResultItem>(ReferenceEqualityComparer.Instance);
            var settled = false;

            void Finish(NuGetSearchResultItem? value)
            {
                if (settled) return;
                settled = true;
                debounce?.Cancel();
                activeAbort?.Cancel();
                tcs.TrySetResult(value);
            }

            async Task RunQueryAsync(string text)
            {
                var trimmed = SolutionNodeCompat.JsTrim(text);
                if (trimmed.Length == 0)
                {
                    qp.Items = [];
                    qp.Busy = false;
                    return;
                }
                activeAbort?.Cancel();
                var abort = activeAbort = new CancellationTokenSource();
                qp.Busy = true;
                try
                {
                    var results = await NuGetClient.SearchNuGetPackagesAsync(trimmed, new NuGetClientOptions { SearchUrl = searchUrl, Take = 20 }, abort.Token);
                    if (abort.IsCancellationRequested) return;
                    packagesByItem.Clear();
                    var items = new List<QuickPickItem>();
                    foreach (var pkg in results)
                    {
                        var item = SearchItem(pkg);
                        packagesByItem[item] = pkg;
                        items.Add(item);
                    }
                    qp.Items = items;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (!abort.IsCancellationRequested)
                        qp.Items = [new QuickPickItem("NuGet search failed or timed out") { Description = trimmed }];
                }
                finally
                {
                    if (!settled) qp.Busy = false;
                }
            }

            qp.DidChangeValue += async value =>
            {
                debounce?.Cancel();
                var mine = debounce = new CancellationTokenSource();
                try
                {
                    await Task.Delay(180, mine.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (!settled) await RunQueryAsync(value);
            };
            qp.DidAccept += () =>
            {
                var selected = qp.SelectedItems.FirstOrDefault() ?? qp.ActiveItems.FirstOrDefault();
                Finish(selected is not null && packagesByItem.TryGetValue(selected, out var pkg) ? pkg : null);
            };
            qp.DidHide += () => Finish(null);
            using var registration = ct.Register(() => Finish(null));
            qp.Show();
            return await tcs.Task;
        }

        // 1. NuGet v3 Search & Install (CPM-aware)
        subs.Add(host.Commands.Register("awacode.csharp.nuget.searchAndInstall", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var nonInteractive = CommandJs.Truthy(args, "nonInteractive");
            var settings = host.GetSettings();
            var roots = Roots(args);
            var snap = Scan(roots);
            var endpoints = GetNuGetEndpoints(args);
            var sourcesInfo = NuGetClient.DiscoverNuGetConfigSources(roots);

            if (snap.Projects.Count == 0)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No .csproj / .fsproj projects found in workspace.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-projects" };
            }

            var projectPathArg = CommandJs.Str(args, "projectPath");
            var project = !string.IsNullOrEmpty(projectPathArg)
                ? snap.Projects.FirstOrDefault(p => SolutionNodeCompat.Resolve(p.FilePath) == SolutionNodeCompat.Resolve(projectPathArg))
                : null;
            if (project is null)
            {
                if (snap.Projects.Count == 1 || nonInteractive)
                {
                    project = snap.Projects[0];
                }
                else
                {
                    var items = snap.Projects.Select(static p => new QuickPickItem(p.Name) { Detail = p.FilePath }).ToList();
                    var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                    {
                        Title = "NuGet Install — Select Target Project",
                        PlaceHolder = "Choose target .csproj",
                    }, ct);
                    var index = CommandJs.IndexOfReference(items, picked);
                    if (index < 0) return CommandJs.Cancelled();
                    project = snap.Projects[index];
                }
            }

            var selectedId = CommandJs.Str(args, "packageId");
            var selectedVersion = CommandJs.Str(args, "version");
            IReadOnlyList<NuGetSearchResultItem> searchResults = [];

            if (string.IsNullOrEmpty(selectedId))
            {
                var query = CommandJs.Str(args, "query");
                if (!string.IsNullOrEmpty(query) && nonInteractive)
                {
                    searchResults = await NuGetClient.SearchNuGetPackagesAsync(query, new NuGetClientOptions { SearchUrl = endpoints.SearchUrl, Take = 20 }, ct);
                    if (searchResults.Count == 0)
                        return new JsonObject { ["ok"] = false, ["reason"] = "no-search-results", ["query"] = query };
                    selectedId = searchResults[0].Id;
                    selectedVersion ??= searchResults[0].Version;
                }
                else
                {
                    var pickedPkg = await PickPackageInteractivelyAsync(endpoints.SearchUrl, ct);
                    if (pickedPkg is null) return CommandJs.Cancelled();
                    selectedId = pickedPkg.Id;
                    selectedVersion ??= pickedPkg.Version;
                }
            }

            if (string.IsNullOrEmpty(selectedVersion))
            {
                var verInfo = await NuGetClient.FetchNuGetPackageVersionsAsync(selectedId, new NuGetClientOptions { FlatContainerUrl = endpoints.FlatContainerUrl }, ct);
                if (nonInteractive)
                {
                    selectedVersion = verInfo.LatestStable ?? verInfo.LatestPrerelease ?? "";
                }
                else
                {
                    var sortedDesc = verInfo.Versions.Reverse().Take(30).ToList();
                    var items = sortedDesc.Select(v => new QuickPickItem(v)
                    {
                        Description = v == verInfo.LatestStable ? "Latest Stable" : (v.Contains('-') ? "Prerelease" : ""),
                    }).ToList();
                    var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                    {
                        Title = $"Select Version for {selectedId}",
                        PlaceHolder = "Choose package version",
                    }, ct);
                    var index = CommandJs.IndexOfReference(items, picked);
                    if (index < 0) return CommandJs.Cancelled();
                    selectedVersion = sortedDesc[index];
                }
            }

            if (string.IsNullOrEmpty(selectedVersion))
                return new JsonObject { ["ok"] = false, ["reason"] = "no-version-found", ["packageId"] = selectedId };

            var cpmPropsPath = IsCpmEnabledForProject(project, snap);
            var tooling = ServerDetector.DetectCSharpTooling(settings);
            var installRes = await InstallPackageWithCpmAwarenessAsync(project, selectedId, selectedVersion, cpmPropsPath, tooling.Dotnet.Path,
                CommandJs.Bool(args, "useDotnetCli"), ct);

            onMutated?.Invoke();
            await host.NotifyAsync(NotifyLevel.Info, $"Installed {selectedId} {selectedVersion} into {project.Name} ({installRes.Mode}).");

            var result = installRes.ToJson();
            result["nugetConfigPath"] = sourcesInfo.ConfigPath;
            result["searchResultCount"] = searchResults.Count;
            return result;
        }));

        // 2. Check Outdated NuGet Packages + One-Click Upgrade
        subs.Add(host.Commands.Register("awacode.csharp.nuget.checkOutdated", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var settings = host.GetSettings();
            var snap = Scan(Roots(args));
            var endpoints = GetNuGetEndpoints(args);

            var installedOrder = new List<InstalledGroup>();
            var installedMap = new Dictionary<string, InstalledGroup>(StringComparer.Ordinal);
            foreach (var proj in snap.Projects)
            {
                var cpmPath = IsCpmEnabledForProject(proj, snap);
                foreach (var pkg in proj.PackageReferences)
                {
                    // Upgrading a range, wildcard or $(Property) would overwrite what the author meant.
                    if (!ProjectFileEditor.IsPlainVersion(pkg.ResolvedVersion) || pkg.VersionSource == "global") continue;
                    var key = pkg.Id.ToLowerInvariant();
                    if (!installedMap.TryGetValue(key, out var entry))
                    {
                        entry = new InstalledGroup(pkg.Id, pkg.ResolvedVersion, cpmPath);
                        installedMap[key] = entry;
                        installedOrder.Add(entry);
                    }
                    if (!entry.ProjectPaths.Contains(proj.FilePath))
                    {
                        entry.ProjectNames.Add(proj.Name);
                        entry.ProjectPaths.Add(proj.FilePath);
                    }
                    if (string.IsNullOrEmpty(entry.CpmPropsPath) && !string.IsNullOrEmpty(cpmPath)) entry.CpmPropsPath = cpmPath;
                }
            }

            var entries = new List<OutdatedPackageEntry>();
            const int concurrency = 6;
            for (int i = 0; i < installedOrder.Count; i += concurrency)
            {
                var batch = await Task.WhenAll(installedOrder.Skip(i).Take(concurrency).Select(async item =>
                {
                    try
                    {
                        var verInfo = await NuGetClient.FetchNuGetPackageVersionsAsync(item.Id, new NuGetClientOptions { FlatContainerUrl = endpoints.FlatContainerUrl }, ct);
                        var latest = verInfo.LatestStable ?? verInfo.LatestPrerelease ?? item.InstalledVersion;
                        return item.ToEntry(latest, NuGetClient.CompareNuGetVersions(item.InstalledVersion, latest) < 0);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        return item.ToEntry(item.InstalledVersion, false);
                    }
                }));
                entries.AddRange(batch);
            }

            var outdated = entries.Where(static e => e.IsOutdated).OrderBy(static e => e.Id, SolutionNodeCompat.LocaleComparer).ToList();
            var upgraded = new JsonArray();
            var tooling = ServerDetector.DetectCSharpTooling(settings);
            var useDotnetCli = CommandJs.Bool(args, "useDotnetCli");

            async Task ApplyUpgradeAsync(OutdatedPackageEntry target)
            {
                foreach (var projPath in target.ProjectPaths)
                {
                    var proj = snap.Projects.FirstOrDefault(p => p.FilePath == projPath);
                    if (proj is null) continue;
                    await InstallPackageWithCpmAwarenessAsync(proj, target.Id, target.LatestVersion, target.CpmPropsPath, tooling.Dotnet.Path, useDotnetCli, ct);
                }
                upgraded.Add((JsonNode)new JsonObject { ["id"] = target.Id, ["from"] = target.InstalledVersion, ["to"] = target.LatestVersion });
            }

            var upgradePackageId = CommandJs.Str(args, "upgradePackageId");
            if (CommandJs.Truthy(args, "upgradeAll"))
            {
                foreach (var item in outdated) await ApplyUpgradeAsync(item);
            }
            else if (!string.IsNullOrEmpty(upgradePackageId))
            {
                var found = outdated.FirstOrDefault(o => o.Id.ToLowerInvariant() == upgradePackageId.ToLowerInvariant());
                if (found is not null) await ApplyUpgradeAsync(found);
            }
            else if (!CommandJs.Truthy(args, "nonInteractive") && outdated.Count > 0)
            {
                var items = outdated.Select(static o => new QuickPickItem($"{o.Id}: {o.InstalledVersion} → {o.LatestVersion}")
                {
                    Description = string.Join(", ", o.ProjectNames),
                    Detail = !string.IsNullOrEmpty(o.CpmPropsPath) ? $"CPM: {o.CpmPropsPath}" : o.ProjectPaths.FirstOrDefault(),
                }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = $"Outdated NuGet Packages ({outdated.Count}) — Select to Upgrade",
                    PlaceHolder = "Pick a package to upgrade to latest stable version",
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index >= 0) await ApplyUpgradeAsync(outdated[index]);
            }

            if (upgraded.Count > 0) onMutated?.Invoke();

            return new JsonObject
            {
                ["ok"] = true,
                ["checkedCount"] = entries.Count,
                ["outdatedCount"] = outdated.Count,
                ["outdated"] = CommandJs.Array(outdated.Select(static o => (JsonNode?)o.ToJson())),
                ["upgraded"] = upgraded,
            };
        }));

        // 3. Remove NuGet Package (CPM-aware)
        subs.Add(host.Commands.Register("awacode.csharp.nuget.removePackage", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var snap = Scan(Roots(args));

            var allInstalled = new List<(ParsedProject Project, string Id, string? Version)>();
            foreach (var proj in snap.Projects)
            {
                foreach (var pkg in proj.PackageReferences)
                {
                    if (pkg.VersionSource == "global") continue;
                    allInstalled.Add((proj, pkg.Id, pkg.ResolvedVersion));
                }
            }

            var projectPathArg = CommandJs.Str(args, "projectPath");
            var targetProject = !string.IsNullOrEmpty(projectPathArg)
                ? snap.Projects.FirstOrDefault(p => SolutionNodeCompat.Resolve(p.FilePath) == SolutionNodeCompat.Resolve(projectPathArg))
                : null;
            var packageId = CommandJs.Str(args, "packageId");

            if (targetProject is null || string.IsNullOrEmpty(packageId))
            {
                var candidates = targetProject is not null
                    ? allInstalled.Where(i => i.Project.FilePath == targetProject.FilePath).ToList()
                    : allInstalled;
                if (candidates.Count == 0)
                {
                    await host.NotifyAsync(NotifyLevel.Info, "No removable NuGet packages found.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-packages" };
                }
                var items = candidates.Select(static c => new QuickPickItem(SolutionNodeCompat.JsTrim($"{c.Id} {c.Version ?? ""}"))
                {
                    Description = c.Project.Name,
                    Detail = c.Project.FilePath,
                }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Remove NuGet Package (移除 NuGet 包)",
                    PlaceHolder = "Select package to remove",
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index < 0) return CommandJs.Cancelled();
                targetProject = candidates[index].Project;
                packageId = candidates[index].Id;
            }

            var rawProj = await File.ReadAllTextAsync(targetProject.FilePath, ct);
            var removedProj = NuGetClient.RemoveCsprojPackageReference(rawProj, packageId);
            if (removedProj.Changed) await File.WriteAllTextAsync(targetProject.FilePath, removedProj.Xml, ct);

            var prunedFromCpm = false;
            var cpmPath = IsCpmEnabledForProject(targetProject, snap);
            if (cpmPath is not null && (CommandJs.Bool(args, "pruneUnusedCpm") ?? true))
            {
                var targetResolved = SolutionNodeCompat.Resolve(targetProject.FilePath);
                var idLower = packageId.ToLowerInvariant();
                var stillUsedElsewhere = snap.Projects.Any(p =>
                    SolutionNodeCompat.Resolve(p.FilePath) != targetResolved
                    && p.PackageReferences.Any(pr => pr.Id.ToLowerInvariant() == idLower));
                if (!stillUsedElsewhere && File.Exists(cpmPath))
                {
                    var rawProps = await File.ReadAllTextAsync(cpmPath, ct);
                    var pruned = NuGetClient.RemoveCpmPackageVersion(rawProps, packageId);
                    if (pruned.Changed)
                    {
                        await File.WriteAllTextAsync(cpmPath, pruned.Xml, ct);
                        prunedFromCpm = true;
                    }
                }
            }

            onMutated?.Invoke();
            await host.NotifyAsync(NotifyLevel.Info,
                $"Removed {packageId} from {targetProject.Name}{(prunedFromCpm ? " (and pruned Directory.Packages.props)" : "")}.");

            return new JsonObject
            {
                ["ok"] = true,
                ["removedFromProject"] = removedProj.Changed,
                ["prunedFromCpm"] = prunedFromCpm,
                ["projectPath"] = targetProject.FilePath,
                ["packageId"] = packageId,
            };
        }));
    }
}
