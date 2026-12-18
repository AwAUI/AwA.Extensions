using System.Text.Json.Nodes;

namespace AwaGo.Tests;

public sealed class GoCodeLensExplorerAndLspTests
{
    [Fact]
    public void CodeLensScansGoTestBenchmarkFuzzAndExampleWithoutRegex()
    {
        const string source = """
            package mathx

            import "testing"

            /*
            func TestCommentedOut(t *testing.T) {}
            */
            const raw = `
            func TestInsideRawString(t *testing.T) {}
            `

            // func TestLineComment(t *testing.T) {}

            func TestMain(m *testing.M) {}

            func TestAdd(t *testing.T) {
                t.Log("ok")
            }

            func BenchmarkAdd(b *testing.B) {
                for i := 0; i < b.N; i++ {}
            }

            func FuzzParse(f *testing.F) {
                f.Fuzz(func(t *testing.T, s string) {})
            }

            func ExampleAdd() {
            }

            func helper(t *testing.T) {}
            """;

        var provider = new GoTestCodeLensProvider();

        // Non-*_test.go files produce no CodeLenses.
        Assert.Empty(provider.ProvideCodeLenses("go", "/ws/mathx.go", source));
        Assert.Empty(provider.ProvideCodeLenses("gomod", "/ws/mathx_test.go", source));

        var lenses = provider.ProvideCodeLenses("go", "/ws/mathx_test.go", source);
        Assert.Equal(8, lenses.Count);

        // TestAdd (line 15, 0-based)
        Assert.Equal("awacode.go.runTest", lenses[0].Command!.Id);
        Assert.Equal("▶ Run Test", lenses[0].Command!.Title);
        Assert.Equal(15, lenses[0].Range.Start.Line);
        Assert.Equal("/ws/mathx_test.go", lenses[0].Command!.Arguments![0]!.GetValue<string>());
        Assert.Equal("TestAdd", lenses[0].Command!.Arguments![1]!.GetValue<string>());
        Assert.Equal("test", lenses[0].Command!.Arguments![2]!.GetValue<string>());

        Assert.Equal("awacode.go.debugTest", lenses[1].Command!.Id);
        Assert.Equal("🐞 Debug Test", lenses[1].Command!.Title);
        Assert.Equal("TestAdd", lenses[1].Command!.Arguments![1]!.GetValue<string>());

        // BenchmarkAdd
        Assert.Equal("▶ Run Benchmark", lenses[2].Command!.Title);
        Assert.Equal("BenchmarkAdd", lenses[2].Command!.Arguments![1]!.GetValue<string>());
        Assert.Equal("benchmark", lenses[2].Command!.Arguments![2]!.GetValue<string>());
        Assert.Equal("🐞 Debug Benchmark", lenses[3].Command!.Title);

        // FuzzParse
        Assert.Equal("▶ Run Fuzz", lenses[4].Command!.Title);
        Assert.Equal("FuzzParse", lenses[4].Command!.Arguments![1]!.GetValue<string>());
        Assert.Equal("fuzz", lenses[4].Command!.Arguments![2]!.GetValue<string>());

        // ExampleAdd
        Assert.Equal("▶ Run Example", lenses[6].Command!.Title);
        Assert.Equal("ExampleAdd", lenses[6].Command!.Arguments![1]!.GetValue<string>());
        Assert.Equal("example", lenses[6].Command!.Arguments![2]!.GetValue<string>());
    }

    [Fact]
    public async Task DebugTestLaunchesAwaDelveWithTestModeAndRunArg()
    {
        using var temp = new TempDir("awa-go-dbg-");
        temp.Write("go.mod", "module example.com/demo\n\ngo 1.22\n");
        string testPath = temp.Write("pkg/calc_test.go", "package pkg\n\nimport \"testing\"\n\nfunc TestSum(t *testing.T) {}\n");
        string fakeDlv = temp.Write("gopath/bin/dlv", "#!/bin/sh\necho dlv\n");

        var env = GoDoctorAndDebugTests.EmptyEnvironment(temp.Path) with
        {
            Gopath = Path.Join(temp.Path, "gopath"),
        };
        var host = new FakeGoPlatform(full: true, temp.Path);
        using var core = await GoExtensionCore.ActivateAsync(host, env, CancellationToken.None);

        var res = await host.ExecuteAsync("awacode.go.debugTest", testPath, "TestSum");
        Assert.True(res!["ok"]!.GetValue<bool>());
        Assert.Single(host.StartedDebugConfigurations);

        var cfg = host.StartedDebugConfigurations[0];
        Assert.Equal("awa-delve", cfg["type"]!.GetValue<string>());
        Assert.Equal("launch", cfg["request"]!.GetValue<string>());
        Assert.Equal("test", cfg["mode"]!.GetValue<string>());
        Assert.Equal(Path.Join(temp.Path, "pkg"), cfg["program"]!.GetValue<string>());
        Assert.Equal(["-test.run", "^TestSum$"], cfg["args"]!.AsArray().Select(a => a!.GetValue<string>()));
        Assert.Equal(fakeDlv, cfg["dlvToolPath"]!.GetValue<string>());
    }

