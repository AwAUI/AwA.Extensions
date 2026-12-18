using AwA.Code.Extensibility;

namespace AwaGo;

/// <summary>
/// Auto-registers <c>gopls</c> with AwA.Code's built-in LSP client when the workspace is trusted and a
/// <c>gopls</c> binary is resolved via <c>awacode.go.gopls.path</c> / <c>awacode.go.goplsPath</c>, PATH, GOROOT,
/// GOPATH, or <c>~/.awacode/tools/gopls</c>.
/// </summary>
public sealed class GoLanguageServerManager(GoHost host, GoToolEnvironment? toolEnvironment = null) : IDisposable
{
    public const string ServerId = "gopls";
    public static readonly IReadOnlyList<string> Languages = ["go", "gomod", "gosum"];
    private static readonly IReadOnlyList<string> RootMarkers = ["go.work", "go.mod", "go.sum"];

    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile bool disposed;
    private IDisposable? registration;
    private Dictionary<string, string>? currentEnv;

    public string? CurrentPath { get; private set; }

    public string? LastError { get; private set; }

    public bool Registered => Volatile.Read(ref registration) is not null;

    public async Task<bool> EnsureAsync(bool force = false, CancellationToken cancellation = default)
    {
        if (disposed)
            return false;

        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (disposed)
                return false;

            if (!host.Platform.IsWorkspaceTrusted)
            {
                Unregister();
                CurrentPath = null;
                currentEnv = null;
                LastError = "Workspace is not trusted.";
                return false;
            }

            var settings = host.GetSettings();
            var detected = await GoDetector.DetectGoplsAsync(settings, toolEnvironment, probeVersion: false, cancellation)
                .ConfigureAwait(false);

            if (disposed)
                return false;

            if (!detected.Available || string.IsNullOrEmpty(detected.Path))
            {
                Unregister();
                CurrentPath = null;
                currentEnv = null;
                LastError = "gopls executable not found.";
                return false;
            }

            var env = GoCommands.BuildGoEnv(settings);
            if (!force && Registered && string.Equals(CurrentPath, detected.Path, StringComparison.Ordinal) && EnvEquals(currentEnv, env))
                return true;

            Unregister();
            CurrentPath = detected.Path;
            currentEnv = env;

            var options = new LanguageServerOptions(ServerId, Languages, detected.Path)
            {
                Args = ["serve"],
                Environment = env.Count > 0 ? env : null,
                RootMarkers = RootMarkers,
            };

            try
            {
                var next = await host.Platform.RegisterLanguageServerAsync(options, cancellation).ConfigureAwait(false);
                if (disposed)
                {
                    next.Dispose();
                    return false;
                }
                Interlocked.Exchange(ref registration, next)?.Dispose();
                LastError = null;
                host.Log($"Registered gopls LSP ({detected.Source}): {detected.Path} serve");
                return true;
            }
            catch (Exception ex) when (ex is ExtensionProtocolException or NotSupportedException or InvalidOperationException)
            {
                LastError = ex.Message;
                host.Log($"gopls LSP registration skipped: {ex.Message}");
                return false;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool EnvEquals(Dictionary<string, string>? a, Dictionary<string, string>? b)
    {
        int ac = a?.Count ?? 0;
        int bc = b?.Count ?? 0;
        if (ac != bc) return false;
        if (ac == 0) return true;
        foreach (var (k, v) in a!)
        {
            if (!b!.TryGetValue(k, out var bv) || !string.Equals(v, bv, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private void Unregister()
    {
        var prev = Interlocked.Exchange(ref registration, null);
        if (prev is null) return;
        try { prev.Dispose(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Unregister();
        CurrentPath = null;
        currentEnv = null;
    }
}
