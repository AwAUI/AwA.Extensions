// Command registrations for all 15 awacode.typescript.* commands. Port of src/commands/tsCommands.ts.
// Results keep the TS shapes (callers and tests read them).

using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaTypeScript;

public static class TsCommands
{
    /// <summary>The TS <c>runSubprocessSync</c> timeout.</summary>
    public static readonly TimeSpan SubprocessTimeout = TimeSpan.FromSeconds(60);

    private static readonly string[] PackageManagerChoices = ["auto", "npm", "pnpm", "yarn", "bun"];

    private static async Task<ProcessResult> RunSubprocessAsync(
        string executable,
        IReadOnlyList<string> args,
        string cwd,
        CancellationToken cancellation) =>
        await ProcessRunner.RunAsync(executable, args, cwd, SubprocessTimeout, cancellation);

    private static void LogOutput(ITypeScriptHost host, ProcessResult outcome)
    {
        if (outcome.Stdout.Trim().Length > 0) host.Log(outcome.Stdout.Trim());
        if (outcome.Stderr.Trim().Length > 0) host.Log(outcome.Stderr.Trim());
    }

    private static string FallbackCwd(TsWorkspaceSnapshot snap) =>
        snap.Roots.Count > 0 ? snap.Roots[0] : Environment.CurrentDirectory;

    /// <summary>A path argument: absolute, or relative to the first workspace root; null when it does not exist.</summary>
    private static string? ExistingPathArg(string? value, IReadOnlyList<string> roots)
    {
        if (string.IsNullOrEmpty(value)) return null;
        string? resolved = NodePath.ResolveUserPath(value, roots);
        return resolved is not null && NodePath.Exists(resolved) ? resolved : null;
    }

