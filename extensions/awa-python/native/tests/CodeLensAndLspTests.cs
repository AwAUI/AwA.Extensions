using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaPython;

namespace AwaPython.Tests;

public sealed class CodeLensAndLspTests
{
    private sealed class FakeRegistration : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void PythonTestCodeLensEmitsRunAndDebugForFunctionsAndClasses()
    {
        using var temp = new TempDir("awa-py-codelens-");
        var runtime = new FakeRuntime();
        runtime.Roots.Add(temp.Path);
        var manager = new PythonTestManager(runtime, new PythonWorkspaceModel());
        using var provider = new PythonTestCodeLensProvider(runtime, manager, refreshDebounce: TimeSpan.Zero);

        string filePath = Path.Join(temp.Path, "tests", "test_calc.py");
        string source = Lines.Join(
            "import unittest",
            "",
            "def test_add():",
            "    assert 1 + 1 == 2",
            "",
            "class TestCalc:",
            "    def test_mul(self):",
            "        assert 2 * 3 == 6",
            "",
            "class CalcCase(unittest.TestCase):",
            "    def test_sub(self):",
            "        self.assertEqual(5 - 2, 3)",
            "");

        // Non-python document produces no lenses.
        Assert.Empty(provider.ProvideCodeLenses("markdown", filePath, source));

        // Plain python module with no tests produces no lenses.
        Assert.Empty(provider.ProvideCodeLenses("python", Path.Join(temp.Path, "app.py"), "def helper():\n    return 1\n"));

        var lenses = provider.ProvideCodeLenses("python", filePath, source);
        // 2 classes + 3 test methods => 5 targets * 2 lenses = 10 lenses.
        Assert.Equal(10, lenses.Count);

        // Class TestCalc on 1-based line 6 => 0-based line 5
        var clsRun = lenses.Single(l => l.Range.Start.Line == 5 && l.Command?.Id == PythonTestCodeLensProvider.RunTestItemCommand);
        var clsDbg = lenses.Single(l => l.Range.Start.Line == 5 && l.Command?.Id == PythonTestCodeLensProvider.DebugTestItemCommand);
        Assert.Equal("tests/test_calc.py::TestCalc", clsRun.Command!.Arguments![0]!["nodeId"]!.GetValue<string>());
        Assert.Equal("pytest", clsRun.Command.Arguments![0]!["framework"]!.GetValue<string>());
        Assert.Equal("tests/test_calc.py::TestCalc", clsDbg.Command!.Arguments![0]!["nodeId"]!.GetValue<string>());

        // Top-level def test_add on line 3 => 0-based line 2
        var fnRun = lenses.Single(l => l.Range.Start.Line == 2 && l.Command?.Id == PythonTestCodeLensProvider.RunTestItemCommand);
        Assert.Equal("▶ Run Test", fnRun.Command!.Title);
        Assert.Equal("tests/test_calc.py::test_add", fnRun.Command.Arguments![0]!["nodeId"]!.GetValue<string>());

        // Unittest method on line 11 => 0-based line 10
        var unitDbg = lenses.Single(l => l.Range.Start.Line == 10 && l.Command?.Id == PythonTestCodeLensProvider.DebugTestItemCommand);
        Assert.Equal("unittest", unitDbg.Command!.Arguments![0]!["framework"]!.GetValue<string>());
        Assert.Equal("tests/test_calc.py::CalcCase::test_sub", unitDbg.Command.Arguments![0]!["nodeId"]!.GetValue<string>());

        // Outcome updates reflected in lens title.
        manager.SetOutcome("tests/test_calc.py::test_add", PythonTestOutcome.Passed);
        manager.SetOutcome("tests/test_calc.py::TestCalc::test_mul", PythonTestOutcome.Failed);
        var updated = provider.ProvideCodeLenses("python", filePath, source);
        Assert.Equal("✓ Run Test", updated.Single(l => l.Range.Start.Line == 2 && l.Command?.Id == PythonTestCodeLensProvider.RunTestItemCommand).Command!.Title);
        Assert.Equal("✗ Run Test", updated.Single(l => l.Range.Start.Line == 6 && l.Command?.Id == PythonTestCodeLensProvider.RunTestItemCommand).Command!.Title);
    }

