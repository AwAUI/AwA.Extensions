using System.Diagnostics;
using System.Text;

namespace AwaUiStudio.Tools;

public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;

    /// <summary>First non-empty line of stdout (version probes).</summary>
    public string FirstLine => Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
}

/// <summary>Runs a tool with an argument list (no shell), captures bounded output and kills the tree on timeout or cancel.</summary>
public static class ProcessRunner
{
    private const int MaxCapturedChars = 256 * 1024;
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(5);

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> args,
        string? workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellation,
        Action<string>? onLine = null)
    {
        var info = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        if (workingDirectory is not null && Directory.Exists(workingDirectory))
            info.WorkingDirectory = workingDirectory;
        // Keep CLI output plain and stable for parsing.
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        info.Environment["NO_COLOR"] = "1";

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var stdoutEof = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderrEof = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) stdoutEof.TrySetResult();
            else Append(stdout, e.Data, onLine);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) stderrEof.TrySetResult();
            else Append(stderr, e.Data, onLine);
        };
        process.Start();
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !cancellation.IsCancellationRequested;
            Kill(process);
            using var killWait = new CancellationTokenSource(DrainGrace);
            try
            {
                await process.WaitForExitAsync(killWait.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            cancellation.ThrowIfCancellationRequested();
        }

        // Flush the asynchronous readers with a bounded grace period so detached grandchildren cannot hang forever.
        var drain = Task.WhenAll(stdoutEof.Task, stderrEof.Task);
        if (await Task.WhenAny(drain, Task.Delay(DrainGrace, CancellationToken.None)).ConfigureAwait(false) != drain)
        {
            Kill(process);
            try { process.CancelOutputRead(); } catch (InvalidOperationException) { }
            try { process.CancelErrorRead(); } catch (InvalidOperationException) { }
        }
        int exitCode = timedOut ? -1 : (process.HasExited ? process.ExitCode : -1);
        lock (stdout)
        lock (stderr)
            return new ProcessResult(exitCode, stdout.ToString(), stderr.ToString(), timedOut);
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
    }

    private static void Append(StringBuilder sb, string? line, Action<string>? onLine)
    {
        if (line is null)
            return;
        lock (sb)
        {
            if (sb.Length < MaxCapturedChars)
                sb.Append(line).Append('\n');
        }
        onLine?.Invoke(line);
    }
}
