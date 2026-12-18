using AwA.Code.Extensibility;

namespace AwaPython;

/// <summary>
/// Auto-registers <c>pyright-langserver</c> with AwA.Code's built-in LSP client when the workspace is trusted and the
/// executable is found (configured path, active venv <c>bin</c>/<c>Scripts</c>, <c>PATH</c>, or <c>~/.awacode/tools</c>).
/// Re-checks on configuration change, environment selection change, and trust grant; disposes cleanly.
/// </summary>
public sealed class PythonLanguageServerManager : IDisposable
{
    public const string ServerId = "pyright-langserver";

    private readonly Func<bool> isTrusted;
    private readonly Func<PythonExtensionSettings> getSettings;
    private readonly Func<PythonWorkspaceSnapshot?> getSnapshot;
    private readonly Func<LanguageServerOptions, CancellationToken, Task<IDisposable>> registerServer;
    private readonly Action<string> log;
    private readonly Action<bool>? onRegisteredChanged;
    private readonly Func<PythonExtensionSettings, PythonWorkspaceSnapshot?, (string? Path, string Source)> resolvePath;
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile bool disposed;
    private IDisposable? registration;

    public PythonLanguageServerManager(PythonHost host, PythonWorkspaceModel workspaceModel)
        : this(
            () => host.Workspace.IsTrusted,
            host.GetSettings,
            workspaceModel.GetSnapshot,
            (options, ct) => host.Context.Languages.RegisterLanguageServerAsync(options, ct),
            host.Log,
            registered => host.Capabilities.LanguageServer = registered)
    {
    }

    public PythonLanguageServerManager(
        Func<bool> isTrusted,
        Func<PythonExtensionSettings> getSettings,
        Func<PythonWorkspaceSnapshot?> getSnapshot,
        Func<LanguageServerOptions, CancellationToken, Task<IDisposable>> registerServer,
        Action<string> log,
        Action<bool>? onRegisteredChanged = null,
        Func<PythonExtensionSettings, PythonWorkspaceSnapshot?, (string? Path, string Source)>? resolvePath = null)
    {
        this.isTrusted = isTrusted;
        this.getSettings = getSettings;
        this.getSnapshot = getSnapshot;
        this.registerServer = registerServer;
        this.log = log;
        this.onRegisteredChanged = onRegisteredChanged;
        this.resolvePath = resolvePath ?? (static (s, w) => PythonToolingDetector.ResolvePyrightPath(s, w));
    }

    public string? CurrentPath { get; private set; }
    public string? CurrentSource { get; private set; }
    public string? LastError { get; private set; }
    public bool Registered => Volatile.Read(ref registration) is not null;

    /// <summary>(Re-)registers <c>pyright-langserver</c> when the resolved executable changed.</summary>
    public async Task<bool> EnsureAsync(bool force = false, CancellationToken cancellation = default)
    {
        if (disposed)
            return false;

        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (disposed)
                return false;

            if (!isTrusted())
            {
                Unregister();
                CurrentPath = null;
                CurrentSource = null;
                LastError = "Workspace is not trusted; pyright-langserver registration deferred.";
                return false;
            }

            var settings = getSettings();
            var snapshot = getSnapshot();
            var (pyrightPath, source) = resolvePath(settings, snapshot);

            if (!force && Registered && string.Equals(pyrightPath, CurrentPath, StringComparison.Ordinal))
                return true;

            Unregister();
            CurrentPath = pyrightPath;
            CurrentSource = source;

            if (string.IsNullOrEmpty(pyrightPath))
            {
                LastError = "pyright-langserver was not found (checked awacode.python.server.path, active venv, PATH, and ~/.awacode/tools).";
                log(LastError);
                return false;
            }

            try
            {
                var nextRegistration = await registerServer(
                    new LanguageServerOptions(ServerId, ["python"], pyrightPath) { Args = ["--stdio"] },
                    cancellation).ConfigureAwait(false);
                if (disposed)
                {
                    nextRegistration.Dispose();
                    return false;
                }
                Interlocked.Exchange(ref registration, nextRegistration)?.Dispose();
                onRegisteredChanged?.Invoke(true);
                LastError = null;
                log($"Registered {ServerId} ({source}): {pyrightPath} --stdio");
                return true;
            }
            catch (ExtensionProtocolException ex)
            {
                LastError = ex.Message;
                log($"Language server {ServerId} rejected: {ex.Message}");
                return false;
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
            {
                LastError = ex.Message;
                log($"Language server {ServerId} unavailable: {ex.Message}");
                return false;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private void Unregister()
    {
        var previous = Interlocked.Exchange(ref registration, null);
        if (previous is not null)
        {
            onRegisteredChanged?.Invoke(false);
            try { previous.Dispose(); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
        }
    }

    public void Dispose()
    {
        disposed = true;
        Unregister();
    }
}
