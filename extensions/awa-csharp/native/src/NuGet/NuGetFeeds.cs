using System.Globalization;
using System.Text;

namespace AwaCSharp;

/// <summary>Credentials of a private feed. <see cref="ToString"/> never reveals them.</summary>
public sealed class NuGetFeedCredential(string userName, string password)
{
    public string BasicParameter { get; } = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userName}:{password}"));
    public override string ToString() => "(credential)";
}

/// <summary>A package source after merging every applicable nuget.config.</summary>
public sealed record NuGetFeed(string Name, string Url, bool Enabled, string? ConfigPath)
{
    public NuGetFeedCredential? Credential { get; init; }
    /// <summary>Set when nuget.config has credentials this client cannot use (e.g. DPAPI-encrypted).</summary>
    public string? CredentialProblem { get; init; }
    /// <summary>Endpoints given by the extension's settings instead of a service index.</summary>
    public string? DirectSearchUrl { get; init; }
    public string? DirectFlatContainerUrl { get; init; }

    public bool IsLocal => !Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Effective NuGet configuration of a directory, merged like NuGet does: user-level config first, then every
/// <c>nuget.config</c> from the drive root down to the directory; <c>&lt;clear /&gt;</c> drops what came before.
/// </summary>
public sealed class NuGetFeedConfiguration
{
    public const string DefaultFeedUrl = "https://api.nuget.org/v3/index.json";

    public IReadOnlyList<NuGetFeed> Feeds { get; private init; } = [];
    /// <summary>Config files that contributed, lowest priority first.</summary>
    public IReadOnlyList<string> ConfigPaths { get; private init; } = [];
    /// <summary>Package source mapping: source name → id patterns. Empty when mapping is not used.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> SourceMapping { get; private init; } = new Dictionary<string, IReadOnlyList<string>>();

    public static string UserConfigDirectory => OperatingSystem.IsWindows()
        ? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NuGet")
        : Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "NuGet");

