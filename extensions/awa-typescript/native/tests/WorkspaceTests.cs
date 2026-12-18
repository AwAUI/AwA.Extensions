using System.Text.Json.Nodes;

namespace AwaTypeScript.Tests;

/// <summary>package.json, JSONC tsconfig.json, lockfile PM detection and the NPM Scripts tree (former Node test 2 plus parity cases).</summary>
public sealed class WorkspaceTests
{
    private static TempDir CreateMonorepo()
    {
        var dir = new TempDir("awa-ts-ws-");
        dir.Write("pnpm-lock.yaml", "lockfileVersion: 9.0\n");
        dir.Write("package.json", """
            {
              "name": "acme-monorepo",
              "version": "1.2.3",
              "private": true,
              "type": "module",
              "workspaces": ["packages/*"],
              "scripts": { "build": "tsc -b", "test": "vitest run", "lint": "eslint ." },
              "dependencies": { "zod": "^3.24.0" },
              "devDependencies": { "typescript": "^5.8.2", "vitest": "^3.0.0" }
            }
            """);
        dir.Write("tsconfig.json", """
            {
              // JSONC comment allowed
              "compilerOptions": {
                "target": "ES2024",
                "strict": true, /* trailing comma */
              },
              "include": ["src/**/*.ts",],
            }
            """);
        dir.Write("packages/web/package.json", """
            {
              "name": "@acme/web",
              "version": "0.4.0",
              "scripts": { "dev": "vite", "preview": "vite preview" },
              "dependencies": { "react": "^19.0.0" }
            }
            """);
        return dir;
    }

