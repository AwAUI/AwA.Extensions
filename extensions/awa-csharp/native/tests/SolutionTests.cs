using System.Text.Json.Nodes;
using AwaCSharp;

namespace AwaCSharp.Tests;

/// <summary>Creates a unique temp directory and deletes it on dispose.</summary>
internal sealed class SolutionTempDir : IDisposable
{
    public SolutionTempDir(string prefix)
    {
        PathName = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(PathName);
    }

    public string PathName { get; }

    public string Write(string relativePath, string content)
    {
        string full = Path.Combine(PathName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(PathName, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal static class RealAwaCode
{
    /// <summary>The sibling AwA.Code checkout (read-only), or null when absent.</summary>
    public static string? Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "extensions", "awa-csharp")))
                {
                    string candidate = Path.GetFullPath(Path.Combine(dir.FullName, "..", "AwA.Code"));
                    return Directory.Exists(candidate) ? candidate : null;
                }
                dir = dir.Parent;
            }
            string fallback = "/Users/token/code/AwA.Code";
            return Directory.Exists(fallback) ? fallback : null;
        }
    }
}

public class SolutionTests
{
    private const string AcmeSln = """
        Microsoft Visual Studio Solution File, Format Version 12.00
        Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "src", "src", "{11111111-1111-1111-1111-111111111111}"
        EndProject
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Acme.Core", "src\Acme.Core\Acme.Core.csproj", "{22222222-2222-2222-2222-222222222222}"
        EndProject
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Acme.App", "src\Acme.App\Acme.App.csproj", "{33333333-3333-3333-3333-333333333333}"
        EndProject
        Global
        	GlobalSection(NestedProjects) = preSolution
        		{22222222-2222-2222-2222-222222222222} = {11111111-1111-1111-1111-111111111111}
        		{33333333-3333-3333-3333-333333333333} = {11111111-1111-1111-1111-111111111111}
        	EndGlobalSection
        EndGlobal

        """;

    // ------------------------------------------------------------------ 2. Solution & MSBuild parsing

    [Fact]
    public void ParseSlnx_RealAwaCodeSolution_ReadOnly()
    {
        if (RealAwaCode.Root is not { } root || !File.Exists(Path.Combine(root, "AwA.Code.slnx")))
            return;
        string slnx = Path.Combine(root, "AwA.Code.slnx");
        var parsed = SolutionParser.ParseSlnx(File.ReadAllText(slnx), slnx);
        Assert.Equal("slnx", parsed.Format);
        Assert.Equal("AwA.Code", parsed.Name);
        var names = parsed.Projects.Select(p => p.Name).ToList();
        Assert.Contains("AwA.Code.Core", names);
        Assert.Contains("AwA.Code.Desktop", names);
        Assert.Contains("AwA.Code.Tests", names);
        var core = parsed.Projects.First(p => p.Name == "AwA.Code.Core");
        Assert.Equal("/src/", core.FolderPath);
        Assert.Equal(Path.Combine(root, "src", "AwA.Code.Core", "AwA.Code.Core.csproj"), core.FullPath);
    }

