using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace AwaCSharp;

public sealed record NuGetSearchHit
{
    public required string Id { get; init; }
    public required string Version { get; init; }
    public string Description { get; init; } = "";
    public string Authors { get; init; } = "";
    public string? IconUrl { get; init; }
    public long TotalDownloads { get; init; }
    public bool Verified { get; init; }
    public required string Feed { get; init; }
}

public sealed record NuGetVulnerability(string Severity, string AdvisoryUrl);

public sealed record NuGetDeprecation(string Reasons, string? Message, string? AlternateId);

public sealed record NuGetDependencyGroup(string TargetFramework, IReadOnlyList<(string Id, string Range)> Dependencies);

/// <summary>One published version of a package.</summary>
public sealed record NuGetVersionInfo
{
    public required string Version { get; init; }
    public bool Listed { get; init; } = true;
    public string? Published { get; init; }
    public string Description { get; init; } = "";
    public string Authors { get; init; } = "";
    public string? License { get; init; }
    public string? ProjectUrl { get; init; }
    public string? IconUrl { get; init; }
    public string? Tags { get; init; }
    public IReadOnlyList<NuGetVulnerability> Vulnerabilities { get; init; } = [];
    public NuGetDeprecation? Deprecation { get; init; }
    public IReadOnlyList<NuGetDependencyGroup> DependencyGroups { get; init; } = [];
}

/// <summary>Everything known about a package on one feed; versions ascend.</summary>
public sealed record NuGetPackageMetadata(string Id, string Feed, IReadOnlyList<NuGetVersionInfo> Versions)
{
    public NuGetVersionInfo? Find(string version) =>
        Versions.FirstOrDefault(v => NuGetFeedClient.SameVersion(v.Version, version));

    /// <summary>Newest listed version; unlisted ones are never suggested.</summary>
    public string? Latest(bool includePrerelease) =>
        Versions.LastOrDefault(v => v.Listed && (includePrerelease || !NuGetClient.IsPrereleaseVersion(v.Version)))?.Version;
}

public sealed record NuGetFeedError(string Feed, string Message);

public sealed record NuGetSearchPage(IReadOnlyList<NuGetSearchHit> Hits, bool HasMore, IReadOnlyList<NuGetFeedError> Errors);

