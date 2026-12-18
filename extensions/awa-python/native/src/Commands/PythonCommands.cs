// Port of src/commands/pythonCommands.ts: command registrations for all 15 awacode.python.* commands.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AwA.Code.Extensibility;

namespace AwaPython;

public static partial class PythonCommands
{
    private static readonly TimeSpan VenvTimeout = TimeSpan.FromMilliseconds(60_000);

    [GeneratedRegex(@"[\\/:\s\0]")]
    private static partial Regex InvalidVenvNameRegex();

    internal static string? ValidateVenvName(string? val)
    {
        if (string.IsNullOrEmpty(val) || val is "." or ".." || InvalidVenvNameRegex().IsMatch(val))
            return "Provide a valid single folder name such as .venv";
        return null;
    }

    internal static bool IsStrictlyInsideRoot(string candidatePath, string rootPath)
    {
        string fullRoot = Path.GetFullPath(rootPath);
        string fullCandidate = Path.GetFullPath(candidatePath);
        string relative = Path.GetRelativePath(fullRoot, fullCandidate);
        if (string.IsNullOrEmpty(relative) || relative == "." || Path.IsPathRooted(relative))
            return false;
        return relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static void Register(
        PythonHost host,
        PythonWorkspaceModel workspaceModel,
        PythonEnvironmentsTreeProvider environmentsProvider,
        PythonTestManager testManager,
        PythonTestExplorerProvider testExplorerProvider,
        PythonStatusBarManager statusBar,
        PythonDebugManager debugManager,
        Func<CancellationToken, Task>? onEnvironmentChanged = null)
    {
        void Reg(string id, Func<CommandArgs, CancellationToken, Task<JsonNode?>> handler) =>
            host.Context.Subscriptions.Add(host.Commands.Register(id, handler));

        async Task<PythonWorkspaceSnapshot> RefreshAllAsync(CancellationToken ct)
        {
            var snap = await environmentsProvider.RefreshAsync(ct);
            statusBar.UpdateFromWorkspace(snap);
            return snap;
        }

        string FallbackRoot(PythonWorkspaceSnapshot snap) => snap.Roots.FirstOrDefault() ?? Directory.GetCurrentDirectory();

        // A relative path argument is resolved against the first workspace root (never the host's working directory).
        string? ResolveUserPath(string path)
        {
            if (Path.IsPathFullyQualified(path)) return Path.GetFullPath(path);
            var roots = host.GetWorkspaceRoots();
            return roots.Count > 0 ? FileSystem.ResolveAgainst(roots[0], path) : null;
        }

        // 1. doctor
        Reg("awacode.python.doctor", async (_, ct) =>
        {
            var settings = host.GetSettings();
            var snap = await RefreshAllAsync(ct);
            var tooling = await PythonToolingDetector.DetectPythonToolingAsync(settings, snap, ct);
            var report = PythonToolingDetector.BuildPythonDoctorReport(tooling, snap);
            statusBar.UpdateFromDoctor(report);
            foreach (var line in report.SummaryLines)
                host.Log(line);
            await host.NotifyAsync(
                report.Health == "missing-python" ? NotifyLevel.Error : report.Health == "degraded" ? NotifyLevel.Warning : NotifyLevel.Info,
                $"Python Doctor: {report.Health} (python={tooling.Python.Version ?? "missing"}, venv={tooling.ActiveVenv.Name ?? "none"}, deps={report.Workspace.DependencyCount})");
            return report.ToJson();
        });

        // 2. selectInterpreter
        Reg("awacode.python.selectInterpreter", async (args, ct) =>
        {
            var snap = await RefreshAllAsync(ct);
            string? selectedPath = null;

            if (CommandJs.TrimmedStringArg(args, 0) is { } pathArg)
            {
                selectedPath = ResolveUserPath(pathArg);
            }
            else if (CommandJs.ObjectArg(args, 0) is { } obj && CommandJs.Has(obj, "interpreter"))
            {
                selectedPath = CommandJs.Str(CommandJs.Prop(obj, "interpreter"), "path");
            }
            else
            {
                var interpreters = snap.Interpreters;
                if (interpreters.Count == 0)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, "No Python interpreters found. Install Python 3.12+ or create a .venv.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-interpreters" };
                }
                var picks = interpreters.Select(interp => new QuickPickItem(interp.DisplayLabel)
                {
                    Description = interp.Kind,
                    Detail = interp.Path,
                    Picked = interp.Path == snap.ActiveInterpreter?.Path,
                }).ToArray();
                var chosen = await host.Window.ShowQuickPickAsync(picks, new QuickPickOptions
                {
                    Title = "Select Python Interpreter",
                    PlaceHolder = "Choose Python interpreter / virtual environment for this workspace",
                }, ct);
                int index = chosen is null ? -1 : Array.FindIndex(picks, p => ReferenceEquals(p, chosen));
                selectedPath = index >= 0 ? interpreters[index].Path : null;
            }

            if (string.IsNullOrEmpty(selectedPath))
                return CommandJs.Cancelled();

            await host.WorkspaceStore.UpdateAsync(PythonEnvironmentDetector.StateActiveInterpreter, selectedPath);
            var nextSnap = await RefreshAllAsync(ct);
            if (onEnvironmentChanged is not null)
                await onEnvironmentChanged(ct);
            await host.NotifyAsync(NotifyLevel.Info, $"Active Python interpreter: {nextSnap.ActiveInterpreter?.DisplayLabel ?? selectedPath}");
            return new JsonObject
            {
                ["ok"] = true,
                ["interpreterPath"] = selectedPath,
                ["activeInterpreter"] = nextSnap.ActiveInterpreter?.ToJson(),
            };
        });