    [Fact]
    public void ParseSlnx_NestedFoldersCommentsAndBuildTypes()
    {
        const string xml = """
            <Solution>
              <Configurations>
                <BuildType Name="Staging" />
                <BuildType Name="Debug" />
                <Platform Name="x64" />
              </Configurations>
              <!-- <Project Path="commented/Out.csproj" /> -->
              <Folder Name="/src/">
                <Project Path=".\src\Lib\Lib.csproj" />
                <Folder Name="Nested">
                  <Project Path='src/Nested/Deep.fsproj' />
                </Folder>
              </Folder>
              <Folder Name="/empty/" />
              <Project Path="Root.csproj" />
              <Project />
            </Solution>
            """;
        string slnPath = Path.Combine(Path.GetTempPath(), "x", "My.slnx");
        var parsed = SolutionParser.ParseSlnx(xml, slnPath);

        Assert.Equal("My", parsed.Name);
        Assert.Equal(["Debug", "Release", "Staging"], parsed.Configurations);
        Assert.Equal(["src", "Nested", "empty"], parsed.Folders.Select(f => f.Name));
        Assert.Equal(["/src/", "/src/Nested/", "/empty/"], parsed.Folders.Select(f => f.Path));
        Assert.Equal(["Lib", "Deep", "Root"], parsed.Projects.Select(p => p.Name));
        Assert.Equal("src/Lib/Lib.csproj", parsed.Projects[0].RelativePath);
        Assert.Equal("/src/", parsed.Projects[0].FolderPath);
        Assert.Equal("/src/Nested/", parsed.Projects[1].FolderPath);
        Assert.Null(parsed.Projects[2].FolderPath);
        Assert.Equal(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "x", "src", "Lib", "Lib.csproj")), parsed.Projects[0].FullPath);
    }

    [Fact]
    public void ParseSln_FoldersNestingGuidsAndConfigurations()
    {
        string content = AcmeSln.Insert(AcmeSln.LastIndexOf("EndGlobal", StringComparison.Ordinal), """
            	GlobalSection(SolutionConfigurationPlatforms) = preSolution
            		Debug|Any CPU = Debug|Any CPU
            		Release|Any CPU = Release|Any CPU
            		Profile|x64 = Profile|x64
            	EndGlobalSection

            """);
        string slnPath = Path.Combine(Path.GetTempPath(), "acme", "Acme.sln");
        var parsed = SolutionParser.ParseSln(content, slnPath);

        Assert.Equal("sln", parsed.Format);
        Assert.Equal("Acme", parsed.Name);
        var folder = Assert.Single(parsed.Folders);
        Assert.Equal("src", folder.Name);
        Assert.Equal("/src/", folder.Path);
        Assert.Equal("11111111-1111-1111-1111-111111111111", folder.Guid);
        Assert.Equal(["Acme.Core", "Acme.App"], parsed.Projects.Select(p => p.Name));
        Assert.All(parsed.Projects, p => Assert.Equal("/src/", p.FolderPath));
        Assert.Equal("src/Acme.Core/Acme.Core.csproj", parsed.Projects[0].RelativePath);
        Assert.Equal("FAE04EC0-301F-11D3-BF4B-00C04F79EFBC", parsed.Projects[0].TypeGuid);
        Assert.Equal(["Debug", "Release", "Profile"], parsed.Configurations);

        var noConfig = SolutionParser.ParseSln(AcmeSln, slnPath);
        Assert.Equal(["Debug", "Release"], noConfig.Configurations);
    }

    [Fact]
    public void WorkspaceScan_SyntheticSlnCpmBuildPropsGlobalJson()
    {
        using var temp = new SolutionTempDir("awa-csharp-sln-");
        string root = temp.PathName;
        temp.Write("global.json", """{"sdk":{"version":"11.0.100","rollForward":"latestMinor"}}""");
        temp.Write("Directory.Build.props", "<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework><LangVersion>15</LangVersion><Nullable>enable</Nullable></PropertyGroup></Project>");
        temp.Write("Directory.Packages.props", "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup><ItemGroup><PackageVersion Include=\"Serilog\" Version=\"4.2.0\" /><GlobalPackageReference Include=\"Nerdbank.GitVersioning\" Version=\"3.7.115\" /></ItemGroup></Project>");
        temp.Write(Path.Combine("src", "Acme.Core", "Acme.Core.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><RootNamespace>Acme.CustomCore</RootNamespace></PropertyGroup><ItemGroup><PackageReference Include=\"Serilog\" /></ItemGroup></Project>");
        temp.Write(Path.Combine("src", "Acme.App", "Acme.App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\Acme.Core\\Acme.Core.csproj\" /><PackageReference Include=\"Serilog\" VersionOverride=\"4.3.0\" /></ItemGroup></Project>");
        temp.Write("Acme.sln", AcmeSln);
        // Ignored directories are not scanned.
        temp.Write(Path.Combine("bin", "Ignored.csproj"), "<Project />");
        temp.Write(Path.Combine(".hidden", "Hidden.csproj"), "<Project />");

        var model = new CSharpWorkspaceModel();
        var snap = model.Scan([root]);

        Assert.Same(snap, model.GetSnapshot());
        Assert.Equal([root], snap.WorkspaceRoots);
        Assert.Equal(2, snap.Projects.Count);
        var core = snap.Projects.Single(p => p.Name == "Acme.Core");
        var app = snap.Projects.Single(p => p.Name == "Acme.App");
        Assert.Equal("cpm", core.PackageReferences.Single(p => p.Id == "Serilog").VersionSource);
        Assert.Equal("4.2.0", core.PackageReferences.Single(p => p.Id == "Serilog").ResolvedVersion);
        Assert.Equal("4.3.0", app.PackageReferences.Single(p => p.Id == "Serilog").ResolvedVersion);
        Assert.Equal("override", app.PackageReferences.Single(p => p.Id == "Serilog").VersionSource);
        var gpr = core.PackageReferences.Single(p => p.Id == "Nerdbank.GitVersioning");
        Assert.Equal("global", gpr.VersionSource);
        Assert.Equal("All", gpr.PrivateAssets);
        Assert.Equal(["net11.0"], core.TargetFrameworks);
        Assert.Equal("15", core.LangVersion);
        Assert.Equal("enable", core.Nullable);
        Assert.Equal("Acme.CustomCore", core.RootNamespace);
        Assert.True(app.IsExecutable);
        Assert.False(core.IsExecutable);
        Assert.Equal(Path.Combine(root, "Directory.Build.props"), core.DirectoryBuildPropsPath);
        Assert.Equal(Path.Combine(root, "Directory.Packages.props"), core.DirectoryPackagesPropsPath);
        Assert.Equal(Path.Combine(root, "src", "Acme.Core", "Acme.Core.csproj"), app.ProjectReferences.Single().FullPath);

        Assert.Equal(["Acme.Core"], snap.DependencyGraph["Acme.App"]);
        Assert.Empty(snap.DependencyGraph["Acme.Core"]);
        Assert.Equal("11.0.100", snap.GlobalJson?.SdkVersion);
        Assert.Equal("latestMinor", snap.GlobalJson?.RollForward);
        Assert.True(Assert.Single(snap.DirectoryPackagesProps).ManagePackageVersionsCentrally);
        Assert.Single(snap.DirectoryBuildProps);
        Assert.Equal(Path.Combine(root, "Acme.sln"), snap.ActiveSolution?.FilePath);
        Assert.Equal("Debug", snap.SelectedConfiguration);
        Assert.Equal("", snap.SelectedTargetFramework);

        Assert.Equal(
            "Acme.CustomCore.Services.v2_api._01_event",
            NamespaceResolver.ResolveCSharpNamespace(Path.Combine(root, "src", "Acme.Core", "Services", "v2-api", "01-event", "Order.cs"), core));

        // Owning project resolution picks the deepest project directory.
        Assert.Same(core, model.FindOwningProject(Path.Combine(root, "src", "Acme.Core", "Services", "Order.cs")));
        Assert.Null(model.FindOwningProject(Path.Combine(root, "README.md")));

        temp.Write(Path.Combine("src", "Acme.Core", "Order.cs"), "class Order {}");
        temp.Write(Path.Combine("src", "Acme.Core", "obj", "Gen.cs"), "class Gen {}");
        temp.Write(Path.Combine("src", "Acme.App", "Program.CS"), "");
        var csFiles = model.FindAllCSharpFiles([root]);
        Assert.Equal(2, csFiles.Count);
        Assert.Single(model.FindAllCSharpFiles([root], maxFiles: 1));
    }

    [Fact]
    public async Task WorkspaceScan_StatePreferencesAndSlnxFirst()
    {
        using var temp = new SolutionTempDir("awa-csharp-state-");
        string root = temp.PathName;
        temp.Write("B.sln", AcmeSln);
        temp.Write("A.sln", AcmeSln);
        temp.Write("Z.slnx", "<Solution><Project Path=\"src/Acme.Core/Acme.Core.csproj\" /></Solution>");
        temp.Write(Path.Combine("src", "Acme.Core", "Acme.Core.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net10.0;net11.0;$(Extra)</TargetFrameworks></PropertyGroup></Project>");

        var model = new CSharpWorkspaceModel();
        var first = model.Scan([root, Path.Combine(root, "does-not-exist")]);
        Assert.Equal([root], first.WorkspaceRoots);
        Assert.Equal(["Z.slnx", "A.sln", "B.sln"], first.Solutions.Select(s => Path.GetFileName(s.FilePath)));
        Assert.Equal("Z", first.ActiveSolution?.Name);
        Assert.Equal(["net10.0", "net11.0"], first.Projects.Single().TargetFrameworks);

        var byDefault = model.Scan([root], new WorkspaceScanOptions { DefaultSolutionSetting = "B.sln", DefaultConfiguration = "Release", DefaultTargetFramework = "net10.0" });
        Assert.Equal("B", byDefault.ActiveSolution?.Name);
        Assert.Equal("Release", byDefault.SelectedConfiguration);
        Assert.Equal("net10.0", byDefault.SelectedTargetFramework);

        var state = new InMemoryStateStore();
        await state.UpdateAsync(CSharpWorkspaceModel.StateActiveSolution, JsonValue.Create(Path.Combine(root, "A.sln")));
        await state.UpdateAsync(CSharpWorkspaceModel.StateActiveConfiguration, JsonValue.Create("Debug"));
        await state.UpdateAsync(CSharpWorkspaceModel.StateActiveTfm, JsonValue.Create("net11.0"));
        var byState = model.Scan([root], new WorkspaceScanOptions { WorkspaceState = state, DefaultSolutionSetting = "B.sln", DefaultConfiguration = "Release", DefaultTargetFramework = "net10.0" });
        Assert.Equal("A", byState.ActiveSolution?.Name);
        Assert.Equal("Debug", byState.SelectedConfiguration);
        Assert.Equal("net11.0", byState.SelectedTargetFramework);
    }

    [Fact]
    public void ParseCsproj_SdkTestDetectionAndAttributes()
    {
        string path = Path.Combine(Path.GetTempPath(), "p", "Acme.Web.UnitTests.csproj");
        var web = SolutionParser.ParseCsproj("""
            <Project>
              <Sdk Name="Microsoft.NET.Sdk.Web" Version="1.0" />
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <!-- <TargetFramework>net8.0</TargetFramework> -->
                <TargetFramework>net11.0</TargetFramework>
                <AssemblyName>Acme.Web</AssemblyName>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Update="Moq">
                  <Version>4.20.0</Version>
                  <PrivateAssets>all</PrivateAssets>
                </PackageReference>
                <PackageReference Include="" Update="Ignored" Version="1.0.0" />
                <ProjectReference Include="../Lib/Lib.vbproj" />
                <ProjectReference Include="" />
              </ItemGroup>
            </Project>
            """, path);
        Assert.Equal("Microsoft.NET.Sdk.Web", web.Sdk);
        Assert.Equal(["net11.0"], web.TargetFrameworks);
        Assert.Equal("Acme.Web", web.AssemblyName);
        Assert.Equal("Acme.Web", web.RootNamespace);
        Assert.Equal("Exe", web.OutputType);
        Assert.True(web.IsExecutable);
        Assert.True(web.IsTestProject);
        Assert.Equal("csharp", web.Language);
        Assert.Equal("Acme.Web.UnitTests", web.Name);
        Assert.Equal(["xunit", "Moq"], web.PackageReferences.Select(p => p.Id));
        Assert.Equal("4.20.0", web.PackageReferences[1].ResolvedVersion);
        Assert.Equal("inline", web.PackageReferences[1].VersionSource);
        Assert.Equal("all", web.PackageReferences[1].PrivateAssets);
        var lib = Assert.Single(web.ProjectReferences);
        Assert.Equal("Lib", lib.Name);

        var explicitNotTest = SolutionParser.ParseCsproj(
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><IsTestProject>false</IsTestProject><OutputType>WinExe</OutputType></PropertyGroup><ItemGroup><PackageReference Include=\"NUnit\" /></ItemGroup></Project>",
            Path.Combine(Path.GetTempPath(), "p", "Tool.Tests.fsproj"));
        Assert.False(explicitNotTest.IsTestProject);
        Assert.True(explicitNotTest.IsExecutable);
        Assert.Equal("fsharp", explicitNotTest.Language);
        Assert.Equal("unspecified", explicitNotTest.PackageReferences[0].VersionSource);
        Assert.Null(explicitNotTest.PackageReferences[0].ResolvedVersion);

        var cpmOff = new DirectoryPackagesPropsInfo
        {
            FilePath = "/x/Directory.Packages.props",
            ManagePackageVersionsCentrally = false,
            PackageVersions = new Dictionary<string, string> { ["NUnit"] = "4.0.0" },
        };
        var noCpm = SolutionParser.ParseCsproj("<Project><ItemGroup><PackageReference Include=\"nunit\" /></ItemGroup></Project>", "/x/Lib.csproj", null, cpmOff);
        Assert.Equal("unspecified", noCpm.PackageReferences[0].VersionSource);
        Assert.Equal("/x/Directory.Packages.props", noCpm.DirectoryPackagesPropsPath);
        Assert.Null(noCpm.Sdk);
        Assert.Equal("Library", noCpm.OutputType);
    }

    [Fact]
    public void ParseDirectoryProps_And_GlobalJson()
    {
        var packages = SolutionParser.ParseDirectoryPackagesProps("""
            <Project>
              <PropertyGroup><ManagePackageVersionsCentrally>False</ManagePackageVersionsCentrally></PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="A" Version="1.0.0" />
                <PackageVersion Update="B"><Version>2.0.0</Version></PackageVersion>
                <PackageVersion Include="NoVersion" />
                <GlobalPackageReference Include="G" />
              </ItemGroup>
            </Project>
            """, "/r/Directory.Packages.props");
        Assert.False(packages.ManagePackageVersionsCentrally);
        Assert.Equal("1.0.0", packages.PackageVersions["A"]);
        Assert.Equal("2.0.0", packages.PackageVersions["B"]);
        Assert.False(packages.PackageVersions.ContainsKey("NoVersion"));
        Assert.Equal(new GlobalPackageReferenceInfo("G", null), Assert.Single(packages.GlobalPackageReferences));
        Assert.True(SolutionParser.ParseDirectoryPackagesProps("<Project />", "x").ManagePackageVersionsCentrally);

        var build = SolutionParser.ParseDirectoryBuildProps("<Project><PropertyGroup><Authors>Me</Authors><Unknown>x</Unknown><Company></Company></PropertyGroup></Project>", "/r/Directory.Build.props");
        Assert.Equal("Me", build.Properties["Authors"]);
        Assert.Single(build.Properties);

        var gj = SolutionParser.ParseGlobalJson("""{"sdk":{"version":"10.0.100","allowPrerelease":true,"rollForward":5}}""", "/r/global.json");
        Assert.Equal("10.0.100", gj.SdkVersion);
        Assert.True(gj.AllowPrerelease);
        Assert.Null(gj.RollForward);
        var bad = SolutionParser.ParseGlobalJson("{ not json", "/r/global.json");
        Assert.Equal("/r/global.json", bad.FilePath);
        Assert.Null(bad.SdkVersion);
        Assert.Null(bad.AllowPrerelease);
    }

    // ------------------------------------------------------------------ 5. project.assets.json

    [Fact]
    public void AssetsGraph_RealAwaCodeAssets_ReadOnly()
    {
        if (RealAwaCode.Root is not { } root)
            return;
        string coreAssets = Path.Combine(root, "src", "AwA.Code.Core", "obj", "project.assets.json");
        if (File.Exists(coreAssets))
        {
            var g = AssetsGraphParser.LoadProjectAssetsGraph(Path.Combine(root, "src", "AwA.Code.Core", "AwA.Code.Core.csproj"));
            Assert.Contains(g.RestoreStatus, new[] { "restored", "stale" });
            Assert.NotEmpty(g.TargetFrameworks);
            var tfm = g.TargetFrameworks[0];
            Assert.Contains(g.Targets[tfm].Frameworks, f => f.Name == "Microsoft.NETCore.App");
        }
        string testAssets = Path.Combine(root, "tests", "AwA.Code.Tests", "obj", "project.assets.json");
        if (File.Exists(testAssets))
        {
            var g = AssetsGraphParser.LoadProjectAssetsGraph(Path.Combine(root, "tests", "AwA.Code.Tests", "AwA.Code.Tests.csproj"));
            var t = g.Targets[g.TargetFrameworks[0]];
            Assert.Contains(t.DirectPackages, p => p.Id.Equals("xunit", StringComparison.OrdinalIgnoreCase) || p.Id.StartsWith("xunit.v3", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(t.ProjectReferences, r => r.Name == "AwA.Code.Core" && r.IsDirect);
            // xunit (v2 and v3) ships its Roslyn analyzers in the transitive xunit.analyzers package.
            Assert.Contains(t.Analyzers, a => a.PackageId == "xunit.analyzers");
        }
    }

    private const string SyntheticAssets = """
        {
          "version": 4,
          "targets": {
            "net10.0": {
              "Serilog.AspNetCore/9.0.0": { "type": "package", "dependencies": { "Serilog": "4.2.0", "Serilog.Sinks.Console": "6.0.0" } },
              "Serilog/4.2.0": { "type": "package" },
              "Serilog.Sinks.Console/6.0.0": { "type": "package", "dependencies": { "Serilog": "4.2.0" } },
              "Acme.Shared/1.0.0": { "type": "project" }
            },
            "net11.0": {
              "Serilog.AspNetCore/9.0.0": { "type": "package", "dependencies": { "Serilog": "4.2.0" } },
              "Serilog/4.2.0": { "type": "package" },
              "Roslynator.Analyzers/4.12.0": { "type": "package" }
            }
          },
          "libraries": {
            "Acme.Shared/1.0.0": { "type": "project", "msbuildProject": "../Acme.Shared/Acme.Shared.csproj" },
            "Roslynator.Analyzers/4.12.0": {
              "type": "package",
              "path": "roslynator.analyzers/4.12.0",
              "files": ["analyzers/dotnet/cs/Roslynator.CSharp.Analyzers.dll", "analyzers/dotnet/cs/Roslynator.Core.dll", "analyzers/dotnet/vb/Roslynator.VB.dll", "lib/net8.0/Roslynator.dll"]
            }
          },
          "projectFileDependencyGroups": {
            "net10.0": ["Serilog.AspNetCore >= 9.0.0", "Acme.Shared >= 1.0.0"],
            "net11.0": ["Serilog.AspNetCore >= 9.0.0", "Roslynator.Analyzers >= 4.12.0"]
          },
          "packageFolders": { "/nonexistent/.nuget/packages/": {} },
          "project": {
            "restore": { "SdkAnalysisLevel": "11.0.100", "sources": { "https://api.nuget.org/v3/index.json": {} } },
            "frameworks": {
              "net10.0": { "frameworkReferences": { "Microsoft.NETCore.App": { "privateAssets": "all" } } },
              "net11.0": { "frameworkReferences": { "Microsoft.NETCore.App": { "privateAssets": "all" }, "Microsoft.AspNetCore.App": { "privateAssets": "none" } } }
            }
          }
        }
        """;

    [Fact]
    public void AssetsGraph_SyntheticMultiTfm_RestoreHealth()
    {
        using var temp = new SolutionTempDir("awa-assets-");
        string csprojPath = temp.Write("MultiApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        string assetsPath = temp.Write(Path.Combine("obj", "project.assets.json"), SyntheticAssets);
        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(csprojPath, now.AddSeconds(-5));
        File.SetLastWriteTimeUtc(assetsPath, now);

        var restored = AssetsGraphParser.LoadProjectAssetsGraph(csprojPath);
        Assert.Equal("restored", restored.RestoreStatus);
        Assert.Equal("Restored (up to date)", restored.RestoreMessage);
        Assert.Equal(["net10.0", "net11.0"], restored.TargetFrameworks);
        Assert.Equal(4d, restored.FormatVersion);
        Assert.Equal("11.0.100", restored.SdkAnalysisLevel);
        Assert.Equal(["https://api.nuget.org/v3/index.json"], restored.Sources);
        Assert.Equal(["/nonexistent/.nuget/packages/"], restored.PackageFolders);
        Assert.Equal(assetsPath, restored.AssetsFilePath);

        var net10 = restored.Targets["net10.0"];
        var direct = Assert.Single(net10.DirectPackages);
        Assert.Equal("Serilog.AspNetCore", direct.Id);
        Assert.Equal(">= 9.0.0", direct.RequestedRange);
        Assert.True(direct.IsDirect);
        Assert.Equal(2, direct.Dependencies.Count);
        Assert.Equal(["Serilog", "Serilog.Sinks.Console"], direct.Dependencies.Select(d => d.Id));
        Assert.Equal("Serilog", direct.Dependencies[1].Dependencies[0].Id);
        Assert.Equal("4.2.0", direct.Dependencies[1].Dependencies[0].RequestedRange);
        Assert.False(direct.Dependencies[0].IsDirect);
        var shared = Assert.Single(net10.ProjectReferences);
        Assert.Equal("Acme.Shared", shared.Name);
        Assert.True(shared.IsDirect);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(temp.PathName)!, "Acme.Shared", "Acme.Shared.csproj"), shared.FullPath);
        Assert.Equal(["Serilog", "Serilog.AspNetCore", "Serilog.Sinks.Console"], net10.AllPackages.Select(p => p.Id));
        Assert.Equal(["Serilog", "Serilog.Sinks.Console"], net10.AllPackages[1].DependencyIds);

        var net11 = restored.Targets["net11.0"];
        Assert.Equal(["Microsoft.AspNetCore.App", "Microsoft.NETCore.App"], net11.Frameworks.Select(f => f.Name));
        Assert.Equal("none", net11.Frameworks[0].PrivateAssets);
        Assert.Equal(2, net11.Analyzers.Count);
        Assert.Equal(["Roslynator.Core", "Roslynator.CSharp.Analyzers"], net11.Analyzers.Select(a => a.AssemblyName)); // localeCompare order
        Assert.All(net11.Analyzers, a => Assert.Null(a.FullPath));
        Assert.Equal(2, net11.DirectPackages.Single(p => p.Id == "Roslynator.Analyzers").AnalyzerCount);

        // Bump csproj mtime → stale.
        File.SetLastWriteTimeUtc(csprojPath, now.AddSeconds(5));
        var stale = AssetsGraphParser.LoadProjectAssetsGraph(csprojPath);
        Assert.Equal("stale", stale.RestoreStatus);
        Assert.Equal("Project file modified after last restore. Run `dotnet restore`.", stale.RestoreMessage);

        // Directory.Packages.props newer than assets → stale.
        File.SetLastWriteTimeUtc(csprojPath, now.AddSeconds(-5));
        string props = temp.Write("Directory.Packages.props", "<Project />");
        File.SetLastWriteTimeUtc(props, now.AddSeconds(5));
        var cpmStale = AssetsGraphParser.LoadProjectAssetsGraph(csprojPath, props);
        Assert.Equal("stale", cpmStale.RestoreStatus);
        Assert.Equal("Directory.Packages.props modified after last restore. Run `dotnet restore`.", cpmStale.RestoreMessage);

        // Corrupt assets.
        File.WriteAllText(assetsPath, "{ \"targets\": ");
        var corrupt = AssetsGraphParser.LoadProjectAssetsGraph(csprojPath);
        Assert.Equal("corrupt", corrupt.RestoreStatus);
        Assert.StartsWith("Malformed project.assets.json: ", corrupt.RestoreMessage);
        Assert.Empty(corrupt.TargetFrameworks);

        // Missing assets.
        File.Delete(assetsPath);
        var missing = AssetsGraphParser.LoadProjectAssetsGraph(csprojPath);
        Assert.Equal("missing", missing.RestoreStatus);
        Assert.Equal("obj/project.assets.json not found. Run `dotnet restore` to populate dependencies.", missing.RestoreMessage);
    }

    [Fact]
    public void AssetsGraph_FallbackRootsCyclesAndRidTargets()
    {
        const string json = """
            {
              "targets": {
                "net11.0/osx-arm64": {
                  "A/1.0.0": { "type": "package", "dependencies": { "B": "1.0.0" } },
                  "B/1.0.0": { "type": "package", "dependencies": { "A": "1.0.0" } },
                  "C/2.0.0": { "type": "package", "dependencies": { "B": "[1.0.0]" } },
                  "D/3.0.0": { "type": "package" }
                }
              },
              "libraries": {
                "D/3.0.0": { "files": ["analyzers/D.Analyzer.dll", "analyzers/dotnet/D.Common.dll", "analyzers/dotnet/fs/D.FSharp.dll"] }
              },
              "project": { "frameworks": { "net11.0": { "frameworkReferences": { "Microsoft.NETCore.App": {} } } } }
            }
            """;
        var g = AssetsGraphParser.ParseProjectAssetsJson(json, "/repo/App/App.csproj");
        Assert.Equal(Path.GetFullPath("/repo/App/obj/project.assets.json"), g.AssetsFilePath);
        Assert.Null(g.FormatVersion);
        var t = g.Targets["net11.0/osx-arm64"];
        // RID target falls back to the base TFM's framework references.
        Assert.Null(Assert.Single(t.Frameworks).PrivateAssets);
        // No dependency groups: roots are packages nobody depends on (C, D); A and B form a cycle.
        Assert.Equal(["C", "D"], t.DirectPackages.Select(p => p.Id));
        var c = t.DirectPackages[0];
        Assert.Null(c.RequestedRange);
        var b = Assert.Single(c.Dependencies);
        Assert.Equal("[1.0.0]", b.RequestedRange);
        var a = Assert.Single(b.Dependencies);
        var bAgain = Assert.Single(a.Dependencies);
        Assert.Equal("B", bAgain.Id);
        Assert.Empty(bAgain.Dependencies);
        Assert.Equal(["D.Analyzer", "D.Common"], t.Analyzers.Select(x => x.AssemblyName));
        Assert.Equal(2, t.DirectPackages[1].AnalyzerCount);
        Assert.All(t.AllPackages, p => Assert.False(p.IsDirect));
    }

    // ------------------------------------------------------------------ 6. launchSettings.json

    private const string LaunchSettingsJsonc = """
        {
          // JSONC comments + URLs containing // + trailing commas must parse cleanly!
          "profiles": {
            "https": {
              "commandName": "Project",
              "dotnetRunMessages": true,
              "launchBrowser": true,
              "launchUrl": "swagger",
              "applicationUrl": "https://localhost:7042;http://localhost:5042",
              "commandLineArgs": "--urls \"https://localhost:7042\" --verbose",
              "environmentVariables": {
                "ASPNETCORE_ENVIRONMENT": "Development",
                "RETRIES": 3,
                "FLAG": false,
                "UNSET": null,
              },
            },
            /* block comment */
            "ProductionSim": {
              "commandName": "Project",
              "applicationUrl": "http://localhost:8080",
              "environmentVariables": {
                "ASPNETCORE_ENVIRONMENT": "Production"
              }
            }
          }
        }
        """;

    [Fact]
    public async Task LaunchSettings_LoadParseAndPersistProfile()
    {
        using var temp = new SolutionTempDir("awa-debug-");
        string csprojPath = temp.Write(Path.Combine("src", "WebApi", "WebApi.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        string missingLs = Path.Combine(temp.PathName, "src", "WebApi", "Properties", "launchSettings.json");

        var missing = LaunchSettingsParser.LoadProjectLaunchSettings(csprojPath);
        Assert.False(missing.Exists);
        Assert.Null(missing.Error);
        Assert.Empty(missing.Profiles);
        Assert.Equal(missingLs, missing.FilePath);

        temp.Write(Path.Combine("src", "WebApi", "Properties", "launchSettings.json"), LaunchSettingsJsonc);
        var parsed = LaunchSettingsParser.LoadProjectLaunchSettings(csprojPath);
        Assert.True(parsed.Exists);
        Assert.Null(parsed.Error);
        Assert.Equal(2, parsed.Profiles.Count);
        Assert.Equal("https", parsed.DefaultProfileName);
        var https = parsed.Profiles[0];
        Assert.Equal(["https://localhost:7042", "http://localhost:5042"], https.ApplicationUrls);
        Assert.True(https.LaunchBrowser);
        Assert.True(https.DotnetRunMessages);
        Assert.Equal("swagger", https.LaunchUrl);
        Assert.Equal("Development", https.EnvironmentVariables["ASPNETCORE_ENVIRONMENT"]);
        Assert.Equal("3", https.EnvironmentVariables["RETRIES"]);
        Assert.Equal("false", https.EnvironmentVariables["FLAG"]);
        Assert.False(https.EnvironmentVariables.ContainsKey("UNSET"));
        Assert.Equal(["--urls", "https://localhost:7042", "--verbose"], LaunchSettingsParser.SplitCommandLineArgs(https.CommandLineArgs));
        Assert.Equal("Production", parsed.Profiles[1].EnvironmentVariables["ASPNETCORE_ENVIRONMENT"]);
        Assert.False(parsed.Profiles[1].LaunchBrowser);
        Assert.Null(parsed.Profiles[1].LaunchUrl);

        var state = new InMemoryStateStore();
        Assert.Null(LaunchSettingsParser.GetSavedLaunchProfile(state, csprojPath));
        Assert.Null(LaunchSettingsParser.GetSavedLaunchProfile(null, csprojPath));
        await LaunchSettingsParser.SaveLaunchProfileAsync(state, csprojPath, "ProductionSim");
        await LaunchSettingsParser.SaveLaunchProfileAsync(state, Path.Combine(temp.PathName, "Other.csproj"), "x");
        await LaunchSettingsParser.SaveLaunchProfileAsync(null, csprojPath, "ignored");
        Assert.Equal("ProductionSim", LaunchSettingsParser.GetSavedLaunchProfile(state, csprojPath));
        Assert.Equal("x", LaunchSettingsParser.GetSavedLaunchProfile(state, Path.Combine(temp.PathName, "Other.csproj")));
    }

    [Fact]
    public void LaunchSettings_ParseEdgeCases()
    {
        var noProject = LaunchSettingsParser.ParseLaunchSettingsJson("""{"profiles":{"Docker":{"commandName":"Docker"},"IIS":{"commandName":"IISExpress","applicationUrl":"  "},"bad":5}}""", "f");
        Assert.Equal(["Docker", "IIS"], noProject.Profiles.Select(p => p.Name));
        Assert.Equal("Docker", noProject.DefaultProfileName);
        Assert.Null(noProject.Profiles[1].ApplicationUrl);
        Assert.Empty(noProject.Profiles[1].ApplicationUrls);

        var defaults = LaunchSettingsParser.ParseLaunchSettingsJson("""{"profiles":{"p":{}}}""", "f");
        Assert.Equal("Project", defaults.Profiles[0].CommandName);

        var noProfiles = LaunchSettingsParser.ParseLaunchSettingsJson("{}", "f");
        Assert.Empty(noProfiles.Profiles);
        Assert.Null(noProfiles.DefaultProfileName);
        Assert.Null(noProfiles.Error);

        var broken = LaunchSettingsParser.ParseLaunchSettingsJson("{ \"profiles\": { ", "f");
        Assert.True(broken.Exists);
        Assert.StartsWith("Failed to parse launchSettings.json: ", broken.Error);
    }

    [Fact]
    public void StripJsonComments_PreservesStrings()
    {
        Assert.Equal(
            "{\"url\":\"http://x//y\",\"s\":\"a,]\\\"/*\" }",
            LaunchSettingsParser.StripJsonCommentsAndTrailingCommas("{\"url\":\"http://x//y\",\"s\":\"a,]\\\"/*\", // c\n}").Replace("\n", ""));
        Assert.Equal("[1,2]", LaunchSettingsParser.StripJsonCommentsAndTrailingCommas("[1,/* x */2,]"));
        Assert.Equal("{}", LaunchSettingsParser.StripJsonCommentsAndTrailingCommas("{}/* unterminated"));
    }

    [Fact]
    public void SplitCommandLineArgs_Quotes()
    {
        Assert.Empty(LaunchSettingsParser.SplitCommandLineArgs(null));
        Assert.Empty(LaunchSettingsParser.SplitCommandLineArgs("   "));
        Assert.Equal(["a b", "c", "d\"e", "it's"], LaunchSettingsParser.SplitCommandLineArgs("'a b'  c \"d\\\"e\" \"it's\""));
        Assert.Equal(["x\\y"], LaunchSettingsParser.SplitCommandLineArgs("x\\y"));
    }

    // ------------------------------------------------------------------ namespace resolver

    [Fact]
    public void NamespaceResolver_SanitizeAndValidate()
    {
        Assert.Equal("v2_api", NamespaceResolver.SanitizeNamespaceSegment("v2-api"));
        Assert.Equal("_01_event", NamespaceResolver.SanitizeNamespaceSegment("01-event"));
        Assert.Equal("AwA.Core", NamespaceResolver.SanitizeNamespaceSegment(" AwA.Core "));
        Assert.Equal("@class.@namespace", NamespaceResolver.SanitizeNamespaceSegment("class.namespace"));
        Assert.Equal("_x", NamespaceResolver.SanitizeNamespaceSegment("__x"));
        Assert.Equal("_", NamespaceResolver.SanitizeNamespaceSegment("-"));
        Assert.Equal("a.b", NamespaceResolver.SanitizeNamespaceSegment("a..b"));
        Assert.Equal("", NamespaceResolver.SanitizeNamespaceSegment("   "));

        Assert.True(NamespaceResolver.IsValidCSharpIdentifier("_Foo1"));
        Assert.True(NamespaceResolver.IsValidCSharpIdentifier(" Foo "));
        Assert.False(NamespaceResolver.IsValidCSharpIdentifier("1Foo"));
        Assert.False(NamespaceResolver.IsValidCSharpIdentifier("class"));
        Assert.False(NamespaceResolver.IsValidCSharpIdentifier(""));
        Assert.False(NamespaceResolver.IsValidCSharpIdentifier(null));

        Assert.Equal("Type name cannot be empty / 请输入有效的 C# 类型名称。", NamespaceResolver.ValidateCSharpItemName("  "));
        Assert.Equal("Must be a valid C# identifier (letters, digits, underscore; cannot start with a digit).", NamespaceResolver.ValidateCSharpItemName("9Lives.cs"));
        Assert.Equal("'class' is a C# reserved keyword.", NamespaceResolver.ValidateCSharpItemName("class.cs"));
        Assert.Null(NamespaceResolver.ValidateCSharpItemName("OrderService.cs"));
        Assert.Null(NamespaceResolver.ValidateCSharpItemName("OrderService"));
    }

    [Fact]
    public void NamespaceResolver_ResolveNamespace()
    {
        string projDir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ns", "My-App"));
        var project = new ParsedProject { FilePath = Path.Combine(projDir, "My-App.csproj"), Name = "My-App", AssemblyName = "My-App", RootNamespace = "" };

        Assert.Equal("MyApp", NamespaceResolver.ResolveCSharpNamespace(Path.Combine(projDir, "A.cs")));
        Assert.Equal("Fallback.Ns", NamespaceResolver.ResolveCSharpNamespace(Path.Combine(projDir, "A.cs"), null, "Fallback.Ns"));
        Assert.Equal("MyApp", NamespaceResolver.ResolveCSharpNamespace(Path.Combine(projDir, "A.cs"), null, ""));
        Assert.Equal("My_App", NamespaceResolver.ResolveCSharpNamespace(Path.Combine(projDir, "A.cs"), project));
        Assert.Equal("My_App.Models.Dto", NamespaceResolver.ResolveCSharpNamespace(Path.Combine(projDir, "Models", "Dto"), project));
        Assert.Equal("My_App.@class", NamespaceResolver.ResolveCSharpNamespace(Path.Combine(projDir, "class", "X.CS"), project));
        Assert.Equal("My_App", NamespaceResolver.ResolveCSharpNamespace(Path.Combine(projDir, "..", "Other", "X.cs"), project));
        Assert.Equal("Fb", NamespaceResolver.ResolveCSharpNamespace(Path.Combine(projDir, "X.cs"), project with { RootNamespace = "...", AssemblyName = "" }, "Fb"));
    }
}
