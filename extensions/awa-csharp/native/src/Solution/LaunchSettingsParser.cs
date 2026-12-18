// Port of src/solution/launchSettingsParser.ts: JSONC-tolerant parser for .NET Properties/launchSettings.json
// plus workspace-state launch profile selection.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaCSharp;

/// <summary>A launch profile from launchSettings.json.</summary>
public sealed record LaunchProfileInfo
{
    public string Name { get; init; } = "";
    public string CommandName { get; init; } = "Project";
    public string? ApplicationUrl { get; init; }
    public IReadOnlyList<string> ApplicationUrls { get; init; } = [];
    public bool LaunchBrowser { get; init; }
    public string? LaunchUrl { get; init; }
    public string? CommandLineArgs { get; init; }
    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public bool DotnetRunMessages { get; init; }
    public string? WorkingDirectory { get; init; }
    public string? ExecutablePath { get; init; }
}

/// <summary>Result of parsing a project's Properties/launchSettings.json.</summary>
public sealed record ParsedLaunchSettings
{
    public string FilePath { get; init; } = "";
    public bool Exists { get; init; }
    public IReadOnlyList<LaunchProfileInfo> Profiles { get; init; } = [];
    public string? DefaultProfileName { get; init; }
    public string? Error { get; init; }
}

/// <summary>launchSettings.json parsing and launch-profile persistence (port of launchSettingsParser.ts).</summary>
public static class LaunchSettingsParser
{
    public const string StateLaunchProfiles = "awacode.csharp.launchProfiles";

    /// <summary>Strips // line comments, /* */ block comments, and trailing commas while preserving string literals.</summary>
    public static string StripJsonCommentsAndTrailingCommas(string jsonc)
    {
        var output = new StringBuilder(jsonc.Length);
        int i = 0;
        int len = jsonc.Length;
        bool inString = false;

        while (i < len)
        {
            char c = jsonc[i];
            if (inString)
            {
                output.Append(c);
                if (c == '\\' && i + 1 < len)
                {
                    output.Append(jsonc[i + 1]);
                    i += 2;
                    continue;
                }
                if (c == '"')
                    inString = false;
                i++;
                continue;
            }
            if (c == '"')
            {
                inString = true;
                output.Append(c);
                i++;
                continue;
            }
            if (c == '/' && i + 1 < len && jsonc[i + 1] == '/')
            {
                i += 2;
                while (i < len && jsonc[i] != '\n')
                    i++;
                continue;
            }
            if (c == '/' && i + 1 < len && jsonc[i + 1] == '*')
            {
                i += 2;
                while (i < len && !(jsonc[i] == '*' && i + 1 < len && jsonc[i + 1] == '/'))
                    i++;
                i = Math.Min(len, i + 2);
                continue;
            }
            output.Append(c);
            i++;
        }

        // Remove trailing commas before `}` or `]` outside strings.
        string o = output.ToString();
        var cleaned = new StringBuilder(o.Length);
        inString = false;
        for (int k = 0; k < o.Length; k++)
        {
            char c = o[k];
            if (inString)
            {
                cleaned.Append(c);
                if (c == '\\' && k + 1 < o.Length)
                {
                    cleaned.Append(o[k + 1]);
                    k++;
                    continue;
                }
                if (c == '"')
                    inString = false;
                continue;
            }
            if (c == '"')
            {
                inString = true;
                cleaned.Append(c);
                continue;
            }
            if (c == ',')
            {
                int j = k + 1;
                while (j < o.Length && SolutionNodeCompat.IsJsWhitespace(o[j]))
                    j++;
                if (j < o.Length && (o[j] == '}' || o[j] == ']'))
                    continue;
            }
            cleaned.Append(c);
        }

        return cleaned.ToString();
    }

