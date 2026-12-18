// Port of src/utils/namespaceResolver.ts: C# namespace & identifier calculation from the owning project's
// <RootNamespace> + relative folder path.

using System.Text.RegularExpressions;

namespace AwaCSharp;

/// <summary>Namespace/identifier helpers (port of namespaceResolver.ts).</summary>
public static partial class NamespaceResolver
{
    public static readonly IReadOnlySet<string> CSharpReservedKeywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char",
        "checked", "class", "const", "continue", "decimal", "default", "delegate",
        "do", "double", "else", "enum", "event", "explicit", "extern", "false",
        "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit",
        "in", "int", "interface", "internal", "is", "lock", "long", "namespace",
        "new", "null", "object", "operator", "out", "override", "params", "private",
        "protected", "public", "readonly", "ref", "return", "sbyte", "sealed",
        "short", "sizeof", "stackalloc", "static", "string", "struct", "switch",
        "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked",
        "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
    };

    [GeneratedRegex("[^A-Za-z0-9_]")]
    private static partial Regex NonIdentifierCharRegex();

    [GeneratedRegex("^_+")]
    private static partial Regex LeadingUnderscoresRegex();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierRegex();

    public static string SanitizeNamespaceSegment(string rawSegment)
    {
        string trimmed = SolutionNodeCompat.JsTrim(rawSegment);
        if (trimmed.Length == 0)
            return "";
        // Split on dots inside a single directory segment (e.g. "AwA.Core") and sanitize each sub-part.
        var subParts = trimmed.Split('.').Select(part =>
        {
            string cleaned = NonIdentifierCharRegex().ReplaceLiteral(part, "_");
            cleaned = LeadingUnderscoresRegex().Replace(cleaned, m => m.Value.Length > 1 ? "_" : m.Value, 1);
            if (cleaned.Length == 0)
                return "";
            if (cleaned[0] is >= '0' and <= '9')
                cleaned = $"_{cleaned}";
            if (CSharpReservedKeywords.Contains(cleaned))
                cleaned = $"@{cleaned}";
            return cleaned;
        }).Where(s => s.Length > 0);

        return string.Join('.', subParts);
    }

    public static bool IsValidCSharpIdentifier(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        string trimmed = SolutionNodeCompat.JsTrim(name);
        if (!IdentifierRegex().IsMatch(trimmed))
            return false;
        return !CSharpReservedKeywords.Contains(trimmed);
    }

    /// <summary>Returns an error message, or null when <paramref name="input"/> is a valid type/file name.</summary>
    public static string? ValidateCSharpItemName(string? input)
    {
        string trimmed = SolutionNodeCompat.JsTrim(input ?? "");
        if (trimmed.Length == 0)
            return "Type name cannot be empty / 请输入有效的 C# 类型名称。";
        string baseName = trimmed.EndsWith(".cs", StringComparison.Ordinal) ? trimmed[..^3] : trimmed;
        if (!IdentifierRegex().IsMatch(baseName))
            return "Must be a valid C# identifier (letters, digits, underscore; cannot start with a digit).";
        if (CSharpReservedKeywords.Contains(baseName))
            return $"'{baseName}' is a C# reserved keyword.";
        return null;
    }

    public static string ResolveCSharpNamespace(
        string targetFileOrDirPath,
        ParsedProject? owningProject = null,
        string fallbackRootNamespace = "MyApp")
    {
        string absTarget = SolutionNodeCompat.Resolve(targetFileOrDirPath);
        string targetDir = absTarget.ToLowerInvariant().EndsWith(".cs", StringComparison.Ordinal)
            ? SolutionNodeCompat.Dirname(absTarget)
            : absTarget;

        if (owningProject is null)
        {
            string sanitizedFallback = SanitizeNamespaceSegment(fallbackRootNamespace);
            return sanitizedFallback.Length > 0 ? sanitizedFallback : "MyApp";
        }

        string projDir = SolutionNodeCompat.Dirname(SolutionNodeCompat.Resolve(owningProject.FilePath));
        string rootSource = !string.IsNullOrEmpty(owningProject.RootNamespace) ? owningProject.RootNamespace
            : !string.IsNullOrEmpty(owningProject.AssemblyName) ? owningProject.AssemblyName
            : owningProject.Name;
        string rootNs = SanitizeNamespaceSegment(rootSource) is { Length: > 0 } sanitized ? sanitized : fallbackRootNamespace;

        string rel = SolutionNodeCompat.Relative(projDir, targetDir).Replace('\\', '/');
        if (rel.Length == 0 || rel == "." || rel.StartsWith("..", StringComparison.Ordinal))
            return rootNs;

        var extraSegments = rel
            .Split('/')
            .Select(SanitizeNamespaceSegment)
            .Where(s => s.Length > 0)
            .ToList();

        return extraSegments.Count > 0 ? $"{rootNs}.{string.Join('.', extraSegments)}" : rootNs;
    }
}
