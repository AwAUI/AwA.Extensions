using System.Text.Json.Nodes;
using AwaRust;

namespace AwaRust.Tests;

// Port of test 2 of test/awa-rust.test.mjs (Cargo.toml workspace and crate parser) plus parser edge cases.
public sealed class CargoTomlParserTests
{
    private static TempDir CreateAcmeWorkspace()
    {
        var temp = new TempDir("awa-rust-cargo-");
        temp.Write("Cargo.toml", string.Join('\n',
            "[workspace]",
            "resolver = \"2\"",
            "members = [",
            "  \"crates/core\",",
            "  \"crates/cli\",",
            "]",
            "exclude = [\"examples/legacy\"]",
            "",
            "[workspace.package]",
            "version = \"0.4.0\"",
            "edition = \"2024\"",
            "rust-version = \"1.85\"",
            "",
            "[workspace.dependencies]",
            "anyhow = \"1.0\"",
            "tokio = { version = \"1.41\", features = [\"rt-multi-thread\", \"macros\"] }"));
        temp.Write("crates/cli/Cargo.toml", string.Join('\n',
            "[package]",
            "name = \"acme-cli\"",
            "version.workspace = true",
            "edition = \"2024\"",
            "description = \"Acme CLI\"",
            "",
            "[dependencies]",
            "acme-core = { path = \"../core\" }",
            "anyhow = { workspace = true }",
            "clap = { version = \"4.5\", features = [\"derive\"], optional = true }",
            "",
            "[dependencies.serde]",
            "version = \"1.0\"",
            "features = [\"derive\"]",
            "",
            "[dev-dependencies]",
            "tempfile = \"3.13\"",
            "",
            "[features]",
            "default = [\"cli\"]",
            "cli = [\"dep:clap\"]",
            "",
            "[[bin]]",
            "name = \"acme\"",
            "path = \"src/main.rs\""));
        temp.Write("crates/core/Cargo.toml", string.Join('\n',
            "[package]",
            "name = \"acme-core\"",
            "version = \"0.4.0\"",
            "edition = \"2021\"",
            "",
            "[lib]",
            "path = \"src/lib.rs\""));
        return temp;
    }

    [Fact]
    public void DiscoversWorkspaceMembersDependenciesFeaturesAndEditions()
    {
        using var temp = CreateAcmeWorkspace();
        var snap = CargoTomlParser.DiscoverCargoWorkspace([temp.Path], CancellationToken.None);

        Assert.Equal(3, snap.Manifests.Count);
        Assert.NotNull(snap.WorkspaceManifest);
        var ws = snap.WorkspaceManifest!.Workspace!;
        Assert.Equal(["crates/core", "crates/cli"], ws.Members);
        Assert.Equal(["examples/legacy"], ws.Exclude);
        Assert.Equal("2", ws.Resolver);
        Assert.Equal("2024", ws.PackageEdition);
        Assert.Equal("0.4.0", ws.PackageVersion);
        Assert.Equal("1.85", ws.PackageRustVersion);
        Assert.Equal(2, snap.WorkspaceManifest.WorkspaceDependencies.Count);
        var tokio = snap.WorkspaceManifest.WorkspaceDependencies.Single(d => d.Name == "tokio");
        Assert.Equal("workspace", tokio.Kind);
        Assert.Equal("1.41", tokio.Version);
        Assert.Equal(["rt-multi-thread", "macros"], tokio.Features);

        var cli = snap.Manifests.Single(m => m.Package?.Name == "acme-cli");
        Assert.Equal("2024", cli.Package!.Edition);
        Assert.True(cli.Package.VersionWorkspace);
        Assert.Null(cli.Package.Version);
        Assert.Equal("Acme CLI", cli.Package.Description);
        Assert.Equal(4, cli.Dependencies.Count);
        var serde = cli.Dependencies.Single(d => d.Name == "serde");
        Assert.Equal("1.0", serde.Version);
        Assert.Equal(["derive"], serde.Features);
        Assert.True(cli.Dependencies.Single(d => d.Name == "clap").Optional);
        Assert.True(cli.Dependencies.Single(d => d.Name == "anyhow").Workspace);
        Assert.Equal("../core", cli.Dependencies.Single(d => d.Name == "acme-core").Path);
        Assert.Single(cli.DevDependencies);
        Assert.Equal("tempfile", cli.DevDependencies[0].Name);
        Assert.Equal(["cli"], cli.Features["default"]);
        Assert.Equal(["dep:clap"], cli.Features["cli"]);
        Assert.Equal("acme", cli.Bins[0].Name);
        Assert.Equal("src/main.rs", cli.Bins[0].Path);

        var core = snap.Manifests.Single(m => m.Package?.Name == "acme-core");
        Assert.True(core.HasLib);

        // Sorted by depth: the workspace root manifest first; primary crate is the first [package] manifest.
        Assert.Equal(Path.Join(temp.Path, "Cargo.toml"), snap.Manifests[0].FilePath);
        Assert.Equal(temp.Path, snap.Manifests[0].Dir);
        Assert.Equal("acme-cli", snap.PrimaryCrate!.Package!.Name);

        var enclosing = CargoTomlParser.FindEnclosingCargoManifest(Path.Join(temp.Path, "crates", "cli", "src", "main.rs"), [temp.Path]);
        Assert.Equal("acme-cli", enclosing?.Package?.Name);
    }

