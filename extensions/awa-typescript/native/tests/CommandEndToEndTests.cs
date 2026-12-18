using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaTypeScript.Tests;

/// <summary>
/// Activation on a minimal host (no output channel / status bar / tree views) and a full host, then every command
/// end-to-end with real npm / node (former Node test 5).
/// </summary>
public sealed class CommandEndToEndTests
{
    private static TempDir CreateSampleApp()
    {
        var dir = new TempDir("awa-ts-e2e-");
        dir.Write("package.json", """
            {
              "name": "sample-ts-app",
              "version": "0.1.0",
              "scripts": { "hello": "node -e \"console.log('hello-from-script')\"" },
              "dependencies": { "lodash": "^4.17.21" },
              "devDependencies": { "typescript": "^5.8.0" }
            }
            """);
        return dir;
    }

    [Fact]
    public async Task MinimalHostActivatesAndRunsEveryCommand()
    {
        using var dir = CreateSampleApp();
        using var host = new FakeHost(dir.Path, full: false);
        var api = TypeScriptExtension.Activate(host);

        Assert.False(host.Capabilities.TreeViews);
        Assert.False(host.Capabilities.StatusBar);
        Assert.False(host.Capabilities.OutputChannel);
        Assert.False(api.NpmScriptsViewRegistered);
        Assert.Equal(0, api.StatusBar.GetSnapshot().AttachedCount);
        Assert.Equal(TypeScriptExtension.RegisteredCommands.Count, host.Commands.Count);
        Assert.Equal(TypeScriptExtension.RegisteredCommands.Order(StringComparer.Ordinal), host.Commands.Keys.Order(StringComparer.Ordinal));

        var doc = host.AddDocument(
            Path.Join(dir.Path, "index.ts"),
            "import { b } from './x';\nimport { a } from 'node:path';\n\nexport function greet(name: string): string {\n  return name;\n}\n");
        host.SetActive(doc, 3);

        var orgRes = await host.ExecuteObjectAsync("awacode.typescript.organizeImports");
        Assert.True(orgRes["ok"]!.GetValue<bool>());
        Assert.True(orgRes["changed"]!.GetValue<bool>());
        Assert.Equal("import { a } from 'node:path';\n\nimport { b } from './x';\n\nexport function greet(name: string): string {\n  return name;\n}\n", doc.Text);
        var again = await host.ExecuteObjectAsync("awacode.typescript.organizeImports");
        Assert.False(again["changed"]!.GetValue<bool>());

        var arrowRes = await host.ExecuteObjectAsync("awacode.typescript.convertToArrowFunction", null, 5);
        Assert.True(arrowRes["ok"]!.GetValue<bool>());
        Assert.Equal("greet", arrowRes["functionName"]!.GetValue<string>());
        Assert.Contains("export const greet = (name: string): string => {", doc.Text, StringComparison.Ordinal);

        var asyncRes = await host.ExecuteObjectAsync("awacode.typescript.toggleAsyncAwait", null, 5);
        Assert.True(asyncRes["ok"]!.GetValue<bool>());
        Assert.True(asyncRes["isAsync"]!.GetValue<bool>());
        Assert.Contains("export const greet = async (name: string): Promise<string> => {", doc.Text, StringComparison.Ordinal);

        var scaffoldRes = await host.ExecuteObjectAsync("awacode.typescript.scaffoldTsConfig", "strict-ts5", dir.Path);
        Assert.True(scaffoldRes["ok"]!.GetValue<bool>());
        Assert.Equal("strict-ts5", scaffoldRes["preset"]!.GetValue<string>());
        string tsconfig = Path.Join(dir.Path, "tsconfig.json");
        Assert.True(File.Exists(tsconfig));
        Assert.Equal(TsRefactorEngine.BuildTsConfigTemplate("strict-ts5"), File.ReadAllText(tsconfig));

        var pmRes = await host.ExecuteObjectAsync("awacode.typescript.selectPackageManager", "pnpm");
        Assert.True(pmRes["ok"]!.GetValue<bool>());
        Assert.Equal("pnpm", pmRes["active"]!.GetValue<string>());
        Assert.True(pmRes["persisted"]!["persistedViaState"]!.GetValue<bool>());
        Assert.False(pmRes["persisted"]!["persistedViaConfig"]!.GetValue<bool>());

        var depRes = await host.ExecuteObjectAsync("awacode.typescript.inspectDependencies");
        Assert.True(depRes["ok"]!.GetValue<bool>());
        Assert.Equal(2, depRes["counts"]!["total"]!.GetValue<int>());
        Assert.Equal("sample-ts-app", depRes["packageName"]!.GetValue<string>());
        Assert.Equal("lodash", depRes["dependencies"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("devDependencies", depRes["dependencies"]![1]!["section"]!.GetValue<string>());

        var openTsRes = await host.ExecuteObjectAsync("awacode.typescript.openTsConfig");
        Assert.True(openTsRes["ok"]!.GetValue<bool>());
        Assert.Equal(tsconfig, openTsRes["filePath"]!.GetValue<string>());

        // Switch back to npm and run a real script.
        await host.ExecuteAsync("awacode.typescript.selectPackageManager", "npm");
        var runRes = await host.ExecuteObjectAsync("awacode.typescript.runNpmScript", "hello");
        Assert.True(runRes["ok"]!.GetValue<bool>(), runRes.ToJsonString());
        Assert.Contains("hello-from-script", runRes["stdout"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("npm run hello", runRes["command"]!.GetValue<string>());
        Assert.Equal(0, runRes["exitCode"]!.GetValue<int>());
        Assert.Equal(dir.Path, runRes["cwd"]!.GetValue<string>());

        var doctorRes = await host.ExecuteObjectAsync("awacode.typescript.doctor");
        Assert.True(doctorRes["tooling"]!["node"]!["available"]!.GetValue<bool>());
        Assert.Equal(1, doctorRes["workspace"]!["packageCount"]!.GetValue<int>());
        Assert.Equal(1, doctorRes["workspace"]!["tsconfigCount"]!.GetValue<int>());

        var outRes = await host.ExecuteObjectAsync("awacode.typescript.showOutput");
        Assert.True(outRes["ok"]!.GetValue<bool>());
        Assert.False(outRes["shown"]!.GetValue<bool>());
        Assert.Equal(host.Logs.Count, outRes["logCount"]!.GetValue<int>());

        // Notifications are unsupported on the minimal host; the log keeps them.
        Assert.Empty(host.Notifications);
        Assert.Contains(host.Logs, static l => l.Contains("[INFO] Script 'hello' completed (npm).", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FullHostLightsUpTreeViewStatusBarAndOutputChannel()
    {
        using var dir = CreateSampleApp();
        using var host = new FakeHost(dir.Path, full: true);
        var api = TypeScriptExtension.Activate(host);

        Assert.True(host.Capabilities.TreeViews);
        Assert.True(host.Capabilities.StatusBar);
        Assert.True(host.Capabilities.OutputChannel);
        Assert.True(api.NpmScriptsViewRegistered);
        Assert.Equal(2, host.StatusItems.Count);
        Assert.Equal([98d, 97d], host.StatusItems.Select(static i => i.Priority));
        Assert.True(host.TreeViews.ContainsKey("awacode.typescript.npmScripts"));
        Assert.Equal("TS 5.8.0 (npm)", host.StatusItems[0].Text);

        var outRes = await host.ExecuteObjectAsync("awacode.typescript.showOutput");
        Assert.True(outRes["ok"]!.GetValue<bool>());
        Assert.True(outRes["shown"]!.GetValue<bool>());

        // Run the script through its tree item command (the node is passed back as the argument).
        var pkgNode = api.NpmScriptsProvider.GetChildren()[0];
        var scriptNode = api.NpmScriptsProvider.GetChildren(pkgNode)[0];
        var item = api.NpmScriptsProvider.GetTreeItem(scriptNode);
        var runRes = await host.ExecuteObjectAsync(item.Command!.Id, [.. item.Command.Arguments!]);
        Assert.True(runRes["ok"]!.GetValue<bool>(), runRes.ToJsonString());
        Assert.Contains("hello-from-script", runRes["stdout"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(host.Notifications, static n => n.Level == NotifyLevel.Info && n.Message == "Script 'hello' completed (npm).");

        // Doctor updates both status bar items.
        var doctor = await host.ExecuteObjectAsync("awacode.typescript.doctor");
        Assert.StartsWith("TS Doctor", host.StatusItems[1].Text, StringComparison.Ordinal);
        Assert.Equal(doctor["health"]!.GetValue<string>(), api.StatusBar.GetSnapshot().DoctorHealth);

        // Configuration changes re-scan the workspace.
        host.Config["awacode.typescript.packageManager"] = "bun";
        host.FireConfigurationChanged();
        Assert.Equal("TS 5.8.0 (bun)", host.StatusItems[0].Text);
    }

    [Fact]
    public async Task QuickPicksCancellationAndFallbacks()
    {
        using var dir = CreateSampleApp();
        using var host = new FakeHost(dir.Path, full: true);
        TypeScriptExtension.Activate(host);

        // No active document.
        Assert.False((await host.ExecuteObjectAsync("awacode.typescript.organizeImports"))["ok"]!.GetValue<bool>());
        Assert.Equal("no-document", (await host.ExecuteObjectAsync("awacode.typescript.runTestAtCursor"))["reason"]!.GetValue<string>());
        Assert.Contains(host.Notifications, static n => n.Message == "No active TypeScript/JavaScript document to organize imports.");

        // No tsconfig yet.
        var open = await host.ExecuteObjectAsync("awacode.typescript.openTsConfig");
        Assert.False(open["ok"]!.GetValue<bool>());
        Assert.False(open["opened"]!.GetValue<bool>());

        // Quick pick cancelled for scaffold / package manager / npm script.
        host.QuickPickResponses.Enqueue(static _ => -1);
        Parity.AssertJson(new JsonObject { ["ok"] = false, ["cancelled"] = true }, await host.ExecuteAsync("awacode.typescript.scaffoldTsConfig"));
        host.QuickPickResponses.Enqueue(static _ => -1);
        Parity.AssertJson(new JsonObject { ["ok"] = false, ["cancelled"] = true }, await host.ExecuteAsync("awacode.typescript.selectPackageManager", "deno"));
        host.QuickPickResponses.Enqueue(static _ => -1);
        Parity.AssertJson(new JsonObject { ["ok"] = false, ["cancelled"] = true }, await host.ExecuteAsync("awacode.typescript.runNpmScript"));
        Assert.Equal("Run NPM Script", host.QuickPicks[^1].Options.Title);
        Assert.Equal("hello", host.QuickPicks[^1].Items[0].Label);
        Assert.Equal("sample-ts-app", host.QuickPicks[^1].Items[0].Description);

        // Quick pick chooses the library preset (third item) into a relative target directory.
        Directory.CreateDirectory(Path.Join(dir.Path, "lib"));
        host.QuickPickResponses.Enqueue(static items => items.Count - 2);
        var scaffold = await host.ExecuteObjectAsync("awacode.typescript.scaffoldTsConfig", null, "lib");
        Assert.Equal("library", scaffold["preset"]!.GetValue<string>());
        Assert.Equal(Path.Join(dir.Path, "lib", "tsconfig.json"), scaffold["filePath"]!.GetValue<string>());
        Assert.Contains(Path.Join(dir.Path, "lib", "tsconfig.json"), host.OpenedFiles);

        // Package manager quick pick: "yarn" is the fourth item.
        host.QuickPickResponses.Enqueue(static _ => 3);
        var pm = await host.ExecuteObjectAsync("awacode.typescript.selectPackageManager");
        Assert.Equal("yarn", pm["setting"]!.GetValue<string>());
        Assert.True(pm["persisted"]!["persistedViaConfig"]!.GetValue<bool>());

        // A refactor with nothing to convert reports changed=false.
        var doc = host.AddDocument(Path.Join(dir.Path, "plain.ts"), "let a = 1;\n");
        host.SetActive(doc, 0);
        Parity.AssertJson(new JsonObject { ["ok"] = false, ["changed"] = false }, await host.ExecuteAsync("awacode.typescript.convertToArrowFunction"));
        Parity.AssertJson(new JsonObject { ["ok"] = false, ["changed"] = false }, await host.ExecuteAsync("awacode.typescript.toggleAsyncAwait"));
        Assert.Equal("no-test-found", (await host.ExecuteObjectAsync("awacode.typescript.runTestAtCursor"))["reason"]!.GetValue<string>());

        // Explicit target uri for a document on disk.
        string other = dir.Write("other.ts", "import { z } from 'z';\nimport { a } from 'a';\n");
        var byUri = await host.ExecuteObjectAsync("awacode.typescript.organizeImports", new Uri(other).AbsoluteUri);
        Assert.True(byUri["changed"]!.GetValue<bool>());

        // Package arguments from tree nodes (inspect / typecheck / open).
        var snap = Assert.IsType<JsonObject>(await host.ExecuteAsync("awacode.typescript.refreshScripts"));
        var pkgJson = snap["packages"]![0]!.DeepClone();
        var inspect = await host.ExecuteObjectAsync("awacode.typescript.inspectDependencies", new JsonObject { ["pkg"] = pkgJson });
        Assert.Equal("sample-ts-app", inspect["packageName"]!.GetValue<string>());
        var inspectNull = await host.ExecuteObjectAsync("awacode.typescript.inspectDependencies", new JsonObject { ["pkg"] = null });
        Assert.False(inspectNull["ok"]!.GetValue<bool>());
    }

    [Fact]
    public async Task DiscoverRunAllAndRunAtCursorWithNodeTestRunner()
    {
        using var dir = new TempDir("awa-ts-node-tests-");
        dir.Write("package.json", """{ "name": "node-tests", "type": "module" }""");
        string testFile = dir.Write("src/math.test.mjs", string.Join('\n',
            "import test, { describe, it } from 'node:test';",
            "import assert from 'node:assert/strict';",
            "describe('math', () => {",
            "  it('adds', () => { assert.equal(1 + 1, 2); });",
            "  it('fails on purpose', () => { assert.equal(1, 2); });",
            "});",
            ""));
        using var host = new FakeHost(dir.Path, full: true);
        TypeScriptExtension.Activate(host);

        var discovered = await host.ExecuteObjectAsync("awacode.typescript.discoverTests");
        Assert.Equal("node", discovered["runner"]!.GetValue<string>());
        Assert.Equal(2, discovered["totalTests"]!.GetValue<int>());
        Assert.Contains(host.Notifications, static n => n.Message == "Discovered 2 TS/JS test(s) in 1 file(s) (node).");

        var all = await host.ExecuteObjectAsync("awacode.typescript.runAllTests");
        Assert.Equal("node", all["runner"]!.GetValue<string>());
        Assert.False(all["ok"]!.GetValue<bool>(), all.ToJsonString());
        Assert.Contains(host.Notifications, static n => n.Level == NotifyLevel.Error && n.Message.StartsWith("node test run failed (exit ", StringComparison.Ordinal));

        var doc = host.AddDocument(testFile, File.ReadAllText(testFile), "javascript");
        host.SetActive(doc, 3);
        var atCursor = await host.ExecuteObjectAsync("awacode.typescript.runTestAtCursor");
        Assert.True(atCursor["ok"]!.GetValue<bool>(), atCursor.ToJsonString());
        Assert.Equal("adds", atCursor["testCase"]!["name"]!.GetValue<string>());
        Assert.Equal(4, atCursor["testCase"]!["line"]!.GetValue<int>());
        Assert.Contains("--test-name-pattern=adds", atCursor["command"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TypecheckReportsMissingTscOrRunsWorkspaceTsc()
    {
        using var dir = CreateSampleApp();
        using var host = new FakeHost(dir.Path, full: true);
        TypeScriptExtension.Activate(host);

        var tooling = await TsToolingDetector.DetectTypeScriptToolingAsync(host.GetSettings(), [dir.Path], CancellationToken.None);
        if (!tooling.Tsc.Available)
        {
            var res = await host.ExecuteObjectAsync("awacode.typescript.typecheck");
            Assert.False(res["ok"]!.GetValue<bool>());
            Assert.Equal("tsc", res["missingTool"]!.GetValue<string>());
        }

        // A fake workspace tsc proves the -p argument and the outcome shape.
        if (!OperatingSystem.IsWindows())
        {
            string tsc = dir.Write("node_modules/.bin/tsc", "#!/bin/sh\necho \"args: $*\"\nexit 2\n");
            File.SetUnixFileMode(tsc, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            dir.Write("tsconfig.json", "{}");
            await host.ExecuteAsync("awacode.typescript.refreshScripts");
            var res = await host.ExecuteObjectAsync("awacode.typescript.typecheck");
            Assert.False(res["ok"]!.GetValue<bool>());
            Assert.Equal(2, res["exitCode"]!.GetValue<int>());
            Assert.Equal($"args: --noEmit --pretty false -p {Path.Join(dir.Path, "tsconfig.json")}\n", res["stdout"]!.GetValue<string>());
            Assert.Contains(host.Notifications, static n => n.Message == "TypeScript typecheck reported errors (exit 2).");
        }
    }
}
