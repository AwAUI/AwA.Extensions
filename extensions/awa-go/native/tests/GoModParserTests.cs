using System.Text.Json.Nodes;

namespace AwaGo.Tests;

// Port of awa-go.test.mjs test 2 ("go.mod and go.work parser + workspace discovery") plus parser edge cases.
public sealed class GoModParserTests
{
    private static TempDir CreateWorkspace()
    {
        var temp = new TempDir("awa-go-mod-");
        temp.Write("go.work", string.Join('\n',
            "go 1.23.2",
            "toolchain go1.23.2",
            "",
            "use (",
            "    ./svc-a",
            "    ./pkg-shared",
            ")",
            "",
            "replace example.com/legacy => ./pkg-shared"));
        temp.Write("svc-a/go.mod", string.Join('\n',
            "module github.com/acme/svc-a",
            "",
            "go 1.23.2",
            "toolchain go1.23.2",
            "",
            "require (",
            "    github.com/acme/pkg-shared v0.2.0",
            "    golang.org/x/sync v0.8.0 // indirect",
            ")",
            "",
            "require github.com/google/uuid v1.6.0",
            "",
            "replace (",
            "    github.com/acme/pkg-shared => ../pkg-shared",
            "    example.com/old v1.0.0 => example.com/new v1.1.0",
            ")",
            "",
            "exclude github.com/bad/dep v0.0.1",
            "",
            "retract [v0.1.0, v0.1.2] // accidental publish"));
        temp.Write("pkg-shared/go.mod", "module github.com/acme/pkg-shared\n\ngo 1.23\n");
        return temp;
    }

    [Fact]
    public void DiscoversGoWorkAndModules()
    {
        using var temp = CreateWorkspace();
        var snap = GoModParser.DiscoverGoWorkspace([temp.Path], CancellationToken.None);

        Assert.Single(snap.WorkFiles);
        Assert.Equal("1.23.2", snap.WorkFiles[0].GoVersion);
        Assert.Equal("go1.23.2", snap.WorkFiles[0].Toolchain);
        Assert.Equal(["./svc-a", "./pkg-shared"], snap.WorkFiles[0].Uses.Select(u => u.Dir));
        Assert.Equal(Path.Join(temp.Path, "svc-a"), snap.WorkFiles[0].Uses[0].ResolvedDir);
        Assert.Single(snap.WorkFiles[0].Replaces);
        Assert.True(snap.WorkFiles[0].Replaces[0].IsLocal);

        Assert.Equal(2, snap.Modules.Count);
        var svc = snap.Modules.Single(m => m.ModulePath == "github.com/acme/svc-a");
        Assert.Equal("1.23.2", svc.GoVersion);
        Assert.Equal("go1.23.2", svc.Toolchain);
        Assert.Equal(3, svc.Requires.Count);
        Assert.Single(svc.Requires, r => r.Indirect);
        Assert.True(svc.Requires.Single(r => r.Path == "golang.org/x/sync").Indirect);
        Assert.Equal(2, svc.Replaces.Count);
        Assert.True(svc.Replaces[0].IsLocal);
        Assert.Equal("v1.0.0", svc.Replaces[1].OldVersion);
        Assert.Equal("v1.1.0", svc.Replaces[1].NewVersion);
        Assert.False(svc.Replaces[1].IsLocal);
        Assert.Single(svc.Excludes);
        Assert.Single(svc.Retracts);
        Assert.Equal("v0.1.0", svc.Retracts[0].Low);
        Assert.Equal("v0.1.2", svc.Retracts[0].High);
        Assert.Equal("accidental publish", svc.Retracts[0].Rationale);

        // Modules at equal depth sort by path: pkg-shared before svc-a.
        Assert.Equal("github.com/acme/pkg-shared", snap.PrimaryModule?.ModulePath);

        var enclosing = GoModParser.FindEnclosingGoModule(Path.Join(temp.Path, "svc-a", "internal", "handler.go"), [temp.Path]);
        Assert.Equal("github.com/acme/svc-a", enclosing?.ModulePath);
        Assert.Equal(Path.Join(temp.Path, "svc-a"), enclosing?.Dir);
        Assert.Null(GoModParser.FindEnclosingGoModule(Path.Join(temp.Path, "docs", "x.md"), [temp.Path]));
    }