    [Fact]
    public void FormatsCrateSummaryLines()
    {
        using var temp = CreateAcmeWorkspace();
        var snap = CargoTomlParser.DiscoverCargoWorkspace([temp.Path], CancellationToken.None);
        var lines = CargoTomlParser.FormatCargoCrateSummary(snap);
        Assert.Equal(
        [
            "[workspace] (Cargo.toml) — members: 2, resolver=2, workspace edition=2024",
            "  members: crates/core, crates/cli",
            $"crate acme-cli@workspace [{Path.Join("crates", "cli", "Cargo.toml")}] — edition 2024 · deps: 4, dev-deps: 1, features: 2",
            $"crate acme-core@0.4.0 [{Path.Join("crates", "core", "Cargo.toml")}] — edition 2021 · deps: 0, dev-deps: 0, features: 0",
        ], lines);

        Assert.Equal(["No Cargo.toml manifests found in workspace."], CargoTomlParser.FormatCargoCrateSummary(CargoWorkspaceSnapshot.Empty));
    }

    [Fact]
    public void SkipsIgnoredAndHiddenDirectoriesAndRespectsDepth()
    {
        using var temp = new TempDir("awa-rust-walk-");
        temp.Write("target/debug/Cargo.toml", "[package]\nname = \"ignored\"");
        temp.Write(".hidden/Cargo.toml", "[package]\nname = \"hidden\"");
        temp.Write("node_modules/x/Cargo.toml", "[package]\nname = \"nm\"");
        temp.Write("a/b/c/d/Cargo.toml", "[package]\nname = \"depth4\"");
        temp.Write("a/b/c/d/e/Cargo.toml", "[package]\nname = \"depth5\"");
        var snap = CargoTomlParser.DiscoverCargoWorkspace([temp.Path, Path.Join(temp.Path, "missing")], CancellationToken.None);
        Assert.Equal(["depth4"], snap.Manifests.Select(m => m.Package!.Name!));
        Assert.Null(snap.WorkspaceManifest);
        Assert.Equal("depth4", snap.PrimaryCrate!.Package!.Name);
    }

