using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaPython;

namespace AwaPython.Tests;

// Port of test 3 of the Node suite: pytest & unittest discovery, the Test Explorer tree view, output parsers and the
// awa-debugpy DebugConfigurationProvider.
public sealed class TestDiscoveryTests
{
    private static readonly string MathTests = Lines.Join(
        "import unittest",
        "import pytest",
        "",
        "def test_addition():",
        "    assert 1 + 1 == 2",
        "",
        "@pytest.mark.parametrize(\"x,expected\", [(1, 2), (2, 4)])",
        "async def test_double_async(x, expected):",
        "    assert x * 2 == expected",
        "",
        "class TestCalculator:",
        "    def test_multiply(self):",
        "        assert 3 * 4 == 12",
        "",
        "class MathUnitTests(unittest.TestCase):",
        "    def test_subtract(self):",
        "        self.assertEqual(5 - 2, 3)",
        "");

    [Fact]
    public void DiscoveryManagerAndTestExplorerTree()
    {
        using var temp = new TempDir("awa-py-tests-");
        temp.Write("tests/test_math.py", MathTests);
        temp.Write("tests/conftest.py", "def test_not_collected():\n    pass\n");
        temp.Write("node_modules/test_skip.py", "def test_skipped_dir():\n    pass\n");
        temp.Write("src/helpers.py", "def test_not_a_test_file():\n    pass\n");
        var runtime = new FakeRuntime();
        runtime.Roots.Add(temp.Path);
        var manager = new PythonTestManager(runtime, new PythonWorkspaceModel());
        using var explorer = new PythonTestExplorerProvider(manager);
        int treeChanges = 0;
        explorer.DidChangeTreeData += () => treeChanges++;

        var discovery = manager.DiscoverWorkspaceTests(CancellationToken.None);
        Assert.Same(discovery, manager.GetDiscovery());
        Assert.Equal(1, treeChanges);
        var f = Assert.Single(discovery.Files);
        Assert.Equal(4, discovery.TotalTests);
        Assert.Equal("tests/test_math.py", f.RelativePath);

        Assert.Equal(2, f.TopLevelTests.Count);
        Assert.Equal("test_addition", f.TopLevelTests[0].Name);
        Assert.Equal(4, f.TopLevelTests[0].Line);
        Assert.Equal("tests/test_math.py::test_addition", f.TopLevelTests[0].NodeId);
        Assert.Equal("test_double_async", f.TopLevelTests[1].Name);
        Assert.Equal(8, f.TopLevelTests[1].Line);
        Assert.True(f.TopLevelTests[1].IsAsync);
        Assert.True(f.TopLevelTests[1].IsParametrized);
        Assert.Equal(["x,expected"], f.TopLevelTests[1].ParametrizeArgs);

        Assert.Equal(2, f.Classes.Count);
        Assert.Equal("TestCalculator", f.Classes[0].Name);
        Assert.Equal("pytest", f.Classes[0].Framework);
        Assert.Equal(12, f.Classes[0].Tests[0].Line);
        Assert.Equal("tests/test_math.py::TestCalculator::test_multiply", f.Classes[0].Tests[0].NodeId);
        Assert.Equal("MathUnitTests", f.Classes[1].Name);
        Assert.Equal("unittest", f.Classes[1].Framework);
        Assert.Equal(16, f.Classes[1].Tests[0].Line);
        Assert.Equal("unittest", f.Classes[1].Tests[0].Framework);

        // Test Explorer TreeView nodes & outcome updates
        manager.SetOutcome(f.TopLevelTests[0].NodeId, PythonTestOutcome.Passed);
        manager.SetOutcome(f.TopLevelTests[1].NodeId, PythonTestOutcome.Failed);
        Assert.Equal([f.TopLevelTests[1].NodeId], manager.GetFailedNodeIds());
        Assert.Equal(3, treeChanges);

        var fileNodes = explorer.GetChildren(null);
        var fileNode = Assert.IsType<PyTestFileNode>(Assert.Single(fileNodes));
        var fileItem = explorer.GetTreeItem(fileNode);
        Assert.Equal("tests/test_math.py", fileItem.Label);
        Assert.Equal("4 tests", fileItem.Description);
        Assert.Equal(TreeItemCollapsibleState.Expanded, fileItem.CollapsibleState);

        var fileChildren = explorer.GetChildren(fileNode);
        Assert.Equal(4, fileChildren.Count); // 2 classes + 2 top-level tests
        var classItem = explorer.GetTreeItem(fileChildren[0]);
        Assert.Equal("pytest · 1 tests", classItem.Description);
        Assert.Equal("awacode.python.goToTest", classItem.Command!.Id);
        Assert.Equal(11, classItem.Command.Arguments![0]!["line"]!.GetValue<int>());

        var passedItem = explorer.GetTreeItem(fileChildren[2]);
        Assert.Equal("pass", passedItem.IconId);
        Assert.Equal("L4", passedItem.Description);
        Assert.Contains("Status: passed", passedItem.Tooltip);
        var failedItem = explorer.GetTreeItem(fileChildren[3]);
        Assert.Equal("error", failedItem.IconId);
        Assert.Matches("parametrize", failedItem.Description);
        Assert.Equal("async · parametrize(x,expected) · L8", failedItem.Description);
        Assert.Equal("awaPythonTestFunction", failedItem.ContextValue);
        Assert.Equal(f.TopLevelTests[1].FilePath, failedItem.Command!.Arguments![0]!["filePath"]!.GetValue<string>());

        var unittestChildren = explorer.GetChildren(fileChildren[1]);
        Assert.Equal("beaker", explorer.GetTreeItem(Assert.Single(unittestChildren)).IconId);
        manager.SetOutcome(f.Classes[1].Tests[0].NodeId, PythonTestOutcome.Skipped);
        Assert.Equal("debug-step-over", explorer.GetTreeItem(explorer.GetChildren(fileChildren[1])[0]).IconId);
    }

