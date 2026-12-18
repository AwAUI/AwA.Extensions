// AwA TypeScript & JavaScript (`awacode.typescript`) native entry point. Port of src/extension.ts.

using AwA.Code.Extensibility;

namespace AwaTypeScript;

/// <summary>What activation wired up (the TS <c>activate()</c> API object, minus the pure helpers).</summary>
public sealed record TypeScriptActivation(
    ITypeScriptHost Host,
    TsWorkspaceModel WorkspaceModel,
    NpmScriptsTreeProvider NpmScriptsProvider,
    bool NpmScriptsViewRegistered,
    TypeScriptStatusBarManager StatusBar);

public sealed class TypeScriptExtension : IAwaExtension
{
    public const string Id = "awacode.typescript";
    public const string Version = "0.2.0";

    public static readonly IReadOnlyList<string> RegisteredCommands =
    [
        "awacode.typescript.doctor",
        "awacode.typescript.refreshScripts",
        "awacode.typescript.runNpmScript",
        "awacode.typescript.typecheck",
        "awacode.typescript.organizeImports",
        "awacode.typescript.convertToArrowFunction",
        "awacode.typescript.toggleAsyncAwait",
        "awacode.typescript.scaffoldTsConfig",
        "awacode.typescript.discoverTests",
        "awacode.typescript.runAllTests",
        "awacode.typescript.runTestAtCursor",
        "awacode.typescript.selectPackageManager",
        "awacode.typescript.inspectDependencies",
        "awacode.typescript.openTsConfig",
        "awacode.typescript.showOutput",
    ];

    public TypeScriptActivation? Activation { get; private set; }

    public Task ActivateAsync(ExtensionContext context, CancellationToken cancellation)
    {
        var host = new TypeScriptHost(context);
        // Subscriptions are disposed in reverse order: the host (output channel, owned registrations) goes last.
        context.Subscriptions.Add(host);
        Activation = Activate(host);
        return Task.CompletedTask;
    }

    /// <summary>Host-independent activation (tests pass an in-memory host).</summary>
    public static TypeScriptActivation Activate(ITypeScriptHost host)
    {
        var workspaceModel = new TsWorkspaceModel();
        var statusBar = new TypeScriptStatusBarManager(host);
        host.AddSubscription(statusBar);

        var npmScripts = NpmScriptsTreeProvider.RegisterNpmScriptsView(host, workspaceModel);
        TsCommands.Register(host, workspaceModel, npmScripts.Provider, statusBar);

        // AwA.Code does not scope the event by section: refresh on any configuration change.
        host.OnConfigurationChanged(() =>
        {
            try
            {
                var snap = npmScripts.Provider.Refresh();
                statusBar.UpdateFromWorkspace(snap);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                host.Log($"Configuration refresh failed: {ex.Message}");
            }
        });

        var initialSnap = npmScripts.Provider.Refresh();
        statusBar.UpdateFromWorkspace(initialSnap);

        host.Log(
            $"Activated {Id} v{Version} ({RegisteredCommands.Count} commands, {initialSnap.Packages.Count} packages, " +
            $"pm={initialSnap.PackageManager.PackageManager}, capabilities={host.Capabilities.ToJson().ToJsonString()}).");

        return new TypeScriptActivation(host, workspaceModel, npmScripts.Provider, npmScripts.Registered, statusBar);
    }
}