    public static ParsedLaunchSettings ParseLaunchSettingsJson(string rawJsonc, string filePath)
    {
        try
        {
            string cleaned = StripJsonCommentsAndTrailingCommas(rawJsonc);
            using var doc = JsonDocument.Parse(cleaned);
            var profilesObj = SolutionNodeCompat.Prop(doc.RootElement, "profiles");
            var profiles = new List<LaunchProfileInfo>();

            foreach (var (name, rawProfile) in SolutionNodeCompat.Entries(profilesObj))
            {
                if (rawProfile.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                    continue;

                string? applicationUrl = StringProp(rawProfile, "applicationUrl") is { } au && SolutionNodeCompat.JsTrim(au).Length > 0
                    ? SolutionNodeCompat.JsTrim(au)
                    : null;
                var applicationUrls = applicationUrl is not null
                    ? applicationUrl.Split(';').Select(SolutionNodeCompat.JsTrim).Where(u => u.Length > 0).ToList()
                    : [];

                var envVars = new Dictionary<string, string>(StringComparer.Ordinal);
                var envRaw = SolutionNodeCompat.Prop(rawProfile, "environmentVariables");
                if (envRaw is { ValueKind: JsonValueKind.Object or JsonValueKind.Array })
                {
                    foreach (var (k, v) in SolutionNodeCompat.Entries(envRaw))
                    {
                        if (v.ValueKind != JsonValueKind.Null)
                            envVars[k] = SolutionNodeCompat.JsString(v);
                    }
                }

                profiles.Add(new LaunchProfileInfo
                {
                    Name = name,
                    CommandName = StringProp(rawProfile, "commandName") ?? "Project",
                    ApplicationUrl = applicationUrl,
                    ApplicationUrls = applicationUrls,
                    LaunchBrowser = SolutionNodeCompat.Truthy(SolutionNodeCompat.Prop(rawProfile, "launchBrowser")),
                    LaunchUrl = StringProp(rawProfile, "launchUrl"),
                    CommandLineArgs = StringProp(rawProfile, "commandLineArgs"),
                    EnvironmentVariables = envVars,
                    DotnetRunMessages = SolutionNodeCompat.Truthy(SolutionNodeCompat.Prop(rawProfile, "dotnetRunMessages")),
                    WorkingDirectory = StringProp(rawProfile, "workingDirectory"),
                    ExecutablePath = StringProp(rawProfile, "executablePath"),
                });
            }

            // Prefer the first `Project` profile as default.
            var defaultProfile = profiles.FirstOrDefault(p => p.CommandName == "Project") ?? profiles.FirstOrDefault();

            return new ParsedLaunchSettings
            {
                FilePath = filePath,
                Exists = true,
                Profiles = profiles,
                DefaultProfileName = defaultProfile?.Name,
                Error = null,
            };
        }
        catch (JsonException ex)
        {
            return new ParsedLaunchSettings
            {
                FilePath = filePath,
                Exists = true,
                Error = $"Failed to parse launchSettings.json: {SolutionNodeCompat.SyntaxError(ex)}",
            };
        }
    }

    private static string? StringProp(JsonElement obj, string name) =>
        SolutionNodeCompat.Prop(obj, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static ParsedLaunchSettings LoadProjectLaunchSettings(string projectFilePath)
    {
        string filePath = SolutionNodeCompat.Join(
            SolutionNodeCompat.Dirname(SolutionNodeCompat.Resolve(projectFilePath)), "Properties", "launchSettings.json");
        if (!Path.Exists(filePath))
        {
            return new ParsedLaunchSettings { FilePath = filePath, Exists = false };
        }
        try
        {
            return ParseLaunchSettingsJson(File.ReadAllText(filePath), filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ParsedLaunchSettings { FilePath = filePath, Exists = true, Error = ex.Message };
        }
    }

    public static string? GetSavedLaunchProfile(IStateStore? workspaceState, string projectFilePath)
    {
        if (workspaceState?.Get(StateLaunchProfiles) is not JsonObject map)
            return null;
        return map[SolutionNodeCompat.Resolve(projectFilePath)] is JsonValue v && v.GetValueKind() == JsonValueKind.String
            ? v.GetValue<string>()
            : null;
    }

    public static async Task SaveLaunchProfileAsync(IStateStore? workspaceState, string projectFilePath, string profileName)
    {
        if (workspaceState is null)
            return;
        var next = workspaceState.Get(StateLaunchProfiles) is JsonObject existing
            ? (JsonObject)existing.DeepClone()
            : new JsonObject();
        next[SolutionNodeCompat.Resolve(projectFilePath)] = JsonValue.Create(profileName);
        await workspaceState.UpdateAsync(StateLaunchProfiles, next).ConfigureAwait(false);
    }

    /// <summary>Splits a commandLineArgs string into argv tokens respecting quotes.</summary>
    public static IReadOnlyList<string> SplitCommandLineArgs(string? rawArgs)
    {
        if (string.IsNullOrEmpty(rawArgs) || SolutionNodeCompat.JsTrim(rawArgs).Length == 0)
            return [];
        var tokens = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        for (int i = 0; i < rawArgs.Length; i++)
        {
            char c = rawArgs[i];
            if (quote is { } q)
            {
                if (c == '\\' && q == '"' && i + 1 < rawArgs.Length)
                {
                    current.Append(rawArgs[++i]);
                    continue;
                }
                if (c == q)
                {
                    quote = null;
                    continue;
                }
                current.Append(c);
                continue;
            }
            if (c is '"' or '\'')
            {
                quote = c;
                continue;
            }
            if (SolutionNodeCompat.IsJsWhitespace(c))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }
}
