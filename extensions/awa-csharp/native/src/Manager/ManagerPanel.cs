using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>
/// The solution / NuGet manager: one webview tab talking JSON requests to <see cref="WorkspaceOperations"/>.
/// Page → extension: <c>{ id, method, params }</c> or <c>{ cancel: id }</c>. Extension → page:
/// <c>{ id, result }</c>, <c>{ id, error }</c>, <c>{ event: "state" | "navigate" | "progress", data }</c>.
/// </summary>
internal sealed class ManagerPanel : IDisposable
{
    private readonly WorkspaceOperations operations;
    private readonly Func<string?> startupProject;
    private readonly Dictionary<int, CancellationTokenSource> running = [];
    private WebviewPanel? panel;
    private bool pageReady;
    private JsonObject? pendingNavigation;

    public ManagerPanel(WorkspaceOperations operations, Func<string?> startupProject)
    {
        this.operations = operations;
        this.startupProject = startupProject;
    }

    private CSharpHost Host => operations.Host;

    /// <summary>Opens or reveals the panel at <paramref name="target"/>: <c>{ tab, project?, packageId?, view? }</c>.</summary>
    public void Show(JsonObject target)
    {
        if (panel is null)
        {
            var created = Host.Window.CreateWebviewPanel("awacode.csharp.manager", "解决方案与 NuGet", new WebviewPanelOptions
            {
                ViewColumn = WebviewViewColumn.Active,
                PreserveFocus = false,
                EnableScripts = true,
                RetainContextWhenHidden = true,
            });
            panel = created;
            pageReady = false;
            created.DidReceiveMessage += message => _ = OnMessageAsync(message);
            created.DidDispose += () =>
            {
                panel = null;
                foreach (var cts in running.Values) cts.Cancel();
            };
            created.Html = LoadHtml();
        }
        else
        {
            panel.Reveal();
        }
        if (pageReady) Post("navigate", target);
        else pendingNavigation = target;
    }

    /// <summary>Sends the current workspace to an open panel.</summary>
    public void PublishState(WorkspaceModelSnapshot snapshot)
    {
        if (panel is not null && pageReady) Post("state", BuildState(snapshot));
    }

    public void Dispose() => panel?.Dispose();

    internal static string LoadHtml()
    {
        using var stream = typeof(ManagerPanel).Assembly.GetManifestResourceStream("manager.html")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("{{nonce}}", Convert.ToHexString(RandomNumberGenerator.GetBytes(16)), StringComparison.Ordinal);
    }

    private void Post(string name, JsonNode data) => Send(new JsonObject { ["event"] = name, ["data"] = data });

    private void Send(JsonObject message) => _ = panel?.PostMessageAsync(message);

    private async Task OnMessageAsync(JsonElement message)
    {
        if (CommandJs.Int(message, "cancel") is { } cancel)
        {
            if (running.TryGetValue(cancel, out var target)) target.Cancel();
            return;
        }
        if (CommandJs.Int(message, "id") is not { } id || CommandJs.Str(message, "method") is not { } method) return;
        using var cts = new CancellationTokenSource();
        running[id] = cts;
        try
        {
            var result = await HandleAsync(method, CommandJs.Prop(message, "params"), cts.Token).ConfigureAwait(true);
            Send(new JsonObject { ["id"] = id, ["result"] = result });
        }
        catch (OperationCanceledException)
        {
            Send(new JsonObject { ["id"] = id, ["error"] = "已取消", ["cancelled"] = true });
        }
        catch (Exception ex)
        {
            if (ex is not SolutionEditException) Host.Log($"Manager request {method} failed: {ex}");
            Send(new JsonObject { ["id"] = id, ["error"] = ex.Message });
        }
        finally
        {
            running.Remove(id);
        }
    }

