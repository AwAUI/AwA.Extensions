using AwaUiStudio.Agent;
using AwaUiStudio.Diagnostics;
using AwaUiStudio.Projects;
using AwaUiStudio.Tools;

namespace AwaUiStudio.Tests;

public sealed class SessionDiscoveryTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("awaui-studio-sessions-");

    private string Workspace => Path.Combine(temp.FullName, "ws");

    private AgentWindow WriteMarker(string project, int pid, bool withLog = true, string? fileName = null)
    {
        var window = new AgentWindow(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), pid, project);
        var dir = Path.Combine(temp.FullName, "debug-v1");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, (fileName ?? window.Id) + ".json"),
            $$"""{"id":"{{window.Id}}","run":"{{window.Run}}","pid":{{pid}},"project":{{System.Text.Json.JsonSerializer.Serialize(project, Agent.AgentJsonContext.Default.String)}}}""");
        if (withLog)
            File.WriteAllText(Path.Combine(dir, window.Run + ".log"), "started\n");
        return window;
    }

    [Fact]
    public void ScanValidatesMarkersAndScopesToTheWorkspace()
    {
        string inside = Path.Combine(Workspace, "App", "App.csproj");
        string outside = Path.Combine(temp.FullName, "elsewhere", "Other", "Other.csproj");
        var live = WriteMarker(inside, 100);
        var dead = WriteMarker(inside, 200);
        var noLog = WriteMarker(inside, 100, withLog: false);
        WriteMarker(inside, 100, fileName: "renamed"); // Marker name must match its id.
        var foreign = WriteMarker(outside, 100);

        var discovery = new SessionDiscovery(Path.Combine(temp.FullName, "debug-v1"), (pid, _) => pid == 100);
        var sessions = discovery.Scan([Workspace]);

        Assert.Equal(4, sessions.Count);
        Assert.True(sessions.Single(s => s.Window.Id == live.Id).Alive);
        Assert.False(sessions.Single(s => s.Window.Id == dead.Id).Alive);
        Assert.False(sessions.Single(s => s.Window.Id == noLog.Id).Alive);
        Assert.False(sessions.Single(s => s.Window.Id == foreign.Id).InWorkspace);
        Assert.Equal([live.Id], discovery.LiveInWorkspace([Workspace]).Select(s => s.Window.Id));
    }

    [Fact]
    public void CleanRemovesOnlyStaleMarkers()
    {
        string project = Path.Combine(Workspace, "App", "App.csproj");
        var live = WriteMarker(project, 100);
        var dead = WriteMarker(project, 200);
        var discovery = new SessionDiscovery(Path.Combine(temp.FullName, "debug-v1"), (pid, _) => pid == 100);

        Assert.Equal(1, discovery.CleanStale(discovery.Scan([Workspace])));

        var dir = Path.Combine(temp.FullName, "debug-v1");
        Assert.True(File.Exists(Path.Combine(dir, live.Id + ".json")));
        Assert.False(File.Exists(Path.Combine(dir, dead.Id + ".json")));
        Assert.True(File.Exists(Path.Combine(dir, dead.Run + ".log"))); // Logs are never deleted.
    }

    [Fact]
    public void WorkspaceScopeAcceptsParentAndChildFolders()
    {
        var window = new AgentWindow(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), 1, Path.Combine(Workspace, "src", "App", "App.csproj"));
        Assert.True(SessionDiscovery.IsInWorkspace(window, [Workspace]));
        Assert.True(SessionDiscovery.IsInWorkspace(window, [Path.Combine(Workspace, "src", "App", "Pages")]));
        Assert.False(SessionDiscovery.IsInWorkspace(window, [Path.Combine(temp.FullName, "ws2")]));
    }

    [Fact]
    public void CurrentProcessIsAliveAndUnknownPidIsNot()
    {
        Assert.True(SessionDiscovery.IsProcessAlive(Environment.ProcessId, DateTime.UtcNow));
        // A pid that started after its marker was written was recycled by another program.
        Assert.False(SessionDiscovery.IsProcessAlive(Environment.ProcessId, DateTime.UtcNow.AddYears(-1)));
        Assert.False(SessionDiscovery.IsProcessAlive(int.MaxValue - 7, DateTime.UtcNow));
        Assert.False(SessionDiscovery.IsProcessAlive(0, DateTime.UtcNow));
    }

    [Fact]
    public void UnreachablePipeIsNotAliveAndItsMarkerIsPreservedWhileProcessLives()
    {
        string project = Path.Combine(Workspace, "App", "App.csproj");
        var unreachable = WriteMarker(project, 100);
        var dead = WriteMarker(project, 200);
        var discovery = new SessionDiscovery(
            Path.Combine(temp.FullName, "debug-v1"),
            isAlive: (pid, _) => pid == 100,
            isPipeAvailable: _ => false);

        var sessions = discovery.Scan([Workspace]);
        var liveProcSession = sessions.Single(s => s.Window.Id == unreachable.Id);
        Assert.False(liveProcSession.Alive);
        Assert.True(liveProcSession.ProcessAlive);
        Assert.Empty(discovery.LiveInWorkspace([Workspace]));

        // Only the dead process marker is deleted; the live process marker is left alone.
        Assert.Equal(1, discovery.CleanStale(sessions));
        var dir = Path.Combine(temp.FullName, "debug-v1");
        Assert.True(File.Exists(Path.Combine(dir, unreachable.Id + ".json")));
        Assert.False(File.Exists(Path.Combine(dir, dead.Id + ".json")));
    }

    [Theory]
    [InlineData("1234 (AwA.Code.Deskto) Z 1 1234 1234 0 -1", true)]
    [InlineData("1234 (weird (name) with spaces) Z 1 2", true)]
    [InlineData("1234 (app) X 1 2", true)]
    [InlineData("1234 (AwA.Code.Deskto) S 1 1234 1234 0 -1", false)]
    [InlineData("1234 (AwA.Code.Deskto) R 1 1234 1234 0 -1", false)]
    [InlineData("malformed", false)]
    public void LinuxZombieStatParsingDetectsZombieAndDeadStates(string stat, bool expectedZombie)
    {
        Assert.Equal(expectedZombie, SessionDiscovery.IsLinuxZombieStat(stat));
    }

    public void Dispose() => temp.Delete(recursive: true);
}

