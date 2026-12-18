using System.Buffers;
using System.Diagnostics;
using System.Text;

namespace AwaPython;

/// <summary>Result of a finished child process (the <c>execFileSync</c> / <c>spawnSync</c> result shape).</summary>
public sealed record ProcessResult(bool Ok, int ExitCode, string Stdout, string Stderr, bool TimedOut, string? StartError = null)
{
    /// <summary>True when the process could not be started at all (the <c>ENOENT</c> case of <c>spawnSync</c>).</summary>
    public bool FailedToStart => StartError is not null;
}

/// <summary>
/// Runs child processes without a shell (replacement for <c>execFileSync</c> / <c>spawnSync</c>). Arguments go through
/// <see cref="ProcessStartInfo.ArgumentList"/>, stdin is closed (the extension's own stdin is the protocol pipe),
/// captured output is bounded, and the whole process tree is killed on timeout or cancellation.
/// </summary>
public static class ProcessRunner
{
    public const int DefaultMaxOutputChars = 8 * 1024 * 1024;

    private static readonly SearchValues<char> WindowsBatchMetacharacters =
        SearchValues.Create("&|<>^%!\r\n");

    public static bool IsWindowsBatchFile(string path) =>
        path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    internal static string? ValidateBatchInvocation(string fileName, IReadOnlyList<string> args, bool isWindows)
    {
        if (!isWindows || !IsWindowsBatchFile(fileName))
            return null;
        foreach (string arg in args)
        {
            if (arg.AsSpan().ContainsAny(WindowsBatchMetacharacters))
                return $"Refused to pass cmd.exe shell metacharacters to Windows batch file '{Path.GetFileName(fileName)}'.";
        }
        return null;
    }

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> args,
        string? cwd = null,
        TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (ValidateBatchInvocation(fileName, args, OperatingSystem.IsWindows()) is { } batchError)
            return new ProcessResult(false, -1, "", batchError, TimedOut: false, StartError: batchError);
        var psi = CreateStartInfo(fileName, args, cwd, environment);
        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{fileName}'.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            return new ProcessResult(false, -1, "", "", TimedOut: false, StartError: ex.Message);
        }

        using (process)
        {
            try { process.StandardInput.Close(); }
            catch (IOException) { }

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var stdoutTask = PumpAsync(process.StandardOutput, stdout);
            var stderrTask = PumpAsync(process.StandardError, stderr);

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
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            // Grandchildren may keep the pipes open after the direct child exited; do not wait on them forever.
            var pumps = Task.WhenAll(stdoutTask, stderrTask);
            if (await Task.WhenAny(pumps, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None)).ConfigureAwait(false) != pumps)
            {
                Kill(process);
            }

            int exitCode = process.HasExited ? process.ExitCode : -1;
            cancellation.ThrowIfCancellationRequested();
            string outText, errText;
            lock (stdout) outText = stdout.ToString();
            lock (stderr) errText = stderr.ToString();
            return new ProcessResult(!timedOut && exitCode == 0, exitCode, outText, errText, timedOut);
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

    /// <summary>
    /// Resolves the executable to launch without ever resolving a relative path against the process working directory:
    /// rooted paths are used as-is, bare command names are looked up on <c>PATH</c>, anything else is rejected (null).
    /// </summary>
    public static string? ResolveExecutable(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;
        string trimmed = command.Trim();
        if (Path.IsPathFullyQualified(trimmed))
            return trimmed;
        if (trimmed.Contains('/') || trimmed.Contains('\\'))
            return null;

        string[] names = OperatingSystem.IsWindows() && !Path.HasExtension(trimmed)
            ? [trimmed + ".exe", trimmed + ".cmd", trimmed + ".bat", trimmed]
            : [trimmed];
        return SearchPath(names);
    }

    /// <summary>First <c>PATH</c> entry containing one of <paramref name="executableNames"/> (TS <c>searchPath</c>).</summary>
    public static string? SearchPath(IReadOnlyList<string> executableNames)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (dir.Length == 0 || !Path.IsPathFullyQualified(dir))
                continue;
            foreach (var name in executableNames)
            {
                string candidate = Path.Join(dir, name);
                if (FileSystem.IsFile(candidate))
                    return candidate;
            }
        }
        return null;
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
                    if (sink.Length < DefaultMaxOutputChars)
                        sink.Append(buffer, 0, Math.Min(read, DefaultMaxOutputChars - sink.Length));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Pipe closed by a killed or disposed process.
        }
    }
}

/// <summary>Node <c>fs</c> helpers used by the detectors (<c>existsSync(p) &amp;&amp; statSync(p).isFile()</c> …).</summary>
public static class FileSystem
{
    public static bool IsFile(string path)
    {
        try { return !string.IsNullOrEmpty(path) && File.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    public static bool IsDir(string path)
    {
        try { return !string.IsNullOrEmpty(path) && Directory.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary><c>path.resolve(p)</c> for paths that are already absolute (also normalizes <c>..</c> and separators).</summary>
    public static string Resolve(string path) => Path.GetFullPath(path);

    /// <summary>
    /// <c>path.resolve(baseDir, p)</c>: relative paths are resolved against <paramref name="baseDir"/> (a workspace root),
    /// never against the host's working directory.
    /// </summary>
    public static string ResolveAgainst(string baseDir, string path) =>
        Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Join(baseDir, path));

    /// <summary><c>readFileSync(p, 'utf8')</c>; null when unreadable.</summary>
    public static string? TryReadText(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }
}
