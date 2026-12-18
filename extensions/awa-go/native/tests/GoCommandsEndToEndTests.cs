using System.Text.Json.Nodes;

namespace AwaGo.Tests;

// Port of awa-go.test.mjs test 5 ("Dual-host activation & all 12 awacode.go commands end-to-end") with the real Go
// toolchain, plus argument / error-path coverage of the command handlers.
public sealed class GoCommandsEndToEndTests
{
    private const string MainSource =
        "package main\n\nimport \"fmt\"\n\ntype Greeting struct {\n\tUserID int\n\tTitle  string\n}\n\n" +
        "func Add(a, b int) int { return a + b }\n\nfunc main() {\n\tfmt.Println(\"awa-go-ok\", Add(2, 3))\n}\n";

    private const string TestSource =
        "package main\n\nimport \"testing\"\n\nfunc TestAdd(t *testing.T) {\n\tif got := Add(2, 3); got != 5 {\n\t\tt.Fatalf(\"got %d, want 5\", got)\n\t}\n}\n";

    private static TempDir CreateModule()
    {
        var temp = new TempDir("awa-go-e2e-");
        temp.Write("go.mod", "module example.com/awademo\n\ngo 1.22\n");
        temp.Write("main.go", MainSource);
        temp.Write("main_test.go", TestSource);
        return temp;
    }

    private static bool Bool(JsonNode? node, string key) => node![key]!.GetValue<bool>();

    private static string Str(JsonNode? node, string key) => node![key]!.GetValue<string>();