    /// <param name="startDirectory">Null reads the user-level configuration only (untrusted workspaces).</param>
    /// <param name="userConfigDirectory">Overrides <see cref="UserConfigDirectory"/>.</param>
    public static NuGetFeedConfiguration Load(string? startDirectory, string? userConfigDirectory = null)
    {
        userConfigDirectory ??= UserConfigDirectory;
        var paths = new List<string>();
        if (FindConfig(userConfigDirectory) is { } user) paths.Add(user);
        string additional = Path.Join(userConfigDirectory, "config");
        if (Directory.Exists(additional))
            paths.AddRange(Directory.EnumerateFiles(additional, "*.config").Order(StringComparer.Ordinal));

        var chain = new List<string>();
        for (var dir = startDirectory is null ? null : new DirectoryInfo(Path.GetFullPath(startDirectory)); dir is not null; dir = dir.Parent)
        {
            if (FindConfig(dir.FullName) is { } path) chain.Add(path);
        }
        chain.Reverse();
        paths.AddRange(chain.Where(p => !paths.Contains(p, StringComparer.Ordinal)));

        var feeds = new List<NuGetFeed>();
        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var credentials = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var mapping = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var used = new List<string>();

        foreach (string path in paths)
        {
            XmlSpanDocument doc;
            try
            {
                if (!XmlSpanDocument.TryParse(TextFile.Read(path).Text, out doc, out _)) continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                continue;
            }
            used.Add(path);
            foreach (var section in doc.Root.Children)
            {
                foreach (var entry in section.Children)
                {
                    bool clear = entry.Is("clear");
                    if (section.Is("packageSources"))
                    {
                        if (clear) { feeds.Clear(); continue; }
                        string? name = entry["key"]?.Trim(), url = entry["value"]?.Trim();
                        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;
                        if (entry.Is("remove")) { feeds.RemoveAll(f => Same(f.Name, name)); continue; }
                        url = ExpandEnvironment(url);
                        var feed = new NuGetFeed(name, url, true, path);
                        if (feed.IsLocal)
                        {
                            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile) url = uri.LocalPath;
                            feed = feed with { Url = Path.GetFullPath(url.Replace('\\', Path.DirectorySeparatorChar), Path.GetDirectoryName(path)!) };
                        }
                        int index = feeds.FindIndex(f => Same(f.Name, name));
                        if (index >= 0) feeds[index] = feed;
                        else feeds.Add(feed);
                    }
                    else if (section.Is("disabledPackageSources"))
                    {
                        if (clear) disabled.Clear();
                        // Being listed is what disables a source; NuGet ignores the value, even "false".
                        else if (entry["key"] is { Length: > 0 } key) disabled.Add(key);
                    }
                    else if (section.Is("packageSourceCredentials"))
                    {
                        if (clear) { credentials.Clear(); continue; }
                        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var add in entry.ChildrenNamed("add"))
                        {
                            if (add["key"] is { } key && add["value"] is { } value) values[key] = ExpandEnvironment(value);
                        }
                        credentials[DecodeXmlName(entry.Name)] = values;
                    }
                    else if (section.Is("packageSourceMapping"))
                    {
                        if (clear) { mapping.Clear(); continue; }
                        if (entry["key"] is { Length: > 0 } key)
                            mapping[key] = [.. entry.ChildrenNamed("package").Select(static p => p["pattern"] ?? "").Where(static p => p.Length > 0)];
                    }
                }
            }
        }

        if (used.Count == 0)
            feeds.Add(new NuGetFeed("nuget.org", DefaultFeedUrl, true, null));

        return new NuGetFeedConfiguration
        {
            ConfigPaths = used,
            SourceMapping = mapping,
            Feeds =
            [
                .. feeds.Select(f =>
                {
                    f = f with { Enabled = !disabled.Contains(f.Name) };
                    if (!credentials.TryGetValue(f.Name, out var c)) return f;
                    if (c.GetValueOrDefault("Username") is { } user && c.GetValueOrDefault("ClearTextPassword") is { } password)
                        return f with { Credential = new NuGetFeedCredential(user, password) };
                    return f with { CredentialProblem = "nuget.config 中的加密密码只能由 dotnet CLI 解密；浏览该源需要 ClearTextPassword（可引用 %环境变量%）。" };
                }),
            ],
        };
    }

    /// <summary>Applies the <c>nuget.searchUrl</c> / <c>nuget.flatContainerUrl</c> settings: they replace the configured feeds.</summary>
    public NuGetFeedConfiguration WithOverrides(string? searchUrl, string? flatContainerUrl)
    {
        if (string.IsNullOrWhiteSpace(searchUrl) && string.IsNullOrWhiteSpace(flatContainerUrl)) return this;
        return new NuGetFeedConfiguration
        {
            ConfigPaths = ConfigPaths,
            Feeds =
            [
                new NuGetFeed("设置中的自定义源", (searchUrl is { Length: > 0 } ? searchUrl : flatContainerUrl)!, true, null)
                {
                    DirectSearchUrl = string.IsNullOrWhiteSpace(searchUrl) ? NuGetClient.DefaultNuGetSearchUrl : searchUrl.Trim(),
                    DirectFlatContainerUrl = string.IsNullOrWhiteSpace(flatContainerUrl) ? NuGetClient.DefaultNuGetFlatContainerUrl : flatContainerUrl.Trim(),
                },
            ],
        };
    }

    /// <summary>Enabled feeds restore would use for <paramref name="packageId"/> (longest source-mapping pattern wins).</summary>
    public IReadOnlyList<NuGetFeed> FeedsFor(string packageId)
    {
        var enabled = Feeds.Where(static f => f.Enabled).ToList();
        if (SourceMapping.Count == 0) return enabled;
        int best = -1;
        var names = new List<string>();
        foreach (var (source, patterns) in SourceMapping)
        {
            int score = patterns.Max(p => (int?)Score(p, packageId)) ?? -1;
            if (score < 0 || score < best) continue;
            if (score > best) { best = score; names.Clear(); }
            names.Add(source);
        }
        return enabled.Where(f => names.Contains(f.Name, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    private static int Score(string pattern, string id)
    {
        if (!pattern.EndsWith('*')) return string.Equals(pattern, id, StringComparison.OrdinalIgnoreCase) ? int.MaxValue : -1;
        return id.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase) ? pattern.Length - 1 : -1;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static string? FindConfig(string directory)
    {
        foreach (string name in (ReadOnlySpan<string>)["nuget.config", "NuGet.config", "NuGet.Config"])
        {
            string path = Path.Join(directory, name);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    /// <summary><c>%NAME%</c> references; undefined variables stay literal, as in NuGet.</summary>
    internal static string ExpandEnvironment(string value)
    {
        var sb = new StringBuilder(value.Length);
        int i = 0;
        while (i < value.Length)
        {
            if (value[i] == '%' && value.IndexOf('%', i + 1) is var end && end > i + 1
                && Environment.GetEnvironmentVariable(value[(i + 1)..end]) is { } resolved)
            {
                sb.Append(resolved);
                i = end + 1;
                continue;
            }
            sb.Append(value[i++]);
        }
        return sb.ToString();
    }

    /// <summary>Reverses <c>XmlConvert.EncodeLocalName</c> (<c>My_x0020_Feed</c>) used for credential element names.</summary>
    internal static string DecodeXmlName(string name)
    {
        var sb = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            if (i + 7 <= name.Length && name[i] == '_' && name[i + 1] == 'x' && name[i + 6] == '_'
                && ushort.TryParse(name.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
            {
                sb.Append((char)code);
                i += 6;
                continue;
            }
            sb.Append(name[i]);
        }
        return sb.ToString();
    }
}
