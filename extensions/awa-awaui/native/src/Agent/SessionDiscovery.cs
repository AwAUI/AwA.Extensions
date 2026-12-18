using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AwaUiStudio.Agent;

/// <summary>A window marker found in the debug directory.</summary>
public sealed record AgentSession(AgentWindow Window, string MarkerPath, string LogPath, bool Alive, bool InWorkspace, DateTime StartedUtc)
{
    /// <summary>Whether the owning OS process is still running (false for exited, recycled, or zombie processes).</summary>
    public bool ProcessAlive { get; init; } = Alive;
}

/// <summary>
/// Reads <c>awaui dev --agent</c> markers with the same validation as <c>awaui debug</c> (GUID ids, marker name matches
/// the id, the run log exists, absolute project path, live non-zombie process, reachable debug pipe) and removes markers
/// left by exited processes.
/// </summary>
public sealed class SessionDiscovery(
    string directory,
    Func<int, DateTime, bool>? isAlive = null,
    Func<AgentWindow, bool>? isPipeAvailable = null)
{
    private const int MacProcPidTBsdInfo = 3;
    private const int MacProcBsdInfoSize = 136;
    private const uint MacProcStatusZombie = 5;
    private const int UnixEsrch = 3;

    private readonly Func<int, DateTime, bool> isAlive = isAlive ?? IsProcessAlive;
    // When callers inject a custom liveness delegate (unit tests), skip the OS pipe probe unless explicitly provided.
    private readonly Func<AgentWindow, bool> isPipeAvailable = isPipeAvailable ?? (isAlive is null ? IsPipeAvailable : static _ => true);

    public string Directory => directory;

    /// <summary>Every well-formed marker, live or stale, newest first.</summary>
    public IReadOnlyList<AgentSession> Scan(IReadOnlyList<string> workspaceRoots)
    {
        var sessions = new List<AgentSession>();
        if (!System.IO.Directory.Exists(directory))
            return sessions;

        IEnumerable<string> markers;
        try
        {
            markers = System.IO.Directory.EnumerateFiles(directory, "*.json").ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return sessions;
        }

        foreach (var marker in markers)
        {
            try
            {
                var window = AgentWindow.Parse(File.ReadAllText(marker));
                if (window is null || !string.Equals(Path.Combine(directory, window.Id + ".json"), marker, StringComparison.Ordinal))
                    continue;
                var log = Path.Combine(directory, window.Run + ".log");
                var started = File.GetLastWriteTimeUtc(marker);
                bool logExists = File.Exists(log);
                bool processAlive = logExists && isAlive(window.Pid, started);
                bool alive = processAlive && isPipeAvailable(window);
                sessions.Add(new AgentSession(window, marker, log, alive, IsInWorkspace(window, workspaceRoots), started)
                {
                    ProcessAlive = processAlive,
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A marker being written or removed concurrently; the next scan sees its final state.
            }
        }
        sessions.Sort(static (a, b) => b.StartedUtc.CompareTo(a.StartedUtc));
        return sessions;
    }

    /// <summary>Live windows whose project belongs to the workspace.</summary>
    public IReadOnlyList<AgentSession> LiveInWorkspace(IReadOnlyList<string> workspaceRoots) =>
        [.. Scan(workspaceRoots).Where(static s => s.Alive && s.InWorkspace)];

    /// <summary>Deletes the markers of exited windows (never logs or anything else); returns how many were removed.</summary>
    public int CleanStale(IEnumerable<AgentSession> sessions)
    {
        int removed = 0;
        foreach (var session in sessions)
        {
            // Keep markers whose process is still alive (e.g. a different TMPDIR) so we never delete an active window's marker.
            if (session.Alive || session.ProcessAlive)
                continue;
            try
            {
                File.Delete(session.MarkerPath);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return removed;
    }

    /// <summary>
    /// Same scope rule as the CLI without <c>--project</c>: the project folder is inside a workspace root or contains it.
    /// </summary>
    public static bool IsInWorkspace(AgentWindow window, IReadOnlyList<string> workspaceRoots)
    {
        string folder = Path.TrimEndingDirectorySeparator(window.ProjectDirectory);
        foreach (var root in workspaceRoots)
        {
            string scope = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (IsUnder(folder, scope) || IsUnder(scope, folder))
                return true;
        }
        return false;
    }

    private static bool IsUnder(string dir, string parent)
    {
        string relative = Path.GetRelativePath(parent, dir);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>
    /// Checks whether the debug pipe socket exists in this process's pipe namespace (on Unix, .NET binds
    /// <see cref="System.IO.Pipes.NamedPipeServerStream"/> to <c>CoreFxPipe_&lt;name&gt;</c> in <see cref="Path.GetTempPath"/>).
    /// </summary>
    public static bool IsPipeAvailable(AgentWindow window) =>
        OperatingSystem.IsWindows() || Path.Exists(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + window.PipeName));

    /// <summary>
    /// The process exists, is not a zombie (<c>Z</c> / <c>&lt;defunct&gt;</c>), and started no later than its marker was
    /// written (a recycled pid that started afterwards belongs to another program).
    /// </summary>
    public static bool IsProcessAlive(int pid, DateTime markerWrittenUtc)
    {
        if (pid <= 0)
            return false;

        if (OperatingSystem.IsMacOS() && IsMacZombieOrMissing(pid))
            return false;

        if (OperatingSystem.IsLinux() && IsLinuxZombieOrMissing(pid))
            return false;

        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited)
                return false;
            try
            {
                return process.StartTime.ToUniversalTime() <= markerWrittenUtc.AddSeconds(5);
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
                return true; // Start time unavailable: trust the pid like the CLI does.
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsMacZombieOrMissing(int pid)
    {
        int written = MacProcPidInfo(pid, MacProcPidTBsdInfo, 0, out MacProcBsdInfo info, MacProcBsdInfoSize);
        if (written >= 8)
            return info.Status == MacProcStatusZombie;
        return Marshal.GetLastPInvokeError() == UnixEsrch;
    }

    private static bool IsLinuxZombieOrMissing(int pid)
    {
        try
        {
            return IsLinuxZombieStat(File.ReadAllText($"/proc/{pid}/stat"));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Parses a Linux <c>/proc/&lt;pid&gt;/stat</c> line; returns true when the state is zombie/dead (<c>Z</c>/<c>X</c>).</summary>
    internal static bool IsLinuxZombieStat(string statText)
    {
        int rparen = statText.LastIndexOf(')');
        if (rparen < 0)
            return false;
        int i = rparen + 1;
        while (i < statText.Length && statText[i] == ' ')
            i++;
        return i < statText.Length && statText[i] is 'Z' or 'X' or 'x';
    }

    [StructLayout(LayoutKind.Explicit, Size = MacProcBsdInfoSize)]
    private struct MacProcBsdInfo
    {
        [FieldOffset(0)]
        public uint Flags;
        [FieldOffset(4)]
        public uint Status;
    }

    [DllImport("/usr/lib/libproc.dylib", EntryPoint = "proc_pidinfo", SetLastError = true)]
    private static extern int MacProcPidInfo(int pid, int flavor, ulong arg, out MacProcBsdInfo buffer, int bufferSize);
}