    [Fact]
    public async Task ExplorerTreeListsModulesPackagesAndTestsAndSupportsRefreshAndNodeActions()
    {
        using var temp = new TempDir("awa-go-tree-");
        temp.Write("go.mod", "module example.com/explorer\n\ngo 1.23\n");
        temp.Write("main.go", "package main\nfunc main() {}\n");
        string testPath = temp.Write("pkg/math_test.go", """
            package pkg

            import "testing"

            func TestMultiply(t *testing.T) {}
            func BenchmarkMultiply(b *testing.B) {}
            """);

        var host = new FakeGoPlatform(full: true, temp.Path);
        using var core = await GoExtensionCore.ActivateAsync(host, GoDoctorAndDebugTests.EmptyEnvironment(temp.Path), CancellationToken.None);

        Assert.True(host.TreeViews.ContainsKey(GoExplorerProvider.ViewId));
        Assert.Single(host.CodeLensProviders);
        Assert.Equal("go", host.CodeLensProviders[0].Selector[0].Language);

        var roots = await core.Explorer.GetRootsAsync(CancellationToken.None);
        var modNode = Assert.Single(roots);
        Assert.Equal("example.com/explorer", modNode.Label);
        Assert.Equal("goModule", modNode.ContextValue);
        Assert.Equal("go 1.23", modNode.Description);

        var packages = await core.Explorer.GetChildrenAsync(modNode, CancellationToken.None);
        Assert.Equal(2, packages.Count);
        Assert.Equal(".", packages[0].Label);
        Assert.Equal("./pkg", packages[1].Label);
        Assert.Equal("goPackage", packages[1].ContextValue);

        var tests = await core.Explorer.GetChildrenAsync(packages[1], CancellationToken.None);
        Assert.Equal(2, tests.Count);
        Assert.Equal(["TestMultiply", "BenchmarkMultiply"], tests.Select(t => t.Label));
        Assert.All(tests, t => Assert.Equal("goTest", t.ContextValue));

        // TreeItem has openItem click command.
        var treeItem = core.Explorer.GetTreeItem(tests[0]);
        Assert.Equal("awacode.go.explorer.openItem", treeItem.Command!.Id);
        Assert.Equal(testPath, treeItem.Command.Arguments![0]!.GetValue<string>());

        // Inline view/item/context invocation with handle `id:<nodeId>` works for debugTest and openItem.
        var dbgRes = await host.ExecuteAsync("awacode.go.debugTest", new JsonObject { ["handle"] = "id:" + tests[0].Id });
        Assert.True(dbgRes!["ok"]!.GetValue<bool>());
        Assert.Equal("TestMultiply", dbgRes["testName"]!.GetValue<string>());

        var openRes = await host.ExecuteAsync("awacode.go.explorer.openItem", new JsonObject { ["handle"] = "id:" + tests[0].Id });
        Assert.True(openRes!["ok"]!.GetValue<bool>());
        Assert.Equal(testPath, host.ActiveEditor!.Document.FileName);

        // Refresh picks up newly written tests.
        File.AppendAllText(testPath, "\nfunc TestDivide(t *testing.T) {}\n");
        var refreshRes = await host.ExecuteAsync("awacode.go.explorer.refresh");
        Assert.True(refreshRes!["ok"]!.GetValue<bool>());
        var refreshedRoots = await core.Explorer.GetRootsAsync(CancellationToken.None);
        var refreshedPackages = await core.Explorer.GetChildrenAsync(refreshedRoots[0], CancellationToken.None);
        var refreshedTests = await core.Explorer.GetChildrenAsync(refreshedPackages[1], CancellationToken.None);
        Assert.Equal(3, refreshedTests.Count);
        Assert.Contains(refreshedTests, t => t.Label == "TestDivide");
    }

    [Fact]
    public async Task GoplsLspAutoRegistersWhenTrustedReactsToTrustAndConfigAndDisposesCleanly()
    {
        using var temp = new TempDir("awa-go-lsp-");
        string goplsOne = temp.Write("pathbin/gopls", "#!/bin/sh\necho gopls\n");
        string goplsTwo = temp.Write("custom/gopls-v2", "#!/bin/sh\necho gopls2\n");
        var env = GoDoctorAndDebugTests.EmptyEnvironment(temp.Path) with
        {
            PathVariable = Path.Join(temp.Path, "pathbin"),
        };

        // 1. Starts untrusted: gopls must NOT register yet.
        var host = new FakeGoPlatform(full: true, temp.Path, trusted: false);
        using (var core = await GoExtensionCore.ActivateAsync(host, env, CancellationToken.None))
        {
            Assert.False(core.LanguageServer.Registered);
            Assert.Empty(host.LanguageServerRegistrations);

            // 2. Granting workspace trust registers gopls for go, gomod, gosum.
            host.GrantTrust();
            for (int i = 0; i < 100 && !core.LanguageServer.Registered; i++)
                await Task.Delay(20);

            Assert.True(core.LanguageServer.Registered);
            var reg = Assert.Single(host.LanguageServerRegistrations);
            Assert.Equal("gopls", reg.Options.Id);
            Assert.Equal(["go", "gomod", "gosum"], reg.Options.Languages);
            Assert.Equal(goplsOne, reg.Options.Command);
            Assert.Equal(["serve"], reg.Options.Args);
            Assert.False(reg.Disposed);

            // 3. Updating awacode.go.goplsPath via ConfigurationChanged disposes old and registers new binary.
            host.SetConfig("awacode.go.goplsPath", JsonValue.Create(goplsTwo));
            for (int i = 0; i < 100 && core.LanguageServer.CurrentPath != goplsTwo; i++)
                await Task.Delay(20);

            Assert.Equal(2, host.LanguageServerRegistrations.Count);
            Assert.True(host.LanguageServerRegistrations[0].Disposed);
            Assert.Equal(goplsTwo, host.LanguageServerRegistrations[1].Options.Command);
            Assert.False(host.LanguageServerRegistrations[1].Disposed);
        }

        // 4. Disposing GoExtensionCore disposes the active LSP registration cleanly.
        Assert.All(host.LanguageServerRegistrations, r => Assert.True(r.Disposed));
    }
}