    [Fact]
    public async Task StrictMinimalHostRunsAllTwelveCommands()
    {
        using var temp = CreateModule();
        string mainPath = Path.Join(temp.Path, "main.go");
        string testPath = Path.Join(temp.Path, "main_test.go");

        // A. strict-minimal host (all optional UI RPCs throw)
        var host = new FakeGoPlatform(full: false, temp.Path);
        using var core = await GoExtensionCore.ActivateAsync(host, cancellation: CancellationToken.None);

        Assert.Equal("0.3.0", GoExtensionCore.Version);
        Assert.Equal(16, GoExtensionCore.RegisteredCommands.Count);
        Assert.Equal(16, host.Commands.Count);
        Assert.Equal(GoExtensionCore.RegisteredCommands.Order(StringComparer.Ordinal), host.Commands.Keys.Order(StringComparer.Ordinal));
        Assert.False(core.Host.Capabilities.StatusBar);
        Assert.False(core.Host.Capabilities.DebugProvider);
        Assert.False(core.Host.Capabilities.OutputChannel);
        Assert.Contains(core.Host.Logs, l => l.StartsWith("[AwA Go] Activated awacode.go v0.3.0 (16 commands, 1 module(s), capabilities={\"outputChannel\":false", StringComparison.Ordinal));

        // Inspect module
        var modRes = await host.ExecuteAsync("awacode.go.inspectModule");
        Assert.True(Bool(modRes, "ok"));
        Assert.Equal("example.com/awademo", Str(modRes!["snapshot"]!["primaryModule"], "modulePath"));
        Assert.Equal("module example.com/awademo [go.mod] — go 1.22 · requires: 0 direct, 0 indirect · replaces: 0 · excludes: 0", modRes["summaryLines"]![0]!.GetValue<string>());

        // Add struct tags on the active document
        var mainDoc = host.MakeDocument(mainPath, MainSource);
        host.SetActiveDocument(mainDoc, 5);
        var tagRes = await host.ExecuteAsync("awacode.go.addStructTags");
        Assert.True(Bool(tagRes, "ok"));
        Assert.True(Bool(tagRes, "changed"));
        Assert.Equal(2, tagRes!["updatedFields"]!.GetValue<int>());
        Assert.Contains("`json:\"user_id\"`", mainDoc.Text);
        Assert.Equal(["ok", "changed", "text", "updatedFields", "structsUpdated", "fields"], tagRes.AsObject().Select(p => p.Key));
        Assert.Equal(1, host.AppliedEditCount);
        Assert.Contains(core.Host.Logs, l => l == "[AwA Go] [INFO] Added 2 `json` struct tag(s) across Greeting.");

        // Generate launch.json
        var launchRes = await host.ExecuteAsync("awacode.go.generateLaunchJson", temp.Path);
        Assert.True(Bool(launchRes, "ok"));
        Assert.False(Bool(launchRes, "merged"));
        Assert.Equal(3, launchRes!["addedCount"]!.GetValue<int>());
        string launchPath = Path.Join(temp.Path, ".vscode", "launch.json");
        Assert.True(File.Exists(launchPath));
        var parsedLaunch = JsonNode.Parse(File.ReadAllText(launchPath))!;
        Assert.Equal(3, parsedLaunch["configurations"]!.AsArray().Count);
        Assert.Equal("awa-delve", Str(parsedLaunch["configurations"]![0], "type"));
        Assert.Equal("Go: Launch awademo (Delve)", Str(parsedLaunch["configurations"]![0], "name"));
        Assert.Equal(launchPath, host.ActiveEditor?.Document.FileName); // openAndShowFile

        // Doctor
        var doctorRes = await host.ExecuteAsync("awacode.go.doctor");
        Assert.Equal("example.com/awademo", Str(doctorRes!["workspace"], "primaryModule"));
        bool goAvailable = doctorRes["tooling"]!["go"]!["available"]!.GetValue<bool>();

        // Format file (real gofmt)
        var messyDoc = host.MakeDocument(Path.Join(temp.Path, "fmt_check.go"), "package main\nfunc   foo( ) int{return 1}\n");
        host.SetActiveDocument(messyDoc);
        var fmtRes = await host.ExecuteAsync("awacode.go.formatFile");

        // Remaining toolchain commands
        var testDoc = host.MakeDocument(testPath, TestSource);
        host.SetActiveDocument(testDoc, 5);
        var testCursorRes = await host.ExecuteAsync("awacode.go.testAtCursor");
        var testPkgRes = await host.ExecuteAsync("awacode.go.testPackage", temp.Path);
        var testAllRes = await host.ExecuteAsync("awacode.go.testAll", temp.Path);
        var vetRes = await host.ExecuteAsync("awacode.go.vet", temp.Path);
        var buildRes = await host.ExecuteAsync("awacode.go.build", temp.Path);
        var runRes = await host.ExecuteAsync("awacode.go.run", temp.Path);
        var tidyRes = await host.ExecuteAsync("awacode.go.modTidy", temp.Path);

        Assert.True(goAvailable, "These parity tests need the Go toolchain installed.");
        Assert.True(Bool(fmtRes, "ok"));
        Assert.True(Bool(fmtRes, "changed"));
        Assert.Equal("package main\n\nfunc foo() int { return 1 }\n", messyDoc.Text);
        Assert.True(Bool(testCursorRes, "ok"), testCursorRes?.ToJsonString());
        Assert.Equal("TestAdd", Str(testCursorRes, "testName"));
        Assert.Equal("test", Str(testCursorRes, "kind"));
        Assert.Equal("^TestAdd$", Str(testCursorRes, "pattern"));
        Assert.Null(testCursorRes!["subtestName"]);
        Assert.EndsWith(" test -v -timeout 30s -run ^TestAdd$ .", Str(testCursorRes, "command"));
        Assert.Equal(["ok", "command", "exitCode", "stdout", "stderr", "cwd", "testName", "subtestName", "kind", "pattern"], testCursorRes.AsObject().Select(p => p.Key));
        Assert.True(Bool(testPkgRes, "ok"), testPkgRes?.ToJsonString());
        Assert.Equal(temp.Path, Str(testPkgRes, "cwd"));
        Assert.True(Bool(testAllRes, "ok"), testAllRes?.ToJsonString());
        Assert.Contains("--- PASS: TestAdd", Str(testAllRes, "stdout"));
        Assert.True(Bool(vetRes, "ok"), vetRes?.ToJsonString());
        Assert.True(Bool(buildRes, "ok"), buildRes?.ToJsonString());
        Assert.True(Bool(runRes, "ok"), runRes?.ToJsonString());
        Assert.Matches("awa-go-ok 5", Str(runRes, "stdout"));
        Assert.True(Bool(tidyRes, "ok"), tidyRes?.ToJsonString());
        Assert.Equal(["ok", "command", "exitCode", "stdout", "stderr", "cwd"], tidyRes!.AsObject().Select(p => p.Key));
        Assert.Contains(core.Host.Logs, l => l == "[AwA Go] [INFO] go vet passed with zero issues.");
    }

