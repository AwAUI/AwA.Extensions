using System.Diagnostics;
using AwaCSharp;

namespace AwaCSharp.Tests;

/// <summary>Structure edits of .slnx / .sln / .slnf and project files: right result, and nothing else in the file changes.</summary>
public sealed class SolutionEditingTests
{
    private const string Slnx = """
        <Solution>
          <!-- keep me -->
          <Configurations>
            <Platform Name="x64" />
          </Configurations>
          <Folder Name="/src/" />
          <Folder Name="/src/libs/">
            <Project Path="src/Core/Core.csproj" />
          </Folder>
          <Folder Name="/docs/">
            <File Path="README.md" />
          </Folder>
          <Project Path="tools/Gen/Gen.csproj" />
        </Solution>

        """;

    private const string Sln = """

        Microsoft Visual Studio Solution File, Format Version 12.00
        # Visual Studio Version 17
        Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "src", "src", "{11111111-1111-1111-1111-111111111111}"
        EndProject
        Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "libs", "libs", "{22222222-2222-2222-2222-222222222222}"
        EndProject
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Core", "src\Core\Core.csproj", "{33333333-3333-3333-3333-333333333333}"
        EndProject
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Gen", "tools\Gen\Gen.csproj", "{44444444-4444-4444-4444-444444444444}"
        EndProject
        Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "docs", "docs", "{55555555-5555-5555-5555-555555555555}"
        	ProjectSection(SolutionItems) = preProject
        		README.md = README.md
        	EndProjectSection
        EndProject
        Global
        	GlobalSection(SolutionConfigurationPlatforms) = preSolution
        		Debug|Any CPU = Debug|Any CPU
        	EndGlobalSection
        	GlobalSection(ProjectConfigurationPlatforms) = postSolution
        		{33333333-3333-3333-3333-333333333333}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
        		{44444444-4444-4444-4444-444444444444}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
        	EndGlobalSection
        	GlobalSection(NestedProjects) = preSolution
        		{22222222-2222-2222-2222-222222222222} = {11111111-1111-1111-1111-111111111111}
        		{33333333-3333-3333-3333-333333333333} = {22222222-2222-2222-2222-222222222222}
        	EndGlobalSection
        EndGlobal

        """;

    private static string Source(bool slnx, bool crlf = false) => (slnx ? Slnx : Sln).ReplaceLineEndings(crlf ? "\r\n" : "\n");

    private static ParsedSolution Parse(string text, bool slnx) =>
        slnx ? SolutionParser.ParseSlnx(text, "/s/x.slnx") : SolutionParser.ParseSln(text, "/s/x.sln");

    private static string FolderOf(string text, bool slnx, string project) =>
        SolutionFileEditor.Normalize(Parse(text, slnx).Projects.Single(p => p.Name == project).FolderPath);

    private static string[] Folders(string text, bool slnx) =>
        [.. SolutionExplorerProvider.CollectAllFolderPaths(Parse(text, slnx)).Order(StringComparer.Ordinal)];

