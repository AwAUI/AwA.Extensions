using AwA.Code.Extensibility;
using System.Text;
using AwaUiStudio.Agent;
using AwaUiStudio.Projects;
using AwaUiStudio.Tools;

namespace AwaUiStudio.Features;

public enum CheckLevel
{
    Ok,
    Warning,
    Error,
    Info,
}

public sealed record DoctorCheck(CheckLevel Level, string Title, string Detail, string? Fix = null);

/// <summary><c>awaui.doctor</c>: checks the toolchain, language server, projects and live sessions, then opens a report.</summary>
public sealed class DoctorFeature(StudioHost host, LanguageServerFeature languageServer)
{
    public async Task RunAsync(CancellationToken cancellation)
    {
        var checks = await host.Window.WithProgressAsync(
            new ProgressOptions(Text.L("AwAUI Doctor", "AwAUI 环境诊断")),
            (_, token) => CollectAsync(token),
            cancellation);
        var report = FormatReport(checks);
        host.Log($"Doctor: {checks.Count(static c => c.Level == CheckLevel.Error)} error(s), {checks.Count(static c => c.Level == CheckLevel.Warning)} warning(s).");
        await host.OpenGeneratedAsync("awaui-doctor.md", report, cancellation);
    }

    public async Task<IReadOnlyList<DoctorCheck>> CollectAsync(CancellationToken cancellation)
    {
        var checks = new List<DoctorCheck>();

        checks.Add(host.Workspace.IsTrusted
            ? new DoctorCheck(CheckLevel.Ok, Text.L("Workspace trust", "工作区信任"), Text.L("Trusted.", "已信任。"))
            : new DoctorCheck(CheckLevel.Warning, Text.L("Workspace trust", "工作区信任"),
                Text.L("Untrusted: AwA.Code does not start language servers here.", "未信任：AwA.Code 不会在此启动语言服务器。"),
                Text.L("Trust the workspace.", "信任该工作区。")));

        var dotnet = host.FindDotnet();
        string? sdkVersion = null;
        if (dotnet is null)
        {
            checks.Add(new DoctorCheck(CheckLevel.Error, ".NET SDK", Text.L("dotnet was not found.", "未找到 dotnet。"),
                Text.L("Install the .NET 10 or 11 SDK, or set awaui.dotnetPath.", "安装 .NET 10 或 11 SDK，或设置 awaui.dotnetPath。")));
        }
        else
        {
            var version = await TryRunAsync(dotnet, ["--version"], cancellation);
            sdkVersion = version?.Succeeded == true ? version.FirstLine : null;
            int major = sdkVersion is not null && int.TryParse(sdkVersion.Split('.')[0], out int m) ? m : 0;
            checks.Add(major >= 10
                ? new DoctorCheck(CheckLevel.Ok, ".NET SDK", $"{sdkVersion} · {dotnet}")
                : new DoctorCheck(CheckLevel.Warning, ".NET SDK", $"{sdkVersion ?? "?"} · {dotnet}",
                    Text.L("AwAUI targets net10.0/net11.0; install a .NET 10+ SDK.", "AwAUI 面向 net10.0/net11.0，请安装 .NET 10 及以上 SDK。")));
        }

        var cli = host.FindCli();
        string? cliVersion = null;
        if (cli is null)
        {
            checks.Add(new DoctorCheck(CheckLevel.Warning, "awaui CLI", Text.L("Not found.", "未找到。"),
                "dotnet tool install --global AwAUI.Cli"));
        }
        else
        {
            var version = await TryRunAsync(cli.FileName, cli.With("--version"), cancellation);
            cliVersion = version?.Succeeded == true ? version.FirstLine : null;
            checks.Add(new DoctorCheck(cliVersion is null ? CheckLevel.Warning : CheckLevel.Ok, "awaui CLI",
                $"{cliVersion ?? Text.L("version unknown", "版本未知")} · {cli.Display} ({cli.Source})"));
        }

        var launch = languageServer.Current ?? languageServer.Resolve();
        if (launch is null)
        {
            checks.Add(new DoctorCheck(CheckLevel.Error, Text.L("Language server", "语言服务器"),
                languageServer.LastError ?? Text.L("awaui-lsp was not found.", "未找到 awaui-lsp。"),
                Text.L("Set awaui.lsp.path to awaui-lsp.dll, or awaui.repoPath to an AwAUI checkout with a build of src/tools/AwAUI.LanguageServer.",
                    "把 awaui.lsp.path 设为 awaui-lsp.dll，或把 awaui.repoPath 设为已构建 src/tools/AwAUI.LanguageServer 的 AwAUI 源码目录。")));
        }
        else
        {
            checks.Add(new DoctorCheck(
                languageServer.Registered ? CheckLevel.Ok : CheckLevel.Warning,
                Text.L("Language server", "语言服务器"),
                $"{launch.ServerPath} ({launch.Source})" + (languageServer.Registered ? "" : " · " + (languageServer.LastError ?? Text.L("not registered", "未注册"))),
                languageServer.Registered ? null : Text.L("Run 'AwAUI: Restart Language Server'.", "运行“AwAUI：重启语言服务器”。")));
        }

        var roots = host.WorkspaceRoots;
        var projects = await Task.Run(() => ProjectLocator.Find(roots, cancellation), cancellation);
        if (projects.Count == 0)
        {
            checks.Add(new DoctorCheck(CheckLevel.Info, Text.L("Projects", "项目"),
                Text.L("No project references AwAUI in this workspace.", "工作区中没有引用 AwAUI 的项目。")));
        }
        foreach (var project in projects.Take(20))
        {
            string version = project.AwaUiVersion ?? Text.L("project reference / central version", "项目引用 / 集中版本管理");
            var level = CheckLevel.Ok;
            string? fix = null;
            if (cliVersion is not null && project.AwaUiVersion is not null && MajorMinor(cliVersion) is { } cliMm &&
                MajorMinor(project.AwaUiVersion) is { } pkgMm && cliMm != pkgMm)
            {
                level = CheckLevel.Warning;
                fix = Text.L($"The CLI ({cliVersion}) and the package ({project.AwaUiVersion}) differ; run awaui update or align the package.",
                    $"命令行（{cliVersion}）与包（{project.AwaUiVersion}）版本不一致；运行 awaui update 或对齐包版本。");
            }
            checks.Add(new DoctorCheck(level, project.Name, $"AwAUI {version} · {project.ProjectPath}", fix));
        }

        var all = host.Discovery.Scan(roots);
        int stale = all.Count(static s => !s.Alive);
        var live = all.Where(static s => s.Alive && s.InWorkspace).ToArray();
        checks.Add(new DoctorCheck(stale > 0 ? CheckLevel.Warning : CheckLevel.Info, Text.L("Sessions", "会话"),
            Text.L($"{live.Length} running in this workspace, {stale} stale · {host.Discovery.Directory}",
                $"本工作区运行中 {live.Length} 个，失效 {stale} 个 · {host.Discovery.Directory}"),
            stale > 0 ? Text.L("Run 'AwAUI: Clean Stale Sessions'.", "运行“AwAUI：清理失效会话”。") : null));
        foreach (var session in live)
        {
            try
            {
                var reply = await host.Agent.StatusAsync(session.Window, TimeSpan.FromSeconds(5), cancellation);
                checks.Add(new DoctorCheck(CheckLevel.Ok, session.Window.ProjectName,
                    Text.L($"pid {session.Window.Pid} responds: revision {reply.Revision}, frame {reply.Frame}.",
                        $"pid {session.Window.Pid} 正常响应：修订 {reply.Revision}，第 {reply.Frame} 帧。")));
            }
            catch (Exception ex) when (SessionsFeature.IsAgentFailure(ex))
            {
                checks.Add(new DoctorCheck(CheckLevel.Error, session.Window.ProjectName, $"pid {session.Window.Pid}: {ex.Message}",
                    Text.L("Check the session log; restart awaui dev --agent if the window hangs.", "查看会话日志；窗口卡住时重新运行 awaui dev --agent。")));
            }
        }
        return checks;
    }

