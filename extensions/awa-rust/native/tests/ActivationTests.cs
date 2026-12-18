using System.Text.Json;
using System.Text.Json.Nodes;
using AwaRust;

namespace AwaRust.Tests;

// The real RustExtension driven through AwA.Code extension protocol v2 (in-process fake host): activation, command
// registration, status bar / output channel events, the awa-lldb debug type and argument passing.
public sealed class ActivationTests
{
    [Fact]
    public async Task ActivatesRegistersCommandsStatusBarAndDebugTypeThroughTheProtocol()
    {
        using var temp = new TempDir("awa-rust-activate-");
        temp.Write("Cargo.toml", "[package]\nname = \"awa_demo_rs\"\nversion = \"0.1.0\"\nedition = \"2021\"\n");
        string mainRs = temp.Write("src/main.rs", "fn main() {\n    println!(\"hi\");\n}\n");

        await using var harness = await NativeHostHarness.StartAsync(temp.Path);
        Assert.Equal(RustCommands.RegisteredCommands.Order(), harness.RegisteredCommands.Order());

        var debugTypes = harness.EventsNamed("debugTypesRegistered").Single().Params.GetProperty("debugTypes");
        Assert.Equal(["awa-lldb"], debugTypes.EnumerateArray().Select(e => e.GetString()));
        Assert.Contains(harness.EventsNamed("languageFeatureRegistered"), e => e.Params.GetProperty("kind").GetString() == "codeLens");
        Assert.Contains(harness.EventsNamed("ui/treeViewRegister"), e => e.Params.GetProperty("treeViewId").GetString() == RustExplorerProvider.ViewId);

        await NativeHostHarness.WaitUntilAsync(
            () => harness.EventsNamed("ui/statusBarSet").Any(e => e.Params.GetProperty("text").GetString() == "Rust 2021 (awa_demo_rs)"),
            "the crate status bar item shows the primary crate");
        var doctorItem = harness.EventsNamed("ui/statusBarSet").Last(e => e.Params.GetProperty("id").GetString() == "doctor").Params;
        Assert.Equal("awacode.rust.doctor", doctorItem.GetProperty("commandId").GetString());
        Assert.Equal("Rust Doctor", doctorItem.GetProperty("text").GetString());

        await NativeHostHarness.WaitUntilAsync(
            () => harness.EventsNamed("ui/outputChannelUpdate").Any(e =>
                e.Params.GetProperty("content").ValueKind == JsonValueKind.String &&
                e.Params.GetProperty("content").GetString()!.Contains(
                    $"Activated awacode.rust v0.3.0 ({RustCommands.RegisteredCommands.Count} commands, 1 Cargo.toml manifest(s), capabilities={{\"outputChannel\":true,\"statusBar\":true,\"debugProvider\":true}}) [native host].",
                    StringComparison.Ordinal)),
            "the activation line reaches the AwA Rust output channel");
        Assert.Equal("AwA Rust", harness.EventsNamed("ui/outputChannelUpdate").First().Params.GetProperty("label").GetString());

        var inspect = await harness.ExecuteCommandAsync("awacode.rust.inspectCrate");
        Assert.True(inspect.GetProperty("ok").GetBoolean());
        Assert.Equal("awa_demo_rs", inspect.GetProperty("snapshot").GetProperty("primaryCrate").GetProperty("package").GetProperty("name").GetString());

        // A path argument is opened through AwA.Code (openDocument callback) and the explicit line is honoured.
        var hint = await harness.ExecuteCommandAsync("awacode.rust.expandMacroHint", mainRs, 1);
        Assert.True(hint.GetProperty("found").GetBoolean());
        Assert.Equal("println!", hint.GetProperty("name").GetString());
        Assert.Contains(harness.CallbacksNamed("openDocument"), c => c.Params.GetProperty("uri").GetString() == new Uri(mainRs).AbsoluteUri);

        var launch = await harness.ExecuteCommandAsync("awacode.rust.generateLaunchJson");
        Assert.True(launch.GetProperty("ok").GetBoolean());
        string launchPath = Path.Join(temp.Path, ".vscode", "launch.json");
        Assert.Equal(launchPath, launch.GetProperty("filePath").GetString());
        Assert.Contains(harness.CallbacksNamed("showTextDocument"), c => c.Params.GetProperty("uri").GetString() == new Uri(launchPath).AbsoluteUri);

        // Notifications go through ui/showMessage.
        Assert.Contains(harness.CallbacksNamed("ui/showMessage"), c => c.Params.ToString().Contains("Generated Rust LLDB launch.json (2 configuration(s) added).", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SettingsFromTheHostConfigurationReachTheCommands()
    {
        using var temp = new TempDir("awa-rust-settings-");
        temp.Write("Cargo.toml", "[package]\nname = \"cfg\"\n");
        string lib = temp.Write("src/lib.rs", "struct S;\n");

        await using var harness = await NativeHostHarness.StartAsync(temp.Path, new Dictionary<string, JsonNode?>
        {
            ["awacode.rust.derive.defaultTraits"] = new JsonArray("Default"),
        });
        var derive = await harness.ExecuteCommandAsync("awacode.rust.deriveCommon", lib, 0);
        Assert.True(derive.GetProperty("ok").GetBoolean());
        Assert.Equal("#[derive(Default)]\nstruct S;\n", derive.GetProperty("text").GetString());
        Assert.NotEmpty(harness.CallbacksNamed("applyWorkspaceEdit"));
    }
}
