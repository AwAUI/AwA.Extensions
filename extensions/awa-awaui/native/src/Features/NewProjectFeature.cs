using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaUiStudio.Projects;
using AwaUiStudio.Tools;

namespace AwaUiStudio.Features;

/// <summary><c>awaui.newProject</c>: a step-by-step wizard over <c>awaui new</c>.</summary>
public sealed class NewProjectFeature(StudioHost host)
{
    private const string Title = "AwAUI";

    public async Task RunAsync(CancellationToken cancellation)
    {
        var cli = host.FindCli();
        if (cli is null)
        {
            await host.Window.ShowErrorMessageAsync(Text.L(
                "The awaui CLI was not found. Install it with: dotnet tool install --global AwAUI.Cli",
                "未找到 awaui 命令行。请先安装：dotnet tool install --global AwAUI.Cli"));
            return;
        }

        var options = await AskAsync(cancellation);
        if (options is null)
            return;

        IReadOnlyList<string> args;
        try
        {
            args = options.ToArguments();
        }
        catch (ArgumentException ex)
        {
            await host.Window.ShowErrorMessageAsync(ex.Message);
            return;
        }

        if (Directory.Exists(options.ProjectDirectory) && Directory.EnumerateFileSystemEntries(options.ProjectDirectory).Any())
        {
            await host.Window.ShowErrorMessageAsync(Text.L(
                $"{options.ProjectDirectory} already exists and is not empty.",
                $"{options.ProjectDirectory} 已存在且不为空。"));
            return;
        }

        host.Log($"New project: {cli.Display} {string.Join(' ', args)}");
        ProcessResult result;
        try
        {
            result = await host.Window.WithProgressAsync(
                new ProgressOptions(Text.L($"Creating {options.Name}…", $"正在创建 {options.Name}…")),
                (_, token) => ProcessRunner.RunAsync(cli.FileName, cli.With(args), options.OutputDirectory, TimeSpan.FromMinutes(3), token, host.Log),
                cancellation);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            await host.Window.ShowErrorMessageAsync(ex.Message);
            return;
        }

        if (!result.Succeeded)
        {
            string detail = (result.Error.Length > 0 ? result.Error : result.Output).Trim();
            await host.Window.ShowErrorMessageAsync(Text.L($"awaui new failed: {detail}", $"awaui new 失败：{detail}"));
            return;
        }

        var main = FindMainMarkup(options.ProjectDirectory);
        if (main is not null)
            await host.OpenFileAsync(main, cancellation);

        string open = Text.L("Open Folder", "打开文件夹");
        string run = Text.L("Run with Hot Reload", "热重载运行");
        bool inWorkspace = IsInsideWorkspace(options.ProjectDirectory, host.WorkspaceRoots);
        var answer = await host.Window.ShowInformationMessageAsync(
            Text.L($"Created {options.Name} in {options.ProjectDirectory}.", $"已在 {options.ProjectDirectory} 创建 {options.Name}。"),
            inWorkspace ? [run] : [open]);
        if (answer == open)
        {
            try
            {
                await host.Context.Commands.ExecuteAsync("vscode.openFolder", [JsonValue.Create(new Uri(options.ProjectDirectory).AbsoluteUri)], cancellation);
            }
            catch (ExtensionProtocolException ex)
            {
                host.Log($"vscode.openFolder failed: {ex.Message}");
            }
        }
        else if (answer == run && RunRequested is { } start)
        {
            var csproj = Directory.EnumerateFiles(options.ProjectDirectory, "*.csproj", SearchOption.AllDirectories)
                .Where(static p => !Path.GetFileNameWithoutExtension(p).EndsWith(".Tests", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static p => p.Length)
                .FirstOrDefault();
            await start(csproj);
        }
    }

    internal static bool IsInsideWorkspace(string directory, IReadOnlyList<string> workspaceRoots)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        foreach (string root in workspaceRoots)
        {
            if (string.IsNullOrEmpty(root))
                continue;
            string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (string.Equals(fullDir, fullRoot, comparison))
                return true;
            if (fullDir.StartsWith(fullRoot, comparison) &&
                fullDir.Length > fullRoot.Length &&
                (fullDir[fullRoot.Length] == Path.DirectorySeparatorChar ||
                 fullDir[fullRoot.Length] == Path.AltDirectorySeparatorChar ||
                 fullRoot.EndsWith(Path.DirectorySeparatorChar) ||
                 fullRoot.EndsWith(Path.AltDirectorySeparatorChar)))
            {
                return true;
            }
        }
        return false;
    }

    public Func<string?, Task>? RunRequested { get; set; }