public sealed class ToolResolverTests
{
    private static string Abs(string path) => OperatingSystem.IsWindows() ? "C:" + path.Replace('/', '\\') : path;

    private static ToolEnvironment Env(HashSet<string> files, Dictionary<string, string>? vars = null, Dictionary<string, string>? texts = null, Dictionary<string, DateTime>? times = null) => new()
    {
        FileExists = files.Contains,
        GetVariable = name => vars is not null && vars.TryGetValue(name, out var v) ? v : null,
        ReadText = path => texts is not null && texts.TryGetValue(path, out var t) ? t : null,
        LastWriteTimeUtc = path => times is not null && times.TryGetValue(path, out var t) ? t : DateTime.MinValue,
        HomeDirectory = Abs("/home/u"),
        IsWindows = OperatingSystem.IsWindows(),
        IsMacOS = false,
    };

    private static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    [Fact]
    public void DotnetPrefersSettingThenDotnetRootAndIgnoresRelativePathEntries()
    {
        string configured = Abs("/opt/custom/" + Exe("dotnet"));
        string root = Path.Combine(Abs("/opt/dotnet"), Exe("dotnet"));
        string onPath = Path.Combine(Abs("/usr/bin"), Exe("dotnet"));
        var env = Env([configured, root, onPath, Path.Combine("rel", Exe("dotnet"))],
            new() { ["DOTNET_ROOT"] = Abs("/opt/dotnet"), ["PATH"] = string.Join(Path.PathSeparator, "rel", Abs("/usr/bin")) });

        Assert.Equal(configured, ToolResolver.FindDotnet(configured, env));
        Assert.Equal(root, ToolResolver.FindDotnet(null, env));
        Assert.Equal(root, ToolResolver.FindDotnet("relative/dotnet", env));
        var pathOnly = Env([onPath, Path.Combine("rel", Exe("dotnet"))], new() { ["PATH"] = string.Join(Path.PathSeparator, "rel", Abs("/usr/bin")) });
        Assert.Equal(onPath, ToolResolver.FindDotnet(null, pathOnly));
    }

