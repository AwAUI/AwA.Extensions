using System.Text.Json;
using System.Text.Json.Nodes;
using AwaRust;
using static AwaRust.Tests.FakeRustHost;

namespace AwaRust.Tests;

// Port of test 5 of test/awa-rust.test.mjs (dual-host activation & all 12 awacode.rust commands end-to-end, with the
// real cargo / rustc / rustfmt / clippy toolchain when installed) plus command argument and settings semantics.
public sealed class CommandsEndToEndTests
{
    private const string MainRsSrc = """
        struct Point {
            x: i32,
            y: i32,
        }

        fn add(a: i32, b: i32) -> i32 {
            a + b
        }

        fn main() {
            let p = Point { x: 2, y: 3 };
            println!("awa-rust-ok {}", add(p.x, p.y));
        }

        #[cfg(test)]
        mod tests {
            use super::*;

            #[test]
            fn test_add_works() {
                assert_eq!(add(2, 3), 5);
            }
        }

        """;

    private static TempDir CreateDemoCrate()
    {
        var temp = new TempDir("awa-rust-e2e-");
        temp.Write("Cargo.toml", "[package]\nname = \"awa_demo_rs\"\nversion = \"0.1.0\"\nedition = \"2021\"\n\n[dependencies]");
        temp.Write("src/main.rs", MainRsSrc.Replace("\r\n", "\n", StringComparison.Ordinal));
        return temp;
    }

    private static (FakeRustHost Host, RustStatusBarManager StatusBar, RustCommands Commands) Activate(string? root, bool strictMinimal)
    {
        var host = new FakeRustHost(root, strictMinimal);
        var statusBar = new RustStatusBarManager(host);
        var initial = CargoTomlParser.DiscoverCargoWorkspace(host.GetWorkspaceRoots(), CancellationToken.None);
        statusBar.UpdateFromWorkspace(initial);
        return (host, statusBar, new RustCommands(host, statusBar, initial));
    }

    private static async Task<JsonObject> Run(RustCommands commands, string id, params object?[] args) =>
        (JsonObject)(await commands.ExecuteAsync(id, Args(args), CancellationToken.None))!;

    private static bool Bool(JsonObject o, string key) => o[key]!.GetValue<bool>();
    private static string Str(JsonObject o, string key) => o[key]!.GetValue<string>();

