using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AwA.Code.Extensibility;

namespace AwaCSharp;

public sealed record MsBuildDiagnostic(string File, long Line, long Column, string Severity, string Code, string Message, string? Project)
{
    public JsonObject ToJson() => new()
    {
        ["file"] = File,
        ["line"] = Line,
        ["column"] = Column,
        ["severity"] = Severity,
        ["code"] = Code,
        ["message"] = Message,
        ["project"] = Project,
    };
}

public sealed record ParsedMsBuildResult(long ErrorCount, long WarningCount, IReadOnlyList<MsBuildDiagnostic> Diagnostics)
{
    public void WriteTo(JsonObject target)
    {
        target["errorCount"] = ErrorCount;
        target["warningCount"] = WarningCount;
        target["diagnostics"] = DiagnosticsJson();
    }

    public JsonArray DiagnosticsJson() => CommandJs.Array(Diagnostics.Select(static d => (JsonNode?)d.ToJson()));
}

public sealed record ParsedDotnetTestResult(long Passed, long Failed, long Skipped, long Total)
{
    public JsonObject ToJson() => new()
    {
        ["passed"] = Passed,
        ["failed"] = Failed,
        ["skipped"] = Skipped,
        ["total"] = Total,
    };
}

/// <summary>Result of one dotnet CLI invocation (TS <c>CliRunResult</c>).</summary>
public sealed record CliRunResult(bool Ok, int ExitCode, string Command, IReadOnlyList<string> Args, string Cwd, string Stdout, string Stderr)
{
    public string CombinedOutput => SolutionNodeCompat.JsTrim($"{Stdout}\n{Stderr}");

    public JsonObject ToJson() => new()
    {
        ["ok"] = Ok,
        ["exitCode"] = ExitCode,
        ["command"] = Command,
        ["args"] = CommandJs.StringArray(Args),
        ["cwd"] = Cwd,
        ["stdout"] = Stdout,
        ["stderr"] = Stderr,
        ["combinedOutput"] = CombinedOutput,
    };
}

/// <summary>
/// Port of commands/dotnetCliCommands.ts: dotnet build/test/restore/clean/format, add package/reference, inspect
/// packages, plus the MSBuild and <c>dotnet test</c> output parsers.
/// </summary>
public static partial class DotnetCliCommands
{
    [GeneratedRegex(@"^[\t\n\v\f\r    -     　﻿]*([^\t\n\v\f\r    -     　﻿(][^(]*?)\(([0-9]+),([0-9]+)(?:,[0-9]+,[0-9]+)?\):[\t\n\v\f\r    -     　﻿]+(error|warning|info)[\t\n\v\f\r    -     　﻿]+([A-Za-z]+[0-9]+)[\t\n\v\f\r    -     　﻿]*:[\t\n\v\f\r    -     　﻿]*([^\n\r  ]+?)(?:[\t\n\v\f\r    -     　﻿]*\[([^\n\r  ]+)\])?\z")]
    private static partial Regex MsBuildLineRegex();

    [GeneratedRegex(@"\r?\n")]
    private static partial Regex LineBreakRegex();

