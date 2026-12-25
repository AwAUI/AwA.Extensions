using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>Commands of the solution / NuGet manager; each also works without the panel (palette, menus, automation).</summary>
internal static class ManagerCommands
{
    public static void Register(CSharpHost host, WorkspaceOperations operations, ManagerPanel panel)
    {
        void Add(string name, Func<JsonElement?, CancellationToken, Task<JsonNode?>> handler) =>
            host.Context.Subscriptions.Add(host.Commands.Register("awacode.csharp." + name, async (args, ct) =>
            {
                try
                {
                    return await handler(CommandJs.FirstArg(args), ct).ConfigureAwait(true);
                }
                catch (SolutionEditException ex)
                {
                    await host.NotifyAsync(NotifyLevel.Error, ex.Message).ConfigureAwait(true);
                    return new JsonObject { ["ok"] = false, ["error"] = ex.Message };
                }
            }));

        async Task<T?> PickAsync<T>(IReadOnlyList<T> values, Func<T, QuickPickItem> item, string title, CancellationToken ct) where T : class
        {
            var items = values.Select(item).ToList();
            int index = CommandJs.IndexOfReference(items, await host.Window.ShowQuickPickAsync(items, new QuickPickOptions { Title = title, MatchOnDescription = true }, ct).ConfigureAwait(true));
            return index < 0 ? null : values[index];
        }

        Task<string?> PickFolderAsync(WorkspaceModelSnapshot snapshot, string title, CancellationToken ct) =>
            PickAsync(["/", .. SolutionExplorerProvider.CollectAllFolderPaths(WorkspaceOperations.RequireSolution(snapshot)).Order(SolutionNodeCompat.LocaleComparer)],
                static f => new QuickPickItem(f == "/" ? "（解决方案根）" : f.Trim('/')), title, ct);

        Task<ParsedProject?> PickProjectAsync(IReadOnlyList<ParsedProject> projects, string title, CancellationToken ct) =>
            PickAsync(projects, static p => new QuickPickItem(p.Name) { Description = p.FilePath }, title, ct);

        Add("solution.manage", async (arg, ct) =>
        {
            // From the explorer menu the argument is the solution or project that was clicked.
            string? path = CommandJs.PathArg(arg, "solutionPath", "projectPath");
            if (path is not null && WorkspaceOperations.IsSolutionFile(path)) await operations.SetActiveSolutionAsync(path).ConfigureAwait(true);
            panel.Show(new JsonObject { ["tab"] = "solution", ["project"] = path is not null && CommandJs.IsProjectFile(path) ? SolutionNodeCompat.Resolve(path) : null });
            return new JsonObject { ["ok"] = true };
        });

        Add("nuget.manage", (arg, ct) =>
        {
            string? path = CommandJs.PathArg(arg, "projectPath");
            panel.Show(new JsonObject
            {
                ["tab"] = "nuget",
                ["view"] = CommandJs.Str(arg, "view"),
                ["packageId"] = CommandJs.Str(arg, "packageId"),
                ["project"] = path is not null && CommandJs.IsProjectFile(path) ? SolutionNodeCompat.Resolve(path) : null,
            });
            return Task.FromResult<JsonNode?>(new JsonObject { ["ok"] = true });
        });

        Add("project.properties", async (arg, ct) =>
        {
            var snapshot = await operations.SnapshotAsync().ConfigureAwait(true);
            var project = CommandJs.PathArg(arg, "projectPath") is { } path
                ? WorkspaceOperations.RequireProject(snapshot, path)
                : await PickProjectAsync(snapshot.Projects, "项目属性", ct).ConfigureAwait(true);
            if (project is null) return CommandJs.Cancelled();
            panel.Show(new JsonObject { ["tab"] = "solution", ["project"] = SolutionNodeCompat.Resolve(project.FilePath) });
            return new JsonObject { ["ok"] = true, ["projectPath"] = project.FilePath };
        });

        Add("solution.addFolder", async (arg, ct) =>
        {
            var snapshot = await operations.SnapshotAsync().ConfigureAwait(true);
            string? name = CommandJs.Str(arg, "name");
            string? parent = CommandJs.Str(arg, "folder") ?? (name is null ? await PickFolderAsync(snapshot, "新建解决方案文件夹 — 选择位置", ct).ConfigureAwait(true) : "/");
            if (parent is null) return CommandJs.Cancelled();
            name ??= await host.Window.ShowInputBoxAsync(new InputBoxOptions
            {
                Title = "新建解决方案文件夹",
                Prompt = $"在 {parent} 下新建",
                ValidateInput = static v => Task.FromResult(SolutionFileEditor.ValidateFolderName(v)),
            }, ct).ConfigureAwait(true);
            if (string.IsNullOrEmpty(name)) return CommandJs.Cancelled();
            await operations.AddFolderAsync(parent, name, ct).ConfigureAwait(true);
            return new JsonObject { ["ok"] = true, ["folder"] = SolutionFileEditor.Normalize(SolutionFileEditor.Normalize(parent) + name.Trim()) };
        });

        Add("solution.addItem", async (arg, ct) =>
        {
            var snapshot = await operations.SnapshotAsync().ConfigureAwait(true);
            string? file = CommandJs.PathArg(arg, "filePath")
                ?? await PickAsync(WorkspaceOperations.SolutionItemCandidates(snapshot), static f => new QuickPickItem(f), "添加解决方案项", ct).ConfigureAwait(true);
            if (file is null) return CommandJs.Cancelled();
            string? folder = CommandJs.Str(arg, "folder") ?? await PickFolderAsync(snapshot, "放入哪个解决方案文件夹", ct).ConfigureAwait(true);
            if (folder is null) return CommandJs.Cancelled();
            await operations.AddItemAsync(folder, file, ct).ConfigureAwait(true);
            return new JsonObject { ["ok"] = true, ["filePath"] = file };
        });

        Add("solution.migrateToSlnx", async (_, ct) =>
        {
            string path = await operations.MigrateToSlnxAsync(ct).ConfigureAwait(true);
            await host.NotifyAsync(NotifyLevel.Info, $"已迁移到 {Path.GetFileName(path)}；原 .sln 仍保留，确认无误后可自行删除。").ConfigureAwait(true);
            return new JsonObject { ["ok"] = true, ["solutionPath"] = path };
        });

        Add("solution.createFilter", async (arg, ct) =>
        {
            var solution = WorkspaceOperations.RequireSolution(await operations.SnapshotAsync().ConfigureAwait(true));
            var projects = CommandJs.StringList(arg, "projects");
            if (projects.Count == 0)
            {
                var items = solution.Projects.Select(static p => new QuickPickItem(p.Name) { Description = p.RelativePath }).ToList();
                var picked = await host.Window.ShowQuickPickManyAsync(items, new QuickPickOptions { Title = "新建解决方案筛选器 — 选择项目" }, ct).ConfigureAwait(true);
                if (picked is not { Count: > 0 }) return CommandJs.Cancelled();
                projects = [.. picked.Select(p => CommandJs.IndexOfReference(items, p)).Where(static i => i >= 0).Select(i => solution.Projects[i].FullPath)];
            }
            string? name = CommandJs.Str(arg, "name") ?? await host.Window.ShowInputBoxAsync(new InputBoxOptions { Title = "筛选器名称", PlaceHolder = "Backend" }, ct).ConfigureAwait(true);
            if (string.IsNullOrEmpty(name)) return CommandJs.Cancelled();
            string path = await operations.CreateFilterAsync(name, projects, ct).ConfigureAwait(true);
            return new JsonObject { ["ok"] = true, ["filterPath"] = path };
        });

        Add("removeProjectReference", async (arg, ct) =>
        {
            var snapshot = await operations.SnapshotAsync().ConfigureAwait(true);
            var project = CommandJs.PathArg(arg, "projectPath", "sourceProject") is { } path
                ? WorkspaceOperations.RequireProject(snapshot, path)
                : await PickProjectAsync([.. snapshot.Projects.Where(static p => p.ProjectReferences.Count > 0)], "移除项目引用 — 选择项目", ct).ConfigureAwait(true);
            if (project is null) return CommandJs.Cancelled();
            string? target = CommandJs.Str(arg, "targetProject")
                ?? (await PickAsync(project.ProjectReferences, static r => new QuickPickItem(r.Name) { Description = r.RelativePath }, $"从 {project.Name} 移除引用", ct).ConfigureAwait(true))?.FullPath;
            if (target is null) return CommandJs.Cancelled();
            await operations.RemoveProjectReferenceAsync(project.FilePath, target, ct).ConfigureAwait(true);
            return new JsonObject { ["ok"] = true, ["projectPath"] = project.FilePath, ["targetProject"] = target };
        });

        Add("nuget.audit", async (arg, ct) =>
        {
            if (!CommandJs.Truthy(arg, "nonInteractive"))
            {
                panel.Show(new JsonObject { ["tab"] = "nuget", ["view"] = "security", ["run"] = true });
                return new JsonObject { ["ok"] = true };
            }
            var findings = await operations.AuditAsync(ct).ConfigureAwait(true);
            return new JsonObject { ["ok"] = true, ["findings"] = ManagerPanel.Findings(findings) };
        });

        Add("nuget.upgradeFromLens", async (arg, ct) =>
        {
            if (CommandJs.Str(arg, "filePath") is not { } file || CommandJs.Str(arg, "packageId") is not { } id || CommandJs.Str(arg, "version") is not { } version)
                return new JsonObject { ["ok"] = false, ["reason"] = "missing-arguments" };
            string? restoreError = await operations.UpgradeDeclarationAsync(file, id, version, ct).ConfigureAwait(true);
            await host.NotifyAsync(restoreError is null ? NotifyLevel.Info : NotifyLevel.Warning,
                restoreError is null ? $"已将 {id} 升级到 {version}。" : $"{id} 已改为 {version}，但还原失败：{restoreError}").ConfigureAwait(true);
            return new JsonObject { ["ok"] = true, ["restoreError"] = restoreError };
        });
    }
}