    [Fact]
    public async Task FullHostRegistersStatusBarDebugProviderAndOutputChannel()
    {
        using var temp = CreateModule();
        var host = new FakeGoPlatform(full: true, temp.Path);
        using (var core = await GoExtensionCore.ActivateAsync(host, cancellation: CancellationToken.None))
        {
            Assert.True(core.Host.Capabilities.StatusBar);
            Assert.True(core.Host.Capabilities.DebugProvider);
            Assert.True(core.Host.Capabilities.OutputChannel);
            Assert.Equal(2, host.StatusBarItems.Count);
            Assert.Matches(@"Go 1\.22 \(awademo\)", core.StatusBar.GetSnapshot().ModuleText);
            Assert.Equal(new GoStatusBarSnapshot(2, "Go 1.22 (awademo)", "Go Doctor", "unknown"), core.StatusBar.GetSnapshot());
            var moduleItem = host.StatusBarItems[0];
            Assert.Equal("module", moduleItem.Id);
            Assert.Equal(98, moduleItem.Priority);
            Assert.Equal("awacode.go.inspectModule", moduleItem.Command);
            Assert.Equal("查看 Go 模块与 go.mod 信息 (Inspect Go Module)", moduleItem.Tooltip);
            Assert.True(moduleItem.Visible);
            Assert.Null(host.StatusBarItems[1].BackgroundColor);
            Assert.Equal("AwA Go", host.OutputChannels.Single().Name);
            Assert.Contains(host.OutputChannels[0].Lines, l => l.Contains("capabilities={\"outputChannel\":true,\"statusBar\":true,\"debugProvider\":true}", StringComparison.Ordinal));

            // Configuration changes re-scan the workspace and refresh the status bar.
            File.WriteAllText(Path.Join(temp.Path, "go.mod"), "module example.com/renamed\n\ngo 1.23\n");
            host.SetConfig("awacode.go.test.race", JsonValue.Create(true));
            for (int i = 0; i < 100 && core.StatusBar.GetSnapshot().ModuleText != "Go 1.23 (renamed)"; i++)
                await Task.Delay(20);
            Assert.Equal("Go 1.23 (renamed)", core.StatusBar.GetSnapshot().ModuleText);
            Assert.True(core.Host.GetSettings().TestRace);
        }

        // deactivate disposes every registration
        Assert.Empty(host.Commands);
        Assert.Empty(host.DebugProviders);
        Assert.All(host.StatusBarItems, i => Assert.False(i.Visible));
        Assert.True(host.OutputChannels[0].Disposed);
    }