    private static string? MajorMinor(string version)
    {
        var core = version.Split('+', '-')[0].Trim();
        var parts = core.Split('.');
        return parts.Length >= 2 ? parts[0] + "." + parts[1] : null;
    }

    private async Task<ProcessResult?> TryRunAsync(string fileName, IReadOnlyList<string> args, CancellationToken cancellation)
    {
        try
        {
            return await ProcessRunner.RunAsync(fileName, args, host.WorkspaceRoots.FirstOrDefault(), TimeSpan.FromSeconds(20), cancellation);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            host.Log($"{fileName} {string.Join(' ', args)}: {ex.Message}");
            return null;
        }
    }

    public static string FormatReport(IReadOnlyList<DoctorCheck> checks)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(Text.L("AwAUI Doctor", "AwAUI 环境诊断")).Append("\n\n");
        int errors = checks.Count(static c => c.Level == CheckLevel.Error);
        int warnings = checks.Count(static c => c.Level == CheckLevel.Warning);
        sb.Append(errors == 0 && warnings == 0
            ? Text.L("Everything looks good.", "一切正常。")
            : Text.L($"{errors} error(s), {warnings} warning(s).", $"{errors} 个错误，{warnings} 个警告。"));
        sb.Append("\n\n");
        foreach (var check in checks)
        {
            string mark = check.Level switch
            {
                CheckLevel.Ok => "✅",
                CheckLevel.Warning => "⚠️",
                CheckLevel.Error => "❌",
                _ => "ℹ️",
            };
            sb.Append("- ").Append(mark).Append(" **").Append(check.Title).Append("**: ").Append(check.Detail).Append('\n');
            if (check.Fix is not null)
                sb.Append("  - ").Append(Text.L("Fix", "修复")).Append(": ").Append(check.Fix).Append('\n');
        }
        return sb.ToString();
    }
}
