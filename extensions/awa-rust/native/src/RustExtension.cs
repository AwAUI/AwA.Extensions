using System.Text.Json;
using AwA.Code.Extensibility;

namespace AwaRust;

/// <summary>Native entry point of awacode.rust (port of src/extension.ts <c>activate</c>).</summary>
public sealed class RustExtension : IAwaExtension
{
    public const string ExtensionId = "awacode.rust";
    public const string Version = "0.3.0";

    public RustHost? Host { get; private set; }
    public RustStatusBarManager? StatusBar { get; private set; }
    public RustLanguageServerManager? LanguageServer { get; private set; }
    public RustCodeLensProvider? CodeLensProvider { get; private set; }
    public RustExplorerProvider? Explorer { get; private set; }
    public RustCommands? Commands { get; private set; }

    public async Task ActivateAsync(ExtensionContext context, CancellationToken cancellation)
    {
        var host = Host = new RustHost(context);
        // Subscriptions are disposed in reverse order: the host (output channel, owned registrations) goes last.
        context.Subscriptions.Add(host);

        var statusBar = StatusBar = new RustStatusBarManager(host);
        context.Subscriptions.Add(statusBar);

        var languageServer = LanguageServer = new RustLanguageServerManager(host);
        context.Subscriptions.Add(languageServer);

        var initialWorkspace = await RustCommands.DiscoverAsync(host.GetWorkspaceRoots(), cancellation).ConfigureAwait(true);
        statusBar.UpdateFromWorkspace(initialWorkspace);

        var codeLensProvider = CodeLensProvider = new RustCodeLensProvider();
        host.RegisterCodeLensProvider([DocumentFilter.ForLanguage("rust")], codeLensProvider.ProvideCodeLensesAsync);

        var explorer = Explorer = new RustExplorerProvider();
        explorer.View = host.CreateTreeView(RustExplorerProvider.ViewId, explorer, new TreeViewOptions { ShowCollapseAll = true });
        explorer.UpdateSnapshot(initialWorkspace);

        var commands = Commands = new RustCommands(host, statusBar, initialWorkspace, explorer: explorer);

        host.RegisterDebugConfigurationProvider(RustDebugConfigurationProvider.DebugType,
            new RustDebugConfigurationProvider(() => commands.CachedWorkspace));

        foreach (string id in RustCommands.RegisteredCommands)
        {
            var handler = commands.Handlers[id];
            context.Subscriptions.Add(context.Commands.Register(id, (args, ct) => handler(ToElements(args), ct)));
        }

        // AwA.Code does not scope configuration events by section; re-scan on every change like affectsConfiguration did.
        var shutdown = new CancellationTokenSource();
        void OnConfigurationChanged() => _ = RefreshAfterConfigurationChangeAsync(commands, languageServer, host, shutdown.Token);
        void OnTrustGranted() => _ = EnsureLanguageServerBackgroundAsync(languageServer, host, shutdown.Token);
        context.Workspace.ConfigurationChanged += OnConfigurationChanged;
        context.Workspace.TrustGranted += OnTrustGranted;
        context.Subscriptions.Add(new Disposable(() =>
        {
            context.Workspace.ConfigurationChanged -= OnConfigurationChanged;
            context.Workspace.TrustGranted -= OnTrustGranted;
            shutdown.Cancel();
            shutdown.Dispose();
        }));

        await languageServer.EnsureAsync(force: false, cancellation).ConfigureAwait(true);

        host.Log(
            $"Activated {ExtensionId} v{Version} ({RustCommands.RegisteredCommands.Count} commands, {initialWorkspace.Manifests.Count} Cargo.toml manifest(s), " +
            $"capabilities={host.Capabilities.ToJsonString()}) [native host].");
    }

    private static async Task RefreshAfterConfigurationChangeAsync(
        RustCommands commands,
        RustLanguageServerManager languageServer,
        RustHost host,
        CancellationToken cancellation)
    {
        try
        {
            await commands.RefreshWorkspaceAsync(cancellation).ConfigureAwait(true);
            await languageServer.EnsureAsync(force: false, cancellation).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Extension shutting down.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            host.Log($"Workspace refresh failed: {ex.Message}");
        }
    }

    private static async Task EnsureLanguageServerBackgroundAsync(
        RustLanguageServerManager languageServer,
        RustHost host,
        CancellationToken cancellation)
    {
        try
        {
            await languageServer.EnsureAsync(force: false, cancellation).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Extension shutting down.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            host.Log($"Language server refresh failed: {ex.Message}");
        }
    }

    private static JsonElement[] ToElements(CommandArgs args)
    {
        var elements = new JsonElement[args.Count];
        for (int i = 0; i < args.Count; i++)
            elements[i] = args[i].Clone();
        return elements;
    }
}
