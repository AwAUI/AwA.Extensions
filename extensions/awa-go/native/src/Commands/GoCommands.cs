using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaGo;

/// <summary>Result of a Go toolchain command (<c>GoCommandExecutionResult</c> in extension.ts).</summary>
public sealed record GoCommandExecutionResult(bool Ok, string Command, int ExitCode, string Stdout, string Stderr, string Cwd, string? Reason = null)
{
    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["ok"] = Ok,
            ["command"] = Command,
            ["exitCode"] = ExitCode,
            ["stdout"] = Stdout,
            ["stderr"] = Stderr,
            ["cwd"] = Cwd,
        };
        if (Reason is not null)
            json["reason"] = Reason;
        return json;
    }
}

/// <summary>
/// The twelve <c>awacode.go.*</c> commands (port of the <c>register(...)</c> handlers in extension.ts). Arguments and
/// JSON results match the TS ones; toolchain processes run without a shell with a 60 s timeout.
/// </summary>
public sealed class GoCommands(GoExtensionCore core)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    private GoHost Host => core.Host;

    private GoStatusBarManager StatusBar => core.StatusBar;

    public IReadOnlyDictionary<string, GoCommandHandler> CreateHandlers() => new Dictionary<string, GoCommandHandler>(StringComparer.Ordinal)
    {
        ["awacode.go.testAll"] = async (a, ct) => (await TestAllAsync(ResolveDirOrNodeArg(a), ct)).ToJson(),
        ["awacode.go.testPackage"] = async (a, ct) => (await TestPackageAsync(ResolveDirOrNodeArg(a), ct)).ToJson(),
        ["awacode.go.testAtCursor"] = async (a, ct) => await TestAtCursorAsync(Js.StringArg(a, 0), Js.NumberArg(a, 1), ct),
        ["awacode.go.runTest"] = async (a, ct) => await RunTestAsync(a, ct),
        ["awacode.go.debugTest"] = async (a, ct) => await DebugTestAsync(a, ct),
        ["awacode.go.build"] = async (a, ct) => (await BuildAsync(Js.StringArg(a, 0), ct)).ToJson(),
        ["awacode.go.run"] = async (a, ct) => (await RunAsync(Js.StringArg(a, 0), ct)).ToJson(),
        ["awacode.go.vet"] = async (a, ct) => (await VetAsync(Js.StringArg(a, 0), ct)).ToJson(),
        ["awacode.go.modTidy"] = async (a, ct) => (await ModTidyAsync(Js.StringArg(a, 0), ct)).ToJson(),
        ["awacode.go.formatFile"] = async (a, ct) => await FormatFileAsync(Js.StringArg(a, 0), ct),
        ["awacode.go.addStructTags"] = async (a, ct) => await AddStructTagsAsync(a, ct),
        ["awacode.go.inspectModule"] = async (a, ct) => await InspectModuleAsync(Js.StringArg(a, 0), ct),
        ["awacode.go.generateLaunchJson"] = async (a, ct) => await GenerateLaunchJsonAsync(Js.StringArg(a, 0), ct),
        ["awacode.go.doctor"] = async (_, ct) => (await DoctorAsync(ct)).ToJson(),
        ["awacode.go.explorer.refresh"] = async (_, ct) => await RefreshExplorerAsync(ct),
        ["awacode.go.explorer.openItem"] = async (a, ct) => await OpenExplorerItemAsync(a, ct),
    };

    private string? ResolveDirOrNodeArg(IReadOnlyList<JsonElement> args)
    {
        if (Js.StringArg(args, 0) is { } s)
            return s;
        if (ResolveExplorerNode(args) is { } node)
            return node.PackageDir ?? node.ModuleDir ?? node.FilePath;
        return null;
    }

    private GoExplorerNode? ResolveExplorerNode(IReadOnlyList<JsonElement> args)
    {
        if (Js.ObjectArg(args, 0) is not { } obj)
            return null;
        string? rawId = null;
        if (obj.TryGetProperty("handle", out var h) && h.ValueKind == JsonValueKind.String)
            rawId = h.GetString();
        else if (obj.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
            rawId = id.GetString();
        return rawId is not null ? core.Explorer.FindNodeById(rawId) : null;
    }

    private (string? FilePath, string? TestName, string Kind) ResolveTestTargetArgs(IReadOnlyList<JsonElement> args)
    {
        string? filePath = Js.StringArg(args, 0);
        string? testName = Js.StringArg(args, 1);
        string? kind = Js.StringArg(args, 2);

        if (filePath is null && Js.ObjectArg(args, 0) is { } obj)
        {
            if (ResolveExplorerNode(args) is { } node)
            {
                filePath = node.FilePath ?? node.PackageDir;
                testName = node.TestName;
                kind = node.TestKind;
            }
            else
            {
                if (obj.TryGetProperty("filePath", out var fp) && fp.ValueKind == JsonValueKind.String)
                    filePath = fp.GetString();
                if (obj.TryGetProperty("testName", out var tn) && tn.ValueKind == JsonValueKind.String)
                    testName = tn.GetString();
                if (obj.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String)
                    kind = k.GetString();
            }
        }

        if (string.IsNullOrEmpty(kind) && !string.IsNullOrEmpty(testName))
        {
            kind = testName.StartsWith("Benchmark", StringComparison.Ordinal) ? "benchmark"
                : testName.StartsWith("Fuzz", StringComparison.Ordinal) ? "fuzz"
                : testName.StartsWith("Example", StringComparison.Ordinal) ? "example"
                : "test";
        }

        return (filePath, testName, string.IsNullOrEmpty(kind) ? "test" : kind);
    }

    // ------------------------------------------------------------------ helpers

    public static Dictionary<string, string> BuildGoEnv(GoExtensionSettings settings)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (settings.Goroot.Length > 0) env["GOROOT"] = settings.Goroot;
        if (settings.Gopath.Length > 0) env["GOPATH"] = settings.Gopath;
        return env;
    }

    public static async Task<GoCommandExecutionResult> RunGoSubprocessAsync(
        string executable,
        IReadOnlyList<string> args,
        string cwd,
        GoExtensionSettings settings,
        string? input = null,
        TimeSpan? timeout = null,
        CancellationToken cancellation = default)
    {
        var proc = await ProcessRunner.RunAsync(executable, args, cwd, timeout ?? DefaultTimeout, BuildGoEnv(settings), input, cancellation);
        int exitCode = proc.ExitCode ?? 1;
        return new GoCommandExecutionResult(
            proc.Ok,
            string.Join(' ', [executable, .. args]),
            exitCode,
            proc.Stdout,
            proc.Started ? proc.Stderr : proc.Error ?? "",
            cwd);
    }

    public static List<string> BuildTestArgs(GoExtensionSettings settings, string target, IReadOnlyList<string>? extraArgs = null)
    {
        var args = new List<string> { "test" };
        foreach (string flag in settings.TestFlags)
        {
            if (!args.Contains(flag)) args.Add(flag);
        }
        if (settings.TestRace && !args.Contains("-race"))
            args.Add("-race");
        if (settings.TestTimeout.Length > 0 && !args.Contains("-timeout"))
        {
            args.Add("-timeout");
            args.Add(settings.TestTimeout);
        }
        if (extraArgs is not null) args.AddRange(extraArgs);
        args.Add(target);
        return args;
    }

    private async Task<string?> ResolveGoBinaryAsync(GoExtensionSettings settings, CancellationToken cancellation) =>
        (await GoDetector.DetectGoAsync(settings, core.ToolEnvironment, probeVersion: false, cancellation)).Path;

    private static string? Trimmed(string? value) => value?.Trim() is { Length: > 0 } t ? t : null;

    private async Task<string?> ResolveWorkingDirectoryAsync(string? preferredPath, CancellationToken cancellation)
    {
        var roots = Host.GetWorkspaceRoots();
        if (!string.IsNullOrEmpty(preferredPath))
        {
            string abs = Js.Resolve(preferredPath);
            if (GoModParser.FindEnclosingGoModule(abs, roots)?.Dir is { } dir) return dir;
            return Directory.Exists(abs) ? abs : Js.Dirname(abs);
        }
        if (Host.Platform.ActiveEditor?.Document.FileName is { Length: > 0 } fileName)
        {
            if (GoModParser.FindEnclosingGoModule(fileName, roots)?.Dir is { } dir) return dir;
            return Js.Dirname(fileName);
        }
        var snap = await core.DiscoverAsync(roots, cancellation);
        if (snap.PrimaryModule?.Dir is { } primaryDir) return primaryDir;
        return roots.Count > 0 ? roots[0] : null;
    }

    private void LogOutput(GoCommandExecutionResult res)
    {
        if (res.Stdout.Length > 0) Host.Log(res.Stdout.TrimEnd());
        if (res.Stderr.Length > 0) Host.Log(res.Stderr.TrimEnd());
    }

    private async Task<GoCommandExecutionResult> RunAndReportAsync(
        string goBin,
        List<string> args,
        string cwd,
        GoExtensionSettings settings,
        string successMessage,
        string failurePrefix,
        NotifyLevel failureLevel,
        CancellationToken cancellation)
    {
        Host.Log($"Running: {goBin} {string.Join(' ', args)} (cwd={cwd})");
        var res = await RunGoSubprocessAsync(goBin, args, cwd, settings, cancellation: cancellation);
        LogOutput(res);
        await Host.NotifyAsync(res.Ok ? NotifyLevel.Info : failureLevel, res.Ok ? successMessage : $"{failurePrefix} (exit {res.ExitCode}).");
        return res;
    }

    // ------------------------------------------------------------------ 1. awacode.go.testAll

    public async Task<GoCommandExecutionResult> TestAllAsync(string? targetDir, CancellationToken cancellation = default)
    {
        var settings = Host.GetSettings();
        string? goBin = await ResolveGoBinaryAsync(settings, cancellation);
        string? cwd = await ResolveWorkingDirectoryAsync(targetDir, cancellation);
        if (goBin is null)
        {
            await Host.NotifyAsync(NotifyLevel.Error, "Go toolchain (`go`) not found. Run Go Doctor for details.");
            return new GoCommandExecutionResult(false, "go test ./...", 1, "", "go binary not found", cwd ?? "", "missing-go");
        }
        if (cwd is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "No workspace folder or Go module available for `go test ./...`.");
            return new GoCommandExecutionResult(false, "go test ./...", 1, "", "no workspace", "", "no-workspace");
        }
        return await RunAndReportAsync(goBin, BuildTestArgs(settings, "./..."), cwd, settings,
            "Go tests passed (./...).", "Go tests failed", NotifyLevel.Error, cancellation);
    }

    // ------------------------------------------------------------------ 2. awacode.go.testPackage

    public async Task<GoCommandExecutionResult> TestPackageAsync(string? targetPath, CancellationToken cancellation = default)
    {
        var settings = Host.GetSettings();
        string? goBin = await ResolveGoBinaryAsync(settings, cancellation);
        string? pkgDir;
        if (Trimmed(targetPath) is { } target)
        {
            string abs = Js.Resolve(target);
            pkgDir = abs.EndsWith(".go", StringComparison.Ordinal) ? Js.Dirname(abs) : abs;
        }
        else if (await Host.GetActiveDocumentAsync(cancellation: cancellation) is { } active && active.Document.FileName.Length > 0)
        {
            pkgDir = Js.Dirname(active.Document.FileName);
        }
        else
        {
            pkgDir = await ResolveWorkingDirectoryAsync(null, cancellation);
        }
        if (goBin is null)
        {
            await Host.NotifyAsync(NotifyLevel.Error, "Go toolchain (`go`) not found.");
            return new GoCommandExecutionResult(false, "go test .", 1, "", "go binary not found", pkgDir ?? "", "missing-go");
        }
        if (pkgDir is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "No Go package directory available to test.");
            return new GoCommandExecutionResult(false, "go test .", 1, "", "no package dir", "", "no-package");
        }
        return await RunAndReportAsync(goBin, BuildTestArgs(settings, "."), pkgDir, settings,
            "Go package tests passed.", "Go package tests failed", NotifyLevel.Error, cancellation);
    }

    // ------------------------------------------------------------------ 3. awacode.go.testAtCursor

    public async Task<JsonObject> TestAtCursorAsync(string? targetUri, int? explicitLine, CancellationToken cancellation = default)
    {
        var active = await Host.GetActiveDocumentAsync(targetUri, cancellation);
        if (active is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "Open a Go test file (`*_test.go`) to run test at cursor.");
            return new JsonObject { ["ok"] = false, ["reason"] = "no-document" };
        }
        int cursorLine = explicitLine ?? active.Editor?.CursorLine ?? 0;
        var found = GoAstLite.FindGoTestAtLine(active.Document.GetText(), cursorLine);
        if (found is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, $"No Go Test/Benchmark/Fuzz function found enclosing line {cursorLine + 1}.");
            return new JsonObject { ["ok"] = false, ["reason"] = "no-test-at-cursor", ["line"] = cursorLine };
        }

        var settings = Host.GetSettings();
        string? goBin = await ResolveGoBinaryAsync(settings, cancellation);
        string pkgDir = Js.Dirname(active.Document.FileName);
        string[] extraArgs = found.Test.Kind switch
        {
            "benchmark" => ["-run", "^$", "-bench", found.RunPattern],
            "fuzz" => ["-run", "^$", "-fuzz", found.RunPattern, "-fuzztime", "5s"],
            _ => ["-run", found.RunPattern],
        };
        var args = BuildTestArgs(settings, ".", extraArgs);

        if (goBin is null)
        {
            await Host.NotifyAsync(NotifyLevel.Error, "Go toolchain (`go`) not found.");
            return new JsonObject
            {
                ["ok"] = false,
                ["reason"] = "missing-go",
                ["testName"] = found.Test.Name,
                ["subtestName"] = found.Subtest?.Name,
                ["pattern"] = found.RunPattern,
                ["command"] = $"go {string.Join(' ', args)}",
            };
        }

        Host.Log($"Running cursor test {found.Test.Name}{(found.Subtest is not null ? $"/{found.Subtest.Name}" : "")}: {goBin} {string.Join(' ', args)}");
        var res = await RunGoSubprocessAsync(goBin, args, pkgDir, settings, cancellation: cancellation);
        LogOutput(res);
        await Host.NotifyAsync(
            res.Ok ? NotifyLevel.Info : NotifyLevel.Error,
            res.Ok ? $"Go test {found.Test.Name} passed." : $"Go test {found.Test.Name} failed (exit {res.ExitCode}).");
        var json = res.ToJson();
        json["testName"] = found.Test.Name;
        json["subtestName"] = found.Subtest?.Name;
        json["kind"] = found.Test.Kind;
        json["pattern"] = found.RunPattern;
        return json;
    }

    // ------------------------------------------------------------------ 4. awacode.go.build

    public async Task<GoCommandExecutionResult> BuildAsync(string? targetDir, CancellationToken cancellation = default)
    {
        var settings = Host.GetSettings();
        string? goBin = await ResolveGoBinaryAsync(settings, cancellation);
        string? cwd = await ResolveWorkingDirectoryAsync(targetDir, cancellation);
        if (goBin is null)
        {
            await Host.NotifyAsync(NotifyLevel.Error, "Go toolchain (`go`) not found.");
            return new GoCommandExecutionResult(false, "go build ./...", 1, "", "go binary not found", cwd ?? "", "missing-go");
        }
        if (cwd is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "No Go workspace or module directory available to build.");
            return new GoCommandExecutionResult(false, "go build ./...", 1, "", "no workspace", "", "no-workspace");
        }
        return await RunAndReportAsync(goBin, ["build", "./..."], cwd, settings,
            "Go build succeeded (./...).", "Go build failed", NotifyLevel.Error, cancellation);
    }

    // ------------------------------------------------------------------ 5. awacode.go.run

    public async Task<GoCommandExecutionResult> RunAsync(string? targetPath, CancellationToken cancellation = default)
    {
        var settings = Host.GetSettings();
        string? goBin = await ResolveGoBinaryAsync(settings, cancellation);
        string runTarget = ".";
        string? cwd;
        if (Trimmed(targetPath) is { } target)
        {
            string abs = Js.Resolve(target);
            if (abs.EndsWith(".go", StringComparison.Ordinal))
            {
                cwd = Js.Dirname(abs);
                runTarget = abs;
            }
            else
            {
                cwd = abs;
            }
        }
        else if (await Host.GetActiveDocumentAsync(cancellation: cancellation) is { } active &&
                 active.Document.FileName.EndsWith(".go", StringComparison.Ordinal))
        {
            cwd = Js.Dirname(active.Document.FileName);
        }
        else
        {
            cwd = await ResolveWorkingDirectoryAsync(null, cancellation);
        }
        if (goBin is null)
        {
            await Host.NotifyAsync(NotifyLevel.Error, "Go toolchain (`go`) not found.");
            return new GoCommandExecutionResult(false, $"go run {runTarget}", 1, "", "go binary not found", cwd ?? "", "missing-go");
        }
        if (cwd is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "No Go file or package directory available to run.");
            return new GoCommandExecutionResult(false, $"go run {runTarget}", 1, "", "no target", "", "no-target");
        }
        return await RunAndReportAsync(goBin, ["run", runTarget], cwd, settings,
            "Go program exited cleanly.", "Go run failed", NotifyLevel.Error, cancellation);
    }

    // ------------------------------------------------------------------ 6. awacode.go.vet

    public async Task<GoCommandExecutionResult> VetAsync(string? targetDir, CancellationToken cancellation = default)
    {
        var settings = Host.GetSettings();
        string? goBin = await ResolveGoBinaryAsync(settings, cancellation);
        string? cwd = await ResolveWorkingDirectoryAsync(targetDir, cancellation);
        if (goBin is null)
        {
            await Host.NotifyAsync(NotifyLevel.Error, "Go toolchain (`go`) not found.");
            return new GoCommandExecutionResult(false, "go vet ./...", 1, "", "go binary not found", cwd ?? "", "missing-go");
        }
        if (cwd is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "No Go workspace or module directory available to vet.");
            return new GoCommandExecutionResult(false, "go vet ./...", 1, "", "no workspace", "", "no-workspace");
        }
        return await RunAndReportAsync(goBin, ["vet", "./..."], cwd, settings,
            "go vet passed with zero issues.", "go vet reported issues", NotifyLevel.Warning, cancellation);
    }

    // ------------------------------------------------------------------ 7. awacode.go.modTidy

    public async Task<GoCommandExecutionResult> ModTidyAsync(string? targetDir, CancellationToken cancellation = default)
    {
        var settings = Host.GetSettings();
        string? goBin = await ResolveGoBinaryAsync(settings, cancellation);
        string? cwd = await ResolveWorkingDirectoryAsync(targetDir, cancellation);
        if (goBin is null)
        {
            await Host.NotifyAsync(NotifyLevel.Error, "Go toolchain (`go`) not found.");
            return new GoCommandExecutionResult(false, "go mod tidy", 1, "", "go binary not found", cwd ?? "", "missing-go");
        }
        if (cwd is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "No Go module directory available for `go mod tidy`.");
            return new GoCommandExecutionResult(false, "go mod tidy", 1, "", "no module", "", "no-module");
        }
        List<string> args = ["mod", "tidy"];
        Host.Log($"Running: {goBin} {string.Join(' ', args)} (cwd={cwd})");
        var res = await RunGoSubprocessAsync(goBin, args, cwd, settings, cancellation: cancellation);
        LogOutput(res);
        core.CachedWorkspace = await core.DiscoverAsync(Host.GetWorkspaceRoots(), cancellation);
        StatusBar.UpdateFromWorkspace(core.CachedWorkspace);
        await Host.NotifyAsync(res.Ok ? NotifyLevel.Info : NotifyLevel.Error, res.Ok ? "go mod tidy completed." : $"go mod tidy failed (exit {res.ExitCode}).");
        return res;
    }

    // ------------------------------------------------------------------ 8. awacode.go.formatFile

    public async Task<JsonObject> FormatFileAsync(string? targetUri, CancellationToken cancellation = default)
    {
        var active = await Host.GetActiveDocumentAsync(targetUri, cancellation);
        if (active is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "Open a Go file to format with gofmt.");
            return new JsonObject { ["ok"] = false, ["reason"] = "no-document" };
        }
        var settings = Host.GetSettings();
        string? fmtBin = (await GoDetector.DetectGofmtAsync(settings, core.ToolEnvironment, cancellation)).Path;
        if (fmtBin is null)
        {
            await Host.NotifyAsync(NotifyLevel.Error, "`gofmt` executable not found. Install Go or check PATH.");
            return new JsonObject { ["ok"] = false, ["reason"] = "missing-gofmt" };
        }
        string origText = active.Document.GetText();
        var roots = Host.GetWorkspaceRoots();
        string fallbackCwd = roots.Count > 0 && Directory.Exists(roots[0]) ? roots[0] : Environment.CurrentDirectory;
        string cwd = active.Document.FileName is { Length: > 0 } fn ? Js.Dirname(fn) : fallbackCwd;
        if (!Directory.Exists(cwd))
            cwd = fallbackCwd; // untitled / virtual documents
        var res = await RunGoSubprocessAsync(fmtBin, [], cwd, settings, input: origText, cancellation: cancellation);
        if (!res.Ok)
        {
            await Host.NotifyAsync(NotifyLevel.Error, $"gofmt failed: {(res.Stderr.Trim() is { Length: > 0 } err ? err : $"exit {res.ExitCode}")}");
            return new JsonObject { ["ok"] = false, ["exitCode"] = res.ExitCode, ["stderr"] = res.Stderr };
        }
        string formatted = res.Stdout;
        bool changed = formatted != origText;
        if (changed)
            await Host.ApplyFullDocumentEditAsync(active.Document, formatted, cancellation);
        await Host.NotifyAsync(NotifyLevel.Info, changed ? "Formatted Go file with gofmt." : "Go file is already gofmt-clean.");
        return new JsonObject { ["ok"] = true, ["changed"] = changed, ["text"] = formatted };
    }

    // ------------------------------------------------------------------ 9. awacode.go.addStructTags

    /// <summary>
    /// <c>addStructTags(argOrUri?, explicitOptions?)</c>: a string first argument is the target document; object
    /// arguments are <c>AddStructTagsOptions</c> (<c>cursorLine</c>, <c>tagKey</c>, <c>style</c>, <c>omitempty</c>,
    /// <c>includeUnexported</c>, <c>overwriteExisting</c>, <c>allStructs</c>), the second overriding the first.
    /// </summary>
    public async Task<JsonObject> AddStructTagsAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation = default)
    {
        string? targetUri = Js.StringArg(args, 0);
        var opts = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var source in new[] { Js.ObjectArg(args, 0), Js.ObjectArg(args, 1) })
        {
            if (source is not { } obj) continue;
            foreach (var prop in obj.EnumerateObject())
                opts[prop.Name] = prop.Value;
        }
        JsonElement? Opt(string name) => opts.TryGetValue(name, out var v) && v.ValueKind != JsonValueKind.Undefined ? v : null;
        string? OptString(string name) => Opt(name) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

        var active = await Host.GetActiveDocumentAsync(targetUri, cancellation);
        if (active is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "Open a Go file containing a struct declaration to add struct tags.");
            return new JsonObject { ["ok"] = false, ["reason"] = "no-document" };
        }

        var settings = Host.GetSettings();
        int? cursorLine = Opt("cursorLine") is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out var d) && double.IsFinite(d)
            ? (int)Math.Clamp(Math.Truncate(d), int.MinValue, int.MaxValue)
            : active.Editor?.CursorLine;
        string? tagKeyOption = OptString("tagKey");

        var result = GoAstLite.AddStructTagsToText(active.Document.GetText(), new AddStructTagsOptions
        {
            CursorLine = cursorLine,
            TagKey = tagKeyOption ?? "json",
            Style = OptString("style") ?? settings.StructTagsDefaultStyle,
            Omitempty = Js.Truthy(Opt("omitempty")),
            IncludeUnexported = Js.Truthy(Opt("includeUnexported")),
            OverwriteExisting = Js.Truthy(Opt("overwriteExisting")),
            AllStructs = Js.Truthy(Opt("allStructs")),
        });

        if (result.Changed)
        {
            await Host.ApplyFullDocumentEditAsync(active.Document, result.Text, cancellation);
            await Host.NotifyAsync(NotifyLevel.Info,
                $"Added {result.UpdatedFields} `{tagKeyOption ?? "json"}` struct tag(s) across {string.Join(", ", result.StructsUpdated)}.");
        }
        else
        {
            await Host.NotifyAsync(NotifyLevel.Info, "No untagged exported struct fields needed updates.");
        }
        return result.SpreadInto(new JsonObject { ["ok"] = true });
    }

    // ------------------------------------------------------------------ 10. awacode.go.inspectModule

    public async Task<JsonObject> InspectModuleAsync(string? targetRoot, CancellationToken cancellation = default)
    {
        IReadOnlyList<string> roots = Trimmed(targetRoot) is { } t ? [Js.Resolve(t)] : Host.GetWorkspaceRoots();
        var snapshot = await core.DiscoverAsync(roots, cancellation);
        core.CachedWorkspace = snapshot;
        StatusBar.UpdateFromWorkspace(snapshot);
        var summaryLines = GoModParser.FormatGoModuleSummary(snapshot);
        foreach (string line in summaryLines)
            Host.Log(line);
        var primary = snapshot.PrimaryModule;
        await Host.NotifyAsync(NotifyLevel.Info, primary is not null
            ? $"Go Module: {primary.ModulePath ?? "(unnamed)"} (go {primary.GoVersion ?? "?"}, {primary.Requires.Count} requires)"
            : "No go.mod / go.work found in workspace.");
        return new JsonObject
        {
            ["ok"] = snapshot.Modules.Count > 0 || snapshot.WorkFiles.Count > 0,
            ["snapshot"] = snapshot.ToJson(),
            ["summaryLines"] = Js.StringArray(summaryLines),
        };
    }

    // ------------------------------------------------------------------ 11. awacode.go.generateLaunchJson

    public async Task<JsonObject> GenerateLaunchJsonAsync(string? targetRoot, CancellationToken cancellation = default)
    {
        string? root = Trimmed(targetRoot) is { } t ? Js.Resolve(t) : Host.GetWorkspaceRoots().FirstOrDefault();
        if (root is null)
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "Open a workspace folder to generate `.vscode/launch.json`.");
            return new JsonObject { ["ok"] = false, ["reason"] = "no-workspace" };
        }
        var snap = await core.DiscoverAsync([root], cancellation);
        var newConfigs = GoDebugConfigurationProvider.BuildGoLaunchConfigurations(snap);
        string vscodeDir = Path.Join(root, ".vscode");
        string launchPath = Path.Join(vscodeDir, "launch.json");
        Directory.CreateDirectory(vscodeDir);

        var jsonOptions = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        JsonObject existing = new() { ["version"] = "0.2.0", ["configurations"] = new JsonArray() };
        bool merged = false;
        if (File.Exists(launchPath))
        {
            string raw;
            try
            {
                raw = await File.ReadAllTextAsync(launchPath, cancellation);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                string message = $"Failed to read existing `{launchPath}`: {ex.Message}";
                await Host.NotifyAsync(NotifyLevel.Error, message);
                return new JsonObject { ["ok"] = false, ["reason"] = "read-error", ["filePath"] = launchPath, ["error"] = message };
            }

            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    if (JsonNode.Parse(raw, documentOptions: jsonOptions) is JsonObject parsed)
                    {
                        existing = parsed;
                        if (existing["configurations"] is not JsonArray)
                            existing["configurations"] = new JsonArray();
                        merged = true;
                    }
                    else
                    {
                        string message = $"Existing `{launchPath}` is not a JSON object; aborting to avoid overwriting it.";
                        await Host.NotifyAsync(NotifyLevel.Error, message);
                        return new JsonObject { ["ok"] = false, ["reason"] = "invalid-launch-json", ["filePath"] = launchPath, ["error"] = message };
                    }
                }
                catch (JsonException ex)
                {
                    string message = $"Existing `{launchPath}` could not be parsed as JSON/JSONC ({ex.Message}); aborting to avoid overwriting it.";
                    await Host.NotifyAsync(NotifyLevel.Error, message);
                    return new JsonObject { ["ok"] = false, ["reason"] = "invalid-launch-json", ["filePath"] = launchPath, ["error"] = message };
                }
            }
        }

        var configurations = (JsonArray)existing["configurations"]!;
        var existingNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in configurations)
        {
            if (c is JsonObject o && o["name"] is JsonValue nv && nv.GetValueKind() == JsonValueKind.String)
                existingNames.Add(nv.GetValue<string>());
        }
        int added = 0;
        foreach (var cfg in newConfigs)
        {
            if (!existingNames.Contains(cfg["name"]!.GetValue<string>()))
            {
                configurations.Add((JsonNode)cfg);
                added++;
            }
        }
        if (!Js.Truthy(existing["version"]))
            existing["version"] = "0.2.0";
        await File.WriteAllTextAsync(launchPath, Js.Stringify(existing) + "\n", cancellation);
        await Host.OpenAndShowFileAsync(launchPath, cancellation: cancellation);
        await Host.NotifyAsync(NotifyLevel.Info, $"Generated Go Delve launch.json ({added} configuration(s) added).");
        return new JsonObject
        {
            ["ok"] = true,
            ["filePath"] = launchPath,
            ["merged"] = merged,
            ["addedCount"] = added,
            ["configurations"] = configurations.DeepClone(),
        };
    }

    // ------------------------------------------------------------------ 12. awacode.go.doctor

    public async Task<GoDoctorReport> DoctorAsync(CancellationToken cancellation = default)
    {
        var report = await core.RunDoctorAsync(cancellation);
        foreach (string line in report.SummaryLines)
            Host.Log(line);
        var tooling = report.Tooling;
        await Host.NotifyAsync(
            report.Health == "missing-go" ? NotifyLevel.Error : report.Health == "degraded" ? NotifyLevel.Warning : NotifyLevel.Info,
            $"Go Doctor: {report.Health} (go={tooling.Go.Version ?? "missing"}, gopls={(tooling.Gopls.Available ? "ok" : "missing")}, dlv={(tooling.Dlv.Available ? "ok" : "missing")})");
        return report;
    }

    // ------------------------------------------------------------------ 13. awacode.go.runTest

    public async Task<JsonObject> RunTestAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation = default)
    {
        var (filePath, testName, kind) = ResolveTestTargetArgs(args);
        if (string.IsNullOrWhiteSpace(testName))
            return await TestAtCursorAsync(filePath, null, cancellation);

        string? pkgDir = !string.IsNullOrWhiteSpace(filePath)
            ? (filePath.EndsWith(".go", StringComparison.OrdinalIgnoreCase) ? Js.Dirname(Js.Resolve(filePath)) : Js.Resolve(filePath))
            : await ResolveWorkingDirectoryAsync(null, cancellation);

        if (string.IsNullOrWhiteSpace(pkgDir))
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "No Go package directory available to run test.");
            return new JsonObject { ["ok"] = false, ["reason"] = "no-package", ["testName"] = testName };
        }

        var settings = Host.GetSettings();
        string? goBin = await ResolveGoBinaryAsync(settings, cancellation);
        string pattern = $"^{GoAstLite.EscapeRegExp(testName)}$";
        string[] extraArgs = kind switch
        {
            "benchmark" => ["-run", "^$", "-bench", pattern],
            "fuzz" => ["-run", "^$", "-fuzz", pattern, "-fuzztime", "5s"],
            _ => ["-run", pattern],
        };
        var testArgs = BuildTestArgs(settings, ".", extraArgs);

        if (goBin is null)
        {
            await Host.NotifyAsync(NotifyLevel.Error, "Go toolchain (`go`) not found.");
            return new JsonObject
            {
                ["ok"] = false,
                ["reason"] = "missing-go",
                ["testName"] = testName,
                ["kind"] = kind,
                ["pattern"] = pattern,
                ["command"] = $"go {string.Join(' ', testArgs)}",
            };
        }

        Host.Log($"Running test {testName}: {goBin} {string.Join(' ', testArgs)} (cwd={pkgDir})");
        var res = await RunGoSubprocessAsync(goBin, testArgs, pkgDir, settings, cancellation: cancellation);
        LogOutput(res);
        await Host.NotifyAsync(
            res.Ok ? NotifyLevel.Info : NotifyLevel.Error,
            res.Ok ? $"Go test {testName} passed." : $"Go test {testName} failed (exit {res.ExitCode}).");

        var json = res.ToJson();
        json["testName"] = testName;
        json["kind"] = kind;
        json["pattern"] = pattern;
        return json;
    }

    // ------------------------------------------------------------------ 14. awacode.go.debugTest

    public async Task<JsonObject> DebugTestAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation = default)
    {
        var (filePath, testName, kind) = ResolveTestTargetArgs(args);
        if (string.IsNullOrWhiteSpace(testName))
        {
            var active = await Host.GetActiveDocumentAsync(filePath, cancellation);
            if (active is not null)
            {
                filePath ??= active.Document.FileName;
                int line = active.Editor?.CursorLine ?? 0;
                if (GoAstLite.FindGoTestAtLine(active.Document.GetText(), line) is { } found)
                {
                    testName = found.Test.Name;
                    kind = found.Test.Kind;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(testName))
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "No Go test function specified or found at cursor to debug.");
            return new JsonObject { ["ok"] = false, ["reason"] = "no-test" };
        }

        string? pkgDir = !string.IsNullOrWhiteSpace(filePath)
            ? (filePath.EndsWith(".go", StringComparison.OrdinalIgnoreCase) ? Js.Dirname(Js.Resolve(filePath)) : Js.Resolve(filePath))
            : await ResolveWorkingDirectoryAsync(null, cancellation);

        if (string.IsNullOrWhiteSpace(pkgDir))
        {
            await Host.NotifyAsync(NotifyLevel.Warning, "No Go package directory available to debug.");
            return new JsonObject { ["ok"] = false, ["reason"] = "no-package", ["testName"] = testName };
        }

        var settings = Host.GetSettings();
        var dlv = await GoDetector.DetectDlvAsync(settings, core.ToolEnvironment, probeVersion: false, cancellation);
        string pattern = $"^{GoAstLite.EscapeRegExp(testName)}$";
        JsonArray dlvArgs = kind == "benchmark"
            ? Js.StringArray(["-test.run", "^$", "-test.bench", pattern])
            : Js.StringArray(["-test.run", pattern]);

        var config = new JsonObject
        {
            ["name"] = $"Go: Debug {testName} (Delve)",
            ["type"] = GoDebugConfigurationProvider.DebugType,
            ["request"] = "launch",
            ["mode"] = "test",
            ["program"] = pkgDir,
            ["args"] = dlvArgs,
            ["cwd"] = pkgDir,
        };
        if (!string.IsNullOrEmpty(dlv.Path))
            config["dlvToolPath"] = dlv.Path;

        bool started = await Host.StartDebuggingAsync(config, cancellation);
        if (!started)
            await Host.NotifyAsync(NotifyLevel.Warning, $"Could not start Delve debug session for {testName}.");

        return new JsonObject
        {
            ["ok"] = started,
            ["started"] = started,
            ["testName"] = testName,
            ["kind"] = kind,
            ["filePath"] = filePath,
            ["configuration"] = config.DeepClone(),
        };
    }

    // ------------------------------------------------------------------ 15. awacode.go.explorer.refresh

    public async Task<JsonObject> RefreshExplorerAsync(CancellationToken cancellation = default)
    {
        var snapshot = await core.DiscoverAsync(Host.GetWorkspaceRoots(), cancellation);
        core.CachedWorkspace = snapshot;
        StatusBar.UpdateFromWorkspace(snapshot);
        core.Explorer.UpdateSnapshot(snapshot);
        return new JsonObject
        {
            ["ok"] = true,
            ["moduleCount"] = snapshot.Modules.Count,
        };
    }

    // ------------------------------------------------------------------ 16. awacode.go.explorer.openItem

    public async Task<JsonObject> OpenExplorerItemAsync(IReadOnlyList<JsonElement> args, CancellationToken cancellation = default)
    {
        string? filePath = Js.StringArg(args, 0);
        int? line = Js.NumberArg(args, 1);

        if (filePath is null && ResolveExplorerNode(args) is { } node)
        {
            filePath = node.FilePath;
            line = node.Line is { } l ? l + 1 : null;
        }

        if (string.IsNullOrWhiteSpace(filePath))
            return new JsonObject { ["ok"] = false, ["reason"] = "no-file" };

        var opened = await Host.OpenAndShowFileAsync(filePath, line, cancellation);
        return new JsonObject
        {
            ["ok"] = opened.Opened,
            ["opened"] = opened.Opened,
            ["shown"] = opened.Shown,
            ["uri"] = opened.Uri,
        };
    }
}