    [GeneratedRegex(@"([0-9]+)[\t\n\v\f\r    -     　﻿]+Error\(s\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SummaryErrorRegex();

    [GeneratedRegex(@"([0-9]+)[\t\n\v\f\r    -     　﻿]+Warning\(s\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SummaryWarningRegex();

    [GeneratedRegex(@"Failed:[\t\n\v\f\r    -     　﻿]*([0-9]+),[\t\n\v\f\r    -     　﻿]*Passed:[\t\n\v\f\r    -     　﻿]*([0-9]+),[\t\n\v\f\r    -     　﻿]*Skipped:[\t\n\v\f\r    -     　﻿]*([0-9]+),[\t\n\v\f\r    -     　﻿]*Total:[\t\n\v\f\r    -     　﻿]*([0-9]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VsTestSummaryRegex();

    [GeneratedRegex(@"total:[\t\n\v\f\r    -     　﻿]*([0-9]+),[\t\n\v\f\r    -     　﻿]*failed:[\t\n\v\f\r    -     　﻿]*([0-9]+),[\t\n\v\f\r    -     　﻿]*succeeded:[\t\n\v\f\r    -     　﻿]*([0-9]+),[\t\n\v\f\r    -     　﻿]*skipped:[\t\n\v\f\r    -     　﻿]*([0-9]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MtpSummaryRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z")]
    private static partial Regex NuGetIdRegex();

    private static long Num(string digits) =>
        double.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var d) && d <= long.MaxValue ? (long)d : long.MaxValue;

    public static ParsedMsBuildResult ParseMsBuildOutput(string output)
    {
        var diagnostics = new List<MsBuildDiagnostic>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawLine in LineBreakRegex().Split(output))
        {
            var m = MsBuildLineRegex().Match(rawLine);
            if (!m.Success) continue;
            var diag = new MsBuildDiagnostic(
                SolutionNodeCompat.JsTrim(m.Groups[1].Value),
                Num(m.Groups[2].Value),
                Num(m.Groups[3].Value),
                m.Groups[4].Value.ToLowerInvariant(),
                m.Groups[5].Value,
                SolutionNodeCompat.JsTrim(m.Groups[6].Value),
                m.Groups[7].Success ? SolutionNodeCompat.JsTrim(m.Groups[7].Value) : null);
            if (seen.Add($"{diag.File}:{diag.Line}:{diag.Column}:{diag.Code}:{diag.Message}"))
                diagnostics.Add(diag);
        }

        long errorCount = diagnostics.Count(static d => d.Severity == "error");
        long warningCount = diagnostics.Count(static d => d.Severity == "warning");
        var summaryErr = SummaryErrorRegex().Match(output);
        var summaryWarn = SummaryWarningRegex().Match(output);
        if (summaryErr.Success && errorCount == 0) errorCount = Num(summaryErr.Groups[1].Value);
        if (summaryWarn.Success && warningCount == 0) warningCount = Num(summaryWarn.Groups[1].Value);
        return new ParsedMsBuildResult(errorCount, warningCount, diagnostics);
    }

    public static ParsedDotnetTestResult ParseDotnetTestOutput(string output)
    {
        long passed = 0, failed = 0, skipped = 0, total = 0;
        var matched = false;
        foreach (Match m in VsTestSummaryRegex().Matches(output))
        {
            matched = true;
            failed += Num(m.Groups[1].Value);
            passed += Num(m.Groups[2].Value);
            skipped += Num(m.Groups[3].Value);
            total += Num(m.Groups[4].Value);
        }
        if (!matched)
        {
            foreach (Match m in MtpSummaryRegex().Matches(output))
            {
                total += Num(m.Groups[1].Value);
                failed += Num(m.Groups[2].Value);
                passed += Num(m.Groups[3].Value);
                skipped += Num(m.Groups[4].Value);
            }
        }
        return new ParsedDotnetTestResult(passed, failed, skipped, total);
    }

    public static string? ValidateNuGetPackageId(string? input)
    {
        var trimmed = SolutionNodeCompat.JsTrim(input ?? "");
        if (trimmed.Length == 0) return "Package ID cannot be empty / 请输入 NuGet 包 ID。";
        if (!NuGetIdRegex().IsMatch(trimmed) || trimmed.Contains("..", StringComparison.Ordinal))
            return "Invalid NuGet package ID format (e.g. Newtonsoft.Json or Serilog.AspNetCore).";
        return null;
    }

    /// <summary>Large solutions legitimately build or test for many minutes; the user can cancel earlier.</summary>
    public const int DefaultTimeoutMs = 30 * 60_000;

    public static async Task<CliRunResult> RunDotnetAsync(string dotnetPath, IReadOnlyList<string> args, string cwd, int timeoutMs = DefaultTimeoutMs, CancellationToken cancellation = default, Action<string>? onOutput = null)
    {
        var res = await ProcessRunner.RunAsync(dotnetPath, args, cwd, TimeSpan.FromMilliseconds(timeoutMs), cancellation: cancellation, onOutput: onOutput);
        if (res.Ok)
            return new CliRunResult(true, 0, dotnetPath, args, cwd, res.Stdout, res.Stderr);
        var stderr = res.TimedOut && res.Stderr.Length == 0 ? $"Command timed out after {timeoutMs}ms" : res.Stderr;
        return new CliRunResult(false, res.ExitCode > 0 ? res.ExitCode : 1, dotnetPath, args, cwd, res.Stdout, stderr);
    }

    private sealed record CliContext(string? DotnetPath, WorkspaceModelSnapshot Snapshot, string? TargetPath, string Cwd);

    private sealed record PackageRow(string Id, string? ResolvedVersion, string VersionSource, string ProjectName, string ProjectFile, string SourceFile)
    {
        public JsonObject ToJson() => new()
        {
            ["id"] = Id,
            ["resolvedVersion"] = ResolvedVersion,
            ["versionSource"] = VersionSource,
            ["projectName"] = ProjectName,
            ["projectFile"] = ProjectFile,
            ["sourceFile"] = SourceFile,
        };
    }

    private static JsonObject NotFound() => new() { ["ok"] = false, ["reason"] = "dotnet-not-found" };

    public static void Register(CSharpHost host, CSharpWorkspaceModel workspaceModel, Action<long, long>? onDiagnosticsUpdated = null)
    {
        var subs = host.Context.Subscriptions;

        CliContext ResolveContext(string? explicitTarget, string? workspaceRoot)
        {
            var tooling = ServerDetector.DetectCSharpTooling(host.GetSettings());
            IReadOnlyList<string> roots = !string.IsNullOrEmpty(workspaceRoot) ? [SolutionNodeCompat.Resolve(workspaceRoot)] : host.GetWorkspaceRoots();
            var snapshot = CommandJs.ScanWorkspace(host, workspaceModel, roots);
            var targetPath = !string.IsNullOrEmpty(explicitTarget)
                ? SolutionNodeCompat.Resolve(explicitTarget)
                : snapshot.ActiveSolution?.FilePath ?? snapshot.Projects.FirstOrDefault()?.FilePath;
            var cwd = !string.IsNullOrEmpty(targetPath) ? Path.GetDirectoryName(targetPath) ?? "" : roots.FirstOrDefault() ?? Environment.CurrentDirectory;
            return new CliContext(tooling.Dotnet.Path, snapshot, targetPath, cwd);
        }

        // 15. dotnet build
        subs.Add(host.Commands.Register("awacode.csharp.dotnetBuild", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var ctx = ResolveContext(CommandJs.Str(args, "target"), CommandJs.Str(args, "workspaceRoot"));
            if (ctx.DotnetPath is null)
            {
                await host.NotifyAsync(NotifyLevel.Error, "dotnet CLI not found.");
                return NotFound();
            }
            var cfg = CommandJs.Str(args, "configuration") ?? ctx.Snapshot.SelectedConfiguration;
            var tfm = CommandJs.Str(args, "framework") ?? ctx.Snapshot.SelectedTargetFramework;
            var cliArgs = new List<string> { "build" };
            if (!string.IsNullOrEmpty(ctx.TargetPath)) cliArgs.Add(ctx.TargetPath);
            cliArgs.AddRange(["-c", cfg, "--nologo"]);
            if (!string.IsNullOrEmpty(tfm)) cliArgs.AddRange(["-f", tfm]);

            host.Log($"Running: dotnet {string.Join(' ', cliArgs)}");
            var res = await RunDotnetAsync(ctx.DotnetPath, cliArgs, ctx.Cwd, cancellation: ct, onOutput: host.AppendOutput);
            var parsed = ParseMsBuildOutput(res.CombinedOutput);
            onDiagnosticsUpdated?.Invoke(parsed.ErrorCount, parsed.WarningCount);
            await host.NotifyAsync(res.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                $"dotnet build {(res.Ok ? "succeeded" : "failed")}: {parsed.ErrorCount} error(s), {parsed.WarningCount} warning(s).");
            var result = res.ToJson();
            parsed.WriteTo(result);
            return result;
        }));

        // 16. dotnet test
        subs.Add(host.Commands.Register("awacode.csharp.dotnetTest", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var ctx = ResolveContext(CommandJs.Str(args, "target"), CommandJs.Str(args, "workspaceRoot"));
            if (ctx.DotnetPath is null)
            {
                await host.NotifyAsync(NotifyLevel.Error, "dotnet CLI not found.");
                return NotFound();
            }
            var cfg = CommandJs.Str(args, "configuration") ?? ctx.Snapshot.SelectedConfiguration;
            var tfm = CommandJs.Str(args, "framework") ?? ctx.Snapshot.SelectedTargetFramework;
            var cliArgs = new List<string> { "test" };
            if (!string.IsNullOrEmpty(ctx.TargetPath)) cliArgs.Add(ctx.TargetPath);
            cliArgs.AddRange(["-c", cfg, "--nologo"]);
            if (!string.IsNullOrEmpty(tfm)) cliArgs.AddRange(["-f", tfm]);
            if (CommandJs.Str(args, "filter") is { Length: > 0 } filter) cliArgs.AddRange(["--filter", filter]);

            host.Log($"Running: dotnet {string.Join(' ', cliArgs)}");
            var res = await RunDotnetAsync(ctx.DotnetPath, cliArgs, ctx.Cwd, cancellation: ct, onOutput: host.AppendOutput);
            var summary = ParseDotnetTestOutput(res.CombinedOutput);
            var buildDiag = ParseMsBuildOutput(res.CombinedOutput);
            onDiagnosticsUpdated?.Invoke(buildDiag.ErrorCount + summary.Failed, buildDiag.WarningCount);
            await host.NotifyAsync(res.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                $"dotnet test {(res.Ok ? "passed" : "failed")}: {summary.Passed} passed, {summary.Failed} failed, {summary.Skipped} skipped.");
            var result = res.ToJson();
            result["summary"] = summary.ToJson();
            result["diagnostics"] = buildDiag.DiagnosticsJson();
            return result;
        }));

        // 17. dotnet restore
        subs.Add(host.Commands.Register("awacode.csharp.dotnetRestore", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var ctx = ResolveContext(CommandJs.Str(args, "target"), CommandJs.Str(args, "workspaceRoot"));
            if (ctx.DotnetPath is null) return NotFound();
            var cliArgs = new List<string> { "restore" };
            if (!string.IsNullOrEmpty(ctx.TargetPath)) cliArgs.Add(ctx.TargetPath);
            cliArgs.Add("--nologo");
            var res = await RunDotnetAsync(ctx.DotnetPath, cliArgs, ctx.Cwd, cancellation: ct, onOutput: host.AppendOutput);
            await host.NotifyAsync(res.Ok ? NotifyLevel.Info : NotifyLevel.Error, $"dotnet restore {(res.Ok ? "completed" : "failed")}.");
            return res.ToJson();
        }));

        // 18. dotnet clean
        subs.Add(host.Commands.Register("awacode.csharp.dotnetClean", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var ctx = ResolveContext(CommandJs.Str(args, "target"), CommandJs.Str(args, "workspaceRoot"));
            if (ctx.DotnetPath is null) return NotFound();
            var cliArgs = new List<string> { "clean" };
            if (!string.IsNullOrEmpty(ctx.TargetPath)) cliArgs.Add(ctx.TargetPath);
            cliArgs.AddRange(["-c", CommandJs.Str(args, "configuration") ?? ctx.Snapshot.SelectedConfiguration, "--nologo"]);
            var res = await RunDotnetAsync(ctx.DotnetPath, cliArgs, ctx.Cwd, cancellation: ct, onOutput: host.AppendOutput);
            await host.NotifyAsync(res.Ok ? NotifyLevel.Info : NotifyLevel.Error, $"dotnet clean {(res.Ok ? "completed" : "failed")}.");
            return res.ToJson();
        }));

        // 19. dotnet format
        subs.Add(host.Commands.Register("awacode.csharp.dotnetFormat", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var ctx = ResolveContext(CommandJs.Str(args, "target"), CommandJs.Str(args, "workspaceRoot"));
            if (ctx.DotnetPath is null) return NotFound();
            var cliArgs = new List<string> { "format" };
            if (!string.IsNullOrEmpty(ctx.TargetPath)) cliArgs.Add(ctx.TargetPath);
            if (CommandJs.Truthy(args, "verifyNoChanges")) cliArgs.Add("--verify-no-changes");
            var res = await RunDotnetAsync(ctx.DotnetPath, cliArgs, ctx.Cwd, cancellation: ct, onOutput: host.AppendOutput);
            await host.NotifyAsync(res.Ok ? NotifyLevel.Info : NotifyLevel.Error, $"dotnet format {(res.Ok ? "completed" : "failed")}.");
            return res.ToJson();
        }));

