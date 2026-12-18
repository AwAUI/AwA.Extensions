using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>
/// Port of commands/solutionCommands.ts: selectSolution, inspectSolution, selectConfiguration and generateAssets
/// (.vscode/tasks.json and launch.json).
/// </summary>
public static class SolutionCommands
{
    private static string Slashes(string path) => path.Replace('\\', '/');

    public static JsonObject BuildTasksJson(WorkspaceModelSnapshot snapshot, string workspaceRoot)
    {
        var targetArg = snapshot.ActiveSolution is not null
            ? $"${{workspaceFolder}}/{Slashes(DotnetCliCommands.RelativePath(workspaceRoot, snapshot.ActiveSolution.FilePath))}"
            : "${workspaceFolder}";

        return new JsonObject
        {
            ["version"] = "2.0.0",
            ["tasks"] = new JsonArray
            {
                (JsonNode)new JsonObject
                {
                    ["label"] = "dotnet: build",
                    ["type"] = "process",
                    ["command"] = "dotnet",
                    ["args"] = CommandJs.StringArray(["build", targetArg, "-c", snapshot.SelectedConfiguration, "/property:GenerateFullPaths=true"]),
                    ["group"] = new JsonObject { ["kind"] = "build", ["isDefault"] = true },
                    ["problemMatcher"] = "$awa-msCompile",
                },
                (JsonNode)new JsonObject
                {
                    ["label"] = "dotnet: test",
                    ["type"] = "process",
                    ["command"] = "dotnet",
                    ["args"] = CommandJs.StringArray(["test", targetArg, "-c", snapshot.SelectedConfiguration]),
                    ["group"] = new JsonObject { ["kind"] = "test", ["isDefault"] = true },
                    ["problemMatcher"] = "$awa-msCompile",
                },
                (JsonNode)new JsonObject
                {
                    ["label"] = "dotnet: clean",
                    ["type"] = "process",
                    ["command"] = "dotnet",
                    ["args"] = CommandJs.StringArray(["clean", targetArg]),
                    ["problemMatcher"] = "$awa-msCompile",
                },
                (JsonNode)new JsonObject
                {
                    ["label"] = "dotnet: watch",
                    ["type"] = "process",
                    ["command"] = "dotnet",
                    ["args"] = CommandJs.StringArray(["watch", "build", targetArg]),
                    ["isBackground"] = true,
                    ["problemMatcher"] = "$awa-msCompile",
                },
            },
        };
    }

    public static JsonObject BuildLaunchJson(WorkspaceModelSnapshot snapshot, string workspaceRoot)
    {
        var configurations = new JsonArray();
        foreach (var proj in snapshot.Projects.Where(static p => p.IsExecutable && !p.IsTestProject))
        {
            var projDirRel = Slashes(DotnetCliCommands.RelativePath(workspaceRoot, Path.GetDirectoryName(proj.FilePath) ?? ""));
            var tfm = new[] { snapshot.SelectedTargetFramework, proj.TargetFrameworks.FirstOrDefault() }
                .FirstOrDefault(static t => !string.IsNullOrEmpty(t)) ?? "net11.0";
            var prefix = projDirRel.Length > 0 && projDirRel != "." ? $"${{workspaceFolder}}/{projDirRel}" : "${workspaceFolder}";
            configurations.Add((JsonNode)new JsonObject
            {
                ["name"] = $"Launch {proj.Name} (netcoredbg)",
                ["type"] = DotnetDebugManager.DebugType,
                ["request"] = "launch",
                ["preLaunchTask"] = "dotnet: build",
                ["program"] = $"{prefix}/bin/{snapshot.SelectedConfiguration}/{tfm}/{proj.AssemblyName}.dll",
                ["args"] = new JsonArray(),
                ["cwd"] = prefix,
                ["stopAtEntry"] = false,
                ["console"] = "internalConsole",
            });
        }

        if (configurations.Count == 0)
        {
            configurations.Add((JsonNode)new JsonObject
            {
                ["name"] = ".NET Launch (netcoredbg)",
                ["type"] = DotnetDebugManager.DebugType,
                ["request"] = "launch",
                ["preLaunchTask"] = "dotnet: build",
                ["program"] = "${workspaceFolder}/bin/Debug/net11.0/${workspaceFolderBasename}.dll",
                ["args"] = new JsonArray(),
                ["cwd"] = "${workspaceFolder}",
                ["stopAtEntry"] = false,
            });
        }

        configurations.Add((JsonNode)new JsonObject
        {
            ["name"] = ".NET Attach (netcoredbg)",
            ["type"] = DotnetDebugManager.DebugType,
            ["request"] = "attach",
            ["processId"] = "${command:pickProcess}",
        });

        return new JsonObject
        {
            ["version"] = "0.2.0",
            ["configurations"] = configurations,
        };
    }

