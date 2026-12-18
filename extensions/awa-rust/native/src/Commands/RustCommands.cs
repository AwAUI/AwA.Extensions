// Port of the 12 awacode.rust.* command handlers of src/extension.ts. Handlers take the raw JSON command arguments
// (same positional arguments as the TS commands) and return the same result objects.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaRust;

/// <summary>Result of a cargo / rustfmt run (port of <c>RustCommandExecutionResult</c>).</summary>
public sealed record RustCommandExecutionResult(bool Ok, string Command, int ExitCode, string Stdout, string Stderr, string Cwd, string? Reason = null)
{
    public JsonObject ToJson()
    {
        var obj = new JsonObject
        {
            ["ok"] = Ok,
            ["command"] = Command,
            ["exitCode"] = ExitCode,
            ["stdout"] = Stdout,
            ["stderr"] = Stderr,
            ["cwd"] = Cwd,
        };
        if (Reason is not null) obj["reason"] = Reason;
        return obj;
    }
}

public delegate Task<JsonNode?> RustCommandHandler(IReadOnlyList<JsonElement> args, CancellationToken cancellation);

public sealed class RustCommands
{
    public static readonly IReadOnlyList<string> RegisteredCommands =
    [
        "awacode.rust.check",
        "awacode.rust.build",
        "awacode.rust.testAll",
        "awacode.rust.testAtCursor",
        "awacode.rust.runTest",
        "awacode.rust.debugTest",
        "awacode.rust.debugBin",
        "awacode.rust.clippy",
        "awacode.rust.fmt",
        "awacode.rust.run",
        "awacode.rust.inspectCrate",
        "awacode.rust.deriveCommon",
        "awacode.rust.expandMacroHint",
        "awacode.rust.generateLaunchJson",
        "awacode.rust.doctor",
        "awacode.rust.explorer.refresh",
        "awacode.rust.explorer.openItem",
    ];

    /// <summary>Timeout of cargo / rustfmt runs (spawnSync's 90 s in the TS build).</summary>
    public static readonly TimeSpan SubprocessTimeout = TimeSpan.FromSeconds(90);

    private readonly IRustHost host;
    private readonly RustStatusBarManager statusBar;
    private readonly RustDetectorEnvironment environment;
    private readonly RustExplorerProvider? explorer;
    private volatile CargoWorkspaceSnapshot cachedWorkspace;

    public RustCommands(
        IRustHost host,
        RustStatusBarManager statusBar,
        CargoWorkspaceSnapshot initialWorkspace,
        RustDetectorEnvironment? environment = null,
        RustExplorerProvider? explorer = null)
    {
        this.host = host;
        this.statusBar = statusBar;
        this.environment = environment ?? RustDetectorEnvironment.FromProcess();
        this.explorer = explorer;
        cachedWorkspace = initialWorkspace;
        Handlers = new Dictionary<string, RustCommandHandler>(StringComparer.Ordinal)
        {
            ["awacode.rust.check"] = CheckAsync,
            ["awacode.rust.build"] = BuildAsync,
            ["awacode.rust.testAll"] = TestAllAsync,
            ["awacode.rust.testAtCursor"] = TestAtCursorAsync,
            ["awacode.rust.runTest"] = RunTestAsync,
            ["awacode.rust.debugTest"] = DebugTestAsync,
            ["awacode.rust.debugBin"] = DebugBinAsync,
            ["awacode.rust.clippy"] = ClippyAsync,
            ["awacode.rust.fmt"] = FmtAsync,
            ["awacode.rust.run"] = RunAsync,
            ["awacode.rust.inspectCrate"] = InspectCrateAsync,
            ["awacode.rust.deriveCommon"] = DeriveCommonAsync,
            ["awacode.rust.expandMacroHint"] = ExpandMacroHintAsync,
            ["awacode.rust.generateLaunchJson"] = GenerateLaunchJsonAsync,
            ["awacode.rust.doctor"] = DoctorAsync,
            ["awacode.rust.explorer.refresh"] = RefreshExplorerAsync,
            ["awacode.rust.explorer.openItem"] = OpenExplorerItemAsync,
        };
    }

    public IReadOnlyDictionary<string, RustCommandHandler> Handlers { get; }

    public CargoWorkspaceSnapshot CachedWorkspace => cachedWorkspace;

    public Task<JsonNode?> ExecuteAsync(string command, IReadOnlyList<JsonElement> args, CancellationToken cancellation) =>
        Handlers.TryGetValue(command, out var handler)
            ? handler(args, cancellation)
            : throw new InvalidOperationException($"Unknown command: {command}");

    /// <summary>Re-scans the workspace roots (configuration changes) and refreshes the crate status bar item and explorer.</summary>
    public async Task RefreshWorkspaceAsync(CancellationToken cancellation)
    {
        cachedWorkspace = await DiscoverAsync(host.GetWorkspaceRoots(), cancellation).ConfigureAwait(true);
        statusBar.UpdateFromWorkspace(cachedWorkspace);
        explorer?.UpdateSnapshot(cachedWorkspace);
    }

