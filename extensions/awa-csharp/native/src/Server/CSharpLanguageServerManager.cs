namespace AwaCSharp;

/// <summary>
/// Automatically registers the detected C# language server (<c>roslyn</c> or <c>csharp-ls</c>) with AwA.Code's
/// built-in LSP client when Workspace Trust is granted, and re-evaluates cleanly on configuration or trust changes.
/// </summary>
public sealed class CSharpLanguageServerManager : IDisposable
{
    private readonly CSharpHost host;
    private readonly Func<ExtensionSettings, CSharpLanguageServerLaunch?> resolveLaunch;
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile bool disposed;
    private IDisposable? registration;

    public CSharpLanguageServerManager(
        CSharpHost host,
        Func<ExtensionSettings, CSharpLanguageServerLaunch?>? resolveLaunch = null)
    {
        this.host = host;
        this.resolveLaunch = resolveLaunch ?? ServerDetector.ResolveLanguageServerLaunch;
    }

    public CSharpLanguageServerLaunch? Current { get; private set; }
    public bool Registered => Volatile.Read(ref registration) is not null;

    /// <summary>
    /// Evaluates trust and current settings, then registers, keeps, replaces, or unregisters the C# LSP server.
    /// Safe to call from background tasks; serialized by an internal semaphore.
    /// </summary>
    public async Task EnsureAsync(bool force = false, CancellationToken cancellation = default)
    {
        if (disposed)
            return;

        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (disposed)
                return;

            if (!host.Workspace.IsTrusted)
            {
                Unregister();
                Current = null;
                return;
            }

            var settings = host.GetSettings();
            var launch = await Task.Run(() => resolveLaunch(settings), cancellation).ConfigureAwait(false);
            if (disposed)
                return;

            if (!force && Volatile.Read(ref registration) is not null && launch is not null && launch.Matches(Current))
                return;

            Unregister();
            Current = null;

            if (launch is null)
            {
                host.Log($"No C# language server executable detected (backend={settings.ServerBackend}).");
                return;
            }

            var nextRegistration = await host.RegisterLanguageServerAsync(launch, cancellation).ConfigureAwait(false);
            if (nextRegistration is null)
                return;

            if (disposed)
            {
                nextRegistration.Dispose();
                return;
            }

            Current = launch;
            Interlocked.Exchange(ref registration, nextRegistration)?.Dispose();
            host.Log($"Registered C# language server '{launch.ServerId}' ({launch.Source}): {launch.Command} {string.Join(' ', launch.Args)}");
        }
        finally
        {
            gate.Release();
        }
    }

    private void Unregister() => Interlocked.Exchange(ref registration, null)?.Dispose();

    public void Dispose()
    {
        disposed = true;
        Current = null;
        Unregister();
    }
}