    [Fact]
    public async Task MissingGoAndNoDocumentPaths()
    {
        using var temp = CreateModule();
        var host = new FakeGoPlatform(full: true, temp.Path);
        using var core = await GoExtensionCore.ActivateAsync(host, GoDoctorAndDebugTests.EmptyEnvironment(temp.Path), CancellationToken.None);

        var testAll = await host.ExecuteAsync("awacode.go.testAll");
        Assert.Equal("""{"ok":false,"command":"go test ./...","exitCode":1,"stdout":"","stderr":"go binary not found","cwd":"__CWD__","reason":"missing-go"}""".Replace("__CWD__", temp.Path, StringComparison.Ordinal),
            testAll!.ToJsonString());
        Assert.Equal((NotifyLevel.Error, "Go toolchain (`go`) not found. Run Go Doctor for details."), host.Messages[^1]);
        Assert.Equal("missing-go", Str(await host.ExecuteAsync("awacode.go.build"), "reason"));
        Assert.Equal("missing-go", Str(await host.ExecuteAsync("awacode.go.vet"), "reason"));
        Assert.Equal("missing-go", Str(await host.ExecuteAsync("awacode.go.modTidy"), "reason"));
        Assert.Equal("go run .", Str(await host.ExecuteAsync("awacode.go.run"), "command"));
        Assert.Equal("go test .", Str(await host.ExecuteAsync("awacode.go.testPackage"), "command"));

        // No active document
        Assert.Equal("""{"ok":false,"reason":"no-document"}""", (await host.ExecuteAsync("awacode.go.testAtCursor"))!.ToJsonString());
        Assert.Equal("""{"ok":false,"reason":"no-document"}""", (await host.ExecuteAsync("awacode.go.formatFile"))!.ToJsonString());
        Assert.Equal("""{"ok":false,"reason":"no-document"}""", (await host.ExecuteAsync("awacode.go.addStructTags"))!.ToJsonString());

        // Missing gofmt; test at cursor with go missing reports the command it would run.
        var testDoc = host.MakeDocument(Path.Join(temp.Path, "main_test.go"), TestSource);
        Assert.Equal("""{"ok":false,"reason":"missing-gofmt"}""", (await host.ExecuteAsync("awacode.go.formatFile", testDoc.Uri))!.ToJsonString());
        var cursor = await host.ExecuteAsync("awacode.go.testAtCursor", testDoc.FileName, 6);
        Assert.Equal("""{"ok":false,"reason":"missing-go","testName":"TestAdd","subtestName":null,"pattern":"^TestAdd$","command":"go test -v -timeout 30s -run ^TestAdd$ ."}""",
            cursor!.ToJsonString());
        Assert.Equal("""{"ok":false,"reason":"no-test-at-cursor","line":1}""", (await host.ExecuteAsync("awacode.go.testAtCursor", testDoc.FileName, 1))!.ToJsonString());
        Assert.Equal((NotifyLevel.Warning, "No Go Test/Benchmark/Fuzz function found enclosing line 2."), host.Messages[^1]);
    }

    [Fact]
    public async Task NoWorkspaceResults()
    {
        var host = new FakeGoPlatform(full: true);
        using var core = await GoExtensionCore.ActivateAsync(host, cancellation: CancellationToken.None);
        Assert.Equal("""{"ok":false,"reason":"no-workspace"}""", (await host.ExecuteAsync("awacode.go.generateLaunchJson"))!.ToJsonString());
        var inspect = await host.ExecuteAsync("awacode.go.inspectModule");
        Assert.False(Bool(inspect, "ok"));
        Assert.Equal((NotifyLevel.Info, "No go.mod / go.work found in workspace."), host.Messages[^1]);
        if ((await GoDetector.DetectGoAsync(null, probeVersion: false, cancellation: CancellationToken.None)).Available)
        {
            Assert.Equal("""{"ok":false,"command":"go test ./...","exitCode":1,"stdout":"","stderr":"no workspace","cwd":"","reason":"no-workspace"}""",
                (await host.ExecuteAsync("awacode.go.testAll"))!.ToJsonString());
            Assert.Equal("no-target", Str(await host.ExecuteAsync("awacode.go.run"), "reason"));
        }
    }

