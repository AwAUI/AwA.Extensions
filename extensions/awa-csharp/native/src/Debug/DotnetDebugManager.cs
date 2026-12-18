using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

public sealed record LaunchConfigurationOptions
{
    /// <summary><c>Debug</c> | <c>Release</c>.</summary>
    public string? Configuration { get; init; }
    public string? TargetFramework { get; init; }
    public string? ProfileName { get; init; }
}

public sealed record HotReloadCommand(string Command, IReadOnlyList<string> Args, string Cwd, string? LaunchProfile);

/// <summary>
/// Port of debug/dotnetDebugManager.ts: zero-config F5 .NET debugging (awa-coreclr / netcoredbg), startup project,
/// launch profiles, Hot Reload (<c>dotnet watch run --non-interactive</c>) and the open-source tooling manager.
/// Debug configurations are <see cref="JsonObject"/>s that mirror the TS <c>ResolvedDotnetDebugConfig</c> key order.
/// </summary>
public sealed class DotnetDebugManager : DebugConfigurationProvider, IDisposable
{
    public const string DebugType = "awa-coreclr";

    private readonly CSharpHost host;
    private readonly CSharpWorkspaceModel workspaceModel;
    private readonly Lock hotReloadGate = new();
    private Process? activeHotReloadProc;

    public DotnetDebugManager(CSharpHost host, CSharpWorkspaceModel workspaceModel)
    {
        this.host = host;
        this.workspaceModel = workspaceModel;
    }

    public ParsedProject? ResolveStartupProject(string? explicitProjectPath = null)
    {
        var settings = host.GetSettings();
        var snap = workspaceModel.GetSnapshot() ?? CommandJs.ScanWorkspace(host, workspaceModel);

        var preferred = FirstNonEmpty(explicitProjectPath, host.WorkspaceStore.GetString(SolutionExplorerProvider.StateStartupProject), settings.StartupProject);
        if (preferred is not null)
        {
            var resolved = SolutionNodeCompat.Resolve(preferred);
            var exact = snap.Projects.FirstOrDefault(p => SolutionNodeCompat.Resolve(p.FilePath) == resolved);
            if (exact is not null) return exact;
        }

        return snap.Projects.FirstOrDefault(static p => p.IsExecutable && !p.IsTestProject) ?? snap.Projects.FirstOrDefault();
    }

    public LaunchProfileInfo? ResolveActiveLaunchProfile(ParsedProject project, string? explicitProfileName = null)
    {
        var ls = LaunchSettingsParser.LoadProjectLaunchSettings(project.FilePath);
        if (!ls.Exists || ls.Profiles.Count == 0) return null;
        var wanted = explicitProfileName
            ?? LaunchSettingsParser.GetSavedLaunchProfile(host.WorkspaceStore, project.FilePath)
            ?? ls.DefaultProfileName;
        return ls.Profiles.FirstOrDefault(p => p.Name == wanted) ?? ls.Profiles[0];
    }