/// <summary>
/// NuGet v3 client over every configured feed: service-index discovery, search, registration metadata (deprecation,
/// vulnerabilities, dependencies), Basic authentication and local folder feeds. Results are cached for a few minutes.
/// </summary>
public sealed class NuGetFeedClient : IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(10);
    private readonly HttpClient http;
    private readonly ConcurrentDictionary<string, (DateTime Expires, Task<object?> Value)> cache = new(StringComparer.Ordinal);

    public NuGetFeedClient(HttpMessageHandler? handler = null)
    {
        // Redirects are followed (nuget.org redirects to regional mirrors); .NET drops Authorization when it does.
        http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 12,
        })
        { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static bool SameVersion(string a, string b) =>
        string.Equals(StripMetadata(a), StripMetadata(b), StringComparison.OrdinalIgnoreCase) || NuGetClient.CompareNuGetVersions(StripMetadata(a), StripMetadata(b)) == 0;

    private static string StripMetadata(string version) => version.IndexOf('+') is > 0 and var plus ? version[..plus] : version;

    public void ClearCache() => cache.Clear();

    public void Dispose() => http.Dispose();

    // ------------------------------------------------------------------ search

    /// <summary>Searches the feeds in parallel. A failing feed is reported; it does not hide results of the others.</summary>
    public async Task<NuGetSearchPage> SearchAsync(
        IReadOnlyList<NuGetFeed> feeds, string query, int skip, int take, bool prerelease, CancellationToken cancellation)
    {
        var pages = await Task.WhenAll(feeds.Select(async feed =>
        {
            try
            {
                return (Hits: await SearchFeedAsync(feed, query, skip, take, prerelease, cancellation).ConfigureAwait(false), Error: (NuGetFeedError?)null);
            }
            catch (Exception ex) when (IsFeedFailure(ex, cancellation))
            {
                return (Hits: (IReadOnlyList<NuGetSearchHit>)[], Error: new NuGetFeedError(feed.Name, Describe(ex)));
            }
        })).ConfigureAwait(false);

        var merged = new List<NuGetSearchHit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Interleave so a second feed's best match is not buried under the first feed's page.
        for (int i = 0; i < take; i++)
        {
            foreach (var (hits, _) in pages)
            {
                if (i < hits.Count && seen.Add(hits[i].Id)) merged.Add(hits[i]);
            }
        }
        return new NuGetSearchPage(merged, pages.Any(p => p.Hits.Count >= take), [.. pages.Select(static p => p.Error).OfType<NuGetFeedError>()]);
    }

    private async Task<IReadOnlyList<NuGetSearchHit>> SearchFeedAsync(
        NuGetFeed feed, string query, int skip, int take, bool prerelease, CancellationToken cancellation)
    {
        if (feed.IsLocal) return SearchLocal(feed, query, skip, take, prerelease);
        string endpoint = feed.DirectSearchUrl
            ?? await ResourceAsync(feed, cancellation, "SearchQueryService/3.5.0", "SearchQueryService").ConfigureAwait(false)
            ?? throw new InvalidDataException("该源不提供搜索服务。");
        string separator = endpoint.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        string url = string.Create(CultureInfo.InvariantCulture,
            $"{endpoint}{separator}q={Uri.EscapeDataString(query.Trim())}&skip={skip}&take={take}&prerelease={(prerelease ? "true" : "false")}&semVerLevel=2.0.0");
        using var doc = await GetJsonAsync(feed, url, cancellation).ConfigureAwait(false);
        var hits = new List<NuGetSearchHit>();
        foreach (var item in Items(doc.RootElement, "data"))
        {
            if (Str(item, "id") is not { Length: > 0 } id || Str(item, "version") is not { Length: > 0 } version) continue;
            hits.Add(new NuGetSearchHit
            {
                Id = id,
                Version = StripMetadata(version),
                Description = Str(item, "description") ?? Str(item, "summary") ?? "",
                Authors = Join(item, "authors"),
                IconUrl = HttpsOrNull(Str(item, "iconUrl")),
                TotalDownloads = Prop(item, "totalDownloads") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt64(out long d) ? d : 0,
                Verified = Prop(item, "verified") is { ValueKind: JsonValueKind.True },
                Feed = feed.Name,
            });
        }
        return hits;
    }

    // ------------------------------------------------------------------ metadata

    /// <summary>
    /// Metadata from the first feed that knows <paramref name="id"/>, or null when none does. Throws when a feed failed
    /// and no other feed had the package, so an outage is never mistaken for a missing package.
    /// </summary>
    public async Task<NuGetPackageMetadata?> GetMetadataAsync(IReadOnlyList<NuGetFeed> feeds, string id, CancellationToken cancellation)
    {
        var results = await Task.WhenAll(feeds.Select(async feed =>
        {
            try
            {
                return (Value: await FeedMetadataAsync(feed, id, cancellation).ConfigureAwait(false), Error: (string?)null);
            }
            catch (Exception ex) when (IsFeedFailure(ex, cancellation))
            {
                return (Value: null, Error: $"{feed.Name}: {Describe(ex)}");
            }
        })).ConfigureAwait(false);
        // The feed with the newest version is what restore can actually use.
        var best = results.Select(static r => r.Value).OfType<NuGetPackageMetadata>().Where(static m => m.Versions.Count > 0)
            .MaxBy(static m => m.Versions[^1].Version, Comparer<string>.Create(NuGetClient.CompareNuGetVersions));
        if (best is not null) return best;
        return results.FirstOrDefault(static r => r.Error is not null).Error is { } error ? throw new HttpRequestException(error) : null;
    }

    private async Task<NuGetPackageMetadata?> FeedMetadataAsync(NuGetFeed feed, string id, CancellationToken cancellation)
    {
        if (feed.IsLocal) return LocalMetadata(feed, id);
        // The shared request outlives one caller's cancellation; it has its own timeout.
        var value = await CachedAsync($"meta|{feed.Name}|{feed.Url}|{id.ToLowerInvariant()}",
            async () => await FetchMetadataAsync(feed, id, CancellationToken.None).ConfigureAwait(false)).WaitAsync(cancellation).ConfigureAwait(false);
        return (NuGetPackageMetadata?)value;
    }

    private async Task<NuGetPackageMetadata?> FetchMetadataAsync(NuGetFeed feed, string id, CancellationToken cancellation)
    {
        string lower = Uri.EscapeDataString(id.ToLowerInvariant());
        string? registration = feed.DirectFlatContainerUrl is not null ? null : await ResourceAsync(feed, cancellation,
            "RegistrationsBaseUrl/3.6.0", "RegistrationsBaseUrl/Versioned", "RegistrationsBaseUrl/3.4.0", "RegistrationsBaseUrl").ConfigureAwait(false);
        if (registration is null)
        {
            string flat = feed.DirectFlatContainerUrl
                ?? await ResourceAsync(feed, cancellation, "PackageBaseAddress/3.0.0").ConfigureAwait(false)
                ?? throw new InvalidDataException("该源不提供包元数据。");
            using var index = await GetJsonOrNullAsync(feed, $"{flat.TrimEnd('/')}/{lower}/index.json", cancellation).ConfigureAwait(false);
            if (index is null) return null;
            var plain = Items(index.RootElement, "versions").Where(static v => v.ValueKind == JsonValueKind.String)
                .Select(static v => new NuGetVersionInfo { Version = v.GetString()! });
            return new NuGetPackageMetadata(id, feed.Name, Sorted(plain));
        }

        using var root = await GetJsonOrNullAsync(feed, $"{registration.TrimEnd('/')}/{lower}/index.json", cancellation).ConfigureAwait(false);
        if (root is null) return null;
        string actualId = id;
        // Large packages keep their pages in separate documents.
        var pages = await Task.WhenAll(Items(root.RootElement, "items").Select(async page =>
        {
            if (Prop(page, "items") is { ValueKind: JsonValueKind.Array }) return ReadLeaves(page, ref actualId);
            if (Str(page, "@id") is not { } url) return [];
            using var doc = await GetJsonAsync(feed, url, cancellation).ConfigureAwait(false);
            return ReadLeaves(doc.RootElement, ref actualId);
        })).ConfigureAwait(false);
        return new NuGetPackageMetadata(actualId, feed.Name, Sorted(pages.SelectMany(static p => p)));
    }

    private static List<NuGetVersionInfo> ReadLeaves(JsonElement page, ref string id)
    {
        var list = new List<NuGetVersionInfo>();
        foreach (var leaf in Items(page, "items"))
        {
            if (Prop(leaf, "catalogEntry") is not { ValueKind: JsonValueKind.Object } entry || Str(entry, "version") is not { Length: > 0 } version) continue;
            if (Str(entry, "id") is { Length: > 0 } actual) id = actual;
            string? published = Str(entry, "published");
            NuGetDeprecation? deprecation = null;
            if (Prop(entry, "deprecation") is { ValueKind: JsonValueKind.Object } d)
                deprecation = new NuGetDeprecation(Join(d, "reasons"), Str(d, "message"), Prop(d, "alternatePackage") is { ValueKind: JsonValueKind.Object } alt ? Str(alt, "id") : null);
            list.Add(new NuGetVersionInfo
            {
                Version = StripMetadata(version),
                // Feeds that omit "listed" mark unlisted packages with the year 1900.
                Listed = Prop(entry, "listed") is { ValueKind: JsonValueKind.True or JsonValueKind.False } l
                    ? l.GetBoolean() : published?.StartsWith("1900-", StringComparison.Ordinal) != true,
                Published = published,
                Description = Str(entry, "description") ?? "",
                Authors = Join(entry, "authors"),
                License = Str(entry, "licenseExpression") is { Length: > 0 } expression ? expression : HttpsOrNull(Str(entry, "licenseUrl")),
                ProjectUrl = HttpsOrNull(Str(entry, "projectUrl")),
                IconUrl = HttpsOrNull(Str(entry, "iconUrl")),
                Tags = Join(entry, "tags"),
                Vulnerabilities =
                [
                    .. Items(entry, "vulnerabilities").Select(static v => new NuGetVulnerability(SeverityName(Text(Prop(v, "severity"))), Str(v, "advisoryUrl") ?? "")),
                ],
                Deprecation = deprecation,
                DependencyGroups =
                [
                    .. Items(entry, "dependencyGroups").Select(static g => new NuGetDependencyGroup(
                        Str(g, "targetFramework") is { Length: > 0 } tfm ? tfm : "任意框架",
                        [.. Items(g, "dependencies").Select(static x => (Str(x, "id") ?? "", Str(x, "range") ?? ""))])),
                ],
            });
        }
        return list;
    }

    internal static string SeverityName(string? raw) => raw switch
    {
        "0" => "Low",
        "1" => "Moderate",
        "2" => "High",
        "3" => "Critical",
        { Length: > 0 } text => text,
        _ => "Unknown",
    };

    private static IReadOnlyList<NuGetVersionInfo> Sorted(IEnumerable<NuGetVersionInfo> versions) =>
        [.. versions.OrderBy(static v => v.Version, Comparer<string>.Create(NuGetClient.CompareNuGetVersions))];

    // ------------------------------------------------------------------ local folder feeds

    private static IEnumerable<(string Id, string Version, string Path)> LocalPackages(NuGetFeed feed)
    {
        if (!Directory.Exists(feed.Url)) throw new DirectoryNotFoundException($"目录不存在：{feed.Url}");
        // Flat folders and the id/version/ layout created by "nuget init".
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
        foreach (string file in Directory.EnumerateFiles(feed.Url, "*.nupkg", options))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (name.EndsWith(".symbols", StringComparison.OrdinalIgnoreCase)) continue;
            // Id.Version: the version starts at the first segment that begins with a digit and is followed by another.
            for (int dot = name.IndexOf('.'); dot > 0; dot = name.IndexOf('.', dot + 1))
            {
                string version = name[(dot + 1)..];
                if (version.Length > 2 && char.IsAsciiDigit(version[0]) && version.IndexOf('.') is > 0 and var next
                    && version[..next].All(char.IsAsciiDigit) && next + 1 < version.Length && char.IsAsciiDigit(version[next + 1]))
                {
                    yield return (name[..dot], version, file);
                    break;
                }
            }
        }
    }

    private static List<NuGetSearchHit> SearchLocal(NuGetFeed feed, string query, int skip, int take, bool prerelease) =>
    [
        .. LocalPackages(feed)
            .Where(p => (prerelease || !NuGetClient.IsPrereleaseVersion(p.Version)) && p.Id.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
            .GroupBy(static p => p.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Skip(skip).Take(take)
            .Select(g => new NuGetSearchHit
            {
                Id = g.Key,
                Version = g.Select(static p => p.Version).Max(Comparer<string>.Create(NuGetClient.CompareNuGetVersions))!,
                Description = feed.Url,
                Feed = feed.Name,
            }),
    ];

    private static NuGetPackageMetadata? LocalMetadata(NuGetFeed feed, string id)
    {
        var found = LocalPackages(feed).Where(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count == 0 ? null : new NuGetPackageMetadata(found[0].Id, feed.Name, Sorted(found.Select(static p => ReadNuspec(p.Path, p.Version))));
    }

    private static NuGetVersionInfo ReadNuspec(string package, string version)
    {
        try
        {
            using var zip = ZipFile.OpenRead(package);
            var entry = zip.Entries.FirstOrDefault(static e => !e.FullName.Contains('/') && e.Name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
            if (entry is not { Length: < 1_000_000 }) return new NuGetVersionInfo { Version = version };
            using var reader = new StreamReader(entry.Open());
            if (!XmlSpanDocument.TryParse(reader.ReadToEnd().TrimStart('\ufeff'), out var doc, out _)) return new NuGetVersionInfo { Version = version };
            string? Value(string name) => doc.Named(name).FirstOrDefault() is { } e ? doc.InnerText(e) : null;
            return new NuGetVersionInfo
            {
                Version = version,
                Description = Value("description") ?? "",
                Authors = Value("authors") ?? "",
                License = Value("license"),
                ProjectUrl = HttpsOrNull(Value("projectUrl")),
                DependencyGroups =
                [
                    .. doc.Named("group").Where(static g => g.Parent is { } p && p.Is("dependencies")).Select(static g => new NuGetDependencyGroup(
                        g["targetFramework"] ?? "任意框架", [.. g.ChildrenNamed("dependency").Select(static d => (d["id"] ?? "", d["version"] ?? ""))])),
                ],
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new NuGetVersionInfo { Version = version };
        }
    }

    // ------------------------------------------------------------------ HTTP

    private async Task<string?> ResourceAsync(NuGetFeed feed, CancellationToken cancellation, params string[] types)
    {
        var index = (Dictionary<string, string>)(await CachedAsync($"index|{feed.Name}|{feed.Url}", async () =>
        {
            using var doc = await GetJsonAsync(feed, feed.Url, CancellationToken.None).ConfigureAwait(false);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var resource in Items(doc.RootElement, "resources"))
            {
                if (Str(resource, "@id") is not { } id) continue;
                foreach (string type in Prop(resource, "@type") switch
                {
                    { ValueKind: JsonValueKind.String } one => new[] { one.GetString()! },
                    { ValueKind: JsonValueKind.Array } many => [.. many.EnumerateArray().Where(static t => t.ValueKind == JsonValueKind.String).Select(static t => t.GetString()!)],
                    _ => [],
                })
                {
                    map.TryAdd(type, id);
                }
            }
            return map.Count > 0 ? map : throw new InvalidDataException("不是 NuGet v3 服务索引（v2 源不支持浏览，仍可用于还原）。");
        }).WaitAsync(cancellation).ConfigureAwait(false))!;
        foreach (string type in types)
        {
            if (index.TryGetValue(type, out string? url)) return url;
        }
        return null;
    }

    private async Task<object?> CachedAsync(string key, Func<Task<object?>> create)
    {
        while (true)
        {
            if (cache.TryGetValue(key, out var hit) && hit.Expires > DateTime.UtcNow && !hit.Value.IsFaulted && !hit.Value.IsCanceled)
                return await hit.Value.ConfigureAwait(false);
            // Lazy start: only the caller that wins the slot sends the request.
            var slot = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entry = (DateTime.UtcNow + CacheTime, slot.Task);
            if (hit.Value is null ? !cache.TryAdd(key, entry) : !cache.TryUpdate(key, entry, hit)) continue;
            try
            {
                slot.SetResult(await create().ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                slot.SetException(ex);
            }
            return await slot.Task.ConfigureAwait(false);
        }
    }

    private async Task<JsonDocument> GetJsonAsync(NuGetFeed feed, string url, CancellationToken cancellation) =>
        await GetJsonOrNullAsync(feed, url, cancellation).ConfigureAwait(false) ?? throw new HttpRequestException("HTTP 404", null, HttpStatusCode.NotFound);

    private async Task<JsonDocument?> GetJsonOrNullAsync(NuGetFeed feed, string url, CancellationToken cancellation)
    {
        var uri = new Uri(url);
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) throw new InvalidDataException("源返回了不支持的地址。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", "AwA.Code-CSharp/" + CSharpExtension.Version);
            if (feed.Credential is { } credential && MaySendCredential(feed, uri))
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credential.BasicParameter);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new HttpRequestException(feed.CredentialProblem ?? $"HTTP {(int)response.StatusCode}：需要在 nuget.config 中配置该源的凭据。", null, response.StatusCode);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);
            var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
                return await JsonDocument.ParseAsync(stream, default, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException($"请求超时（{RequestTimeout.TotalSeconds:0} 秒）");
        }
    }

    /// <summary>Credentials only go to the feed's own host, over TLS or loopback: a service index can name any URL.</summary>
    internal static bool MaySendCredential(NuGetFeed feed, Uri target) =>
        Uri.TryCreate(feed.Url, UriKind.Absolute, out var own)
        && string.Equals(own.Host, target.Host, StringComparison.OrdinalIgnoreCase) && own.Port == target.Port
        && (target.Scheme == Uri.UriSchemeHttps || target.IsLoopback);

    private static bool IsFeedFailure(Exception ex, CancellationToken cancellation) =>
        !cancellation.IsCancellationRequested
        && ex is HttpRequestException or JsonException or InvalidDataException or IOException or TimeoutException or UriFormatException or UnauthorizedAccessException;

    private static string Describe(Exception ex) => ex is JsonException ? "返回的内容不是 JSON" : ex.Message;

    // ------------------------------------------------------------------ JSON

    private static JsonElement? Prop(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    private static string? Str(JsonElement e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    private static string? Text(JsonElement? e) => e is null ? null : e.Value.ValueKind == JsonValueKind.String ? e.Value.GetString() : e.Value.GetRawText();

    /// <summary>JSON-LD serializers emit a single value as a bare item instead of an array.</summary>
    private static IEnumerable<JsonElement> Items(JsonElement e, string name) => Prop(e, name) switch
    {
        { ValueKind: JsonValueKind.Array } a => a.EnumerateArray(),
        { ValueKind: JsonValueKind.Object } o => [o],
        _ => [],
    };

    private static string Join(JsonElement e, string name) => Prop(e, name) switch
    {
        { ValueKind: JsonValueKind.String } s => s.GetString()!,
        { ValueKind: JsonValueKind.Array } a => string.Join(", ", a.EnumerateArray().Where(static x => x.ValueKind == JsonValueKind.String).Select(static x => x.GetString())),
        _ => "",
    };

    private static string? HttpsOrNull(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : null;
}
