using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AwaTypeScript;

/// <summary>Result of a finished child process.</summary>
public sealed record ProcessResult(bool Ok, int ExitCode, string Stdout, string Stderr, bool TimedOut);

/// <summary>
/// Runs child processes without a shell (the <c>spawnSync</c> / <c>execFileSync</c> replacement). Bare executable
/// names are resolved through absolute <c>PATH</c> entries only; stdin is closed (the extension's stdin carries the
/// AwA.Code protocol), each stream is captured up to <see cref="MaxOutputChars"/> (Node's 1 MiB <c>maxBuffer</c>) and
/// the whole process tree is killed on timeout or cancellation.
/// </summary>
public static class ProcessRunner
{
    public const int MaxOutputChars = 1024 * 1024;

    private static readonly SearchValues<char> WindowsBatchMetacharacters =
        SearchValues.Create("&|<>^%!\r\n");

    public static bool IsWindowsBatchFile(string path) =>
        path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    internal static string? ValidateBatchInvocation(string resolvedExecutable, IReadOnlyList<string> args, bool isWindows)
    {
        if (!isWindows || !IsWindowsBatchFile(resolvedExecutable))
            return null;
        foreach (string arg in args)
        {
            if (arg.AsSpan().ContainsAny(WindowsBatchMetacharacters))
                return $"Refused to pass cmd.exe shell metacharacters to Windows batch file '{Path.GetFileName(resolvedExecutable)}'.";
        }
        return null;
    }

    public static async Task<ProcessResult> RunAsync(
        string executable,
        IReadOnlyList<string> args,
        string? cwd,
        TimeSpan timeout,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string? resolved = ToolPaths.ResolveExecutable(executable);
        if (resolved is null)
            return new ProcessResult(false, 1, "", $"spawnSync {executable} ENOENT", TimedOut: false);
        if (ValidateBatchInvocation(resolved, args, ToolPaths.IsWindows) is { } batchError)
            return new ProcessResult(false, 1, "", batchError, TimedOut: false);
        if (!string.IsNullOrEmpty(cwd) && !Directory.Exists(cwd))
            return new ProcessResult(false, 1, "", $"spawnSync {executable} ENOENT (cwd '{cwd}' does not exist)", TimedOut: false);

        var psi = new ProcessStartInfo(resolved)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in args)
            psi.ArgumentList.Add(a);
        if (!string.IsNullOrEmpty(cwd))
            psi.WorkingDirectory = cwd;

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{executable}'.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            return new ProcessResult(false, 1, "", ex.Message, TimedOut: false);
        }

        using (process)
        {
            try { process.StandardInput.Close(); }
            catch (IOException) { }

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var stdoutTask = PumpAsync(process.StandardOutput, stdout);
            var stderrTask = PumpAsync(process.StandardError, stderr);

            using var timeoutCts = new CancellationTokenSource(timeout);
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
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            // Grandchildren may keep the pipes open after the direct child exited: bound the drain.
            var drain = Task.WhenAll(stdoutTask, stderrTask);
            if (await Task.WhenAny(drain, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None)).ConfigureAwait(false) != drain)
                Kill(process);
            cancellation.ThrowIfCancellationRequested();

            // spawnSync reports a null status (→ exit code 1) when the child was killed.
            int exitCode = timedOut ? 1 : (process.HasExited ? process.ExitCode : 1);
            string err;
            lock (stderr) err = stderr.ToString();
            string outText;
            lock (stdout) outText = stdout.ToString();
            if (timedOut)
                err = err.Length > 0 ? err : $"spawnSync {executable} ETIMEDOUT";
            return new ProcessResult(!timedOut && exitCode == 0, exitCode, outText, err, timedOut);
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
            // Pipe closed by a killed process.
        }
    }
}

/// <summary>Executable lookup shared by tool detection and process launches (TS <c>searchPath</c> / <c>exeNames</c>).</summary>
public static class ToolPaths
{
    public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    /// <summary><c>exeNames(base)</c>: <c>.exe</c>, <c>.cmd</c> then the bare name on Windows.</summary>
    public static IReadOnlyList<string> ExeNames(string baseName) =>
        IsWindows ? [$"{baseName}.exe", $"{baseName}.cmd", baseName] : [baseName];

    public static bool IsFile(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>searchPath(names)</c>: the first existing file in the <c>PATH</c> directories. Relative <c>PATH</c> entries are
    /// skipped so a tool is never resolved against the current directory.
    /// </summary>
    public static string? SearchPath(IReadOnlyList<string> executableNames)
    {
        string rawPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in rawPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Path.IsPathFullyQualified(dir))
                continue;
            foreach (string name in executableNames)
            {
                string candidate = Path.Join(dir, name);
                if (IsFile(candidate))
                    return candidate;
            }
        }
        return null;
    }

    /// <summary>
    /// The absolute path to launch for <paramref name="executable"/>: absolute paths as is, bare names through
    /// <see cref="SearchPath"/>, relative paths never (null).
    /// </summary>
    public static string? ResolveExecutable(string executable)
    {
        if (string.IsNullOrWhiteSpace(executable))
            return null;
        if (Path.IsPathFullyQualified(executable))
            return IsFile(executable) ? executable : null;
        if (executable.Contains('/') || executable.Contains('\\'))
            return null;
        return SearchPath(ExeNames(executable));
    }
}