    private static string[] Items(string text, bool slnx) =>
        [.. Parse(text, slnx).Items.Select(static i => i.FolderPath + i.RelativePath)];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParsesFoldersProjectsAndItems(bool slnx)
    {
        string text = Source(slnx);
        Assert.Equal(["/docs/", "/src/", "/src/libs/"], Folders(text, slnx));
        Assert.Equal("/src/libs/", FolderOf(text, slnx, "Core"));
        Assert.Equal("/", FolderOf(text, slnx, "Gen"));
        Assert.Equal(["/docs/README.md"], Items(text, slnx));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void EditsOnlyAddOrRemoveTheAffectedLines(bool slnx, bool crlf)
    {
        string text = Source(slnx, crlf);
        string added = SolutionFileEditor.AddFolder(text, slnx, "/tests/unit/");
        Assert.Equal(["/docs/", "/src/", "/src/libs/", "/tests/", "/tests/unit/"], Folders(added, slnx));
        Assert.Equal(added, SolutionFileEditor.AddFolder(added, slnx, "/tests/unit/"));
        Assert.Empty(text.Split('\n').Except(added.Split('\n')));
        Assert.Equal(crlf ? added.Count(static c => c == '\n') : 0, added.Split("\r\n").Length - 1);

        string moved = SolutionFileEditor.MoveProject(added, slnx, "tools/Gen/Gen.csproj", "/tests/unit/");
        Assert.Equal("/tests/unit/", FolderOf(moved, slnx, "Gen"));
        Assert.Equal("/src/libs/", FolderOf(moved, slnx, "Core"));
        string back = SolutionFileEditor.MoveProject(moved, slnx, @"tools\Gen\Gen.csproj", "/");
        Assert.Equal("/", FolderOf(back, slnx, "Gen"));
        Assert.Equal(crlf ? back.Count(static c => c == '\n') : 0, back.Split("\r\n").Length - 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RenamingAFolderKeepsItsContent(bool slnx)
    {
        string text = SolutionFileEditor.RenameFolder(Source(slnx), slnx, "/src/", "source");
        Assert.Equal(["/docs/", "/source/", "/source/libs/"], Folders(text, slnx));
        Assert.Equal("/source/libs/", FolderOf(text, slnx, "Core"));
        Assert.Throws<SolutionEditException>(() => SolutionFileEditor.RenameFolder(text, slnx, "/source/", "docs"));
        Assert.Throws<SolutionEditException>(() => SolutionFileEditor.RenameFolder(text, slnx, "/missing/", "x"));
        Assert.Throws<SolutionEditException>(() => SolutionFileEditor.RenameFolder(text, slnx, "/docs/", "a/b"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemovingAFolderLiftsProjectsAndSubfolders(bool slnx)
    {
        string text = SolutionFileEditor.RemoveFolder(Source(slnx), slnx, "/src/");
        Assert.Equal(["/docs/", "/libs/"], Folders(text, slnx));
        Assert.Equal("/libs/", FolderOf(text, slnx, "Core"));
        Assert.Equal(2, Parse(text, slnx).Projects.Count);

        text = SolutionFileEditor.RemoveFolder(text, slnx, "/docs/");
        Assert.Equal(["/libs/"], Folders(text, slnx));
        Assert.Empty(Items(text, slnx));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemovingAFolderThatContainsItsOwnNameKeepsTheInnerOne(bool slnx)
    {
        string text = SolutionFileEditor.MoveProject(Source(slnx), slnx, "tools/Gen/Gen.csproj", "/a/a/");
        text = SolutionFileEditor.RemoveFolder(text, slnx, "/a/");
        Assert.Contains("/a/", Folders(text, slnx));
        Assert.DoesNotContain("/a/a/", Folders(text, slnx));
        Assert.Equal("/a/", FolderOf(text, slnx, "Gen"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SolutionItemsAreLinkedAndUnlinked(bool slnx)
    {
        string text = SolutionFileEditor.AddItem(Source(slnx), slnx, "/docs/", "docs/a & b.md");
        text = SolutionFileEditor.AddItem(text, slnx, "/", ".editorconfig");
        text = SolutionFileEditor.AddItem(text, slnx, "/", ".editorconfig");
        Assert.Equal(["/Solution Items/.editorconfig", "/docs/README.md", "/docs/docs/a & b.md"], Items(text, slnx).Order(StringComparer.Ordinal));
        text = SolutionFileEditor.RemoveItem(text, slnx, "/docs/", "README.md");
        text = SolutionFileEditor.RemoveItem(text, slnx, "/docs/", "docs/a & b.md");
        Assert.Equal(["/Solution Items/.editorconfig"], Items(text, slnx));
        Assert.Contains("/docs/", Folders(text, slnx));
    }

    /// <summary>The SDK is the judge: it must read the edited file and still list every project.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DotnetReadsTheEditedSolution(bool slnx)
    {
        using var temp = new SolutionTempDir("awa-sln-edit-");
        foreach (string p in (string[])["src/Core/Core.csproj", "tools/Gen/Gen.csproj"])
            temp.Write(p, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        string text = SolutionFileEditor.MoveProject(Source(slnx), slnx, "tools/Gen/Gen.csproj", "/tests/unit/");
        text = SolutionFileEditor.RemoveFolder(text, slnx, "/src/");
        text = SolutionFileEditor.RenameFolder(text, slnx, "/tests/", "checks");
        text = SolutionFileEditor.AddItem(text, slnx, "/", ".editorconfig");
        string path = temp.Write(slnx ? "x.slnx" : "x.sln", text);

        string projects = await DotnetAsync("sln", path, "list");
        Assert.Contains("Core.csproj", projects, StringComparison.Ordinal);
        Assert.Contains("Gen.csproj", projects, StringComparison.Ordinal);
        string folders = (await DotnetAsync("sln", path, "list", "--solution-folders")).Replace('\\', '/');
        foreach (string folder in (string[])["libs", "checks/unit", "Solution Items", "docs"])
            Assert.Contains(folder, folders, StringComparison.Ordinal);
    }

    private static async Task<string> DotnetAsync(params string[] args)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, output + await error);
        return output;
    }

    [Fact]
    public void SolutionFilterShowsTheIncludedPartOfTheBaseSolution()
    {
        using var temp = new SolutionTempDir("awa-slnf-");
        const string project = "<Project Sdk=\"Microsoft.NET.Sdk\" />";
        temp.Write("src/Core/Core.csproj", project);
        temp.Write("tools/Gen/Gen.csproj", project);
        string solution = temp.Write("x.slnx", Slnx);
        string filterPath = Path.Join(temp.PathName, "filters", "core.slnf");
        string json = SolutionFilterFile.Build(filterPath, solution, ["src/Core/Core.csproj"]);
        Assert.Contains(@"..\\x.slnx", json, StringComparison.Ordinal);
        Assert.Contains(@"src\\Core\\Core.csproj", json, StringComparison.Ordinal);
        temp.Write("filters/core.slnf", json);

        var snapshot = new CSharpWorkspaceModel().Scan([temp.PathName]);
        Assert.Equal(["x", "core"], snapshot.Solutions.Select(static s => s.Name));
        Assert.Equal("x", snapshot.ActiveSolution!.Name);
        var filter = snapshot.Solutions[1];
        Assert.Equal("slnf", filter.Format);
        Assert.Equal(solution, filter.EditPath);
        Assert.Equal("Core", Assert.Single(filter.Projects).Name);
        Assert.Equal(["/src/", "/src/libs/"], filter.Folders.Select(static f => SolutionFileEditor.Normalize(f.Path)));
        Assert.Null(SolutionFilterFile.Parse("{ nope", filterPath));
    }

    // ------------------------------------------------------------------ project files

    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">

          <PropertyGroup Condition="'$(Configuration)' == 'Release'">
            <Nullable>disable</Nullable>
          </PropertyGroup>
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework> <!-- tfm -->
          </PropertyGroup>

          <ItemGroup>
            <PackageReference Include="Serilog" Version="4.2.0" />
            <PackageReference Include="Pinned" Version="[1.0.0,2.0.0)" />
            <PackageReference Include="Shared">
              <Version>1.0.0</Version>
              <PrivateAssets>all</PrivateAssets>
            </PackageReference>
            <PackageReference Include="ByProperty" Version="$(LibVersion)" />
          </ItemGroup>
          <ItemGroup Condition="'$(OS)' == 'Windows_NT'">
            <PackageReference Include="WinOnly" Version="1.0.0" />
            <ProjectReference Include="..\Win\Win.csproj" />
          </ItemGroup>
        </Project>
        """;

    [Fact]
    public void PropertiesAreEditedInPlaceAndNeverInConditionalGroups()
    {
        Assert.Null(ProjectFileEditor.GetProperty(Project, "Nullable"));
        string xml = ProjectFileEditor.SetProperty(Project, "Nullable", "enable");
        Assert.Contains("<Nullable>disable</Nullable>", xml, StringComparison.Ordinal);
        Assert.Equal("enable", ProjectFileEditor.GetProperty(xml, "Nullable"));
        Assert.Equal(Project, ProjectFileEditor.SetProperty(xml, "Nullable", ""));

        string multi = ProjectFileEditor.SetProperty(Project, "TargetFramework", "net10.0;net11.0");
        Assert.Contains("<TargetFrameworks>net10.0;net11.0</TargetFrameworks> <!-- tfm -->", multi, StringComparison.Ordinal);
        Assert.Equal("net10.0;net11.0", ProjectFileEditor.GetProperty(multi, "TargetFramework"));
        Assert.Equal(Project, ProjectFileEditor.SetProperty(multi, "TargetFramework", "net11.0"));
        Assert.Contains("a &lt; b &amp; c", ProjectFileEditor.SetProperty(Project, "Description", "a < b & c"), StringComparison.Ordinal);
        Assert.Throws<SolutionEditException>(() => ProjectFileEditor.SetProperty("<Project><PropertyGroup></Project>", "Nullable", "enable"));
    }

    [Fact]
    public void PackageEditsRespectVersionStyles()
    {
        Assert.Contains("Include=\"Serilog\" Version=\"4.3.0\"", ProjectFileEditor.SetPackageReference(Project, "serilog", "4.3.0"), StringComparison.Ordinal);
        Assert.Contains("<Version>2.0.0</Version>", ProjectFileEditor.SetPackageReference(Project, "Shared", "2.0.0"), StringComparison.Ordinal);
        Assert.Throws<SolutionEditException>(() => ProjectFileEditor.SetPackageReference(Project, "ByProperty", "2.0.0"));

        string added = ProjectFileEditor.SetPackageReference(Project, "New.Package", "1.2.3");
        int at = added.IndexOf("New.Package", StringComparison.Ordinal);
        Assert.InRange(at, added.IndexOf("ByProperty", StringComparison.Ordinal), added.IndexOf("Windows_NT", StringComparison.Ordinal));
        Assert.Equal(Project, ProjectFileEditor.RemovePackage(added, "New.Package"));

        foreach (string plain in (string[])["1.0.0", "2.0.0-rc.1+build"]) Assert.True(ProjectFileEditor.IsPlainVersion(plain));
        foreach (string? other in (string?[])["[1.0,2.0)", "1.*", "$(V)", "", null]) Assert.False(ProjectFileEditor.IsPlainVersion(other));
    }

    [Fact]
    public void ProjectReferencesAreAddedRemovedAndCheckedForCycles()
    {
        string xml = ProjectFileEditor.AddProjectReference(Project, "../Core/Core.csproj");
        Assert.Contains(@"<ProjectReference Include=""..\Core\Core.csproj"" />", xml, StringComparison.Ordinal);
        Assert.Equal(xml, ProjectFileEditor.AddProjectReference(xml, @"..\Core\Core.csproj"));
        Assert.Equal(Project, ProjectFileEditor.RemoveProjectReference(xml, "../Core/Core.csproj"));

        static ParsedProject P(string name, params string[] refs) => new()
        {
            FilePath = $"/w/{name}.csproj", Name = name,
            ProjectReferences = [.. refs.Select(static r => new ProjectReferenceInfo { FullPath = $"/w/{r}.csproj", Name = r })],
        };
        ParsedProject[] projects = [P("A", "B"), P("B", "C"), P("C"), P("D")];
        Assert.Equal(["C", "A", "B", "C"], ProjectFileEditor.FindReferenceCycle(projects, "/w/C.csproj", "/w/A.csproj"));
        Assert.Null(ProjectFileEditor.FindReferenceCycle(projects, "/w/A.csproj", "/w/D.csproj"));
        Assert.NotNull(ProjectFileEditor.FindReferenceCycle(projects, "/w/A.csproj", "/w/A.csproj"));
    }

    [Fact]
    public void FilesKeepTheirByteOrderMarkAndForeignEncodingsAreRefused()
    {
        using var temp = new SolutionTempDir("awa-text-");
        string path = Path.Join(temp.PathName, "a.csproj");
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. "<Project/>"u8]);
        Assert.True(TextFile.Edit(path, static t => t.Replace("/>", " />", StringComparison.Ordinal)));
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "<Project />"u8], File.ReadAllBytes(path));
        Assert.False(TextFile.Edit(path, static t => t));
        File.WriteAllBytes(path, [0xFF, 0xFE, (byte)'<', 0]);
        Assert.ThrowsAny<Exception>(() => TextFile.Edit(path, static t => t + " "));
        Assert.Equal([0xFF, 0xFE, (byte)'<', 0], File.ReadAllBytes(path));
    }
}
