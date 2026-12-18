using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AwaRust;

/// <summary>Result of a finished child process.</summary>
/// <param name="Started">False when the executable could not be started (<c>spawnSync</c>'s <c>proc.error</c>).</param>
/// <param name="ExitCode">Exit code, or <see langword="null"/> when the process did not exit by itself (timeout, start failure).</param>
public sealed record ProcessResult(bool Started, int? ExitCode, string Stdout, string Stderr, bool TimedOut, string? Error)
{
    public bool Ok => Started && !TimedOut && ExitCode == 0;
}

/// <summary>
/// Runs child processes without a shell (<c>spawnSync</c> / <c>execFileSync</c> replacement). Arguments go through
/// <see cref="ProcessStartInfo.ArgumentList"/>, output is captured as UTF-8 and bounded, stdin is always redirected
/// (the extension's own stdin carries the AwA.Code protocol and must never be inherited) and the whole process tree is
/// killed on timeout or cancellation.
/// </summary>
public static class ProcessRunner
{
    /// <summary>Per-stream capture limit (characters); the rest is drained and dropped.</summary>
    public const int MaxOutputChars = 10 * 1024 * 1024;

    private static readonly TimeSpan PipeDrainGrace = TimeSpan.FromSeconds(5);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> args,
        string? cwd,
        TimeSpan timeout,
        string? input = null,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };
        foreach (string a in args)
            psi.ArgumentList.Add(a);
        if (!string.IsNullOrEmpty(cwd))
            psi.WorkingDirectory = cwd;

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{fileName}'.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException or IOException)
        {
            return new ProcessResult(false, null, "", "", false, ex.Message);
        }

        using (process)
        {
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var stdoutTask = PumpAsync(process.StandardOutput, stdout);
            var stderrTask = PumpAsync(process.StandardError, stderr);
            var stdinTask = FeedAsync(process.StandardInput, input);

            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellation);
            bool killed = false;
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                killed = true;
                Kill(process);
                using var killWait = new CancellationTokenSource(PipeDrainGrace);
                try
                {
                    await process.WaitForExitAsync(killWait.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            // Grandchildren may keep the pipes open after the direct child exited: bound the drain.
            var drain = Task.WhenAll(stdoutTask, stderrTask, stdinTask);
            if (await Task.WhenAny(drain, Task.Delay(PipeDrainGrace, CancellationToken.None)).ConfigureAwait(false) != drain)
                Kill(process);
            cancellation.ThrowIfCancellationRequested();
            bool timedOut = killed && timeoutCts.IsCancellationRequested;
            int? exitCode = killed ? null : (process.HasExited ? process.ExitCode : null);
            string outText, errText;
            lock (stdout) outText = stdout.ToString();
            lock (stderr) errText = stderr.ToString();
            return new ProcessResult(true, exitCode, outText, errText, timedOut,
                timedOut ? $"spawnSync {fileName} ETIMEDOUT" : null);
        }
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

    private static async Task FeedAsync(StreamWriter stdin, string? input)
    {
        try
        {
            if (input is not null)
            {
                await stdin.WriteAsync(input).ConfigureAwait(false);
                await stdin.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The child exited without reading its input (broken pipe).
        }
        finally
        {
            try { stdin.Dispose(); }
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
                    if (sink.Length < MaxOutputChars)
                        sink.Append(buffer, 0, Math.Min(read, MaxOutputChars - sink.Length));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Pipe closed by a killed or disposed process.
        }
    }
}
