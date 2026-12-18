using AwA.Code.Extensibility;
using AwaUiStudio.Projects;

namespace AwaUiStudio.Features;

/// <summary>
/// <c>awaui.run</c>: picks the AwAUI app project (the active file's project, the only one, or the user's choice) and runs
/// <c>awaui dev --agent &lt;project&gt;</c> in a terminal. The CLI is the terminal's process (argument list, no shell).
/// </summary>
public sealed class RunFeature(
    StudioHost host,
    SessionsFeature sessions,
    Func<CancellationToken, Task<IReadOnlyDictionary<string, string?>?>>? buildLaunchEnv = null) : IDisposable
{
    private readonly Dictionary<string, List<Terminal>> terminals = new(StringComparer.Ordinal);

    public async Task RunAsync(string? projectArgument, CancellationToken cancellation)
    {
        var project = await PickProjectAsync(projectArgument, cancellation);
        if (project is null)
            return;

        bool runAnother = false;
        if (sessions.Live.FirstOrDefault(s => string.Equals(s.Window.Project, project.ProjectPath, StringComparison.Ordinal)) is { } running)
        {
            string another = Text.L("Run Another", "再运行一个");
            string snapshot = Text.L("Show Snapshot", "查看快照");
            var answer = await host.Window.ShowInformationMessageAsync(
                Text.L($"{project.Name} is already running (pid {running.Window.Pid}).", $"{project.Name} 已在运行（pid {running.Window.Pid}）。"),
                snapshot, another);
            if (answer == snapshot)
                await sessions.SnapshotAsync(running.Window.Id, cancellation);
            if (answer != another)
                return;
            runAnother = true;
        }

        var cli = host.FindCli();
        if (cli is null)
        {
            await OfferCliInstallAsync();
            return;
        }

        var args = new List<string> { "dev", "--agent" };
        if (host.Flag("awaui.run.allowInput", false))
            args.Add("--allow-input");
        args.Add(project.ProjectPath);

        if (!terminals.TryGetValue(project.ProjectPath, out var projectTerminals))
        {
            projectTerminals = [];
            terminals[project.ProjectPath] = projectTerminals;
        }
        if (!runAnother && projectTerminals.Count > 0)
        {
            foreach (var previous in projectTerminals)
                previous.Dispose();
            projectTerminals.Clear();
        }
        string terminalName = runAnother && projectTerminals.Count > 0
            ? $"AwAUI: {project.Name} ({projectTerminals.Count + 1})"
            : $"AwAUI: {project.Name}";
        IReadOnlyDictionary<string, string?>? env = null;
        if (buildLaunchEnv is not null)
        {
            try
            {
                env = await buildLaunchEnv(cancellation);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                host.Log($"Fast hot reload environment setup skipped: {ex.Message}");
            }
        }
        var terminal = host.Window.CreateTerminal(new TerminalOptions(terminalName)
        {
            Cwd = project.Directory,
            ShellPath = cli.FileName,
            ShellArgs = cli.With(args),
            Env = env,
        });
        projectTerminals.Add(terminal);
        terminal.Show();
        host.Log($"Run: {cli.Display} {string.Join(' ', args)}{(env is { Count: > 0 } ? " [fast-hot-reload]" : "")}");
    }

    /// <summary>Projects a run can target, the active file's project first.</summary>
    public async Task<AwaUiProject?> PickProjectAsync(string? projectArgument, CancellationToken cancellation)
    {
        if (projectArgument is not null && projectArgument.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && File.Exists(projectArgument))
            return ProjectLocator.Inspect(projectArgument) ?? new AwaUiProject(projectArgument, null, false);

        var roots = host.WorkspaceRoots;
        var projects = await Task.Run(() => ProjectLocator.Find(roots, cancellation), cancellation);
        if (host.Window.ActiveTextEditor?.Document is { Uri.IsFile: true } active &&
            ProjectLocator.OwningProject(active.FileName) is { } owning &&
            projects.FirstOrDefault(p => p.ProjectPath == owning) is { } current)
        {
            return current;
        }
        if (projects.Count == 1)
            return projects[0];
        if (projects.Count == 0)
        {
            string create = Text.L("New AwAUI Project", "新建 AwAUI 项目");
            var answer = await host.Window.ShowWarningMessageAsync(
                Text.L("No AwAUI project (a .csproj referencing AwAUI) was found in this workspace.",
                    "当前工作区没有 AwAUI 项目（引用 AwAUI 的 .csproj）。"),
                create);
            if (answer == create && NewProjectRequested is { } start)
                await start();
            return null;
        }

        var items = projects.Select(p => new QuickPickItem(p.Name)
        {
            Description = p.AwaUiVersion is null ? null : "AwAUI " + p.AwaUiVersion,
            Detail = p.ProjectPath,
        }).ToArray();
        var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
        {
            Title = Text.L("AwAUI: Run with Hot Reload", "AwAUI：热重载运行"),
            PlaceHolder = Text.L("Select the app project", "选择要运行的应用项目"),
            MatchOnDetail = true,
        }, cancellation);
        return picked is null ? null : projects.FirstOrDefault(p => p.ProjectPath == picked.Detail);
    }

    public Func<Task>? NewProjectRequested { get; set; }

    private async Task OfferCliInstallAsync()
    {
        string install = Text.L("Install awaui CLI", "安装 awaui 命令行");
        var answer = await host.Window.ShowErrorMessageAsync(
            Text.L("The awaui CLI was not found (awaui.cliPath, ~/.dotnet/tools, PATH or a local tool manifest).",
                "未找到 awaui 命令行（awaui.cliPath、~/.dotnet/tools、PATH 或本地工具清单）。"),
            install);
        if (answer != install)
            return;
        if (host.FindDotnet() is not { } dotnet)
        {
            await host.Window.ShowErrorMessageAsync(Text.L("dotnet was not found; install the .NET SDK first.", "未找到 dotnet，请先安装 .NET SDK。"));
            return;
        }
        // The user asked for it: install the global tool from the configured NuGet sources, visibly in a terminal.
        var terminal = host.Window.CreateTerminal(new TerminalOptions(Text.L("AwAUI: install CLI", "AwAUI：安装命令行"))
        {
            ShellPath = dotnet,
            ShellArgs = ["tool", "install", "--global", "AwAUI.Cli"],
        });
        terminal.Show();
    }

    public void Dispose()
    {
        // Terminals stay open: closing the window's dev loop is the user's decision.
        terminals.Clear();
    }
}