        // 20. Add NuGet Package...
        subs.Add(host.Commands.Register("awacode.csharp.addPackage", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var ctx = ResolveContext(null, CommandJs.Str(args, "workspaceRoot"));
            if (ctx.DotnetPath is null) return NotFound();
            if (ctx.Snapshot.Projects.Count == 0)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No .csproj / .fsproj projects found in workspace.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-projects" };
            }

            var projectPath = CommandJs.Str(args, "projectPath") is { Length: > 0 } pp ? SolutionNodeCompat.Resolve(pp) : null;
            if (projectPath is null)
            {
                var projects = ctx.Snapshot.Projects;
                var items = projects.Select(static p => new QuickPickItem(p.Name)
                {
                    Description = string.Join(", ", p.TargetFrameworks),
                    Detail = p.FilePath,
                }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Add NuGet Package — Select Target Project",
                    PlaceHolder = "Choose a project (.csproj)",
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index < 0) return CommandJs.Cancelled();
                projectPath = projects[index].FilePath;
            }

            var packageId = CommandJs.Str(args, "packageId");
            if (string.IsNullOrEmpty(packageId))
            {
                packageId = await host.Window.ShowInputBoxAsync(new InputBoxOptions
                {
                    Title = "Add NuGet Package (添加 NuGet 包)",
                    Prompt = "Enter NuGet package ID (e.g. Serilog, Humanizer, xunit.v3)",
                    PlaceHolder = "Package.Id",
                    ValidateInput = static val => Task.FromResult(ValidateNuGetPackageId(val)),
                }, ct);
                if (string.IsNullOrEmpty(packageId)) return CommandJs.Cancelled();
            }
            else if (ValidateNuGetPackageId(packageId) is { } err)
            {
                return new JsonObject { ["ok"] = false, ["error"] = err };
            }

            var trimmedId = SolutionNodeCompat.JsTrim(packageId);
            var cliArgs = new List<string> { "add", projectPath, "package", trimmedId };
            if (CommandJs.Str(args, "version") is { } version && SolutionNodeCompat.JsTrim(version).Length > 0)
                cliArgs.AddRange(["--version", SolutionNodeCompat.JsTrim(version)]);
            var res = await RunDotnetAsync(ctx.DotnetPath, cliArgs, Path.GetDirectoryName(projectPath) ?? "", cancellation: ct, onOutput: host.AppendOutput);
            await host.NotifyAsync(res.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                res.Ok ? $"Added NuGet package '{packageId}' to project." : $"Failed to add NuGet package '{packageId}'.");
            var result = res.ToJson();
            result["projectPath"] = projectPath;
            result["packageId"] = trimmedId;
            return result;
        }));

        // 21. Add Project Reference...
        subs.Add(host.Commands.Register("awacode.csharp.addProjectReference", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var ctx = ResolveContext(null, CommandJs.Str(args, "workspaceRoot"));
            if (ctx.DotnetPath is null) return NotFound();
            if (ctx.Snapshot.Projects.Count < 2)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "At least two projects are required to add a project reference.");
                return new JsonObject { ["ok"] = false, ["reason"] = "insufficient-projects" };
            }

            var rawSource = CommandJs.Str(args, "sourceProject") ?? CommandJs.Str(args, "projectPath");
            var sourceProject = !string.IsNullOrEmpty(rawSource) ? SolutionNodeCompat.Resolve(rawSource) : null;
            if (sourceProject is null)
            {
                var projects = ctx.Snapshot.Projects;
                var items = projects.Select(static p => new QuickPickItem(p.Name) { Detail = p.FilePath }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Add Project Reference (1/2) — Source Project",
                    PlaceHolder = "Select the project that will reference another project",
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index < 0) return CommandJs.Cancelled();
                sourceProject = projects[index].FilePath;
            }

            var targetProject = CommandJs.Str(args, "targetProject") is { Length: > 0 } tp ? SolutionNodeCompat.Resolve(tp) : null;
            if (targetProject is null)
            {
                var candidates = ctx.Snapshot.Projects.Where(p => SolutionNodeCompat.Resolve(p.FilePath) != sourceProject).ToList();
                var items = candidates.Select(static p => new QuickPickItem(p.Name) { Detail = p.FilePath }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Add Project Reference (2/2) — Referenced Project",
                    PlaceHolder = "Select the target library project to reference",
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index < 0) return CommandJs.Cancelled();
                targetProject = candidates[index].FilePath;
            }

            var res = await RunDotnetAsync(ctx.DotnetPath, ["add", sourceProject, "reference", targetProject], Path.GetDirectoryName(sourceProject) ?? "", cancellation: ct, onOutput: host.AppendOutput);
            await host.NotifyAsync(res.Ok ? NotifyLevel.Info : NotifyLevel.Error,
                res.Ok ? "Added project reference." : "Failed to add project reference.");
            var result = res.ToJson();
            result["sourceProject"] = sourceProject;
            result["targetProject"] = targetProject;
            return result;
        }));

        // 22. Inspect Solution NuGet Packages
        subs.Add(host.Commands.Register("awacode.csharp.inspectPackages", async (rawArgs, ct) =>
        {
            var args = CommandJs.ObjectArg(rawArgs);
            var ctx = ResolveContext(null, CommandJs.Str(args, "workspaceRoot"));

            var packages = new List<PackageRow>();
            foreach (var proj in ctx.Snapshot.Projects)
            {
                foreach (var pkg in proj.PackageReferences)
                {
                    packages.Add(new PackageRow(
                        pkg.Id,
                        pkg.ResolvedVersion,
                        pkg.VersionSource,
                        proj.Name,
                        proj.FilePath,
                        pkg.VersionSource is "cpm" or "global" && !string.IsNullOrEmpty(proj.DirectoryPackagesPropsPath)
                            ? proj.DirectoryPackagesPropsPath
                            : proj.FilePath));
                }
            }
            packages = packages
                .OrderBy(static p => p.Id, SolutionNodeCompat.LocaleComparer)
                .ThenBy(static p => p.ProjectName, SolutionNodeCompat.LocaleComparer)
                .ToList();

            string? openedFile = null;
            if (!CommandJs.Truthy(args, "nonInteractive") && packages.Count > 0)
            {
                var root = ctx.Snapshot.WorkspaceRoots.FirstOrDefault() ?? "";
                var items = packages.Select(p => new QuickPickItem($"{p.Id} {p.ResolvedVersion ?? "(unversioned)"}")
                {
                    Description = $"{p.ProjectName} [{p.VersionSource}]",
                    Detail = root.Length > 0 ? RelativePath(root, p.SourceFile) : p.SourceFile,
                }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = $"Solution NuGet Packages ({packages.Count})",
                    PlaceHolder = "Select a package to open its declaring project or Directory.Packages.props",
                    MatchOnDescription = true,
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index >= 0)
                {
                    await host.OpenAndShowFileAsync(packages[index].SourceFile);
                    openedFile = packages[index].SourceFile;
                }
            }

            return new JsonObject
            {
                ["ok"] = true,
                ["count"] = packages.Count,
                ["packages"] = CommandJs.Array(packages.Select(static p => (JsonNode?)p.ToJson())),
                ["openedFile"] = openedFile,
            };
        }));
    }

    /// <summary>Node <c>path.relative</c>: an empty string for the same path.</summary>
    internal static string RelativePath(string from, string to)
    {
        var rel = Path.GetRelativePath(SolutionNodeCompat.Resolve(from), SolutionNodeCompat.Resolve(to));
        return rel == "." ? "" : rel;
    }
}
