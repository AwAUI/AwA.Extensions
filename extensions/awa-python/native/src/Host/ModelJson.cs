using System.Text.Json.Nodes;

namespace AwaPython;

/// <summary>
/// Reflection-free JSON projections of the models, matching the camelCase objects the TS commands returned
/// (<c>null</c> fields are kept, <c>undefined</c> fields are omitted).
/// </summary>
public static class ModelJson
{
    public static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string v in values)
            array.Add((JsonNode?)JsonValue.Create(v));
        return array;
    }

    public static JsonArray Array<T>(IEnumerable<T> values, Func<T, JsonNode?> map)
    {
        var array = new JsonArray();
        foreach (var v in values)
            array.Add(map(v));
        return array;
    }

    public static JsonObject ToJson(this PythonInterpreterInfo i) => new()
    {
        ["id"] = i.Id,
        ["path"] = i.Path,
        ["envName"] = i.EnvName,
        ["envDir"] = i.EnvDir,
        ["kind"] = i.Kind,
        ["version"] = i.Version,
        ["displayLabel"] = i.DisplayLabel,
        ["isVirtualEnv"] = i.IsVirtualEnv,
    };

    public static JsonObject ToJson(this PythonDependencyInfo d) => new()
    {
        ["name"] = d.Name,
        ["specifier"] = d.Specifier,
        ["extras"] = StringArray(d.Extras),
        ["group"] = d.Group,
        ["sourceFile"] = d.SourceFile,
    };

    public static JsonObject ToJson(this ParsedPyprojectToml p)
    {
        var optional = new JsonObject();
        foreach (var (group, deps) in p.OptionalDependencies)
            optional[group] = Array(deps, static d => d.ToJson());
        return new JsonObject
        {
            ["filePath"] = p.FilePath,
            ["projectName"] = p.ProjectName,
            ["version"] = p.Version,
            ["requiresPython"] = p.RequiresPython,
            ["dependencies"] = Array(p.Dependencies, static d => d.ToJson()),
            ["optionalDependencies"] = optional,
            ["pytestAddopts"] = StringArray(p.PytestAddopts),
            ["pytestTestpaths"] = StringArray(p.PytestTestpaths),
            ["pyrightTypeCheckingMode"] = p.PyrightTypeCheckingMode,
        };
    }

    public static JsonObject ToJson(this PythonWorkspaceSnapshot s) => new()
    {
        ["roots"] = StringArray(s.Roots),
        ["interpreters"] = Array(s.Interpreters, static i => i.ToJson()),
        ["activeInterpreter"] = s.ActiveInterpreter?.ToJson(),
        ["pyproject"] = s.Pyproject?.ToJson(),
        ["requirementFiles"] = StringArray(s.RequirementFiles),
        ["dependencies"] = Array(s.Dependencies, static d => d.ToJson()),
        ["hasPyrightConfig"] = s.HasPyrightConfig,
        ["hasPytestIni"] = s.HasPytestIni,
    };

    public static JsonObject ToJson(this DiscoveredPythonTest t) => new()
    {
        ["id"] = t.Id,
        ["nodeId"] = t.NodeId,
        ["name"] = t.Name,
        ["className"] = t.ClassName,
        ["filePath"] = t.FilePath,
        ["relativePath"] = t.RelativePath,
        ["line"] = t.Line,
        ["isAsync"] = t.IsAsync,
        ["isParametrized"] = t.IsParametrized,
        ["parametrizeArgs"] = StringArray(t.ParametrizeArgs),
        ["framework"] = t.Framework,
    };

    public static JsonObject ToJson(this DiscoveredPythonTestClass c) => new()
    {
        ["name"] = c.Name,
        ["filePath"] = c.FilePath,
        ["relativePath"] = c.RelativePath,
        ["line"] = c.Line,
        ["framework"] = c.Framework,
        ["tests"] = Array(c.Tests, static t => t.ToJson()),
    };

    public static JsonObject ToJson(this DiscoveredPythonTestFile f) => new()
    {
        ["filePath"] = f.FilePath,
        ["relativePath"] = f.RelativePath,
        ["classes"] = Array(f.Classes, static c => c.ToJson()),
        ["topLevelTests"] = Array(f.TopLevelTests, static t => t.ToJson()),
        ["allTests"] = Array(f.AllTests, static t => t.ToJson()),
    };

    public static JsonObject ToJson(this PythonTestDiscoveryResult r) => new()
    {
        ["files"] = Array(r.Files, static f => f.ToJson()),
        ["totalTests"] = r.TotalTests,
    };

    public static JsonObject ToJson(this PythonTestRunSummary s) => new()
    {
        ["ok"] = s.Ok,
        ["framework"] = s.Framework,
        ["command"] = s.Command,
        ["exitCode"] = s.ExitCode,
        ["passed"] = s.Passed,
        ["failed"] = s.Failed,
        ["skipped"] = s.Skipped,
        ["stdout"] = s.Stdout,
        ["stderr"] = s.Stderr,
        ["failedIds"] = StringArray(s.FailedIds),
    };

    public static JsonObject ToJson(this DetectedPythonTool t) => new()
    {
        ["available"] = t.Available,
        ["path"] = t.Path,
        ["version"] = t.Version,
        ["source"] = t.Source,
    };

    public static JsonObject ToJson(this PythonToolingStatus s) => new()
    {
        ["platform"] = s.Platform,
        ["arch"] = s.Arch,
        ["python"] = s.Python.ToJson(),
        ["activeVenv"] = new JsonObject
        {
            ["active"] = s.ActiveVenv.Active,
            ["name"] = s.ActiveVenv.Name,
            ["path"] = s.ActiveVenv.Path,
        },
        ["pyright"] = s.Pyright.ToJson(),
        ["debugpy"] = s.Debugpy.ToJson(),
        ["pytest"] = s.Pytest.ToJson(),
        ["ruff"] = s.Ruff.ToJson(),
        ["black"] = s.Black.ToJson(),
    };

    public static JsonObject ToJson(this PythonDoctorReport r) => new()
    {
        ["health"] = r.Health,
        ["tooling"] = r.Tooling.ToJson(),
        ["workspace"] = new JsonObject
        {
            ["roots"] = StringArray(r.Workspace.Roots),
            ["interpreterCount"] = r.Workspace.InterpreterCount,
            ["activeInterpreter"] = r.Workspace.ActiveInterpreter,
            ["dependencyCount"] = r.Workspace.DependencyCount,
            ["hasPyproject"] = r.Workspace.HasPyproject,
            ["requirementFiles"] = r.Workspace.RequirementFiles,
        },
        ["recommendations"] = StringArray(r.Recommendations),
        ["summaryLines"] = StringArray(r.SummaryLines),
    };
}