    public static void Register(
        ITypeScriptHost host,
        TsWorkspaceModel workspaceModel,
        NpmScriptsTreeProvider npmScriptsProvider,
        TypeScriptStatusBarManager statusBar,
        TsDebugManager debugManager)
    {
        TsWorkspaceSnapshot EnsureSnapshot()
        {
            var settings = host.GetSettings();
            return workspaceModel.GetSnapshot() ?? workspaceModel.Scan(host.GetWorkspaceRoots(), new WorkspaceScanOptions
            {
                PackageManagerSetting = settings.PackageManager,
                Tsdk = settings.Tsdk,
            });
        }

        async Task<JsonNode?> RunAllTestsAsync(CancellationToken ct)
        {
            var settings = host.GetSettings();
            var snap = EnsureSnapshot();
            string runner = TsTestDiscovery.DetectTestRunner(snap, settings.TestRunner);
            string cwd = FallbackCwd(snap);
            var (executable, cmdArgs) = TsTestDiscovery.BuildTestRunCommand(runner, new TestRunOptions { WorkspaceRoot = cwd });
            host.Log($"Running all tests ({runner}): {executable} {string.Join(' ', cmdArgs)}");
            var outcome = await RunSubprocessAsync(executable, cmdArgs, cwd, ct);
            LogOutput(host, outcome);
            await host.NotifyAsync(
                outcome.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                outcome.Ok ? $"All {runner} tests passed." : $"{runner} test run failed (exit {outcome.ExitCode}).");
            var result = CommandJs.Outcome(outcome, executable, cmdArgs, cwd);
            result["runner"] = runner;
            return result;
        }

        // 1. doctor
        host.RegisterCommand("awacode.typescript.doctor", async (_, ct) =>
        {
            var settings = host.GetSettings();
            var snap = npmScriptsProvider.Refresh(ct);
            var tooling = await TsToolingDetector.DetectTypeScriptToolingAsync(settings, snap.Roots, ct);
            var report = TsToolingDetector.BuildTypeScriptDoctorReport(tooling, snap);
            statusBar.UpdateFromWorkspace(snap);
            statusBar.UpdateFromDoctor(report);
            foreach (string line in report.SummaryLines)
                host.Log(line);
            await host.NotifyAsync(
                report.Health == "missing-runtime" ? NotifyLevel.Error : (report.Health == "degraded" ? NotifyLevel.Warning : NotifyLevel.Info),
                $"TypeScript Doctor: {report.Health} (node={tooling.Node.Version ?? "missing"}, pm={report.Workspace.PackageManager}, packages={report.Workspace.PackageCount})");
            return report.ToJson();
        });

        // 2. refreshScripts
        host.RegisterCommand("awacode.typescript.refreshScripts", (_, ct) =>
        {
            var snap = npmScriptsProvider.Refresh(ct);
            statusBar.UpdateFromWorkspace(snap);
            host.Log($"Refreshed NPM scripts: {snap.Packages.Count} package(s), pm={snap.PackageManager.PackageManager}");
            return Task.FromResult<JsonNode?>(snap.ToJson());
        });

        // 3. runNpmScript
        host.RegisterCommand("awacode.typescript.runNpmScript", async (args, ct) =>
        {
            var snap = EnsureSnapshot();
            string pm = snap.PackageManager.PackageManager;

            ParsedPackageJson? targetPkg = null;
            string? scriptName = null;

            if (CommandJs.ObjectArg(args, 0) is { } node)
            {
                var nameProp = node.ValueKind == JsonValueKind.Object ? JsJson.Get(node, "scriptName") : null;
                var pkgProp = node.ValueKind == JsonValueKind.Object ? JsJson.Get(node, "pkg") : null;
                if (JsJson.Truthy(nameProp) && JsJson.Truthy(pkgProp))
                {
                    targetPkg = pkgProp is { ValueKind: JsonValueKind.Object } p ? ParsedPackageJson.FromJson(p) : null;
                    scriptName = nameProp is { ValueKind: JsonValueKind.String } s ? s.GetString() : nameProp!.Value.GetRawText();
                }
                else if (nameProp is { ValueKind: JsonValueKind.String } s)
                {
                    scriptName = s.GetString();
                    targetPkg = snap.Packages.FirstOrDefault();
                }
            }
            else if (CommandJs.StringArg(args, 0) is { } str && str.Trim().Length > 0)
            {
                string name = str.Trim();
                scriptName = name;
                targetPkg = snap.Packages.FirstOrDefault(p => p.Scripts.ContainsKey(name)) ?? snap.Packages.FirstOrDefault();
            }

            if (string.IsNullOrEmpty(scriptName))
            {
                var picks = new List<(QuickPickItem Item, ParsedPackageJson Pkg, string ScriptName)>();
                foreach (var pkg in snap.Packages)
                {
                    foreach (var (name, cmd) in pkg.Scripts)
                    {
                        picks.Add((new QuickPickItem(name)
                        {
                            Description = pkg.RelativeDir == "." ? pkg.Name : $"{pkg.Name} ({pkg.RelativeDir})",
                            Detail = cmd,
                        }, pkg, name));
                    }
                }
                if (picks.Count == 0)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, "No NPM scripts found in workspace package.json files.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-scripts" };
                }
                int chosen = await host.ShowQuickPickAsync(
                    [.. picks.Select(static p => p.Item)],
                    new QuickPickOptions { Title = "Run NPM Script", PlaceHolder = $"Select a script to run with {pm}" },
                    ct);
                if (chosen < 0) return CommandJs.Cancelled();
                targetPkg = picks[chosen].Pkg;
                scriptName = picks[chosen].ScriptName;
            }

            if (targetPkg is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No package.json found to run script.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-package" };
            }

            var (executable, cmdArgs) = PackageWorkspace.BuildScriptCommandArgs(pm, scriptName);
            host.Log($"Running '{executable} {string.Join(' ', cmdArgs)}' in {targetPkg.DirPath}");
            var outcome = await RunSubprocessAsync(executable, cmdArgs, targetPkg.DirPath, ct);
            LogOutput(host, outcome);
            await host.NotifyAsync(
                outcome.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                outcome.Ok ? $"Script '{scriptName}' completed ({pm})." : $"Script '{scriptName}' failed (exit {outcome.ExitCode}).");
            return CommandJs.Outcome(outcome, executable, cmdArgs, targetPkg.DirPath);
        });

        // 4. typecheck (tsc --noEmit)
        host.RegisterCommand("awacode.typescript.typecheck", async (args, ct) =>
        {
            var settings = host.GetSettings();
            var snap = EnsureSnapshot();
            var tooling = await TsToolingDetector.DetectTypeScriptToolingAsync(settings, snap.Roots, ct);

            string targetDir = FallbackCwd(snap);
            string? tsconfigFile = null;
            var obj = CommandJs.ObjectArg(args, 0);
            if (CommandJs.Has(obj, "pkg"))
            {
                if (CommandJs.PackageArg(obj) is { } pkg)
                {
                    targetDir = pkg.DirPath;
                    if (!string.IsNullOrEmpty(pkg.TsconfigPath)) tsconfigFile = pkg.TsconfigPath;
                }
            }
            else if (ExistingPathArg(CommandJs.StringArg(args, 0), snap.Roots) is { } explicitPath)
            {
                tsconfigFile = explicitPath;
            }
            else if (snap.Tsconfigs.Count > 0)
            {
                tsconfigFile = snap.Tsconfigs[0].FilePath;
                targetDir = snap.Tsconfigs[0].DirPath;
            }

            if (!tooling.Tsc.Available || string.IsNullOrEmpty(tooling.Tsc.Path))
            {
                const string msg = "tsc not found. Install TypeScript (`npm i -D typescript`) or set awacode.typescript.tsdk.";
                await host.NotifyAsync(NotifyLevel.Warning, msg);
                return new JsonObject { ["ok"] = false, ["missingTool"] = "tsc", ["message"] = msg };
            }

            var tscArgs = new List<string> { "--noEmit", "--pretty", "false" };
            if (tsconfigFile is not null)
                tscArgs.AddRange(["-p", tsconfigFile]);
            var (tscExe, tscRunArgs) = TsToolingDetector.BuildToolInvocation(tooling.Tsc.Path, tscArgs, tooling.Node.Path);
            var outcome = await RunSubprocessAsync(tscExe, tscRunArgs, targetDir, ct);
            LogOutput(host, outcome);
            await host.NotifyAsync(
                outcome.Ok ? NotifyLevel.Info : NotifyLevel.Warning,
                outcome.Ok ? "TypeScript typecheck passed with 0 errors." : $"TypeScript typecheck reported errors (exit {outcome.ExitCode}).");
            return CommandJs.Outcome(outcome, tscExe, tscRunArgs, targetDir);
        });

        // 5. organizeImports
        host.RegisterCommand("awacode.typescript.organizeImports", async (args, ct) =>
        {
            var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0), ct);
            if (active is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active TypeScript/JavaScript document to organize imports.");
                return new JsonObject { ["ok"] = false, ["changed"] = false };
            }
            var settings = host.GetSettings();
            string original = active.Text;
            string organized = TsRefactorEngine.OrganizeImportsText(original, new OrganizeImportsOptions
            {
                SingleQuote = settings.FormatSingleQuote,
                Semicolons = settings.FormatSemicolons,
            });
            if (organized == original)
                return new JsonObject { ["ok"] = true, ["changed"] = false };
            bool applied = await host.ApplyFullDocumentEditAsync(active, organized, ct);
            host.Log($"Organized imports in {active.FileName} (applied={(applied ? "true" : "false")})");
            return new JsonObject { ["ok"] = applied, ["changed"] = applied };
        });

        // 6. convertToArrowFunction
        host.RegisterCommand("awacode.typescript.convertToArrowFunction", async (args, ct) =>
        {
            var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0), ct);
            if (active is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active TypeScript/JavaScript document.");
                return new JsonObject { ["ok"] = false, ["changed"] = false };
            }
            int line = CommandJs.NumberArg(args, 1) ?? active.CursorLine ?? 0;
            var res = TsRefactorEngine.ConvertToArrowFunctionText(active.Text, line);
            if (!res.Changed)
            {
                await host.NotifyAsync(NotifyLevel.Info, "No function declaration found near cursor to convert.");
                return new JsonObject { ["ok"] = false, ["changed"] = false };
            }
            bool applied = await host.ApplyFullDocumentEditAsync(active, res.Text, ct);
            host.Log($"Converted function '{res.FunctionName}' to arrow function (applied={(applied ? "true" : "false")})");
            return new JsonObject { ["ok"] = applied, ["changed"] = applied, ["functionName"] = res.FunctionName };
        });

        // 7. toggleAsyncAwait
        host.RegisterCommand("awacode.typescript.toggleAsyncAwait", async (args, ct) =>
        {
            var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0), ct);
            if (active is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active TypeScript/JavaScript document.");
                return new JsonObject { ["ok"] = false, ["changed"] = false };
            }
            int line = CommandJs.NumberArg(args, 1) ?? active.CursorLine ?? 0;
            var res = TsRefactorEngine.ToggleAsyncAwaitText(active.Text, line);
            if (!res.Changed)
            {
                await host.NotifyAsync(NotifyLevel.Info, "No function or method found near cursor to toggle async.");
                return new JsonObject { ["ok"] = false, ["changed"] = false };
            }
            bool applied = await host.ApplyFullDocumentEditAsync(active, res.Text, ct);
            host.Log($"Toggled async ({(res.IsAsync == true ? "added" : "removed")}) in {active.FileName}");
            return new JsonObject { ["ok"] = applied, ["changed"] = applied, ["isAsync"] = res.IsAsync };
        });

        // 8. scaffoldTsConfig
        host.RegisterCommand("awacode.typescript.scaffoldTsConfig", async (args, ct) =>
        {
            var snap = EnsureSnapshot();
            string targetDir = CommandJs.StringArg(args, 1) is { } dirArg && dirArg.Trim().Length > 0
                ? NodePath.ResolveUserPath(dirArg, snap.Roots) ?? NodePath.Resolve(dirArg.Trim())
                : FallbackCwd(snap);

            string? preset = CommandJs.StringArg(args, 0);
            if (!TsRefactorEngine.IsTsConfigPreset(preset))
            {
                (string Label, string Preset)[] choices =
                [
                    ("Node.js ESM (ES2024 + NodeNext)", "node-esm"),
                    ("React / Vite App (react-jsx + Bundler)", "react-app"),
                    ("Library Package (declaration + verbatimModuleSyntax)", "library"),
                    ("Strict TypeScript 5.x (erasableSyntaxOnly)", "strict-ts5"),
                ];
                int picked = await host.ShowQuickPickAsync(
                    [.. choices.Select(static c => new QuickPickItem(c.Label) { Description = c.Preset })],
                    new QuickPickOptions { Title = "Scaffold tsconfig.json", PlaceHolder = "Choose a TypeScript configuration preset" },
                    ct);
                preset = picked >= 0 ? choices[picked].Preset : null;
            }

            if (preset is null)
                return CommandJs.Cancelled();

            string outPath = Path.Join(targetDir, "tsconfig.json");
            string content = TsRefactorEngine.BuildTsConfigTemplate(preset);
            await File.WriteAllTextAsync(outPath, content, ct);
            npmScriptsProvider.Refresh(ct);
            await host.OpenAndShowFileAsync(outPath, null, ct);
            await host.NotifyAsync(NotifyLevel.Info, $"Generated tsconfig.json ({preset}) at {outPath}");
            return new JsonObject { ["ok"] = true, ["filePath"] = outPath, ["preset"] = preset };
        });

        // 9. discoverTests
        host.RegisterCommand("awacode.typescript.discoverTests", async (_, ct) =>
        {
            var settings = host.GetSettings();
            var snap = EnsureSnapshot();
            string runner = TsTestDiscovery.DetectTestRunner(snap, settings.TestRunner);
            var roots = snap.Roots;
            var discovered = await Task.Run(() => TsTestDiscovery.DiscoverTestsInTsWorkspace(roots, runner, 5, ct), ct);
            host.Log($"Discovered {discovered.TotalTests} test(s) across {discovered.Files.Count} file(s) [runner={runner}]");
            await host.NotifyAsync(NotifyLevel.Info, $"Discovered {discovered.TotalTests} TS/JS test(s) in {discovered.Files.Count} file(s) ({runner}).");
            return discovered.ToJson();
        });

        // 10. runAllTests
        host.RegisterCommand("awacode.typescript.runAllTests", (_, ct) => RunAllTestsAsync(ct));

        // 11. runTestAtCursor
        host.RegisterCommand("awacode.typescript.runTestAtCursor", async (args, ct) =>
        {
            var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0), ct);
            if (active is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active test file open.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-document" };
            }
            var settings = host.GetSettings();
            var snap = EnsureSnapshot();
            string runner = TsTestDiscovery.DetectTestRunner(snap, settings.TestRunner);
            int oneBasedLine = (CommandJs.NumberArg(args, 1) ?? active.CursorLine ?? 0) + 1;
            var parsed = TsTestDiscovery.DiscoverTestsInTsSource(active.Text, active.FileName, snap.Roots.FirstOrDefault(), runner);
            var testCase = TsTestDiscovery.FindTestAtLine(parsed, oneBasedLine);
            if (testCase is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, $"No test case found in {active.FileName}.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-test-found" };
            }

            string cwd = FallbackCwd(snap);
            var (executable, cmdArgs) = TsTestDiscovery.BuildTestRunCommand(runner, new TestRunOptions
            {
                FilePath = active.FileName,
                TestName = testCase.Name,
                WorkspaceRoot = cwd,
            });
            host.Log($"Running test '{testCase.FullName}' at line {testCase.Line}: {executable} {string.Join(' ', cmdArgs)}");
            var outcome = await RunSubprocessAsync(executable, cmdArgs, cwd, ct);
            var result = CommandJs.Outcome(outcome, executable, cmdArgs, cwd);
            result["runner"] = runner;
            result["testCase"] = testCase.ToJson();
            return result;
        });

        // 12. selectPackageManager
        host.RegisterCommand("awacode.typescript.selectPackageManager", async (args, ct) =>
        {
            string? chosen = CommandJs.StringArg(args, 0) is { } explicitPm && PackageManagerChoices.Contains(explicitPm) ? explicitPm : null;
            if (chosen is null)
            {
                (string Label, string Description)[] choices =
                [
                    ("auto", "Detect automatically from lockfiles"),
                    ("npm", "Node Package Manager (package-lock.json)"),
                    ("pnpm", "Performant NPM (pnpm-lock.yaml)"),
                    ("yarn", "Yarn (yarn.lock)"),
                    ("bun", "Bun (bun.lockb / bun.lock)"),
                ];
                int picked = await host.ShowQuickPickAsync(
                    [.. choices.Select(static c => new QuickPickItem(c.Label) { Description = c.Description })],
                    new QuickPickOptions { Title = "Select Package Manager", PlaceHolder = "Choose package manager for NPM scripts" },
                    ct);
                chosen = picked >= 0 ? choices[picked].Label : null;
            }

            if (chosen is null) return CommandJs.Cancelled();
            var persisted = await host.UpdateSettingAsync("packageManager", chosen, SettingScope.Workspace);
            var snap = npmScriptsProvider.Refresh(ct);
            statusBar.UpdateFromWorkspace(snap);
            await host.NotifyAsync(NotifyLevel.Info, $"Package manager set to '{chosen}' (active: {snap.PackageManager.PackageManager}).");
            return new JsonObject
            {
                ["ok"] = true,
                ["setting"] = chosen,
                ["active"] = snap.PackageManager.PackageManager,
                ["persisted"] = persisted.ToJson(),
            };
        });

        // 13. inspectDependencies
        host.RegisterCommand("awacode.typescript.inspectDependencies", async (args, _) =>
        {
            var snap = EnsureSnapshot();
            var obj = CommandJs.ObjectArg(args, 0);
            var targetPkg = CommandJs.Has(obj, "pkg") ? CommandJs.PackageArg(obj) : snap.Packages.FirstOrDefault();

            if (targetPkg is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No package.json found in workspace.");
                return new JsonObject { ["ok"] = false, ["dependencies"] = new JsonArray() };
            }

            int deps = targetPkg.Dependencies.Count;
            int devDeps = targetPkg.DevDependencies.Count;
            int peerDeps = targetPkg.PeerDependencies.Count;
            int total = targetPkg.AllDependencies.Count;
            var summary = new JsonObject
            {
                ["ok"] = true,
                ["packageName"] = targetPkg.Name,
                ["version"] = targetPkg.Version,
                ["filePath"] = targetPkg.FilePath,
                ["counts"] = new JsonObject
                {
                    ["dependencies"] = deps,
                    ["devDependencies"] = devDeps,
                    ["peerDependencies"] = peerDeps,
                    ["optionalDependencies"] = targetPkg.OptionalDependencies.Count,
                    ["total"] = total,
                },
                ["dependencies"] = new JsonArray([.. targetPkg.AllDependencies.Select(static d => (JsonNode)d.ToJson())]),
            };

            host.Log($"Dependencies for {targetPkg.Name}@{targetPkg.Version}: {deps} runtime, {devDeps} dev, {peerDeps} peer ({total} total)");
            await host.NotifyAsync(NotifyLevel.Info, $"{targetPkg.Name}: {deps} deps, {devDeps} devDeps ({total} total).");
            return summary;
        });

        // 14. openTsConfig
        host.RegisterCommand("awacode.typescript.openTsConfig", async (args, ct) =>
        {
            var snap = EnsureSnapshot();
            string? targetPath = null;
            var obj = CommandJs.ObjectArg(args, 0);
            if (CommandJs.Has(obj, "pkg"))
                targetPath = CommandJs.PackageArg(obj)?.TsconfigPath;
            else if (ExistingPathArg(CommandJs.StringArg(args, 0), snap.Roots) is { } explicitPath)
                targetPath = explicitPath;
            if (string.IsNullOrEmpty(targetPath))
                targetPath = snap.Tsconfigs.Count > 0 ? snap.Tsconfigs[0].FilePath : null;
            if (targetPath is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No tsconfig.json found in workspace. Run \"Scaffold tsconfig.json\" to create one.");
                return new JsonObject { ["ok"] = false, ["opened"] = false };
            }
            var res = await host.OpenAndShowFileAsync(targetPath, null, ct);
            var result = new JsonObject
            {
                ["ok"] = res.Opened,
                ["filePath"] = targetPath,
                ["opened"] = res.Opened,
                ["shown"] = res.Shown,
            };
            if (res.Uri is not null)
                result["uri"] = res.Uri;
            return result;
        });

        // 15. showOutput
        host.RegisterCommand("awacode.typescript.showOutput", (_, _) =>
        {
            bool shown = host.ShowOutput();
            return Task.FromResult<JsonNode?>(new JsonObject { ["ok"] = true, ["shown"] = shown, ["logCount"] = host.Logs.Count });
        });

        // 16. debugFile (awa-node)
        host.RegisterCommand("awacode.ts.debugFile", async (args, ct) =>
        {
            var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0), ct);
            if (active is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active TypeScript/JavaScript file to debug.");
                return new JsonObject { ["ok"] = false, ["started"] = false, ["reason"] = "no-document" };
            }
            var config = debugManager.BuildFileLaunchConfiguration(active.FileName);
            bool started = await host.StartDebuggingAsync(config, ct);
            host.Log($"Debug file '{active.FileName}' with {TsDebugManager.DebugType} (started={(started ? "true" : "false")})");
            if (!started)
                await host.NotifyAsync(NotifyLevel.Info, $"Prepared {TsDebugManager.DebugType} launch config for {Path.GetFileName(active.FileName)}.");
            return new JsonObject { ["ok"] = true, ["started"] = started, ["config"] = config };
        });

        // 17. generateLaunchJson
        host.RegisterCommand("awacode.ts.generateLaunchJson", async (args, ct) =>
        {
            var snap = EnsureSnapshot();
            string targetRoot = CommandJs.StringArg(args, 0) is { } dirArg && dirArg.Trim().Length > 0
                ? NodePath.ResolveUserPath(dirArg, snap.Roots) ?? NodePath.Resolve(dirArg.Trim())
                : FallbackCwd(snap);
            string vscodeDir = Path.Join(targetRoot, ".vscode");
            Directory.CreateDirectory(vscodeDir);
            string outPath = Path.Join(vscodeDir, "launch.json");
            string content = await debugManager.BuildLaunchJsonContentAsync(cancellation: ct);
            await File.WriteAllTextAsync(outPath, content, ct);
            await host.OpenAndShowFileAsync(outPath, null, ct);
            await host.NotifyAsync(NotifyLevel.Info, $"Generated .vscode/launch.json at {outPath}");
            return new JsonObject { ["ok"] = true, ["filePath"] = outPath, ["debugType"] = TsDebugManager.DebugType };
        });

        // 18. runFile
        host.RegisterCommand("awacode.ts.runFile", async (args, ct) =>
        {
            var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0), ct);
            if (active is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active TypeScript/JavaScript file to run.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-document" };
            }
            var snap = EnsureSnapshot();
            string cwd = FallbackCwd(snap);
            var (runtimeExe, runtimeArgs) = debugManager.ResolveRuntimeForFile(active.FileName, snap.Roots);
            List<string> runArgs = [.. runtimeArgs, active.FileName];
            host.Log($"Running '{runtimeExe} {string.Join(' ', runArgs)}' in {cwd}");
            var outcome = await RunSubprocessAsync(runtimeExe, runArgs, cwd, ct);
            LogOutput(host, outcome);
            await host.NotifyAsync(
                outcome.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                outcome.Ok ? $"Finished running {Path.GetFileName(active.FileName)}." : $"File {Path.GetFileName(active.FileName)} failed (exit {outcome.ExitCode}).");
            var result = CommandJs.Outcome(outcome, runtimeExe, runArgs, cwd);
            result["filePath"] = active.FileName;
            return result;
        });

        // 19. testAll
        host.RegisterCommand("awacode.ts.testAll", (_, ct) => RunAllTestsAsync(ct));

        // 20. runTestItem (CodeLens)
        host.RegisterCommand(TsTestCodeLensProvider.RunTestItemCommand, async (args, ct) =>
        {
            string? filePath = null;
            string? testName = null;
            string? runnerOverride = null;
            if (CommandJs.ObjectArg(args, 0) is { } obj)
            {
                filePath = JsJson.GetString(obj, "filePath");
                testName = JsJson.GetString(obj, "testName");
                runnerOverride = JsJson.GetString(obj, "runner");
            }
            else if (CommandJs.StringArg(args, 0) is { } rawPath)
            {
                filePath = rawPath;
                testName = CommandJs.StringArg(args, 1);
            }

            var settings = host.GetSettings();
            var snap = EnsureSnapshot();
            string runner = !string.IsNullOrEmpty(runnerOverride) ? runnerOverride : TsTestDiscovery.DetectTestRunner(snap, settings.TestRunner);

            if (string.IsNullOrEmpty(filePath))
            {
                var active = await host.GetActiveDocumentAsync(null, ct);
                if (active is null)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, "No active test file open.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-document" };
                }
                filePath = active.FileName;
                if (string.IsNullOrEmpty(testName))
                {
                    var parsed = TsTestDiscovery.DiscoverTestsInTsSource(active.Text, active.FileName, snap.Roots.FirstOrDefault(), runner);
                    testName = TsTestDiscovery.FindTestAtLine(parsed, (active.CursorLine ?? 0) + 1)?.Name;
                }
            }

            string cwd = FallbackCwd(snap);
            var (executable, cmdArgs) = TsTestDiscovery.BuildTestRunCommand(runner, new TestRunOptions
            {
                FilePath = filePath,
                TestName = testName,
                WorkspaceRoot = cwd,
            });
            host.Log($"Running test '{testName ?? Path.GetFileName(filePath)}' ({runner}): {executable} {string.Join(' ', cmdArgs)}");
            var outcome = await RunSubprocessAsync(executable, cmdArgs, cwd, ct);
            LogOutput(host, outcome);
            await host.NotifyAsync(
                outcome.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                outcome.Ok ? $"Test '{testName ?? Path.GetFileName(filePath)}' passed ({runner})." : $"Test '{testName ?? Path.GetFileName(filePath)}' failed (exit {outcome.ExitCode}).");
            var result = CommandJs.Outcome(outcome, executable, cmdArgs, cwd);
            result["runner"] = runner;
            if (testName is not null) result["testName"] = testName;
            return result;
        });

        // 21. debugTestItem (CodeLens)
        host.RegisterCommand(TsTestCodeLensProvider.DebugTestItemCommand, async (args, ct) =>
        {
            string? filePath = null;
            string? testName = null;
            string? runnerOverride = null;
            if (CommandJs.ObjectArg(args, 0) is { } obj)
            {
                filePath = JsJson.GetString(obj, "filePath");
                testName = JsJson.GetString(obj, "testName");
                runnerOverride = JsJson.GetString(obj, "runner");
            }
            else if (CommandJs.StringArg(args, 0) is { } rawPath)
            {
                filePath = rawPath;
                testName = CommandJs.StringArg(args, 1);
            }

            var settings = host.GetSettings();
            var snap = EnsureSnapshot();
            string runner = !string.IsNullOrEmpty(runnerOverride) ? runnerOverride : TsTestDiscovery.DetectTestRunner(snap, settings.TestRunner);

            if (string.IsNullOrEmpty(filePath))
            {
                var active = await host.GetActiveDocumentAsync(null, ct);
                if (active is null)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, "No active test file to debug.");
                    return new JsonObject { ["ok"] = false, ["started"] = false, ["reason"] = "no-document" };
                }
                filePath = active.FileName;
                if (string.IsNullOrEmpty(testName))
                {
                    var parsed = TsTestDiscovery.DiscoverTestsInTsSource(active.Text, active.FileName, snap.Roots.FirstOrDefault(), runner);
                    testName = TsTestDiscovery.FindTestAtLine(parsed, (active.CursorLine ?? 0) + 1)?.Name;
                }
            }

            var config = debugManager.BuildTestDebugConfiguration(runner, filePath, testName, FallbackCwd(snap));
            bool started = await host.StartDebuggingAsync(config, ct);
            host.Log($"Debug TS/JS test '{testName ?? Path.GetFileName(filePath)}' ({runner}) with {TsDebugManager.DebugType} (started={(started ? "true" : "false")})");
            return new JsonObject
            {
                ["ok"] = true,
                ["started"] = started,
                ["runner"] = runner,
                ["testName"] = testName,
                ["config"] = config,
            };
        });
    }
}