    [Fact]
    public void MonorepoScanLockfileDetectionTreeViewAndStatusBar()
    {
        using var dir = CreateMonorepo();
        using var host = new FakeHost(dir.Path, full: true);
        var api = TypeScriptExtension.Activate(host);

        var snap = api.WorkspaceModel.GetSnapshot()!;
        Assert.Equal(2, snap.Packages.Count);
        Assert.Equal("acme-monorepo", snap.Packages[0].Name);
        Assert.Equal("@acme/web", snap.Packages[1].Name);
        Assert.Equal("packages/web", snap.Packages[1].RelativeDir);
        Assert.Equal("pnpm", snap.PackageManager.PackageManager);
        Assert.Equal("lockfile", snap.PackageManager.Source);
        Assert.Equal("5.8.2", snap.TypescriptVersion);
        Assert.Equal("package-json", snap.TypescriptSource);
        Assert.Single(snap.Tsconfigs);
        Assert.True(snap.Tsconfigs[0].CompilerOptions["strict"]!.GetValue<bool>());
        Assert.Equal(["src/**/*.ts"], snap.Tsconfigs[0].Include);
        Assert.Equal(Path.Join(dir.Path, "tsconfig.json"), snap.Packages[0].TsconfigPath);
        Assert.Equal(["packages/*"], snap.Packages[0].Workspaces);
        Assert.True(snap.Packages[0].Private);
        Assert.Equal("module", snap.Packages[0].ModuleType);

        // Lockfile detection unit checks for yarn / bun / npm
        string yarnDir = Path.Join(dir.Path, "pm-yarn");
        string bunDir = Path.Join(dir.Path, "pm-bun");
        string bunTextDir = Path.Join(dir.Path, "pm-bun-text");
        string npmDir = Path.Join(dir.Path, "pm-npm");
        dir.Write("pm-yarn/yarn.lock", "");
        dir.Write("pm-bun/bun.lockb", "");
        dir.Write("pm-bun-text/bun.lock", "");
        dir.Write("pm-npm/package-lock.json", "{}");
        Assert.Equal("yarn", PackageWorkspace.DetectPackageManagerForRoot(yarnDir).PackageManager);
        Assert.Equal("bun", PackageWorkspace.DetectPackageManagerForRoot(bunDir).PackageManager);
        Assert.Equal("bun", PackageWorkspace.DetectPackageManagerForRoot(bunTextDir).PackageManager);
        var npm = PackageWorkspace.DetectPackageManagerForRoot(npmDir);
        Assert.Equal("npm", npm.PackageManager);
        Assert.Equal(Path.Join(npmDir, "package-lock.json"), npm.LockfilePath);

        // NPM Scripts TreeView hierarchy & click-to-run command binding
        Assert.True(host.TreeViews.ContainsKey("awacode.typescript.npmScripts"));
        Assert.Same(api.NpmScriptsProvider, host.TreeViews["awacode.typescript.npmScripts"]);
        var rootNodes = api.NpmScriptsProvider.GetChildren();
        Assert.Equal(2, rootNodes.Count);
        var rootItem = api.NpmScriptsProvider.GetTreeItem(rootNodes[0]);
        Assert.Equal("awaNpmPackage", rootItem.ContextValue);
        Assert.Equal("acme-monorepo", rootItem.Label);
        Assert.Equal("v1.2.3 · pnpm · 3 scripts", rootItem.Description);
        Assert.Equal("package", rootItem.IconId);
        Assert.Equal(AwA.Code.Extensibility.TreeItemCollapsibleState.Expanded, rootItem.CollapsibleState);
        Assert.Equal("@acme/web (packages/web)", api.NpmScriptsProvider.GetTreeItem(rootNodes[1]).Label);

        var scriptNodes = api.NpmScriptsProvider.GetChildren(rootNodes[0]);
        Assert.Equal(["build", "lint", "test"], scriptNodes.Select(static n => n.ScriptName));
        var testItem = api.NpmScriptsProvider.GetTreeItem(scriptNodes[2]);
        Assert.Equal("awaNpmScript", testItem.ContextValue);
        Assert.Equal("awacode.typescript.runNpmScript", testItem.Command!.Id);
        Assert.Equal("beaker", testItem.IconId);
        Assert.Equal("vitest run", testItem.Description);
        var arg = Assert.IsType<JsonObject>(testItem.Command.Arguments![0]);
        Assert.Equal("test", arg["scriptName"]!.GetValue<string>());
        Assert.Equal(dir.Path, arg["pkg"]!["dirPath"]!.GetValue<string>());
        Assert.Equal("tools", NpmScriptsTreeProvider.PickScriptIcon("build:prod"));
        Assert.Equal("checklist", NpmScriptsTreeProvider.PickScriptIcon("typecheck"));
        Assert.Equal("debug-start", NpmScriptsTreeProvider.PickScriptIcon("dev"));
        Assert.Equal("trash", NpmScriptsTreeProvider.PickScriptIcon("clean"));
        Assert.Equal("play", NpmScriptsTreeProvider.PickScriptIcon("release"));

        // Live Status Bar reflects TS version & package manager
        var sb = api.StatusBar.GetSnapshot();
        Assert.Equal(2, sb.AttachedCount);
        Assert.Equal("TS 5.8.2 (pnpm)", sb.RuntimeText);
        Assert.Equal("TS 5.8.2 (pnpm)", host.StatusItems[0].Text);
        Assert.Equal("awacode.typescript.selectPackageManager", host.StatusItems[0].Command);
        Assert.Equal("awacode.typescript.doctor", host.StatusItems[1].Command);
        Assert.True(host.StatusItems.All(static i => i.Visible));

        // Activation log line and disposal of the status bar items.
        Assert.Contains(host.Logs, static l => l.Contains(
            "Activated awacode.typescript v0.3.0 (21 commands, 2 packages, pm=pnpm, capabilities={\"outputChannel\":true,\"statusBar\":true,\"treeViews\":true,\"debugProvider\":true,\"codeLens\":true",
            StringComparison.Ordinal));
        host.Dispose();
        Assert.True(host.StatusItems.All(static i => i.Disposed));
    }

    [Fact]
    public void EmptyWorkspaceTreeShowsPlaceholderNodes()
    {
        using var dir = new TempDir("awa-ts-empty-");
        using var host = new FakeHost(dir.Path, full: true);
        var api = TypeScriptExtension.Activate(host);
        var roots = api.NpmScriptsProvider.GetChildren();
        var empty = Assert.Single(roots);
        var item = api.NpmScriptsProvider.GetTreeItem(empty);
        Assert.Equal("未检测到 package.json (No package.json found)", item.Label);
        Assert.Equal("awaNpmEmpty", item.ContextValue);
        Assert.Equal("info", item.IconId);
        Assert.Equal("TS (npm)", api.StatusBar.GetSnapshot().RuntimeText);

        dir.Write("package.json", """{ "name": "noscripts" }""");
        api.NpmScriptsProvider.Refresh();
        var pkgNode = Assert.Single(api.NpmScriptsProvider.GetChildren());
        Assert.Equal(AwA.Code.Extensibility.TreeItemCollapsibleState.None, api.NpmScriptsProvider.GetTreeItem(pkgNode).CollapsibleState);
        var noScripts = Assert.Single(api.NpmScriptsProvider.GetChildren(pkgNode));
        Assert.Equal("无脚本 (No scripts defined)", noScripts.Message);
        Assert.True(host.TreeRefreshCount >= 2);
    }

