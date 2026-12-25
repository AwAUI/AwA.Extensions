using System.Text.Json;
using System.Text.Json.Nodes;
using AwaCSharp;

namespace AwaCSharp.Tests;

// Port of test "8." in test/csharp-extension.test.mjs: multi-framework test discovery (xUnit/NUnit/MSTest), TRX
// ingestion into the Test Explorer tree with stack frame nodes, the openStackFrame jump and test CodeLenses.
// (The TRX parser assertions themselves live in TrxParserTests.)
public sealed class TestExplorerAndCodeLensTests
{
    private static readonly string XunitSource = string.Join('\n',
        "using Xunit;",
        "",
        "namespace Suite.Tests;",
        "",
        "public sealed class MathTests",
        "{",
        "    [Fact]",
        "    public void AddsCorrectly()",
        "    {",
        "        Assert.Equal(4, 2 + 2);",
        "    }",
        "",
        "    [Theory]",
        "    [InlineData(1, 2)]",
        "    [InlineData(3, 4)]",
        "    public void Multiplies(int a, int b)",
        "    {",
        "        Assert.True(a * b > 0);",
        "    }",
        "}",
        "");

    private const string SampleTrx = """
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <TestDefinitions>
            <UnitTest id="id-1" name="Suite.Tests.MathTests.AddsCorrectly">
              <TestMethod className="Suite.Tests.MathTests, Suite.Tests" name="AddsCorrectly" />
            </UnitTest>
            <UnitTest id="id-2" name="Suite.Tests.MathTests.Multiplies">
              <TestMethod className="Suite.Tests.MathTests" name="Multiplies" />
            </UnitTest>
            <UnitTest id="id-3" name="Suite.Tests.Ms.MsSampleTests.ShouldVerifyMsTest">
              <TestMethod className="Suite.Tests.Ms.MsSampleTests" name="ShouldVerifyMsTest" />
            </UnitTest>
          </TestDefinitions>
          <Results>
            <UnitTestResult testId="id-1" testName="AddsCorrectly" outcome="Passed" duration="00:00:00.0150000" />
            <UnitTestResult testId="id-2" testName="Multiplies(3, 4)" outcome="Failed" duration="00:00:00.0420000">
              <Output>
                <ErrorInfo>
                  <Message>Assert.True() Failure: Expected &lt;true&gt;</Message>
                  <StackTrace>   at Suite.Tests.MathTests.Multiplies(Int32 a, Int32 b) in /repo/tests/MathTests.cs:line 18
           at Suite.Tests.Helper.Check() in C:\repo\tests\Helper.cs:line 99</StackTrace>
                </ErrorInfo>
              </Output>
            </UnitTestResult>
            <UnitTestResult testId="id-3" testName="ShouldVerifyMsTest" outcome="NotExecuted" duration="00:00:00.0000000" />
          </Results>
          <ResultSummary outcome="Failed">
            <Counters total="3" executed="2" passed="1" failed="1" />
          </ResultSummary>
        </TestRun>
        """;