    [Fact]
    public async Task AddStructTagsArgumentsAndLaunchJsonMerge()
    {
        using var temp = CreateModule();
        var host = new FakeGoPlatform(full: true, temp.Path, new Dictionary<string, JsonNode?>
        {
            ["awacode.go.structTags.defaultStyle"] = "camelCase",
        });
        using var core = await GoExtensionCore.ActivateAsync(host, cancellation: CancellationToken.None);

        // Target by path (opened on demand), options object as the second argument overriding the default style.
        string mainPath = Path.Join(temp.Path, "main.go");
        var res = await host.ExecuteAsync("awacode.go.addStructTags", mainPath, new JsonObject { ["tagKey"] = "yaml", ["omitempty"] = true });
        Assert.True(Bool(res, "changed"));
        var doc = (FakeDocument)host.TextDocuments.Single(d => d.FileName == mainPath);
        Assert.Contains("\tUserID int `yaml:\"userId,omitempty\"`", doc.Text);
        Assert.Equal((NotifyLevel.Info, "Added 2 `yaml` struct tag(s) across Greeting."), host.Messages[^1]);

        // Options object as the only argument acts on the active editor; style override; nothing left to do → unchanged.
        host.SetActiveDocument(doc, 0);
        var again = await host.ExecuteAsync("awacode.go.addStructTags", new JsonObject { ["tagKey"] = "yaml", ["style"] = "snake_case" });
        Assert.False(Bool(again, "changed"));
        Assert.Equal((NotifyLevel.Info, "No untagged exported struct fields needed updates."), host.Messages[^1]);

        // launch.json merge keeps user configurations and does not duplicate ours.
        string launchPath = temp.Write(".vscode/launch.json", """{ "configurations": [ { "name": "Go: Attach Remote Delve", "type": "awa-delve", "request": "attach" }, { "name": "Mine", "type": "node" } ], "extra": 1 }""");
        var merged = await host.ExecuteAsync("awacode.go.generateLaunchJson");
        Assert.True(Bool(merged, "merged"));
        Assert.Equal(2, merged!["addedCount"]!.GetValue<int>());
        Assert.Equal(["Go: Attach Remote Delve", "Mine", "Go: Launch awademo (Delve)", "Go: Debug Current Test Package (Delve)"],
            merged["configurations"]!.AsArray().Select(c => Str(c, "name")));
        string written = File.ReadAllText(launchPath);
        Assert.StartsWith("{\n  \"configurations\": [\n    {\n      \"name\": \"Go: Attach Remote Delve\",", written);
        Assert.EndsWith("  \"extra\": 1,\n  \"version\": \"0.2.0\"\n}\n", written);
        Assert.Contains("\"program\": \"${fileDirname}\"", written);

        // JSONC (comments and trailing commas) is accepted and merged.
        File.WriteAllText(launchPath, "{\n  // user comment\n  \"configurations\": [\n    { \"name\": \"JsoncMine\", \"type\": \"node\", },\n  ],\n}\n");
        var jsoncMerged = await host.ExecuteAsync("awacode.go.generateLaunchJson", temp.Path + "/");
        Assert.True(Bool(jsoncMerged, "ok"));
        Assert.True(Bool(jsoncMerged, "merged"));
        Assert.Equal(3, jsoncMerged!["addedCount"]!.GetValue<int>());
        Assert.Equal("JsoncMine", Str(jsoncMerged["configurations"]![0], "name"));

        // Malformed non-empty launch.json aborts without overwriting the user's file.
        const string brokenLaunch = "{ \"configurations\": [ broken";
        File.WriteAllText(launchPath, brokenLaunch);
        var failed = await host.ExecuteAsync("awacode.go.generateLaunchJson", temp.Path + "/");
        Assert.False(Bool(failed, "ok"));
        Assert.Equal("invalid-launch-json", Str(failed, "reason"));
        Assert.Equal(brokenLaunch, File.ReadAllText(launchPath));
        Assert.Equal(NotifyLevel.Error, host.Messages[^1].Level);
    }

    [Fact]
    public async Task SettingsAndTestArguments()
    {
        var host = new FakeGoPlatform(full: true, null, new Dictionary<string, JsonNode?>
        {
            ["awacode.go.test.flags"] = new JsonArray("-v", "", "-count=1", "-v", 3),
            ["awacode.go.test.timeout"] = "",
            ["awacode.go.lint.tool"] = "bogus",
            ["awacode.go.format.tool"] = "goimports",
            ["awacode.go.gopls.staticcheck"] = 0,
            ["awacode.go.goPath"] = "/opt/go/bin/go",
        });
        host.WorkspaceState["awacode.go.override.test.race"] = true;
        host.GlobalState["awacode.go.override.goPath"] = "/state/go";
        using var core = await GoExtensionCore.ActivateAsync(host, cancellation: CancellationToken.None);

        var settings = core.Host.GetSettings();
        Assert.Equal(["-v", "-count=1", "-v"], settings.TestFlags);
        Assert.Equal("30s", settings.TestTimeout);
        Assert.Equal("go-vet", settings.LintTool);
        Assert.Equal("goimports", settings.FormatTool);
        Assert.False(settings.GoplsStaticcheck);
        Assert.True(settings.GoplsUsePlaceholders);
        Assert.True(settings.TestRace);
        Assert.Equal("/state/go", settings.GoPath);
        Assert.Equal("snake_case", settings.StructTagsDefaultStyle);

        Assert.Equal(["test", "-v", "-count=1", "-race", "-timeout", "30s", "-run", "^X$", "."],
            GoCommands.BuildTestArgs(settings, ".", ["-run", "^X$"]));
        Assert.Equal(["test", "-timeout", "./..."], GoCommands.BuildTestArgs(new GoExtensionSettings { TestFlags = ["-timeout"], TestTimeout = "5s" }, "./..."));
        Assert.Equal(["test", "./..."], GoCommands.BuildTestArgs(new GoExtensionSettings { TestFlags = [], TestTimeout = "" }, "./..."));

        Assert.Equal(new Dictionary<string, string> { ["GOROOT"] = "/r", ["GOPATH"] = "/p" }, GoCommands.BuildGoEnv(new GoExtensionSettings { Goroot = "/r", Gopath = "/p" }));
        Assert.Empty(GoCommands.BuildGoEnv(new GoExtensionSettings()));
    }

