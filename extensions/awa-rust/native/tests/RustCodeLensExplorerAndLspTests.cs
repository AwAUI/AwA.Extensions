using System.Text.Json;
using System.Text.Json.Nodes;
using AwaRust;

namespace AwaRust.Tests;

public sealed class RustCodeLensExplorerAndLspTests
{
    [Fact]
    public void CodeLensScansTestsTokioAsyncStdAndMainWithoutRegex()
    {
        const string source = """
            /*
            #[test]
            fn commented_test() {}
            /* nested block comment
            fn main() {}
            */
            */
            const RAW: &str = r#"
            #[test]
            fn inside_raw_string() {}
            "#;

            // fn main() {}

            #[tokio::main]
            async fn main() {
                println!("hello");
            }

            #[test]
            fn top_level_test() {
                assert_eq!(1 + 1, 2);
            }

            #[cfg(test)]
            mod tests {
                #[tokio::test(flavor = "multi_thread")]
                async fn async_tokio_test() {}

                #[async_std::test]
                async fn async_std_works() {}

                fn helper() {}
                fn main() {} // nested main inside mod must not get main CodeLens
            }
            """;

        var provider = new RustCodeLensProvider();

        // Non-rust documents produce no lenses.
        Assert.Empty(provider.ProvideCodeLenses("toml", "/ws/Cargo.toml", source));
        Assert.Empty(provider.ProvideCodeLenses("rust", "/ws/Cargo.toml", source));

        var lenses = provider.ProvideCodeLenses("rust", "/ws/src/main.rs", source);
        Assert.Equal(8, lenses.Count);

        // 1. #[tokio::main] async fn main() (attr at line 14)
        Assert.Equal("awacode.rust.run", lenses[0].Command!.Id);
        Assert.Equal("▶ Run", lenses[0].Command!.Title);
        Assert.Equal(14, lenses[0].Range.Start.Line);
        Assert.Equal("/ws/src/main.rs", lenses[0].Command!.Arguments![0]!.GetValue<string>());

        Assert.Equal("awacode.rust.debugBin", lenses[1].Command!.Id);
        Assert.Equal("🐞 Debug", lenses[1].Command!.Title);

        // 2. top_level_test
        Assert.Equal("awacode.rust.runTest", lenses[2].Command!.Id);
        Assert.Equal("▶ Run Test", lenses[2].Command!.Title);
        Assert.Equal("top_level_test", lenses[2].Command!.Arguments![1]!.GetValue<string>());
        Assert.Equal("awacode.rust.debugTest", lenses[3].Command!.Id);
        Assert.Equal("🐞 Debug Test", lenses[3].Command!.Title);

        // 3. tests::async_tokio_test
        Assert.Equal("tests::async_tokio_test", lenses[4].Command!.Arguments![1]!.GetValue<string>());
        Assert.Equal("awacode.rust.debugTest", lenses[5].Command!.Id);

        // 4. tests::async_std_works
        Assert.Equal("tests::async_std_works", lenses[6].Command!.Arguments![1]!.GetValue<string>());
        Assert.Equal("awacode.rust.debugTest", lenses[7].Command!.Id);
    }