    /// <summary>Executes one page request. Paths are validated against the workspace by the operations.</summary>
    internal async Task<JsonNode?> HandleAsync(string method, JsonElement? p, CancellationToken ct)
    {
        string Need(string name) => CommandJs.Str(p, name) is { Length: > 0 } value ? value : throw new SolutionEditException($"缺少参数 {name}。");
        string Folder(string name = "folder") => CommandJs.Str(p, name) ?? "/";

        switch (method)
        {
            case "ready":
            {
                pageReady = true;
                var state = BuildState(await operations.SnapshotAsync().ConfigureAwait(true));
                if (pendingNavigation is not null) state["navigate"] = pendingNavigation;
                pendingNavigation = null;
                return state;
            }
            case "refresh":
                operations.Feeds.ClearCache();
                await operations.RefreshAsync().ConfigureAwait(true);
                return null;

            case "solution.activate": await operations.SetActiveSolutionAsync(Need("path")).ConfigureAwait(true); return null;
            case "folder.add": await operations.AddFolderAsync(Folder(), Need("name"), ct).ConfigureAwait(true); return null;
            case "folder.rename": await operations.RenameFolderAsync(Folder(), Need("name"), ct).ConfigureAwait(true); return null;
            case "folder.remove": await operations.RemoveFolderAsync(Folder(), ct).ConfigureAwait(true); return null;
            case "project.move": await operations.MoveProjectAsync(Need("project"), Folder(), ct).ConfigureAwait(true); return null;
            case "project.add": await operations.AddProjectAsync(Need("project"), Folder(), ct).ConfigureAwait(true); return null;
            case "project.remove": await operations.RemoveProjectAsync(Need("project"), ct).ConfigureAwait(true); return null;
            case "project.startup": await operations.SetStartupProjectAsync(Need("project")).ConfigureAwait(true); return null;
            case "item.candidates":
                return CommandJs.StringArray(WorkspaceOperations.SolutionItemCandidates(await operations.SnapshotAsync().ConfigureAwait(true)));
            case "item.add": await operations.AddItemAsync(Folder(), Need("path"), ct).ConfigureAwait(true); return null;
            case "item.remove": await operations.RemoveItemAsync(Folder(), Need("path"), ct).ConfigureAwait(true); return null;
            case "solution.migrate": return JsonValue.Create(await operations.MigrateToSlnxAsync(ct).ConfigureAwait(true));
            case "solution.filter":
                return JsonValue.Create(await operations.CreateFilterAsync(Need("name"), CommandJs.StringList(p, "projects"), ct).ConfigureAwait(true));
            case "reference.add": await operations.AddProjectReferenceAsync(Need("project"), Need("target"), ct).ConfigureAwait(true); return null;
            case "reference.remove": await operations.RemoveProjectReferenceAsync(Need("project"), Need("target"), ct).ConfigureAwait(true); return null;
            case "properties.get": return Properties(await operations.SnapshotAsync().ConfigureAwait(true), Need("project"));
            case "properties.set":
            {
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                if (CommandJs.Prop(p, "values") is { ValueKind: JsonValueKind.Object } map)
                {
                    foreach (var property in map.EnumerateObject())
                        values[property.Name] = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString()! : "";
                }
                await operations.SetPropertiesAsync(Need("project"), values, ct).ConfigureAwait(true);
                return null;
            }

            case "nuget.search": return await SearchAsync(p, ct).ConfigureAwait(true);
            case "nuget.metadata": return await MetadataAsync(Need("id"), CommandJs.Str(p, "source"), ct).ConfigureAwait(true);
            case "nuget.check": return await CheckAsync(CommandJs.Truthy(p, "prerelease"), ct).ConfigureAwait(true);
            case "nuget.install":
            {
                var requests = new List<(string, string, IReadOnlyList<string>)>();
                if (CommandJs.Prop(p, "packages") is { ValueKind: JsonValueKind.Array } packages)
                {
                    foreach (var item in packages.EnumerateArray())
                        requests.Add((CommandJs.Str(item, "id") ?? "", CommandJs.Str(item, "version") ?? "", CommandJs.StringList(item, "projects")));
                }
                if (requests.Count == 0 || requests.Any(static r => r.Item3.Count == 0)) throw new SolutionEditException("请选择至少一个项目。");
                return Changes(await operations.InstallAsync(requests, restore: true, ct).ConfigureAwait(true));
            }
            case "nuget.uninstall":
                return Changes(await operations.UninstallAsync(Need("id"), CommandJs.StringList(p, "projects"), restore: true, ct).ConfigureAwait(true));
            case "nuget.restore":
                return await operations.RestoreAsync(ct).ConfigureAwait(true) is { } error ? throw new SolutionEditException(error) : null;
            case "nuget.audit": return Findings(await operations.AuditAsync(ct).ConfigureAwait(true));
            case "source.change":
                await operations.ChangeSourceAsync(Need("action"), Need("name"), CommandJs.Str(p, "url"), CommandJs.Truthy(p, "workspace"), ct).ConfigureAwait(true);
                return null;

            case "open.file":
            {
                string path = SolutionNodeCompat.Resolve(Need("path"));
                var snapshot = await operations.SnapshotAsync().ConfigureAwait(true);
                bool known = snapshot.WorkspaceRoots.Any(r => CSharpWorkspaceModel.IsUnderDir(path, r)) || operations.FeedConfiguration(snapshot).ConfigPaths.Contains(path);
                if (!known) throw new SolutionEditException("只能打开工作区中的文件。");
                await Host.OpenAndShowFileAsync(path).ConfigureAwait(true);
                return null;
            }
            case "open.url": OpenExternal(Need("url")); return null;
            case "command":
            {
                // Existing commands with their own native UI.
                string command = Need("name");
                if (command is not ("newProject" or "newSolution" or "solutionExplorer.buildProject" or "solutionExplorer.runProject" or "test.runProject"))
                    throw new SolutionEditException("不支持的命令。");
                string? project = CommandJs.Str(p, "project");
                await Host.ExecuteCommandAsync("awacode.csharp." + command, project is null ? [] : [new JsonObject { ["projectPath"] = project }]).ConfigureAwait(true);
                return null;
            }
            default: throw new SolutionEditException($"未知请求 {method}。");
        }
    }

