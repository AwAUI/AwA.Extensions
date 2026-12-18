using AwA.Code.Extensibility;
using AwaPython;

namespace AwaPython.Tests;

// Port of test 2 of the Node suite: virtual env / interpreter detection, pyproject.toml & requirements.txt parsing,
// the Environments tree view and the status bar.
public sealed class EnvironmentDetectionTests
{
    internal static TempDir CreateAcmeWorkspace()
    {
        var temp = new TempDir("awa-py-env-");
        // Synthetic .venv with pyvenv.cfg & fake bin/python (not executable: the cfg version avoids probing it)
        temp.Write(".venv/pyvenv.cfg", Lines.Join(
            "home = /usr/local/bin",
            "include-system-site-packages = false",
            "version = 3.12.7",
            "prompt = acme-api"));
        temp.Write(".venv/bin/python", "#!/bin/sh\necho Python 3.12.7\n");
        temp.Write("pyproject.toml", Lines.Join(
            "[project]",
            "name = \"acme-api\"",
            "version = \"0.5.0\"",
            "requires-python = \">=3.12\"",
            "dependencies = [",
            "  \"fastapi[standard]>=0.115.0\",",
            "  \"pydantic>=2.9.0\",",
            "]",
            "",
            "[project.optional-dependencies]",
            "dev = [",
            "  \"pytest>=8.3.0\",",
            "  \"ruff>=0.7.0\",",
            "]",
            "",
            "[tool.pytest.ini_options]",
            "addopts = \"-ra -q\"",
            "testpaths = [\"tests\"]",
            "",
            "[tool.pyright]",
            "typeCheckingMode = \"strict\""));
        temp.Write("requirements.txt", Lines.Join(
            "# Core extras",
            "httpx>=0.27.0",
            "uvicorn[standard]==0.32.0 ; python_version >= \"3.11\""));
        return temp;
    }

    [Fact]
    public async Task ScanDetectsVenvPyprojectRequirementsAndFeedsTreeAndStatusBar()
    {
        using var temp = CreateAcmeWorkspace();
        var runtime = new FakeRuntime();
        runtime.Roots.Add(temp.Path);
        var model = new PythonWorkspaceModel();
        var provider = new PythonEnvironmentsTreeProvider(runtime, model);
        int changes = 0;
        provider.DidChangeTreeData += () => changes++;

        var snap = await provider.RefreshAsync(CancellationToken.None);
        Assert.Equal(1, changes);
        Assert.Same(snap, model.GetSnapshot());

        Assert.NotEmpty(snap.Interpreters);
        var active = snap.ActiveInterpreter!;
        Assert.Equal("venv", active.Kind);
        Assert.Equal("3.12.7", active.Version);
        Assert.Equal("acme-api", active.EnvName);
        Assert.Equal("Python 3.12.7 (acme-api)", active.DisplayLabel);
        Assert.True(active.IsVirtualEnv);
        Assert.Equal(Path.Join(temp.Path, ".venv", "bin", "python"), active.Path);

        Assert.Equal("acme-api", snap.Pyproject!.ProjectName);
        Assert.Equal(">=3.12", snap.Pyproject.RequiresPython);
        Assert.Equal("strict", snap.Pyproject.PyrightTypeCheckingMode);
        Assert.Equal(["-ra", "-q"], snap.Pyproject.PytestAddopts);
        Assert.Equal(["tests"], snap.Pyproject.PytestTestpaths);
        Assert.Equal(6, snap.Dependencies.Count);
        Assert.Contains(snap.Dependencies, d => d.Name == "fastapi" && d.Extras.Contains("standard"));
        Assert.Contains(snap.Dependencies, d => d.Name == "httpx" && d.Group == "requirements");
        Assert.Contains(snap.Dependencies, d => d.Name == "uvicorn" && d.Specifier == "==0.32.0" && d.Extras.SequenceEqual(["standard"]));
        Assert.Equal([Path.Join(temp.Path, "requirements.txt")], snap.RequirementFiles);

        // Status bar displays the active Python venv (no host items in unit tests)
        var statusBar = new PythonStatusBarManager(null, null);
        statusBar.UpdateFromWorkspace(snap);
        var sb = statusBar.GetSnapshot();
        Assert.Equal(0, sb.AttachedCount);
        Assert.Equal("Python 3.12.7 (acme-api)", sb.InterpreterText);
        Assert.Equal(active.Path, sb.InterpreterPath);

        // Environments TreeView groups & items
        var groups = await provider.GetRootsAsync(CancellationToken.None);
        Assert.Equal(2, groups.Count);
        var groupItem = provider.GetTreeItem(groups[0]);
        Assert.Equal("解释器与虚拟环境 (Interpreters)", groupItem.Label);
        Assert.Equal(TreeItemCollapsibleState.Expanded, groupItem.CollapsibleState);
        Assert.Equal("vm", groupItem.IconId);
        Assert.Equal(snap.Interpreters.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), groupItem.Description);

