using System.Diagnostics;
using System.Text;

namespace AwaCSharp;

/// <summary>Result of a finished child process (port of the <c>execFile</c> result shape).</summary>
public sealed record ProcessResult(bool Ok, int ExitCode, string Stdout, string Stderr, bool TimedOut)
{
    public string CombinedOutput => $"{Stdout}\n{Stderr}".Trim();
}

/// <summary>
/// Runs child processes without a shell (<c>execFile</c> / <c>execFileSync</c> replacement). Output is captured
/// as UTF-8; the process tree is killed on timeout or cancellation so no child outlives its command.
/// </summary>
public static class ProcessRunner
{
    public const int DefaultMaxOutputChars = 10 * 1024 * 1024;
    private static readonly TimeSpan PipeDrainGrace = TimeSpan.FromSeconds(5);

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> args,
        string? cwd = null,
        TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        CancellationToken cancellation = default,
        Action<string>? onOutput = null)
    {
        var psi = CreateStartInfo(fileName, args, cwd, environment);
        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{fileName}'.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException)
        {
            return new ProcessResult(false, -1, "", ex.Message, TimedOut: false);
        }

        using (process)
        {
            CloseStandardInput(process);
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var stdoutTask = PumpAsync(process.StandardOutput, stdout, onOutput);
            var stderrTask = PumpAsync(process.StandardError, stderr, onOutput);

            using var timeoutCts = timeout is { } t ? new CancellationTokenSource(t) : new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellation);
            bool timedOut = false;
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                timedOut = timeoutCts.IsCancellationRequested && !cancellation.IsCancellationRequested;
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

            // Detached grandchildren may keep stdout/stderr open after the direct child exits: bound the drain.
            var drain = Task.WhenAll(stdoutTask, stderrTask);
            if (await Task.WhenAny(drain, Task.Delay(PipeDrainGrace, CancellationToken.None)).ConfigureAwait(false) != drain)
                Kill(process);
            int exitCode = process.HasExited ? process.ExitCode : -1;
            cancellation.ThrowIfCancellationRequested();
            string outText, errText;
            lock (stdout) outText = stdout.ToString();
            lock (stderr) errText = stderr.ToString();
            return new ProcessResult(!timedOut && exitCode == 0, exitCode, outText, errText, timedOut);
        }
    }

    /// <summary>Synchronous variant for short probes (tool version checks).</summary>
    public static ProcessResult Run(string fileName, IReadOnlyList<string> args, string? cwd = null, TimeSpan? timeout = null) =>
        Task.Run(() => RunAsync(fileName, args, cwd, timeout ?? TimeSpan.FromSeconds(8))).GetAwaiter().GetResult();

    /// <summary>Starts a long-running process (e.g. <c>dotnet watch</c>) whose output is streamed to the callbacks.</summary>
    public static Process? Start(
        string fileName,
        IReadOnlyList<string> args,
        string? cwd,
        Action<string>? onOutput,
        Action<string>? onError,
        Action<int>? onExit,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        var psi = CreateStartInfo(fileName, args, cwd, environment);
        try
        {
            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => { if (e.Data is { } line) onOutput?.Invoke(line); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) onError?.Invoke(line); };
            process.Exited += (_, _) =>
            {
                int code;
                try { code = process.ExitCode; } catch (InvalidOperationException) { code = -1; }
                onExit?.Invoke(code);
            };
            if (!process.Start())
                return null;
            CloseStandardInput(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return process;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException)
        {
            onError?.Invoke(ex.Message);
            return null;
        }
    }

    /// <summary>Gives the child an immediately closed stdin (EOF) so interactive prompts fail instead of hanging.</summary>
    private static void CloseStandardInput(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // The child already exited.
        }
    }

    public static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }

    private static ProcessStartInfo CreateStartInfo(
        string fileName,
        IReadOnlyList<string> args,
        string? cwd,
        IReadOnlyDictionary<string, string?>? environment)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            // Never inherit the host's stdin: it carries the AwA.Code protocol, and a child reading it would steal frames.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        if (!string.IsNullOrEmpty(cwd) && Directory.Exists(cwd))
            psi.WorkingDirectory = cwd;
        // Keep dotnet CLI output stable and machine-readable.
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        psi.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                if (value is null) psi.Environment.Remove(key);
                else psi.Environment[key] = value;
            }
        }
        return psi;
    }

    private static async Task PumpAsync(StreamReader reader, StringBuilder sink, Action<string>? onOutput)
    {
        var buffer = new char[8192];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                lock (sink)
                {
                    if (sink.Length < DefaultMaxOutputChars)
                        sink.Append(buffer, 0, Math.Min(read, DefaultMaxOutputChars - sink.Length));
                }
                onOutput?.Invoke(new string(buffer, 0, read));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Pipe closed by a killed or disposed process.
        }
    }
}