    [Fact]
    public void EmptyWorkspaceShowsPlaceholder()
    {
        var manager = new PythonTestManager(new FakeRuntime(), new PythonWorkspaceModel());
        using var explorer = new PythonTestExplorerProvider(manager);
        var node = Assert.IsType<PyTestEmptyNode>(Assert.Single(explorer.GetChildren(null)));
        Assert.Equal("未发现 Python 测试 (No pytest/unittest tests found)", node.Message);
        Assert.Equal("awaPythonTestEmpty", explorer.GetTreeItem(node).ContextValue);
    }

    [Fact]
    public void SourceDiscoveryEdgeCases()
    {
        var parsed = PythonTestDiscovery.DiscoverPythonTestsInSource(Lines.Join(
            "@pytest.mark.parametrize(",
            "    'value', [1, 2])",
            "@pytest.mark.slow",
            "@pytest.mark.parametrize(('a', 'b'), [(1, 2)])",
            "def test_multi(value, a, b):",
            "    pass",
            "",
            "@pytest.mark.parametrize(\"stale\", [1])",
            "x = 1",
            "def test_plain():",
            "    pass",
            "class Helper:",
            "    def test_not_in_test_class(self):",
            "        pass",
            "class TestNested(Base):",
            "    async def test_inner(self):",
            "        pass",
            "def test_after_class():",
            "    pass"), "/w/pkg/test_edges.py", "/w");
        Assert.Equal("pkg/test_edges.py", parsed.RelativePath);
        Assert.Equal(["value", "a"], parsed.AllTests[0].ParametrizeArgs);
        Assert.False(parsed.AllTests[1].IsParametrized);
        // A def inside a non-test class is still collected as a top-level pytest function (TS behaviour).
        Assert.Equal("pkg/test_edges.py::test_not_in_test_class", parsed.AllTests[2].NodeId);
        Assert.Equal("pkg/test_edges.py::TestNested::test_inner", parsed.AllTests[3].NodeId);
        Assert.True(parsed.AllTests[3].IsAsync);
        Assert.Null(parsed.AllTests[4].ClassName);

        Assert.Equal("test_plain", PythonTestDiscovery.FindPythonTestAtLine(parsed, 11)!.Name);
        Assert.Equal("test_multi", PythonTestDiscovery.FindPythonTestAtLine(parsed, 1)!.Name);
        Assert.Equal("test_after_class", PythonTestDiscovery.FindPythonTestAtLine(parsed, 999)!.Name);

        Assert.True(PythonTestDiscovery.IsPythonTestFileName("test_a.py", "test_a.py"));
        Assert.True(PythonTestDiscovery.IsPythonTestFileName("a_test.py", "x/a_test.py"));
        Assert.True(PythonTestDiscovery.IsPythonTestFileName("helpers.py", "tests/helpers.py"));
        Assert.False(PythonTestDiscovery.IsPythonTestFileName("conftest.py", "tests/conftest.py"));
        Assert.False(PythonTestDiscovery.IsPythonTestFileName("test_a.PY", "test_a.PY"));
    }