        // 3. refreshEnvironments
        Reg("awacode.python.refreshEnvironments", async (_, ct) =>
        {
            var snap = await RefreshAllAsync(ct);
            host.Log($"Refreshed Python environments: {snap.Interpreters.Count} interpreter(s), {snap.Dependencies.Count} dependency(ies)");
            return snap.ToJson();
        });

        // 4. discoverTests
        Reg("awacode.python.discoverTests", async (_, ct) =>
        {
            var discovery = testManager.DiscoverWorkspaceTests(ct);
            host.Log($"Discovered {discovery.TotalTests} Python test(s) in {discovery.Files.Count} file(s).");
            await host.NotifyAsync(NotifyLevel.Info, $"Discovered {discovery.TotalTests} Python test(s) across {discovery.Files.Count} file(s).");
            return discovery.ToJson();
        });

        // 5. runAllTests
        Reg("awacode.python.runAllTests", async (_, ct) =>
        {
            testManager.DiscoverWorkspaceTests(ct);
            var summary = await testManager.RunTestsAsync(cancellation: ct);
            host.Log($"Ran all Python tests ({summary.Framework}): passed={summary.Passed}, failed={summary.Failed}, skipped={summary.Skipped}");
            await host.NotifyAsync(
                summary.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                summary.Ok
                    ? $"Python tests passed ({summary.Passed} passed, {summary.Skipped} skipped)."
                    : $"Python tests failed (passed={summary.Passed}, failed={summary.Failed}, exit={summary.ExitCode}).");
            return summary.ToJson();
        });

