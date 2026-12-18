using System.Text.Json.Nodes;
using AwaCSharp;

namespace AwaCSharp.Tests;

// Port of test "11." in test/csharp-extension.test.mjs: the .NET project & solution scaffolding wizard (newProject,
// newSolution, add/remove project, generateEditorConfig) executed through the native host.
public sealed class ProjectWizardTests
{
    [Fact]
    public void Test11_ParseDotnetNewListOutputKeepsCSharpTemplates()
    {
        string sampleListOutput = string.Join('\n',
            "These templates matched your input:",
            "",
            "Template Name                                 Short Name       Language    Tags",
            "--------------------------------------------  ---------------  ----------  -------------------",
            "Console App                                   console          [C#],F#,VB  Common/Console",
            "Class Library                                 classlib         [C#],F#,VB  Common/Library",
            "ASP.NET Core Web API                          webapi           [C#]        Web/WebAPI",
            "F# Only Template                              fsdemo           F#          Common/FSharp",
            "xUnit Test Project                            xunit            [C#],F#,VB  Test/xUnit");
        var parsed = ProjectWizardCommands.ParseDotnetNewListOutput(sampleListOutput);
        Assert.Equal(["console", "classlib", "webapi", "xunit"], parsed.Select(static t => t.ShortName));
        Assert.True(parsed[3].IsTestTemplate);
        Assert.False(parsed[0].IsTestTemplate);
        Assert.Equal(["C#", "F#", "VB"], parsed[0].Languages);
    }

    [Fact]
    public async Task Test11_DiscoverDotnetTemplates_LiveWhenSdkInstalled()
    {
        var dotnet = ServerDetector.DetectCSharpTooling(new ExtensionSettings()).Dotnet;
        if (!dotnet.Available || string.IsNullOrEmpty(dotnet.Path))
            return;
        var live = await ProjectWizardCommands.DiscoverDotnetTemplatesAsync(dotnet.Path);
        Assert.True(live.Templates.Count >= 9, $"{live.Source}: {live.Templates.Count} templates");
        Assert.Contains(live.Templates, static t => t.ShortName == "console");
        Assert.Contains(live.Templates, static t => t.ShortName == "webapi");
    }