    private async Task<NewProjectOptions?> AskAsync(CancellationToken cancellation)
    {
        var name = await host.Window.ShowInputBoxAsync(new InputBoxOptions
        {
            Title = Title + " (1/5)",
            Prompt = Text.L("Project name (also the C# namespace)", "项目名称（同时作为 C# 命名空间）"),
            PlaceHolder = "MyApp",
            IgnoreFocusOut = true,
            ValidateInput = static value => Task.FromResult(NewProjectOptions.ValidateName(value)),
        }, cancellation);
        if (name is null)
            return null;

        var desktop = new QuickPickItem("awaui-app") { Description = Text.L("Desktop app (macOS, Windows, Linux)", "桌面应用（macOS、Windows、Linux）") };
        var cross = new QuickPickItem("awaui-cross") { Description = Text.L("Cross-platform: desktop, browser, iOS, Android, HarmonyOS", "多端：桌面、浏览器、iOS、Android、鸿蒙") };
        var template = await host.Window.ShowQuickPickAsync([desktop, cross], new QuickPickOptions
        {
            Title = Title + " (2/5)",
            PlaceHolder = Text.L("Template", "模板"),
            IgnoreFocusLost = true,
        }, cancellation);
        if (template is null)
            return null;

        IReadOnlyList<string> platforms = [];
        if (template.Label == "awaui-cross")
        {
            var picked = await host.Window.ShowQuickPickManyAsync(
                [.. NewProjectOptions.Platforms.Select(static p => new QuickPickItem(p) { Picked = p is "desktop" or "browser" })],
                new QuickPickOptions { Title = Title + " (2/5)", PlaceHolder = Text.L("Target platforms", "目标平台"), IgnoreFocusLost = true },
                cancellation);
            if (picked is null)
                return null;
            platforms = [.. picked.Select(static p => p.Label)];
        }

        var defaultUi = new QuickPickItem(Text.L("Template default", "模板默认"));
        var ui = await host.Window.ShowQuickPickAsync(
            [defaultUi, .. NewProjectOptions.UiStacks.Select(static s => new QuickPickItem(s))],
            new QuickPickOptions { Title = Title + " (3/5)", PlaceHolder = Text.L("UI component stack", "UI 组件栈"), IgnoreFocusLost = true },
            cancellation);
        if (ui is null)
            return null;

        var mvvm = new QuickPickItem("MVVM") { Description = Text.L("AwAUI.Mvvm view-model scaffolding", "AwAUI.Mvvm 视图模型脚手架") };
        var tests = new QuickPickItem(Text.L("Tests", "测试")) { Description = Text.L("AwAUI.Headless unit test project", "AwAUI.Headless 单元测试项目"), Picked = true };
        var devtools = new QuickPickItem("DevTools") { Description = Text.L("F12 DevTools in the desktop head", "桌面端 F12 DevTools"), Picked = true };
        var features = await host.Window.ShowQuickPickManyAsync([mvvm, tests, devtools], new QuickPickOptions
        {
            Title = Title + " (4/5)",
            PlaceHolder = Text.L("Options", "选项"),
            IgnoreFocusLost = true,
        }, cancellation);
        if (features is null)
            return null;

        string defaultLocation = host.WorkspaceRoots.FirstOrDefault() ?? host.Environment.HomeDirectory;
        var location = await host.Window.ShowInputBoxAsync(new InputBoxOptions
        {
            Title = Title + " (5/5)",
            Prompt = Text.L($"Parent folder (the project is created in <folder>/{name})", $"父目录（项目创建在 <目录>/{name}）"),
            Value = defaultLocation,
            IgnoreFocusOut = true,
            ValidateInput = static value => Task.FromResult(
                Path.IsPathFullyQualified(value) ? null : Text.L("Enter an absolute folder path.", "请输入绝对路径。")),
        }, cancellation);
        if (location is null)
            return null;

        return new NewProjectOptions(name.Trim(), Path.GetFullPath(location.Trim()))
        {
            Template = template.Label,
            TargetPlatforms = platforms,
            Ui = ui == defaultUi ? null : ui.Label,
            Mvvm = features.Any(f => f.Label == mvvm.Label),
            Tests = features.Any(f => f.Label == tests.Label),
            DevTools = features.Any(f => f.Label == devtools.Label),
        };
    }

    /// <summary>The page a new project opens on: App/MainPage/MainWindow markup, else the first .awaui file.</summary>
    public static string? FindMainMarkup(string directory)
    {
        if (!Directory.Exists(directory))
            return null;
        var markup = Directory.EnumerateFiles(directory, "*.awaui", SearchOption.AllDirectories)
            .Where(static f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .OrderBy(static f => f.Length)
            .ToArray();
        string[] preferred = ["App.awaui", "MainPage.awaui", "MainWindow.awaui", "Home.awaui"];
        return markup.FirstOrDefault(f => preferred.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)) ?? markup.FirstOrDefault();
    }
}