        // 6. runTestAtCursor
        Reg("awacode.python.runTestAtCursor", async (args, ct) =>
        {
            string? targetNodeId = null;
            JsonNode? targetTestJson = null;
            string? targetFramework = null;

            if (CommandJs.ObjectArg(args, 0) is { } node && CommandJs.Has(node, "kind"))
            {
                string? kind = CommandJs.Str(node, "kind");
                if (kind == "test")
                {
                    var test = CommandJs.Prop(node, "test");
                    targetNodeId = CommandJs.Str(test, "nodeId");
                    targetTestJson = test is { } t ? JsonNode.Parse(t.GetRawText()) : null;
                    targetFramework = CommandJs.Str(test, "framework");
                }
                else if (kind == "class")
                {
                    var cls = CommandJs.Prop(node, "cls");
                    targetNodeId = $"{CommandJs.Str(cls, "relativePath") ?? "undefined"}::{CommandJs.Str(cls, "name") ?? "undefined"}";
                }
            }
            else
            {
                var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0));
                if (active is null)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, "No active Python test file.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-document" };
                }
                int oneBasedLine = (CommandJs.NumberArg(args, 1) ?? active.Editor?.Selection.Active.Line ?? 0) + 1;
                var parsed = PythonTestDiscovery.DiscoverPythonTestsInSource(active.Document.GetText(), active.Document.FileName, host.GetWorkspaceRoots().FirstOrDefault());
                var targetTest = PythonTestDiscovery.FindPythonTestAtLine(parsed, oneBasedLine);
                if (targetTest is null)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, $"No test function found in {active.Document.FileName}.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-test-found" };
                }
                targetNodeId = targetTest.NodeId;
                targetTestJson = targetTest.ToJson();
                targetFramework = targetTest.Framework;
            }

            var summary = await testManager.RunTestsAsync(
                !string.IsNullOrEmpty(targetNodeId) ? [targetNodeId] : null,
                targetFramework is "pytest" or "unittest" ? targetFramework : null,
                ct);
            var result = summary.ToJson();
            if (targetNodeId is not null) result["nodeId"] = targetNodeId;
            result["test"] = targetTestJson;
            return result;
        });

        // 7. runFailedTests
        Reg("awacode.python.runFailedTests", async (_, ct) =>
        {
            var failedIds = testManager.GetFailedNodeIds();
            if (failedIds.Count == 0)
            {
                await host.NotifyAsync(NotifyLevel.Info, "No failed Python tests recorded to re-run.");
                return new JsonObject { ["ok"] = true, ["skipped"] = true, ["failedIds"] = new JsonArray() };
            }
            var summary = await testManager.RunTestsAsync(failedIds, cancellation: ct);
            await host.NotifyAsync(
                summary.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                summary.Ok ? $"All {failedIds.Count} previously failed test(s) passed." : $"Re-run still has {summary.Failed} failure(s).");
            var result = summary.ToJson();
            result["retriedIds"] = ModelJson.StringArray(failedIds);
            return result;
        });

        // 8. debugCurrentFile
        Reg("awacode.python.debugCurrentFile", async (args, ct) =>
        {
            var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0));
            if (active is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active Python file to debug.");
                return new JsonObject { ["ok"] = false, ["started"] = false, ["reason"] = "no-document" };
            }
            var config = await debugManager.BuildFileLaunchConfigurationAsync(active.Document.FileName, cancellation: ct);
            bool started = await host.StartDebuggingAsync(config);
            host.Log($"Debug current file '{active.Document.FileName}' with awa-debugpy (started={(started ? "true" : "false")})");
            if (!started)
                await host.NotifyAsync(NotifyLevel.Info, $"Prepared awa-debugpy launch config for {Path.GetFileName(active.Document.FileName)} (python={config["python"]?.GetValue<string>()}).");
            return new JsonObject { ["ok"] = true, ["started"] = started, ["config"] = config };
        });

        // 9. organizeImports
        Reg("awacode.python.organizeImports", async (args, _) =>
        {
            var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0));
            if (active is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active Python document to organize imports.");
                return new JsonObject { ["ok"] = false, ["changed"] = false };
            }
            var localPackages = new List<string>();
            if (workspaceModel.GetSnapshot()?.Pyproject?.ProjectName is { Length: > 0 } projectName)
                localPackages.Add(projectName.Replace('-', '_'));
            string original = active.Document.GetText();
            string organized = PythonRefactorEngine.OrganizePythonImportsText(original, localPackages);
            if (organized == original)
                return new JsonObject { ["ok"] = true, ["changed"] = false };
            bool applied = await host.ApplyFullDocumentEditAsync(active.Document, organized);
            host.Log($"Organized Python imports in {active.Document.FileName} (applied={(applied ? "true" : "false")})");
            return new JsonObject { ["ok"] = applied, ["changed"] = applied };
        });

        // 10. addTypeAnnotationsStub
        Reg("awacode.python.addTypeAnnotationsStub", async (args, _) =>
        {
            var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0));
            if (active is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active Python document.");
                return new JsonObject { ["ok"] = false, ["changed"] = false };
            }
            int line = CommandJs.NumberArg(args, 1) ?? active.Editor?.Selection.Active.Line ?? 0;
            var res = PythonRefactorEngine.AddTypeAnnotationsStubText(active.Document.GetText(), line);
            if (!res.Changed)
            {
                await host.NotifyAsync(NotifyLevel.Info, "No unannotated Python function found near cursor.");
                return new JsonObject { ["ok"] = false, ["changed"] = false };
            }
            bool applied = await host.ApplyFullDocumentEditAsync(active.Document, res.Text);
            host.Log($"Added type annotation stubs to '{res.FunctionName}' (applied={(applied ? "true" : "false")})");
            return new JsonObject { ["ok"] = applied, ["changed"] = applied, ["functionName"] = res.FunctionName, ["usedAny"] = res.UsedAny };
        });

        // 11. createVirtualEnv
        Reg("awacode.python.createVirtualEnv", async (args, ct) =>
        {
            var snap = await RefreshAllAsync(ct);
            string root = CommandJs.TrimmedStringArg(args, 1) is { } rootArg ? ResolveUserPath(rootArg) ?? FallbackRoot(snap) : FallbackRoot(snap);

            string? venvName = CommandJs.TrimmedStringArg(args, 0);
            if (venvName is null)
            {
                venvName = await host.Window.ShowInputBoxAsync(new InputBoxOptions
                {
                    Title = "Create Python Virtual Environment",
                    Prompt = "Directory name for the virtual environment",
                    Value = ".venv",
                    ValidateInput = static val => Task.FromResult(ValidateVenvName(val)),
                }, ct);
                if (string.IsNullOrEmpty(venvName))
                    return CommandJs.Cancelled();
            }

            if (ValidateVenvName(venvName) is { } validationError)
            {
                await host.NotifyAsync(NotifyLevel.Error, $"Invalid virtual environment name '{venvName}': {validationError}");
                return new JsonObject { ["ok"] = false, ["error"] = validationError };
            }

            string venvPath = Path.Join(root, venvName);
            if (!IsStrictlyInsideRoot(venvPath, root))
            {
                const string escapeError = "Virtual environment path must stay strictly inside the workspace root.";
                await host.NotifyAsync(NotifyLevel.Error, escapeError);
                return new JsonObject { ["ok"] = false, ["venvPath"] = venvPath, ["error"] = escapeError };
            }
            string pythonExe = await debugManager.GetActivePythonPathAsync(ct);
            string? exe = ProcessRunner.ResolveExecutable(pythonExe);
            string? error = null;
            if (exe is null)
            {
                error = $"Python interpreter '{pythonExe}' was not found (only absolute paths or PATH commands are run).";
            }
            else
            {
                var proc = await ProcessRunner.RunAsync(exe, ["-m", "venv", venvPath], root, VenvTimeout, cancellation: ct);
                if (proc.FailedToStart) error = proc.StartError;
                else if (proc.TimedOut) error = $"Command timed out after {VenvTimeout.TotalMilliseconds:0}ms: {pythonExe} -m venv {venvPath}";
                else if (!proc.Ok) error = $"Command failed: {pythonExe} -m venv {venvPath}\n{proc.Stderr}".TrimEnd();
            }
            if (error is not null)
            {
                await host.NotifyAsync(NotifyLevel.Error, $"Failed to create virtual environment at {venvPath}: {error}");
                return new JsonObject { ["ok"] = false, ["venvPath"] = venvPath, ["error"] = error };
            }

            var nextSnap = await RefreshAllAsync(ct);
            string resolvedVenv = Path.GetFullPath(venvPath);
            var createdInterp = nextSnap.Interpreters.FirstOrDefault(i => !string.IsNullOrEmpty(i.EnvDir) && Path.GetFullPath(i.EnvDir) == resolvedVenv);
            if (createdInterp is not null)
            {
                await host.WorkspaceStore.UpdateAsync(PythonEnvironmentDetector.StateActiveInterpreter, createdInterp.Path);
                await RefreshAllAsync(ct);
                if (onEnvironmentChanged is not null)
                    await onEnvironmentChanged(ct);
            }
            await host.NotifyAsync(NotifyLevel.Info, $"Created virtual environment at {venvPath}.");
            return new JsonObject { ["ok"] = true, ["venvPath"] = venvPath, ["interpreter"] = createdInterp?.ToJson() };
        });

        // 12. inspectDependencies
        Reg("awacode.python.inspectDependencies", async (_, ct) =>
        {
            var snap = await RefreshAllAsync(ct);
            var byGroup = new JsonObject();
            foreach (var dep in snap.Dependencies)
                byGroup[dep.Group] = (byGroup[dep.Group]?.GetValue<int>() ?? 0) + 1;
            host.Log($"Python dependencies: {snap.Dependencies.Count} total ({Stringify(byGroup)})");
            await host.NotifyAsync(NotifyLevel.Info, $"Found {snap.Dependencies.Count} Python dependency(ies) across {byGroup.Count} group(s).");
            return new JsonObject
            {
                ["ok"] = true,
                ["projectName"] = snap.Pyproject?.ProjectName,
                ["requiresPython"] = snap.Pyproject?.RequiresPython,
                ["total"] = snap.Dependencies.Count,
                ["byGroup"] = byGroup,
                ["dependencies"] = ModelJson.Array(snap.Dependencies, static d => d.ToJson()),
            };
        });

        // 13. generatePyprojectToml
        Reg("awacode.python.generatePyprojectToml", async (args, ct) =>
        {
            var snap = await RefreshAllAsync(ct);
            string targetDir = CommandJs.TrimmedStringArg(args, 1) is { } dirArg ? ResolveUserPath(dirArg) ?? FallbackRoot(snap) : FallbackRoot(snap);

            string? projectName = CommandJs.TrimmedStringArg(args, 0);
            projectName ??= await host.Window.ShowInputBoxAsync(new InputBoxOptions
            {
                Title = "Generate pyproject.toml",
                Prompt = "Python project name (PEP 621)",
                Value = Path.GetFileName(Path.TrimEndingDirectorySeparator(targetDir)),
            }, ct);
            if (string.IsNullOrEmpty(projectName))
                return CommandJs.Cancelled();

            string outPath = Path.Join(targetDir, "pyproject.toml");
            string content = PythonRefactorEngine.BuildPyprojectTomlTemplate(new PyprojectTemplateOptions { Name = projectName });
            await File.WriteAllTextAsync(outPath, content, ct);
            await RefreshAllAsync(ct);
            await host.OpenAndShowFileAsync(outPath);
            await host.NotifyAsync(NotifyLevel.Info, $"Generated pyproject.toml at {outPath}");
            return new JsonObject { ["ok"] = true, ["filePath"] = outPath, ["projectName"] = projectName };
        });

        // 14. showOutput
        Reg("awacode.python.showOutput", async (_, _) =>
        {
            bool shown = await host.ShowOutputAsync();
            return new JsonObject { ["ok"] = true, ["shown"] = shown, ["logCount"] = host.Logs.Count };
        });

        // 15. goToTest
        Reg("awacode.python.goToTest", async (args, _) =>
        {
            string? filePath = null;
            JsonElement? line = null;
            if (CommandJs.ObjectArg(args, 0) is { } obj)
            {
                if (CommandJs.Truthy(obj, "test"))
                {
                    var test = CommandJs.Prop(obj, "test");
                    filePath = CommandJs.Str(test, "filePath");
                    line = CommandJs.Prop(test, "line");
                }
                else if (CommandJs.Truthy(obj, "cls"))
                {
                    var cls = CommandJs.Prop(obj, "cls");
                    filePath = CommandJs.Str(cls, "filePath");
                    line = CommandJs.Prop(cls, "line");
                }
                else if (CommandJs.Truthy(obj, "filePath"))
                {
                    filePath = CommandJs.Str(obj, "filePath");
                    line = CommandJs.Prop(obj, "line");
                }
            }
            string? resolved = string.IsNullOrEmpty(filePath) ? null : ResolveUserPath(filePath);
            if (resolved is null || !Path.Exists(resolved))
                return new JsonObject { ["ok"] = false, ["opened"] = false };

            int? oneBasedLine = line is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out var d) && d >= 1 && d <= int.MaxValue ? (int)d : null;
            var res = await host.OpenAndShowFileAsync(resolved, oneBasedLine);
            testExplorerProvider.Refresh();
            var result = new JsonObject { ["ok"] = res.Opened, ["filePath"] = filePath };
            if (line is { } l) result["line"] = JsonNode.Parse(l.GetRawText());
            result["opened"] = res.Opened;
            result["shown"] = res.Shown;
            if (res.Uri is not null) result["uri"] = res.Uri;
            return result;
        });

        // 16. runFile
        Reg("awacode.python.runFile", async (args, ct) =>
        {
            var active = await host.GetActiveDocumentAsync(CommandJs.StringArg(args, 0));
            if (active is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active Python file to run.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-document" };
            }

            string filePath = active.Document.FileName;
            string pythonExe = await debugManager.GetActivePythonPathAsync(ct);
            string? exe = ProcessRunner.ResolveExecutable(pythonExe);
            string cwd = host.GetWorkspaceRoots().FirstOrDefault() ?? Path.GetDirectoryName(filePath) ?? Directory.GetCurrentDirectory();
            if (exe is null)
            {
                string err = $"Python interpreter '{pythonExe}' was not found (only absolute paths or PATH commands are run).";
                await host.NotifyAsync(NotifyLevel.Error, err);
                return new JsonObject { ["ok"] = false, ["filePath"] = filePath, ["python"] = pythonExe, ["error"] = err };
            }

            host.Log($"Running Python file '{filePath}' with {exe}");
            var proc = await ProcessRunner.RunAsync(exe, [filePath], cwd, VenvTimeout, cancellation: ct);
            if (proc.Stdout.Trim().Length > 0) host.Log(proc.Stdout.Trim());
            if (proc.Stderr.Trim().Length > 0) host.Log(proc.Stderr.Trim());
            int exitCode = proc.FailedToStart || proc.TimedOut ? 1 : proc.ExitCode;
            bool ok = !proc.FailedToStart && !proc.TimedOut && exitCode == 0;
            await host.NotifyAsync(
                ok ? NotifyLevel.Info : NotifyLevel.Error,
                ok ? $"Finished running {Path.GetFileName(filePath)}." : $"Python file {Path.GetFileName(filePath)} failed (exit {exitCode}).");
            return new JsonObject
            {
                ["ok"] = ok,
                ["filePath"] = filePath,
                ["python"] = exe,
                ["command"] = $"{exe} {filePath}",
                ["exitCode"] = exitCode,
                ["stdout"] = proc.Stdout,
                ["stderr"] = proc.FailedToStart ? (proc.StartError ?? "") : proc.Stderr,
                ["cwd"] = cwd,
            };
        });

        // 17. runTestItem (CodeLens / Test Explorer single test or class)
        Reg(PythonTestCodeLensProvider.RunTestItemCommand, async (args, ct) =>
        {
            string? targetNodeId = null;
            string? targetFramework = null;
            if (CommandJs.ObjectArg(args, 0) is { } obj)
            {
                targetNodeId = CommandJs.Str(obj, "nodeId");
                targetFramework = CommandJs.Str(obj, "framework");
            }
            else if (CommandJs.TrimmedStringArg(args, 0) is { } rawNodeId)
            {
                targetNodeId = rawNodeId;
                targetFramework = CommandJs.TrimmedStringArg(args, 1);
            }

            if (string.IsNullOrEmpty(targetNodeId))
            {
                var active = await host.GetActiveDocumentAsync();
                if (active is null)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, "No active Python test file.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-document" };
                }
                int oneBasedLine = (active.Editor?.Selection.Active.Line ?? 0) + 1;
                var parsed = PythonTestDiscovery.DiscoverPythonTestsInSource(active.Document.GetText(), active.Document.FileName, host.GetWorkspaceRoots().FirstOrDefault());
                var found = PythonTestDiscovery.FindPythonTestAtLine(parsed, oneBasedLine);
                if (found is null)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, $"No test function found in {active.Document.FileName}.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-test-found" };
                }
                targetNodeId = found.NodeId;
                targetFramework = found.Framework;
            }

            var summary = await testManager.RunTestsAsync(
                [targetNodeId],
                targetFramework is "pytest" or "unittest" ? targetFramework : null,
                ct);
            await host.NotifyAsync(
                summary.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                summary.Ok ? $"Python test '{targetNodeId}' passed." : $"Python test '{targetNodeId}' failed (exit {summary.ExitCode}).");
            var result = summary.ToJson();
            result["nodeId"] = targetNodeId;
            return result;
        });

        // 18. debugTestItem (CodeLens debug test or class via awa-debugpy)
        Reg(PythonTestCodeLensProvider.DebugTestItemCommand, async (args, ct) =>
        {
            string? targetNodeId = null;
            string? targetFramework = null;
            if (CommandJs.ObjectArg(args, 0) is { } obj)
            {
                targetNodeId = CommandJs.Str(obj, "nodeId");
                targetFramework = CommandJs.Str(obj, "framework");
            }
            else if (CommandJs.TrimmedStringArg(args, 0) is { } rawNodeId)
            {
                targetNodeId = rawNodeId;
                targetFramework = CommandJs.TrimmedStringArg(args, 1);
            }

            if (string.IsNullOrEmpty(targetNodeId))
            {
                var active = await host.GetActiveDocumentAsync();
                if (active is null)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, "No active Python test file to debug.");
                    return new JsonObject { ["ok"] = false, ["started"] = false, ["reason"] = "no-document" };
                }
                int oneBasedLine = (active.Editor?.Selection.Active.Line ?? 0) + 1;
                var parsed = PythonTestDiscovery.DiscoverPythonTestsInSource(active.Document.GetText(), active.Document.FileName, host.GetWorkspaceRoots().FirstOrDefault());
                var found = PythonTestDiscovery.FindPythonTestAtLine(parsed, oneBasedLine);
                if (found is null)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, $"No test function found in {active.Document.FileName}.");
                    return new JsonObject { ["ok"] = false, ["started"] = false, ["reason"] = "no-test-found" };
                }
                targetNodeId = found.NodeId;
                targetFramework = found.Framework;
            }

            var settings = host.GetSettings();
            string fw = targetFramework is "pytest" or "unittest"
                ? targetFramework
                : (settings.UnittestEnabled && !settings.PytestEnabled ? "unittest" : "pytest");
            var config = fw == "unittest"
                ? await debugManager.BuildUnittestDebugConfigurationAsync(targetNodeId, ct)
                : await debugManager.BuildPytestDebugConfigurationAsync(targetNodeId, ct);
            bool started = await host.StartDebuggingAsync(config);
            host.Log($"Debug Python test '{targetNodeId}' ({fw}) with awa-debugpy (started={(started ? "true" : "false")})");
            return new JsonObject
            {
                ["ok"] = true,
                ["started"] = started,
                ["nodeId"] = targetNodeId,
                ["framework"] = fw,
                ["config"] = config,
            };
        });
    }

    /// <summary><c>JSON.stringify(node)</c> (compact, no HTML / non-ASCII escaping).</summary>
    public static string Stringify(JsonNode node)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            node.WriteTo(w);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
