using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwaUiStudio.Tools;

namespace AwaUiStudio.Preview;

/// <summary>
/// AOT-safe stdio JSON-RPC client (<c>Content-Length</c> framing) talking to an on-demand <c>awaui-lsp</c> process for
/// custom <c>awaui/preview/*</c> and <c>awaui/hotReload/*</c> requests. Starts lazily when Live Preview or Fast Hot
/// Reload is invoked and tears down cleanly when no longer needed.
/// </summary>
public interface IStudioLspBackend : IAsyncDisposable
{
    bool IsRunning { get; }
    Task<JsonElement> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellation = default);
    Task StopAsync();
}

public sealed class StudioLspClient(Func<LanguageServerLaunch?> resolveLaunch, Func<string?> resolveWorkspaceRoot, Action<string> log)
    : IStudioLspBackend
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan PreviewOpenTimeout = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending = new();
    private Process? process;
    private Task? readerTask;
    private int nextId;
    private volatile bool initialized;
    private volatile bool disposed;

    public bool IsRunning => !disposed && initialized && process is { HasExited: false };

    public async Task<JsonElement> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await EnsureStartedAsync(cancellation).ConfigureAwait(false);
        var timeout = string.Equals(method, "awaui/preview/open", StringComparison.Ordinal)
            ? PreviewOpenTimeout
            : DefaultTimeout;
        return await SendRequestCoreAsync(method, parameters, timeout, cancellation).ConfigureAwait(false);
    }

    private async Task EnsureStartedAsync(CancellationToken cancellation)
    {
        if (IsRunning)
            return;

        await lifecycleGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (IsRunning)
                return;

            await StopLockedAsync().ConfigureAwait(false);

            var launch = resolveLaunch() ?? throw new InvalidOperationException(Text.L(
                "awaui-lsp was not found; Live Preview and Fast Hot Reload require the AwAUI language server.",
                "未找到 awaui-lsp；实时预览和快速热重载需要 AwAUI 语言服务器。"));

            var psi = new ProcessStartInfo(launch.Command)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in launch.Args)
                psi.ArgumentList.Add(arg);
            if (resolveWorkspaceRoot() is { Length: > 0 } root && Directory.Exists(root))
                psi.WorkingDirectory = root;

            var started = Process.Start(psi) ?? throw new IOException($"Failed to start '{launch.Command}'.");
            started.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    log($"[preview-backend] {e.Data}");
            };
            started.BeginErrorReadLine();

            process = started;
            readerTask = Task.Run(() => ReadLoopAsync(started), CancellationToken.None);

            string? workspaceRoot = resolveWorkspaceRoot();
            string? rootUri = !string.IsNullOrWhiteSpace(workspaceRoot) && Directory.Exists(workspaceRoot)
                ? new Uri(Path.GetFullPath(workspaceRoot)).AbsoluteUri
                : null;

            var initParams = new JsonObject
            {
                ["processId"] = Environment.ProcessId,
                ["rootUri"] = rootUri,
                ["capabilities"] = new JsonObject(),
            };
            if (rootUri is not null)
            {
                initParams["workspaceFolders"] = new JsonArray
                {
                    (JsonNode)new JsonObject
                    {
                        ["uri"] = rootUri,
                        ["name"] = Path.GetFileName(Path.TrimEndingDirectorySeparator(workspaceRoot!)),
                    },
                };
            }

            await SendRequestCoreAsync("initialize", initParams, TimeSpan.FromSeconds(15), cancellation).ConfigureAwait(false);
            await SendNotificationAsync("initialized", new JsonObject(), cancellation).ConfigureAwait(false);
            initialized = true;
            log($"Started preview/hot-reload backend (pid {started.Id}).");
        }
        catch
        {
            await StopLockedAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    private async Task<JsonElement> SendRequestCoreAsync(
        string method,
        JsonObject? parameters,
        TimeSpan timeout,
        CancellationToken cancellation)
    {
        int id = Interlocked.Increment(ref nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = tcs;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        cts.CancelAfter(timeout);
        using var reg = cts.Token.Register(() =>
        {
            if (pending.TryRemove(id, out var waiting))
                waiting.TrySetCanceled(cts.Token);
        });

        try
        {
            byte[] payload = SerializeMessage(id, method, parameters);
            await WriteFramedAsync(payload, cts.Token).ConfigureAwait(false);
            return await tcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            pending.TryRemove(id, out _);
            throw new TimeoutException(Text.L(
                $"Timed out waiting for AwAUI backend response to '{method}'.",
                $"等待 AwAUI 后端响应 '{method}' 超时。"));
        }
    }

    private async Task SendNotificationAsync(string method, JsonObject? parameters, CancellationToken cancellation)
    {
        byte[] payload = SerializeMessage(id: null, method, parameters);
        await WriteFramedAsync(payload, cancellation).ConfigureAwait(false);
    }

    private static byte[] SerializeMessage(int? id, string method, JsonObject? parameters)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            if (id is { } reqId)
                writer.WriteNumber("id", reqId);
            writer.WriteString("method", method);
            writer.WritePropertyName("params");
            if (parameters is null)
            {
                writer.WriteStartObject();
                writer.WriteEndObject();
            }
            else
            {
                parameters.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private async Task WriteFramedAsync(byte[] body, CancellationToken cancellation)
    {
        var proc = process;
        if (proc is null || proc.HasExited)
            throw new IOException("AwAUI preview backend is not running.");

        byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        await writeGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var stream = proc.StandardInput.BaseStream;
            await stream.WriteAsync(header, cancellation).ConfigureAwait(false);
            await stream.WriteAsync(body, cancellation).ConfigureAwait(false);
            await stream.FlushAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            writeGate.Release();
        }
    }

    private async Task ReadLoopAsync(Process proc)
    {
        var stream = proc.StandardOutput.BaseStream;
        var lineBytes = new List<byte>(64);
        var one = new byte[1];
        try
        {
            while (true)
            {
                int contentLength = await ReadContentLengthAsync(stream, lineBytes, one).ConfigureAwait(false);
                if (contentLength < 0)
                    break;

                byte[] body = new byte[contentLength];
                await stream.ReadExactlyAsync(body).ConfigureAwait(false);
                HandleMessage(body);
            }
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            initialized = false;
            FailPending(new IOException("AwAUI preview backend disconnected."));
        }
    }

    private static async Task<int> ReadContentLengthAsync(Stream stream, List<byte> lineBytes, byte[] one)
    {
        int contentLength = -1;
        while (true)
        {
            lineBytes.Clear();
            while (true)
            {
                int read = await stream.ReadAsync(one).ConfigureAwait(false);
                if (read == 0)
                    return -1;
                byte b = one[0];
                if (b == (byte)'\n')
                    break;
                if (b != (byte)'\r')
                    lineBytes.Add(b);
            }

            if (lineBytes.Count == 0)
            {
                if (contentLength >= 0)
                    return contentLength;
                continue;
            }

            string headerLine = Encoding.ASCII.GetString(CollectionsMarshal.AsSpan(lineBytes));
            const string prefix = "Content-Length:";
            if (headerLine.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(headerLine.AsSpan(prefix.Length).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
                parsed >= 0)
            {
                contentLength = parsed;
            }
        }
    }

    private void HandleMessage(byte[] utf8)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt32(out int id))
                return;
            if (!pending.TryRemove(id, out var tcs))
                return;

            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            {
                string msg = err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                    ? m.GetString() ?? "LSP request failed."
                    : "LSP request failed.";
                tcs.TrySetException(new InvalidOperationException(msg));
                return;
            }

            tcs.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : default);
        }
        catch (JsonException)
        {
        }
    }

    private void FailPending(Exception error)
    {
        foreach (var kv in pending)
        {
            if (pending.TryRemove(kv.Key, out var tcs))
                tcs.TrySetException(error);
        }
    }

    public async Task StopAsync()
    {
        await lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    private async Task StopLockedAsync()
    {
        initialized = false;
        var proc = process;
        process = null;
        if (proc is null)
            return;

        try
        {
            if (!proc.HasExited)
            {
                try
                {
                    proc.StandardInput.Close();
                }
                catch
                {
                }
                using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await proc.WaitForExitAsync(exitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        finally
        {
            proc.Dispose();
        }

        if (readerTask is { } reader)
        {
            readerTask = null;
            try { await reader.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
        }
        FailPending(new OperationCanceledException("AwAUI preview backend stopped."));
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
            return;
        disposed = true;
        await StopAsync().ConfigureAwait(false);
        lifecycleGate.Dispose();
        writeGate.Dispose();
    }
}
