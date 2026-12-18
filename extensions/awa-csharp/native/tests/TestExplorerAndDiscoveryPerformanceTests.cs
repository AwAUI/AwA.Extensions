using System.Diagnostics;
using AwA.Code.Extensibility;
using AwaCSharp;

namespace AwaCSharp.Tests;

public sealed class TestExplorerAndDiscoveryPerformanceTests
{
    private static List<DiscoveredTestCase> GenerateSyntheticTests(
        int projectCount,
        int namespacesPerProject,
        int classesPerNamespace,
        int methodsPerClass)
    {
        var list = new List<DiscoveredTestCase>(projectCount * namespacesPerProject * classesPerNamespace * methodsPerClass);
        for (int p = 0; p < projectCount; p++)
        {
            string projName = $"Suite.Project{p:D2}.Tests";
            string projPath = $"/repo/tests/{projName}/{projName}.csproj";
            for (int n = 0; n < namespacesPerProject; n++)
            {
                string ns = $"{projName}.Area{n:D2}";
                for (int c = 0; c < classesPerNamespace; c++)
                {
                    string cls = $"Feature{c:D3}Tests";
                    string filePath = $"/repo/tests/{projName}/Area{n:D2}/{cls}.cs";
                    for (int m = 0; m < methodsPerClass; m++)
                    {
                        string method = $"TestMethod_{m:D2}";
                        string fqn = $"{ns}.{cls}.{method}";
                        list.Add(new DiscoveredTestCase
                        {
                            Id = $"{projPath}::{fqn}",
                            Fqn = fqn,
                            ProjectName = projName,
                            ProjectPath = projPath,
                            FilePath = filePath,
                            Line = 10 + m * 5,
                            ClassLine = 5,
                            Namespace = ns,
                            ClassName = cls,
                            MethodName = method,
                            Framework = "xunit",
                            IsParameterized = false,
                            DataCaseCount = 0,
                            Attributes = ["Fact"],
                        });
                    }
                }
            }
        }
        return list;
    }

    [Fact]
    public void TestExplorer_DefaultCollapsibleStates_SmallVsLargeSuites()
    {
        var model = new CSharpWorkspaceModel();
        using var manager = new CSharpTestManager(model);
        using var provider = new TestExplorerProvider(manager, TimeSpan.Zero);

        // 1. Small single-project, single-namespace suite (<= 50 tests):
        // Project=Expanded, Namespace=Expanded, Class=Collapsed.
        manager.SetDiscoveredTests(GenerateSyntheticTests(1, 1, 2, 3)); // 6 tests
        var smallProjects = provider.GetChildren(null);
        Assert.Single(smallProjects);
        Assert.Equal(TreeItemCollapsibleState.Expanded, smallProjects[0].Collapsible);

        var smallNamespaces = provider.GetChildren(smallProjects[0]);
        Assert.Single(smallNamespaces);
        Assert.Equal(TreeItemCollapsibleState.Expanded, smallNamespaces[0].Collapsible);

        var smallClasses = provider.GetChildren(smallNamespaces[0]);
        Assert.Equal(2, smallClasses.Count);
        Assert.All(smallClasses, c => Assert.Equal(TreeItemCollapsibleState.Collapsed, c.Collapsible));

        // 2. Single project with multiple namespaces (> 1 namespace):
        // Project=Expanded (<= 50 tests), Namespaces=Collapsed, Classes=Collapsed.
        manager.SetDiscoveredTests(GenerateSyntheticTests(1, 3, 2, 2)); // 12 tests
        var multiNsProjects = provider.GetChildren(null);
        Assert.Single(multiNsProjects);
        Assert.Equal(TreeItemCollapsibleState.Expanded, multiNsProjects[0].Collapsible);
        var multiNs = provider.GetChildren(multiNsProjects[0]);
        Assert.Equal(3, multiNs.Count);
        Assert.All(multiNs, ns => Assert.Equal(TreeItemCollapsibleState.Collapsed, ns.Collapsible));

        // 3. Multiple projects (> 1 project): Projects=Collapsed, Namespaces=Collapsed, Classes=Collapsed.
        manager.SetDiscoveredTests(GenerateSyntheticTests(2, 1, 1, 2)); // 4 tests across 2 projects
        var multiProj = provider.GetChildren(null);
        Assert.Equal(2, multiProj.Count);
        Assert.All(multiProj, p => Assert.Equal(TreeItemCollapsibleState.Collapsed, p.Collapsible));

        // 4. Large single-project suite (5,000 tests across 200 classes):
        // Project=Collapsed, Namespaces=Collapsed, Classes=Collapsed!
        manager.SetDiscoveredTests(GenerateSyntheticTests(1, 10, 20, 25)); // 5,000 tests, 200 classes
        var largeProjects = provider.GetChildren(null);
        Assert.Single(largeProjects);
        Assert.Equal(TreeItemCollapsibleState.Collapsed, largeProjects[0].Collapsible);

        var largeNamespaces = provider.GetChildren(largeProjects[0]);
        Assert.Equal(10, largeNamespaces.Count);
        Assert.All(largeNamespaces, ns => Assert.Equal(TreeItemCollapsibleState.Collapsed, ns.Collapsible));

        var largeClasses = provider.GetChildren(largeNamespaces[0]);
        Assert.Equal(20, largeClasses.Count);
        Assert.All(largeClasses, c => Assert.Equal(TreeItemCollapsibleState.Collapsed, c.Collapsible));
    }

