using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaUiStudio.Preview;

namespace AwaUiStudio.Features;

/// <summary>Endpoint info returned by <c>awaui/hotReload/start</c> for injecting into launched AwAUI processes.</summary>
public sealed record HotReloadEndpointInfo(string Endpoint, string? StartupHookPath, int ConnectedClients);

/// <summary>Result of pushing a fast CSS/markup hot-reload patch (<c>awaui/hotReload/applyFile</c>).</summary>
public sealed record HotReloadPatchOutcome(bool Ok, string Channel, long ElapsedMs, int ClientsNotified, string? Error);

/// <summary>
/// Millisecond-latency Hot Reload powered by <c>awaui-lsp</c>'s <c>HotReloadCoordinator</c> + <c>AwAUI.HotReload.Agent</c>:
/// <list type="bullet">
///   <item>Provides <c>DOTNET_STARTUP_HOOKS</c> + <c>AWAUI_HOTRELOAD_ENDPOINT</c> env vars to <see cref="RunFeature"/>.</item>
///   <item>On saving <c>.awaui</c> or <c>.css</c> files while active, pushes in-memory CSS (&lt;10 ms) and component
///         hot-swap assemblies (~50 ms) over the loopback WebSocket hub.</item>
/// </list>
/// </summary>
public sealed class HotReloadFeature : IDisposable
{
    private readonly StudioHost host;
    private readonly IStudioLspBackend backend;
    private volatile bool active;
    private volatile bool disposed;

    public HotReloadFeature(StudioHost host, IStudioLspBackend backend)
    {
        this.host = host;
        this.backend = backend;
        host.Workspace.DidSaveTextDocument += OnDocumentSaved;
    }

    public bool IsActive => active && !disposed;
    public HotReloadEndpointInfo? CurrentEndpoint { get; private set; }
    public HotReloadPatchOutcome? LastPatch { get; private set; }

    /// <summary>Raised when a fast CSS/component hot-reload patch completes.</summary>
    public event Action<HotReloadPatchOutcome>? PatchApplied;

    public bool Enabled => host.Flag("awaui.hotReload.fastPatch", true);

    /// <summary>Resets active hub state (called when the underlying backend restarts).</summary>
    public void Reset()
    {
        active = false;
        CurrentEndpoint = null;
    }

    /// <summary>Starts the loopback hot-reload hub (idempotent) and returns endpoint + startup hook path.</summary>
    public async Task<HotReloadEndpointInfo?> EnsureStartedAsync(CancellationToken cancellation = default)
    {
        if (disposed || !Enabled)
            return null;

        try
        {
            var result = await backend.RequestAsync("awaui/hotReload/start", new JsonObject(), cancellation);
            string endpoint = ReadString(result, "endpoint") ?? "";
            if (string.IsNullOrWhiteSpace(endpoint))
                return null;
            string? hookPath = ReadString(result, "startupHookPath");
            int clients = result.TryGetProperty("connectedClients", out var c) && c.TryGetInt32(out int count) ? count : 0;
            active = true;
            CurrentEndpoint = new HotReloadEndpointInfo(endpoint, hookPath, clients);
            host.Log($"Fast hot reload hub ready at {endpoint} (hook={(hookPath is not null ? Path.GetFileName(hookPath) : "none")}).");
            return CurrentEndpoint;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            host.Log($"Fast hot reload hub unavailable: {ex.Message}");
            return null;
        }
    }

    /// <summary>Environment variables to attach when launching an AwAUI app so <c>AwAUI.HotReload.Agent</c> connects.</summary>
    public async Task<IReadOnlyDictionary<string, string?>?> BuildLaunchEnvironmentAsync(CancellationToken cancellation = default)
    {
        if (!Enabled)
            return null;
        var info = await EnsureStartedAsync(cancellation);
        if (info is null || string.IsNullOrEmpty(info.StartupHookPath) || !File.Exists(info.StartupHookPath))
            return null;

        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["AWAUI_HOTRELOAD_ENDPOINT"] = info.Endpoint,
        };