    public static Task<CargoWorkspaceSnapshot> DiscoverAsync(IReadOnlyList<string> roots, CancellationToken cancellation) =>
        Task.Run(() => CargoTomlParser.DiscoverCargoWorkspace(roots, cancellation), cancellation);

    // ---------------------------------------------------------------- shared helpers

    private RustExplorerNode? ResolveExplorerNode(IReadOnlyList<JsonElement> args)
    {
        if (explorer is null || args.Count == 0 || args[0].ValueKind != JsonValueKind.Object)
            return null;
        var obj = args[0];
        string? rawId = null;
        if (obj.TryGetProperty("handle", out var h) && h.ValueKind == JsonValueKind.String)
            rawId = h.GetString();
        else if (obj.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
            rawId = id.GetString();
        return rawId is not null ? explorer.FindNodeById(rawId) : null;
    }

    private string? TargetDirArg(IReadOnlyList<JsonElement> args) =>
        Js.StringArg(args, 0) ?? ResolveExplorerNode(args)?.CrateDir;

    private async Task<RustCommandExecutionResult> RunRustSubprocessAsync(
        string executable,
        IReadOnlyList<string> args,
        string cwd,
        string? input,
        CancellationToken cancellation)
    {
        var proc = await ProcessRunner.RunAsync(executable, args, cwd, SubprocessTimeout, input, cancellation).ConfigureAwait(true);
        // spawnSync: status is null when the child was killed or never started -> exit code 1.
        int exitCode = proc.ExitCode ?? 1;
        string stderr = proc.Started && !proc.TimedOut ? proc.Stderr : (proc.Stderr.Length > 0 ? proc.Stderr : proc.Error ?? "");
        return new RustCommandExecutionResult(
            proc.Ok,
            string.Join(' ', [executable, .. args]),
            exitCode,
            proc.Stdout,
            stderr,
            cwd);
    }

    /// <summary><c>resolveCargoDirectory</c>: the enclosing Cargo.toml directory of a path, the active editor or the workspace.</summary>
    private async Task<string?> ResolveCargoDirectoryAsync(string? preferredPath, CancellationToken cancellation)
    {
        var roots = host.GetWorkspaceRoots();
        if (!string.IsNullOrEmpty(preferredPath))
        {
            string abs = PathUtil.Resolve(preferredPath);
            if (CargoTomlParser.FindEnclosingCargoManifest(abs, roots)?.Dir is { } dir)
                return dir;
            return Directory.Exists(abs) ? abs : PathUtil.Dirname(abs);
        }
        if (host.ActiveEditorFileName is { Length: > 0 } activeFile && Path.IsPathFullyQualified(activeFile))
        {
            if (CargoTomlParser.FindEnclosingCargoManifest(activeFile, roots)?.Dir is { } dir)
                return dir;
        }
        var snap = await DiscoverAsync(roots, cancellation).ConfigureAwait(true);
        if (snap.WorkspaceManifest?.Dir is { } wsDir) return wsDir;
        if (snap.PrimaryCrate?.Dir is { } crateDir) return crateDir;
        return roots.Count > 0 ? roots[0] : null;
    }

    private async Task<RustCommandExecutionResult> ExecuteCargoAsync(
        string subcommand,
        IReadOnlyList<string> extraArgs,
        string? targetDir,
        CancellationToken cancellation)
    {
        var settings = host.GetSettings();
        var cargo = await RustDetector.DetectRustToolAsync("cargo", ["--version"], settings.CargoPath, environment, cancellation, probeVersion: false)
            .ConfigureAwait(true);
        string? cwd = await ResolveCargoDirectoryAsync(targetDir, cancellation).ConfigureAwait(true);
        List<string> args = [subcommand, .. extraArgs];
        string display = $"cargo {string.Join(' ', args)}";
        if (cargo.Path is not { } cargoBin)
        {
            await host.NotifyAsync(NotifyLevel.Error, "`cargo` binary not found. Install Rust via rustup or run Rust Doctor.").ConfigureAwait(true);
            return new RustCommandExecutionResult(false, display, 1, "", "cargo not found", cwd ?? "", "missing-cargo");
        }
        if (cwd is null)
        {
            await host.NotifyAsync(NotifyLevel.Warning, $"No Cargo.toml workspace directory available for `cargo {subcommand}`.").ConfigureAwait(true);
            return new RustCommandExecutionResult(false, display, 1, "", "no workspace", "", "no-workspace");
        }
        host.Log($"Running: {cargoBin} {string.Join(' ', args)} (cwd={cwd})");
        var res = await RunRustSubprocessAsync(cargoBin, args, cwd, input: null, cancellation).ConfigureAwait(true);
        if (res.Stdout.Length > 0) host.Log(res.Stdout.TrimEnd());
        if (res.Stderr.Length > 0) host.Log(res.Stderr.TrimEnd());
        return res;
    }

    private Task NotifyResultAsync(bool ok, string okMessage, string failMessage, NotifyLevel failLevel = NotifyLevel.Error) =>
        host.NotifyAsync(ok ? NotifyLevel.Info : failLevel, ok ? okMessage : failMessage);

    private static JsonObject Failure(string reason) => new() { ["ok"] = false, ["reason"] = reason };

    private static int CursorLine(IReadOnlyList<JsonElement> args, int index, ActiveRustDocument active) =>
        Js.NumberArg(args, index) ?? active.CursorLine ?? 0;

    // ---------------------------------------------------------------- 1. awacode.rust.check

    private async Task<JsonNode?> CheckAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var settings = host.GetSettings();
        List<string> extra = settings.AllFeatures ? ["--all-features"] : [];
        var res = await ExecuteCargoAsync("check", extra, TargetDirArg(args), cancellation).ConfigureAwait(true);
        await NotifyResultAsync(res.Ok, "cargo check succeeded.", $"cargo check failed (exit {res.ExitCode}).").ConfigureAwait(true);
        return res.ToJson();
    }