    public JsonObject BuildLaunchConfigurationForProject(ParsedProject project, LaunchConfigurationOptions? options = null)
    {
        var settings = host.GetSettings();
        var tooling = ServerDetector.DetectCSharpTooling(settings);
        var cfg = options?.Configuration ?? settings.BuildConfiguration;
        var tfm = FirstNonEmpty(options?.TargetFramework, settings.TargetFramework, project.TargetFrameworks.FirstOrDefault()) ?? "net11.0";
        var projDir = Path.GetDirectoryName(SolutionNodeCompat.Resolve(project.FilePath)) ?? "";
        var program = Path.Join(projDir, "bin", cfg, tfm, $"{project.AssemblyName}.dll");

        var profile = ResolveActiveLaunchProfile(project, options?.ProfileName);
        var env = new JsonObject();
        if (profile is not null)
        {
            foreach (var (k, v) in profile.EnvironmentVariables)
                env[k] = v;
            if (!string.IsNullOrEmpty(profile.ApplicationUrl) && !env.ContainsKey("ASPNETCORE_URLS"))
                env["ASPNETCORE_URLS"] = profile.ApplicationUrl;
        }

        var args = profile is not null ? LaunchSettingsParser.SplitCommandLineArgs(profile.CommandLineArgs) : [];
        var cwd = !string.IsNullOrEmpty(profile?.WorkingDirectory) ? SolutionNodeCompat.Resolve(projDir, profile.WorkingDirectory) : projDir;

        var resolved = new JsonObject
        {
            ["name"] = profile is not null ? $"Launch {project.Name} ({profile.Name})" : $"Launch {project.Name} (netcoredbg)",
            ["type"] = DebugType,
            ["request"] = "launch",
            ["preLaunchTask"] = "dotnet: build",
            ["program"] = program,
            ["args"] = CommandJs.StringArray(args),
            ["cwd"] = cwd,
            ["env"] = env,
            ["stopAtEntry"] = false,
            ["console"] = "internalConsole",
            ["projectPath"] = project.FilePath,
        };
        if (profile is not null) resolved["launchProfile"] = profile.Name;
        if (!string.IsNullOrEmpty(tooling.Netcoredbg.Path)) resolved["netcoredbgPath"] = tooling.Netcoredbg.Path;
        return resolved;
    }

    public JsonObject BuildTestDebugConfiguration(string projectPath, string filterFqn)
    {
        var tooling = ServerDetector.DetectCSharpTooling(host.GetSettings());
        var resolvedProj = !string.IsNullOrEmpty(projectPath) ? SolutionNodeCompat.Resolve(projectPath) : "";
        var args = new List<string> { "test" };
        if (resolvedProj.Length > 0) args.Add(resolvedProj);
        args.Add("--filter");
        args.Add($"FullyQualifiedName~{filterFqn}");
        var lastDot = filterFqn.LastIndexOf('.');
        var cfg = new JsonObject
        {
            ["name"] = $"Debug Test: {(lastDot >= 0 ? filterFqn[(lastDot + 1)..] : filterFqn)}",
            ["type"] = DebugType,
            ["request"] = "launch",
            ["program"] = tooling.Dotnet.Path ?? "dotnet",
            ["args"] = CommandJs.StringArray(args),
            ["cwd"] = resolvedProj.Length > 0
                ? Path.GetDirectoryName(resolvedProj)
                : host.GetWorkspaceRoots().FirstOrDefault() ?? Environment.CurrentDirectory,
            ["env"] = new JsonObject { ["VSTEST_HOST_DEBUG"] = "1" },
            ["stopAtEntry"] = false,
        };
        if (resolvedProj.Length > 0) cfg["projectPath"] = resolvedProj;
        if (!string.IsNullOrEmpty(tooling.Netcoredbg.Path)) cfg["netcoredbgPath"] = tooling.Netcoredbg.Path;
        return cfg;
    }

    public IReadOnlyList<JsonObject> ProvideDebugConfigurations()
    {
        var configs = new List<JsonObject>();
        if (ResolveStartupProject() is { } startup)
            configs.Add(BuildLaunchConfigurationForProject(startup));
        configs.Add(new JsonObject
        {
            ["name"] = ".NET Attach (netcoredbg)",
            ["type"] = DebugType,
            ["request"] = "attach",
            ["processId"] = "${command:pickProcess}",
        });
        return configs;
    }

    public override Task<IReadOnlyList<JsonObject>> ProvideDebugConfigurationsAsync(WorkspaceFolder? folder, CancellationToken cancellation) =>
        Task.FromResult(ProvideDebugConfigurations());