    [Fact]
    public async Task ProcessRunnerFeedsStdinBoundsTimeoutsAndKillsTheTree()
    {
        if (OperatingSystem.IsWindows()) return;
        var cat = await ProcessRunner.RunAsync("/bin/cat", [], null, TimeSpan.FromSeconds(10), input: "hello\nworld", cancellation: CancellationToken.None);
        Assert.True(cat.Ok);
        Assert.Equal("hello\nworld", cat.Stdout);

        // stdin is never inherited: cat without input sees EOF immediately.
        var empty = await ProcessRunner.RunAsync("/bin/cat", [], null, TimeSpan.FromSeconds(10), cancellation: CancellationToken.None);
        Assert.True(empty.Ok);
        Assert.Equal("", empty.Stdout);

        var missing = await ProcessRunner.RunAsync("/nonexistent/awa-go-tool", [], null, TimeSpan.FromSeconds(5), cancellation: CancellationToken.None);
        Assert.False(missing.Started);
        Assert.False(missing.Ok);
        var missingGo = await GoCommands.RunGoSubprocessAsync("/nonexistent/go", ["version"], "/", new GoExtensionSettings(), cancellation: CancellationToken.None);
        Assert.Equal(1, missingGo.ExitCode);
        Assert.NotEmpty(missingGo.Stderr);
        Assert.Equal("/nonexistent/go version", missingGo.Command);

        // Timeout kills the whole tree (the backgrounded grandchild too).
        var started = DateTime.UtcNow;
        var slow = await ProcessRunner.RunAsync("/bin/sh", ["-c", "sleep 30 & echo $!; wait"], null, TimeSpan.FromMilliseconds(500), cancellation: CancellationToken.None);
        Assert.True(slow.TimedOut);
        Assert.False(slow.Ok);
        Assert.Null(slow.ExitCode);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(15));
        int grandchild = int.Parse(slow.Stdout.Trim(), System.Globalization.CultureInfo.InvariantCulture);
        await AssertProcessGoneAsync(grandchild);

        // Cancellation also kills and surfaces as OperationCanceledException.
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProcessRunner.RunAsync("/bin/sleep", ["30"], null, TimeSpan.FromSeconds(60), cancellation: cts.Token));

        // Output is bounded.
        var big = await ProcessRunner.RunAsync("/bin/sh", ["-c", "head -c 9000000 /dev/zero | tr '\\0' a"], null, TimeSpan.FromSeconds(30), cancellation: CancellationToken.None);
        Assert.True(big.Ok);
        Assert.Equal(ProcessRunner.MaxCapturedChars, big.Stdout.Length);
    }

    private static async Task AssertProcessGoneAsync(int pid)
    {
        for (int i = 0; i < 50; i++)
        {
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById(pid);
                if (p.HasExited) return;
            }
            catch (ArgumentException)
            {
                return;
            }
            await Task.Delay(100);
        }
        Assert.Fail($"Process {pid} outlived its parent's timeout.");
    }
}
