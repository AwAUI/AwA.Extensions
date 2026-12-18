using System.Text.RegularExpressions;

namespace AwaUiStudio.Projects;

/// <summary>Choices of the new-project wizard, turned into <c>awaui new</c> arguments.</summary>
public sealed partial record NewProjectOptions(string Name, string OutputDirectory)
{
    public static readonly IReadOnlyList<string> Templates = ["awaui-app", "awaui-cross"];
    public static readonly IReadOnlyList<string> UiStacks = ["shadcn", "arc", "fluent"];
    public static readonly IReadOnlyList<string> Platforms = ["desktop", "browser", "ios", "android", "harmony"];
    public static readonly IReadOnlyList<string> Frameworks = ["net11.0", "net10.0"];

    public string Template { get; init; } = "awaui-app";
    /// <summary><see langword="null"/>: the template's default stack.</summary>
    public string? Ui { get; init; }
    /// <summary>Cross-platform template only; empty means the template default.</summary>
    public IReadOnlyList<string> TargetPlatforms { get; init; } = [];
    public bool Mvvm { get; init; }
    public bool Tests { get; init; } = true;
    public bool DevTools { get; init; } = true;
    public string? Framework { get; init; }
    public string? BundleId { get; init; }

    public string ProjectDirectory => Path.Combine(OutputDirectory, Name);

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectNamePattern();

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9_]*(\.[a-zA-Z][a-zA-Z0-9_]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex BundleIdPattern();

    /// <summary>A localized error, or <see langword="null"/> when <paramref name="name"/> can be a project (and namespace) name.</summary>
    public static string? ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Text.L("Enter a project name.", "请输入项目名称。");
        if (name.Length > 64 || !ProjectNamePattern().IsMatch(name))
            return Text.L("Use letters, digits, '_' and '.', starting with a letter (it becomes the C# namespace).",
                "只能使用字母、数字、'_' 和 '.'，并以字母开头（它会成为 C# 命名空间）。");
        return null;
    }

    public static string? ValidateBundleId(string? id) =>
        string.IsNullOrEmpty(id) || BundleIdPattern().IsMatch(id)
            ? null
            : Text.L("Use a reverse-DNS identifier such as com.example.myapp.", "请使用反向域名格式，例如 com.example.myapp。");

    /// <summary>Arguments after the CLI executable (<c>new ...</c>), passed as an argument list, never through a shell.</summary>
    public IReadOnlyList<string> ToArguments()
    {
        if (ValidateName(Name) is { } error)
            throw new ArgumentException(error);
        if (!Templates.Contains(Template))
            throw new ArgumentException($"Unknown template '{Template}'.");

        var args = new List<string> { "new", Name, "--output", OutputDirectory, "--template", Template };
        if (Ui is not null)
        {
            if (!UiStacks.Contains(Ui))
                throw new ArgumentException($"Unknown UI stack '{Ui}'.");
            args.Add("--ui");
            args.Add(Ui);
        }
        if (Template == "awaui-cross" && TargetPlatforms.Count > 0)
        {
            if (TargetPlatforms.Any(static p => !Platforms.Contains(p)))
                throw new ArgumentException("Unknown target platform.");
            args.Add("--platforms");
            args.Add(TargetPlatforms.Count == Platforms.Count ? "all" : string.Join(',', TargetPlatforms));
        }
        args.Add(Mvvm ? "--mvvm" : "--no-mvvm");
        args.Add(Tests ? "--tests" : "--no-tests");
        args.Add(DevTools ? "--devtools" : "--no-devtools");
        if (Framework is not null)
        {
            if (!Frameworks.Contains(Framework))
                throw new ArgumentException($"Unknown framework '{Framework}'.");
            args.Add("--framework");
            args.Add(Framework);
        }
        if (!string.IsNullOrEmpty(BundleId))
        {
            if (ValidateBundleId(BundleId) is { } bundleError)
                throw new ArgumentException(bundleError);
            args.Add("--bundle-id");
            args.Add(BundleId);
        }
        return args;
    }
}