    // ------------------------------------------------------------------ state

    internal JsonObject BuildState(WorkspaceModelSnapshot snapshot)
    {
        var solution = snapshot.ActiveSolution;
        string? startup = startupProject();
        string root = solution is not null ? SolutionNodeCompat.Dirname(solution.EditPath) : snapshot.WorkspaceRoots.FirstOrDefault() ?? "/";
        var known = snapshot.Projects.ToDictionary(static p => SolutionNodeCompat.Resolve(p.FilePath), StringComparer.Ordinal);
        var entries = new Dictionary<string, SolutionProjectEntry>(StringComparer.Ordinal);
        foreach (var entry in solution?.Projects ?? []) entries[SolutionNodeCompat.Resolve(entry.FullPath)] = entry;

        var projects = new JsonArray();
        foreach (var (path, project) in known)
        {
            entries.TryGetValue(path, out var entry);
            projects.Add((JsonNode)new JsonObject
            {
                ["path"] = path,
                ["name"] = project.Name,
                ["relative"] = SolutionNodeCompat.Relative(root, path),
                ["inSolution"] = entry is not null,
                ["folder"] = entry is null ? null : SolutionExplorerProvider.NormalizeFolderPath(entry.FolderPath),
                ["frameworks"] = CommandJs.StringArray(project.TargetFrameworks),
                ["output"] = project.OutputType,
                ["test"] = project.IsTestProject,
                ["executable"] = project.IsExecutable,
                ["startup"] = startup is not null && path == startup,
                ["central"] = PackageManager.CentralFile(project, snapshot),
                ["references"] = CommandJs.Array(project.ProjectReferences.Select(static r =>
                    (JsonNode?)new JsonObject { ["name"] = r.Name, ["path"] = SolutionNodeCompat.Resolve(r.FullPath), ["missing"] = !File.Exists(r.FullPath) })),
            });
        }
        foreach (var (path, entry) in entries.Where(e => !known.ContainsKey(e.Key)))
        {
            projects.Add((JsonNode)new JsonObject
            {
                ["path"] = path,
                ["name"] = entry.Name,
                ["relative"] = entry.RelativePath,
                ["inSolution"] = true,
                ["folder"] = SolutionExplorerProvider.NormalizeFolderPath(entry.FolderPath),
                ["missing"] = true,
                ["frameworks"] = new JsonArray(),
                ["references"] = new JsonArray(),
            });
        }

        NuGetFeedConfiguration? feeds = null;
        string? feedError = null;
        try
        {
            feeds = operations.FeedConfiguration(snapshot);
        }
        catch (SolutionEditException ex)
        {
            feedError = ex.Message;
        }

        return new JsonObject
        {
            ["trusted"] = Host.Workspace.IsTrusted,
            ["solution"] = solution is null ? null : new JsonObject
            {
                ["name"] = solution.Name,
                ["path"] = solution.FilePath,
                ["file"] = Path.GetFileName(solution.FilePath),
                ["editPath"] = solution.EditPath,
                ["format"] = solution.Format,
                ["filter"] = solution.BaseSolutionPath is not null,
            },
            ["solutions"] = CommandJs.Array(snapshot.Solutions.Select(s => (JsonNode?)new JsonObject
            {
                ["path"] = s.FilePath,
                ["label"] = SolutionNodeCompat.Relative(snapshot.WorkspaceRoots.FirstOrDefault(r => CSharpWorkspaceModel.IsUnderDir(s.FilePath, r)) ?? root, s.FilePath),
            })),
            ["folders"] = CommandJs.StringArray(solution is null ? [] : SolutionExplorerProvider.CollectAllFolderPaths(solution).Order(SolutionNodeCompat.LocaleComparer)),
            ["items"] = CommandJs.Array((solution?.Items ?? []).Select(static i => (JsonNode?)new JsonObject
            {
                ["folder"] = SolutionExplorerProvider.NormalizeFolderPath(i.FolderPath), ["path"] = i.RelativePath, ["full"] = i.FullPath, ["missing"] = !File.Exists(i.FullPath),
            })),
            ["projects"] = projects,
            ["packages"] = CommandJs.Array(PackageManager.Installed(snapshot).Select(static p => (JsonNode?)PackageJson(p))),
            ["feeds"] = CommandJs.Array((feeds?.Feeds ?? []).Select(static f => (JsonNode?)new JsonObject
            {
                ["name"] = f.Name,
                ["url"] = f.Url,
                ["enabled"] = f.Enabled,
                ["config"] = f.ConfigPath,
                ["credential"] = f.Credential is not null,
                ["problem"] = f.CredentialProblem,
            })),
            ["mapping"] = feeds?.SourceMapping.Count > 0,
            ["feedError"] = feedError,
        };
    }

