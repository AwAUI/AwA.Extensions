using AwA.Code.Extensibility;
using AwaUiStudio.Tools;

namespace AwaUiStudio.Features;

/// <summary>
/// Registers awaui-lsp with AwA.Code's built-in LSP client (completion, hover, signature help, definitions, rename,
/// references, formatting, code actions, inlay hints and diagnostics for .awaui files).
/// </summary>
public sealed class LanguageServerFeature(StudioHost host) : IDisposable
{
    public const string ServerId = "awaui";

    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile bool disposed;
    private IDisposable? registration;
    private bool warnedMissing;

    public LanguageServerLaunch? Current { get; private set; }
    public string? LastError { get; private set; }
    public bool Registered => Volatile.Read(ref registration) is not null;

    public LanguageServerLaunch? Resolve()
    {
        var repositories = ToolResolver.CandidateRepositories(host.Setting("awaui.repoPath"), host.WorkspaceRoots, Directory.Exists);
        return ToolResolver.FindLanguageServer(
            host.Setting("awaui.lsp.path"), host.Context.ExtensionPath, repositories, host.FindDotnet(), host.Environment);
    }

    /// <summary>(Re-)registers when the resolved launch changed; <paramref name="force"/> restarts it regardless.</summary>
    public async Task EnsureAsync(bool force, CancellationToken cancellation)
    {
        if (disposed)
            return;

        bool shouldWarnMissing = false;
        await gate.WaitAsync(cancellation);
        try
        {
            if (disposed)
                return;

            if (!host.Flag("awaui.lsp.enabled", true))
            {
                Unregister();
                LastError = Text.L("Disabled by awaui.lsp.enabled.", "已被 awaui.lsp.enabled 关闭。");
                return;
            }

            var launch = Resolve();
            if (!force && Volatile.Read(ref registration) is not null && SameLaunch(launch, Current))
                return;
            Unregister();
            Current = launch;
            if (launch is null)
            {
                LastError = Text.L(
                    "awaui-lsp was not found (no awaui.lsp.path, no bundled server, no AwAUI dev build).",
                    "未找到 awaui-lsp（没有设置 awaui.lsp.path、扩展未内置服务器，也没有 AwAUI 开发构建）。");
                host.Log(LastError);
                shouldWarnMissing = true;
                return;
            }

            try
            {
                var nextRegistration = await host.Context.Languages.RegisterLanguageServerAsync(
                    new LanguageServerOptions(ServerId, ["awaui"], launch.Command) { Args = launch.Args }, cancellation);
                if (disposed)
                {
                    nextRegistration.Dispose();
                    return;
                }
                Interlocked.Exchange(ref registration, nextRegistration)?.Dispose();
                LastError = null;
                host.Log($"Language server ({launch.Source}): {launch.Command} {string.Join(' ', launch.Args)}");
            }
            catch (ExtensionProtocolException ex)
            {
                LastError = ex.Message;
                host.Log($"Language server rejected: {ex.Message}");
            }
        }
        finally
        {
            gate.Release();
        }

        if (shouldWarnMissing && !disposed)
            await WarnMissingAsync();
    }

    private async Task WarnMissingAsync()
    {
        // Only once per activation, and only when someone is editing markup.
        if (warnedMissing || !host.Workspace.TextDocuments.Any(static d => d.LanguageId == "awaui"))
            return;
        warnedMissing = true;
        string doctor = Text.L("Run Doctor", "运行诊断");
        var answer = await host.Window.ShowWarningMessageAsync(
            Text.L("AwAUI: the language server is not available, so .awaui files only get syntax highlighting.",
                "AwAUI：语言服务器不可用，.awaui 文件只有语法高亮。"),
            doctor);
        if (answer == doctor && DoctorRequested is { } run)
            await run();
    }

    public Func<Task>? DoctorRequested { get; set; }

    private static bool SameLaunch(LanguageServerLaunch? a, LanguageServerLaunch? b) =>
        a is not null && b is not null && a.Command == b.Command && a.Args.SequenceEqual(b.Args);

    private void Unregister() => Interlocked.Exchange(ref registration, null)?.Dispose();

    public void Dispose()
    {
        disposed = true;
        Unregister();
    }
}
