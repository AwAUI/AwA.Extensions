using System.Diagnostics;
using AwaPython;

namespace AwaPython.Tests;

// Port of test 4 of the Node suite: PEP 8 import organizer, type annotation stubs, pyproject.toml generator and the
// real read-only Python Doctor.
public sealed class RefactorAndDoctorTests
{
    [Fact]
    public void OrganizeImportsGroupsMergesAndDeduplicates()
    {
        string messyPy = Lines.Join(
            "#!/usr/bin/env python3",
            "\"\"\"Module docstring.\"\"\"",
            "from .utils import helper",
            "import pytest",
            "from pathlib import Path",
            "import os",
            "from typing import Optional",
            "from typing import Any",
            "from __future__ import annotations",
            "import fastapi",
            "from mypkg.core import Engine",
            "import os",
            "",
            "def run():",
            "    return Path(os.getcwd())",
            "");

        string expected = Lines.Join(
            "#!/usr/bin/env python3",
            "\"\"\"Module docstring.\"\"\"",
            "",
            "from __future__ import annotations",
            "",
            "import os",
            "from pathlib import Path",
            "from typing import Any, Optional",
            "",
            "import fastapi",
            "import pytest",
            "",
            "from .utils import helper",
            "from mypkg.core import Engine",
            "",
            "def run():",
            "    return Path(os.getcwd())",
            "");
        Assert.Equal(expected, PythonRefactorEngine.OrganizePythonImportsText(messyPy, ["mypkg"]));
    }

    [Fact]
    public void OrganizeImportsHandlesMultilineAliasesAndNoImports()
    {
        string source = Lines.Join(
            "'''Multi-line",
            "docstring'''",
            "from collections import (",
            "    OrderedDict,  # ordered",
            "    defaultdict as dd,",
            ")",
            "import numpy as np, json",
            "from os.path import \\",
            "    join",
            "",
            "",
            "x = 1");
        Assert.Equal(Lines.Join(
            "'''Multi-line",
            "docstring'''",
            "",
            "import json",
            "from collections import defaultdict as dd, OrderedDict",
            "from os.path import join",
            "",
            "import numpy as np",
            "",
            "x = 1"), PythonRefactorEngine.OrganizePythonImportsText(source));

        Assert.Equal("x = 1\r", PythonRefactorEngine.OrganizePythonImportsText("x = 1\r"));
        Assert.Equal("print('hi')\n", PythonRefactorEngine.OrganizePythonImportsText("print('hi')\r\n"));
    }

    [Fact]
    public void LocaleCompareFollowsIcuRootOrder()
    {
        Assert.True(PythonRefactorEngine.JsLocaleCompare("a", "B") < 0);
        Assert.True(PythonRefactorEngine.JsLocaleCompare("a", "A") < 0);
        Assert.True(PythonRefactorEngine.JsLocaleCompare("_private", "Any") < 0);
        Assert.True(PythonRefactorEngine.JsLocaleCompare(".utils", "mypkg") < 0);
        Assert.True(PythonRefactorEngine.JsLocaleCompare("x9", "xa") < 0);
        Assert.True(PythonRefactorEngine.JsLocaleCompare("os", "os.path") < 0);
        Assert.Equal(0, PythonRefactorEngine.JsLocaleCompare("same", "same"));
    }