    public override async Task<JsonObject?> ResolveDebugConfigurationAsync(WorkspaceFolder? folder, JsonObject configuration, CancellationToken cancellation)
    {
        if (StringValue(configuration["request"]) == "attach")
        {
            var tooling = ServerDetector.DetectCSharpTooling(host.GetSettings());
            var attach = (JsonObject)configuration.DeepClone();
            attach["type"] = DebugType;
            if (!string.IsNullOrEmpty(tooling.Netcoredbg.Path) && !Truthy(configuration["netcoredbgPath"]))
                attach["netcoredbgPath"] = tooling.Netcoredbg.Path;
            return attach;
        }

        var project = ResolveStartupProject(StringValue(configuration["projectPath"]));
        if (project is null)
        {
            var snap = workspaceModel.GetSnapshot() ?? workspaceModel.Scan(host.GetWorkspaceRoots());
            var executables = snap.Projects.Where(static p => p.IsExecutable && !p.IsTestProject).ToList();
            if (executables.Count > 1)
            {
                var items = executables.Select(static p => new QuickPickItem(p.Name) { Detail = p.FilePath }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Select Startup Project for Debugging",
                    PlaceHolder = "Choose executable .csproj",
                }, cancellation);
                var index = CommandJs.IndexOfReference(items, picked);
                project = index >= 0 ? executables[index] : null;
            }
        }

        if (project is null)
            return configuration;

        var generated = BuildLaunchConfigurationForProject(project, new LaunchConfigurationOptions
        {
            ProfileName = StringValue(configuration["launchProfile"]),
        });

        var mergedEnv = (JsonObject)generated["env"]!.DeepClone();
        if (configuration["env"] is JsonObject userEnv)
        {
            foreach (var (k, v) in userEnv)
                mergedEnv[k] = v?.DeepClone();
        }

        // {...generated, ...debugConfiguration, overrides}
        var result = (JsonObject)generated.DeepClone();
        foreach (var (k, v) in configuration)
            result[k] = v?.DeepClone();

