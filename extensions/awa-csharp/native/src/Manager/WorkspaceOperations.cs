using System.Text.Json;

namespace AwaCSharp;

/// <summary>
/// Solution and package operations shared by the commands and the manager panel. Mutations run one at a time, save
/// affected open editors first and publish a fresh workspace snapshot afterwards. <see cref="SolutionEditException"/>
/// carries messages meant for the user. Used from the extension thread.
/// </summary>
internal sealed class WorkspaceOperations : IDisposable
{
    private readonly CSharpWorkspaceModel model;
    private readonly Action<WorkspaceModelSnapshot> publish;
    private readonly SemaphoreSlim gate = new(1, 1);

    public WorkspaceOperations(CSharpHost host, CSharpWorkspaceModel model, Action<WorkspaceModelSnapshot> publish, NuGetFeedClient? feeds = null)
    {
        Host = host;
        this.model = model;
        this.publish = publish;
        Feeds = feeds ?? new NuGetFeedClient();
        Packages = new PackageManager(Feeds);
    }

    public CSharpHost Host { get; }
    public NuGetFeedClient Feeds { get; }
    public PackageManager Packages { get; }

    public void Dispose()
    {
        Feeds.Dispose();
        gate.Dispose();
    }

    // ------------------------------------------------------------------ state

    public async Task<WorkspaceModelSnapshot> RefreshAsync()
    {
        var snapshot = await Task.Run(() => CommandJs.ScanWorkspace(Host, model)).ConfigureAwait(true);
        publish(snapshot);
        return snapshot;
    }

    public async Task<WorkspaceModelSnapshot> SnapshotAsync() => model.GetSnapshot() ?? await RefreshAsync().ConfigureAwait(true);

    public static ParsedSolution RequireSolution(WorkspaceModelSnapshot snapshot) =>
        snapshot.ActiveSolution ?? throw new SolutionEditException("没有活动解决方案，请先新建或选择一个 .slnx / .sln。");

    public static ParsedProject RequireProject(WorkspaceModelSnapshot snapshot, string? path) =>
        FindProject(snapshot, path) ?? throw new SolutionEditException($"工作区中没有项目 {path}。");

    public static ParsedProject? FindProject(WorkspaceModelSnapshot snapshot, string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        path = SolutionNodeCompat.Resolve(path);
        return snapshot.Projects.FirstOrDefault(p => SolutionNodeCompat.Resolve(p.FilePath) == path);
    }

    /// <summary>Directory whose nuget.config chain and dotnet commands apply.</summary>
    private string WorkingDirectory(WorkspaceModelSnapshot snapshot) =>
        snapshot.ActiveSolution is { } sln ? SolutionNodeCompat.Dirname(sln.EditPath)
        : snapshot.WorkspaceRoots.FirstOrDefault() ?? Host.GetWorkspaceRoots().FirstOrDefault() ?? throw new SolutionEditException("请先打开一个工作区文件夹。");

    /// <summary>
    /// Feeds of the workspace. An untrusted workspace's own nuget.config is ignored: it could send environment variables
    /// or stored credentials to a server of its choice.
    /// </summary>
    public NuGetFeedConfiguration FeedConfiguration(WorkspaceModelSnapshot snapshot)
    {
        var settings = Host.GetSettings();
        return NuGetFeedConfiguration.Load(Host.Workspace.IsTrusted ? WorkingDirectory(snapshot) : null)
            .WithOverrides(settings.NugetSearchUrl, settings.NugetFlatContainerUrl);
    }

    private void RequireTrust()
    {
        if (!Host.Workspace.IsTrusted) throw new SolutionEditException("工作区未受信任。信任此工作区后才能修改项目或运行 dotnet。");
    }