        var interpNodes = await provider.GetChildrenAsync(groups[0], CancellationToken.None);
        Assert.NotEmpty(interpNodes);
        var first = Assert.IsType<InterpreterNode>(interpNodes[0]);
        Assert.True(first.IsActive);
        var activeItem = provider.GetTreeItem(first);
        Assert.StartsWith("★ Python 3.12.7", activeItem.Label);
        Assert.Equal("awacode.python.selectInterpreter", activeItem.Command!.Id);
        Assert.Equal(active.Path, activeItem.Command.Arguments![0]!.GetValue<string>());
        Assert.Equal("awaPythonInterpreter", activeItem.ContextValue);
        Assert.Equal("check", activeItem.IconId);

        var depNodes = await provider.GetChildrenAsync(groups[1], CancellationToken.None);
        Assert.Equal(6, depNodes.Count);
        var fastapiItem = provider.GetTreeItem(depNodes[0]);
        Assert.Equal("fastapi[standard]", fastapiItem.Label);
        Assert.Equal(">=0.115.0 · main", fastapiItem.Description);
        Assert.Equal("package", fastapiItem.IconId);
    }

    [Fact]
    public async Task PersistedActiveInterpreterIsRestoredFromWorkspaceState()
    {
        using var temp = CreateAcmeWorkspace();
        var runtime = new FakeRuntime();
        runtime.Roots.Add(temp.Path);
        var model = new PythonWorkspaceModel();
        var options = new WorkspaceScanOptions { WorkspaceState = runtime.WorkspaceStore };

        var snap = await model.ScanAsync(runtime.Roots, options, CancellationToken.None);
        var system = snap.Interpreters.FirstOrDefault(i => i.Kind == "system");
        Assert.NotNull(system); // python3 is installed on the CI / dev machine

        await runtime.WorkspaceStore.UpdateAsync(PythonEnvironmentDetector.StateActiveInterpreter, System.Text.Json.Nodes.JsonValue.Create(system.Path));
        var next = await model.ScanAsync(runtime.Roots, options, CancellationToken.None);
        Assert.Equal(system.Path, next.ActiveInterpreter!.Path);

        // An interpreter that is not discovered but exists on disk is inserted first as "selected".
        string external = temp.Write("custom/python3", "");
        await runtime.WorkspaceStore.UpdateAsync(PythonEnvironmentDetector.StateActiveInterpreter, System.Text.Json.Nodes.JsonValue.Create(external));
        var custom = await model.ScanAsync(runtime.Roots, options, CancellationToken.None);
        Assert.Equal(external, custom.ActiveInterpreter!.Path);
        Assert.Equal("configured", custom.ActiveInterpreter.Kind);
        Assert.Equal("selected", custom.ActiveInterpreter.EnvName);
        Assert.Same(custom.ActiveInterpreter, custom.Interpreters[0]);
    }

    [Fact]
    public void EmptyGroupsShowPlaceholderNodes()
    {
        var snap = new PythonWorkspaceSnapshot();
        var groups = PythonEnvironmentsTreeProvider.GetChildren(null, snap);
        var empty1 = Assert.IsType<EnvEmptyNode>(Assert.Single(PythonEnvironmentsTreeProvider.GetChildren(groups[0], snap)));
        Assert.Equal("未检测到 Python 解释器", empty1.Message);
        var empty2 = Assert.IsType<EnvEmptyNode>(Assert.Single(PythonEnvironmentsTreeProvider.GetChildren(groups[1], snap)));
        Assert.Equal("无 pyproject.toml 或 requirements.txt 依赖", empty2.Message);
        var provider = new PythonEnvironmentsTreeProvider(new FakeRuntime(), new PythonWorkspaceModel());
        Assert.Equal("info", provider.GetTreeItem(empty1).IconId);
        Assert.Equal("awaPythonEmpty", provider.GetTreeItem(empty1).ContextValue);
    }

    [Fact]
    public async Task DetectionHonoursVirtualEnvCondaPyenvAndUvLocations()
    {
        using var temp = new TempDir("awa-py-locations-");
        string Venv(string dir)
        {
            temp.Write(Path.Join(dir, "bin", "python3"), "");
            return Path.Join(temp.Path, dir);
        }
        string virtualEnv = Venv("active-env");
        string conda = Venv("miniconda/envs/ml");
        Venv("home/.pyenv/versions/3.12.4");
        Venv("home/.pyenv/versions/miniforge3");
        Venv("home/.local/share/uv/python/cpython-3.13.1-macos-aarch64-none");
        var env = new Dictionary<string, string?>
        {
            ["VIRTUAL_ENV"] = virtualEnv,
            ["CONDA_PREFIX"] = conda,
            ["PATH"] = "",
        };
        var found = await PythonEnvironmentDetector.DetectPythonInterpretersAsync([], new InterpreterDetectionOptions
        {
            GetEnvironmentVariable = name => env.GetValueOrDefault(name),
            HomeDirectory = Path.Join(temp.Path, "home"),
        }, CancellationToken.None);

        Assert.Equal(["venv", "conda", "pyenv", "pyenv", "uv"], found.Select(i => i.Kind));
        Assert.Equal("active-env", found[0].EnvName);
        Assert.Equal("conda:ml", found[1].EnvName);
        Assert.True(found[1].IsVirtualEnv);
        Assert.Equal("pyenv:3.12.4", found[2].EnvName);
        Assert.Equal("3.12.4", found[2].Version);
        Assert.Equal("Python 3.12.4 (pyenv:3.12.4)", found[2].DisplayLabel);
        Assert.Equal("Python 3.x (pyenv:miniforge3)", found[3].DisplayLabel); // empty file: probe fails, no version
        Assert.Equal("3.13.1", found[4].Version);
        Assert.False(found[2].IsVirtualEnv);
    }

    [Fact]
    public void RequirementSpecParsingMatchesPep508Subset()
    {
        Assert.Null(PythonEnvironmentDetector.ParseRequirementSpec("# comment", "g", "f"));
        Assert.Null(PythonEnvironmentDetector.ParseRequirementSpec("-r other.txt", "g", "f"));
        Assert.Null(PythonEnvironmentDetector.ParseRequirementSpec("--index-url https://x", "g", "f"));
        Assert.Null(PythonEnvironmentDetector.ParseRequirementSpec("   ", "g", "f"));
        var editable = PythonEnvironmentDetector.ParseRequirementSpec("-e mypkg[dev, test] >= 1.0  # local", "g", "f")!;
        Assert.Equal("mypkg", editable.Name);
        Assert.Equal(["dev", "test"], editable.Extras);
        Assert.Equal(">= 1.0", editable.Specifier);
        var marker = PythonEnvironmentDetector.ParseRequirementSpec("tomli>=2; python_version < \"3.11\"", "g", "f")!;
        Assert.Equal("tomli", marker.Name);
        Assert.Equal(">=2", marker.Specifier);

        var deps = PythonEnvironmentDetector.ParseRequirementsTxt("requests\r\nRequests==2\nflask\n", "/r.txt", "requirements-dev");
        Assert.Equal(["requests", "flask"], deps.Select(d => d.Name));
        Assert.All(deps, d => Assert.Equal("requirements-dev", d.Group));
    }

    [Fact]
    public void PyprojectParserHandlesPoetryAndPyvenvCfg()
    {
        var parsed = PythonEnvironmentDetector.ParsePyprojectToml(Lines.Join(
            "[tool.poetry]",
            "name = 'poetry-app' # trailing",
            "version = \"1.2.3\"",
            "",
            "[tool.poetry.dependencies]",
            "python = \"^3.12\"",
            "requests = \"^2.31\"",
            "",
            "[project.optional-dependencies]",
            "docs = [\"mkdocs>=1.5\"]",
            "test = [",
            "  \"pytest\", # runner",
            "  'coverage[toml]'",
            "]"), "/tmp/x/pyproject.toml");
        Assert.Equal("poetry-app", parsed.ProjectName);
        Assert.Equal("1.2.3", parsed.Version);
        Assert.Equal("^3.12", parsed.RequiresPython);
        var dep = Assert.Single(parsed.Dependencies);
        Assert.Equal(("requests", "^2.31", "poetry"), (dep.Name, dep.Specifier, dep.Group));
        Assert.Equal(["docs", "test"], parsed.OptionalDependencies.Select(p => p.Key));
        Assert.Equal(["pytest", "coverage"], parsed.OptionalDependencies[1].Value.Select(d => d.Name));
        Assert.Equal("/tmp/x/pyproject.toml", parsed.FilePath);

        var cfg = PythonEnvironmentDetector.ParsePyvenvCfg("home = /opt/py\r\nversion_info = 3.13.0.final.0\nprompt = 'my env'\n");
        Assert.Equal(new PyvenvCfg("3.13.0", "my env", "/opt/py"), cfg);
    }

    [Fact]
    public void SettingsReaderAppliesTsCoercions()
    {
        var values = new Dictionary<string, string>
        {
            ["analysis.typeCheckingMode"] = "\"bogus\"",
            ["analysis.diagnosticMode"] = "\"workspace\"",
            ["formatting.provider"] = "\"black\"",
            ["inlayHints.callArgumentNames"] = "\"all\"",
            ["testing.pytestArgs"] = "[\"-x\", 3, \"--tb=short\"]",
            ["testing.unittestEnabled"] = "1",
            ["testing.pytestEnabled"] = "\"\"",
            ["defaultInterpreterPath"] = "42",
        };
        var settings = SettingsReader.Build((key, _) =>
            values.TryGetValue(key, out var json) ? System.Text.Json.JsonDocument.Parse(json).RootElement.Clone() : null);
        Assert.Equal("basic", settings.TypeCheckingMode);
        Assert.Equal("workspace", settings.DiagnosticMode);
        Assert.Equal("black", settings.FormattingProvider);
        Assert.Equal("all", settings.InlayHints.CallArgumentNames);
        Assert.Equal(["-x", "--tb=short"], settings.PytestArgs);
        Assert.True(settings.UnittestEnabled);
        Assert.False(settings.PytestEnabled);
        Assert.Equal("python3", settings.DefaultInterpreterPath);
        Assert.True(settings.AutoImportCompletions);
        Assert.Equal("", settings.ServerPath);
    }
}
