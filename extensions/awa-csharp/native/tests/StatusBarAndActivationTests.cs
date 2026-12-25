using System.Text.Json;
using System.Text.Json.Nodes;
using AwaCSharp;

namespace AwaCSharp.Tests;

// Port of the native-relevant part of test "10." in test/csharp-extension.test.mjs: activation registers all 50
// commands and every C# Dev Kit UI surface (tree views, 3-piece status bar, CodeLens, debug provider, output
// channel), Roslyn inlay hint defaults, item scaffolding, .vscode asset generation and the live status bar.
// The Node-only "strict minimal bridge vs full VS Code host" dual-host checks were dropped with the TS build.
public sealed class StatusBarAndActivationTests
{
    [Fact]
    public async Task Test10_ActivationCapabilitiesAndLiveThreePieceStatusBar()
    {
        using var temp = new SolutionTempDir("awa-statusbar-");
        Directory.CreateDirectory(Path.Combine(temp.PathName, "src", "DemoApp", "Services"));
        temp.Write("Demo.slnx", """<Solution><Folder Name="/src/"><Project Path="src/DemoApp/DemoApp.csproj" /></Folder></Solution>""");
        temp.Write(Path.Combine("src", "DemoApp", "DemoApp.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><RootNamespace>Demo.App</RootNamespace></PropertyGroup><ItemGroup><PackageReference Include="Serilog" Version="4.2.0" /></ItemGroup></Project>""");

        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        var ext = host.Extension;

        // All 60 commands are registered and match the manifest contributions.
        Assert.Equal(60, host.RegisteredCommands.Count);
        using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(NativeHostHarness.ExtensionDirectory, "package.json"))))
        {
            var contributed = manifest.RootElement.GetProperty("contributes").GetProperty("commands").EnumerateArray()
                .Select(static c => c.GetProperty("command").GetString()!)
                .ToHashSet(StringComparer.Ordinal);
            Assert.True(contributed.SetEquals(host.RegisteredCommands),
                $"Manifest/native command mismatch: {string.Join(", ", contributed.Except(host.RegisteredCommands).Concat(host.RegisteredCommands.Except(contributed)))}");
        }
        Assert.True(host.RegisteredCommands.ToHashSet(StringComparer.Ordinal).SetEquals(CSharpExtension.RegisteredCommands));

        var settings = ext.Host!.GetSettings();
        Assert.True(settings.InlayHints.EnableInlayHintsForLiteralParameters);
        Assert.True(settings.InlayHints.EnableInlayHintsForLambdaParameterTypes);

        var caps = ext.Host.Capabilities;
        Assert.True(caps.TreeViews);
        Assert.True(caps.StatusBar);
        Assert.True(caps.CodeLens);
        Assert.True(caps.DebugProvider);
        Assert.True(caps.OutputChannel);

        var registeredViews = host.EventsNamed("ui/treeViewRegister").Select(static e => e.Params.GetProperty("treeViewId").GetString()).ToList();
        Assert.Contains(SolutionExplorerProvider.ViewId, registeredViews);
        Assert.Contains(TestExplorerProvider.ViewId, registeredViews);

        // 3-piece status bar initial texts (C# Dev Kit 1:1), as published to AwA.Code
        var sb = ext.StatusBar!.GetSnapshot();
        Assert.Equal(3, sb.AttachedCount);
        Assert.Equal("Debug Any CPU", sb.ConfigurationText);
        Assert.Equal("解决方案: Demo.slnx (项目: 1)", sb.SolutionText);
        Assert.Equal("C# Doctor", sb.DoctorText);
        await NativeHostHarness.WaitUntilAsync(() => LatestStatusBarText(host, CSharpStatusBarManager.SolutionItemId) == "解决方案: Demo.slnx (项目: 1)",
            "the solution status bar entry is published");
        Assert.Equal("Debug Any CPU", LatestStatusBarText(host, CSharpStatusBarManager.ConfigurationItemId));
        Assert.Equal("awacode.csharp.selectConfiguration", LatestStatusBarEntry(host, CSharpStatusBarManager.ConfigurationItemId)!.Value.GetProperty("commandId").GetString());
        Assert.Equal("C# Doctor", LatestStatusBarText(host, CSharpStatusBarManager.DoctorItemId));

        // New C# item: namespace derives from RootNamespace + folders
        var itemRes = await host.ExecuteCommandAsync("awacode.csharp.newItem", new JsonObject
        {
            ["templateId"] = "record",
            ["name"] = "BillingRecord",
            ["directory"] = Path.Combine(temp.PathName, "src", "DemoApp", "Services"),
        });
        Assert.True(itemRes.GetProperty("ok").GetBoolean());
        Assert.Equal("Demo.App.Services", itemRes.GetProperty("namespaceName").GetString());
        Assert.True(File.Exists(Path.Combine(temp.PathName, "src", "DemoApp", "Services", "BillingRecord.cs")));

        var assetsRes = await host.ExecuteCommandAsync("awacode.csharp.generateAssets", new JsonObject
        {
            ["workspaceRoot"] = temp.PathName,
            ["nonInteractive"] = true,
        });
        Assert.True(assetsRes.GetProperty("ok").GetBoolean());
        Assert.Equal(2, assetsRes.GetProperty("written").GetArrayLength());

        // Switch configuration to Release + net11.0 -> status bar updates live
        await host.ExecuteCommandAsync("awacode.csharp.selectConfiguration", new JsonObject
        {
            ["configuration"] = "Release",
            ["targetFramework"] = "net11.0",
            ["workspaceRoot"] = temp.PathName,
            ["nonInteractive"] = true,
        });
        Assert.Equal("Release Any CPU (net11.0)", ext.StatusBar.GetSnapshot().ConfigurationText);
        await NativeHostHarness.WaitUntilAsync(() => LatestStatusBarText(host, CSharpStatusBarManager.ConfigurationItemId) == "Release Any CPU (net11.0)",
            "the configuration status bar entry is republished");

        // Build diagnostics -> C# Doctor shows ⊗ 2 ⚠ 3
        ext.StatusBar.UpdateDiagnostics(2, 3);
        Assert.Equal("C# Doctor ⊗ 2 ⚠ 3", ext.StatusBar.GetSnapshot().DoctorText);
        await NativeHostHarness.WaitUntilAsync(() => LatestStatusBarText(host, CSharpStatusBarManager.DoctorItemId) == "C# Doctor ⊗ 2 ⚠ 3",
            "the doctor status bar entry is republished");
        Assert.Equal("statusBarItem.errorBackground", LatestStatusBarEntry(host, CSharpStatusBarManager.DoctorItemId)!.Value.GetProperty("backgroundColor").GetString());

        // A Doctor run updates the status bar health cleanly
        var docRes = await host.ExecuteCommandAsync("awacode.csharp.doctor", new JsonObject
        {
            ["workspaceRoot"] = temp.PathName,
            ["nonInteractive"] = true,
        });
        Assert.True(docRes.GetProperty("ok").GetBoolean());
        string health = docRes.GetProperty("report").GetProperty("health").GetString()!;
        Assert.Contains(health, new[] { "healthy", "degraded", "missing-sdk" });
        Assert.Equal(health, ext.StatusBar.GetSnapshot().DoctorHealth);
    }

    /// <summary>Test "10.": without status bar support nothing is attached, yet the texts stay live (no crash).</summary>
    [Fact]
    public void Test10_StatusBarWithoutHostItemsStaysConsistent()
    {
        using var statusBar = new CSharpStatusBarManager(static () => new ExtensionSettings(), static (_, _) => null);
        Assert.Equal(0, statusBar.GetSnapshot().AttachedCount);
        statusBar.UpdateFromWorkspace(new WorkspaceModelSnapshot
        {
            WorkspaceRoots = ["/ws"],
            ActiveSolution = new ParsedSolution { FilePath = "/ws/Demo.slnx", Name = "Demo" },
            SelectedConfiguration = "Release",
            SelectedTargetFramework = "",
        });
        statusBar.UpdateDiagnostics(1, 0);
        var sb = statusBar.GetSnapshot();
        Assert.Equal(0, sb.AttachedCount);
        Assert.Equal("Release Any CPU", sb.ConfigurationText);
        Assert.Equal("解决方案: Demo.slnx (项目: 0)", sb.SolutionText);
        Assert.Equal("C# Doctor ⊗ 1 ⚠ 0", sb.DoctorText);
    }

    /// <summary>
    /// The debounced view refreshes run on a timer thread, where an escaping exception ends the whole process: a refresh
    /// that fires after AwA.Code closed the connection must be dropped instead.
    /// </summary>
    [Fact]
    public async Task DebouncedRefreshesSurviveAClosedConnection()
    {
        using var temp = new SolutionTempDir("awa-late-refresh-");
        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        int dispatched = 0;
        host.Extension.TestExplorer!.RefreshDispatched += () => Interlocked.Increment(ref dispatched);
        await host.CloseOutputAsync();

        host.Extension.TestManager!.SetDiscoveredTests([]);

        await NativeHostHarness.WaitUntilAsync(
            () => host.Extension.Host!.Logs.Count(l => l.Contains("refresh failed", StringComparison.Ordinal)) >= 2,
            "both debounced refreshes were dropped");
        Assert.Equal(0, dispatched);
    }

    private static JsonElement? LatestStatusBarEntry(NativeHostHarness host, string id) =>
        host.EventsNamed("ui/statusBarSet").LastOrDefault(e => e.Params.GetProperty("id").GetString() == id)?.Params;

    private static string? LatestStatusBarText(NativeHostHarness host, string id) =>
        LatestStatusBarEntry(host, id)?.GetProperty("text").GetString();
}