    [Fact]
    public void CliFallsBackToALocalToolManifest()
    {
        string dotnet = Abs("/opt/dotnet/dotnet");
        string manifest = Path.Combine(Abs("/repo"), ".config", "dotnet-tools.json");
        var env = Env([manifest], texts: new()
        {
            [manifest] = """{ "version": 1, "tools": { "awaui.cli": { "version": "0.2.26", "commands": [ "awaui" ] } } }""",
        });

        var cli = ToolResolver.FindCli(null, Path.Combine(Abs("/repo"), "samples", "App"), dotnet, env);

        Assert.NotNull(cli);
        Assert.Equal(dotnet, cli.FileName);
        Assert.Equal(["awaui", "dev"], cli.With("dev"));

        string global = Path.Combine(Abs("/home/u"), ".dotnet", "tools", Exe("awaui"));
        var withGlobal = Env([manifest, global]);
        Assert.Equal(global, ToolResolver.FindCli(null, Abs("/repo"), dotnet, withGlobal)!.FileName);
    }

    [Fact]
    public void LanguageServerOrderIsSettingBundledThenNewestRepositoryBuild()
    {
        string dotnet = Abs("/opt/dotnet/dotnet");
        string ext = Abs("/ext");
        string bundled = Path.Combine(ext, "server", "awaui-lsp.dll");
        string repo = Abs("/src/AwAUI");
        string debug = Path.Combine(repo, "src", "tools", "AwAUI.LanguageServer", "bin", "Debug", "net10.0", "awaui-lsp.dll");
        string release = Path.Combine(repo, "src", "tools", "AwAUI.LanguageServer", "bin", "Release", "net11.0", "awaui-lsp.dll");
        string configured = Abs("/tools/awaui-lsp.dll");
        var times = new Dictionary<string, DateTime> { [debug] = DateTime.UtcNow, [release] = DateTime.UtcNow.AddDays(-1) };

        var all = Env([bundled, debug, release, configured], times: times);
        var fromSetting = ToolResolver.FindLanguageServer(configured, ext, [repo], dotnet, all)!;
        Assert.Equal(LanguageServerSource.Setting, fromSetting.Source);
        Assert.Equal(dotnet, fromSetting.Command);
        Assert.Equal([configured], fromSetting.Args);

        Assert.Equal(LanguageServerSource.Bundled, ToolResolver.FindLanguageServer(null, ext, [repo], dotnet, all)!.Source);

        var repoOnly = ToolResolver.FindLanguageServer(null, ext, [repo], dotnet, Env([debug, release], times: times))!;
        Assert.Equal(LanguageServerSource.Repository, repoOnly.Source);
        Assert.Equal(debug, repoOnly.ServerPath); // Newest build wins.

        // A framework-dependent server needs an absolute dotnet: AwA.Code never resolves commands via PATH.
        Assert.Null(ToolResolver.FindLanguageServer(null, ext, [repo], null, Env([debug])));
        string native = Path.Combine(ext, "server", Exe("awaui-lsp"));
        var nativeLaunch = ToolResolver.FindLanguageServer(null, ext, [], null, Env([native]))!;
        Assert.Equal(native, nativeLaunch.Command);
        Assert.Empty(nativeLaunch.Args);
    }

    [Fact]
    public void CandidateRepositoriesFindAnAwaUiCheckoutAboveTheWorkspace()
    {
        string repo = Abs("/src/AwAUI");
        string lspDir = Path.Combine(repo, "src", "tools", "AwAUI.LanguageServer");
        var repos = ToolResolver.CandidateRepositories(Abs("/configured"), [Path.Combine(repo, "samples", "TodoApp")], d => d == lspDir);
        Assert.Equal([Abs("/configured"), repo], repos);
        Assert.Empty(ToolResolver.CandidateRepositories("relative", [Abs("/elsewhere")], _ => false));
    }
}