    [Fact]
    public void PytestAndUnittestOutputParsers()
    {
        var pytestParsed = PythonTestDiscovery.ParsePytestOutput(
            "tests/test_math.py::test_addition PASSED\ntests/test_math.py::test_double_async[1-2] FAILED\n=== 1 passed, 1 failed in 0.12s ===");
        Assert.Equal(1, pytestParsed.Passed);
        Assert.Equal(1, pytestParsed.Failed);
        Assert.Equal(PythonTestOutcome.Failed, pytestParsed.OutcomeOf("tests/test_math.py::test_double_async"));
        Assert.Equal(PythonTestOutcome.Passed, pytestParsed.OutcomeOf("tests/test_math.py::test_addition"));

        var noSummary = PythonTestDiscovery.ParsePytestOutput("a.py::t1 PASSED\r\na.py::t2 SKIPPED\na.py::t3 XFAIL\na.py::t4 ERROR\n");
        Assert.Equal((1, 1, 2), (noSummary.Passed, noSummary.Failed, noSummary.Skipped));

        var unittestParsed = PythonTestDiscovery.ParseUnittestOutput("Ran 3 tests in 0.002s\n\nFAILED (failures=1, skipped=1)");
        Assert.Equal(1, unittestParsed.Passed);
        Assert.Equal(1, unittestParsed.Failed);
        Assert.Equal(1, unittestParsed.Skipped);
        Assert.Equal(new UnittestOutputSummary(0, 2, 0), PythonTestDiscovery.ParseUnittestOutput("Ran 2 tests in 0.1s\nFAILED (errors=1, failures=1)"));
    }

    [Fact]
    public async Task UnittestRunMarksDiscoveredTestsAndReportsCommand()
    {
        using var temp = new TempDir("awa-py-run-");
        temp.Write("test_sample.py", Lines.Join(
            "import unittest",
            "",
            "class TestSample(unittest.TestCase):",
            "    def test_truth(self):",
            "        self.assertEqual(2 + 2, 4)",
            "",
            "    def test_broken(self):",
            "        self.assertEqual(1, 2)",
            ""));
        var runtime = new FakeRuntime { Settings = new PythonExtensionSettings { PytestEnabled = false, UnittestEnabled = true } };
        runtime.Roots.Add(temp.Path);
        var manager = new PythonTestManager(runtime, new PythonWorkspaceModel { DetectionOptions = new InterpreterDetectionOptions() });
        manager.DiscoverWorkspaceTests(CancellationToken.None);

        var summary = await manager.RunTestsAsync(cancellation: CancellationToken.None);
        Assert.False(summary.Ok);
        Assert.Equal("unittest", summary.Framework);
        Assert.Equal(1, summary.ExitCode);
        Assert.Equal(1, summary.Passed);
        Assert.Equal(1, summary.Failed);
        Assert.EndsWith(" -m unittest discover -v", summary.Command);
        Assert.Contains("FAILED (failures=1)", summary.Stderr);
        Assert.Equal(PythonTestOutcome.Unrun, manager.GetOutcome("test_sample.py::TestSample::test_truth"));

        var missing = new FakeRuntime { Settings = new PythonExtensionSettings { DefaultInterpreterPath = "./not/here/python" } };
        var failed = await new PythonTestManager(missing, new PythonWorkspaceModel { DetectionOptions = new InterpreterDetectionOptions { ProbeSystem = false, HomeDirectory = temp.Path, GetEnvironmentVariable = static _ => null } })
            .RunTestsAsync(framework: "pytest", cancellation: CancellationToken.None);
        Assert.False(failed.Ok);
        Assert.Equal(1, failed.ExitCode);
        Assert.Equal("./not/here/python -m pytest -v", failed.Command);
        Assert.Contains("was not found", failed.Stderr);
    }