    [Fact]
    public async Task CargoExplorerListsCratesBinsExamplesAndTestsAndSupportsInlineActions()
    {
        using var temp = new TempDir("awa-rust-tree-");
        temp.Write("Cargo.toml", """
            [workspace]
            members = ["crates/app"]
            resolver = "2"
            """);
        string crateToml = temp.Write("crates/app/Cargo.toml", """
            [package]
            name = "demo_app"
            version = "0.3.0"
            edition = "2024"

            [[bin]]
            name = "cli"
            path = "src/cli.rs"
            """);
        string cliRs = temp.Write("crates/app/src/cli.rs", "fn main() {}\n");
        string mainRs = temp.Write("crates/app/src/main.rs", "fn main() {}\n");
        string extraBinRs = temp.Write("crates/app/src/bin/worker.rs", "fn main() {}\n");
        string exampleRs = temp.Write("crates/app/examples/demo.rs", "fn main() {}\n");
        string libRs = temp.Write("crates/app/src/lib.rs", """
            #[cfg(test)]
            mod unit {
                #[test]
                fn adds_numbers() {}

                #[tokio::test]
                async fn async_case() {}
            }
            """);
        string integRs = temp.Write("crates/app/tests/integration.rs", """
            #[async_std::test]
            async fn end_to_end() {}
            """);

        var host = new FakeRustHost(temp.Path, strictMinimal: false);
        var statusBar = new RustStatusBarManager(host);
        var explorer = new RustExplorerProvider();
        explorer.View = host.CreateTreeView(RustExplorerProvider.ViewId, explorer);
        var snapshot = CargoTomlParser.DiscoverCargoWorkspace(host.GetWorkspaceRoots(), CancellationToken.None);
        explorer.UpdateSnapshot(snapshot);
        var commands = new RustCommands(host, statusBar, snapshot, explorer: explorer);

        Assert.True(host.TreeViews.ContainsKey(RustExplorerProvider.ViewId));
        var roots = await explorer.GetRootsAsync(CancellationToken.None);
        var crateNode = Assert.Single(roots);
        Assert.Equal("demo_app", crateNode.Label);
        Assert.Equal("rustCrate", crateNode.ContextValue);
        Assert.Equal(crateToml, crateNode.FilePath);

        var children = await explorer.GetChildrenAsync(crateNode, CancellationToken.None);
        var bins = children.Where(c => c.Kind == RustExplorerNodeKind.Bin).ToList();
        var examples = children.Where(c => c.Kind == RustExplorerNodeKind.Example).ToList();
        var tests = children.Where(c => c.Kind == RustExplorerNodeKind.Test).ToList();

        Assert.Equal(["cli", "demo_app", "worker"], bins.Select(b => b.Label));
        Assert.Equal(cliRs, bins[0].FilePath);
        Assert.Equal(mainRs, bins[1].FilePath);
        Assert.Equal(extraBinRs, bins[2].FilePath);

        var ex = Assert.Single(examples);
        Assert.Equal("demo", ex.Label);
        Assert.Equal("rustExample", ex.ContextValue);
        Assert.Equal(exampleRs, ex.FilePath);

        Assert.Equal(["unit::adds_numbers", "unit::async_case", "end_to_end"], tests.Select(t => t.Label));
        Assert.Equal(libRs, tests[0].FilePath);
        Assert.Equal(integRs, tests[2].FilePath);

        // TreeItem click command opens the test file at the right 1-based line.
        var treeItem = explorer.GetTreeItem(tests[0]);
        Assert.Equal("awacode.rust.explorer.openItem", treeItem.Command!.Id);
        Assert.Equal(libRs, treeItem.Command.Arguments![0]!.GetValue<string>());

        // Inline view/item/context invocation for debugTest on unit test & integration test
        using var unitArg = JsonDocument.Parse(new JsonObject { ["handle"] = "id:" + tests[0].Id }.ToJsonString());
        var unitDbg = (JsonObject)(await commands.ExecuteAsync("awacode.rust.debugTest", [unitArg.RootElement.Clone()], CancellationToken.None))!;
        Assert.True(unitDbg["ok"]!.GetValue<bool>());
        var unitCfg = host.StartedDebugConfigurations[^1];
        Assert.Equal("awa-lldb", unitCfg["type"]!.GetValue<string>());
        Assert.Equal(["unit::adds_numbers", "--exact", "--nocapture"], unitCfg["args"]!.AsArray().Select(a => a!.GetValue<string>()));
        Assert.Contains("--lib", unitCfg["cargo"]!["args"]!.AsArray().Select(a => a!.GetValue<string>()));

        using var integArg = JsonDocument.Parse(new JsonObject { ["handle"] = "id:" + tests[2].Id }.ToJsonString());
        var integDbg = (JsonObject)(await commands.ExecuteAsync("awacode.rust.debugTest", [integArg.RootElement.Clone()], CancellationToken.None))!;
        Assert.True(integDbg["ok"]!.GetValue<bool>());
        var integCfg = host.StartedDebugConfigurations[^1];
        Assert.Contains("--test=integration", integCfg["cargo"]!["args"]!.AsArray().Select(a => a!.GetValue<string>()));

        // Inline debugBin on example target
        using var exArg = JsonDocument.Parse(new JsonObject { ["handle"] = "id:" + ex.Id }.ToJsonString());
        var exDbg = (JsonObject)(await commands.ExecuteAsync("awacode.rust.debugBin", [exArg.RootElement.Clone()], CancellationToken.None))!;
        Assert.True(exDbg["ok"]!.GetValue<bool>());
        var exCfg = host.StartedDebugConfigurations[^1];
        Assert.Contains("--example=demo", exCfg["cargo"]!["args"]!.AsArray().Select(a => a!.GetValue<string>()));

        // Refresh picks up new tests
        File.AppendAllText(integRs, "\n#[test]\nfn newly_added_test() {}\n");
        var refreshed = (JsonObject)(await commands.ExecuteAsync("awacode.rust.explorer.refresh", [], CancellationToken.None))!;
        Assert.True(refreshed["ok"]!.GetValue<bool>());
        var newRoots = await explorer.GetRootsAsync(CancellationToken.None);
        var newChildren = await explorer.GetChildrenAsync(newRoots[0], CancellationToken.None);
        Assert.Contains(newChildren, n => n.Kind == RustExplorerNodeKind.Test && n.Label == "newly_added_test");
    }