    public static void Register(CSharpHost host, CSharpWorkspaceModel workspaceModel, Action<WorkspaceModelSnapshot>? onWorkspaceUpdated = null)
    {
        var subs = host.Context.Subscriptions;

        WorkspaceModelSnapshot RefreshSnapshot(string? explicitRoot)
        {
            IReadOnlyList<string>? roots = !string.IsNullOrEmpty(explicitRoot) ? [SolutionNodeCompat.Resolve(explicitRoot)] : null;
            var snap = CommandJs.ScanWorkspace(host, workspaceModel, roots);
            onWorkspaceUpdated?.Invoke(snap);
            return snap;
        }

        // 11. Select Active Solution...
        subs.Add(host.Commands.Register("awacode.csharp.selectSolution", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var workspaceRoot = CommandJs.Str(args, "workspaceRoot");
            var snap = RefreshSnapshot(workspaceRoot);

            if (snap.Solutions.Count == 0)
            {
                await host.NotifyAsync(NotifyLevel.Info, "No .slnx or .sln files found in this workspace.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-solutions", ["solutions"] = new JsonArray() };
            }

            var chosenPath = CommandJs.Str(args, "solutionPath") is { Length: > 0 } sp ? SolutionNodeCompat.Resolve(sp) : null;
            if (chosenPath is null)
            {
                var items = snap.Solutions.Select(static s => new QuickPickItem(s.Name)
                {
                    Description = $"{s.Format.ToUpperInvariant()} • {s.Projects.Count} projects",
                    Detail = s.FilePath,
                }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Select Active Solution (选择活动解决方案)",
                    PlaceHolder = "Choose a .slnx or .sln file",
                    MatchOnDetail = true,
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index < 0) return CommandJs.Cancelled();
                chosenPath = snap.Solutions[index].FilePath;
            }

            await host.WorkspaceStore.UpdateAsync(CSharpWorkspaceModel.StateActiveSolution, chosenPath);
            await host.UpdateSettingAsync("defaultSolution", chosenPath, SettingScope.Workspace);
            var updated = RefreshSnapshot(workspaceRoot);
            await host.NotifyAsync(NotifyLevel.Info, $"Active C# solution set to {updated.ActiveSolution?.Name ?? chosenPath}.");

            return new JsonObject
            {
                ["ok"] = true,
                ["activeSolution"] = updated.ActiveSolution?.FilePath ?? chosenPath,
                ["projectCount"] = updated.Projects.Count,
            };
        }));