    private static JsonObject PackageJson(InstalledPackage package) => new()
    {
        ["id"] = package.Id,
        ["versions"] = CommandJs.StringArray(package.Versions),
        ["references"] = CommandJs.Array(package.References.Select(static r => (JsonNode?)new JsonObject
        {
            ["project"] = SolutionNodeCompat.Resolve(r.Project.FilePath), ["version"] = r.Version, ["source"] = r.Source, ["editable"] = r.Editable,
        })),
    };

    private static JsonArray Properties(WorkspaceModelSnapshot snapshot, string path)
    {
        var project = WorkspaceOperations.RequireProject(snapshot, path);
        string xml = TextFile.Read(project.FilePath).Text;
        var inherited = snapshot.DirectoryBuildProps.FirstOrDefault(d => d.FilePath == project.DirectoryBuildPropsPath)?.Properties;
        return CommandJs.Array(ProjectFileEditor.EditableProperties.Select(p => (JsonNode?)new JsonObject
        {
            ["name"] = p.Name,
            ["label"] = p.Label,
            ["options"] = CommandJs.StringArray(p.Options),
            ["value"] = ProjectFileEditor.GetProperty(xml, p.Name) ?? "",
            ["inherited"] = inherited?.GetValueOrDefault(p.Name),
        }));
    }

    // ------------------------------------------------------------------ packages

    private async Task<JsonNode?> SearchAsync(JsonElement? p, CancellationToken ct)
    {
        var configuration = operations.FeedConfiguration(await operations.SnapshotAsync().ConfigureAwait(true));
        string? source = CommandJs.Str(p, "source");
        var feeds = configuration.Feeds.Where(f => f.Enabled && (string.IsNullOrEmpty(source) || f.Name == source)).ToList();
        if (feeds.Count == 0) throw new SolutionEditException("没有已启用的包源。");
        var page = await operations.Feeds.SearchAsync(feeds, CommandJs.Str(p, "query") ?? "", Math.Max(0, CommandJs.Int(p, "skip") ?? 0), 25,
            CommandJs.Truthy(p, "prerelease"), ct).ConfigureAwait(true);
        return new JsonObject
        {
            ["hits"] = CommandJs.Array(page.Hits.Select(static h => (JsonNode?)new JsonObject
            {
                ["id"] = h.Id,
                ["version"] = h.Version,
                ["description"] = h.Description,
                ["authors"] = h.Authors,
                ["icon"] = h.IconUrl,
                ["downloads"] = NuGetClient.FormatDownloadCount(h.TotalDownloads),
                ["verified"] = h.Verified,
                ["feed"] = h.Feed,
            })),
            ["more"] = page.HasMore,
            ["errors"] = CommandJs.StringArray(page.Errors.Select(static e => $"{e.Feed}: {e.Message}")),
        };
    }