    [Fact]
    public async Task Test11_SolutionWizardAddRemoveProjectsNewProjectPlacementAndEditorConfig()
    {
        using var temp = new SolutionTempDir("awa-wizard-");
        string tempWs = temp.PathName;
        string paymentsCsproj = temp.Write(Path.Combine("src", "Payments", "Payments.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>\n");
        string testsCsproj = temp.Write(Path.Combine("tests", "Payments.Tests", "Payments.Tests.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><IsTestProject>true</IsTestProject></PropertyGroup></Project>\n");

        await using var host = await NativeHostHarness.StartAsync(tempWs);
        var statusBar = host.Extension.StatusBar!;

        // 11b. Create a new .slnx solution
        var newSlnRes = await host.ExecuteCommandAsync("awacode.csharp.newSolution", new JsonObject
        {
            ["name"] = "Commerce",
            ["format"] = "slnx",
            ["directory"] = tempWs,
            ["includeWorkspaceProjects"] = false,
        });
        Assert.True(newSlnRes.GetProperty("ok").GetBoolean());
        string slnxPath = newSlnRes.GetProperty("filePath").GetString()!;
        Assert.Equal(Path.Combine(tempWs, "Commerce.slnx"), slnxPath);
        Assert.True(File.Exists(slnxPath));
        await NativeHostHarness.WaitUntilAsync(() => statusBar.GetSnapshot().SolutionText == "解决方案: Commerce.slnx (项目: 0)",
            "the status bar shows the new empty solution");

        // .sln creation works too
        var newClassicSln = await host.ExecuteCommandAsync("awacode.csharp.newSolution", new JsonObject
        {
            ["name"] = "LegacyCommerce",
            ["format"] = "sln",
            ["directory"] = tempWs,
        });
        Assert.True(newClassicSln.GetProperty("ok").GetBoolean());
        Assert.Contains("Microsoft Visual Studio Solution File", File.ReadAllText(newClassicSln.GetProperty("filePath").GetString()!), StringComparison.Ordinal);

        // Switch back to Commerce.slnx, then add and remove projects
        var selectRes = await host.ExecuteCommandAsync("awacode.csharp.selectSolution", new JsonObject
        {
            ["solutionPath"] = slnxPath,
            ["workspaceRoot"] = tempWs,
        });
        Assert.Equal(slnxPath, selectRes.GetProperty("activeSolution").GetString());

        var addRes1 = await host.ExecuteCommandAsync("awacode.csharp.addProjectToSolution", new JsonObject
        {
            ["solutionPath"] = slnxPath,
            ["projectPath"] = paymentsCsproj,
            ["workspaceRoot"] = tempWs,
        });
        Assert.True(addRes1.GetProperty("ok").GetBoolean());
        Assert.Equal("slnx-xml", addRes1.GetProperty("method").GetString());

        var addRes2 = await host.ExecuteCommandAsync("awacode.csharp.addProjectToSolution", new JsonObject
        {
            ["solutionPath"] = slnxPath,
            ["projectPath"] = testsCsproj,
            ["workspaceRoot"] = tempWs,
        });
        Assert.True(addRes2.GetProperty("ok").GetBoolean());
        string slnxAfterAdd = File.ReadAllText(slnxPath);
        Assert.Contains("src/Payments/Payments.csproj", slnxAfterAdd, StringComparison.Ordinal);
        Assert.Contains("tests/Payments.Tests/Payments.Tests.csproj", slnxAfterAdd, StringComparison.Ordinal);
        await NativeHostHarness.WaitUntilAsync(() => statusBar.GetSnapshot().SolutionText == "解决方案: Commerce.slnx (项目: 2)",
            "the status bar counts both added projects");

        var rmRes = await host.ExecuteCommandAsync("awacode.csharp.removeProjectFromSolution", new JsonObject
        {
            ["solutionPath"] = slnxPath,
            ["projectPath"] = testsCsproj,
            ["workspaceRoot"] = tempWs,
        });
        Assert.True(rmRes.GetProperty("ok").GetBoolean());
        Assert.DoesNotContain("Payments.Tests.csproj", File.ReadAllText(slnxPath), StringComparison.Ordinal);
        await NativeHostHarness.WaitUntilAsync(() => statusBar.GetSnapshot().SolutionText == "解决方案: Commerce.slnx (项目: 1)",
            "the status bar reflects the removed project");

        // 11c. newProject dryRun: smart src/ vs tests/ placement + template resolution
        var newProjDry = await host.ExecuteCommandAsync("awacode.csharp.newProject", new JsonObject
        {
            ["template"] = "webapi",
            ["name"] = "Payments.Api",
            ["workspaceRoot"] = tempWs,
            ["dryRun"] = true,
        });
        Assert.True(newProjDry.GetProperty("ok").GetBoolean());
        Assert.Equal(Path.Combine(tempWs, "src", "Payments.Api"), newProjDry.GetProperty("projectDirectory").GetString());

        var newTestDry = await host.ExecuteCommandAsync("awacode.csharp.newProject", new JsonObject
        {
            ["template"] = "xunit",
            ["name"] = "Payments.Api.Tests",
            ["workspaceRoot"] = tempWs,
            ["dryRun"] = true,
            ["skipTemplateDiscovery"] = true,
        });
        Assert.True(newTestDry.GetProperty("ok").GetBoolean());
        Assert.Equal(Path.Combine(tempWs, "tests", "Payments.Api.Tests"), newTestDry.GetProperty("projectDirectory").GetString());
        Assert.Equal("builtin-fallback", newTestDry.GetProperty("templateSource").GetString());
        Assert.False(Directory.Exists(Path.Combine(tempWs, "tests", "Payments.Api.Tests")));

        // 11d. generateEditorConfig writes a Roslyn .editorconfig and skips overwriting unless requested
        var ecRes = await host.ExecuteCommandAsync("awacode.csharp.generateEditorConfig", new JsonObject
        {
            ["workspaceRoot"] = tempWs,
            ["nonInteractive"] = true,
        });
        Assert.True(ecRes.GetProperty("ok").GetBoolean());
        Assert.True(ecRes.GetProperty("written").GetBoolean());
        string ecPath = Path.Combine(tempWs, ".editorconfig");
        Assert.True(File.Exists(ecPath));
        string ecContent = File.ReadAllText(ecPath);
        Assert.Contains("root = true", ecContent, StringComparison.Ordinal);
        Assert.Contains("csharp_style_namespace_declarations = file_scoped:suggestion", ecContent, StringComparison.Ordinal);
        Assert.Contains("dotnet_sort_system_directives_first = true", ecContent, StringComparison.Ordinal);
        Assert.Contains("dotnet_naming_rule.interfaces_begin_with_i.severity = suggestion", ecContent, StringComparison.Ordinal);

        var ecSkip = await host.ExecuteCommandAsync("awacode.csharp.generateEditorConfig", new JsonObject
        {
            ["workspaceRoot"] = tempWs,
            ["nonInteractive"] = true,
        });
        Assert.True(ecSkip.GetProperty("ok").GetBoolean());
        Assert.False(ecSkip.GetProperty("written").GetBoolean());
        Assert.True(ecSkip.GetProperty("skipped").GetBoolean());
    }
}
