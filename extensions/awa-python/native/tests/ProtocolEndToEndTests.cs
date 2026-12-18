using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaPython.Tests;

// Port of test 5 (and the host-facing parts of tests 2 and 3) of the Node suite: the real native host process is
// driven over extension protocol v2, every command runs end to end, including a real `python3 -m unittest` run.
public sealed class ProtocolEndToEndTests
{
    private static IReadOnlyList<string> ManifestCommands()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Join(NativeHostHarness.ExtensionDirectory, "package.json")));
        return [.. doc.RootElement.GetProperty("contributes").GetProperty("commands").EnumerateArray().Select(static c => c.GetProperty("command").GetString()!)];
    }

    private static string Str(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    private static bool Bool(JsonElement e, string name) => e.GetProperty(name).GetBoolean();

    private static int Int(JsonElement e, string name) => e.GetProperty(name).GetInt32();

    private static readonly string SampleTest = Lines.Join(
        "import unittest",
        "",
        "class TestSample(unittest.TestCase):",
        "    def test_truth(self):",
        "        self.assertEqual(2 + 2, 4)",
        "");

    [Fact]
    public async Task FullHostRunsEveryCommandEndToEnd()
    {
        using var temp = new TempDir("awa-py-e2e-");
        using var data = new TempDir("awa-py-data-");
        string root = temp.Path;
        string samplePath = temp.Write("test_sample.py", SampleTest);
        var config = new JsonObject
        {
            ["awacode.python.testing.pytestEnabled"] = false,
            ["awacode.python.testing.unittestEnabled"] = true,
        };

        await using var host = await NativeHostHarness.StartAsync(root, data.Path, config);
        var registered = await host.ActivateAsync();
        Assert.Equal(18, registered.Count);
        Assert.Equal(ManifestCommands().Order(StringComparer.Ordinal), registered.Order(StringComparer.Ordinal));
        Assert.Equal(AwaPython.PythonExtension.RegisteredCommands.Order(StringComparer.Ordinal), registered.Order(StringComparer.Ordinal));

        // Tree views, debug type, CodeLens provider, output channel and status bar items light up.
        var treeViews = host.Events("ui/treeViewRegister").Select(e => Str(e, "treeViewId")).ToList();
        Assert.Contains("awacode.python.environments", treeViews);
        Assert.Contains("awacode.python.testExplorer", treeViews);
        Assert.Contains(host.Events("debugTypesRegistered"), e => e.GetProperty("debugTypes").EnumerateArray().Any(t => t.GetString() == "awa-debugpy"));
        var codeLensReg = Assert.Single(host.Events("languageFeatureRegistered"), e => Str(e, "kind") == "codeLens");
        int codeLensHandle = Int(codeLensReg, "handle");
        Assert.Contains(host.Events("ui/outputChannelUpdate"), e => Str(e, "kind") == "register" && Str(e, "label") == "AwA Python & Pytest");
        await host.WaitForEventAsync("ui/outputChannelUpdate", e => e.GetProperty("content").GetString()?.Contains("Activated awacode.python v0.3.0 (18 commands", StringComparison.Ordinal) == true);
        var interpreterBadge = await host.WaitForEventAsync("ui/statusBarSet", e => Str(e, "id") == "python.interpreter" && Str(e, "text").StartsWith("Python ", StringComparison.Ordinal));
        Assert.Equal("awacode.python.selectInterpreter", Str(interpreterBadge, "commandId"));
        Assert.Equal("awacode.python.python.interpreter", Str(interpreterBadge, "entryId"));
        Assert.Contains(host.Events("ui/statusBarSet"), e => Str(e, "id") == "python.doctor" && Str(e, "text") == "Python Doctor" && Str(e, "commandId") == "awacode.python.doctor");

        // generatePyprojectToml writes, refreshes and reveals the file.
        var pyprojRes = await host.ExecuteCommandAsync("awacode.python.generatePyprojectToml", "sample-py", root);
        Assert.True(Bool(pyprojRes, "ok"));
        Assert.Equal("sample-py", Str(pyprojRes, "projectName"));
        string pyprojectPath = Path.Join(root, "pyproject.toml");
        Assert.Equal(pyprojectPath, Str(pyprojRes, "filePath"));
        Assert.True(File.Exists(pyprojectPath));
        Assert.Contains(NativeHostHarness.UriOf(pyprojectPath), host.ShownDocuments);

        var depsRes = await host.ExecuteCommandAsync("awacode.python.inspectDependencies");
        Assert.True(Bool(depsRes, "ok"));
        Assert.Equal("sample-py", Str(depsRes, "projectName"));
        Assert.Equal(">=3.12", Str(depsRes, "requiresPython"));
        Assert.True(Int(depsRes, "total") >= 4);
        Assert.Equal(4, depsRes.GetProperty("byGroup").GetProperty("dev").GetInt32());
        Assert.Contains(host.OutputLines(), l => l == "[AwA Python] Python dependencies: 4 total ({\"dev\":4})");

        var discRes = await host.ExecuteCommandAsync("awacode.python.discoverTests");
        Assert.Equal(1, Int(discRes, "totalTests"));
        Assert.Equal("test_sample.py", Str(discRes.GetProperty("files")[0], "relativePath"));
        Assert.Contains(host.Messages, m => m.Message == "Discovered 1 Python test(s) across 1 file(s).");

        // Real python3 -m unittest execution!
        var runRes = await host.ExecuteCommandAsync("awacode.python.runAllTests");
        Assert.True(Bool(runRes, "ok"), runRes.GetRawText());
        Assert.Equal("unittest", Str(runRes, "framework"));
        Assert.Equal(1, Int(runRes, "passed"));
        Assert.Equal(0, Int(runRes, "failed"));
        Assert.Equal(0, Int(runRes, "exitCode"));
        Assert.Contains(host.Messages, m => m.Severity == 1 && m.Message == "Python tests passed (1 passed, 0 skipped).");

        // Test Explorer tree over the protocol: file -> class -> test with a "pass" icon after the run.
        var fileItems = await host.GetTreeChildrenAsync("awacode.python.testExplorer");
        var fileItem = Assert.Single(fileItems);
        Assert.Equal("test_sample.py", Str(fileItem, "label"));
        Assert.Equal("1 tests", Str(fileItem, "description"));
        var classItem = Assert.Single(await host.GetTreeChildrenAsync("awacode.python.testExplorer", Str(fileItem, "handle")));
        Assert.Equal("TestSample", Str(classItem, "label"));
        Assert.Equal("unittest · 1 tests", Str(classItem, "description"));
        Assert.Equal("awacode.python.goToTest", Str(classItem, "commandId"));
        var testItem = Assert.Single(await host.GetTreeChildrenAsync("awacode.python.testExplorer", Str(classItem, "handle")));
        Assert.Equal("test_truth", Str(testItem, "label"));
        Assert.Equal("pass", Str(testItem, "iconId"));
        Assert.Equal("awaPythonTestFunction", Str(testItem, "contextValue"));

        // Refactorings on an open editor.
        string appPath = Path.Join(root, "app.py");
        await host.OpenEditorAsync(appPath, "import requests\nimport sys\n\ndef greet(user, count=1):\n    return f\"hi {user}\"\n", line: 3);

        var orgRes = await host.ExecuteCommandAsync("awacode.python.organizeImports");
        Assert.True(Bool(orgRes, "ok"));
        Assert.True(Bool(orgRes, "changed"));
        Assert.Equal("import sys\n\nimport requests\n\ndef greet(user, count=1):\n    return f\"hi {user}\"\n", host.GetDocumentText(appPath));
        var unchanged = await host.ExecuteCommandAsync("awacode.python.organizeImports");
        Assert.True(Bool(unchanged, "ok"));
        Assert.False(Bool(unchanged, "changed"));

        var stubRes = await host.ExecuteCommandAsync("awacode.python.addTypeAnnotationsStub", null, 4);
        Assert.True(Bool(stubRes, "ok"));
        Assert.Equal("greet", Str(stubRes, "functionName"));
        Assert.True(Bool(stubRes, "usedAny"));
        Assert.Contains("def greet(user: Any, count: int = 1) -> str:", host.GetDocumentText(appPath));
        Assert.StartsWith("from typing import Any\n", host.GetDocumentText(appPath));

        var dbgRes = await host.ExecuteCommandAsync("awacode.python.debugCurrentFile");
        Assert.True(Bool(dbgRes, "ok"));
        Assert.True(Bool(dbgRes, "started"));
        var dbgConfig = dbgRes.GetProperty("config");
        Assert.Equal("awa-debugpy", Str(dbgConfig, "type"));
        Assert.Equal(appPath, Str(dbgConfig, "program"));
        Assert.Equal("Python: Debug app.py (debugpy)", Str(dbgConfig, "name"));
        var started = Assert.Single(host.Events("debugStartRequested"));
        Assert.Equal("awa-debugpy", JsonNode.Parse(Str(started, "configJson"))!["type"]!.GetValue<string>());
        Assert.Equal(NativeHostHarness.UriOf(root), Str(started, "folderUri"));

        var doctorRes = await host.ExecuteCommandAsync("awacode.python.doctor");
        Assert.True(doctorRes.GetProperty("tooling").GetProperty("python").GetProperty("available").GetBoolean());
        string health = Str(doctorRes, "health");
        Assert.Contains(health, (string[])["healthy", "degraded"]);
        Assert.Contains(host.OutputLines(), l => l.StartsWith("[AwA Python] AwA Python Doctor — status: ", StringComparison.Ordinal));
        await host.WaitForEventAsync("ui/statusBarSet", e => Str(e, "id") == "python.doctor" && Str(e, "text").StartsWith(health == "healthy" ? "Python Doctor ✓" : "Python Doctor ⚠", StringComparison.Ordinal));

        var outRes = await host.ExecuteCommandAsync("awacode.python.showOutput");
        Assert.True(Bool(outRes, "ok"));
        Assert.True(Bool(outRes, "shown"));
        Assert.True(Int(outRes, "logCount") > 0);
        Assert.Contains("workbench.action.output.toggleOutput", host.WorkbenchCommands);

        var goRes = await host.ExecuteCommandAsync("awacode.python.goToTest", new JsonObject { ["filePath"] = samplePath, ["line"] = 4 });
        Assert.True(Bool(goRes, "ok"));
        Assert.True(Bool(goRes, "opened"));
        Assert.True(Bool(goRes, "shown"));
        Assert.Equal(4, Int(goRes, "line"));
        Assert.Equal(NativeHostHarness.UriOf(samplePath), Str(goRes, "uri"));
        var goMissing = await host.ExecuteCommandAsync("awacode.python.goToTest", new JsonObject { ["filePath"] = Path.Join(root, "nope.py") });
        Assert.False(Bool(goMissing, "ok"));

        var atCursor = await host.ExecuteCommandAsync("awacode.python.runTestAtCursor", samplePath, 3);
        Assert.Equal("test_sample.py::TestSample::test_truth", Str(atCursor, "nodeId"));
        Assert.Equal("unittest", Str(atCursor, "framework"));
        Assert.True(Bool(atCursor, "ok"), atCursor.GetRawText());
        Assert.Equal("test_truth", Str(atCursor.GetProperty("test"), "name"));

        // CodeLens over protocol for test_sample.py: class TestSample + def test_truth (2 lenses each = 4).
        await host.OpenEditorAsync(samplePath, SampleTest, line: 0);
        var lensesRes = await host.RequestAsync("provideCodeLenses", new JsonObject
        {
            ["handle"] = codeLensHandle,
            ["uri"] = NativeHostHarness.UriOf(samplePath),
        });
        var lenses = lensesRes.GetProperty("lenses");
        Assert.Equal(4, lenses.GetArrayLength());
        Assert.Equal("awacode.python.runTestItem", Str(lenses[0], "commandId"));
        Assert.Equal("awacode.python.debugTestItem", Str(lenses[1], "commandId"));

        // runTestItem + debugTestItem + runFile over protocol.
        var runItemRes = await host.ExecuteCommandAsync("awacode.python.runTestItem",
            new JsonObject { ["nodeId"] = "test_sample.py::TestSample::test_truth", ["framework"] = "unittest" });
        Assert.True(Bool(runItemRes, "ok"), runItemRes.GetRawText());
        Assert.Equal("test_sample.py::TestSample::test_truth", Str(runItemRes, "nodeId"));

        var dbgItemRes = await host.ExecuteCommandAsync("awacode.python.debugTestItem",
            new JsonObject { ["nodeId"] = "test_sample.py::TestSample::test_truth", ["framework"] = "unittest" });
        Assert.True(Bool(dbgItemRes, "ok"));
        Assert.True(Bool(dbgItemRes, "started"));
        Assert.Equal("unittest", Str(dbgItemRes.GetProperty("config"), "module"));

        string scriptPath = temp.Write("hello.py", "print('hello-from-awa-python')\n");
        var runFileRes = await host.ExecuteCommandAsync("awacode.python.runFile", scriptPath);
        Assert.True(Bool(runFileRes, "ok"), runFileRes.GetRawText());
        Assert.Contains("hello-from-awa-python", Str(runFileRes, "stdout"));

        var nodeRun = await host.ExecuteCommandAsync("awacode.python.runTestAtCursor",
            new JsonObject { ["kind"] = "class", ["cls"] = new JsonObject { ["relativePath"] = "test_sample.py", ["name"] = "TestSample" } });
        Assert.Equal("test_sample.py::TestSample", Str(nodeRun, "nodeId"));
        Assert.Equal(JsonValueKind.Null, nodeRun.GetProperty("test").ValueKind);

        var failedRes = await host.ExecuteCommandAsync("awacode.python.runFailedTests");
        Assert.True(Bool(failedRes, "ok"));
        Assert.True(Bool(failedRes, "skipped"));
        Assert.Equal(0, failedRes.GetProperty("failedIds").GetArrayLength());

        // Quick pick selection persists the interpreter in workspaceState.
        var envSnap = await host.ExecuteCommandAsync("awacode.python.refreshEnvironments");
        Assert.Equal(root, envSnap.GetProperty("roots")[0].GetString());
        Assert.True(envSnap.GetProperty("hasPytestIni").ValueKind == JsonValueKind.False);
        string firstInterpreter = Str(envSnap.GetProperty("interpreters")[0], "path");
        lock (host.QuickPickSelections) host.QuickPickSelections.Enqueue(0);
        var selRes = await host.ExecuteCommandAsync("awacode.python.selectInterpreter");
        Assert.True(Bool(selRes, "ok"));
        Assert.Equal(firstInterpreter, Str(selRes, "interpreterPath"));
        Assert.Equal(firstInterpreter, Str(selRes.GetProperty("activeInterpreter"), "path"));
        lock (host.QuickPickSelections) host.QuickPickSelections.Enqueue(null);
        var cancelled = await host.ExecuteCommandAsync("awacode.python.selectInterpreter");
        Assert.False(Bool(cancelled, "ok"));
        Assert.True(Bool(cancelled, "cancelled"));

        // Direct args[0] validation rejects traversal, dots, colons, separators and whitespace.
        foreach (string badName in new[] { ".", "..", "../evil", "sub/venv", "C:venv", "my venv" })
        {
            var rejected = await host.ExecuteCommandAsync("awacode.python.createVirtualEnv", badName, root);
            Assert.False(Bool(rejected, "ok"), $"Expected '{badName}' to be rejected");
        }

        // Real `python3 -m venv` + automatic activation of the new environment.
        var venvRes = await host.ExecuteCommandAsync("awacode.python.createVirtualEnv", ".venv", root);
        string venvPath = Path.Join(root, ".venv");
        Assert.Equal(venvPath, Str(venvRes, "venvPath"));
        string activeAfterVenv = firstInterpreter;
        if (Bool(venvRes, "ok"))
        {
            var created = venvRes.GetProperty("interpreter");
            Assert.Equal("venv", Str(created, "kind"));
            Assert.Equal(venvPath, Str(created, "envDir"));
            var afterVenv = await host.ExecuteCommandAsync("awacode.python.refreshEnvironments");
            Assert.Equal(venvPath, Str(afterVenv.GetProperty("activeInterpreter"), "envDir"));
            activeAfterVenv = Str(created, "path");
        }
        else
        {
            // Some Linux images ship python3 without the venv/ensurepip module: the command must report it cleanly.
            Assert.Contains("venv", Str(venvRes, "error"), StringComparison.Ordinal);
            Assert.Contains(host.Messages, m => m.Severity == 3 && m.Message.StartsWith("Failed to create virtual environment at ", StringComparison.Ordinal));
        }

        // Environments tree over the protocol.
        var groups = await host.GetTreeChildrenAsync("awacode.python.environments");
        Assert.Equal(["解释器与虚拟环境 (Interpreters)", "项目依赖 (Dependencies)"], groups.Select(g => Str(g, "label")));
        var interpItems = await host.GetTreeChildrenAsync("awacode.python.environments", Str(groups[0], "handle"));
        Assert.StartsWith("★ Python ", Str(interpItems[0], "label"));
        Assert.Equal("awacode.python.selectInterpreter", Str(interpItems[0], "commandId"));
        Assert.Contains(activeAfterVenv, Str(interpItems[0], "commandArgumentsJson"));
        var depItems = await host.GetTreeChildrenAsync("awacode.python.environments", Str(groups[1], "handle"));
        Assert.Equal(4, depItems.Count);

        await host.ShutdownAsync();
        Assert.Equal(0, host.ExitCode);
    }

    [Fact]
    public async Task StrictMinimalHostNeverCrashesCommands()
    {
        using var temp = new TempDir("awa-py-strict-");
        using var data = new TempDir("awa-py-data-");
        temp.Write("test_sample.py", SampleTest);
        await using var host = await NativeHostHarness.StartAsync(temp.Path, data.Path, new JsonObject
        {
            ["awacode"] = new JsonObject
            {
                ["python"] = new JsonObject
                {
                    ["testing"] = new JsonObject { ["pytestEnabled"] = false, ["unittestEnabled"] = true },
                },
            },
        }, strict: true);
        Assert.Equal(18, (await host.ActivateAsync()).Count);

        var pyprojRes = await host.ExecuteCommandAsync("awacode.python.generatePyprojectToml", "strict-app", temp.Path);
        Assert.True(Bool(pyprojRes, "ok"));
        Assert.True(File.Exists(Path.Join(temp.Path, "pyproject.toml")));

        var runRes = await host.ExecuteCommandAsync("awacode.python.runAllTests");
        Assert.True(Bool(runRes, "ok"), runRes.GetRawText());
        Assert.Equal("unittest", Str(runRes, "framework"));
        Assert.Equal(1, Int(runRes, "passed"));

        var doctorRes = await host.ExecuteCommandAsync("awacode.python.doctor");
        Assert.True(doctorRes.GetProperty("tooling").GetProperty("python").GetProperty("available").GetBoolean());

        var outRes = await host.ExecuteCommandAsync("awacode.python.showOutput");
        Assert.True(Bool(outRes, "ok"));
        Assert.False(Bool(outRes, "shown"));

        // No document at all: graceful results instead of errors.
        var orgRes = await host.ExecuteCommandAsync("awacode.python.organizeImports");
        Assert.False(Bool(orgRes, "ok"));
        var dbgRes = await host.ExecuteCommandAsync("awacode.python.debugCurrentFile");
        Assert.Equal("no-document", Str(dbgRes, "reason"));
        var stubRes = await host.ExecuteCommandAsync("awacode.python.addTypeAnnotationsStub");
        Assert.False(Bool(stubRes, "changed"));
        var cursorRes = await host.ExecuteCommandAsync("awacode.python.runTestAtCursor");
        Assert.Equal("no-document", Str(cursorRes, "reason"));
        Assert.Contains(host.Messages, m => m.Severity == 2 && m.Message == "No active Python test file.");

        var goRes = await host.ExecuteCommandAsync("awacode.python.goToTest",
            new JsonObject { ["test"] = new JsonObject { ["filePath"] = Path.Join(temp.Path, "test_sample.py"), ["line"] = 4 } });
        Assert.True(Bool(goRes, "ok"));
        Assert.True(Bool(goRes, "opened"));
        Assert.False(Bool(goRes, "shown"));

        lock (host.InputBoxResponses) host.InputBoxResponses.Enqueue(null);
        var venvCancelled = await host.ExecuteCommandAsync("awacode.python.createVirtualEnv");
        Assert.True(Bool(venvCancelled, "cancelled"));

        await host.ShutdownAsync();
        Assert.Equal(0, host.ExitCode);
    }

    [Fact]
    public async Task EnvironmentsViewStatusBarAndInterpreterSelectionOverProtocol()
    {
        using var temp = EnvironmentDetectionTests.CreateAcmeWorkspace();
        using var data = new TempDir("awa-py-data-");
        await using var host = await NativeHostHarness.StartAsync(temp.Path, data.Path);
        await host.ActivateAsync();

        var snap = await host.ExecuteCommandAsync("awacode.python.refreshEnvironments");
        var active = snap.GetProperty("activeInterpreter");
        Assert.Equal("venv", Str(active, "kind"));
        Assert.Equal("3.12.7", Str(active, "version"));
        Assert.Equal("acme-api", Str(active, "envName"));
        Assert.Equal("Python 3.12.7 (acme-api)", Str(active, "displayLabel"));
        Assert.Equal("acme-api", Str(snap.GetProperty("pyproject"), "projectName"));
        Assert.Equal("strict", Str(snap.GetProperty("pyproject"), "pyrightTypeCheckingMode"));
        Assert.Equal(2, snap.GetProperty("pyproject").GetProperty("optionalDependencies").GetProperty("dev").GetArrayLength());
        Assert.Equal(6, snap.GetProperty("dependencies").GetArrayLength());

        await host.WaitForEventAsync("ui/statusBarSet", e => Str(e, "id") == "python.interpreter" && Str(e, "text") == "Python 3.12.7 (acme-api)");

        var groups = await host.GetTreeChildrenAsync("awacode.python.environments");
        Assert.Equal(2, groups.Count);
        var interpItems = await host.GetTreeChildrenAsync("awacode.python.environments", Str(groups[0], "handle"));
        Assert.StartsWith("★ Python 3.12.7", Str(interpItems[0], "label"));
        Assert.Equal("check", Str(interpItems[0], "iconId"));
        Assert.Equal("awacode.python.selectInterpreter", Str(interpItems[0], "commandId"));
        var depItems = await host.GetTreeChildrenAsync("awacode.python.environments", Str(groups[1], "handle"));
        Assert.Equal(6, depItems.Count);

        // Persist the system interpreter (tree item command argument shape: a path string).
        var system = snap.GetProperty("interpreters").EnumerateArray().FirstOrDefault(i => Str(i, "kind") == "system");
        Assert.Equal(JsonValueKind.Object, system.ValueKind);
        string systemPath = Str(system, "path");
        var selRes = await host.ExecuteCommandAsync("awacode.python.selectInterpreter", systemPath);
        Assert.True(Bool(selRes, "ok"));
        Assert.Equal(systemPath, Str(selRes.GetProperty("activeInterpreter"), "path"));
        Assert.Contains(host.Messages, m => m.Message.StartsWith("Active Python interpreter: Python ", StringComparison.Ordinal));

        // The node-shaped argument of the view/item/context menu works too.
        var venvPath = Str(active, "path");
        var nodeSel = await host.ExecuteCommandAsync("awacode.python.selectInterpreter",
            new JsonObject { ["kind"] = "interpreter", ["interpreter"] = new JsonObject { ["path"] = venvPath } });
        Assert.Equal(venvPath, Str(nodeSel, "interpreterPath"));
        await host.ExecuteCommandAsync("awacode.python.selectInterpreter", systemPath);

        await host.ShutdownAsync();
        string stateFile = Path.Join(data.Path, "awacode.python", "state.json");
        Assert.True(File.Exists(stateFile));
        var state = JsonNode.Parse(File.ReadAllText(stateFile))!;
        var workspaceScope = state.AsObject().Single(p => p.Key.StartsWith("workspace:", StringComparison.Ordinal)).Value!;
        Assert.Equal(systemPath, workspaceScope["awacode.python.activeInterpreterPath"]!.GetValue<string>());

        // A new session restores the persisted interpreter.
        await using var second = await NativeHostHarness.StartAsync(temp.Path, data.Path);
        await second.ActivateAsync();
        var restored = await second.ExecuteCommandAsync("awacode.python.refreshEnvironments");
        Assert.Equal(systemPath, Str(restored.GetProperty("activeInterpreter"), "path"));
        await second.ShutdownAsync();
    }
}