    [Fact]
    public void TypeAnnotationStubs()
    {
        string unannotated = Lines.Join(
            "def compute(name, retries=3, active=True):",
            "    return f\"{name}:{retries}:{active}\"",
            "");
        var stubRes = PythonRefactorEngine.AddTypeAnnotationsStubText(unannotated, 0);
        Assert.True(stubRes.Changed);
        Assert.Equal("compute", stubRes.FunctionName);
        Assert.True(stubRes.UsedAny);
        Assert.Contains("from typing import Any", stubRes.Text);
        Assert.Contains("def compute(name: Any, retries: int = 3, active: bool = True) -> str:", stubRes.Text);
        Assert.StartsWith("from typing import Any\n", stubRes.Text);

        var shebang = PythonRefactorEngine.AddTypeAnnotationsStubText(Lines.Join(
            "#!/usr/bin/env python3",
            "class A:",
            "    def __init__(self, ratio=0.5, tags=[], meta={}, cb=None):",
            "        self.ratio = ratio",
            "    async def check[T](self, *, flag=False):",
            "        if flag:",
            "            return True",
            "        return False"), 4);
        Assert.Equal("check", shebang.FunctionName);
        Assert.False(shebang.UsedAny);
        Assert.Contains("    async def check[T](self, *, flag: bool = False) -> bool:", shebang.Text);
        Assert.DoesNotContain("from typing import Any", shebang.Text);

        var init = PythonRefactorEngine.AddTypeAnnotationsStubText(Lines.Join(
            "#!/usr/bin/env python3",
            "class A:",
            "    def __init__(self, ratio=0.5, tags=[], meta={}, cb=None):",
            "        self.ratio = ratio"), 3);
        Assert.Equal(Lines.Join(
            "#!/usr/bin/env python3",
            "from typing import Any",
            "class A:",
            "    def __init__(self, ratio: float = 0.5, tags: list[Any] = [], meta: dict[str, Any] = {}, cb: Any | None = None) -> None:",
            "        self.ratio = ratio"), init.Text);

        var annotated = PythonRefactorEngine.AddTypeAnnotationsStubText("def done(x: int) -> int:\n    return x\n", 0);
        Assert.False(annotated.Changed);
        Assert.Equal("done", annotated.FunctionName);
        Assert.Equal(false, annotated.UsedAny);
        Assert.Equal(new TypeAnnotationStubResult("x = 1", false), PythonRefactorEngine.AddTypeAnnotationsStubText("x = 1", 0));

        var mixed = PythonRefactorEngine.AddTypeAnnotationsStubText("def pick(a, b: int):\n    if a:\n        return 1\n    return 'x'\n", 0);
        Assert.Contains("def pick(a: Any, b: int) -> Any:", mixed.Text);
    }

    [Fact]
    public void PyprojectTemplateRoundTripsThroughParser()
    {
        string toml = PythonRefactorEngine.BuildPyprojectTomlTemplate(new PyprojectTemplateOptions { Name = "DemoApp" });
        var parsedToml = PythonEnvironmentDetector.ParsePyprojectToml(toml, "/tmp/pyproject.toml");
        Assert.Equal("demoapp", parsedToml.ProjectName);
        Assert.Equal(">=3.12", parsedToml.RequiresPython);
        Assert.Equal("standard", parsedToml.PyrightTypeCheckingMode);
        Assert.Equal("0.1.0", parsedToml.Version);
        Assert.Equal(["pytest", "pyright", "ruff", "debugpy"], parsedToml.OptionalDependencies.Single().Value.Select(d => d.Name));
        Assert.EndsWith("target-version = \"py312\"\n", toml);
        Assert.Contains("name = \"my-python-project\"", PythonRefactorEngine.BuildPyprojectTomlTemplate());
        Assert.Contains("name = \"my-app--v2\"", PythonRefactorEngine.BuildPyprojectTomlTemplate(new PyprojectTemplateOptions { Name = "My App.(v2" }));
    }

    [Fact]
    public async Task RealReadOnlyPythonDoctor()
    {
        var model = new PythonWorkspaceModel();
        var snap = await model.ScanAsync([], new WorkspaceScanOptions(), CancellationToken.None);
        var settings = new PythonExtensionSettings();
        var tooling = await PythonToolingDetector.DetectPythonToolingAsync(settings, snap, CancellationToken.None);
        var report = PythonToolingDetector.BuildPythonDoctorReport(tooling, snap);

        Assert.True(report.Tooling.Python.Available, "Expected real python3 to be detected on host");
        Assert.Contains(report.Health, (string[])["healthy", "degraded"]);
        Assert.Contains(report.SummaryLines, l => l.Contains("pyright-langserver:", StringComparison.Ordinal));
        Assert.Contains(report.SummaryLines, l => l.Contains("debugpy:", StringComparison.Ordinal));
        Assert.StartsWith($"AwA Python Doctor — status: {report.Health.ToUpperInvariant()} ({PythonToolingDetector.NodePlatform}/{PythonToolingDetector.NodeArch})", report.SummaryLines[0]);
        Assert.Matches(@"^Python \d+\.\d+", await PythonToolingDetector.SafeExecFirstLineAsync(report.Tooling.Python.Path!, ["--version"], CancellationToken.None) ?? "");
        Assert.Equal(snap.Interpreters.Count, report.Workspace.InterpreterCount);
        Assert.False(report.Workspace.HasPyproject);

        var statusBar = new PythonStatusBarManager(null, null);
        statusBar.UpdateFromDoctor(report);
        Assert.Equal(report.Health == "healthy" ? "Python Doctor ✓" : $"Python Doctor ⚠ {report.Recommendations.Count}", statusBar.GetSnapshot().DoctorText);
    }