    [Fact]
    public void ParsesLineNumbersAndSingleLineDirectives()
    {
        var mod = GoModParser.ParseGoMod(string.Join("\r\n",
            "// comment",
            "module \"example.com/quoted\" // trailing",
            "go 1.22",
            "require example.com/a v1.2.3 // indirect",
            "require ( example.com/b v0.1.0 )",
            "require ()",
            "exclude example.com/c v0.0.1",
            "replace example.com/d => C:\\src\\d",
            "replace example.com/e v1.0.0 => ../e",
            "retract v1.0.1 // oops",
            "exclude (",
            "  example.com/f v0.1.0",
            "  example.com/g v0.2.0 )",
            "retract (",
            "  [v1.1.0, v1.1.5]",
            ")"), "/ws/go.mod");

        Assert.Equal("/ws", mod.Dir);
        Assert.Equal("example.com/quoted", mod.ModulePath);
        Assert.Equal("1.22", mod.GoVersion);
        Assert.Null(mod.Toolchain);
        Assert.Equal([new GoModRequire("example.com/a", "v1.2.3", true, 4), new GoModRequire("example.com/b", "v0.1.0", false, 5)], mod.Requires);
        Assert.Equal(
            [new GoModExclude("example.com/c", "v0.0.1", 7), new GoModExclude("example.com/f", "v0.1.0", 12), new GoModExclude("example.com/g", "v0.2.0", 13)],
            mod.Excludes);
        Assert.Equal(new GoModReplace("example.com/d", null, "C:\\src\\d", null, true, 8), mod.Replaces[0]);
        Assert.Equal(new GoModReplace("example.com/e", "v1.0.0", "../e", null, true, 9), mod.Replaces[1]);
        Assert.Equal([new GoModRetract("v1.0.1", null, "oops", 10), new GoModRetract("v1.1.0", "v1.1.5", null, 15)], mod.Retracts);
    }

    [Fact]
    public void ParsesGoWorkSingleUseAndAbsolutePaths()
    {
        var work = GoModParser.ParseGoWork("go 1.22\nuse ./a\nuse \"/abs/b\"\nuse ( ./c )\n", "/ws/go.work");
        Assert.Equal(["./a", "/abs/b", "./c"], work.Uses.Select(u => u.Dir));
        Assert.Equal("/ws/a", work.Uses[0].ResolvedDir);
        Assert.Equal("/abs/b", work.Uses[1].ResolvedDir);
        Assert.Equal([2, 3, 4], work.Uses.Select(u => u.Line));

        var inMemory = GoModParser.ParseGoWork("use ./x");
        Assert.Null(inMemory.Uses[0].ResolvedDir);
        Assert.Null(inMemory.FilePath);
    }

    [Fact]
    public void TokenizerHandlesQuotesAndArrows()
    {
        Assert.Equal(["a", "=>", "b", "v1"], GoModParser.TokenizeDirectiveArgs("a=>b v1"));
        Assert.Equal(["\"x y\"", "`r s`", "=>", "z"], GoModParser.TokenizeDirectiveArgs("\"x y\" `r s` => z"));
        Assert.Equal(["\"esc\\\"q\""], GoModParser.TokenizeDirectiveArgs("\"esc\\\"q\""));
    }

    [Fact]
    public void WalkSkipsIgnoredAndHiddenDirectoriesAndRespectsDepth()
    {
        using var temp = new TempDir("awa-go-walk-");
        temp.Write("go.mod", "module example.com/root\ngo 1.21\n");
        temp.Write("vendor/x/go.mod", "module vendored\n");
        temp.Write("node_modules/y/go.mod", "module nm\n");
        temp.Write(".hidden/go.mod", "module hidden\n");
        temp.Write("a/b/c/d/go.mod", "module depth4\n");
        temp.Write("a/b/c/d/e/go.mod", "module depth5\n");

        var snap = GoModParser.DiscoverGoWorkspace([temp.Path, Path.Join(temp.Path, "missing")], CancellationToken.None);
        Assert.Equal(["example.com/root", "depth4"], snap.Modules.Select(m => m.ModulePath));
        Assert.Equal("example.com/root", snap.PrimaryModule?.ModulePath);
    }

    [Fact]
    public void FormatsModuleSummaryAndSnapshotJson()
    {
        using var temp = CreateWorkspace();
        var snap = GoModParser.DiscoverGoWorkspace([temp.Path], CancellationToken.None);
        var lines = GoModParser.FormatGoModuleSummary(snap);
        Assert.Equal($"go.work ({Path.Join(temp.Path, "go.work")}): go 1.23.2, 2 module(s)", lines[0]);
        Assert.Equal("  use ./svc-a", lines[1]);
        Assert.Equal("  use ./pkg-shared", lines[2]);
        Assert.Equal("module github.com/acme/pkg-shared [pkg-shared/go.mod] — go 1.23 · requires: 0 direct, 0 indirect · replaces: 0 · excludes: 0", lines[3]);
        Assert.Equal("module github.com/acme/svc-a [svc-a/go.mod] — go 1.23.2 (go1.23.2) · requires: 2 direct, 1 indirect · replaces: 2 · excludes: 1", lines[4]);

        Assert.Equal(["No go.mod or go.work files found in workspace."], GoModParser.FormatGoModuleSummary(new GoWorkspaceSnapshot()));

        var json = snap.ToJson();
        Assert.Equal(["roots", "workFiles", "modules", "primaryModule"], json.Select(p => p.Key));
        var primary = json["primaryModule"]!.AsObject();
        Assert.Equal(["filePath", "dir", "modulePath", "goVersion", "toolchain", "requires", "replaces", "excludes", "retracts"], primary.Select(p => p.Key));
        Assert.Null(primary["toolchain"]);
        var replace = json["modules"]![1]!["replaces"]![1]!.AsObject();
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"oldPath":"example.com/old","oldVersion":"v1.0.0","newPath":"example.com/new","newVersion":"v1.1.0","isLocal":false,"line":15}"""),
            replace));
    }
}
