using System.Text.Json.Nodes;
using AwaCSharp;

namespace AwaCSharp.Tests;

// Expectations in Fixtures/cli-solution-parity.json were produced by running src/commands/dotnetCliCommands.ts and
// src/commands/solutionCommands.ts under Node with the same inputs.
public sealed class CliAndSolutionCommandTests
{
    private static readonly JsonNode Expected =
        JsonNode.Parse(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "Fixtures", "cli-solution-parity.json")))!;

    private const string MsBuildOutput =
        "/src/App/Program.cs(12,5): error CS0103: The name 'foo' does not exist in the current context [/src/App/App.csproj]\n" +
        "  /src/App/Program.cs(12,5): error CS0103: The name 'foo' does not exist in the current context [/src/App/App.csproj]\n" +
        "C:\\repo\\Lib\\A.cs(3,10,3,20): warning CA1822: Member 'X' does not access instance data\n" +
        "Build FAILED.\r\n    0 Warning(s)\r\n    3 Error(s)\n" +
        "/x/y.cs(1,1): info IDE0005: Using directive is unnecessary.  [ /p.csproj ]\n" +
        "random line (1,2): error : no code";

    private static void AssertJson(JsonNode? expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"Expected:\n{expected?.ToJsonString()}\nActual:\n{actual?.ToJsonString()}");

    private static JsonObject ToJson(ParsedMsBuildResult r) => new()
    {
        ["errorCount"] = r.ErrorCount,
        ["warningCount"] = r.WarningCount,
        ["diagnostics"] = r.DiagnosticsJson(),
    };

    [Fact]
    public void ParseMsBuildOutputMatchesNode() =>
        AssertJson(Expected["msb"], ToJson(DotnetCliCommands.ParseMsBuildOutput(MsBuildOutput)));

    [Fact]
    public void ParseDotnetTestOutputMatchesNodeForVsTestAndMtp()
    {
        AssertJson(Expected["tests"], DotnetCliCommands.ParseDotnetTestOutput(
            "Passed!  - Failed:     0, Passed:    12, Skipped:     1, Total:    13\nFailed!  - Failed:     2, Passed:    3, Skipped:     0, Total:    5").ToJson());
        AssertJson(Expected["mtp"], DotnetCliCommands.ParseDotnetTestOutput(
            "Test run summary: total: 10, failed: 1, succeeded: 9, skipped: 0, duration: 1s").ToJson());
    }

    [Fact]
    public void ValidateNuGetPackageIdMatchesNode()
    {
        string[] ids = ["", "  ", "Newtonsoft.Json", "a..b", "-x", "Serilog.AspNetCore", new string('x', 128), new string('x', 129), "Bad Id", " Humanizer "];
        var actual = new JsonArray();
        foreach (var id in ids) actual.Add((JsonNode?)JsonValue.Create(DotnetCliCommands.ValidateNuGetPackageId(id)));
        AssertJson(Expected["ids"], actual);
    }

    private static WorkspaceModelSnapshot Snapshot() => new()
    {
        WorkspaceRoots = ["/ws"],
        ActiveSolution = new ParsedSolution { FilePath = "/ws/Demo.slnx" },
        SelectedConfiguration = "Release",
        SelectedTargetFramework = "",
        Projects =
        [
            new ParsedProject { Name = "App", FilePath = "/ws/src/App/App.csproj", IsExecutable = true, TargetFrameworks = ["net10.0"], AssemblyName = "App" },
            new ParsedProject { Name = "Root", FilePath = "/ws/Root.csproj", IsExecutable = true, TargetFrameworks = [], AssemblyName = "RootAsm" },
            new ParsedProject { Name = "T", FilePath = "/ws/T/T.csproj", IsExecutable = true, IsTestProject = true, TargetFrameworks = ["net11.0"], AssemblyName = "T" },
        ],
    };

    private static WorkspaceModelSnapshot EmptySnapshot() => new()
    {
        WorkspaceRoots = ["/ws"],
        SelectedConfiguration = "Debug",
        SelectedTargetFramework = "net9.0",
    };

    [Fact]
    public void TasksAndLaunchJsonMatchNode()
    {
        AssertJson(Expected["tasks"], SolutionCommands.BuildTasksJson(Snapshot(), "/ws"));
        AssertJson(Expected["launch"], SolutionCommands.BuildLaunchJson(Snapshot(), "/ws"));
        AssertJson(Expected["tasksEmpty"], SolutionCommands.BuildTasksJson(EmptySnapshot(), "/ws"));
        AssertJson(Expected["launchEmpty"], SolutionCommands.BuildLaunchJson(EmptySnapshot(), "/ws"));
    }

    [Fact]
    public void StringifyMatchesJsonStringifyWithTwoSpaces() =>
        Assert.Equal(Expected["stringify"]!.GetValue<string>(), CommandJs.Stringify(SolutionCommands.BuildLaunchJson(Snapshot(), "/ws")));

    [Fact]
    public void TestExplorerSummaryBadgeAndIcons()
    {
        Assert.Equal("3 test(s)", TestExplorerProvider.FormatSummaryBadge(new TestOutcomeAggregate(0, 0, 0, 0, 3, 0, TestOutcomeState.NotRun), 3));
        Assert.Equal("⟳1 ✓2 ✗1 ⊘1 / 5 • 42ms", TestExplorerProvider.FormatSummaryBadge(new TestOutcomeAggregate(2, 1, 1, 1, 0, 42, TestOutcomeState.Running), 5));
        Assert.Equal("✓2 / 2", TestExplorerProvider.FormatSummaryBadge(new TestOutcomeAggregate(2, 0, 0, 0, 0, 0, TestOutcomeState.Passed), 2));
        Assert.Equal("loading~spin", TestExplorerProvider.IconForOutcome(TestOutcomeState.Running));
        Assert.Equal("beaker", TestExplorerProvider.IconForOutcome(TestOutcomeState.NotRun));
    }
}