    [Fact]
    public async Task DebugConfigurationProviderProvidesAndResolves()
    {
        using var temp = new TempDir("awa-py-debug-");
        temp.Write(".venv/pyvenv.cfg", "version = 3.12.1\n");
        var runtime = new FakeRuntime { ActiveEditorFileName = Path.Join(temp.Path, "main.py") };
        runtime.Roots.Add(temp.Path);
        var model = new PythonWorkspaceModel();
        var debug = new PythonDebugManager(runtime, model);

        var initialCfgs = await debug.ProvideDebugConfigurationsAsync(null, CancellationToken.None);
        Assert.Equal(3, initialCfgs.Count);
        Assert.All(initialCfgs, c => Assert.Equal("awa-debugpy", c["type"]!.GetValue<string>()));
        string venvPython = Path.Join(temp.Path, ".venv", "bin", "python");
        Assert.Equal(venvPython, initialCfgs[0]["python"]!.GetValue<string>());
        Assert.Equal("${file}", initialCfgs[0]["program"]!.GetValue<string>());
        Assert.Equal("pytest", initialCfgs[1]["module"]!.GetValue<string>());
        Assert.Equal("[\"-q\"]", initialCfgs[1]["args"]!.ToJsonString());
        Assert.Equal("attach", initialCfgs[2]["request"]!.GetValue<string>());

        var resolvedAttach = await debug.ResolveDebugConfigurationAsync(null,
            new JsonObject { ["type"] = "awa-debugpy", ["name"] = "Attach", ["request"] = "attach" }, CancellationToken.None);
        Assert.Equal("{\"host\":\"127.0.0.1\",\"port\":5678}", resolvedAttach!["connect"]!.ToJsonString());
        Assert.True(resolvedAttach["justMyCode"]!.GetValue<bool>());

        var processAttach = await debug.ResolveDebugConfigurationAsync(null,
            new JsonObject { ["request"] = "attach", ["processId"] = "123", ["justMyCode"] = false, ["name"] = "  " }, CancellationToken.None);
        Assert.Null(processAttach!["connect"]);
        Assert.False(processAttach["justMyCode"]!.GetValue<bool>());
        Assert.Equal("Python: Attach (debugpy)", processAttach["name"]!.GetValue<string>());

        var launch = await debug.ResolveDebugConfigurationAsync(null,
            new JsonObject { ["custom"] = 1, ["program"] = "${file}", ["python"] = "" }, CancellationToken.None);
        Assert.Equal("{\"custom\":1,\"program\":\"" + JsonEscape(runtime.ActiveEditorFileName!) + "\",\"python\":\"" + JsonEscape(venvPython) +
            "\",\"type\":\"awa-debugpy\",\"name\":\"Python: Launch (debugpy)\",\"request\":\"launch\",\"justMyCode\":true,\"cwd\":\"" +
            JsonEscape(temp.Path) + "\",\"console\":\"integratedTerminal\"}", launch!.ToJsonString());

        var module = await debug.ResolveDebugConfigurationAsync(null, new JsonObject { ["module"] = "uvicorn", ["cwd"] = "/srv" }, CancellationToken.None);
        Assert.Null(module!["program"]);
        Assert.Equal("/srv", module["cwd"]!.GetValue<string>());

        var file = await debug.BuildFileLaunchConfigurationAsync(Path.Join(temp.Path, "app.py"), ["--port", "1"], CancellationToken.None);
        Assert.Equal("Python: Debug app.py (debugpy)", file["name"]!.GetValue<string>());
        Assert.Equal(Path.Join(temp.Path, ".venv"), file["env"]!["VIRTUAL_ENV"]!.GetValue<string>());
        Assert.Equal("[\"--port\",\"1\"]", file["args"]!.ToJsonString());
        Assert.Equal(temp.Path, file["cwd"]!.GetValue<string>());

        var pytestNode = await debug.BuildPytestDebugConfigurationAsync("tests/test_a.py::test_x", CancellationToken.None);
        Assert.Equal("Python: Debug Pytest (tests/test_a.py::test_x)", pytestNode["name"]!.GetValue<string>());
        Assert.Equal("[\"-s\",\"tests/test_a.py::test_x\"]", pytestNode["args"]!.ToJsonString());
    }

    private static string JsonEscape(string value) => System.Text.Json.JsonEncodedText.Encode(value).ToString();
}