    [Fact]
    public async Task RustAnalyzerLspAutoRegistersWhenTrustedUpdatesOnConfigAndDisposesCleanly()
    {
        using var temp = new TempDir("awa-rust-lsp-");
        string raCargo = temp.Write("cargohome/bin/rust-analyzer", "#!/bin/sh\necho ra1\n");
        string raCustom = temp.Write("custom/rust-analyzer-v2", "#!/bin/sh\necho ra2\n");
        var env = new RustDetectorEnvironment("", Path.Join(temp.Path, "cargohome"), temp.Path);

        // 1. Untrusted workspace: must NOT register.
        var host = new FakeRustHost(temp.Path, strictMinimal: false, trusted: false);
        using (var manager = new RustLanguageServerManager(host, env))
        {
            Assert.False(await manager.EnsureAsync(cancellation: CancellationToken.None));
            Assert.False(manager.Registered);
            Assert.Empty(host.LanguageServerRegistrations);

            // 2. Grant trust -> registers rust-analyzer for ["rust"].
            host.IsWorkspaceTrusted = true;
            Assert.True(await manager.EnsureAsync(cancellation: CancellationToken.None));
            Assert.True(manager.Registered);
            var reg = Assert.Single(host.LanguageServerRegistrations);
            Assert.Equal("rust-analyzer", reg.Options.Id);
            Assert.Equal(["rust"], reg.Options.Languages);
            Assert.Equal(raCargo, reg.Options.Command);
            Assert.False(reg.Disposed);

            // 3. Re-running with same config is a no-op (no duplicate registration).
            Assert.True(await manager.EnsureAsync(cancellation: CancellationToken.None));
            Assert.Single(host.LanguageServerRegistrations);

            // 4. Setting awacode.rust.rustAnalyzer.path replaces the registration.
            host.SetConfig("awacode.rust.rustAnalyzer.path", JsonValue.Create(raCustom).ToJsonString());
            Assert.True(await manager.EnsureAsync(cancellation: CancellationToken.None));
            Assert.Equal(2, host.LanguageServerRegistrations.Count);
            Assert.True(host.LanguageServerRegistrations[0].Disposed);
            Assert.Equal(raCustom, host.LanguageServerRegistrations[1].Options.Command);
            Assert.False(host.LanguageServerRegistrations[1].Disposed);
        }

        // 5. Disposing the manager disposes the active registration.
        Assert.All(host.LanguageServerRegistrations, r => Assert.True(r.Disposed));
    }

    [Fact]
    public async Task ProtocolTrustGrantedRegistersRustAnalyzerLsp()
    {
        using var temp = new TempDir("awa-rust-trust-");
        temp.Write("Cargo.toml", "[package]\nname = \"trust_demo\"\nversion = \"0.1.0\"\nedition = \"2021\"\n");
        string fakeRa = temp.Write("bin/rust-analyzer", "#!/bin/sh\necho ra\n");

        await using var harness = await NativeHostHarness.StartAsync(
            temp.Path,
            new Dictionary<string, JsonNode?> { ["awacode.rust.rustAnalyzer.path"] = fakeRa },
            trusted: false);

        // Untrusted: no registerLanguageServer callback yet.
        Assert.DoesNotContain(harness.Callbacks, c => c.Method == "registerLanguageServer");

        // Grant trust over protocol v2 -> extension registers rust-analyzer.
        await harness.RequestAsync("grantWorkspaceTrust", new JsonObject());
        await NativeHostHarness.WaitUntilAsync(
            () => harness.CallbacksNamed("registerLanguageServer").Any(c =>
                c.Params.GetProperty("id").GetString() == "rust-analyzer" &&
                c.Params.GetProperty("command").GetString() == fakeRa),
            "rust-analyzer is registered once workspace trust is granted");
    }
}
