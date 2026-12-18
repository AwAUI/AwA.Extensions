using AwA.Code.Extensibility;

namespace AwaRust;

/// <summary>
/// Auto-registers <c>rust-analyzer</c> with AwA.Code's built-in LSP client when the workspace is trusted and a
/// <c>rust-analyzer</c> executable is resolved via <c>awacode.rust.rustAnalyzer.path</c>, PATH, Cargo/rustup, or
/// <c>~/.awacode/tools/rust-analyzer</c>.
/// </summary>
public sealed class RustLanguageServerManager(IRustHost host, RustDetectorEnvironment? environment = null) : IDisposable
{
    public const string ServerId = "rust-analyzer";
    public static readonly IReadOnlyList<string> Languages = ["rust"];
    private static readonly IReadOnlyList<string> RootMarkers = ["Cargo.toml", "Cargo.lock", "rust-project.json", "rust-toolchain.toml"];

    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile bool disposed;
    private IDisposable? registration;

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

            if (!host.IsWorkspaceTrusted)
            {
                Unregister();
                CurrentPath = null;
                LastError = "Workspace is not trusted.";
                return false;
            }

            var settings = host.GetSettings();
            var detected = await RustDetector.DetectRustAnalyzerAsync(settings, environment, probeVersion: false, cancellation)
                .ConfigureAwait(false);

            if (disposed)
                return false;

            if (!detected.Available || string.IsNullOrEmpty(detected.Path))
            {
                Unregister();
                CurrentPath = null;
                LastError = "rust-analyzer executable not found.";
                return false;
            }

            if (!force && Registered && string.Equals(CurrentPath, detected.Path, StringComparison.Ordinal))
                return true;

            Unregister();
            CurrentPath = detected.Path;

            var options = new LanguageServerOptions(ServerId, Languages, detected.Path)
            {
                RootMarkers = RootMarkers,
            };

            try
            {
                var next = await host.RegisterLanguageServerAsync(options, cancellation).ConfigureAwait(false);
                if (disposed)
                {
                    next.Dispose();
                    return false;
                }
                Interlocked.Exchange(ref registration, next)?.Dispose();
                LastError = null;
                host.Log($"Registered rust-analyzer LSP ({detected.Source}): {detected.Path}");
                return true;
            }
            catch (Exception ex) when (ex is ExtensionProtocolException or NotSupportedException or InvalidOperationException)
            {
                LastError = ex.Message;
                host.Log($"rust-analyzer LSP registration skipped: {ex.Message}");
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
    }
}