    [Fact]
    public void ScanSkipsIgnoredDirectoriesRespectsDepthAndInvalidFiles()
    {
        using var dir = new TempDir("awa-ts-walk-");
        dir.Write("package.json", """{ "name": "root" }""");
        dir.Write("node_modules/dep/package.json", """{ "name": "dep" }""");
        dir.Write(".hidden/package.json", """{ "name": "hidden" }""");
        dir.Write("dist/package.json", """{ "name": "dist" }""");
        dir.Write("a/b/c/package.json", """{ "name": "depth3" }""");
        dir.Write("a/b/c/d/package.json", """{ "name": "depth4" }""");
        dir.Write("broken/package.json", "{ not json");
        dir.Write("broken/tsconfig.json", "{ \"compilerOptions\": ");
        dir.Write("Zeta/package.json", """{ "name": "zeta" }""");
        dir.Write("alpha/package.json", """{ "name": "alpha" }""");

        var snap = new TsWorkspaceModel().Scan([dir.Path, Path.Join(dir.Path, "missing-root")]);
        Assert.Equal(["root", "depth3", "alpha", "zeta"], snap.Packages.Select(static p => p.Name));
        Assert.Equal([dir.Path], snap.Roots);
        Assert.Empty(snap.Tsconfigs);
        Assert.Equal("default", snap.PackageManager.Source);

        var setting = new TsWorkspaceModel().Scan([], new WorkspaceScanOptions { PackageManagerSetting = "bun" });
        Assert.Equal(new LockfileDetection("bun", "setting", null), setting.PackageManager);
        var none = new TsWorkspaceModel().Scan([]);
        Assert.Equal(new LockfileDetection("npm", "default", null), none.PackageManager);
    }

    [Fact]
    public void TypeScriptVersionPrefersTsdkThenLocalNodeModules()
    {
        using var dir = new TempDir("awa-ts-ver-");
        dir.Write("package.json", """{ "devDependencies": { "typescript": "^5.0.0" } }""");
        dir.Write("node_modules/typescript/package.json", """{ "name": "typescript", "version": "5.9.3" }""");
        dir.Write("sdk/typescript/package.json", """{ "version": "6.0.0-dev" }""");
        Directory.CreateDirectory(Path.Join(dir.Path, "sdk", "typescript", "lib"));

        var local = new TsWorkspaceModel().Scan([dir.Path]);
        Assert.Equal("5.9.3", local.TypescriptVersion);
        Assert.Equal("local-node-modules", local.TypescriptSource);

        var tsdk = new TsWorkspaceModel().Scan([dir.Path], new WorkspaceScanOptions { Tsdk = Path.Join(dir.Path, "sdk", "typescript", "lib") });
        Assert.Equal("6.0.0-dev", tsdk.TypescriptVersion);
        Assert.Equal("tsdk", tsdk.TypescriptSource);

        // Relative tsdk paths are anchored at the first workspace root.
        var relative = new TsWorkspaceModel().Scan([dir.Path], new WorkspaceScanOptions { Tsdk = "sdk/typescript/lib" });
        Assert.Equal("tsdk", relative.TypescriptSource);
    }

    [Fact]
    public void StripJsonCommentsMatchesNode()
    {
        foreach (var c in Parity.Array("stripJson"))
            Assert.Equal(Parity.Str(c!["output"]), PackageWorkspace.StripJsonCommentsAndTrailingCommas(Parity.Str(c["input"])));
    }