        string? existingHooks = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS");
        env["DOTNET_STARTUP_HOOKS"] = MergeStartupHooks(existingHooks, info.StartupHookPath);
        return env;
    }

    internal static string MergeStartupHooks(string? existingHooks, string hookPath)
    {
        if (string.IsNullOrWhiteSpace(existingHooks))
            return hookPath;

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string normalizedHook = Path.GetFullPath(hookPath);
        var parts = existingHooks.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (comparer.Equals(part, hookPath) || comparer.Equals(Path.GetFullPath(part), normalizedHook))
                return existingHooks;
        }
        return existingHooks + Path.PathSeparator + hookPath;
    }

    /// <summary>Command <c>awaui.hotReload.start</c>: starts the fast hot-reload hub and notifies the user.</summary>
    public async Task StartCommandAsync(CancellationToken cancellation)
    {
        var info = await EnsureStartedAsync(cancellation);
        if (info is null)
        {
            await host.Window.ShowWarningMessageAsync(Text.L(
                "Could not start the AwAUI fast hot reload server. Check the AwAUI Studio output log.",
                "无法启动 AwAUI 快速热重载服务，请查看 AwAUI Studio 输出日志。"));
            return;
        }
        await host.Window.ShowInformationMessageAsync(Text.L(
            $"AwAUI fast hot reload server running ({info.Endpoint}). Connected apps: {info.ConnectedClients}.",
            $"AwAUI 快速热重载服务已运行（{info.Endpoint}），已连接应用：{info.ConnectedClients}。"));
    }

    /// <summary>Command <c>awaui.hotReload.apply</c>: immediately pushes a patch for the active (or specified) file.</summary>
    public async Task ApplyFileCommandAsync(string? pathOrUri, CancellationToken cancellation)
    {
        string? uri = null;
        string? text = null;
        if (!string.IsNullOrWhiteSpace(pathOrUri))
        {
            uri = pathOrUri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                ? pathOrUri
                : new Uri(Path.GetFullPath(pathOrUri)).AbsoluteUri;
        }
        else if (host.Window.ActiveTextEditor?.Document is { Uri.IsFile: true } doc)
        {
            uri = doc.Uri.AbsoluteUri;
            text = doc.GetText();
        }

        if (uri is null)
        {
            await host.Window.ShowWarningMessageAsync(Text.L(
                "Open a .awaui or .css file to push a hot reload patch.",
                "请先打开一个 .awaui 或 .css 文件以推送热重载补丁。"));
            return;
        }

        var outcome = await ApplyFileAsync(uri, text, cancellation);
        if (outcome is null)
            return;

        if (!outcome.Ok)
        {
            await host.Window.ShowWarningMessageAsync(Text.L(
                $"AwAUI hot reload patch failed: {outcome.Error}",
                $"AwAUI 热重载补丁失败：{outcome.Error}"));
            return;
        }

        await host.Window.ShowInformationMessageAsync(Text.L(
            $"AwAUI hot reload ({outcome.Channel}) applied in {outcome.ElapsedMs} ms ({outcome.ClientsNotified} app(s) notified).",
            $"AwAUI 热重载（{outcome.Channel}）耗时 {outcome.ElapsedMs} ms（已通知 {outcome.ClientsNotified} 个应用）。"));
    }

    public async Task<HotReloadPatchOutcome?> ApplyFileAsync(string uri, string? text, CancellationToken cancellation = default)
    {
        if (disposed)
            return null;

        try
        {
            var parameters = new JsonObject { ["uri"] = uri };
            if (text is not null)
                parameters["text"] = text;
            var res = await backend.RequestAsync("awaui/hotReload/applyFile", parameters, cancellation);
            bool ok = res.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            string channel = ReadString(res, "channel") ?? "none";
            long elapsed = res.TryGetProperty("elapsedMs", out var ms) && ms.TryGetInt64(out long v) ? v : 0;
            int clients = res.TryGetProperty("clientsNotified", out var cn) && cn.TryGetInt32(out int n) ? n : 0;
            string? error = ReadString(res, "error");
            var outcome = new HotReloadPatchOutcome(ok, channel, elapsed, clients, error);
            LastPatch = outcome;
            host.Log($"Hot reload {Path.GetFileName(uri)}: ok={ok}, channel={channel}, {elapsed} ms, clients={clients}{(error is null ? "" : $", error={error}")}");
            PatchApplied?.Invoke(outcome);
            return outcome;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            host.Log($"Hot reload apply failed: {ex.Message}");
            return new HotReloadPatchOutcome(false, "error", 0, 0, ex.Message);
        }
    }

    private void OnDocumentSaved(TextDocument document)
    {
        if (disposed || !active || !Enabled || !document.Uri.IsFile)
            return;
        if (!backend.IsRunning)
        {
            active = false;
            CurrentEndpoint = null;
            return;
        }
        string path = document.FileName;
        if (!path.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase) &&
            !path.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        _ = ApplyFileAsync(document.Uri.AbsoluteUri, document.GetText());
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public void Dispose()
    {
        disposed = true;
        active = false;
        host.Workspace.DidSaveTextDocument -= OnDocumentSaved;
    }
}