    [Fact]
    public void RegisteredCommandsMatchThePackageManifest()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Join(dir, "package.json")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var pkg = JsonNode.Parse(File.ReadAllText(Path.Join(dir, "package.json")))!;
        var manifestCommands = pkg["contributes"]!["commands"]!.AsArray().Select(c => c!["command"]!.GetValue<string>()).ToList();
        Assert.Equal(manifestCommands, RustCommands.RegisteredCommands);
        Assert.Equal(12, RustCommands.RegisteredCommands.Count);
        var (_, _, commands) = Activate(null, strictMinimal: true);
        Assert.Equal(RustCommands.RegisteredCommands.Order(), commands.Handlers.Keys.Order());
        Assert.Equal(RustExtension.Version, pkg["version"]!.GetValue<string>());
    }

    [Fact]
    public async Task AllTwelveCommandsEndToEndOnStrictMinimalHost()
    {
        using var temp = CreateDemoCrate();
        string mainRsPath = Path.Join(temp.Path, "src", "main.rs");
        var (host, statusBar, commands) = Activate(temp.Path, strictMinimal: true);
        Assert.Equal(0, statusBar.GetSnapshot().AttachedCount);
        Assert.False(host.Capabilities.StatusBar);
        Assert.False(host.Capabilities.OutputChannel);

        // Inspect crate
        var crateRes = await Run(commands, "awacode.rust.inspectCrate");
        Assert.True(Bool(crateRes, "ok"));
        Assert.Equal("awa_demo_rs", crateRes["snapshot"]!["primaryCrate"]!["package"]!["name"]!.GetValue<string>());
        Assert.Equal($"crate awa_demo_rs@0.1.0 [Cargo.toml] — edition 2021 · deps: 0, dev-deps: 0, features: 0", crateRes["summaryLines"]![0]!.GetValue<string>());
        Assert.Contains("[AwA Rust] [INFO] Cargo Crate: awa_demo_rs@0.1.0 (edition 2021, 0 deps)", host.Logs);

        // Derive common traits
        var mainDoc = host.MakeDocument(mainRsPath, File.ReadAllText(mainRsPath));
        host.SetActiveDocument(mainDoc, 1);
        var deriveRes = await Run(commands, "awacode.rust.deriveCommon");
        Assert.True(Bool(deriveRes, "ok"));
        Assert.True(Bool(deriveRes, "changed"));
        Assert.Equal("Point", Str(deriveRes, "targetName"));
        Assert.Contains("#[derive(Debug, Clone, PartialEq, Eq)]", mainDoc.GetText());
        Assert.Equal(1, host.AppliedEditCount);
        Assert.Equal(["ok", "changed", "text", "targetName", "targetKind", "line", "merged", "addedTraits", "finalTraits"], deriveRes.Select(p => p.Key));

        // Expand macro hint on println! line (line shifted +1 after derive insertion -> line 12)
        var macroRes = await Run(commands, "awacode.rust.expandMacroHint", mainRsPath, 12);
        Assert.True(Bool(macroRes, "ok"));
        Assert.True(Bool(macroRes, "found"));
        Assert.Equal("println!", Str(macroRes, "name"));

        // Generate launch.json
        var launchRes = await Run(commands, "awacode.rust.generateLaunchJson", temp.Path);
        Assert.True(Bool(launchRes, "ok"));
        Assert.False(Bool(launchRes, "merged"));
        Assert.Equal(2, launchRes["addedCount"]!.GetValue<int>());
        string launchPath = Path.Join(temp.Path, ".vscode", "launch.json");
        Assert.True(File.Exists(launchPath));
        var parsedLaunch = JsonNode.Parse(File.ReadAllText(launchPath))!;
        Assert.Equal(2, parsedLaunch["configurations"]!.AsArray().Count);
        Assert.Equal("awa-lldb", parsedLaunch["configurations"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("Rust: Debug awa_demo_rs (LLDB)", parsedLaunch["configurations"]![0]!["name"]!.GetValue<string>());
        Assert.Equal([launchPath], host.OpenedFiles);

        // Doctor
        var doctorRes = await Run(commands, "awacode.rust.doctor");
        Assert.Equal("awa_demo_rs", doctorRes["workspace"]!["primaryCrate"]!.GetValue<string>());
        var tooling = doctorRes["tooling"]!;
        bool Has(string tool) => tooling[tool]!["available"]!.GetValue<bool>();

        // Format file (real rustfmt if available)
        var messyDoc = host.MakeDocument(Path.Join(temp.Path, "src", "messy.rs"), "fn   demo( ) -> i32{42}\n");
        host.SetActiveDocument(messyDoc);
        var fmtRes = await Run(commands, "awacode.rust.fmt");

        // Cargo commands (check, build, testAll, testAtCursor, clippy, run)
        host.SetActiveDocument(mainDoc, 21);
        var checkRes = await Run(commands, "awacode.rust.check", temp.Path);
        var buildRes = await Run(commands, "awacode.rust.build", temp.Path);
        var testAllRes = await Run(commands, "awacode.rust.testAll", temp.Path);
        var testCursorRes = await Run(commands, "awacode.rust.testAtCursor", mainRsPath, 21);
        var clippyRes = await Run(commands, "awacode.rust.clippy", temp.Path);
        var runRes = await Run(commands, "awacode.rust.run", temp.Path);

        if (Has("rustfmt"))
        {
            Assert.True(Bool(fmtRes, "ok"));
            Assert.True(Bool(fmtRes, "changed"));
            Assert.Equal("2021", Str(fmtRes, "edition"));
            Assert.Equal("fn demo() -> i32 {\n    42\n}\n", messyDoc.GetText());
        }
        if (Has("cargo") && Has("rustc"))
        {
            Assert.True(Bool(checkRes, "ok"), Str(checkRes, "stderr"));
            Assert.Equal(temp.Path, Str(checkRes, "cwd"));
            Assert.EndsWith(" check", Str(checkRes, "command"), StringComparison.Ordinal);
            Assert.True(Bool(buildRes, "ok"), Str(buildRes, "stderr"));
            Assert.True(Bool(testAllRes, "ok"), Str(testAllRes, "stderr"));
            Assert.EndsWith(" test -- --nocapture", Str(testAllRes, "command"), StringComparison.Ordinal);
            Assert.True(Bool(testCursorRes, "ok"), Str(testCursorRes, "stderr"));
            Assert.Equal("tests::test_add_works", Str(testCursorRes, "fullPath"));
            Assert.Equal("test_add_works", Str(testCursorRes, "testName"));
            Assert.False(Bool(testCursorRes, "isAsync"));
            Assert.Equal("#[test]", Str(testCursorRes, "attribute"));
            Assert.Contains("test tests::test_add_works ... ok", Str(testCursorRes, "stdout"));
            Assert.True(Bool(runRes, "ok"), Str(runRes, "stderr"));
            Assert.Matches("awa-rust-ok 5", Str(runRes, "stdout"));
            if (Has("clippy"))
                Assert.True(Bool(clippyRes, "ok"), Str(clippyRes, "stderr"));
            Assert.Contains(host.Logs, l => l.StartsWith("[AwA Rust] Running: ", StringComparison.Ordinal) && l.EndsWith($" run (cwd={temp.Path})", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal("missing-cargo", Str(checkRes, "reason"));
        }
    }

    [Fact]
    public async Task FullHostAttachesStatusBarItemsAndRendersCrateAndDoctorState()
    {
        using var temp = CreateDemoCrate();
        var (host, statusBar, commands) = Activate(temp.Path, strictMinimal: false);

        Assert.True(host.Capabilities.StatusBar);
        Assert.True(host.Capabilities.OutputChannel);
        Assert.Equal(2, host.CreatedStatusBarItems.Count);
        Assert.Matches(@"Rust 2021 \(awa_demo_rs\)", statusBar.GetSnapshot().CrateText);
        var crateItem = host.CreatedStatusBarItems[0];
        Assert.Equal(("crate", 98.0, "awacode.rust.inspectCrate", true), (crateItem.Id, crateItem.Priority, crateItem.Command, crateItem.Visible));
        Assert.Equal("查看 Cargo.toml Crate 与工作区信息 (Inspect Crate)", crateItem.Tooltip);
        var doctorItem = host.CreatedStatusBarItems[1];
        Assert.Equal(("doctor", 97.0, "awacode.rust.doctor", "Rust Doctor"), (doctorItem.Id, doctorItem.Priority, doctorItem.Command, doctorItem.Text));

        statusBar.UpdateFromDoctor(new RustDoctorReport("degraded", null!, null!, ["a", "b"], []));
        Assert.Equal("Rust Doctor ⚠ 2", doctorItem.Text);
        Assert.Equal("statusBarItem.warningBackground", doctorItem.BackgroundColor);
        statusBar.UpdateFromDoctor(new RustDoctorReport("missing-rustc", null!, null!, [], []));
        Assert.Equal(("Rust Doctor ⊗", "statusBarItem.errorBackground"), (doctorItem.Text, doctorItem.BackgroundColor));
        statusBar.UpdateFromDoctor(new RustDoctorReport("healthy", null!, null!, [], []));
        Assert.Equal(("Rust Doctor ✓", (string?)null), (doctorItem.Text, doctorItem.BackgroundColor));

        var ws = CargoTomlParser.ParseCargoToml("[workspace]\nmembers = [\"a\", \"b\"]", "/w/Cargo.toml");
        statusBar.UpdateFromWorkspace(new CargoWorkspaceSnapshot { Roots = ["/w"], Manifests = [ws], WorkspaceManifest = ws, PrimaryCrate = ws });
        Assert.Equal("Rust Workspace (2)", crateItem.Text);
        statusBar.UpdateFromWorkspace(CargoWorkspaceSnapshot.Empty);
        Assert.Equal("Rust", crateItem.Text);

        // inspectCrate refreshes the cached workspace and the status bar.
        await Run(commands, "awacode.rust.inspectCrate", temp.Path);
        Assert.Equal("Rust 2021 (awa_demo_rs)", crateItem.Text);
        Assert.Equal(new[] { "Cargo Crate: awa_demo_rs@0.1.0 (edition 2021, 0 deps)" }, host.Notifications.Select(n => n.Message));

        statusBar.Dispose();
        Assert.False(crateItem.Visible);
    }

    [Fact]
    public async Task CommandsReportMissingDocumentsTypesTestsAndWorkspace()
    {
        var (host, _, commands) = Activate(null, strictMinimal: false);

        foreach (string id in new[] { "awacode.rust.testAtCursor", "awacode.rust.deriveCommon", "awacode.rust.expandMacroHint" })
        {
            var res = await Run(commands, id);
            Assert.Equal("""{"ok":false,"reason":"no-document"}""", res.ToJsonString());
        }
        Assert.Equal("""{"ok":false,"reason":"no-workspace"}""", (await Run(commands, "awacode.rust.generateLaunchJson")).ToJsonString());

        var doc = host.MakeDocument("/virtual/lib.rs", "fn helper() {}\n#[test]\nfn t() {}\n");
        host.SetActiveDocument(doc, 0);
        var noTest = await Run(commands, "awacode.rust.testAtCursor");
        Assert.Equal("""{"ok":false,"reason":"no-test-at-cursor","line":0}""", noTest.ToJsonString());
        Assert.Contains(host.Notifications, n => n == (NotifyLevel.Warning, "No Rust #[test] / #[tokio::test] function found enclosing line 1."));

        var noType = await Run(commands, "awacode.rust.deriveCommon", null, 0);
        Assert.False(Bool(noType, "ok"));
        Assert.Equal("no-type-at-cursor", Str(noType, "reason"));
        Assert.Equal(["ok", "reason", "changed", "text", "targetName", "targetKind", "line", "merged", "addedTraits", "finalTraits"], noType.Select(p => p.Key));

        // No workspace and no Cargo.toml above the active document -> no cargo directory... unless cargo is missing.
        var orphan = await Run(commands, "awacode.rust.check");
        Assert.False(Bool(orphan, "ok"));
        Assert.Contains(Str(orphan, "reason"), new[] { "no-workspace", "missing-cargo" });
        Assert.Equal(1, orphan["exitCode"]!.GetValue<int>());
    }

    [Fact]
    public async Task DeriveUsesExplicitTraitsAndSettingsAndLaunchJsonMergesIdempotently()
    {
        using var temp = CreateDemoCrate();
        var (host, _, commands) = Activate(temp.Path, strictMinimal: false);
        host.SetConfig("awacode.rust.derive.defaultTraits", """["Hash", "", 3]""");
        var doc = host.MakeDocument(Path.Join(temp.Path, "src", "main.rs"), "struct A;\nstruct B;\n");

        var explicitTraits = await Run(commands, "awacode.rust.deriveCommon", doc.FileName, 0, new[] { "Copy", " ", "Clone" });
        Assert.Equal("#[derive(Copy, Clone)]\nstruct A;\nstruct B;\n", doc.GetText());
        Assert.Equal(["Copy", "Clone"], explicitTraits["finalTraits"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.Contains(host.Notifications, n => n.Message == "Inserted #[derive(Copy, Clone)] on struct A.");

        var fromSettings = await Run(commands, "awacode.rust.deriveCommon", doc.FileName, 2);
        Assert.Equal("#[derive(Copy, Clone)]\nstruct A;\n#[derive(Hash)]\nstruct B;\n", doc.GetText());
        Assert.Equal(["Hash"], fromSettings["addedTraits"]!.AsArray().Select(t => t!.GetValue<string>()));

        var unchanged = await Run(commands, "awacode.rust.deriveCommon", doc.FileName, 0, new[] { "Clone" });
        Assert.False(Bool(unchanged, "changed"));
        Assert.Contains(host.Notifications, n => n.Message == "struct A already derives Clone.");

        // launch.json: existing configurations and unknown properties are preserved; re-running adds nothing.
        string launchPath = temp.Write(".vscode/launch.json", """{"configurations":[{"name":"Mine","type":"node"}],"compounds":[]}""");
        var first = await Run(commands, "awacode.rust.generateLaunchJson", temp.Path);
        Assert.True(Bool(first, "merged"));
        Assert.Equal(2, first["addedCount"]!.GetValue<int>());
        var second = await Run(commands, "awacode.rust.generateLaunchJson", temp.Path);
        Assert.Equal(0, second["addedCount"]!.GetValue<int>());
        string written = File.ReadAllText(launchPath);
        Assert.StartsWith("{\n  \"configurations\": [\n    {\n      \"name\": \"Mine\",", written);
        Assert.EndsWith("}\n", written);
        var parsed = JsonNode.Parse(written)!.AsObject();
        Assert.Equal(["configurations", "compounds", "version"], parsed.Select(p => p.Key));
        Assert.Equal(3, parsed["configurations"]!.AsArray().Count);

        // JSONC (comments and trailing commas) is accepted and merged.
        File.WriteAllText(launchPath, "{\n  // comments are JSONC\n  \"configurations\": [\n    { \"name\": \"JsoncMine\", \"type\": \"node\", },\n  ],\n}\n");
        var jsoncMerged = await Run(commands, "awacode.rust.generateLaunchJson", temp.Path);
        Assert.True(Bool(jsoncMerged, "ok"));
        Assert.True(Bool(jsoncMerged, "merged"));
        Assert.Equal(2, jsoncMerged["addedCount"]!.GetValue<int>());
        Assert.Equal("JsoncMine", jsoncMerged["configurations"]![0]!["name"]!.GetValue<string>());

        // Malformed non-empty launch.json aborts without overwriting the user's file.
        const string brokenLaunch = "{ \"configurations\": [ broken";
        File.WriteAllText(launchPath, brokenLaunch);
        var failed = await Run(commands, "awacode.rust.generateLaunchJson", temp.Path);
        Assert.False(Bool(failed, "ok"));
        Assert.Equal("invalid-launch-json", Str(failed, "reason"));
        Assert.Equal(brokenLaunch, File.ReadAllText(launchPath));
        Assert.Equal(NotifyLevel.Error, host.Notifications[^1].Level);
    }

    [Fact]
    public async Task FmtReportsRustfmtFailuresAndHonoursEditionSetting()
    {
        using var temp = CreateDemoCrate();
        var (host, _, commands) = Activate(temp.Path, strictMinimal: false);
        var tooling = await RustDetector.DetectRustToolingAsync(host.GetSettings(), CancellationToken.None);
        if (!tooling.Rustfmt.Available)
            return;

        host.SetConfig("awacode.rust.rustfmt.edition", "\"2024\"");
        var good = host.MakeDocument(Path.Join(temp.Path, "src", "good.rs"), "fn main() {}\n");
        host.SetActiveDocument(good);
        var clean = await Run(commands, "awacode.rust.fmt");
        Assert.True(Bool(clean, "ok"));
        Assert.False(Bool(clean, "changed"));
        Assert.Equal("2024", Str(clean, "edition"));
        Assert.Equal(0, host.AppliedEditCount);
        Assert.Contains(host.Notifications, n => n.Message == "Rust file is already rustfmt-clean.");

        var broken = host.MakeDocument(Path.Join(temp.Path, "src", "broken.rs"), "fn main( {\n");
        var failed = await Run(commands, "awacode.rust.fmt", broken.FileName);
        Assert.False(Bool(failed, "ok"));
        Assert.NotEqual(0, failed["exitCode"]!.GetValue<int>());
        Assert.Contains(host.Notifications, n => n.Level == NotifyLevel.Error && n.Message.StartsWith("rustfmt failed: ", StringComparison.Ordinal));
        Assert.Equal("fn main( {\n", broken.GetText());
    }

    [Fact]
    public void SettingsFollowTheTsDefaultsAndCoercions()
    {
        var defaults = RustExtensionSettings.Read((_, _) => null);
        Assert.Equal("clippy", defaults.CheckCommand);
        Assert.Equal(["--all-targets"], defaults.ClippyExtraArgs);
        Assert.Equal(["--", "--nocapture"], defaults.TestExtraArgs);
        Assert.Equal(["Debug", "Clone", "PartialEq", "Eq"], defaults.DeriveDefaultTraits);
        Assert.Equal("auto", defaults.RustfmtEdition);
        Assert.Equal("skip_trivial", defaults.InlayHints.LifetimeElisionHints);
        Assert.True(defaults.InlayHints.TypeHints);
        Assert.False(defaults.AllFeatures);
        Assert.False(defaults.BuildRelease);

        var values = new Dictionary<string, string>
        {
            ["rustAnalyzer.check.command"] = "\"check\"",
            ["rustAnalyzer.inlayHints.lifetimeElisionHints"] = "\"bogus\"",
            ["rustfmt.edition"] = "\"2018\"",
            ["clippy.extraArgs"] = """["-D", "  ", 1, "warnings"]""",
            ["test.extraArgs"] = "\"not-an-array\"",
            ["derive.defaultTraits"] = "[]",
            ["rustAnalyzer.cargo.allFeatures"] = "1",
            ["rustAnalyzer.inlayHints.typeHints"] = "\"\"",
            ["build.release"] = "true",
            ["cargoPath"] = "\"/opt/cargo\"",
        };
        var scopes = new List<(string, SettingScope)>();
        var s = RustExtensionSettings.Read((key, scope) =>
        {
            scopes.Add((key, scope));
            if (!values.TryGetValue(key, out string? json)) return null;
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        });
        Assert.Equal("check", s.CheckCommand);
        Assert.Equal("skip_trivial", s.InlayHints.LifetimeElisionHints);
        Assert.Equal("auto", s.RustfmtEdition);
        Assert.Equal(["-D", "warnings"], s.ClippyExtraArgs);
        Assert.Equal(["--", "--nocapture"], s.TestExtraArgs);
        Assert.Equal(["Debug", "Clone", "PartialEq", "Eq"], s.DeriveDefaultTraits);
        Assert.True(s.AllFeatures);
        Assert.False(s.InlayHints.TypeHints);
        Assert.True(s.BuildRelease);
        Assert.Equal("/opt/cargo", s.CargoPath);
        Assert.Contains(("cargoPath", SettingScope.Global), scopes);
        Assert.Contains(("rustAnalyzer.path", SettingScope.Global), scopes);
        Assert.Contains(("build.release", SettingScope.Workspace), scopes);
    }

    [Fact]
    public async Task BuildReleaseFlagAndAllFeaturesShapeCargoArguments()
    {
        var (host, _, commands) = Activate(null, strictMinimal: false);
        // A cargo path that exists but is not executable keeps the test independent of the real toolchain.
        using var temp = new TempDir("awa-rust-args-");
        string fakeCargo = temp.Write("bin/cargo", "");
        temp.Write("Cargo.toml", "[package]\nname = \"x\"");
        host.SetConfig("awacode.rust.cargoPath", JsonValue.Create(fakeCargo).ToJsonString());
        host.SetConfig("awacode.rust.build.release", "true");
        host.SetConfig("awacode.rust.rustAnalyzer.cargo.allFeatures", "true");
        host.SetConfig("awacode.rust.clippy.extraArgs", """["--all-features", "--tests"]""");

        var release = await Run(commands, "awacode.rust.build", temp.Path);
        Assert.Equal($"{fakeCargo} build --all-features --release", Str(release, "command"));
        Assert.False(Bool(release, "ok"));
        Assert.Equal(1, release["exitCode"]!.GetValue<int>());
        Assert.Equal(temp.Path, Str(release, "cwd"));
        Assert.Equal(["ok", "command", "exitCode", "stdout", "stderr", "cwd"], release.Select(p => p.Key));

        var debug = await Run(commands, "awacode.rust.build", temp.Path, false);
        Assert.Equal($"{fakeCargo} build --all-features", Str(debug, "command"));

        var clippy = await Run(commands, "awacode.rust.clippy", temp.Path);
        Assert.Equal($"{fakeCargo} clippy --all-features --tests", Str(clippy, "command"));
        Assert.Contains(host.Notifications, n => n == (NotifyLevel.Warning, "cargo clippy reported issues (exit 1)."));

        var bin = await Run(commands, "awacode.rust.run", "no-such-bin");
        Assert.EndsWith(" run --bin no-such-bin", Str(bin, "command"), StringComparison.Ordinal);
    }
}
