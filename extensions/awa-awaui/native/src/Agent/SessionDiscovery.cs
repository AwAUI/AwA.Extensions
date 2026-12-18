using System.Diagnostics;

namespace AwaUiStudio.Agent;

/// <summary>A window marker found in the debug directory.</summary>
public sealed record AgentSession(AgentWindow Window, string MarkerPath, string LogPath, bool Alive, bool InWorkspace, DateTime StartedUtc);

/// <summary>
/// Reads <c>awaui dev --agent</c> markers with the same validation as <c>awaui debug</c> (GUID ids, marker name matches
/// the id, the run log exists, absolute project path, live process) and removes markers left by exited processes.
/// </summary>
public sealed class SessionDiscovery(string directory, Func<int, DateTime, bool>? isAlive = null)
{
    private readonly Func<int, DateTime, bool> isAlive = isAlive ?? IsProcessAlive;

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
                bool alive = File.Exists(log) && isAlive(window.Pid, started);
                sessions.Add(new AgentSession(window, marker, log, alive, IsInWorkspace(window, workspaceRoots), started));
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
            if (session.Alive)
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
    /// The process exists and started no later than its marker was written (a recycled pid that started afterwards
    /// belongs to another program).
    /// </summary>
    public static bool IsProcessAlive(int pid, DateTime markerWrittenUtc)
    {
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
}