public sealed class CatalogAndProjectTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("awaui-studio-projects-");

    [Fact]
    public void EveryDiagnosticIsCompleteUniqueAndBilingual()
    {
        Assert.True(DiagnosticCatalog.All.Count >= 40);
        Assert.Equal(DiagnosticCatalog.All.Count, DiagnosticCatalog.All.Select(static e => e.Code).Distinct().Count());
        foreach (var entry in DiagnosticCatalog.All)
        {
            Assert.Matches(@"^AW\d{4}$", entry.Code);
            Assert.All([entry.TitleEn, entry.TitleZh, entry.CauseEn, entry.CauseZh, entry.FixEn, entry.FixZh], s => Assert.False(string.IsNullOrWhiteSpace(s), entry.Code));
            Assert.Contains(entry.Severity, (string[])["error", "warning", "info", "error / warning"]);
        }
        Assert.Contains("AW4008", DiagnosticCatalog.ToMarkdownDocument(), StringComparison.Ordinal);
    }

    [Fact]
    public void FindAtLocatesTheCodeUnderTheCursor()
    {
        const string line = "#pragma warning disable AW1004 // keys are stable";
        Assert.Equal("AW1004", DiagnosticCatalog.FindAt(line, 26)!.Value.Entry.Code);
        Assert.Equal((24, 30), (DiagnosticCatalog.FindAt(line, 30)!.Value.Start, DiagnosticCatalog.FindAt(line, 30)!.Value.End));
        Assert.Null(DiagnosticCatalog.FindAt(line, 5));
        Assert.Null(DiagnosticCatalog.FindAt("AW9999", 2)); // Unknown codes have no entry.
        Assert.Equal("AW4008", DiagnosticCatalog.Find(" aw4008 ")!.Code);
    }

    [Fact]
    public void NewProjectArgumentsAreAnExplicitArgumentList()
    {
        var options = new NewProjectOptions("Todo.App", Path.Combine(temp.FullName, "out"))
        {
            Template = "awaui-cross",
            Ui = "fluent",
            TargetPlatforms = ["desktop", "android"],
            Mvvm = true,
            Tests = false,
            Framework = "net11.0",
            BundleId = "com.example.todo",
        };
        Assert.Equal(
            ["new", "Todo.App", "--output", Path.Combine(temp.FullName, "out"), "--template", "awaui-cross", "--ui", "fluent",
             "--platforms", "desktop,android", "--mvvm", "--no-tests", "--devtools", "--framework", "net11.0", "--bundle-id", "com.example.todo"],
            options.ToArguments());

        var all = options with { TargetPlatforms = NewProjectOptions.Platforms };
        Assert.Contains("all", all.ToArguments());
        // Desktop template ignores platform choices.
        Assert.DoesNotContain("--platforms", (options with { Template = "awaui-app" }).ToArguments());
    }

    [Theory]
    [InlineData("MyApp", true)]
    [InlineData("My.App2", true)]
    [InlineData("--force", false)]
    [InlineData("2App", false)]
    [InlineData("my app", false)]
    [InlineData("../evil", false)]
    [InlineData("", false)]
    public void ProjectNamesMustBeIdentifiers(string name, bool valid)
    {
        Assert.Equal(valid, NewProjectOptions.ValidateName(name) is null);
        if (!valid)
            Assert.Throws<ArgumentException>(() => new NewProjectOptions(name, temp.FullName).ToArguments());
    }

    [Fact]
    public void ProjectLocatorFindsAwaUiAppsAndSkipsTestsAndBuildOutput()
    {
        string app = Path.Combine(temp.FullName, "src", "App");
        Directory.CreateDirectory(Path.Combine(app, "Pages"));
        File.WriteAllText(Path.Combine(app, "App.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="AwAUI" Version="0.2.26" /><PackageReference Include="AwAUI.Desktop" Version="0.2.26" /></ItemGroup></Project>""");
        File.WriteAllText(Path.Combine(app, "Pages", "Home.awaui"), "<div>Hi</div>");

        string lib = Path.Combine(temp.FullName, "src", "Lib");
        Directory.CreateDirectory(lib);
        File.WriteAllText(Path.Combine(lib, "Lib.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="..\..\AwAUI\src\AwAUI.UI\AwAUI.UI.csproj" /></ItemGroup></Project>""");

        string tests = Path.Combine(temp.FullName, "tests", "App.Tests");
        Directory.CreateDirectory(tests);
        File.WriteAllText(Path.Combine(tests, "App.Tests.csproj"), """<Project><ItemGroup><PackageReference Include="AwAUI.Headless" Version="0.2.26" /></ItemGroup></Project>""");

        string other = Path.Combine(temp.FullName, "src", "Console");
        Directory.CreateDirectory(Path.Combine(other, "obj"));
        File.WriteAllText(Path.Combine(other, "Console.csproj"), """<Project Sdk="Microsoft.NET.Sdk" />""");
        File.WriteAllText(Path.Combine(other, "obj", "Ghost.csproj"), """<Project><ItemGroup><PackageReference Include="AwAUI" Version="1.0.0" /></ItemGroup></Project>""");

        var projects = ProjectLocator.Find([temp.FullName]);

        Assert.Equal(["App", "Lib"], projects.Select(static p => p.Name));
        Assert.Equal("0.2.26", projects[0].AwaUiVersion);
        Assert.True(projects[0].HasMarkup);
        Assert.False(projects[1].HasMarkup);
        Assert.Equal(Path.Combine(app, "App.csproj"), ProjectLocator.OwningProject(Path.Combine(app, "Pages", "Home.awaui")));
    }

    [Fact]
    public async Task PathBoundariesAndLogTailHandleEdgeCases()
    {
        string ws = Path.Combine(temp.FullName, "ws");
        string ws2 = Path.Combine(temp.FullName, "ws2");
        Directory.CreateDirectory(ws);
        Directory.CreateDirectory(ws2);

        // VerifyFeature.IsUnder accepts filenames starting with ".." inside the directory, rejects traversal.
        Assert.True(AwaUiStudio.Features.VerifyFeature.IsUnder(Path.Combine(ws, "..foo.cs"), ws));
        Assert.True(AwaUiStudio.Features.VerifyFeature.IsUnder(Path.Combine(ws, "Pages", "App.awaui"), ws));
        Assert.False(AwaUiStudio.Features.VerifyFeature.IsUnder(temp.FullName, ws));
        Assert.False(AwaUiStudio.Features.VerifyFeature.IsUnder(Path.Combine(ws2, "App.awaui"), ws));

        // NewProjectFeature.IsInsideWorkspace respects directory boundaries.
        Assert.True(AwaUiStudio.Features.NewProjectFeature.IsInsideWorkspace(Path.Combine(ws, "MyApp"), [ws]));
        Assert.False(AwaUiStudio.Features.NewProjectFeature.IsInsideWorkspace(Path.Combine(ws2, "MyApp"), [ws]));

        // SessionsFeature.ReadLogTailAsync seeks near the end of large logs without reading the whole file.
        string logPath = Path.Combine(temp.FullName, "large.log");
        var lines = Enumerable.Range(1, 5000).Select(i => $"line-{i:D5}-" + new string('x', 80));
        await File.WriteAllTextAsync(logPath, string.Join('\n', lines) + "\n");
        string tail = await AwaUiStudio.Features.SessionsFeature.ReadLogTailAsync(logPath, maxBytes: 4096, maxLines: 20);
        Assert.Contains("line-05000-", tail, StringComparison.Ordinal);
        Assert.DoesNotContain("line-00001-", tail, StringComparison.Ordinal);
        Assert.True(tail.Split('\n').Length <= 20);
    }

    public void Dispose() => temp.Delete(recursive: true);
}
