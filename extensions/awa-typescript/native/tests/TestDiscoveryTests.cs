using System.Text.Json.Nodes;

namespace AwaTypeScript.Tests;

/// <summary>Vitest/Jest/Node test discovery with exact line numbers (former Node test 3 plus parity cases).</summary>
public sealed class TestDiscoveryTests
{
    private static readonly string CalculatorSource = string.Join('\n',
        "import { describe, it, test } from 'vitest';",
        "",
        "describe('Calculator', () => {",
        "  describe('addition', () => {",
        "    it('adds positive numbers', () => {",
        "      expect(1 + 2).toBe(3);",
        "    });",
        "    it.skip('handles BigInt', () => {});",
        "  });",
        "  test.concurrent('multiplies asynchronously', async () => {",
        "    expect(2 * 3).toBe(6);",
        "  });",
        "});");

    [Fact]
    public void NestedSuitesModifiersAndExactLines()
    {
        var discovered = TsTestDiscovery.DiscoverTestsInTsSource(CalculatorSource, "/repo/src/calc.test.ts", "/repo", "vitest");
        Assert.Equal(2, discovered.Suites.Count);
        Assert.Equal(3, discovered.Tests.Count);
        Assert.Equal(5, discovered.Tests[0].Line);
        Assert.Equal("Calculator > addition > adds positive numbers", discovered.Tests[0].FullName);
        Assert.Equal(8, discovered.Tests[1].Line);
        Assert.Equal("skip", discovered.Tests[1].Modifier);
        Assert.Equal(10, discovered.Tests[2].Line);
        Assert.Equal("Calculator > multiplies asynchronously", discovered.Tests[2].FullName);
        Assert.Equal("concurrent", discovered.Tests[2].Modifier);
        Assert.Equal("src/calc.test.ts::5::Calculator > addition > adds positive numbers", discovered.Tests[0].Id);

        var atCursor = TsTestDiscovery.FindTestAtLine(discovered, 6);
        Assert.Equal("adds positive numbers", atCursor!.Name);

        var vitestCmd = TsTestDiscovery.BuildTestRunCommand("vitest", new TestRunOptions { FilePath = "/repo/src/calc.test.ts", TestName = "adds positive numbers" });
        Assert.Contains("-t", vitestCmd.Args);
        Assert.Contains("adds positive numbers", vitestCmd.Args);
    }

    [Fact]
    public void DiscoveryMatchesNodeForEveryFixture()
    {
        int i = 0;
        foreach (var c in Parity.Array("discovery"))
        {
            var actual = TsTestDiscovery.DiscoverTestsInTsSource(Parity.Str(c!["source"]), $"/repo/src/case{i}.test.ts", "/repo", "vitest");
            Parity.AssertJson(c["result"], actual.ToJson(), Parity.Str(c["source"]));
            i++;
        }
        var noRoot = TsTestDiscovery.DiscoverTestsInTsSource(CalculatorSource, "/repo/src/x.spec.ts", null, "jest");
        Parity.AssertJson(Parity.Fixture["discoveryNoRoot"], noRoot.ToJson());

        var calc = TsTestDiscovery.DiscoverTestsInTsSource(CalculatorSource, "/repo/src/case0.test.ts", "/repo", "vitest");
        foreach (var c in Parity.Array("findAtLine"))
            Assert.Equal(c!["name"]?.GetValue<string>(), TsTestDiscovery.FindTestAtLine(calc, c["line"]!.GetValue<int>())?.Name);
        var empty = TsTestDiscovery.DiscoverTestsInTsSource("no tests here\n", "/repo/src/case3.test.ts", "/repo");
        Assert.Null(TsTestDiscovery.FindTestAtLine(empty, 3));
        Assert.Null(Parity.Fixture["findAtLineEmpty"]);
    }

    [Fact]
    public void RunCommandsMatchNode()
    {
        foreach (var c in Parity.Array("runCommands"))
        {
            var o = c!["options"]!;
            var options = new TestRunOptions
            {
                FilePath = o["filePath"]?.GetValue<string>(),
                TestName = o["testName"]?.GetValue<string>(),
                WorkspaceRoot = o["workspaceRoot"]?.GetValue<string>(),
                NodeExecutable = "/usr/bin/node-under-test",
            };
            string runner = Parity.Str(c["runner"]);
            var (exe, args) = TsTestDiscovery.BuildTestRunCommand(runner, options);
            Assert.Equal(c["result"]!["args"]!.AsArray().Select(static n => n!.GetValue<string>()), args);
            Assert.Equal(runner == "node" ? "/usr/bin/node-under-test" : Parity.Str(c["result"]!["executable"]), exe);
        }

        // The node runner uses the node found on PATH (the TS used process.execPath).
        var (nodeExe, _) = TsTestDiscovery.BuildTestRunCommand("node");
        Assert.True(Path.IsPathFullyQualified(nodeExe), nodeExe);
    }