    [Fact]
    public void ParseTsConfigMatchesNode()
    {
        foreach (var c in Parity.Array("tsconfig"))
        {
            var actual = PackageWorkspace.ParseTsConfigContent(Parity.Str(c!["raw"]), "/nonexistent-ts/tsconfig.json");
            Parity.AssertJson(c["result"], actual.ToJson(), Parity.Str(c["raw"]));
        }
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => PackageWorkspace.ParseTsConfigContent("{ nope", "/x/tsconfig.json"));
    }

    [Fact]
    public void ParsePackageJsonMatchesNodeIncludingKeyOrder()
    {
        foreach (var c in Parity.Array("packageJson"))
        {
            string? root = c!["root"]?.GetValue<string>();
            var actual = PackageWorkspace.ParsePackageJsonContent(Parity.Str(c["raw"]), Parity.Str(c["filePath"]), root);
            Parity.AssertJson(c["result"], actual.ToJson(), Parity.Str(c["raw"]));
            Assert.Equal(
                c["result"]!["scripts"]!.AsObject().Select(static kv => kv.Key),
                actual.Scripts.Keys);
            // Tree items round-trip the package through JSON command arguments.
            Parity.AssertJson(actual.ToJson(), ParsedPackageJson.FromJson(System.Text.Json.JsonDocument.Parse(actual.ToJson().ToJsonString()).RootElement)!.ToJson());
        }
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => PackageWorkspace.ParsePackageJsonContent("null", "/x/package.json"));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => PackageWorkspace.ParsePackageJsonContent("{ \"a\": 1, }", "/x/package.json"));
    }

    [Fact]
    public void PackageManagerFieldSettingAndScriptArgsMatchNode()
    {
        foreach (var c in Parity.Array("pmField"))
        {
            var actual = PackageWorkspace.DetectPackageManagerForRoot("/nonexistent-pm-root", "auto", c!["field"]?.GetValue<string>());
            Parity.AssertJson(c["result"], actual.ToJson());
        }
        Parity.AssertJson(Parity.Fixture["pmSetting"], PackageWorkspace.DetectPackageManagerForRoot("/nonexistent-pm-root", "yarn").ToJson());

        foreach (var c in Parity.Array("scriptArgs"))
        {
            var extra = c!["extra"]!.AsArray().Select(static n => n!.GetValue<string>()).ToList();
            var (exe, args) = PackageWorkspace.BuildScriptCommandArgs(Parity.Str(c["pm"]), "build", extra);
            Assert.Equal(Parity.Str(c["result"]!["executable"]), exe);
            Assert.Equal(c["result"]!["args"]!.AsArray().Select(static n => n!.GetValue<string>()), args);
        }
    }

    [Fact]
    public void TypeScriptVersionSpecStrippingMatchesNode()
    {
        foreach (var c in Parity.Array("tsVersionSpecs"))
        {
            var pkg = new ParsedPackageJson
            {
                FilePath = "/x/package.json",
                DirPath = "/x",
                RelativeDir = ".",
                Name = "x",
                Version = "0.0.0",
                DevDependencies = new StringRecord([new("typescript", Parity.Str(c!["spec"]))]),
            };
            var (version, source) = PackageWorkspace.DetectWorkspaceTypeScriptVersion([], [pkg]);
            Assert.Equal(c["result"]!["version"]?.GetValue<string>(), version);
            Assert.Equal(Parity.Str(c["result"]!["source"]), source);
        }
    }

    [Fact]
    public void SettingsResolveOverridesAndFallbacks()
    {
        using var host = new FakeHost();
        Assert.Equal(new TypeScriptExtensionSettings().ToJson().ToJsonString(), host.GetSettings().ToJson().ToJsonString());

        host.Config["awacode.typescript.packageManager"] = "deno";
        host.Config["awacode.typescript.testRunner"] = "jest";
        host.Config["awacode.typescript.format.singleQuote"] = false;
        host.Config["awacode.typescript.format.semicolons"] = "remove";
        host.Config["awacode.typescript.inlayHints.parameterNames.enabled"] = "all";
        host.Config["awacode.typescript.inlayHints.propertyDeclarationTypes.enabled"] = 1;
        host.Config["awacode.typescript.server.path"] = "/opt/tsls";
        host.WorkspaceState[TypeScriptHost.StateConfigPrefix + "testRunner"] = "node";
        var s = host.GetSettings();
        Assert.Equal("auto", s.PackageManager);
        Assert.Equal("node", s.TestRunner);
        Assert.False(s.FormatSingleQuote);
        Assert.Equal("remove", s.FormatSemicolons);
        Assert.Equal("all", s.InlayHints.ParameterNames);
        Assert.True(s.InlayHints.PropertyDeclarationTypes);
        Assert.Equal("/opt/tsls", s.ServerPath);

        // server.path is application scoped: overrides come from global state.
        host.WorkspaceState[TypeScriptHost.StateConfigPrefix + "server.path"] = "/ignored";
        host.GlobalState[TypeScriptHost.StateConfigPrefix + "server.path"] = "/global/tsls";
        Assert.Equal("/global/tsls", host.GetSettings().ServerPath);
    }
}