    [Fact]
    public async Task BuildUnittestDebugConfigurationTargetsModuleAndMethod()
    {
        using var temp = new TempDir("awa-py-unitdbg-");
        var runtime = new FakeRuntime();
        runtime.Roots.Add(temp.Path);
        var debug = new PythonDebugManager(runtime, new PythonWorkspaceModel { DetectionOptions = new InterpreterDetectionOptions { ProbeSystem = false, HomeDirectory = temp.Path, GetEnvironmentVariable = static _ => null } });

        var cfg = await debug.BuildUnittestDebugConfigurationAsync("tests/test_calc.py::CalcCase::test_sub", CancellationToken.None);
        Assert.Equal("awa-debugpy", cfg["type"]!.GetValue<string>());
        Assert.Equal("unittest", cfg["module"]!.GetValue<string>());
        Assert.Equal("[\"-v\",\"tests.test_calc.CalcCase.test_sub\"]", cfg["args"]!.ToJsonString());

        var suiteCfg = await debug.BuildUnittestDebugConfigurationAsync(null, CancellationToken.None);
        Assert.Equal("unittest", suiteCfg["module"]!.GetValue<string>());
        Assert.Equal("[\"discover\",\"-v\"]", suiteCfg["args"]!.ToJsonString());
    }

    [Fact]
    public void ResolvePyrightPathPrefersConfigThenVenvBinAndScriptsThenPath()
    {
        using var temp = new TempDir("awa-py-resolve-ls-");
        string configPyright = temp.Write("custom/pyright-langserver", "#!/bin/sh\n");
        string unixVenvPyright = temp.Write("venv-unix/bin/pyright-langserver", "#!/bin/sh\n");
        string winVenvPyright = temp.Write("venv-win/Scripts/pyright-langserver.exe", "MZ");
        string pathPyright = temp.Write("global/pyright-langserver", "#!/bin/sh\n");

        var unixSnap = new PythonWorkspaceSnapshot
        {
            ActiveInterpreter = new PythonInterpreterInfo
            {
                Id = "venv-unix",
                Path = Path.Join(temp.Path, "venv-unix", "bin", "python"),
                EnvName = "venv-unix",
                EnvDir = Path.Join(temp.Path, "venv-unix"),
                Kind = "venv",
                DisplayLabel = "Python (venv-unix)",
                IsVirtualEnv = true,
            },
        };
        var winSnap = new PythonWorkspaceSnapshot
        {
            ActiveInterpreter = new PythonInterpreterInfo
            {
                Id = "venv-win",
                Path = Path.Join(temp.Path, "venv-win", "Scripts", "python.exe"),
                EnvName = "venv-win",
                EnvDir = Path.Join(temp.Path, "venv-win"),
                Kind = "venv",
                DisplayLabel = "Python (venv-win)",
                IsVirtualEnv = true,
            },
        };

        // 1. Config wins over venv and PATH.
        var (p1, s1) = PythonToolingDetector.ResolvePyrightPath(
            new PythonExtensionSettings { ServerPath = configPyright },
            unixSnap,
            searchPath: _ => pathPyright,
            homeDirectory: temp.Path);
        Assert.Equal(Path.GetFullPath(configPyright), p1);
        Assert.Equal("config", s1);

        // 2. Active venv bin/pyright-langserver wins over PATH.
        var (p2, s2) = PythonToolingDetector.ResolvePyrightPath(
            new PythonExtensionSettings(),
            unixSnap,
            searchPath: _ => pathPyright,
            homeDirectory: temp.Path);
        Assert.Equal(Path.GetFullPath(unixVenvPyright), p2);
        Assert.Equal("active-venv", s2);

        // 3. Active venv Scripts/pyright-langserver.exe is detected.
        var (p3, s3) = PythonToolingDetector.ResolvePyrightPath(
            new PythonExtensionSettings(),
            winSnap,
            searchPath: _ => pathPyright,
            homeDirectory: temp.Path);
        Assert.Equal(Path.GetFullPath(winVenvPyright), p3);
        Assert.Equal("active-venv", s3);

        // 4. PATH fallback when no venv/config match.
        var (p4, s4) = PythonToolingDetector.ResolvePyrightPath(
            new PythonExtensionSettings(),
            new PythonWorkspaceSnapshot(),
            searchPath: _ => pathPyright,
            homeDirectory: temp.Path);
        Assert.Equal(Path.GetFullPath(pathPyright), p4);
        Assert.Equal("path", s4);
    }