    [Fact]
    public async Task Test8_DiscoveryTrxIngestTestExplorerStackFramesAndCodeLens()
    {
        using var temp = new SolutionTempDir("awa-tests-");
        string testDir = Path.Combine("tests", "Suite.Tests");
        temp.Write(Path.Combine(testDir, "Suite.Tests.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework><IsTestProject>true</IsTestProject></PropertyGroup>
              <ItemGroup><PackageReference Include="xunit" Version="2.9.3" /></ItemGroup>
            </Project>
            """);
        string xunitFile = temp.Write(Path.Combine(testDir, "MathTests.cs"), XunitSource);
        temp.Write(Path.Combine(testDir, "NUnitSampleTests.cs"), string.Join('\n',
            "using NUnit.Framework;",
            "namespace Suite.Tests.Legacy;",
            "public class NUnitSampleTests",
            "{",
            "    [Test]",
            "    public void ShouldVerifyNUnit() { }",
            "    [TestCase(10)]",
            "    public void ShouldVerifyTestCase(int v) { }",
            "}"));
        temp.Write(Path.Combine(testDir, "MsSampleTests.cs"), string.Join('\n',
            "using Microsoft.VisualStudio.TestTools.UnitTesting;",
            "namespace Suite.Tests.Ms;",
            "[TestClass]",
            "public class MsSampleTests",
            "{",
            "    [TestMethod]",
            "    public void ShouldVerifyMsTest() { }",
            "}"));

        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        var ext = host.Extension;
        var manager = ext.TestManager!;
        var explorer = ext.TestExplorer!;

        // Background discovery after activation (api.ready)
        var discovered = manager.GetDiscoveredTests();
        Assert.Equal(5, discovered.Count);
        var addsTest = discovered.Single(static t => t.MethodName == "AddsCorrectly");
        Assert.Equal("xunit", addsTest.Framework);
        Assert.Equal(8, addsTest.Line);
        Assert.Equal("Suite.Tests.MathTests.AddsCorrectly", addsTest.Fqn);
        var multTest = discovered.Single(static t => t.MethodName == "Multiplies");
        Assert.True(multTest.IsParameterized);
        Assert.Equal(2, multTest.DataCaseCount);
        Assert.Equal("nunit", discovered.Single(static t => t.MethodName == "ShouldVerifyNUnit").Framework);
        Assert.Equal("mstest", discovered.Single(static t => t.MethodName == "ShouldVerifyMsTest").Framework);

        // Ingest a TRX report into the live test manager -> Test Explorer tree updates
        manager.IngestTrxReport(TrxParser.ParseTrxXml(SampleTrx));

        var projNodes = explorer.GetChildren(null);
        var proj = Assert.Single(projNodes);
        Assert.Equal("Suite.Tests", proj.Label);
        Assert.Contains("✓1", proj.Description, StringComparison.Ordinal);
        Assert.Contains("✗1", proj.Description, StringComparison.Ordinal);

        var mainNs = explorer.GetChildren(proj).Single(static n => n.Label == "Suite.Tests");
        var clsNodes = explorer.GetChildren(mainNs);
        var methodNodes = explorer.GetChildren(clsNodes[0]);
        Assert.Equal(2, methodNodes.Count);
        Assert.Equal("pass", methodNodes[0].IconId);
        Assert.Equal("error", methodNodes[1].IconId);
        Assert.Equal("csharpTestFailedMethodNode", methodNodes[1].ContextValue);

        // A failed method expands into clickable stack frame nodes
        var frameNodes = explorer.GetChildren(methodNodes[1]);
        Assert.Equal(2, frameNodes.Count);
        Assert.Equal(TestTreeNodeKind.StackFrame, frameNodes[0].Kind);
        Assert.Equal("/repo/tests/MathTests.cs", frameNodes[0].FilePath);
        Assert.Equal(18, frameNodes[0].Line);

        // ... whose item command jumps to the frame in an editor (showTextDocument with the frame line selected)
        var frameCommand = explorer.GetTreeItem(frameNodes[0]).Command!;
        Assert.Equal("awacode.csharp.test.openStackFrame", frameCommand.Id);
        var jumpRes = await host.ExecuteCommandAsync(frameCommand.Id, frameCommand.Arguments![0]!.DeepClone());
        Assert.True(jumpRes.GetProperty("ok").GetBoolean());
        Assert.Equal("vscode.open", jumpRes.GetProperty("openedVia").GetString());
        Assert.Equal("/repo/tests/MathTests.cs", jumpRes.GetProperty("filePath").GetString());
        Assert.Equal(18, jumpRes.GetProperty("line").GetInt32());
        var showDoc = Assert.Single(host.CallbacksNamed("showTextDocument"));
        Assert.Equal(new Uri(Path.GetFullPath("/repo/tests/MathTests.cs")).AbsoluteUri, showDoc.Params.GetProperty("uri").GetString());
        Assert.Equal(18, showDoc.Params.GetProperty("selection").GetProperty("startLineNumber").GetInt32()); // 0-based line 17

        // Test CodeLens: ▶ 运行测试 / 🐞 调试测试 with live pass/fail badges
        Assert.True(ext.Host!.Capabilities.CodeLens);
        var codeLensRegistration = Assert.Single(host.EventsNamed("languageFeatureRegistered"),
            static e => e.Params.GetProperty("kind").GetString() == "codeLens" && e.Params.ToString().Contains("\"csharp\"", StringComparison.Ordinal));
        Assert.Single(host.EventsNamed("languageFeatureRegistered"),
            static e => e.Params.GetProperty("kind").GetString() == "codeLens" && e.Params.ToString().Contains("\"msbuild\"", StringComparison.Ordinal));
        var lenses = ext.TestCodeLens!.ProvideCodeLenses("csharp", xunitFile, XunitSource);
        // 1 class (2 lenses) + 2 methods (4 lenses) = 6 CodeLenses
        Assert.Equal(6, lenses.Count);
        Assert.Equal("▶ 运行测试", lenses[0].Command!.Title);
        Assert.Equal("🐞 调试测试", lenses[1].Command!.Title);
        Assert.Contains("✓ 运行测试 (15ms)", lenses[2].Command!.Title, StringComparison.Ordinal);
        Assert.Contains("✗ 运行测试 (42ms)", lenses[4].Command!.Title, StringComparison.Ordinal);

        // The same lenses over the protocol (provideCodeLenses on the mirrored document)
        await host.OpenDocumentAsync(xunitFile);
        var wire = await host.RequestAsync("provideCodeLenses", new JsonObject
        {
            ["handle"] = codeLensRegistration.Params.GetProperty("handle").GetInt32(),
            ["uri"] = new Uri(xunitFile).AbsoluteUri,
        });
        var wireLenses = wire.GetProperty("lenses").EnumerateArray().ToList();
        Assert.Equal(6, wireLenses.Count);
        Assert.Equal(5, wireLenses[0].GetProperty("startLineNumber").GetInt32()); // class MathTests (1-based)
        Assert.Equal("awacode.csharp.test.runAtCursor", wireLenses[2].GetProperty("commandId").GetString());
        Assert.Equal(8, wireLenses[2].GetProperty("startLineNumber").GetInt32());
        Assert.Contains("✓ 运行测试 (15ms)", wireLenses[2].GetProperty("commandTitle").GetString(), StringComparison.Ordinal);
        Assert.Equal("Suite.Tests.MathTests.AddsCorrectly",
            JsonNode.Parse(wireLenses[2].GetProperty("commandArgumentsJson").GetString()!)![0]!["fqn"]!.GetValue<string>());
        Assert.Contains("✗ 运行测试 (42ms)", wireLenses[4].GetProperty("commandTitle").GetString(), StringComparison.Ordinal);
    }
}
