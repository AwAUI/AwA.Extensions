using System.Text.Json;
using AwA.Code.Extensibility;

namespace AwaRust;

/// <summary>Native entry point of awacode.rust (port of src/extension.ts <c>activate</c>).</summary>
public sealed class RustExtension : IAwaExtension
{
    public const string ExtensionId = "awacode.rust";
    public const string Version = "0.2.0";

    public RustHost? Host { get; private set; }
    public RustStatusBarManager? StatusBar { get; private set; }
    public RustCommands? Commands { get; private set; }

    public async Task ActivateAsync(ExtensionContext context, CancellationToken cancellation)
    {
        var host = Host = new RustHost(context);
        // Subscriptions are disposed in reverse order: the host (output channel, owned registrations) goes last.
        context.Subscriptions.Add(host);

        var statusBar = StatusBar = new RustStatusBarManager(host);
        context.Subscriptions.Add(statusBar);

        var initialWorkspace = await RustCommands.DiscoverAsync(host.GetWorkspaceRoots(), cancellation).ConfigureAwait(true);
        statusBar.UpdateFromWorkspace(initialWorkspace);

        var commands = Commands = new RustCommands(host, statusBar, initialWorkspace);

        host.RegisterDebugConfigurationProvider(RustDebugConfigurationProvider.DebugType,
            new RustDebugConfigurationProvider(() => commands.CachedWorkspace));

        foreach (string id in RustCommands.RegisteredCommands)
        {
            var handler = commands.Handlers[id];
            context.Subscriptions.Add(context.Commands.Register(id, (args, ct) => handler(ToElements(args), ct)));
        }

        // AwA.Code does not scope configuration events by section; re-scan on every change like affectsConfiguration did.
        var shutdown = new CancellationTokenSource();
        void OnConfigurationChanged() => _ = RefreshAfterConfigurationChangeAsync(commands, host, shutdown.Token);
        context.Workspace.ConfigurationChanged += OnConfigurationChanged;
        context.Subscriptions.Add(new Disposable(() =>
        {
            context.Workspace.ConfigurationChanged -= OnConfigurationChanged;
            shutdown.Cancel();
            shutdown.Dispose();
        }));

        host.Log(
            $"Activated {ExtensionId} v{Version} ({RustCommands.RegisteredCommands.Count} commands, {initialWorkspace.Manifests.Count} Cargo.toml manifest(s), " +
            $"capabilities={host.Capabilities.ToJsonString()}) [native host].");
    }

    private static async Task RefreshAfterConfigurationChangeAsync(RustCommands commands, RustHost host, CancellationToken cancellation)
    {
        try
        {
            await commands.RefreshWorkspaceAsync(cancellation).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Extension shutting down.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            host.Log($"Workspace refresh failed: {ex.Message}");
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