    [Fact]
    public void ParsesCommentsInlineTablesTargetSectionsAndCrlf()
    {
        string toml = string.Join("\r\n",
            "# leading comment",
            "[package]",
            "name = \"demo\" # trailing comment",
            "version = { workspace = true }",
            "edition.workspace = true",
            "license = 'MIT # not a comment'",
            "default-run = \"demo-cli\"",
            "rust-version = \"1.80\"",
            "",
            "[target.'cfg(unix)'.dependencies]",
            "libc = \"0.2\"",
            "",
            "[target.'cfg(windows)'.dev-dependencies]",
            "winapi = { version = \"0.3\", default-features = false, git = \"https://example.com/winapi\" }",
            "",
            "[build-dependencies]",
            "cc = \"1\"",
            "",
            "[build-dependencies.bindgen]",
            "version = \"0.70\"",
            "optional = true",
            "default-features = true",
            "",
            "[workspace.dependencies.regex]",
            "version = \"1.11\"",
            "",
            "[features]",
            "full = [",
            "  \"a\", # first",
            "  \"b\",",
            "]",
            "\"quoted-feature\" = []",
            "",
            "[[bin]]",
            "name = \"first\"",
            "[[bin]]",
            "name = \"second\"",
            "path = \"src/bin/second.rs\"",
            "[[example]]",
            "name = \"not-a-bin\"");
        var parsed = CargoTomlParser.ParseCargoToml(toml, "/x/demo/Cargo.toml");

        Assert.Equal("/x/demo", parsed.Dir);
        Assert.Equal("demo", parsed.Package!.Name);
        Assert.Null(parsed.Package.Version);
        Assert.True(parsed.Package.VersionWorkspace);
        Assert.True(parsed.Package.EditionWorkspace);
        Assert.Equal("MIT # not a comment", parsed.Package.License);
        Assert.Equal("demo-cli", parsed.Package.DefaultRun);
        Assert.Equal("1.80", parsed.Package.RustVersion);
        Assert.Equal("libc", Assert.Single(parsed.Dependencies).Name);
        var winapi = Assert.Single(parsed.DevDependencies);
        Assert.Equal("0.3", winapi.Version);
        Assert.False(winapi.DefaultFeatures);
        Assert.Equal("https://example.com/winapi", winapi.Git);
        Assert.Equal(["cc", "bindgen"], parsed.BuildDependencies.Select(d => d.Name));
        var bindgen = parsed.BuildDependencies[1];
        Assert.Equal("build", bindgen.Kind);
        Assert.True(bindgen.Optional);
        Assert.True(bindgen.DefaultFeatures);
        Assert.Null(parsed.BuildDependencies[0].DefaultFeatures);
        Assert.Equal("1.11", Assert.Single(parsed.WorkspaceDependencies).Version);
        Assert.Equal(["a", "b"], parsed.Features["full"]);
        Assert.Empty(parsed.Features["quoted-feature"]);
        Assert.Equal(["first", "second"], parsed.Bins.Select(b => b.Name!));
        Assert.Null(parsed.Bins[0].Path);
        Assert.Equal("src/bin/second.rs", parsed.Bins[1].Path);
        Assert.False(parsed.HasLib);
        Assert.Null(parsed.Workspace);
    }

    [Fact]
    public void SnapshotJsonHasTheTsShape()
    {
        var parsed = CargoTomlParser.ParseCargoToml("[package]\nname = \"a\"\n[dependencies]\nb = \"1\"\n[features]\nx = []", null);
        var json = parsed.ToJson();
        Assert.Equal(
            ["filePath", "dir", "package", "workspace", "dependencies", "devDependencies", "buildDependencies", "workspaceDependencies", "features", "bins", "hasLib"],
            json.Select(p => p.Key));
        Assert.Null(json["filePath"]);
        Assert.Null(json["workspace"]);
        Assert.Equal(
            """{"name":"b","kind":"normal","version":"1","path":null,"git":null,"features":[],"optional":false,"workspace":false,"defaultFeatures":null}""",
            json["dependencies"]![0]!.ToJsonString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"x":[]}"""), json["features"]));
    }

    [Fact]
    public void FindEnclosingManifestStopsAtWorkspaceRoot()
    {
        using var temp = new TempDir("awa-rust-enclosing-");
        temp.Write("Cargo.toml", "[package]\nname = \"outer\"");
        string inner = temp.Write("ws/src/lib.rs", "");
        // Stops at the root ws/ (no Cargo.toml there) instead of walking up to the outer crate.
        Assert.Null(CargoTomlParser.FindEnclosingCargoManifest(inner, [Path.Join(temp.Path, "ws")]));
        Assert.Equal("outer", CargoTomlParser.FindEnclosingCargoManifest(inner, [temp.Path])?.Package?.Name);
        Assert.Equal("outer", CargoTomlParser.FindEnclosingCargoManifest(inner)?.Package?.Name);
        // A directory argument starts at the directory itself.
        Assert.Equal("outer", CargoTomlParser.FindEnclosingCargoManifest(temp.Path, [temp.Path])?.Package?.Name);
    }
}