    [Fact]
    public void TestExplorer_IndexedHierarchy_Handles5000TestsAcross200ClassesFast()
    {
        var model = new CSharpWorkspaceModel();
        using var manager = new CSharpTestManager(model);
        using var provider = new TestExplorerProvider(manager, TimeSpan.Zero);

        var tests = GenerateSyntheticTests(projectCount: 2, namespacesPerProject: 10, classesPerNamespace: 10, methodsPerClass: 25);
        Assert.Equal(5000, tests.Count); // 2 projects * 10 ns * 10 classes = 200 classes * 25 methods = 5,000 tests

        manager.SetDiscoveredTests(tests);

        // Ingest outcomes for a subset to exercise bottom-up aggregate caching too.
        var trxResults = new List<TrxTestCaseResult>(200);
        for (int i = 0; i < 200; i++)
        {
            trxResults.Add(new TrxTestCaseResult(
                TestId: $"id-{i}",
                TestName: tests[i].MethodName,
                Fqn: tests[i].Fqn,
                Outcome: i % 10 == 0 ? TestOutcomeState.Failed : TestOutcomeState.Passed,
                DurationMs: 5,
                ErrorMessage: null,
                StackTrace: null,
                StackFrames: [],
                Stdout: null));
        }
        manager.IngestTrxReport(new ParsedTrxReport("Failed", 200, 200, 180, 20, 0, trxResults));

        var sw = Stopwatch.StartNew();

        // Traverse the entire 5,000-test hierarchy across all 200 classes!
        int totalMethodsVisited = 0;
        var projects = provider.GetChildren(null);
        Assert.Equal(2, projects.Count);
        Assert.All(projects, p => Assert.Equal(TreeItemCollapsibleState.Collapsed, p.Collapsible));
        Assert.Contains("✓180", projects[0].Description);
        Assert.Contains("✗20", projects[0].Description);
        Assert.Contains("1000ms", projects[0].Description);

        foreach (var proj in projects)
        {
            var namespaces = provider.GetChildren(proj);
            Assert.Equal(10, namespaces.Count);
            foreach (var ns in namespaces)
            {
                var classes = provider.GetChildren(ns);
                Assert.Equal(10, classes.Count);
                foreach (var cls in classes)
                {
                    Assert.Equal(TreeItemCollapsibleState.Collapsed, cls.Collapsible);
                    var methods = provider.GetChildren(cls);
                    Assert.Equal(25, methods.Count);
                    totalMethodsVisited += methods.Count;
                }
            }
        }

        sw.Stop();
        Assert.Equal(5000, totalMethodsVisited);
        // Structure index should only have been built ONCE across all 223 GetChildren calls!
        Assert.Equal(1, provider.IndexBuildCount);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"Full 5,000-test tree traversal took {sw.ElapsedMilliseconds}ms (expected < 1000ms)");
    }

    [Fact]
    public async Task TestExplorer_DebouncesRapidDidChangeTestsBursts()
    {
        var model = new CSharpWorkspaceModel();
        using var manager = new CSharpTestManager(model);
        using var provider = new TestExplorerProvider(manager, TimeSpan.FromMilliseconds(40));

        int refreshCount = 0;
        var refreshedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.RefreshDispatched += () =>
        {
            Interlocked.Increment(ref refreshCount);
            refreshedTcs.TrySetResult();
        };

        for (int i = 0; i < 50; i++)
        {
            manager.SetTestState(new TestCaseRunState
            {
                Fqn = $"Ns.Cls.Test{i}",
                Outcome = TestOutcomeState.Passed,
                DurationMs = 1,
                LastRunAt = 1,
            });
        }

        await refreshedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(80);

        Assert.Equal(1, Volatile.Read(ref refreshCount));
    }

    /// <summary>
    /// Test "12." of test/csharp-extension.test.mjs: discovery of 5,000 tests plus 40 rapid state updates coalesce
    /// into one debounced refresh, then the default-collapsed tree is fully traversed off a single index build.
    /// </summary>
    [Fact]
    public async Task Test12_DiscoveryAndStateBurstCoalesce_ThenCollapsedIndexedTraversal()
    {
        var model = new CSharpWorkspaceModel();
        using var manager = new CSharpTestManager(model);
        using var provider = new TestExplorerProvider(manager); // default 75 ms debounce

        int refreshEvents = 0;
        provider.RefreshDispatched += () => Interlocked.Increment(ref refreshEvents);

        var synthetic = GenerateSyntheticTests(projectCount: 2, namespacesPerProject: 10, classesPerNamespace: 10, methodsPerClass: 25);
        Assert.Equal(5000, synthetic.Count);
        manager.SetDiscoveredTests(synthetic);
        for (int i = 0; i < 40; i++)
        {
            manager.SetTestState(new TestCaseRunState
            {
                Fqn = synthetic[i].Fqn,
                Outcome = i % 5 == 0 ? TestOutcomeState.Failed : TestOutcomeState.Passed,
                DurationMs = 3,
                LastRunAt = 1,
            });
        }
        await Task.Delay(300);
        Assert.Equal(1, Volatile.Read(ref refreshEvents)); // rapid discovery + 40 state updates -> 1 debounced refresh

        long buildCountBefore = provider.IndexBuildCount;
        var sw = Stopwatch.StartNew();
        var projNodes = provider.GetChildren(null);
        Assert.Equal(2, projNodes.Count);
        Assert.All(projNodes, static p => Assert.Equal(TreeItemCollapsibleState.Collapsed, p.Collapsible));
        Assert.Contains("✓32", projNodes[0].Description, StringComparison.Ordinal);
        Assert.Contains("✗8", projNodes[0].Description, StringComparison.Ordinal);

        int visitedMethods = 0;
        foreach (var p in projNodes)
        {
            var nsNodes = provider.GetChildren(p);
            Assert.Equal(10, nsNodes.Count);
            Assert.All(nsNodes, static ns => Assert.Equal(TreeItemCollapsibleState.Collapsed, ns.Collapsible));
            foreach (var ns in nsNodes)
            {
                var clsNodes = provider.GetChildren(ns);
                Assert.Equal(10, clsNodes.Count);
                Assert.All(clsNodes, static c => Assert.Equal(TreeItemCollapsibleState.Collapsed, c.Collapsible));
                foreach (var cls in clsNodes)
                {
                    var methods = provider.GetChildren(cls);
                    Assert.Equal(25, methods.Count);
                    visitedMethods += methods.Count;
                }
            }
        }
        sw.Stop();
        Assert.Equal(5000, visitedMethods);
        Assert.Equal(1, provider.IndexBuildCount - buildCountBefore); // hierarchy index built once across the traversal
        Assert.True(sw.ElapsedMilliseconds < 1000, $"Full 5,000-test tree traversal took {sw.ElapsedMilliseconds}ms");
    }

    /// <summary>Test "12.": after activation, a workspace holding only a production project discovers no tests.</summary>
    [Fact]
    public async Task Test12_ActivationSkipsNonTestProjectDuringBackgroundDiscovery()
    {
        using var temp = new SolutionTempDir("awa-perf-");
        temp.Write(Path.Combine("src", "HugeLib", "HugeLib.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        temp.Write(Path.Combine("src", "HugeLib", "NotTests.cs"),
            "using Xunit;\nnamespace HugeLib;\npublic class NotTests { [Fact] public void ShouldBeSkipped() {} }\n");

        await using var host = await NativeHostHarness.StartAsync(temp.PathName);
        Assert.Single(host.Extension.WorkspaceModel!.GetSnapshot()!.Projects);
        Assert.Empty(host.Extension.TestManager!.GetDiscoveredTests());
        var info = Assert.Single(host.Extension.TestExplorer!.GetChildren(null));
        Assert.Equal(TestTreeNodeKind.Info, info.Kind);
    }

    [Fact]
    public void TestDiscovery_SkipsNonTestProjects_AndHasSafeFallbackWithoutCsproj()
    {
        using var temp = new SolutionTempDir("awa-test-skip-");
        // Non-test library project containing a fake [Fact]-like method (must be skipped!)
        temp.Write(Path.Combine("src", "App.Core", "App.Core.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        temp.Write(Path.Combine("src", "App.Core", "ProductionCode.cs"), """
            using Xunit;
            namespace App.Core;
            public class ProductionCode
            {
                [Fact]
                public void NotATestProjectMethod() { }
            }
            """);

        var model = new CSharpWorkspaceModel();
        var snapOnlyProd = model.Scan([temp.PathName]);
        Assert.Single(snapOnlyProd.Projects);
        Assert.False(snapOnlyProd.Projects[0].IsTestProject);

        // When .csproj files exist and none are test projects, do NOT scan production projects!
        var discoveredProdOnly = TestDiscovery.DiscoverTestsInWorkspace(model, snapOnlyProd);
        Assert.Empty(discoveredProdOnly);

        // Add a real test project -> ONLY the test project is scanned.
        temp.Write(Path.Combine("tests", "App.UnitTests", "App.UnitTests.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"xunit.v3\" Version=\"3.0.0\" /></ItemGroup></Project>");
        temp.Write(Path.Combine("tests", "App.UnitTests", "RealTests.cs"), """
            using Xunit;
            namespace App.UnitTests;
            public class RealTests
            {
                [Fact]
                public void Works() { }
            }
            """);
        // Ignored artifacts dir inside test project must also be skipped.
        temp.Write(Path.Combine("tests", "App.UnitTests", "artifacts", "IgnoredTests.cs"), """
            using Xunit;
            namespace App.UnitTests;
            public class IgnoredTests { [Fact] public void ShouldSkip() { } }
            """);

        var snapWithTest = model.Scan([temp.PathName]);
        var discoveredWithTest = TestDiscovery.DiscoverTestsInWorkspace(model, snapWithTest);
        var single = Assert.Single(discoveredWithTest);
        Assert.Equal("App.UnitTests.RealTests.Works", single.Fqn);

        // Safe fallback when NO .csproj exists at all (loose .cs test files)
        using var looseTemp = new SolutionTempDir("awa-test-loose-");
        looseTemp.Write("StandaloneTests.cs", """
            using Xunit;
            namespace Loose;
            public class StandaloneTests
            {
                [Fact]
                public void LooseTestFound() { }
            }
            """);
        var looseSnap = model.Scan([looseTemp.PathName]);
        Assert.Empty(looseSnap.Projects);
        var looseDiscovered = TestDiscovery.DiscoverTestsInWorkspace(model, looseSnap);
        var looseSingle = Assert.Single(looseDiscovered);
        Assert.Equal("Loose.StandaloneTests.LooseTestFound", looseSingle.Fqn);
    }

    [Fact]
    public async Task AsyncScanAndDiscovery_CoalesceAndRunOffThread()
    {
        using var temp = new SolutionTempDir("awa-async-scan-");
        temp.Write(Path.Combine("tests", "Big.Tests", "Big.Tests.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><IsTestProject>true</IsTestProject></PropertyGroup></Project>");
        for (int i = 0; i < 24; i++)
        {
            temp.Write(Path.Combine("tests", "Big.Tests", $"Suite{i:D2}Tests.cs"), $$"""
                using Xunit;
                namespace Big.Tests;
                public class Suite{{i:D2}}Tests
                {
                    [Fact]
                    public void CaseA() { }
                    [Fact]
                    public void CaseB() { }
                }
                """);
        }

        var model = new CSharpWorkspaceModel();
        var snap = await model.ScanAsync([temp.PathName]);
        Assert.Single(snap.Projects);

        using var manager = new CSharpTestManager(model);
        var discovered = await manager.DiscoverWorkspaceTestsAsync(existingSnapshot: snap);
        Assert.Equal(48, discovered.Count);
        // Verify deterministic sorting
        Assert.Equal("Big.Tests.Suite00Tests.CaseA", discovered[0].Fqn);
        Assert.Equal("Big.Tests.Suite23Tests.CaseB", discovered[^1].Fqn);
    }

    [Fact]
    public void DiscoverTestsInSource_FastPrecheckSkipsNonTestFilesWithoutParsing()
    {
        // Large file with no test attributes returns immediately.
        var bigNonTest = string.Join('\n', Enumerable.Range(0, 2000).Select(i => $"public class Model{i} {{ public int Id {{ get; set; }} }}"));
        var sw = Stopwatch.StartNew();
        var found = TestDiscovery.DiscoverTestsInSource(bigNonTest, "/repo/Models.cs");
        sw.Stop();
        Assert.Empty(found);
        Assert.True(sw.ElapsedMilliseconds < 200, $"Non-test file precheck took {sw.ElapsedMilliseconds}ms");
    }
}
