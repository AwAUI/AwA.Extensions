using AwA.Code.Extensibility;

namespace AwaTypeScript;

/// <summary>
/// Auto-registers <c>typescript-language-server</c> with AwA.Code's built-in LSP client when the workspace is trusted
/// and the executable is found (configured path, workspace <c>node_modules/.bin</c>, <c>PATH</c>, or
/// <c>~/.awacode/tools</c>). Re-checks on configuration change and trust grant; disposes cleanly.
/// </summary>
public sealed class TsLanguageServerManager : IDisposable
{
    public const string ServerId = "typescript-language-server";

    public static readonly IReadOnlyList<string> SupportedLanguages =
    [
        "typescript",
        "typescriptreact",
        "javascript",
        "javascriptreact",
    ];

    private readonly ITypeScriptHost host;
    private readonly Func<TypeScriptExtensionSettings, IReadOnlyList<string>, (string? Path, string Source)> resolvePath;
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile bool disposed;
    private IDisposable? registration;

    public TsLanguageServerManager(
        ITypeScriptHost host,
        Func<TypeScriptExtensionSettings, IReadOnlyList<string>, (string? Path, string Source)>? resolvePath = null)
    {
        this.host = host;
        this.resolvePath = resolvePath ?? (static (s, roots) => TsToolingDetector.ResolveLanguageServerPath(s, roots));
    }

    public string? CurrentPath { get; private set; }
    public string? CurrentSource { get; private set; }
    public string? LastError { get; private set; }
    public bool Registered => Volatile.Read(ref registration) is not null;

    /// <summary>(Re-)registers <c>typescript-language-server</c> when the resolved executable changed.</summary>
    public async Task<bool> EnsureAsync(bool force = false, CancellationToken cancellation = default)
    {
        if (disposed)
            return false;

        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (disposed)
                return false;

            if (!host.IsWorkspaceTrusted)
            {
                Unregister();
                CurrentPath = null;
                CurrentSource = null;
                LastError = "Workspace is not trusted; typescript-language-server registration deferred.";
                return false;
            }

            var settings = host.GetSettings();
            var roots = host.GetWorkspaceRoots();
            var (tsLsPath, source) = resolvePath(settings, roots);

            if (!force && Registered && string.Equals(tsLsPath, CurrentPath, StringComparison.Ordinal))
                return true;

            Unregister();
            CurrentPath = tsLsPath;
            CurrentSource = source;

            if (string.IsNullOrEmpty(tsLsPath))
            {
                LastError = "typescript-language-server was not found (checked awacode.typescript.server.path, workspace node_modules/.bin, PATH, and ~/.awacode/tools).";
                host.Log(LastError);
                return false;
            }

            try
            {
                var nextRegistration = await host.RegisterLanguageServerAsync(
                    new LanguageServerOptions(ServerId, SupportedLanguages, tsLsPath) { Args = ["--stdio"] },
                    cancellation).ConfigureAwait(false);
                if (disposed)
                {
                    nextRegistration.Dispose();
                    return false;
                }
                Interlocked.Exchange(ref registration, nextRegistration)?.Dispose();
                host.Capabilities.LanguageServer = true;
                LastError = null;
                host.Log($"Registered {ServerId} ({source}): {tsLsPath} --stdio");
                return true;
            }
            catch (ExtensionProtocolException ex)
            {
                LastError = ex.Message;
                host.Log($"Language server {ServerId} rejected: {ex.Message}");
                return false;
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
            {
                LastError = ex.Message;
                host.Log($"Language server {ServerId} unavailable: {ex.Message}");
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
            host.Capabilities.LanguageServer = false;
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