    [Fact]
    public async Task LanguageServerManagerRespectsTrustReRegistersOnChangeAndDisposesCleanly()
    {
        bool trusted = false;
        string? resolvedPath = "/opt/pyright-1/pyright-langserver";
        var registeredOptions = new List<LanguageServerOptions>();
        var registrations = new List<FakeRegistration>();
        var logs = new List<string>();

        var lsp = new PythonLanguageServerManager(
            isTrusted: () => trusted,
            getSettings: () => new PythonExtensionSettings(),
            getSnapshot: () => new PythonWorkspaceSnapshot(),
            registerServer: (opts, _) =>
            {
                registeredOptions.Add(opts);
                var reg = new FakeRegistration();
                registrations.Add(reg);
                return Task.FromResult<IDisposable>(reg);
            },
            log: logs.Add,
            resolvePath: (_, _) => (resolvedPath, resolvedPath is null ? "not-found" : "config"));

        // Untrusted workspace must not register.
        Assert.False(await lsp.EnsureAsync());
        Assert.False(lsp.Registered);
        Assert.Empty(registeredOptions);

        // Trust granted -> registers pyright-langserver with --stdio.
        trusted = true;
        Assert.True(await lsp.EnsureAsync());
        Assert.True(lsp.Registered);
        var firstOpts = Assert.Single(registeredOptions);
        Assert.Equal("pyright-langserver", firstOpts.Id);
        Assert.Equal(["python"], firstOpts.Languages);
        Assert.Equal("/opt/pyright-1/pyright-langserver", firstOpts.Command);
        Assert.Equal(["--stdio"], firstOpts.Args);

        // Unchanged path is a no-op.
        Assert.True(await lsp.EnsureAsync());
        Assert.Single(registeredOptions);
        Assert.False(registrations[0].Disposed);

        // Environment / config change switches executable -> disposes previous, registers new.
        resolvedPath = "/opt/pyright-2/pyright-langserver";
        Assert.True(await lsp.EnsureAsync());
        Assert.Equal(2, registeredOptions.Count);
        Assert.True(registrations[0].Disposed);
        Assert.False(registrations[1].Disposed);
        Assert.Equal("/opt/pyright-2/pyright-langserver", registeredOptions[1].Command);

        // Dispose unregisters active server cleanly.
        lsp.Dispose();
        Assert.False(lsp.Registered);
        Assert.True(registrations[1].Disposed);
    }

    [Fact]
    public async Task ProtocolHostAutoRegistersPyrightOnTrustAndConfig()
    {
        using var temp = new TempDir("awa-py-lsp-e2e-");
        using var data = new TempDir("awa-py-lsp-data-");
        string fakePyright = temp.Write("tools/pyright-langserver", "#!/bin/sh\necho 1.1.0\n");

        // Start untrusted with configured pyright path -> must NOT register yet.
        await using var host = await NativeHostHarness.StartAsync(
            temp.Path,
            data.Path,
            new JsonObject { ["awacode.python.server.path"] = fakePyright },
            trusted: false);
        await host.ActivateAsync();
        await host.WaitForEventAsync("ui/outputChannelUpdate",
            e => e.GetProperty("content").GetString()?.Contains("Activated awacode.python", StringComparison.Ordinal) == true);
        Assert.Empty(host.RegisteredLanguageServers);

        // Grant trust -> auto-registers pyright-langserver.
        await host.RequestAsync("grantWorkspaceTrust");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (host.RegisteredLanguageServers.IsEmpty && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        Assert.True(host.RegisteredLanguageServers.TryDequeue(out var reg));
        Assert.Equal("pyright-langserver", reg.GetProperty("id").GetString());
        Assert.Equal(Path.GetFullPath(fakePyright), reg.GetProperty("command").GetString());
        Assert.Equal(["--stdio"], reg.GetProperty("args").EnumerateArray().Select(static e => e.GetString()!).ToArray());
        Assert.Equal(["python"], reg.GetProperty("languages").EnumerateArray().Select(static e => e.GetString()!).ToArray());

        await host.ShutdownAsync();
        Assert.Equal(0, host.ExitCode);
    }
}
