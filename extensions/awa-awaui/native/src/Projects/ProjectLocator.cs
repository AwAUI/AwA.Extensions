using System.Text.RegularExpressions;

namespace AwaUiStudio.Projects;

/// <summary>An AwAUI application project in the workspace.</summary>
public sealed record AwaUiProject(string ProjectPath, string? AwaUiVersion, bool HasMarkup)
{
    public string Name => Path.GetFileNameWithoutExtension(ProjectPath);
    public string Directory => Path.GetDirectoryName(ProjectPath) ?? ProjectPath;
}

/// <summary>
/// Finds runnable AwAUI projects: <c>*.csproj</c> files that reference an AwAUI package or project, preferring
/// ones with <c>.awaui</c> markup or an <c>awaui.json</c> next to them.
/// </summary>
public static partial class ProjectLocator
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", ".git", ".vs", ".idea", "artifacts", "packages", "TestResults",
    };

    public const int MaxDepth = 6;
    public const int MaxProjects = 200;

    [GeneratedRegex(@"<PackageReference\s+Include\s*=\s*""(AwAUI(?:\.[A-Za-z0-9]+)*)""(?:[^>]*?Version\s*=\s*""([^""]+)"")?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PackageReference();

    [GeneratedRegex(@"<ProjectReference\s+Include\s*=\s*""[^""]*AwAUI[^""]*\.csproj""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectReference();

    [GeneratedRegex(@"Sdk\s*=\s*""AwAUI[^""]*""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AwaUiSdk();

    /// <summary>
    /// AwAUI projects under <paramref name="roots"/>, runnable apps first (markup or <c>awaui.json</c>), then by path.
    /// Test projects (<c>*.Tests.csproj</c>) are skipped.
    /// </summary>
    public static IReadOnlyList<AwaUiProject> Find(IEnumerable<string> roots, CancellationToken cancellation = default)
    {
        var projects = new List<AwaUiProject>();
        foreach (var root in roots)
        {
            Walk(root, 0, projects, cancellation);
            if (projects.Count >= MaxProjects)
                break;
        }
        return [.. projects
            .DistinctBy(static p => p.ProjectPath, StringComparer.Ordinal)
            .OrderByDescending(static p => p.HasMarkup)
            .ThenBy(static p => p.ProjectPath, StringComparer.OrdinalIgnoreCase)];
    }

    private static void Walk(string dir, int depth, List<AwaUiProject> projects, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (depth > MaxDepth || projects.Count >= MaxProjects)
            return;
        try
        {
            foreach (var csproj in Directory.EnumerateFiles(dir, "*.csproj"))
            {
                if (Path.GetFileNameWithoutExtension(csproj).EndsWith(".Tests", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (Inspect(csproj) is { } project)
                    projects.Add(project);
            }
            foreach (var child in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(child);
                if (name.StartsWith('.') || SkippedDirectories.Contains(name))
                    continue;
                Walk(child, depth + 1, projects, cancellation);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The project at <paramref name="csproj"/> when it references AwAUI.</summary>
    public static AwaUiProject? Inspect(string csproj)
    {
        string text;
        try
        {
            text = File.ReadAllText(csproj);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        string? version = null;
        bool references = false;
        foreach (Match match in PackageReference().Matches(text))
        {
            references = true;
            if (match.Groups[2].Success && (version is null || match.Groups[1].Value.Equals("AwAUI", StringComparison.OrdinalIgnoreCase)))
                version = match.Groups[2].Value;
        }
        references |= ProjectReference().IsMatch(text) || AwaUiSdk().IsMatch(text);
        if (!references)
            return null;
        var directory = Path.GetDirectoryName(csproj)!;
        return new AwaUiProject(csproj, version, File.Exists(Path.Combine(directory, "awaui.json")) || ContainsMarkup(directory));
    }

    private static bool ContainsMarkup(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.awaui", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = 4,
                IgnoreInaccessible = true,
            }).Any(static f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                               !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The project owning <paramref name="file"/>: the nearest directory above it with a <c>*.csproj</c>.</summary>
    public static string? OwningProject(string file)
    {
        for (var dir = Path.GetDirectoryName(file); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            try
            {
                var csproj = Directory.EnumerateFiles(dir, "*.csproj").FirstOrDefault();
                if (csproj is not null)
                    return csproj;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        return null;
    }
}
