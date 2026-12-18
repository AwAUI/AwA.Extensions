using System.Text.Json.Nodes;
using AwaCSharp;

namespace AwaCSharp.Tests;

public sealed class LanguageServerRegistrationTests
{
    private static DetectedToolInfo NotFound(params string[] args) =>
        new() { Available = false, Path = null, Source = "not-found", Args = args };

    [Fact]
    public void ResolveLanguageServerLaunch_AutoPrefersRoslynAndWrapsDllWithDotnet()
    {
        using var temp = new SolutionTempDir("awa-lsp-resolve-");
        string dotnet = temp.Write("dotnet", "");
        string roslynNative = temp.Write("Microsoft.CodeAnalysis.LanguageServer", "");
        string roslynDll = temp.Write("Microsoft.CodeAnalysis.LanguageServer.dll", "");
        string csharpLs = temp.Write("csharp-ls", "");

        var roslynNativeInfo = new DetectedToolInfo { Available = true, Path = roslynNative, Source = "dotnet-tools", Args = ["--stdio"] };
        var roslynDllInfo = new DetectedToolInfo { Available = true, Path = roslynDll, Source = "vscode-bundle-readonly", Args = ["--stdio"] };
        var csharpLsInfo = new DetectedToolInfo { Available = true, Path = csharpLs, Source = "dotnet-tools", Args = [] };

        // 1. Auto prefers native Roslyn over csharp-ls
        var nativeLaunch = ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "auto" },
            roslynNativeInfo,
            csharpLsInfo,
            dotnet);
        Assert.NotNull(nativeLaunch);
        Assert.Equal("roslyn", nativeLaunch!.ServerId);
        Assert.Equal(roslynNative, nativeLaunch.Command);
        Assert.Equal(["--stdio"], nativeLaunch.Args);
        Assert.Equal(ServerDetector.DefaultLanguageServerRootMarkers, nativeLaunch.RootMarkers);

        // 2. Auto launches Roslyn .dll through dotnet with [dll, "--stdio"]
        var dllLaunch = ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "auto" },
            roslynDllInfo,
            csharpLsInfo,
            dotnet);
        Assert.NotNull(dllLaunch);
        Assert.Equal("roslyn", dllLaunch!.ServerId);
        Assert.Equal(dotnet, dllLaunch.Command);
        Assert.Equal([roslynDll, "--stdio"], dllLaunch.Args);

        // 3. Auto falls back from Roslyn .dll to csharp-ls when dotnet is unavailable
        var fallbackWhenNoDotnet = ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "auto" },
            roslynDllInfo,
            csharpLsInfo,
            dotnetPath: null);
        Assert.NotNull(fallbackWhenNoDotnet);
        Assert.Equal("csharp-ls", fallbackWhenNoDotnet!.ServerId);
        Assert.Equal(csharpLs, fallbackWhenNoDotnet.Command);
        Assert.Empty(fallbackWhenNoDotnet.Args);

        // 4. Auto falls back to csharp-ls when Roslyn is not detected
        var csharpLsFallback = ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "auto" },
            NotFound("--stdio"),
            csharpLsInfo,
            dotnet);
        Assert.NotNull(csharpLsFallback);
        Assert.Equal("csharp-ls", csharpLsFallback!.ServerId);
        Assert.Equal(csharpLs, csharpLsFallback.Command);
        Assert.Empty(csharpLsFallback.Args);
    }

    [Fact]
    public void ResolveLanguageServerLaunch_ExplicitBackendsAndValidation()
    {
        using var temp = new SolutionTempDir("awa-lsp-explicit-");
        string dotnet = temp.Write("dotnet", "");
        string roslynNative = temp.Write("Microsoft.CodeAnalysis.LanguageServer", "");
        string csharpLs = temp.Write("csharp-ls", "");
        string customRoslynDll = temp.Write(Path.Combine("custom", "MyLanguageServer.dll"), "");
        string customCSharpLs = temp.Write(Path.Combine("custom", "csharp-ls"), "");

        var roslynInfo = new DetectedToolInfo { Available = true, Path = roslynNative, Source = "path", Args = ["--stdio"] };
        var csharpLsInfo = new DetectedToolInfo { Available = true, Path = csharpLs, Source = "path", Args = [] };

        // Explicit csharp-ls ignores Roslyn
        var onlyCSharpLs = ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "csharp-ls" },
            roslynInfo,
            csharpLsInfo,
            dotnet);
        Assert.NotNull(onlyCSharpLs);
        Assert.Equal("csharp-ls", onlyCSharpLs!.ServerId);
        Assert.Equal(csharpLs, onlyCSharpLs.Command);

        // Explicit roslyn returns null when Roslyn is absent
        Assert.Null(ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "roslyn" },
            NotFound("--stdio"),
            csharpLsInfo,
            dotnet));

        // Custom backend maps .dll to roslyn via dotnet and csharp-ls filename to csharp-ls
        var customDllLaunch = ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "custom", ServerPath = customRoslynDll },
            NotFound("--stdio"),
            NotFound(),
            dotnet);
        Assert.NotNull(customDllLaunch);
        Assert.Equal("roslyn", customDllLaunch!.ServerId);
        Assert.Equal(dotnet, customDllLaunch.Command);
        Assert.Equal([customRoslynDll, "--stdio"], customDllLaunch.Args);

        var customCSharpLsLaunch = ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "custom", ServerPath = customCSharpLs },
            NotFound("--stdio"),
            NotFound(),
            dotnet);
        Assert.NotNull(customCSharpLsLaunch);
        Assert.Equal("csharp-ls", customCSharpLsLaunch!.ServerId);
        Assert.Equal(customCSharpLs, customCSharpLsLaunch.Command);
        Assert.Empty(customCSharpLsLaunch.Args);

        // Rejects relative paths, parent traversal (..), and non-existent paths
        Assert.Null(ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "custom", ServerPath = "relative/csharp-ls" },
            NotFound("--stdio"),
            NotFound(),
            dotnet));
        Assert.Null(ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "custom", ServerPath = Path.Combine(temp.PathName, "custom", "..", "csharp-ls") },
            NotFound("--stdio"),
            NotFound(),
            dotnet));
        Assert.Null(ServerDetector.ResolveLanguageServerLaunch(
            new ExtensionSettings { ServerBackend = "custom", ServerPath = Path.Combine(temp.PathName, "missing-server") },
            NotFound("--stdio"),
            NotFound(),
            dotnet));
    }

    [Fact]
    public async Task Activation_RegistersWhenTrusted_ReactsToTrustAndConfig_AndDisposesCleanly()
    {
        using var temp = new SolutionTempDir("awa-lsp-host-");
        string wsDir = Path.Combine(temp.PathName, "workspace");
        Directory.CreateDirectory(wsDir);
        string roslynExe = temp.Write(Path.Combine("tools", "Microsoft.CodeAnalysis.LanguageServer"), "");
        string csharpLsExe = temp.Write(Path.Combine("tools", "csharp-ls"), "");

        CSharpLanguageServerLaunch? FakeResolver(ExtensionSettings s) => s.ServerBackend switch
        {
            "csharp-ls" => new CSharpLanguageServerLaunch("csharp-ls", csharpLsExe, [], "test", ServerDetector.DefaultLanguageServerRootMarkers),
            "custom" when string.IsNullOrEmpty(s.ServerPath) => null,
            _ => new CSharpLanguageServerLaunch("roslyn", roslynExe, ["--stdio"], "test", ServerDetector.DefaultLanguageServerRootMarkers),
        };

        // 1. Untrusted workspace must NOT register any language server until trust is granted.
        await using (var host = await NativeHostHarness.StartAsync(
            wsDir,
            isWorkspaceTrusted: false,
            languageServerResolver: FakeResolver))
        {
            Assert.False(host.Extension.LanguageServer!.Registered);
            Assert.Empty(host.CallbacksNamed("registerLanguageServer"));

            // Granting trust triggers immediate registration.
            await host.GrantTrustAsync();
            await NativeHostHarness.WaitUntilAsync(
                () => host.Extension.LanguageServer.Registered,
                "language server registers after Workspace Trust is granted");

            var firstReg = Assert.Single(host.CallbacksNamed("registerLanguageServer"));
            Assert.Equal("roslyn", firstReg.Params.GetProperty("id").GetString());
            Assert.Equal(roslynExe, firstReg.Params.GetProperty("command").GetString());
            Assert.Equal(["csharp"], firstReg.Params.GetProperty("languages").EnumerateArray().Select(static e => e.GetString()!).ToArray());
            Assert.Equal(["--stdio"], firstReg.Params.GetProperty("args").EnumerateArray().Select(static e => e.GetString()!).ToArray());

            // 2. Configuration change switching backend to csharp-ls unregisters roslyn and registers csharp-ls.
            await host.UpdateConfigurationAsync(new Dictionary<string, JsonNode?>
            {
                ["awacode.csharp.server.backend"] = JsonValue.Create("csharp-ls"),
            });
            await NativeHostHarness.WaitUntilAsync(
                () => host.Extension.LanguageServer.Current?.ServerId == "csharp-ls",
                "language server switches to csharp-ls after configuration change");

            Assert.Contains(host.CallbacksNamed("unregisterLanguageServer"),
                static c => c.Params.GetProperty("id").GetString() == "roslyn");
            var secondReg = host.CallbacksNamed("registerLanguageServer").Last();
            Assert.Equal("csharp-ls", secondReg.Params.GetProperty("id").GetString());
            Assert.Equal(csharpLsExe, secondReg.Params.GetProperty("command").GetString());
            Assert.Empty(secondReg.Params.GetProperty("args").EnumerateArray());
        }

        // 3. Rejection by AwA.Code is handled gracefully without failing activation.
        await using (var rejectedHost = await NativeHostHarness.StartAsync(
            wsDir,
            isWorkspaceTrusted: true,
            languageServerResolver: FakeResolver,
            languageServerRejectionError: "CommandInsideWorkspaceRepository"))
        {
            Assert.False(rejectedHost.Extension.LanguageServer!.Registered);
            Assert.Null(rejectedHost.Extension.LanguageServer.Current);
            Assert.Contains(rejectedHost.Extension.Host!.Logs,
                static line => line.Contains("rejected", StringComparison.OrdinalIgnoreCase));
        }
    }
}