    /// <summary>Runs one mutation exclusively and refreshes the workspace even when it failed half-way.</summary>
    private async Task<T> MutateAsync<T>(Func<WorkspaceModelSnapshot, Task<T>> work, CancellationToken cancellation)
    {
        RequireTrust();
        await gate.WaitAsync(cancellation).ConfigureAwait(true);
        try
        {
            // Never edit from a stale picture: files may have changed since the last scan.
            var snapshot = await Task.Run(() => CommandJs.ScanWorkspace(Host, model)).ConfigureAwait(true);
            try
            {
                return await work(snapshot).ConfigureAwait(true);
            }
            finally
            {
                await RefreshAsync().ConfigureAwait(true);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private Task MutateAsync(Func<WorkspaceModelSnapshot, Task> work, CancellationToken cancellation) =>
        MutateAsync(async s =>
        {
            await work(s).ConfigureAwait(true);
            return true;
        }, cancellation);

    /// <summary>Unsaved editor text must reach the disk before the file is edited there.</summary>
    private async Task SaveOpenAsync(IEnumerable<string> paths)
    {
        var wanted = paths.Select(static p => SolutionNodeCompat.Resolve(p)).ToHashSet(StringComparer.Ordinal);
        foreach (var document in Host.Workspace.TextDocuments.Where(d => d.IsDirty && d.Uri.IsFile && wanted.Contains(SolutionNodeCompat.Resolve(d.Uri.LocalPath))).ToList())
        {
            if (!await Host.Workspace.SaveAsync(document.Uri).ConfigureAwait(true))
                throw new SolutionEditException($"{Path.GetFileName(document.Uri.LocalPath)} 有未保存的修改且保存失败，请先处理。");
        }
    }

    private async Task EditFileAsync(string path, Func<string, string> edit)
    {
        await SaveOpenAsync([path]).ConfigureAwait(true);
        TextFile.Edit(path, edit);
    }

    private Task EditSolutionAsync(WorkspaceModelSnapshot snapshot, Func<string, bool, string> edit)
    {
        string path = RequireSolution(snapshot).EditPath;
        return EditFileAsync(path, text => edit(text, SolutionFileEditor.IsSlnx(path)));
    }

    private string Dotnet() => ServerDetector.DetectCSharpTooling(Host.GetSettings()).Dotnet.Path
        ?? throw new SolutionEditException("未找到 dotnet CLI。");

    private async Task<CliRunResult> DotnetAsync(string cwd, IReadOnlyList<string> args, CancellationToken cancellation, bool stream = true)
    {
        RequireTrust();
        Host.Log($"Running: dotnet {string.Join(' ', args)}");
        return await DotnetCliCommands.RunDotnetAsync(Dotnet(), args, cwd, cancellation: cancellation, onOutput: stream ? Host.AppendOutput : null).ConfigureAwait(true);
    }

    /// <summary>Last lines of a failed run: enough to understand the problem; the output channel has the rest.</summary>
    private static string FailureText(CliRunResult result)
    {
        var lines = result.CombinedOutput.Split('\n').Select(static l => l.Trim()).Where(static l => l.Length > 0).ToList();
        var errors = lines.Where(static l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).Distinct().Take(5).ToList();
        return string.Join('\n', errors.Count > 0 ? errors : lines.TakeLast(5));
    }

    // ------------------------------------------------------------------ solution structure

    public Task SetActiveSolutionAsync(string path) => SetActiveAsync(SolutionNodeCompat.Resolve(path));

    private async Task SetActiveAsync(string path)
    {
        await Host.WorkspaceStore.UpdateAsync(CSharpWorkspaceModel.StateActiveSolution, path).ConfigureAwait(true);
        await Host.UpdateSettingAsync("defaultSolution", path, SettingScope.Workspace).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }

    public async Task SetStartupProjectAsync(string path)
    {
        string project = RequireProject(await SnapshotAsync().ConfigureAwait(true), path).FilePath;
        await Host.WorkspaceStore.UpdateAsync(SolutionExplorerProvider.StateStartupProject, project).ConfigureAwait(true);
        await Host.UpdateSettingAsync("startupProject", project, SettingScope.Workspace).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }

    public Task AddFolderAsync(string parent, string name, CancellationToken ct) => MutateAsync(s =>
    {
        if (SolutionFileEditor.ValidateFolderName(name) is { } error) throw new SolutionEditException(error);
        return EditSolutionAsync(s, (text, slnx) => SolutionFileEditor.AddFolder(text, slnx, SolutionFileEditor.Normalize(parent) + name.Trim()));
    }, ct);

    public Task RenameFolderAsync(string folder, string name, CancellationToken ct) =>
        MutateAsync(s => EditSolutionAsync(s, (text, slnx) => SolutionFileEditor.RenameFolder(text, slnx, folder, name)), ct);

    public Task RemoveFolderAsync(string folder, CancellationToken ct) =>
        MutateAsync(s => EditSolutionAsync(s, (text, slnx) => SolutionFileEditor.RemoveFolder(text, slnx, folder)), ct);

    public Task MoveProjectAsync(string project, string folder, CancellationToken ct) => MutateAsync(s =>
        EditSolutionAsync(s, (text, slnx) => SolutionFileEditor.MoveProject(text, slnx, RelativeToSolution(s, project), folder)), ct);

    private static string RelativeToSolution(WorkspaceModelSnapshot snapshot, string path) => SolutionNodeCompat
        .Relative(SolutionNodeCompat.Dirname(RequireSolution(snapshot).EditPath), SolutionNodeCompat.Resolve(path)).Replace('\\', '/');

    public Task AddProjectAsync(string project, string? folder, CancellationToken ct) => MutateAsync(async s =>
    {
        var solution = RequireSolution(s);
        await SaveOpenAsync([solution.EditPath, solution.FilePath]).ConfigureAwait(true);
        var result = await ProjectWizardCommands.AddProjectFileToSolutionFileAsync(solution.FilePath, RequireProject(s, project).FilePath, Dotnet()).ConfigureAwait(true);
        if (!result.Ok) throw new SolutionEditException(result.Error ?? "添加失败。");
        if (!string.IsNullOrEmpty(folder))
            await EditSolutionAsync(s, (text, slnx) => SolutionFileEditor.MoveProject(text, slnx, RelativeToSolution(s, project), folder)).ConfigureAwait(true);
    }, ct);

    /// <summary>Takes a project out of the active solution (or filter). Files stay on disk; missing projects can be removed, too.</summary>
    public Task RemoveProjectAsync(string project, CancellationToken ct) => MutateAsync(async s =>
    {
        var solution = RequireSolution(s);
        string path = SolutionNodeCompat.Resolve(project);
        if (!solution.Projects.Any(p => SolutionNodeCompat.Resolve(p.FullPath) == path)) throw new SolutionEditException("该项目不在活动解决方案中。");
        await SaveOpenAsync([solution.EditPath, solution.FilePath]).ConfigureAwait(true);
        var result = await ProjectWizardCommands.RemoveProjectFileFromSolutionFileAsync(solution.FilePath, path, Dotnet()).ConfigureAwait(true);
        if (!result.Ok) throw new SolutionEditException(result.Error ?? "移除失败。");
    }, ct);

    public Task AddItemAsync(string folder, string file, CancellationToken ct) => MutateAsync(s =>
    {
        string full = SolutionNodeCompat.Resolve(SolutionNodeCompat.Dirname(RequireSolution(s).EditPath), file.Trim());
        if (!File.Exists(full)) throw new SolutionEditException($"文件不存在：{full}");
        return EditSolutionAsync(s, (text, slnx) => SolutionFileEditor.AddItem(text, slnx, folder, RelativeToSolution(s, full)));
    }, ct);

    public Task RemoveItemAsync(string folder, string file, CancellationToken ct) =>
        MutateAsync(s => EditSolutionAsync(s, (text, slnx) => SolutionFileEditor.RemoveItem(text, slnx, folder, file)), ct);

    /// <summary>Files next to the solution that are commonly linked as solution items and are not linked yet.</summary>
    public static IReadOnlyList<string> SolutionItemCandidates(WorkspaceModelSnapshot snapshot)
    {
        var solution = RequireSolution(snapshot);
        string directory = SolutionNodeCompat.Dirname(solution.EditPath);
        var linked = solution.Items.Select(static i => i.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            return
            [
                .. Directory.EnumerateFiles(directory).Select(static f => Path.GetFileName(f)!)
                    .Where(f => !linked.Contains(f) && f != ".DS_Store" && !f.EndsWith(".user", StringComparison.OrdinalIgnoreCase) && !IsSolutionFile(f))
                    .Order(StringComparer.OrdinalIgnoreCase).Take(200),
            ];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static bool IsSolutionFile(string path) =>
        path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || SolutionFilterFile.IsFilter(path);

    /// <summary>Converts the active <c>.sln</c> to <c>.slnx</c> with the SDK and activates it. The <c>.sln</c> is kept.</summary>
    public async Task<string> MigrateToSlnxAsync(CancellationToken ct)
    {
        string target = await MutateAsync(async s =>
        {
            string source = RequireSolution(s).EditPath;
            if (SolutionFileEditor.IsSlnx(source)) throw new SolutionEditException("活动解决方案已经是 .slnx。");
            string slnx = Path.ChangeExtension(source, ".slnx");
            if (File.Exists(slnx)) throw new SolutionEditException($"{Path.GetFileName(slnx)} 已存在。");
            await SaveOpenAsync([source]).ConfigureAwait(true);
            var result = await DotnetAsync(SolutionNodeCompat.Dirname(source), ["sln", source, "migrate"], ct).ConfigureAwait(true);
            if (!result.Ok || !File.Exists(slnx)) throw new SolutionEditException($"迁移失败：{FailureText(result)}");
            return slnx;
        }, ct).ConfigureAwait(true);
        await SetActiveAsync(target).ConfigureAwait(true);
        return target;
    }

    public Task<string> CreateFilterAsync(string name, IReadOnlyList<string> projects, CancellationToken ct) => MutateAsync(s =>
    {
        var solution = RequireSolution(s);
        name = name.Trim();
        if (SolutionFilterFile.IsFilter(name)) name = name[..^5];
        if (SolutionFileEditor.ValidateFolderName(name) is not null) throw new SolutionEditException("筛选器名称无效。");
        var paths = projects.Select(static p => SolutionNodeCompat.Resolve(p)).ToHashSet(StringComparer.Ordinal);
        var selected = solution.Projects.Where(p => paths.Contains(SolutionNodeCompat.Resolve(p.FullPath))).Select(static p => p.RelativePath).ToList();
        if (selected.Count == 0) throw new SolutionEditException("请至少选择一个项目。");
        string file = Path.Join(SolutionNodeCompat.Dirname(solution.EditPath), name + ".slnf");
        if (File.Exists(file)) throw new SolutionEditException($"{name}.slnf 已存在。");
        TextFile.Write(file, SolutionFilterFile.Build(file, solution.EditPath, selected));
        return Task.FromResult(file);
    }, ct);

    // ------------------------------------------------------------------ projects

    public Task AddProjectReferenceAsync(string project, string target, CancellationToken ct) => MutateAsync(s =>
    {
        var from = RequireProject(s, project);
        var to = RequireProject(s, target);
        if (ProjectFileEditor.FindReferenceCycle(s.Projects, from.FilePath, to.FilePath) is { } cycle)
            throw new SolutionEditException($"会形成循环引用：{string.Join(" → ", cycle)}");
        return EditFileAsync(from.FilePath, xml => ProjectFileEditor.AddProjectReference(xml, SolutionNodeCompat.Relative(SolutionNodeCompat.Dirname(from.FilePath), to.FilePath)));
    }, ct);

    public Task RemoveProjectReferenceAsync(string project, string target, CancellationToken ct) => MutateAsync(async s =>
    {
        var from = RequireProject(s, project);
        string path = SolutionNodeCompat.Resolve(target);
        var reference = from.ProjectReferences.FirstOrDefault(r => SolutionNodeCompat.Resolve(r.FullPath) == path)
            ?? throw new SolutionEditException("项目中没有该引用。");
        string before = TextFile.Read(from.FilePath).Text;
        await EditFileAsync(from.FilePath, xml => ProjectFileEditor.RemoveProjectReference(xml, reference.RelativePath)).ConfigureAwait(true);
        if (TextFile.Read(from.FilePath).Text == before) throw new SolutionEditException("该引用来自导入的文件，请在该文件中移除。");
    }, ct);

    public Task SetPropertiesAsync(string project, IReadOnlyDictionary<string, string> values, CancellationToken ct) => MutateAsync(s =>
    {
        var target = RequireProject(s, project);
        var allowed = ProjectFileEditor.EditableProperties.Select(static p => p.Name).ToHashSet(StringComparer.Ordinal);
        if (values.Keys.FirstOrDefault(k => !allowed.Contains(k)) is { } unknown) throw new SolutionEditException($"不支持的属性 {unknown}。");
        return EditFileAsync(target.FilePath, xml => values.Aggregate(xml, static (text, v) => ProjectFileEditor.SetProperty(text, v.Key, v.Value)));
    }, ct);

    // ------------------------------------------------------------------ packages

    /// <summary>Applies version changes to every listed project, then restores once. Returns the restore error, if any.</summary>
    public Task<(IReadOnlyList<PackageChange> Changes, string? RestoreError)> InstallAsync(
        IReadOnlyList<(string Id, string Version, IReadOnlyList<string> Projects)> requests, bool restore, CancellationToken ct) => MutateAsync(async s =>
    {
        var changes = new List<PackageChange>();
        foreach (var (id, version, paths) in requests)
        {
            var projects = paths.Select(p => RequireProject(s, p)).ToList();
            await SaveOpenAsync(AffectedFiles(projects, s)).ConfigureAwait(true);
            changes.AddRange(PackageManager.Install(s, projects, id, version));
        }
        return ((IReadOnlyList<PackageChange>)changes, restore ? await RestoreCoreAsync(s, ct).ConfigureAwait(true) : null);
    }, ct);

    public Task<(IReadOnlyList<PackageChange> Changes, string? RestoreError)> UninstallAsync(
        string id, IReadOnlyList<string> paths, bool restore, CancellationToken ct) => MutateAsync(async s =>
    {
        var projects = paths.Select(p => RequireProject(s, p)).ToList();
        await SaveOpenAsync(AffectedFiles(projects, s)).ConfigureAwait(true);
        var changes = PackageManager.Uninstall(s, projects, id);
        return (changes, restore ? await RestoreCoreAsync(s, ct).ConfigureAwait(true) : null);
    }, ct);

    private static IEnumerable<string> AffectedFiles(IReadOnlyList<ParsedProject> projects, WorkspaceModelSnapshot snapshot) =>
        projects.Select(static p => p.FilePath).Concat(projects.Select(p => PackageManager.CentralFile(p, snapshot)).OfType<string>()).Distinct(StringComparer.Ordinal);

    /// <summary>Upgrades one version declaration in <paramref name="file"/> (a project or Directory.Packages.props).</summary>
    public Task<string?> UpgradeDeclarationAsync(string file, string id, string version, CancellationToken ct) => MutateAsync(async s =>
    {
        file = SolutionNodeCompat.Resolve(file);
        if (!s.WorkspaceRoots.Any(r => CSharpWorkspaceModel.IsUnderDir(file, r))) throw new SolutionEditException("文件不在工作区中。");
        if (DotnetCliCommands.ValidateNuGetPackageId(id) is { } invalid) throw new SolutionEditException(invalid);
        if (!ProjectFileEditor.IsPlainVersion(version)) throw new SolutionEditException($"无效的版本号：{version}");
        await EditFileAsync(file, xml => ProjectFileEditor.UpgradeDeclarations(xml, id, version)).ConfigureAwait(true);
        return await RestoreCoreAsync(s, ct).ConfigureAwait(true);
    }, ct);

    public Task<string?> RestoreAsync(CancellationToken ct) => MutateAsync(s => RestoreCoreAsync(s, ct), ct);

    private async Task<string?> RestoreCoreAsync(WorkspaceModelSnapshot snapshot, CancellationToken ct)
    {
        foreach (string target in CliTargets(snapshot))
        {
            var result = await DotnetAsync(SolutionNodeCompat.Dirname(target), ["restore", target, "--nologo"], ct).ConfigureAwait(true);
            if (!result.Ok) return FailureText(result);
        }
        return null;
    }

    private static IReadOnlyList<string> CliTargets(WorkspaceModelSnapshot snapshot) =>
        snapshot.ActiveSolution is { } solution ? [solution.FilePath] : [.. snapshot.Projects.Select(static p => p.FilePath)];

    /// <summary>Known vulnerabilities and deprecations of direct and transitive packages, as reported by the SDK.</summary>
    public async Task<IReadOnlyList<AuditFinding>> AuditAsync(CancellationToken ct)
    {
        RequireTrust();
        await gate.WaitAsync(ct).ConfigureAwait(true);
        try
        {
            var snapshot = await SnapshotAsync().ConfigureAwait(true);
            if (await RestoreCoreAsync(snapshot, ct).ConfigureAwait(true) is { } restoreError)
                throw new SolutionEditException($"审计需要先还原包，但还原失败：\n{restoreError}");
            var findings = new List<AuditFinding>();
            foreach (string target in CliTargets(snapshot))
            {
                // One after the other: older SDKs have no --no-restore, and two implicit restores would collide.
                foreach (string flag in (string[])["--vulnerable", "--deprecated"])
                {
                    var run = await DotnetAsync(SolutionNodeCompat.Dirname(target), ["list", target, "package", flag, "--include-transitive", "--format", "json"], ct, stream: false).ConfigureAwait(true);
                    // Never report "no vulnerabilities" when the check itself failed.
                    if (!run.Ok) throw new SolutionEditException($"审计失败：\n{FailureText(run)}");
                    findings.AddRange(PackageManager.ParseAudit(run.Stdout));
                }
            }
            return findings;
        }
        catch (JsonException ex)
        {
            throw new SolutionEditException($"无法解析审计结果：{ex.Message}");
        }
        finally
        {
            gate.Release();
        }
    }

    // ------------------------------------------------------------------ sources

    /// <summary>Runs <c>dotnet nuget add|enable|disable|remove source</c>, which edits the config file that declares the source.</summary>
    public Task ChangeSourceAsync(string action, string name, string? url, bool workspaceScope, CancellationToken ct) => MutateAsync(async s =>
    {
        name = name.Trim();
        if (name.Length == 0 || name.StartsWith('-') || name.Any(char.IsControl)) throw new SolutionEditException("源名称无效。");
        string directory = WorkingDirectory(s);
        List<string> args;
        if (action == "add")
        {
            url = url?.Trim() ?? "";
            bool web = Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
            if (!web && !Directory.Exists(url)) throw new SolutionEditException("源地址必须是 http(s) 地址或已存在的本地目录。");
            args = ["nuget", "add", "source", url, "--name", name];
            if (workspaceScope)
            {
                string config = NuGetFeedConfiguration.FindConfig(directory) ?? Path.Join(directory, "nuget.config");
                if (!File.Exists(config)) TextFile.Write(config, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n</configuration>\n");
                args.AddRange(["--configfile", config]);
            }
        }
        else
        {
            args = action is "enable" or "disable" or "remove" ? ["nuget", action, "source", name] : throw new SolutionEditException("不支持的操作。");
        }
        var result = await DotnetAsync(directory, args, ct).ConfigureAwait(true);
        Feeds.ClearCache();
        if (!result.Ok) throw new SolutionEditException(FailureText(result));
    }, ct);
}