    // ---------------------------------------------------------------- 2. awacode.rust.build

    private async Task<JsonNode?> BuildAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var settings = host.GetSettings();
        var extra = new List<string>();
        if (settings.AllFeatures) extra.Add("--all-features");
        if (Js.IsTrue(args, 1) || (Js.IsUndefined(args, 1) && settings.BuildRelease))
            extra.Add("--release");
        var res = await ExecuteCargoAsync("build", extra, TargetDirArg(args), cancellation).ConfigureAwait(true);
        await NotifyResultAsync(res.Ok, "cargo build succeeded.", $"cargo build failed (exit {res.ExitCode}).").ConfigureAwait(true);
        return res.ToJson();
    }

    // ---------------------------------------------------------------- 3. awacode.rust.testAll

    private async Task<JsonNode?> TestAllAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var settings = host.GetSettings();
        var extra = new List<string>();
        if (settings.AllFeatures) extra.Add("--all-features");
        extra.AddRange(settings.TestExtraArgs);
        var res = await ExecuteCargoAsync("test", extra, TargetDirArg(args), cancellation).ConfigureAwait(true);
        await NotifyResultAsync(res.Ok, "cargo test passed.", $"cargo test failed (exit {res.ExitCode}).").ConfigureAwait(true);
        return res.ToJson();
    }

    // ---------------------------------------------------------------- 4. awacode.rust.testAtCursor

    private async Task<JsonNode?> TestAtCursorAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var active = await host.GetActiveDocumentAsync(Js.StringArg(args, 0), cancellation).ConfigureAwait(true);
        if (active is null)
        {
            await host.NotifyAsync(NotifyLevel.Warning, "Open a Rust file containing a `#[test]` function to run test at cursor.").ConfigureAwait(true);
            return Failure("no-document");
        }
        int cursorLine = CursorLine(args, 1, active);
        var found = RustAstLite.FindRustTestAtLine(active.Document.GetText(), cursorLine);
        if (found is null)
        {
            await host.NotifyAsync(NotifyLevel.Warning, $"No Rust #[test] / #[tokio::test] function found enclosing line {cursorLine + 1}.").ConfigureAwait(true);
            var noTest = Failure("no-test-at-cursor");
            noTest["line"] = cursorLine;
            return noTest;
        }

        string? cwd = await ResolveCargoDirectoryAsync(active.Document.FileName, cancellation).ConfigureAwait(true);
        var res = await ExecuteCargoAsync("test", [found.FullPath, "--", "--exact", "--nocapture"], cwd, cancellation).ConfigureAwait(true);
        await NotifyResultAsync(res.Ok, $"Rust test {found.FullPath} passed.", $"Rust test {found.FullPath} failed (exit {res.ExitCode}).").ConfigureAwait(true);
        var result = res.ToJson();
        result["testName"] = found.Name;
        result["fullPath"] = found.FullPath;
        result["isAsync"] = found.IsAsync;
        result["attribute"] = found.Attribute;
        return result;
    }

    // ---------------------------------------------------------------- 5. awacode.rust.clippy

    private async Task<JsonNode?> ClippyAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var settings = host.GetSettings();
        var extra = settings.ClippyExtraArgs.ToList();
        if (settings.AllFeatures && !extra.Contains("--all-features"))
            extra.Add("--all-features");
        var res = await ExecuteCargoAsync("clippy", extra, TargetDirArg(args), cancellation).ConfigureAwait(true);
        await NotifyResultAsync(res.Ok, "cargo clippy passed cleanly.", $"cargo clippy reported issues (exit {res.ExitCode}).", NotifyLevel.Warning)
            .ConfigureAwait(true);
        return res.ToJson();
    }

    // ---------------------------------------------------------------- 6. awacode.rust.fmt

    private async Task<JsonNode?> FmtAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var active = await host.GetActiveDocumentAsync(Js.StringArg(args, 0), cancellation).ConfigureAwait(true);
        var settings = host.GetSettings();

        if (active is not null && (active.Document.LanguageId == "rust" || active.Document.FileName.EndsWith(".rs", StringComparison.Ordinal)))
        {
            var rustfmt = await RustDetector.DetectRustToolAsync("rustfmt", ["--version"], null, environment, cancellation, probeVersion: false)
                .ConfigureAwait(true);
            if (rustfmt.Path is not { } rustfmtPath)
            {
                await host.NotifyAsync(NotifyLevel.Error, "`rustfmt` not found. Install via `rustup component add rustfmt`.").ConfigureAwait(true);
                return Failure("missing-rustfmt");
            }
            string fileName = active.Document.FileName;
            var roots = host.GetWorkspaceRoots();
            var manifest = fileName.Length > 0 ? CargoTomlParser.FindEnclosingCargoManifest(fileName, roots) : null;
            string edition = settings.RustfmtEdition != "auto"
                ? settings.RustfmtEdition
                : manifest?.Package?.Edition ?? cachedWorkspace.WorkspaceManifest?.Workspace?.PackageEdition ?? "2021";
            string origText = active.Document.GetText();
            string fallbackCwd = roots.Count > 0 && Directory.Exists(roots[0]) ? roots[0] : Environment.CurrentDirectory;
            string cwd = fileName.Length > 0 ? PathUtil.Dirname(fileName) : fallbackCwd;
            if (!Directory.Exists(cwd)) cwd = fallbackCwd;
            var res = await RunRustSubprocessAsync(rustfmtPath, ["--edition", edition], cwd, origText, cancellation).ConfigureAwait(true);
            if (!res.Ok)
            {
                string reason = res.Stderr.Trim() is { Length: > 0 } err ? err : $"exit {res.ExitCode}";
                await host.NotifyAsync(NotifyLevel.Error, $"rustfmt failed: {reason}").ConfigureAwait(true);
                return new JsonObject { ["ok"] = false, ["exitCode"] = res.ExitCode, ["stderr"] = res.Stderr };
            }
            string formatted = res.Stdout;
            bool changed = formatted != origText;
            if (changed)
                await host.ApplyFullDocumentEditAsync(active.Document, formatted, cancellation).ConfigureAwait(true);
            await host.NotifyAsync(NotifyLevel.Info, changed
                ? $"Formatted Rust file with rustfmt (edition {edition})."
                : "Rust file is already rustfmt-clean.").ConfigureAwait(true);
            return new JsonObject { ["ok"] = true, ["changed"] = changed, ["edition"] = edition, ["text"] = formatted };
        }

        // Fallback to workspace `cargo fmt`
        var fmt = await ExecuteCargoAsync("fmt", [], null, cancellation).ConfigureAwait(true);
        await NotifyResultAsync(fmt.Ok, "cargo fmt completed.", $"cargo fmt failed (exit {fmt.ExitCode}).").ConfigureAwait(true);
        return fmt.ToJson();
    }

    // ---------------------------------------------------------------- 7. awacode.rust.run

    private async Task<JsonNode?> RunAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var extra = new List<string>();
        string? targetDir = null;
        if (ResolveExplorerNode(args) is { } node)
        {
            targetDir = node.CrateDir;
            if (node.Kind == RustExplorerNodeKind.Bin && node.TargetName is { Length: > 0 } binName)
                extra.AddRange(["--bin", binName]);
            else if (node.Kind == RustExplorerNodeKind.Example && node.TargetName is { Length: > 0 } exName)
                extra.AddRange(["--example", exName]);
        }
        else if (Js.StringArg(args, 0) is { } binOrDir && binOrDir.Trim().Length > 0)
        {
            string trimmed = binOrDir.Trim();
            if (Path.Exists(trimmed))
            {
                targetDir = trimmed;
                var inferred = InferTargetFromSourcePath(trimmed);
                if (inferred.Kind == "bin" && inferred.Name is { Length: > 0 } binName)
                    extra.AddRange(["--bin", binName]);
                else if (inferred.Kind == "example" && inferred.Name is { Length: > 0 } exName)
                    extra.AddRange(["--example", exName]);
            }
            else
            {
                extra.AddRange(["--bin", trimmed]);
            }
        }
        var res = await ExecuteCargoAsync("run", extra, targetDir, cancellation).ConfigureAwait(true);
        await NotifyResultAsync(res.Ok, "cargo run exited cleanly.", $"cargo run failed (exit {res.ExitCode}).").ConfigureAwait(true);
        return res.ToJson();
    }

    private static (string? Kind, string? Name) InferTargetFromSourcePath(string filePath)
    {
        if (!filePath.EndsWith(".rs", StringComparison.OrdinalIgnoreCase))
            return (null, null);
        string normalized = filePath.Replace('\\', '/');
        int srcBinIdx = normalized.LastIndexOf("/src/bin/", StringComparison.Ordinal);
        if (srcBinIdx >= 0)
        {
            string rest = normalized[(srcBinIdx + "/src/bin/".Length)..];
            string name = rest.EndsWith("/main.rs", StringComparison.OrdinalIgnoreCase)
                ? rest[..^"/main.rs".Length]
                : Path.GetFileNameWithoutExtension(rest);
            if (!name.Contains('/') && name.Length > 0)
                return ("bin", name);
        }
        int exIdx = normalized.LastIndexOf("/examples/", StringComparison.Ordinal);
        if (exIdx >= 0)
        {
            string rest = normalized[(exIdx + "/examples/".Length)..];
            string name = rest.EndsWith("/main.rs", StringComparison.OrdinalIgnoreCase)
                ? rest[..^"/main.rs".Length]
                : Path.GetFileNameWithoutExtension(rest);
            if (!name.Contains('/') && name.Length > 0)
                return ("example", name);
        }
        return (null, null);
    }

    // ---------------------------------------------------------------- 8. awacode.rust.inspectCrate

    private async Task<JsonNode?> InspectCrateAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        IReadOnlyList<string> roots = Js.StringArg(args, 0) is { } targetRoot && targetRoot.Trim().Length > 0
            ? [PathUtil.Resolve(targetRoot.Trim())]
            : host.GetWorkspaceRoots();
        var snapshot = await DiscoverAsync(roots, cancellation).ConfigureAwait(true);
        cachedWorkspace = snapshot;
        statusBar.UpdateFromWorkspace(snapshot);
        var summaryLines = CargoTomlParser.FormatCargoCrateSummary(snapshot);
        foreach (string line in summaryLines)
            host.Log(line);
        var pkg = snapshot.PrimaryCrate?.Package;
        string message = pkg?.Name is { Length: > 0 } name
            ? $"Cargo Crate: {name}@{pkg.Version ?? "workspace"} (edition {pkg.Edition ?? "2021"}, {snapshot.PrimaryCrate!.Dependencies.Count} deps)"
            : snapshot.WorkspaceManifest?.Workspace is { } ws
                ? $"Cargo Workspace ({ws.Members.Count} members)"
                : "No Cargo.toml manifests found in workspace.";
        await host.NotifyAsync(NotifyLevel.Info, message).ConfigureAwait(true);
        return new JsonObject
        {
            ["ok"] = snapshot.Manifests.Count > 0,
            ["snapshot"] = snapshot.ToJson(),
            ["summaryLines"] = Js.StringArray(summaryLines),
        };
    }

    // ---------------------------------------------------------------- 9. awacode.rust.deriveCommon

    private async Task<JsonNode?> DeriveCommonAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var active = await host.GetActiveDocumentAsync(Js.StringArg(args, 0), cancellation).ConfigureAwait(true);
        if (active is null)
        {
            await host.NotifyAsync(NotifyLevel.Warning, "Open a Rust file and place cursor on a `struct` or `enum` to derive common traits.").ConfigureAwait(true);
            return Failure("no-document");
        }
        var settings = host.GetSettings();
        int cursorLine = CursorLine(args, 1, active);
        IReadOnlyList<string> traits = args.Count > 2 && args[2].ValueKind == JsonValueKind.Array
            ? Js.NonBlankStrings(args[2])
            : settings.DeriveDefaultTraits;

        var result = RustAstLite.InsertOrMergeDeriveTraits(active.Document.GetText(), cursorLine, traits);
        if (result.TargetName is null)
        {
            await host.NotifyAsync(NotifyLevel.Warning, $"No Rust struct or enum declaration found at line {cursorLine + 1}.").ConfigureAwait(true);
            return Js.Spread(Failure("no-type-at-cursor"), result.ToJson());
        }
        if (result.Changed)
        {
            await host.ApplyFullDocumentEditAsync(active.Document, result.Text, cancellation).ConfigureAwait(true);
            await host.NotifyAsync(NotifyLevel.Info,
                $"{(result.Merged ? "Merged" : "Inserted")} #[derive({string.Join(", ", result.FinalTraits)})] on {result.TargetKind} {result.TargetName}.")
                .ConfigureAwait(true);
        }
        else
        {
            await host.NotifyAsync(NotifyLevel.Info, $"{result.TargetKind} {result.TargetName} already derives {string.Join(", ", traits)}.").ConfigureAwait(true);
        }
        return Js.Spread(new JsonObject { ["ok"] = true }, result.ToJson());
    }

    // ---------------------------------------------------------------- 10. awacode.rust.expandMacroHint

    private async Task<JsonNode?> ExpandMacroHintAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var active = await host.GetActiveDocumentAsync(Js.StringArg(args, 0), cancellation).ConfigureAwait(true);
        if (active is null)
        {
            await host.NotifyAsync(NotifyLevel.Warning, "Open a Rust file to inspect macro expansion hints.").ConfigureAwait(true);
            return Failure("no-document");
        }
        int cursorLine = CursorLine(args, 1, active);
        var hint = RustAstLite.FindMacroInvocationAtLine(active.Document.GetText(), cursorLine);
        host.Log(hint.Summary);
        foreach (string d in hint.Details)
            host.Log($"  {d}");
        await host.NotifyAsync(NotifyLevel.Info, $"{hint.Summary} — run `{hint.CargoExpandCommand}`").ConfigureAwait(true);
        return Js.Spread(new JsonObject { ["ok"] = true }, hint.ToJson());
    }

    // ---------------------------------------------------------------- 11. awacode.rust.generateLaunchJson

    private async Task<JsonNode?> GenerateLaunchJsonAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var workspaceRoots = host.GetWorkspaceRoots();
        string? root = Js.StringArg(args, 0) is { } targetRoot && targetRoot.Trim().Length > 0
            ? PathUtil.Resolve(targetRoot.Trim())
            : workspaceRoots.Count > 0 ? workspaceRoots[0] : null;
        if (root is null)
        {
            await host.NotifyAsync(NotifyLevel.Warning, "Open a workspace folder to generate `.vscode/launch.json`.").ConfigureAwait(true);
            return Failure("no-workspace");
        }
        var snap = await DiscoverAsync([root], cancellation).ConfigureAwait(true);
        var newConfigs = RustDebugConfigurationProvider.BuildRustLaunchConfigurations(snap);
        string vscodeDir = Path.Join(root, ".vscode");
        string launchPath = Path.Join(vscodeDir, "launch.json");
        Directory.CreateDirectory(vscodeDir);

        var (existing, merged, readReason, readError) = await ReadLaunchJsonAsync(launchPath, cancellation).ConfigureAwait(true);
        if (readError is not null)
        {
            await host.NotifyAsync(NotifyLevel.Error, readError).ConfigureAwait(true);
            return new JsonObject
            {
                ["ok"] = false,
                ["reason"] = readReason ?? "invalid-launch-json",
                ["filePath"] = launchPath,
                ["error"] = readError,
            };
        }
        if (existing!["configurations"] is not JsonArray)
            existing["configurations"] = new JsonArray();
        var configurations = (JsonArray)existing["configurations"]!;

        var existingNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in configurations)
        {
            if (c is JsonObject o && o["name"] is JsonValue n && n.GetValueKind() == JsonValueKind.String)
                existingNames.Add(n.GetValue<string>());
        }
        int addedCount = 0;
        foreach (var cfg in newConfigs)
        {
            string name = cfg["name"]!.GetValue<string>();
            if (!existingNames.Contains(name))
            {
                configurations.Add((JsonNode)cfg);
                addedCount++;
            }
        }
        if (!Js.Truthy(existing["version"]))
            existing["version"] = "0.2.0";
        await File.WriteAllTextAsync(launchPath, Js.Stringify(existing) + "\n", new System.Text.UTF8Encoding(false), cancellation).ConfigureAwait(true);
        await host.OpenAndShowFileAsync(launchPath, null, cancellation).ConfigureAwait(true);
        await host.NotifyAsync(NotifyLevel.Info, $"Generated Rust LLDB launch.json ({addedCount} configuration(s) added).").ConfigureAwait(true);
        return new JsonObject
        {
            ["ok"] = true,
            ["filePath"] = launchPath,
            ["merged"] = merged,
            ["addedCount"] = addedCount,
            ["configurations"] = configurations.DeepClone(),
        };
    }

    private static readonly JsonDocumentOptions JsoncOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Existing launch.json (JSONC with comments and trailing commas), or a fresh <c>{ version, configurations }</c> if missing/empty; returns an error rather than overwriting malformed non-empty files.</summary>
    private static async Task<(JsonObject? Existing, bool Merged, string? Reason, string? Error)> ReadLaunchJsonAsync(string launchPath, CancellationToken cancellation)
    {
        if (File.Exists(launchPath))
        {
            string text;
            try
            {
                text = await File.ReadAllTextAsync(launchPath, cancellation).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (null, false, "read-error", $"Failed to read existing `{launchPath}`: {ex.Message}");
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    if (JsonNode.Parse(text, documentOptions: JsoncOptions) is JsonObject parsed)
                        return (parsed, true, null, null);
                    return (null, false, "invalid-launch-json", $"Existing `{launchPath}` is not a JSON object; aborting to avoid overwriting it.");
                }
                catch (JsonException ex)
                {
                    return (null, false, "invalid-launch-json", $"Existing `{launchPath}` could not be parsed as JSON/JSONC ({ex.Message}); aborting to avoid overwriting it.");
                }
            }
        }
        return (new JsonObject { ["version"] = "0.2.0", ["configurations"] = new JsonArray() }, false, null, null);
    }

    // ---------------------------------------------------------------- 12. awacode.rust.doctor

    /// <summary>Re-scans the workspace, detects the toolchain and updates both status bar items.</summary>
    public async Task<(RustDoctorReport Report, RustToolingStatus Tooling)> RunDoctorAsync(CancellationToken cancellation)
    {
        var settings = host.GetSettings();
        cachedWorkspace = await DiscoverAsync(host.GetWorkspaceRoots(), cancellation).ConfigureAwait(true);
        var tooling = await RustDetector.DetectRustToolingAsync(settings, environment, cancellation).ConfigureAwait(true);
        var report = RustDetector.BuildRustDoctorReport(tooling, cachedWorkspace);
        statusBar.UpdateFromWorkspace(cachedWorkspace);
        statusBar.UpdateFromDoctor(report);
        return (report, tooling);
    }

    private async Task<JsonNode?> DoctorAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        var (report, tooling) = await RunDoctorAsync(cancellation).ConfigureAwait(true);
        foreach (string line in report.SummaryLines)
            host.Log(line);
        var level = report.Health switch
        {
            "missing-rustc" => NotifyLevel.Error,
            "degraded" => NotifyLevel.Warning,
            _ => NotifyLevel.Info,
        };
        await host.NotifyAsync(level,
            $"Rust Doctor: {report.Health} (rustc={tooling.Rustc.Version ?? "missing"}, cargo={(tooling.Cargo.Available ? "ok" : "missing")}, " +
            $"rust-analyzer={(tooling.RustAnalyzer.Available ? "ok" : "missing")})").ConfigureAwait(true);
        return report.ToJson();
    }

    // ---------------------------------------------------------------- 13. awacode.rust.runTest

    private async Task<JsonNode?> RunTestAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        string? filePath = Js.StringArg(args, 0);
        string? fullPath = Js.StringArg(args, 1);

        if (filePath is null && ResolveExplorerNode(args) is { } node)
        {
            filePath = node.FilePath ?? node.CrateDir;
            fullPath = node.TestFullPath;
        }
        else if (filePath is null && args.Count > 0 && args[0].ValueKind == JsonValueKind.Object)
        {
            if (args[0].TryGetProperty("filePath", out var fp) && fp.ValueKind == JsonValueKind.String)
                filePath = fp.GetString();
            if (args[0].TryGetProperty("fullPath", out var fpn) && fpn.ValueKind == JsonValueKind.String)
                fullPath = fpn.GetString();
        }

        if (string.IsNullOrWhiteSpace(fullPath))
            return await TestAtCursorAsync(args, cancellation).ConfigureAwait(true);

        string? cwd = await ResolveCargoDirectoryAsync(filePath, cancellation).ConfigureAwait(true);
        var res = await ExecuteCargoAsync("test", [fullPath, "--", "--exact", "--nocapture"], cwd, cancellation).ConfigureAwait(true);
        await NotifyResultAsync(res.Ok, $"Rust test {fullPath} passed.", $"Rust test {fullPath} failed (exit {res.ExitCode}).").ConfigureAwait(true);
        var result = res.ToJson();
        result["fullPath"] = fullPath;
        result["filePath"] = filePath;
        return result;
    }

    // ---------------------------------------------------------------- 14. awacode.rust.debugTest

    private async Task<JsonNode?> DebugTestAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        string? filePath = Js.StringArg(args, 0);
        string? fullPath = Js.StringArg(args, 1);

        if (filePath is null && ResolveExplorerNode(args) is { } node)
        {
            filePath = node.FilePath ?? node.CrateDir;
            fullPath = node.TestFullPath;
        }
        else if (filePath is null && args.Count > 0 && args[0].ValueKind == JsonValueKind.Object)
        {
            if (args[0].TryGetProperty("filePath", out var fp) && fp.ValueKind == JsonValueKind.String)
                filePath = fp.GetString();
            if (args[0].TryGetProperty("fullPath", out var fpn) && fpn.ValueKind == JsonValueKind.String)
                fullPath = fpn.GetString();
        }

        if (string.IsNullOrWhiteSpace(fullPath))
        {
            var active = await host.GetActiveDocumentAsync(filePath, cancellation).ConfigureAwait(true);
            if (active is not null)
            {
                filePath ??= active.Document.FileName;
                if (RustAstLite.FindRustTestAtLine(active.Document.GetText(), active.CursorLine ?? 0) is { } found)
                    fullPath = found.FullPath;
            }
        }

        if (string.IsNullOrWhiteSpace(fullPath))
        {
            await host.NotifyAsync(NotifyLevel.Warning, "No Rust #[test] function specified or found at cursor to debug.").ConfigureAwait(true);
            return Failure("no-test");
        }

        string? crateDir = await ResolveCargoDirectoryAsync(filePath, cancellation).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(crateDir))
        {
            await host.NotifyAsync(NotifyLevel.Warning, "No Cargo crate directory available to debug test.").ConfigureAwait(true);
            return Failure("no-workspace");
        }

        var manifest = CargoTomlParser.FindEnclosingCargoManifest(filePath ?? crateDir, host.GetWorkspaceRoots());
        string pkgName = manifest?.Package?.Name ?? Path.GetFileName(crateDir.TrimEnd('/', '\\')) ?? "${workspaceFolderBasename}";

        var cargoArgs = new List<string> { "test", "--no-run" };
        string filterKind = "lib";
        string filterName = pkgName;

        string normalizedPath = (filePath ?? "").Replace('\\', '/');
        int testsIdx = normalizedPath.LastIndexOf("/tests/", StringComparison.Ordinal);
        if (testsIdx >= 0 && normalizedPath.EndsWith(".rs", StringComparison.OrdinalIgnoreCase))
        {
            string testTarget = Path.GetFileNameWithoutExtension(normalizedPath[(testsIdx + "/tests/".Length)..]);
            cargoArgs.Add($"--test={testTarget}");
            filterKind = "test";
            filterName = testTarget;
        }
        else if (normalizedPath.EndsWith("/src/main.rs", StringComparison.OrdinalIgnoreCase))
        {
            cargoArgs.Add($"--bin={pkgName}");
            filterKind = "bin";
            filterName = pkgName;
        }
        else
        {
            cargoArgs.Add("--lib");
        }
        cargoArgs.Add($"--package={pkgName}");

        var config = new JsonObject
        {
            ["name"] = $"Rust: Debug test {fullPath} (LLDB)",
            ["type"] = RustDebugConfigurationProvider.DebugType,
            ["request"] = "launch",
            ["cargo"] = new JsonObject
            {
                ["args"] = Js.StringArray(cargoArgs),
                ["filter"] = new JsonObject { ["name"] = filterName, ["kind"] = filterKind },
            },
            ["args"] = Js.StringArray([fullPath, "--exact", "--nocapture"]),
            ["cwd"] = crateDir,
            ["sourceLanguages"] = Js.StringArray(["rust"]),
        };

        bool started = await host.StartDebuggingAsync(config, cancellation).ConfigureAwait(true);
        if (!started)
            await host.NotifyAsync(NotifyLevel.Warning, $"Could not start LLDB debug session for {fullPath}.").ConfigureAwait(true);

        return new JsonObject
        {
            ["ok"] = started,
            ["started"] = started,
            ["fullPath"] = fullPath,
            ["filePath"] = filePath,
            ["configuration"] = config.DeepClone(),
        };
    }

    // ---------------------------------------------------------------- 15. awacode.rust.debugBin

    private async Task<JsonNode?> DebugBinAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        string? filePath = Js.StringArg(args, 0);
        string? targetName = Js.StringArg(args, 1);
        string targetKind = Js.StringArg(args, 2) ?? "bin";

        if (filePath is null && ResolveExplorerNode(args) is { } node)
        {
            filePath = node.FilePath ?? node.CrateDir;
            targetName = node.TargetName;
            targetKind = node.Kind == RustExplorerNodeKind.Example ? "example" : "bin";
        }

        string? crateDir = await ResolveCargoDirectoryAsync(filePath, cancellation).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(crateDir))
        {
            await host.NotifyAsync(NotifyLevel.Warning, "No Cargo crate directory available to debug.").ConfigureAwait(true);
            return Failure("no-workspace");
        }

        var manifest = CargoTomlParser.FindEnclosingCargoManifest(filePath ?? crateDir, host.GetWorkspaceRoots());
        string pkgName = manifest?.Package?.Name ?? Path.GetFileName(crateDir.TrimEnd('/', '\\')) ?? "${workspaceFolderBasename}";

        if (string.IsNullOrWhiteSpace(targetName) && !string.IsNullOrWhiteSpace(filePath))
        {
            var inferred = InferTargetFromSourcePath(filePath);
            if (inferred.Kind is not null && inferred.Name is not null)
            {
                targetKind = inferred.Kind;
                targetName = inferred.Name;
            }
        }
        targetName ??= (manifest?.Bins.Count > 0 ? manifest.Bins[0].Name : null) ?? manifest?.Package?.DefaultRun ?? pkgName;

        string targetFlag = targetKind == "example" ? $"--example={targetName}" : $"--bin={targetName}";
        var config = new JsonObject
        {
            ["name"] = $"Rust: Debug {targetName} (LLDB)",
            ["type"] = RustDebugConfigurationProvider.DebugType,
            ["request"] = "launch",
            ["cargo"] = new JsonObject
            {
                ["args"] = Js.StringArray(["build", targetFlag, $"--package={pkgName}"]),
                ["filter"] = new JsonObject { ["name"] = targetName, ["kind"] = targetKind },
            },
            ["args"] = new JsonArray(),
            ["cwd"] = crateDir,
            ["sourceLanguages"] = Js.StringArray(["rust"]),
        };

        bool started = await host.StartDebuggingAsync(config, cancellation).ConfigureAwait(true);
        if (!started)
            await host.NotifyAsync(NotifyLevel.Warning, $"Could not start LLDB debug session for {targetName}.").ConfigureAwait(true);

        return new JsonObject
        {
            ["ok"] = started,
            ["started"] = started,
            ["targetName"] = targetName,
            ["targetKind"] = targetKind,
            ["configuration"] = config.DeepClone(),
        };
    }

    // ---------------------------------------------------------------- 16. awacode.rust.explorer.refresh

    private async Task<JsonNode?> RefreshExplorerAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        await RefreshWorkspaceAsync(cancellation).ConfigureAwait(true);
        return new JsonObject
        {
            ["ok"] = true,
            ["manifestCount"] = cachedWorkspace.Manifests.Count,
        };
    }

    // ---------------------------------------------------------------- 17. awacode.rust.explorer.openItem

    private async Task<JsonNode?> OpenExplorerItemAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation)
    {
        string? filePath = Js.StringArg(args, 0);
        int? line = Js.NumberArg(args, 1);

        if (filePath is null && ResolveExplorerNode(args) is { } node)
        {
            filePath = node.FilePath;
            line = node.Line is { } l ? l + 1 : null;
        }

        if (string.IsNullOrWhiteSpace(filePath))
            return Failure("no-file");

        var opened = await host.OpenAndShowFileAsync(filePath, line, cancellation).ConfigureAwait(true);
        return new JsonObject
        {
            ["ok"] = opened.Opened,
            ["opened"] = opened.Opened,
            ["shown"] = opened.Shown,
            ["uri"] = opened.Uri,
        };
    }
}