    private async Task<JsonNode?> MetadataAsync(string id, string? source, CancellationToken ct)
    {
        var configuration = operations.FeedConfiguration(await operations.SnapshotAsync().ConfigureAwait(true));
        var feeds = configuration.FeedsFor(id);
        // Browsing one source shows that source's versions even when mapping would restore from another.
        if (configuration.Feeds.FirstOrDefault(f => f.Enabled && f.Name == source) is { } chosen) feeds = [chosen];
        var metadata = await operations.Feeds.GetMetadataAsync(feeds, id, ct).ConfigureAwait(true)
            ?? throw new SolutionEditException($"在已启用的源中没有找到 {id}。");
        return new JsonObject
        {
            ["id"] = metadata.Id,
            ["feed"] = metadata.Feed,
            ["stable"] = metadata.Latest(false),
            ["latest"] = metadata.Latest(true),
            ["versions"] = CommandJs.Array(metadata.Versions.Reverse().Select(static v => (JsonNode?)VersionJson(v))),
        };
    }

    private static JsonObject VersionJson(NuGetVersionInfo v) => new()
    {
        ["version"] = v.Version,
        ["listed"] = v.Listed,
        ["prerelease"] = NuGetClient.IsPrereleaseVersion(v.Version),
        ["published"] = v.Published?.Length >= 10 ? v.Published[..10] : null,
        ["description"] = v.Description,
        ["authors"] = v.Authors,
        ["license"] = v.License,
        ["url"] = v.ProjectUrl,
        ["icon"] = v.IconUrl,
        ["tags"] = v.Tags,
        ["vulnerabilities"] = CommandJs.Array(v.Vulnerabilities.Select(static x => (JsonNode?)new JsonObject { ["severity"] = x.Severity, ["url"] = x.AdvisoryUrl })),
        ["deprecation"] = v.Deprecation is { } d ? new JsonObject { ["reasons"] = d.Reasons, ["message"] = d.Message, ["alternate"] = d.AlternateId } : null,
        ["dependencies"] = CommandJs.Array(v.DependencyGroups.Select(static g => (JsonNode?)new JsonObject
        {
            ["framework"] = g.TargetFramework,
            ["packages"] = CommandJs.Array(g.Dependencies.Select(static x => (JsonNode?)new JsonObject { ["id"] = x.Id, ["range"] = x.Range })),
        })),
    };

    private async Task<JsonNode?> CheckAsync(bool prerelease, CancellationToken ct)
    {
        var snapshot = await operations.SnapshotAsync().ConfigureAwait(true);
        var packages = PackageManager.Installed(snapshot);
        var statuses = await operations.Packages.CheckAsync(packages, operations.FeedConfiguration(snapshot), prerelease,
            done => Post("progress", new JsonObject { ["text"] = $"正在检查 {done}/{packages.Count}" }), ct).ConfigureAwait(true);
        return CommandJs.Array(statuses.Select(static s => (JsonNode?)new JsonObject
        {
            ["id"] = s.Package.Id,
            ["latest"] = s.LatestVersion,
            ["error"] = s.Error,
            ["outdated"] = CommandJs.StringArray(s.Outdated.Select(static r => SolutionNodeCompat.Resolve(r.Project.FilePath))),
            ["vulnerable"] = s.Package.Versions.Any(v => s.Metadata?.Find(v)?.Vulnerabilities.Count > 0),
            ["deprecated"] = s.Package.Versions.Any(v => s.Metadata?.Find(v)?.Deprecation is not null),
        }));
    }

    private static JsonObject Changes((IReadOnlyList<PackageChange> Changes, string? RestoreError) result) => new()
    {
        ["count"] = result.Changes.Count,
        ["restoreError"] = result.RestoreError,
    };

    internal static JsonArray Findings(IEnumerable<AuditFinding> findings) => CommandJs.Array(findings.Select(static f => (JsonNode?)new JsonObject
    {
        ["id"] = f.Id,
        ["version"] = f.Version,
        ["project"] = SolutionNodeCompat.Resolve(f.ProjectPath),
        ["framework"] = f.Framework,
        ["transitive"] = f.Transitive,
        ["kind"] = f.Kind,
        ["severity"] = f.Severity,
        ["detail"] = f.Detail,
    }));

    /// <summary>Opens a web page in the system browser. Only https: package metadata is untrusted input.</summary>
    private static void OpenExternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) throw new SolutionEditException("只能打开 https 链接。");
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }
            : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { ArgumentList = { uri.AbsoluteUri } };
        try
        {
            using var process = Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new SolutionEditException($"无法打开浏览器：{ex.Message}");
        }
    }
}