    [Fact]
    public void LocalRunnerBinariesAndRunnerDetection()
    {
        using var dir = new TempDir("awa-ts-runner-");
        dir.Write("node_modules/.bin/vitest", "#!/bin/sh\n");
        dir.Write("node_modules/.bin/jest", "#!/bin/sh\n");
        var (vitest, vitestArgs) = TsTestDiscovery.BuildTestRunCommand("vitest", new TestRunOptions { WorkspaceRoot = dir.Path, FilePath = "a.test.ts" });
        Assert.Equal(Path.Join(dir.Path, "node_modules", ".bin", "vitest"), vitest);
        Assert.Equal(["run", "a.test.ts"], vitestArgs);
        var (jest, jestArgs) = TsTestDiscovery.BuildTestRunCommand("jest", new TestRunOptions { WorkspaceRoot = dir.Path });
        Assert.Equal(Path.Join(dir.Path, "node_modules", ".bin", "jest"), jest);
        Assert.Empty(jestArgs);

        var model = new TsWorkspaceModel();
        Assert.Equal("node", TsTestDiscovery.DetectTestRunner(model.Scan([dir.Path])));
        Assert.Equal("node", TsTestDiscovery.DetectTestRunner(null));
        Assert.Equal("jest", TsTestDiscovery.DetectTestRunner(null, "jest"));

        dir.Write("package.json", """{ "scripts": { "test": "jest --ci" } }""");
        Assert.Equal("jest", TsTestDiscovery.DetectTestRunner(model.Scan([dir.Path])));
        dir.Write("package.json", """{ "devDependencies": { "vitest": "^3" } }""");
        Assert.Equal("vitest", TsTestDiscovery.DetectTestRunner(model.Scan([dir.Path])));
        dir.Write("package.json", """{ "name": "plain" }""");
        dir.Write("jest.config.cjs", "module.exports = {};");
        Assert.Equal("jest", TsTestDiscovery.DetectTestRunner(model.Scan([dir.Path])));
        dir.Write("vitest.config.mts", "export default {};");
        Assert.Equal("vitest", TsTestDiscovery.DetectTestRunner(model.Scan([dir.Path])));
    }

    [Fact]
    public void WorkspaceDiscoveryWalksTestFilesOnly()
    {
        using var dir = new TempDir("awa-ts-disc-");
        dir.Write("src/math.test.ts", "describe('math', () => {\n  it('adds', () => {});\n  it('subs', () => {});\n});\n");
        dir.Write("src/ui/button.spec.TSX", "test('renders', () => {});\n");
        dir.Write("src/util.mjs", "test('not a test file', () => {});\n");
        dir.Write("src/empty.test.js", "// nothing\n");
        dir.Write("node_modules/pkg/x.test.js", "test('skipped', () => {});\n");
        dir.Write(".cache/y.test.js", "test('skipped', () => {});\n");
        dir.Write("a/b/c/d/e/f/deep.test.ts", "test('too deep', () => {});\n");
        dir.Write("a/b/c/d/e/ok.test.cts", "test('depth 5', () => {});\n");

        var result = TsTestDiscovery.DiscoverTestsInTsWorkspace([dir.Path, Path.Join(dir.Path, "missing")], "jest");
        Assert.Equal("jest", result.Runner);
        Assert.Equal(["a/b/c/d/e/ok.test.cts", "src/math.test.ts", "src/ui/button.spec.TSX"], result.Files.Select(static f => f.RelativePath));
        Assert.Equal(4, result.TotalTests);
        Assert.Equal("math > subs", result.Files[1].Tests[1].FullName);
        Assert.Equal(3, result.Files[1].Tests[1].Line);
        var json = result.ToJson();
        Assert.Equal(4, json["totalTests"]!.GetValue<int>());
        Assert.Equal("jest", json["files"]![0]!["runner"]!.GetValue<string>());
    }
}