        // 12. Inspect Solution & Projects (C# 项目详细信息)
        subs.Add(host.Commands.Register("awacode.csharp.inspectSolution", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var snap = RefreshSnapshot(CommandJs.Str(args, "workspaceRoot"));

            var projectItems = snap.Projects.Select(proj =>
            {
                var slnEntry = snap.ActiveSolution?.Projects.FirstOrDefault(p => SolutionNodeCompat.Resolve(p.FullPath) == SolutionNodeCompat.Resolve(proj.FilePath));
                var folderTag = !string.IsNullOrEmpty(slnEntry?.FolderPath) ? $"[{slnEntry.FolderPath}] " : "";
                var tfms = proj.TargetFrameworks.Count > 0 ? string.Join(", ", proj.TargetFrameworks) : "";
                if (tfms.Length == 0) tfms = "unspecified";
                var pkgSummary = string.Join(", ", proj.PackageReferences.Select(static p => $"{p.Id}{(string.IsNullOrEmpty(p.ResolvedVersion) ? "" : $"@{p.ResolvedVersion}")}"));
                var refSummary = string.Join(", ", proj.ProjectReferences.Select(static r => r.Name));
                var detailParts = new List<string> { $"SDK: {proj.Sdk ?? "legacy"}", $"Output: {proj.OutputType}" };
                if (proj.IsTestProject) detailParts.Add("Test");
                if (refSummary.Length > 0) detailParts.Add($"Refs: {refSummary}");
                if (pkgSummary.Length > 0) detailParts.Add($"Packages: {pkgSummary}");
                return new QuickPickItem($"{folderTag}{proj.Name}")
                {
                    Description = $"{tfms} • {proj.PackageReferences.Count} pkgs • {proj.ProjectReferences.Count} refs",
                    Detail = string.Join(" | ", detailParts),
                };
            }).ToList();

            string? openedProject = null;
            if (!CommandJs.Truthy(args, "nonInteractive") && projectItems.Count > 0)
            {
                var picked = await host.Window.ShowQuickPickAsync(projectItems, new QuickPickOptions
                {
                    Title = $"C# 项目详细信息 — {snap.ActiveSolution?.Name ?? "Workspace"} ({snap.SelectedConfiguration})",
                    PlaceHolder = "Select a project to open its .csproj file",
                    MatchOnDescription = true,
                    MatchOnDetail = true,
                }, ct);
                var index = CommandJs.IndexOfReference(projectItems, picked);
                if (index >= 0)
                {
                    var filePath = snap.Projects[index].FilePath;
                    await host.OpenAndShowFileAsync(filePath);
                    openedProject = filePath;
                }
            }

            var dependencyGraph = new JsonObject();
            foreach (var (name, refs) in snap.DependencyGraph)
                dependencyGraph[name] = CommandJs.StringArray(refs);

            return new JsonObject
            {
                ["ok"] = true,
                ["activeSolution"] = snap.ActiveSolution is null ? null : ModelJson.ToJson(snap.ActiveSolution),
                ["solutionCount"] = snap.Solutions.Count,
                ["projects"] = CommandJs.Array(snap.Projects.Select(static p => (JsonNode?)ModelJson.ToJson(p))),
                ["dependencyGraph"] = dependencyGraph,
                ["globalJson"] = snap.GlobalJson is null ? null : ModelJson.ToJson(snap.GlobalJson),
                ["openedProject"] = openedProject,
            };
        }));

        // 13. Select Build Configuration / Target Framework
        subs.Add(host.Commands.Register("awacode.csharp.selectConfiguration", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var workspaceRoot = CommandJs.Str(args, "workspaceRoot");
            var nonInteractive = CommandJs.Truthy(args, "nonInteractive");
            var snap = RefreshSnapshot(workspaceRoot);

            var config = CommandJs.Str(args, "configuration");
            if (string.IsNullOrEmpty(config) && !nonInteractive)
            {
                string[] values = ["Debug", "Release"];
                List<QuickPickItem> items =
                [
                    new("Debug") { Description = "Development build with debug symbols" },
                    new("Release") { Description = "Optimized production build" },
                ];
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Select .NET Build Configuration (选择构建配置)",
                    PlaceHolder = $"Current: {snap.SelectedConfiguration}",
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index < 0) return CommandJs.Cancelled();
                config = values[index];
            }
            config = string.IsNullOrEmpty(config) ? snap.SelectedConfiguration : config;

            var allTfms = snap.Projects.SelectMany(static p => p.TargetFrameworks).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var tfm = CommandJs.Str(args, "targetFramework");
            if (tfm is null && !nonInteractive && allTfms.Count > 0)
            {
                var tfmValues = new List<string> { "" };
                tfmValues.AddRange(allTfms);
                var items = new List<QuickPickItem> { new("(All Target Frameworks)") { Description = "Do not pass -f filter" } };
                items.AddRange(allTfms.Select(static t => new QuickPickItem(t) { Description = "Filter dotnet build/test to this TFM" }));
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Select Target Framework (选择目标框架)",
                    PlaceHolder = string.IsNullOrEmpty(snap.SelectedTargetFramework) ? "All target frameworks" : snap.SelectedTargetFramework,
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index >= 0) tfm = tfmValues[index];
            }

            await host.WorkspaceStore.UpdateAsync(CSharpWorkspaceModel.StateActiveConfiguration, config);
            await host.UpdateSettingAsync("buildConfiguration", config, SettingScope.Workspace);
            if (tfm is not null)
            {
                await host.WorkspaceStore.UpdateAsync(CSharpWorkspaceModel.StateActiveTfm, tfm);
                await host.UpdateSettingAsync("targetFramework", tfm, SettingScope.Workspace);
            }

            var updated = RefreshSnapshot(workspaceRoot);
            return new JsonObject
            {
                ["ok"] = true,
                ["configuration"] = updated.SelectedConfiguration,
                ["targetFramework"] = updated.SelectedTargetFramework,
            };
        }));

        // 14. Generate Build & Debug Assets (.vscode/tasks.json & launch.json)
        subs.Add(host.Commands.Register("awacode.csharp.generateAssets", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var rootArg = CommandJs.Str(args, "workspaceRoot");
            var snap = RefreshSnapshot(rootArg);
            var workspaceRoot = !string.IsNullOrEmpty(rootArg) ? SolutionNodeCompat.Resolve(rootArg) : snap.WorkspaceRoots.FirstOrDefault();
            if (string.IsNullOrEmpty(workspaceRoot))
            {
                await host.NotifyAsync(NotifyLevel.Warning, "Open a workspace folder before generating .vscode assets.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-workspace" };
            }

            var vscodeDir = Path.Join(workspaceRoot, ".vscode");
            var tasksPath = Path.Join(vscodeDir, "tasks.json");
            var launchPath = Path.Join(vscodeDir, "launch.json");

            var allowOverwrite = CommandJs.Truthy(args, "overwrite");
            if (!allowOverwrite && (Path.Exists(tasksPath) || Path.Exists(launchPath)) && !CommandJs.Truthy(args, "nonInteractive"))
            {
                List<QuickPickItem> items =
                [
                    new("Skip existing files") { Description = "Only generate missing files" },
                    new("Overwrite existing tasks.json / launch.json") { Description = "Replace with fresh .NET assets" },
                ];
                var choice = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = ".vscode build/debug assets already exist",
                    PlaceHolder = "Choose whether to overwrite existing files",
                }, ct);
                var index = CommandJs.IndexOfReference(items, choice);
                if (index < 0) return CommandJs.Cancelled();
                allowOverwrite = index == 1;
            }

            Directory.CreateDirectory(vscodeDir);
            var written = new List<string>();
            var skipped = new List<string>();
            var tasksObj = BuildTasksJson(snap, workspaceRoot);
            var launchObj = BuildLaunchJson(snap, workspaceRoot);

            if (!Path.Exists(tasksPath) || allowOverwrite)
            {
                await File.WriteAllTextAsync(tasksPath, CommandJs.Stringify(tasksObj) + "\n", ct);
                written.Add(tasksPath);
            }
            else
            {
                skipped.Add(tasksPath);
            }

            if (!Path.Exists(launchPath) || allowOverwrite)
            {
                await File.WriteAllTextAsync(launchPath, CommandJs.Stringify(launchObj) + "\n", ct);
                written.Add(launchPath);
            }
            else
            {
                skipped.Add(launchPath);
            }

            host.Log($"Generate Assets: written={written.Count}, skipped={skipped.Count}");
            await host.NotifyAsync(NotifyLevel.Info, $"Generated .NET assets: {written.Count} written, {skipped.Count} skipped.");

            return new JsonObject
            {
                ["ok"] = true,
                ["written"] = CommandJs.StringArray(written),
                ["skipped"] = CommandJs.StringArray(skipped),
                ["tasksPath"] = tasksPath,
                ["launchPath"] = launchPath,
                ["tasks"] = tasksObj,
                ["launch"] = launchObj,
            };
        }));
    }
}
