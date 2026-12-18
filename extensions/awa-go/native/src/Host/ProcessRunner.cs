using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AwaGo;

/// <summary>Outcome of a finished child process (the parts of Node's <c>spawnSync</c> result the TS used).</summary>
/// <param name="Started">False when the executable could not be started (<c>proc.error</c> such as ENOENT).</param>
/// <param name="ExitCode">Exit code; null when the process did not start or was killed (Node's <c>status === null</c>).</param>
public sealed record ProcessResult(bool Started, int? ExitCode, string Stdout, string Stderr, bool TimedOut, string? Error)
{
    public bool Ok => Started && !TimedOut && ExitCode == 0;
}

/// <summary>
/// Runs child processes without a shell (<c>spawnSync</c> / <c>execFileSync</c> replacement). Arguments go through
/// <see cref="ProcessStartInfo.ArgumentList"/>; stdin is always redirected (written and closed, never inherited from
/// the protocol pipe); captured output is bounded; the whole process tree is killed on timeout or cancellation.
/// </summary>
public static class ProcessRunner
{
    /// <summary>Per-stream capture limit (Node's <c>spawnSync</c> default maxBuffer is 1 MiB; keep more, but bounded).</summary>
    public const int MaxCapturedChars = 8 * 1024 * 1024;

    private static readonly TimeSpan PipeDrainGrace = TimeSpan.FromSeconds(5);

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> args,
        string? cwd,
        TimeSpan timeout,
        IReadOnlyDictionary<string, string>? environment = null,
        string? input = null,
        CancellationToken cancellation = default)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        foreach (string a in args)
            psi.ArgumentList.Add(a);
        if (!string.IsNullOrEmpty(cwd))
            psi.WorkingDirectory = cwd;
        if (environment is not null)
        {
            foreach (var (key, value) in environment)
                psi.Environment[key] = value;
        }

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{fileName}'.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            return new ProcessResult(false, null, "", "", TimedOut: false, ex.Message);
        }

        using (process)
        {
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var stdoutTask = PumpAsync(process.StandardOutput, stdout);
            var stderrTask = PumpAsync(process.StandardError, stderr);

            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellation);
            bool killed = false;
            try
            {
                await WriteInputAsync(process.StandardInput, input, linked.Token).ConfigureAwait(false);
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                killed = true;
                Kill(process);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            try
            {
                // A detached grandchild may keep the pipes open after the child exited; do not wait for it forever.
                await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(PipeDrainGrace, CancellationToken.None).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Keep what was captured; disposing the process closes the pipes.
            }
            cancellation.ThrowIfCancellationRequested();
            bool timedOut = killed && timeoutCts.IsCancellationRequested;
            return new ProcessResult(
                Started: true,
                ExitCode: killed ? null : process.ExitCode,
                Snapshot(stdout),
                Snapshot(stderr),
                timedOut,
                timedOut ? $"spawnSync {fileName} ETIMEDOUT" : null);
        }
    }

    /// <summary><c>safeExecFirstLine</c>: first non-empty-trimmed line of stdout, or null on failure / non-zero exit.</summary>
    public static async Task<string?> ExecFirstLineAsync(string fileName, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellation)
    {
        var result = await RunAsync(fileName, args, cwd: null, timeout, cancellation: cancellation).ConfigureAwait(false);
        if (!result.Ok)
            return null;
        string trimmed = result.Stdout.Trim();
        int nl = trimmed.IndexOf('\n');
        string first = (nl < 0 ? trimmed : trimmed[..nl]).Trim();
        return first.Length > 0 ? first : null;
    }

    public static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }

    private static async Task WriteInputAsync(StreamWriter stdin, string? input, CancellationToken cancellation)
    {
        try
        {
            if (!string.IsNullOrEmpty(input))
            {
                await stdin.WriteAsync(input.AsMemory(), cancellation).ConfigureAwait(false);
                await stdin.FlushAsync(cancellation).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The child exited without reading its input (EPIPE); its exit code tells the story.
        }
        finally
        {
            try { stdin.Close(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }
    }

    private static async Task PumpAsync(StreamReader reader, StringBuilder sink)
    {
        var buffer = new char[8192];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                lock (sink)
                {
                    if (sink.Length < MaxCapturedChars)
                        sink.Append(buffer, 0, Math.Min(read, MaxCapturedChars - sink.Length));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Pipe closed by a killed or disposed process.
        }
    }

    private static string Snapshot(StringBuilder sink)
    {
        lock (sink) return sink.ToString();
    }
}