        result["type"] = DebugType;
        result["request"] = "launch";
        result["program"] = NonBlank(configuration["program"]) ?? generated["program"]?.DeepClone();
        result["args"] = configuration["args"] is JsonArray { Count: > 0 } userArgs ? userArgs.DeepClone() : generated["args"]?.DeepClone();
        result["cwd"] = NonBlank(configuration["cwd"]) ?? generated["cwd"]?.DeepClone();
        result["preLaunchTask"] = StringValue(configuration["preLaunchTask"]) is { } task ? task : generated["preLaunchTask"]?.DeepClone();
        result["env"] = mergedEnv;
        var netcoredbg = StringValue(configuration["netcoredbgPath"]) is { } dbg ? (JsonNode)dbg : generated["netcoredbgPath"]?.DeepClone();
        if (netcoredbg is null) result.Remove("netcoredbgPath");
        else result["netcoredbgPath"] = netcoredbg;
        return result;
    }

    public HotReloadCommand BuildHotReloadCommand(ParsedProject project, string? profileName = null)
    {
        var settings = host.GetSettings();
        var tooling = ServerDetector.DetectCSharpTooling(settings);
        var activeProfile = ResolveActiveLaunchProfile(project, profileName);
        var args = new List<string> { "watch", "run", "--non-interactive", "--project", project.FilePath };
        if (activeProfile is not null && activeProfile.CommandName == "Project")
        {
            args.Add("--launch-profile");
            args.Add(activeProfile.Name);
        }
        if (settings.BuildConfiguration != "Debug")
        {
            args.Add("-c");
            args.Add(settings.BuildConfiguration);
        }
        return new HotReloadCommand(
            tooling.Dotnet.Path ?? "dotnet",
            args,
            Path.GetDirectoryName(SolutionNodeCompat.Resolve(project.FilePath)) ?? "",
            activeProfile?.Name);
    }

    public (bool Started, int? Pid) StartHotReloadProcess(HotReloadCommand cmd)
    {
        StopHotReload();
        Process? child = null;
        child = ProcessRunner.Start(
            cmd.Command,
            cmd.Args,
            cmd.Cwd,
            line => host.Log($"[HotReload] {line.TrimEnd()}"),
            line => host.Log($"[HotReload:err] {line.TrimEnd()}"),
            _ =>
            {
                lock (hotReloadGate)
                {
                    if (ReferenceEquals(activeHotReloadProc, child)) activeHotReloadProc = null;
                }
            });
        lock (hotReloadGate)
            activeHotReloadProc = child;
        int? pid = null;
        if (child is not null)
        {
            try { pid = child.Id; } catch (InvalidOperationException) { pid = null; }
        }
        return (true, pid);
    }

    public void StopHotReload()
    {
        Process? proc;
        lock (hotReloadGate)
        {
            proc = activeHotReloadProc;
            activeHotReloadProc = null;
        }
        if (proc is not null)
        {
            ProcessRunner.Kill(proc);
            proc.Dispose();
        }
    }

    public void Dispose() => StopHotReload();

    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(static v => !string.IsNullOrEmpty(v));

    private static string? StringValue(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private static string? NonBlank(JsonNode? node) =>
        StringValue(node) is { } s && !string.IsNullOrWhiteSpace(s) ? s : null;

    private static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            JsonValueKind.False or JsonValueKind.Null => false,
            JsonValueKind.Number => v.ToJsonString() is not ("0" or "-0"),
            _ => true,
        },
        _ => true,
    };

    // ------------------------------------------------------------------ registration and commands

    private sealed record ToolGuide(string Id, string Name, bool Available, string? Path, string SettingKey, string InstallHint)
    {
        public JsonObject ToJson() => new()
        {
            ["id"] = Id,
            ["name"] = Name,
            ["available"] = Available,
            ["path"] = Path,
            ["settingKey"] = SettingKey,
            ["installHint"] = InstallHint,
        };
    }

    public static (DotnetDebugManager Manager, bool Registered) RegisterDebugAndToolingCommands(
        CSharpHost host, CSharpWorkspaceModel workspaceModel, Action? onMutated = null)
    {
        var manager = new DotnetDebugManager(host, workspaceModel);
        var reg = host.RegisterDebugConfigurationProvider(DebugType, manager);
        var subs = host.Context.Subscriptions;
        subs.Add(manager);

        // 1. Set Startup Project
        subs.Add(host.Commands.Register("awacode.csharp.setStartupProject", async (args, ct) =>
        {
            var first = CommandJs.FirstArg(args);
            var argObj = CommandJs.ObjectArg(args);
            var workspaceRoot = CommandJs.Str(argObj, "workspaceRoot");
            var snap = workspaceModel.Scan(
                !string.IsNullOrEmpty(workspaceRoot) ? [SolutionNodeCompat.Resolve(workspaceRoot)] : host.GetWorkspaceRoots(),
                new WorkspaceScanOptions { WorkspaceState = host.WorkspaceStore });

            string? chosenPath = first is { ValueKind: JsonValueKind.String } s
                ? SolutionNodeCompat.Resolve(s.GetString()!)
                : (CommandJs.Str(argObj, "projectPath") is { Length: > 0 } pp ? SolutionNodeCompat.Resolve(pp) : null);

            if (chosenPath is null)
            {
                var candidates = snap.Projects.Where(static p => p.IsExecutable && !p.IsTestProject).ToList();
                var list = candidates.Count > 0 ? candidates : snap.Projects.ToList();
                if (list.Count == 0)
                {
                    await host.NotifyAsync(NotifyLevel.Warning, "No .NET projects found in workspace.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-projects" };
                }
                var items = list.Select(static p => new QuickPickItem(p.Name)
                {
                    Description = $"{p.OutputType} • {string.Join(", ", p.TargetFrameworks)}",
                    Detail = p.FilePath,
                }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Set Startup Project (设为启动项目)",
                    PlaceHolder = "Select startup .csproj",
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index < 0) return CommandJs.Cancelled();
                chosenPath = list[index].FilePath;
            }

            await host.WorkspaceStore.UpdateAsync(SolutionExplorerProvider.StateStartupProject, chosenPath);
            await host.UpdateSettingAsync("startupProject", chosenPath, SettingScope.Workspace);
            onMutated?.Invoke();
            await host.NotifyAsync(NotifyLevel.Info, $"Startup project set to {chosenPath}.");
            return new JsonObject { ["ok"] = true, ["startupProject"] = chosenPath };
        }));

        // 2. Select Launch Profile (from Properties/launchSettings.json)
        subs.Add(host.Commands.Register("awacode.csharp.selectLaunchProfile", async (args, ct) =>
        {
            var arg = CommandJs.ObjectArg(args);
            if (CommandJs.Str(arg, "workspaceRoot") is { Length: > 0 } root)
                workspaceModel.Scan([SolutionNodeCompat.Resolve(root)], new WorkspaceScanOptions { WorkspaceState = host.WorkspaceStore });

            var project = manager.ResolveStartupProject(CommandJs.Str(arg, "projectPath"));
            if (project is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No startup project found.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-project" };
            }

            var ls = LaunchSettingsParser.LoadProjectLaunchSettings(project.FilePath);
            if (!ls.Exists || ls.Profiles.Count == 0)
            {
                await host.NotifyAsync(NotifyLevel.Info, $"No Properties/launchSettings.json profiles found for {project.Name}.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-launch-profiles", ["projectPath"] = project.FilePath };
            }

            var chosenName = CommandJs.Str(arg, "profileName");
            if (string.IsNullOrEmpty(chosenName))
            {
                var items = ls.Profiles.Select(p => new QuickPickItem(p.Name)
                {
                    Description = $"{p.CommandName}{(string.IsNullOrEmpty(p.ApplicationUrl) ? "" : $" • {p.ApplicationUrl}")}",
                    Detail = !string.IsNullOrEmpty(p.CommandLineArgs) ? $"Args: {p.CommandLineArgs}" : ls.FilePath,
                }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = $"Select Launch Profile — {project.Name}",
                    PlaceHolder = "Choose profile from launchSettings.json",
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index < 0) return CommandJs.Cancelled();
                chosenName = ls.Profiles[index].Name;
            }

            var matched = ls.Profiles.FirstOrDefault(p => p.Name == chosenName);
            if (matched is null)
                return new JsonObject { ["ok"] = false, ["reason"] = "profile-not-found", ["profileName"] = chosenName };

            await LaunchSettingsParser.SaveLaunchProfileAsync(host.WorkspaceStore, project.FilePath, matched.Name);
            onMutated?.Invoke();
            await host.NotifyAsync(NotifyLevel.Info, $"Launch profile for {project.Name} set to '{matched.Name}'.");
            return new JsonObject { ["ok"] = true, ["projectPath"] = project.FilePath, ["profile"] = ModelJson.ToJson(matched) };
        }));

        // 3. .NET Hot Reload (`dotnet watch run --non-interactive`)
        subs.Add(host.Commands.Register("awacode.csharp.hotReload", async (args, _) =>
        {
            var arg = CommandJs.ObjectArg(args);
            if (CommandJs.Truthy(arg, "stop"))
            {
                manager.StopHotReload();
                return new JsonObject { ["ok"] = true, ["stopped"] = true };
            }

            if (CommandJs.Str(arg, "workspaceRoot") is { Length: > 0 } root)
                workspaceModel.Scan([SolutionNodeCompat.Resolve(root)], new WorkspaceScanOptions { WorkspaceState = host.WorkspaceStore });

            var project = manager.ResolveStartupProject(CommandJs.Str(arg, "projectPath"));
            if (project is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No executable .NET project found for Hot Reload.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-project" };
            }

            var cmd = manager.BuildHotReloadCommand(project, CommandJs.Str(arg, "profileName"));
            var result = new JsonObject { ["ok"] = true, ["projectPath"] = project.FilePath };
            if (CommandJs.Bool(arg, "launch") == true)
            {
                var (started, pid) = manager.StartHotReloadProcess(cmd);
                await host.NotifyAsync(NotifyLevel.Info, $"Started .NET Hot Reload for {project.Name} (PID {(pid?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown")}).");
                WriteHotReload(result, cmd);
                result["started"] = started;
                if (pid is not null) result["pid"] = pid;
                return result;
            }

            host.Log($"Hot Reload command ready: {cmd.Command} {string.Join(' ', cmd.Args)}");
            result["launched"] = false;
            WriteHotReload(result, cmd);
            return result;
        }));

        // 4. Manage Open-Source C# Tooling (never modifies global state without explicit user confirmation)
        subs.Add(host.Commands.Register("awacode.csharp.manageTools", async (args, ct) =>
        {
            var arg = CommandJs.ObjectArg(args);
            var tooling = ServerDetector.DetectCSharpTooling(host.GetSettings());
            ToolGuide[] guide =
            [
                new("dotnet", ".NET SDK (dotnet CLI)", tooling.Dotnet.Available, tooling.Dotnet.Path, "dotnetPath",
                    "https://dot.net/download (MIT / open-source .NET SDK)"),
                new("roslyn", "Microsoft Roslyn Language Server (MIT)", tooling.Roslyn.Available, tooling.Roslyn.Path, "server.path",
                    "Configure absolute path to Microsoft.CodeAnalysis.LanguageServer (--stdio)"),
                new("csharp-ls", "csharp-ls (MIT Open-Source LSP)", tooling.CsharpLs.Available, tooling.CsharpLs.Path, "server.path",
                    "dotnet tool install -g csharp-ls"),
                new("netcoredbg", "Samsung netcoredbg (MIT Open-Source Debugger)", tooling.Netcoredbg.Available, tooling.Netcoredbg.Path, "netcoredbgPath",
                    "https://github.com/Samsung/netcoredbg/releases (or brew/package manager)"),
            ];

            string? configuredTool = null;
            if (!CommandJs.Truthy(arg, "nonInteractive"))
            {
                var items = guide.Select(static t => new QuickPickItem($"{(t.Available ? "✓" : "○")} {t.Name}")
                {
                    Description = t.Available ? "Detected" : "Not installed",
                    Detail = t.Path ?? $"Install: {t.InstallHint}",
                }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "Manage Open-Source C# & .NET Tooling (管理 C# 工具链)",
                    PlaceHolder = "Select a tool to configure its local executable path",
                    MatchOnDetail = true,
                }, ct);
                var index = CommandJs.IndexOfReference(items, picked);
                if (index >= 0)
                {
                    var tool = guide[index];
                    var inputPath = await host.Window.ShowInputBoxAsync(new InputBoxOptions
                    {
                        Title = $"Configure {tool.Name}",
                        Prompt = $"Enter absolute path (or leave cancelled). Open-source install: {tool.InstallHint}",
                        Value = tool.Path ?? "",
                    }, ct);
                    if (!string.IsNullOrWhiteSpace(inputPath))
                    {
                        await host.UpdateSettingAsync(tool.SettingKey, inputPath.Trim(), SettingScope.Global);
                        configuredTool = tool.Id;
                    }
                }
            }

            return new JsonObject
            {
                ["ok"] = true,
                ["tools"] = CommandJs.Array(guide.Select(static t => (JsonNode?)t.ToJson())),
                ["configuredTool"] = configuredTool,
            };
        }));

        return (manager, reg is not null);
    }

    private static void WriteHotReload(JsonObject target, HotReloadCommand cmd)
    {
        target["command"] = cmd.Command;
        target["args"] = CommandJs.StringArray(cmd.Args);
        target["cwd"] = cmd.Cwd;
        target["launchProfile"] = cmd.LaunchProfile;
    }
}
