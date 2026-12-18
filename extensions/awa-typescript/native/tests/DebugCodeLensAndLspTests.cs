using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaTypeScript.Tests;

public sealed class DebugCodeLensAndLspTests
{
    [Fact]
    public async Task TsDebugManagerResolvesTsxTsNodeNodeAndAttachConfigs()
    {
        using var dir = new TempDir("awa-ts-debug-");
        using var host = new FakeHost(dir.Path, full: true);

        // 1. Prefer tsx for .ts/.tsx when available.
        var withTsx = new TsDebugManager(host, (name, _) => name switch
        {
            "tsx" => "/tools/tsx",
            "ts-node" => "/tools/ts-node",
            "node" => "/usr/bin/node",
            _ => null,
        });
        var tsDoc = host.AddDocument(Path.Join(dir.Path, "src", "app.ts"), "export const x = 1;\n", "typescript");
        host.SetActive(tsDoc, 0);

        var initial = await withTsx.ProvideDebugConfigurationsAsync(null, CancellationToken.None);
        Assert.Equal(3, initial.Count);
        Assert.All(initial, c => Assert.Equal("awa-node", c["type"]!.GetValue<string>()));

        var resolvedTs = await withTsx.ResolveDebugConfigurationAsync(null, new JsonObject { ["program"] = "${file}" }, CancellationToken.None);
        Assert.Equal(tsDoc.FileName, resolvedTs!["program"]!.GetValue<string>());
        Assert.Equal("/tools/tsx", resolvedTs["runtimeExecutable"]!.GetValue<string>());
        Assert.Equal(dir.Path, resolvedTs["cwd"]!.GetValue<string>());
        Assert.True(resolvedTs["sourceMaps"]!.GetValue<bool>());

        // 2. Fallback to ts-node when tsx is absent.
        var withTsNode = new TsDebugManager(host, (name, _) => name switch
        {
            "ts-node" => "/tools/ts-node",
            "node" => "/usr/bin/node",
            _ => null,
        });
        var tsxDoc = host.AddDocument(Path.Join(dir.Path, "src", "view.tsx"), "export const v = <div/>;\n", "typescriptreact");
        host.SetActive(tsxDoc, 0);
        var resolvedTsNode = await withTsNode.ResolveDebugConfigurationAsync(null, new JsonObject(), CancellationToken.None);
        Assert.Equal(tsxDoc.FileName, resolvedTsNode!["program"]!.GetValue<string>());
        Assert.Equal("/tools/ts-node", resolvedTsNode["runtimeExecutable"]!.GetValue<string>());

        // 3. Fallback to node --experimental-strip-types when neither tsx nor ts-node is installed.
        var nodeOnly = new TsDebugManager(host, (name, _) => name == "node" ? "/usr/bin/node" : null);
        var resolvedStrip = await nodeOnly.ResolveDebugConfigurationAsync(null, new JsonObject { ["program"] = tsDoc.FileName }, CancellationToken.None);
        Assert.Equal("/usr/bin/node", resolvedStrip!["runtimeExecutable"]!.GetValue<string>());
        Assert.Equal("[\"--experimental-strip-types\"]", resolvedStrip["runtimeArgs"]!.ToJsonString());

        // 4. Plain JS/MJS/CJS uses node directly without strip-types.
        foreach (string jsName in new[] { "index.js", "server.mjs", "cli.cjs" })
        {
            string jsPath = Path.Join(dir.Path, jsName);
            var resolvedJs = await withTsx.ResolveDebugConfigurationAsync(null, new JsonObject { ["program"] = jsPath }, CancellationToken.None);
            Assert.Equal("/usr/bin/node", resolvedJs!["runtimeExecutable"]!.GetValue<string>());
            Assert.Null(resolvedJs["runtimeArgs"]);
        }

        // 5. Explicit user runtimeExecutable is preserved.
        var customRuntime = await withTsx.ResolveDebugConfigurationAsync(
            null,
            new JsonObject { ["program"] = tsDoc.FileName, ["runtimeExecutable"] = "bun", ["runtimeArgs"] = new JsonArray("run") },
            CancellationToken.None);
        Assert.Equal("bun", customRuntime!["runtimeExecutable"]!.GetValue<string>());
        Assert.Equal("[\"run\"]", customRuntime["runtimeArgs"]!.ToJsonString());

        // 6. Attach defaults to 127.0.0.1:9229 unless processId is provided.
        var attach = await withTsx.ResolveDebugConfigurationAsync(null, new JsonObject { ["request"] = "attach" }, CancellationToken.None);
        Assert.Equal("127.0.0.1", attach!["address"]!.GetValue<string>());
        Assert.Equal(9229, attach["port"]!.GetValue<int>());
        Assert.Equal(dir.Path, attach["localRoot"]!.GetValue<string>());

        var attachPid = await withTsx.ResolveDebugConfigurationAsync(null, new JsonObject { ["request"] = "attach", ["processId"] = "4242" }, CancellationToken.None);
        Assert.Null(attachPid!["port"]);
        Assert.Equal("4242", attachPid["processId"]!.GetValue<string>());

        // 7. Test debug configs for vitest / jest / node.
        var vitestCfg = withTsx.BuildTestDebugConfiguration("vitest", Path.Join(dir.Path, "a.test.ts"), "adds");
        Assert.Equal("awa-node", vitestCfg["type"]!.GetValue<string>());
        Assert.Equal("npx", vitestCfg["runtimeExecutable"]!.GetValue<string>());
        Assert.Equal("[\"vitest\"]", vitestCfg["runtimeArgs"]!.ToJsonString());
        Assert.Contains("adds", vitestCfg["args"]!.ToJsonString(), StringComparison.Ordinal);

        var jestCfg = withTsx.BuildTestDebugConfiguration("jest", Path.Join(dir.Path, "a.test.ts"), "adds");
        Assert.Contains("--runInBand", jestCfg["args"]!.ToJsonString(), StringComparison.Ordinal);

        var nodeTestCfg = withTsx.BuildTestDebugConfiguration("node", Path.Join(dir.Path, "a.test.mjs"), "adds");
        Assert.Contains("--test", nodeTestCfg["runtimeArgs"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("--test-name-pattern=adds", nodeTestCfg["runtimeArgs"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DebugFileGenerateLaunchJsonRunFileAndTestAllCommandsWork()
    {
        using var dir = new TempDir("awa-ts-cmds-");
        dir.Write("package.json", """{ "name": "demo", "type": "module" }""");
        string scriptPath = dir.Write("hello.mjs", "console.log('awa-ts-run-file-ok');\n");
        string testPath = dir.Write("math.test.mjs", string.Join('\n',
            "import { describe, it } from 'node:test';",
            "import assert from 'node:assert/strict';",
            "describe('math', () => {",
            "  it('adds', () => { assert.equal(2 + 2, 4); });",
            "});",
            ""));

        using var host = new FakeHost(dir.Path, full: true);
        var api = TypeScriptExtension.Activate(host);
        Assert.True(api.DebugProviderRegistered);
        Assert.True(api.TestCodeLensRegistered);
        Assert.True(host.Capabilities.DebugProvider);
        Assert.True(host.Capabilities.CodeLens);
        Assert.True(host.DebugProviders.ContainsKey("awa-node"));

        var scriptDoc = host.AddDocument(scriptPath, File.ReadAllText(scriptPath), "javascript");
        host.SetActive(scriptDoc, 0);

        var dbgRes = await host.ExecuteObjectAsync("awacode.ts.debugFile");
        Assert.True(dbgRes["ok"]!.GetValue<bool>());
        Assert.True(dbgRes["started"]!.GetValue<bool>());
        Assert.Equal("awa-node", dbgRes["config"]!["type"]!.GetValue<string>());
        Assert.Equal(scriptPath, dbgRes["config"]!["program"]!.GetValue<string>());
        Assert.Single(host.StartedDebugConfigs);

        var launchRes = await host.ExecuteObjectAsync("awacode.ts.generateLaunchJson");
        Assert.True(launchRes["ok"]!.GetValue<bool>());
        string launchPath = Path.Join(dir.Path, ".vscode", "launch.json");
        Assert.Equal(launchPath, launchRes["filePath"]!.GetValue<string>());
        Assert.True(File.Exists(launchPath));
        var parsedLaunch = JsonNode.Parse(File.ReadAllText(launchPath))!.AsObject();
        Assert.Equal("0.2.0", parsedLaunch["version"]!.GetValue<string>());
        Assert.Equal(3, parsedLaunch["configurations"]!.AsArray().Count);

        host.SetActive(scriptDoc, 0);
        var runFileRes = await host.ExecuteObjectAsync("awacode.ts.runFile");
        Assert.True(runFileRes["ok"]!.GetValue<bool>(), runFileRes.ToJsonString());
        Assert.Contains("awa-ts-run-file-ok", runFileRes["stdout"]!.GetValue<string>(), StringComparison.Ordinal);

        var testAllRes = await host.ExecuteObjectAsync("awacode.ts.testAll");
        Assert.True(testAllRes["ok"]!.GetValue<bool>(), testAllRes.ToJsonString());
        Assert.Equal("node", testAllRes["runner"]!.GetValue<string>());

        var runItemRes = await host.ExecuteObjectAsync("awacode.ts.runTestItem",
            new JsonObject { ["filePath"] = testPath, ["testName"] = "adds", ["runner"] = "node" });
        Assert.True(runItemRes["ok"]!.GetValue<bool>(), runItemRes.ToJsonString());

        var dbgItemRes = await host.ExecuteObjectAsync("awacode.ts.debugTestItem",
            new JsonObject { ["filePath"] = testPath, ["testName"] = "adds", ["runner"] = "node" });
        Assert.True(dbgItemRes["ok"]!.GetValue<bool>());
        Assert.True(dbgItemRes["started"]!.GetValue<bool>());
        Assert.Equal("awa-node", dbgItemRes["config"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void TsTestCodeLensEmitsRunAndDebugForSuitesAndTestsInTestFilesOnly()
    {
        using var dir = new TempDir("awa-ts-codelens-");
        dir.Write("vitest.config.ts", "export default {};\n");
        using var host = new FakeHost(dir.Path, full: true);
        var model = new TsWorkspaceModel();
        model.Scan([dir.Path]);
        var provider = new TsTestCodeLensProvider(host, model);

        string source = string.Join('\n',
            "describe('Calculator', () => {",
            "  it('adds numbers', () => {",
            "    expect(1 + 1).toBe(2);",
            "  });",
            "  test.skip('subtracts', () => {",
            "    expect(3 - 1).toBe(2);",
            "  });",
            "});",
            "");

        // Non-test source file must not emit test CodeLenses.
        Assert.Empty(provider.ProvideCodeLenses("typescript", Path.Join(dir.Path, "src", "calc.ts"), source));

        // Unsupported language must not emit CodeLenses.
        Assert.Empty(provider.ProvideCodeLenses("python", Path.Join(dir.Path, "calc.test.ts"), source));

        // Test file emits Run + Debug for describe + 2 tests => 6 lenses.
        string testFile = Path.Join(dir.Path, "src", "calc.test.ts");
        var lenses = provider.ProvideCodeLenses("typescript", testFile, source);
        Assert.Equal(6, lenses.Count);

        var suiteRun = lenses.Single(l => l.Range.Start.Line == 0 && l.Command?.Id == TsTestCodeLensProvider.RunTestItemCommand);
        var suiteDbg = lenses.Single(l => l.Range.Start.Line == 0 && l.Command?.Id == TsTestCodeLensProvider.DebugTestItemCommand);
        Assert.Equal("Calculator", suiteRun.Command!.Arguments![0]!["testName"]!.GetValue<string>());
        Assert.Equal("vitest", suiteRun.Command.Arguments![0]!["runner"]!.GetValue<string>());
        Assert.Equal("Calculator", suiteDbg.Command!.Arguments![0]!["testName"]!.GetValue<string>());

        var itRun = lenses.Single(l => l.Range.Start.Line == 1 && l.Command?.Id == TsTestCodeLensProvider.RunTestItemCommand);
        Assert.Equal("adds numbers", itRun.Command!.Arguments![0]!["testName"]!.GetValue<string>());
        Assert.Equal("Calculator > adds numbers", itRun.Command.Arguments![0]!["fullName"]!.GetValue<string>());

        var testDbg = lenses.Single(l => l.Range.Start.Line == 4 && l.Command?.Id == TsTestCodeLensProvider.DebugTestItemCommand);
        Assert.Equal("subtracts", testDbg.Command!.Arguments![0]!["testName"]!.GetValue<string>());

        // Also works for typescriptreact / javascript / javascriptreact.
        Assert.Equal(6, provider.ProvideCodeLenses("typescriptreact", Path.Join(dir.Path, "App.spec.tsx"), source).Count);
        Assert.Equal(6, provider.ProvideCodeLenses("javascript", Path.Join(dir.Path, "util.test.mjs"), source).Count);
        Assert.Equal(6, provider.ProvideCodeLenses("javascriptreact", Path.Join(dir.Path, "Button.spec.jsx"), source).Count);
    }

    [Fact]
    public async Task LanguageServerManagerRespectsTrustWorkspaceNodeModulesConfigAndDispose()
    {
        using var dir = new TempDir("awa-ts-lsp-");
        string localBinName = OperatingSystem.IsWindows() ? "typescript-language-server.cmd" : "typescript-language-server";
        string workspaceTsLs = dir.Write(Path.Join("node_modules", ".bin", localBinName), "#!/bin/sh\necho 4.0.0\n");
        string customTsLs = dir.Write(Path.Join("custom", localBinName), "#!/bin/sh\necho 5.0.0\n");

        // Start untrusted -> must not register.
        using var host = new FakeHost(dir.Path, full: true, trusted: false);
        var lsp = new TsLanguageServerManager(host);
        Assert.False(await lsp.EnsureAsync());
        Assert.False(lsp.Registered);
        Assert.Empty(host.RegisteredLanguageServers);

        // Grant trust -> picks up workspace node_modules/.bin/typescript-language-server.
        host.FireTrustGranted();
        Assert.True(await lsp.EnsureAsync());
        Assert.True(lsp.Registered);
        var first = Assert.Single(host.RegisteredLanguageServers);
        Assert.Equal("typescript-language-server", first.Id);
        Assert.Equal(["typescript", "typescriptreact", "javascript", "javascriptreact"], first.Languages);
        Assert.Equal(Path.GetFullPath(workspaceTsLs), first.Command);
        Assert.Equal(["--stdio"], first.Args);
        Assert.Equal("workspace-node-modules", lsp.CurrentSource);

        // Unchanged config is a no-op.
        Assert.True(await lsp.EnsureAsync());
        Assert.Single(host.RegisteredLanguageServers);
        Assert.Equal(0, host.DisposedLanguageServerCount);

        // Custom server.path overrides workspace binary -> disposes old and registers new.
        host.Config["awacode.typescript.server.path"] = customTsLs;
        Assert.True(await lsp.EnsureAsync());
        Assert.Equal(2, host.RegisteredLanguageServers.Count);
        Assert.Equal(1, host.DisposedLanguageServerCount);
        Assert.Equal(Path.GetFullPath(customTsLs), host.RegisteredLanguageServers[1].Command);
        Assert.Equal("config", lsp.CurrentSource);

        // Clean dispose unregisters active server.
        lsp.Dispose();
        Assert.False(lsp.Registered);
        Assert.Equal(2, host.DisposedLanguageServerCount);
    }
}
