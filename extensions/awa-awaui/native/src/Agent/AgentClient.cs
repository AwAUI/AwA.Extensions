using System.IO.Pipes;

namespace AwaUiStudio.Agent;

/// <summary>Sends one request to a window and returns its reply.</summary>
public interface IAgentTransport
{
    Task<AgentReply> QueryAsync(AgentWindow window, AgentRequest request, CancellationToken cancellation);
}

/// <summary>
/// The AwAUI agent pipe: connect (2 s), write a 4-byte native-endian length plus the UTF-8 JSON request, then read the
/// bare JSON reply until the server closes the connection.
/// </summary>
public sealed class NamedPipeAgentTransport : IAgentTransport
{
    public const int ConnectTimeoutMs = 2000;
    /// <summary>Replies carry at most 256 nodes plus an optional PNG; anything larger is not a debug reply.</summary>
    public const int MaxReplyBytes = 64 * 1024 * 1024;

    public static NamedPipeAgentTransport Instance { get; } = new();

    public async Task<AgentReply> QueryAsync(AgentWindow window, AgentRequest request, CancellationToken cancellation)
    {
        byte[] body = request.ToUtf8();
        if (body.Length > AgentRequest.MaxBytes)
            throw new ArgumentException("Debug request is larger than 8 KiB (selector too long).", nameof(request));

        await using var pipe = new NamedPipeClientStream(".", window.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(ConnectTimeoutMs, cancellation).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(Text.L(
                $"Timed out connecting to AwAUI window (pid {window.Pid}). The window may have exited or become unresponsive.",
                $"连接 AwAUI 窗口超时（pid {window.Pid}），窗口可能已退出或无响应。"));
        }
        await pipe.WriteAsync(BitConverter.GetBytes(body.Length), cancellation).ConfigureAwait(false);
        await pipe.WriteAsync(body, cancellation).ConfigureAwait(false);
        await pipe.FlushAsync(cancellation).ConfigureAwait(false);

        using var reply = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await pipe.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
        {
            if (reply.Length + read > MaxReplyBytes)
                throw new IOException("Debug reply is too large.");
            reply.Write(buffer, 0, read);
        }
        if (reply.Length == 0)
            throw new IOException("Empty debug reply.");
        return AgentReply.Parse(reply.GetBuffer().AsSpan(0, (int)reply.Length));
    }
}

/// <summary>A reply with <see cref="AgentReply.Error"/> set.</summary>
public sealed class AgentException(string message, string? code) : InvalidOperationException(message)
{
    public string? Code { get; } = code;
}

/// <summary>Outcome of waiting for a hot-reloaded frame.</summary>
public sealed record VerifyResult(bool Verified, int Revision, long Frame, TimeSpan Elapsed, string? Error);

/// <summary>Request helpers on top of <see cref="IAgentTransport"/>, polling while the window reports <c>pending</c>.</summary>
public sealed class AgentClient(IAgentTransport transport, TimeProvider? time = null)
{
    /// <summary>The CLI's poll interval while a frame is pending.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(120);

    private readonly TimeProvider time = time ?? TimeProvider.System;

    public IAgentTransport Transport => transport;

    /// <summary>Sends <paramref name="request"/> until the reply is no longer pending; throws on errors and timeouts.</summary>
    public async Task<AgentReply> RequestAsync(AgentWindow window, AgentRequest request, TimeSpan timeout, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var reply = await transport.QueryAsync(window, request, deadline.Token).ConfigureAwait(false);
                if (reply.Error is not null)
                    throw new AgentException(reply.Error, reply.ErrorCode);
                if (!reply.Pending)
                    return reply;
                await Task.Delay(PollInterval, time, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException(Text.L(
                "No confirmed frame before the timeout. Check the session log; do not assume the edit was applied.",
                "超时前没有确认到新帧。请查看会话日志，不要假定修改已生效。"));
        }
    }

    public Task<AgentReply> StatusAsync(AgentWindow window, TimeSpan timeout, CancellationToken cancellation) =>
        RequestAsync(window, new AgentRequest("status"), timeout, cancellation);

    /// <summary>
    /// Waits for a frame rendered after a hot reload newer than <paramref name="sinceRevision"/> (the window's
    /// revision before the edit). Never throws for timeouts or transport failures; the result says what happened.
    /// </summary>
    public async Task<VerifyResult> VerifyAsync(AgentWindow window, int sinceRevision, TimeSpan timeout, CancellationToken cancellation)
    {
        long started = time.GetTimestamp();
        try
        {
            var reply = await RequestAsync(window, new AgentRequest("verify", Since: sinceRevision), timeout, cancellation).ConfigureAwait(false);
            return new VerifyResult(true, reply.Revision, reply.Frame, time.GetElapsedTime(started), null);
        }
        catch (Exception ex) when (ex is TimeoutException or AgentException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new VerifyResult(false, sinceRevision, 0, time.GetElapsedTime(started), ex.Message);
        }
    }
}