    [Fact]
    public void DoctorReportForMissingPython()
    {
        var report = PythonToolingDetector.BuildPythonDoctorReport(new PythonToolingStatus { Platform = "linux", Arch = "x64" }, null);
        Assert.Equal("missing-python", report.Health);
        Assert.Equal(6, report.Recommendations.Count);
        Assert.Equal("AwA Python Doctor — status: MISSING-PYTHON (linux/x64)", report.SummaryLines[0]);
        Assert.Equal("  python: not found", report.SummaryLines[1]);
        Assert.Equal("  active venv: none (using system interpreter)", report.SummaryLines[2]);
        Assert.Equal("  workspace: 0 interpreter(s), 0 dependency(ies), pyproject=no", report.SummaryLines[8]);
        Assert.Equal("Recommendations:", report.SummaryLines[9]);
        var statusBar = new PythonStatusBarManager(null, null);
        statusBar.UpdateFromDoctor(report);
        Assert.Equal("Python Doctor ⊗", statusBar.GetSnapshot().DoctorText);
        Assert.Equal("missing-python", statusBar.GetSnapshot().DoctorHealth);
        statusBar.UpdateFromWorkspace(null);
        Assert.Equal("Python (未检测到)", statusBar.GetSnapshot().InterpreterText);
    }

    [Fact]
    public async Task ProcessRunnerKillsTimedOutProcessTreeAndRejectsRelativeTools()
    {
        string python = ProcessRunner.ResolveExecutable("python3")!;
        Assert.True(Path.IsPathFullyQualified(python));
        Assert.Null(ProcessRunner.ResolveExecutable("./python3"));
        Assert.Null(ProcessRunner.ResolveExecutable("bin/python3"));
        Assert.Null(ProcessRunner.ResolveExecutable("   "));

        var sw = Stopwatch.StartNew();
        var result = await ProcessRunner.RunAsync(python,
            ["-c", "import subprocess, sys, time; subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(60)']); print('started', flush=True); time.sleep(60)"],
            timeout: TimeSpan.FromMilliseconds(1500), cancellation: CancellationToken.None);
        Assert.True(result.TimedOut);
        Assert.False(result.Ok);
        Assert.Contains("started", result.Stdout);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"took {sw.Elapsed}");

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProcessRunner.RunAsync(python, ["-c", "import time; time.sleep(60)"], cancellation: cts.Token));

        // stdin is closed: a child reading it sees EOF instead of the extension's protocol pipe.
        var stdin = await ProcessRunner.RunAsync(python, ["-c", "import sys; print(repr(sys.stdin.read()))"], timeout: TimeSpan.FromSeconds(10), cancellation: CancellationToken.None);
        Assert.Equal("''", stdin.Stdout.Trim());

        var missing = await ProcessRunner.RunAsync("/definitely/not/here/python3", ["--version"], cancellation: CancellationToken.None);
        Assert.True(missing.FailedToStart);
    }

    [Theory]
    [InlineData(".venv", true)]
    [InlineData("venv312", true)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("../escape", false)]
    [InlineData("a/b", false)]
    [InlineData("a\\b", false)]
    [InlineData("C:venv", false)]
    [InlineData("my venv", false)]
    [InlineData("", false)]
    public void VenvNameValidationRejectsTraversalSeparatorsColonAndWhitespace(string name, bool valid)
    {
        Assert.Equal(valid, PythonCommands.ValidateVenvName(name) is null);
    }

    [Fact]
    public void VenvRootBoundaryAndWindowsBatchGuardWork()
    {
        using var root = new TempDir("awa-py-venv-guard-");
        Assert.True(PythonCommands.IsStrictlyInsideRoot(Path.Join(root.Path, ".venv"), root.Path));
        Assert.False(PythonCommands.IsStrictlyInsideRoot(root.Path, root.Path));
        Assert.False(PythonCommands.IsStrictlyInsideRoot(Path.Join(root.Path, "..", "outside"), root.Path));

        Assert.NotNull(ProcessRunner.ValidateBatchInvocation(@"C:\tools\pytest.cmd", ["-k", "foo&calc"], isWindows: true));
        Assert.NotNull(ProcessRunner.ValidateBatchInvocation(@"C:\tools\pytest.bat", ["-k", "foo|calc"], isWindows: true));
        Assert.Null(ProcessRunner.ValidateBatchInvocation(@"C:\tools\pytest.cmd", ["-k", "test_ok"], isWindows: true));
        Assert.Null(ProcessRunner.ValidateBatchInvocation(@"C:\tools\python.exe", ["-c", "a&b"], isWindows: true));
    }
}
