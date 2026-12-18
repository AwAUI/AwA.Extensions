namespace AwaRust;

/// <summary>Node <c>path.resolve</c> / <c>dirname</c> / <c>relative</c> equivalents.</summary>
public static class PathUtil
{
    /// <summary><c>path.resolve(p)</c>: absolute, normalized, without a trailing separator (except at the root).</summary>
    public static string Resolve(string path) => TrimTrailingSeparators(Path.GetFullPath(path));

    /// <summary><c>path.dirname(p)</c>: the root stays the root, a bare name yields <c>.</c>.</summary>
    public static string Dirname(string path)
    {
        string trimmed = TrimTrailingSeparators(path);
        string? dir = Path.GetDirectoryName(trimmed);
        if (dir is null) return trimmed;
        return dir.Length == 0 ? "." : dir;
    }

    /// <summary><c>path.relative(from, to)</c>: empty when both resolve to the same path.</summary>
    public static string Relative(string from, string to)
    {
        string rel = Path.GetRelativePath(Resolve(from), Resolve(to));
        return rel == "." ? "" : rel;
    }

    private static string TrimTrailingSeparators(string path)
    {
        string root = Path.GetPathRoot(path) ?? "";
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length < root.Length ? root : trimmed;
    }
}
