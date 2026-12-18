using System.Globalization;
using System.Net;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AwaCSharp;

// Port of src/nuget/nugetClient.ts: NuGet v3 HTTP client (HttpClient + per-request timeout), nuget.config source
// parser, SemVer comparator, and CPM-aware Directory.Packages.props / .csproj editor.
// Regexes mirror the JS originals; JS-specific classes are spelled out so .NET matches identically:
//   \s -> JsWs, \b next to a literal word char -> ASCII look-around, multiline ^ -> look-behind on JS line
//   terminators, non-multiline $ -> \z. String replacement templates use JS GetSubstitution semantics ($1, $&, $$ ...).

public sealed record NuGetSourceEntry(string Name, string Url, bool Enabled);

public sealed record NuGetSearchResultItem(
    string Id,
    string Version,
    string Description,
    IReadOnlyList<string> Authors,
    long TotalDownloads,
    bool Verified,
    IReadOnlyList<string> Versions);

public sealed record NuGetPackageVersionsInfo(
    string Id,
    IReadOnlyList<string> Versions,
    string? LatestStable,
    string? LatestPrerelease);

/// <summary>TS <c>NuGetClientOptions</c>; the TS <c>signal</c> is the CancellationToken parameter of the async methods.</summary>
public sealed record NuGetClientOptions
{
    public string? SearchUrl { get; init; }
    public string? FlatContainerUrl { get; init; }
    public int? TimeoutMs { get; init; }
    public int? Take { get; init; }
    public bool? Prerelease { get; init; }
}

/// <summary>Result of <see cref="NuGetClient.DiscoverNuGetConfigSources"/>.</summary>
public sealed record NuGetConfigSourcesResult(string? ConfigPath, IReadOnlyList<NuGetSourceEntry> Sources);

/// <summary>Result of the upsert helpers. <c>Action</c> is "updated" | "added" | "unchanged".</summary>
public sealed record NuGetXmlEditResult(bool Changed, string Xml, string Action);

/// <summary>Result of the remove helpers.</summary>
public sealed record NuGetXmlRemoveResult(bool Changed, string Xml);

public static partial class NuGetClient
{
    public const string DefaultNuGetSearchUrl = "https://azuresearch-usnc.nuget.org/query";
    public const string DefaultNuGetFlatContainerUrl = "https://api.nuget.org/v3-flatcontainer";

    private const int DefaultTimeoutMs = 8000;
    private const string UserAgent = "AwA.Code-CSharp/0.2.0";

    private const string JsWs = @"[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]";
    // JS (non-unicode) \b tests the raw character, never case-folded, hence (?-i:...).
    private const string WordChar = "(?-i:[A-Za-z0-9_])";
    private const string NotWordAfter = "(?!" + WordChar + ")";
    private const string NotWordBefore = "(?<!" + WordChar + ")";
    private const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    [GeneratedRegex(@"<!--[\s\S]*?-->")]
    private static partial Regex XmlCommentRegex();

    [GeneratedRegex(@"<disabledPackageSources>([\s\S]*?)</disabledPackageSources>", Ci)]
    private static partial Regex DisabledPackageSourcesRegex();

    [GeneratedRegex("<add" + NotWordAfter + "([^>]*?)/?>", Ci)]
    private static partial Regex AddElementRegex();

    [GeneratedRegex(NotWordBefore + "key" + JsWs + "*=" + JsWs + "*\"([^\"]+)\"", Ci)]
    private static partial Regex KeyAttrRegex();

    [GeneratedRegex(NotWordBefore + "value" + JsWs + "*=" + JsWs + "*\"([^\"]+)\"", Ci)]
    private static partial Regex ValueAttrRegex();

    [GeneratedRegex(@"<packageSources>([\s\S]*?)</packageSources>", Ci)]
    private static partial Regex PackageSourcesRegex();

    [GeneratedRegex("<(clear|add)" + NotWordAfter + "([^>]*?)/?>", Ci)]
    private static partial Regex SourceTokenRegex();

    [GeneratedRegex(JsWs + "+")]
    private static partial Regex WhitespaceRunRegex();

    [GeneratedRegex(@"(<ItemGroup" + NotWordAfter + @"[^>]*>(?:[\s\S]*?<PackageVersion" + NotWordAfter + @"[\s\S]*?)?)([ \t]*</ItemGroup>)", Ci)]
    private static partial Regex PackageVersionItemGroupRegex();

    [GeneratedRegex(@"(<ItemGroup" + NotWordAfter + @"[^>]*>(?:[\s\S]*?<PackageReference" + NotWordAfter + @"[\s\S]*?)?)([ \t]*</ItemGroup>)", Ci)]
    private static partial Regex PackageReferenceItemGroupRegex();

    [GeneratedRegex(@"([ \t]*</Project>)", Ci)]
    private static partial Regex CloseProjectRegex();

    [GeneratedRegex(JsWs + "+Version" + JsWs + "*=" + JsWs + "*\"[^\"]*\"", Ci)]
    private static partial Regex InlineVersionAttrWithLeadingWsRegex();

    [GeneratedRegex(NotWordBefore + "Version" + JsWs + "*=" + JsWs + "*\"[^\"]*\"", Ci)]
    private static partial Regex InlineVersionAttrRegex();

    [GeneratedRegex("(" + NotWordBefore + "Version" + JsWs + "*=" + JsWs + "*\")([^\"]*)(\")", Ci)]
    private static partial Regex InlineVersionValueRegex();

    [GeneratedRegex(JsWs + @"*/?>\z")]
    private static partial Regex TagEndRegex();

    // --- nuget.config ---

    public static IReadOnlyList<NuGetSourceEntry> ParseNuGetConfig(string xml)
    {
        var clean = XmlCommentRegex().ReplaceLiteral(xml, "");
        var sources = new List<NuGetSourceEntry>();
        var disabled = new HashSet<string>(StringComparer.Ordinal);

        var disabledBlock = DisabledPackageSourcesRegex().Match(clean);
        if (disabledBlock.Success)
        {
            foreach (Match m in AddElementRegex().Matches(disabledBlock.Groups[1].Value))
            {
                var keyM = KeyAttrRegex().Match(m.Groups[1].Value);
                var valM = ValueAttrRegex().Match(m.Groups[1].Value);
                if (keyM.Success && (!valM.Success || valM.Groups[1].Value.ToLowerInvariant() == "true"))
                {
                    disabled.Add(keyM.Groups[1].Value.ToLowerInvariant());
                }
            }
        }

        var pkgSourcesBlock = PackageSourcesRegex().Match(clean);
        if (pkgSourcesBlock.Success)
        {
            foreach (Match m in SourceTokenRegex().Matches(pkgSourcesBlock.Groups[1].Value))
            {
                if (m.Groups[1].Value.ToLowerInvariant() == "clear")
                {
                    sources.Clear();
                    continue;
                }
                var keyM = KeyAttrRegex().Match(m.Groups[2].Value);
                var valM = ValueAttrRegex().Match(m.Groups[2].Value);
                if (keyM.Success && valM.Success)
                {
                    var name = JsTrim(keyM.Groups[1].Value);
                    sources.Add(new NuGetSourceEntry(name, JsTrim(valM.Groups[1].Value), !disabled.Contains(name.ToLowerInvariant())));
                }
            }
        }

        return sources;
    }

    public static NuGetConfigSourcesResult DiscoverNuGetConfigSources(IEnumerable<string> workspaceRoots)
    {
        foreach (var root in workspaceRoots)
        {
            foreach (var name in (ReadOnlySpan<string>)["nuget.config", "NuGet.Config", "NuGet.config"])
            {
                string candidate;
                try
                {
                    candidate = Path.Join(Path.GetFullPath(root.Length == 0 ? "." : root), name);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    break;
                }
                if (!File.Exists(candidate)) continue;
                try
                {
                    // readFileSync(..., 'utf8') keeps a BOM; File.ReadAllText would strip it.
                    var parsed = ParseNuGetConfig(new UTF8Encoding(false).GetString(File.ReadAllBytes(candidate)));
                    if (parsed.Count > 0)
                    {
                        return new NuGetConfigSourcesResult(candidate, parsed);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Continue searching.
                }
            }
        }
        return new NuGetConfigSourcesResult(null, [new NuGetSourceEntry("nuget.org", "https://api.nuget.org/v3/index.json", true)]);
    }

    // --- Versions ---

    public static bool IsPrereleaseVersion(string version) => version.Contains('-');

    public static int CompareNuGetVersions(string a, string b)
    {
        // 'x'.split('-', 2) splits on every '-' and keeps the first two pieces.
        var partsA = JsTrim(a).Split('-');
        var partsB = JsTrim(b).Split('-');
        var preA = partsA.Length > 1 ? partsA[1] : "";
        var preB = partsB.Length > 1 ? partsB[1] : "";
        var numsA = partsA[0].Split('.').Select(JsParseIntOrZero).ToArray();
        var numsB = partsB[0].Split('.').Select(JsParseIntOrZero).ToArray();
        var len = Math.Max(numsA.Length, numsB.Length);
        for (var i = 0; i < len; i++)
        {
            var va = i < numsA.Length ? numsA[i] : 0;
            var vb = i < numsB.Length ? numsB[i] : 0;
            if (va != vb)
            {
                var diff = va - vb;
                return diff >= int.MaxValue ? int.MaxValue : diff <= int.MinValue ? int.MinValue : (int)diff;
            }
        }
        if (preA.Length == 0 && preB.Length == 0) return 0;
        if (preA.Length == 0) return 1; // Stable > prerelease
        if (preB.Length == 0) return -1;
        return LocaleCompareEnNumericBase(preA, preB);
    }

    public static string FormatDownloadCount(long downloads)
    {
        if (downloads >= 1_000_000_000) return JsToFixed1(downloads / 1_000_000_000d) + "B";
        if (downloads >= 1_000_000) return JsToFixed1(downloads / 1_000_000d) + "M";
        if (downloads >= 1_000) return JsToFixed1(downloads / 1_000d) + "K";
        return downloads.ToString(CultureInfo.InvariantCulture);
    }

    // Number.prototype.toFixed(1) for a finite x >= 0: rounds the exact binary value half-up
    // (.NET "F1" rounds 1.25 to "1.2", JS gives "1.3").
    private static string JsToFixed1(double x)
    {
        var bits = BitConverter.DoubleToInt64Bits(x);
        var exponent = (int)((bits >> 52) & 0x7FF);
        var mantissa = bits & 0xF_FFFF_FFFF_FFFFL;
        if (exponent == 0) exponent = 1;
        else mantissa |= 1L << 52;
        exponent -= 1075; // x == mantissa * 2^exponent
        var tenths = new BigInteger(mantissa) * 10;
        BigInteger n;
        if (exponent >= 0)
        {
            n = tenths << exponent;
        }
        else
        {
            var den = BigInteger.One << -exponent;
            n = (tenths * 2 + den) / (den * 2);
        }
        var digits = n.ToString(CultureInfo.InvariantCulture).PadLeft(2, '0');
        return string.Concat(digits.AsSpan(0, digits.Length - 1), ".", digits.AsSpan(digits.Length - 1));
    }

    // --- HTTP ---

    private static async Task<JsonDocument> FetchJsonWithTimeoutAsync(string url, Uri? requestUri, int timeoutMs, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("Request aborted", cancellationToken);
        }
        using var timeoutCts = new CancellationTokenSource();
        // setTimeout clamps delays outside [1, 2^31-1] to 1ms.
        timeoutCts.CancelAfter(timeoutMs < 1 ? 1 : timeoutMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellationToken);
        try
        {
            using var request = requestUri is null ? new HttpRequestMessage(HttpMethod.Get, url) : new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    string.Create(CultureInfo.InvariantCulture, $"HTTP {(int)response.StatusCode} {response.ReasonPhrase} from {url}"),
                    null,
                    response.StatusCode);
            }
            var stream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                return await JsonDocument.ParseAsync(stream, default, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"Request timed out after {timeoutMs}ms"));
        }
    }

    public static async Task<IReadOnlyList<NuGetSearchResultItem>> SearchNuGetPackagesAsync(
        string query,
        NuGetClientOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var configured = options?.SearchUrl is { } s ? JsTrim(s) : "";
        var baseUrl = (configured.Length > 0 ? configured : DefaultNuGetSearchUrl).TrimEnd('?');
        var url = BuildUrlWithSearchParams(baseUrl,
        [
            ("q", JsTrim(query)),
            ("take", (options?.Take ?? 20).ToString(CultureInfo.InvariantCulture)),
            ("prerelease", options?.Prerelease == true ? "true" : "false"),
            ("semVerLevel", "2.0.0"),
        ]);

        // The query is already serialized exactly like URLSearchParams; keep System.Uri from re-canonicalizing it
        // (it would unescape %7E etc.) so the server sees the same bytes Node's fetch sends. With canonicalization off
        // System.Uri would treat a fragment as part of the query, so it is cut off here (fetch never sends it).
        var fragmentStart = url.IndexOf('#', StringComparison.Ordinal);
        var requestUri = new Uri(fragmentStart >= 0 ? url[..fragmentStart] : url, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
        using var payload = await FetchJsonWithTimeoutAsync(url, requestUri, options?.TimeoutMs ?? DefaultTimeoutMs, cancellationToken).ConfigureAwait(false);
        var data = GetJsProperty(payload.RootElement, "data");
        var results = new List<NuGetSearchResultItem>();
        if (data is not { } items) return results;
        if (items.ValueKind != JsonValueKind.Array) throw new InvalidDataException("payload.data.filter is not a function");

        foreach (var item in items.EnumerateArray())
        {
            if (GetJsProperty(item, "id") is not { ValueKind: JsonValueKind.String } idEl || idEl.GetString()!.Length == 0) continue;

            var description = GetJsProperty(item, "description") switch
            {
                null => "",
                { ValueKind: JsonValueKind.String } d => JsTrim(WhitespaceRunRegex().ReplaceLiteral(d.GetString()!, " ")),
                _ => throw new InvalidDataException("item.description.replace is not a function"),
            };

            var authors = GetJsProperty(item, "authors") switch
            {
                { ValueKind: JsonValueKind.Array } arr => arr.EnumerateArray().Select(JsValueToString).ToList(),
                { ValueKind: JsonValueKind.String } one => [one.GetString()!],
                _ => new List<string>(),
            };

            long totalDownloads = 0;
            if (GetJsProperty(item, "totalDownloads") is { ValueKind: JsonValueKind.Number } dl)
            {
                totalDownloads = dl.TryGetInt64(out var asLong) ? asLong : DoubleToInt64Saturating(dl.GetDouble());
            }

            var versions = new List<string>();
            switch (GetJsProperty(item, "versions"))
            {
                case null:
                    break;
                case { ValueKind: JsonValueKind.Array } arr:
                    foreach (var v in arr.EnumerateArray())
                    {
                        if (v.ValueKind == JsonValueKind.Null) throw new InvalidDataException("Cannot read properties of null (reading 'version')");
                        if (GetJsProperty(v, "version") is { } ver && IsJsTruthy(ver)) versions.Add(JsValueToString(ver));
                    }
                    break;
                default:
                    throw new InvalidDataException("item.versions.map is not a function");
            }

            results.Add(new NuGetSearchResultItem(
                Id: idEl.GetString()!,
                Version: GetJsProperty(item, "version") is { } version ? JsValueToString(version) : "",
                Description: description,
                Authors: authors,
                TotalDownloads: totalDownloads,
                Verified: GetJsProperty(item, "verified") is { } verified && IsJsTruthy(verified),
                Versions: versions));
        }
        return results;
    }

    public static async Task<NuGetPackageVersionsInfo> FetchNuGetPackageVersionsAsync(
        string packageId,
        NuGetClientOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var configured = options?.FlatContainerUrl is { } s ? JsTrim(s) : "";
        var baseUrl = (configured.Length > 0 ? configured : DefaultNuGetFlatContainerUrl).TrimEnd('/');
        var lowerId = EncodeUriComponent(JsTrim(packageId).ToLowerInvariant());
        var url = $"{baseUrl}/{lowerId}/index.json";

        using var payload = await FetchJsonWithTimeoutAsync(url, null, options?.TimeoutMs ?? DefaultTimeoutMs, cancellationToken).ConfigureAwait(false);
        var raw = new List<string>();
        switch (GetJsProperty(payload.RootElement, "versions"))
        {
            case null:
                break;
            case { ValueKind: JsonValueKind.Array } arr:
                foreach (var v in arr.EnumerateArray())
                {
                    if (v.ValueKind != JsonValueKind.String) throw new InvalidDataException("a.trim is not a function");
                    raw.Add(v.GetString()!);
                }
                break;
            case { ValueKind: JsonValueKind.String } str:
                // [...'abc'] spreads a string into its code points.
                foreach (var rune in str.GetString()!.EnumerateRunes()) raw.Add(rune.ToString());
                break;
            default:
                throw new InvalidDataException("payload.versions is not iterable");
        }

        // Array.prototype.sort is stable; Enumerable.Order is stable too (List.Sort is not).
        var versions = raw.Order(Comparer<string>.Create(CompareNuGetVersions)).ToList();
        var stable = versions.Where(v => !IsPrereleaseVersion(v)).ToList();
        return new NuGetPackageVersionsInfo(
            Id: JsTrim(packageId),
            Versions: versions,
            LatestStable: stable.Count > 0 ? stable[^1] : null,
            LatestPrerelease: versions.Count > 0 ? versions[^1] : null);
    }

    // --- CPM-Aware XML Editing Helpers ---

    public static NuGetXmlEditResult UpsertCpmPackageVersion(string xml, string packageId, string version)
    {
        var eol = xml.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        if (FindCpmPackageVersionValue(xml, packageId) is (var valueStart, var valueEnd))
        {
            // existingRe.Replace(xml, m => m[2] == version ? m[0] : m[1] + version + m[3], 1), where m[1] ends and
            // m[3] starts around the Version attribute value.
            if (xml.AsSpan(valueStart, valueEnd - valueStart).SequenceEqual(version))
                return new NuGetXmlEditResult(false, xml, "unchanged");
            var next = string.Concat(xml.AsSpan(0, valueStart), version, xml.AsSpan(valueEnd));
            return new NuGetXmlEditResult(next != xml, next, "updated");
        }

        var newElem = $"    <PackageVersion Include=\"{packageId}\" Version=\"{version}\" />";
        // Insert before </ItemGroup> that contains PackageVersion, or before </Project>
        var itemGroupRe = PackageVersionItemGroupRegex();
        if (itemGroupRe.IsMatch(xml))
        {
            var next = JsReplaceFirst(itemGroupRe, xml, $"$1{newElem}{eol}$2");
            return new NuGetXmlEditResult(true, next, "added");
        }

        var closeProjRe = CloseProjectRegex();
        if (closeProjRe.IsMatch(xml))
        {
            var block = $"  <ItemGroup>{eol}{newElem}{eol}  </ItemGroup>{eol}";
            var next = JsReplaceFirst(closeProjRe, xml, $"{block}$1");
            return new NuGetXmlEditResult(true, next, "added");
        }

        return new NuGetXmlEditResult(false, xml, "unchanged");
    }

    public static NuGetXmlEditResult UpsertCsprojPackageReference(string xml, string packageId, string? version)
    {
        var eol = xml.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (FindCsprojPackageReferenceTag(xml, packageId) is (var tagStart, var tagEnd))
        {
            var action = "unchanged";
            var tag = xml[tagStart..tagEnd];
            string replacement;
            if (version is null)
            {
                // CPM mode: strip inline Version attribute if present
                replacement = InlineVersionAttrWithLeadingWsRegex().ReplaceLiteral(tag, "", 1);
                if (replacement != tag) action = "updated";
            }
            else if (InlineVersionAttrRegex().IsMatch(tag))
            {
                replacement = InlineVersionValueRegex().Replace(tag, m =>
                {
                    if (m.Groups[2].Value == version) return m.Value;
                    action = "updated";
                    return m.Groups[1].Value + version + m.Groups[3].Value;
                }, 1);
            }
            else
            {
                action = "updated";
                replacement = TagEndRegex().Replace(tag, m => $" Version=\"{version}\"{m.Value}", 1);
            }
            var next = string.Concat(xml.AsSpan(0, tagStart), replacement, xml.AsSpan(tagEnd));
            return new NuGetXmlEditResult(next != xml, next, action);
        }

        var newElem = version is null
            ? $"    <PackageReference Include=\"{packageId}\" />"
            : $"    <PackageReference Include=\"{packageId}\" Version=\"{version}\" />";

        var pkgGroupRe = PackageReferenceItemGroupRegex();
        if (pkgGroupRe.IsMatch(xml))
        {
            var next = JsReplaceFirst(pkgGroupRe, xml, $"$1{newElem}{eol}$2");
            return new NuGetXmlEditResult(true, next, "added");
        }

        var closeProjRe = CloseProjectRegex();
        if (closeProjRe.IsMatch(xml))
        {
            var block = $"  <ItemGroup>{eol}{newElem}{eol}  </ItemGroup>{eol}";
            var next = JsReplaceFirst(closeProjRe, xml, $"{block}$1");
            return new NuGetXmlEditResult(true, next, "added");
        }

        return new NuGetXmlEditResult(false, xml, "unchanged");
    }

    public static NuGetXmlRemoveResult RemoveCsprojPackageReference(string xml, string packageId) =>
        RemoveElement(xml, "PackageReference", packageId);

    public static NuGetXmlRemoveResult RemoveCpmPackageVersion(string xml, string packageId) =>
        RemoveElement(xml, "PackageVersion", packageId);

    private static NuGetXmlRemoveResult RemoveElement(string xml, string elementName, string packageId)
    {
        // Regex-free equivalent of Replace(xml, "") with the formerly runtime-built pattern
        // JsMultilineStart[ \t]*<E(?!W)[^>]*?Include JsWs*=JsWs*"<escaped id>"[^>]*?(?:/>|>[\s\S]*?</E>)[ \t]*\r?\n? (Ci):
        // every non-overlapping match starting at a JS line start is removed.
        StringBuilder? sb = null;
        int copied = 0;
        int start = 0;
        while (start >= 0 && start <= xml.Length)
        {
            if (CiXmlScanner.IsJsLineStart(xml, start)
                && MatchFullPackageElement(xml, start, elementName, packageId) is var end and >= 0)
            {
                sb ??= new StringBuilder(xml.Length);
                sb.Append(xml, copied, start - copied);
                copied = start = end;
                continue;
            }
            start = CiXmlScanner.NextJsLineStart(xml, start);
        }
        if (sb is null) return new NuGetXmlRemoveResult(false, xml);
        sb.Append(xml, copied, xml.Length - copied);
        var next = sb.ToString();
        return new NuGetXmlRemoveResult(next != xml, next);
    }

    /// <summary>
    /// The element removed by <see cref="RemoveElement"/> starting at line start <paramref name="start"/>:
    /// <c>[ \t]*&lt;E(?!W)[^&gt;]*?Include JsWs*=JsWs*"id"[^&gt;]*?(?:/&gt;|&gt;[\s\S]*?&lt;/E&gt;)[ \t]*\r?\n?</c>.
    /// Returns the match end, or -1.
    /// </summary>
    private static int MatchFullPackageElement(string xml, int start, string elementName, string packageId)
    {
        int lt = CiXmlScanner.SkipSpacesAndTabs(xml, start);
        if (lt >= xml.Length || xml[lt] != '<') return -1;
        int afterName = CiXmlScanner.MatchOpenTagName(xml, lt, elementName);
        if (afterName < 0) return -1;
        // Lazy [^>]*? before Include: try every attribute position up to the first '>' in order.
        int limit = CiXmlScanner.IndexOfOrEnd(xml, '>', afterName);
        for (int q = afterName; q < limit; q++)
        {
            int afterId = CiXmlScanner.MatchQuotedAttr(xml, q, "Include", packageId);
            if (afterId < 0) continue;
            // Lazy [^>]*? then (?:/>|>...): the only candidates are "/>" ending at, or ">" at, the first '>'.
            int gt = xml.IndexOf('>', afterId);
            if (gt < 0) continue;
            int end;
            if (gt - 1 >= afterId && xml[gt - 1] == '/')
            {
                end = gt + 1;
            }
            else
            {
                int close = CiXmlScanner.IndexOfCloseTag(xml, gt + 1, elementName);
                if (close < 0) continue;
                end = close + elementName.Length + 3;
            }
            return CiXmlScanner.SkipTrailingLineBreak(xml, end);
        }
        return -1;
    }

    /// <summary>
    /// The first match of <c>(&lt;PackageVersion(?!W)[^&gt;]*?Include JsWs*=JsWs*"id"[^&gt;]*?Version JsWs*=JsWs*")([^"]*)("[^&gt;]*?/?&gt;)</c>
    /// (Ci); returns the bounds of group 2 (the Version value).
    /// </summary>
    internal static (int ValueStart, int ValueEnd)? FindCpmPackageVersionValue(string xml, string packageId)
    {
        for (int lt = xml.IndexOf('<'); lt >= 0; lt = xml.IndexOf('<', lt + 1))
        {
            int afterName = CiXmlScanner.MatchOpenTagName(xml, lt, "PackageVersion");
            if (afterName < 0) continue;
            int limit = CiXmlScanner.IndexOfOrEnd(xml, '>', afterName);
            for (int q = afterName; q < limit; q++)
            {
                int afterId = CiXmlScanner.MatchQuotedAttr(xml, q, "Include", packageId);
                if (afterId < 0) continue;
                // Second lazy [^>]*?: Version may start anywhere before the next '>' (the value itself may cross '>').
                int limit2 = CiXmlScanner.IndexOfOrEnd(xml, '>', afterId);
                for (int v = afterId; v < limit2; v++)
                {
                    int valueStart = CiXmlScanner.MatchAttrOpenQuote(xml, v, "Version");
                    if (valueStart < 0) continue;
                    // ([^"]*)" is deterministic; ("[^>]*?/?>) then only needs a '>' after the closing quote.
                    int valueEnd = xml.IndexOf('"', valueStart);
                    if (valueEnd < 0 || xml.IndexOf('>', valueEnd + 1) < 0) continue;
                    return (valueStart, valueEnd);
                }
            }
        }
        return null;
    }

    /// <summary>
    /// The first match of <c>&lt;PackageReference(?!W)[^&gt;]*?Include JsWs*=JsWs*"id"[^&gt;]*/?&gt;</c> (Ci): the tag bounds.
    /// </summary>
    internal static (int Start, int End)? FindCsprojPackageReferenceTag(string xml, string packageId)
    {
        for (int lt = xml.IndexOf('<'); lt >= 0; lt = xml.IndexOf('<', lt + 1))
        {
            int afterName = CiXmlScanner.MatchOpenTagName(xml, lt, "PackageReference");
            if (afterName < 0) continue;
            int limit = CiXmlScanner.IndexOfOrEnd(xml, '>', afterName);
            for (int q = afterName; q < limit; q++)
            {
                int afterId = CiXmlScanner.MatchQuotedAttr(xml, q, "Include", packageId);
                if (afterId < 0) continue;
                // Greedy [^>]*/?> ends right after the first '>'.
                int gt = xml.IndexOf('>', afterId);
                if (gt < 0) continue;
                return (lt, gt + 1);
            }
        }
        return null;
    }

    // --- JS semantics helpers ---

    private static readonly char[] JsTrimChars =
    [
        '\t', '\n', '\v', '\f', '\r', ' ', '\u00a0', '\u1680', '\u2000', '\u2001', '\u2002', '\u2003', '\u2004', '\u2005',
        '\u2006', '\u2007', '\u2008', '\u2009', '\u200a', '\u2028', '\u2029', '\u202f', '\u205f', '\u3000', '\ufeff',
    ];

    // String.prototype.trim(): JS WhiteSpace + LineTerminator (includes U+FEFF, excludes U+0085).
    private static string JsTrim(string value) => value.Trim(JsTrimChars);

    // Number.parseInt(n, 10) || 0
    private static double JsParseIntOrZero(string s)
    {
        var i = 0;
        while (i < s.Length && Array.IndexOf(JsTrimChars, s[i]) >= 0) i++;
        var negative = false;
        if (i < s.Length && s[i] is '+' or '-')
        {
            negative = s[i] == '-';
            i++;
        }
        var start = i;
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        if (i == start) return 0;
        var value = double.Parse(s.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture);
        // -0 || 0 -> 0
        return negative ? (value == 0 ? 0 : -value) : value;
    }

    // String.prototype.replace(regex, templateString) for a non-global regex: first match, JS GetSubstitution rules.
    private static string JsReplaceFirst(Regex regex, string input, string template)
    {
        var captureCount = regex.GetGroupNumbers().Length - 1;
        return regex.Replace(input, m => JsGetSubstitution(m, input, template, captureCount), 1);
    }

    private static string JsGetSubstitution(Match m, string input, string template, int captureCount)
    {
        var sb = new StringBuilder(template.Length + m.Length);
        var i = 0;
        while (i < template.Length)
        {
            var ch = template[i];
            if (ch != '$' || i + 1 >= template.Length)
            {
                sb.Append(ch);
                i++;
                continue;
            }
            var next = template[i + 1];
            switch (next)
            {
                case '$':
                    sb.Append('$');
                    i += 2;
                    continue;
                case '&':
                    sb.Append(m.Value);
                    i += 2;
                    continue;
                case '`':
                    sb.Append(input, 0, m.Index);
                    i += 2;
                    continue;
                case '\'':
                    sb.Append(input, m.Index + m.Length, input.Length - (m.Index + m.Length));
                    i += 2;
                    continue;
            }
            if (char.IsAsciiDigit(next))
            {
                var digitCount = i + 2 < template.Length && char.IsAsciiDigit(template[i + 2]) ? 2 : 1;
                var index = digitCount == 2 ? (next - '0') * 10 + (template[i + 2] - '0') : next - '0';
                if (index > captureCount && digitCount == 2)
                {
                    digitCount = 1;
                    index = next - '0';
                }
                if (index >= 1 && index <= captureCount)
                {
                    var group = m.Groups[index];
                    if (group.Success) sb.Append(group.Value);
                }
                else
                {
                    sb.Append(template, i, 1 + digitCount);
                }
                i += 1 + digitCount;
                continue;
            }
            // "$<" without named groups and any other "$x" stay literal.
            sb.Append('$');
            i++;
        }
        return sb.ToString();
    }

    // encodeURIComponent: keeps A-Z a-z 0-9 - _ . ! ~ * ' ( ); UTF-8 percent-encodes the rest; lone surrogates throw.
    private static string EncodeUriComponent(string value)
    {
        var sb = new StringBuilder(value.Length);
        Span<byte> utf8 = stackalloc byte[4];
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsAsciiLetterOrDigit(ch) || "-_.!~*'()".Contains(ch))
            {
                sb.Append(ch);
                continue;
            }
            Rune rune;
            if (char.IsHighSurrogate(ch) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                rune = new Rune(ch, value[i + 1]);
                i++;
            }
            else if (char.IsSurrogate(ch))
            {
                throw new UriFormatException("URI malformed");
            }
            else
            {
                rune = new Rune(ch);
            }
            var n = rune.EncodeToUtf8(utf8);
            for (var k = 0; k < n; k++) sb.Append('%').Append(utf8[k].ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    // new URL(base) + url.searchParams.set(...) for each pair + url.toString().
    private static string BuildUrlWithSearchParams(string baseUrl, IReadOnlyList<(string Name, string Value)> sets)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            throw new UriFormatException($"Invalid URL: {baseUrl}");
        }
        var query = uri.Query;
        var pairs = ParseFormUrlEncoded(query.Length > 0 ? query[1..] : "");
        foreach (var (name, value) in sets)
        {
            var first = pairs.FindIndex(p => p.Name == name);
            if (first < 0)
            {
                pairs.Add((name, value));
                continue;
            }
            pairs[first] = (name, value);
            for (var k = pairs.Count - 1; k > first; k--)
            {
                if (pairs[k].Name == name) pairs.RemoveAt(k);
            }
        }
        var sb = new StringBuilder(uri.GetLeftPart(UriPartial.Path));
        sb.Append('?');
        for (var k = 0; k < pairs.Count; k++)
        {
            if (k > 0) sb.Append('&');
            AppendFormUrlEncoded(sb, pairs[k].Name);
            sb.Append('=');
            AppendFormUrlEncoded(sb, pairs[k].Value);
        }
        sb.Append(uri.Fragment);
        return sb.ToString();
    }

    private static List<(string Name, string Value)> ParseFormUrlEncoded(string input)
    {
        var pairs = new List<(string Name, string Value)>();
        foreach (var sequence in input.Split('&'))
        {
            if (sequence.Length == 0) continue;
            var eq = sequence.IndexOf('=', StringComparison.Ordinal);
            var name = eq >= 0 ? sequence[..eq] : sequence;
            var value = eq >= 0 ? sequence[(eq + 1)..] : "";
            pairs.Add((PercentDecode(name.Replace('+', ' ')), PercentDecode(value.Replace('+', ' '))));
        }
        return pairs;
    }

    private static string PercentDecode(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var output = new List<byte>(bytes.Length);
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == '%' && i + 2 < bytes.Length && char.IsAsciiHexDigit((char)bytes[i + 1]) && char.IsAsciiHexDigit((char)bytes[i + 2]))
            {
                output.Add(byte.Parse(Encoding.ASCII.GetString(bytes, i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                i += 2;
            }
            else
            {
                output.Add(bytes[i]);
            }
        }
        return Encoding.UTF8.GetString([.. output]);
    }

    private static void AppendFormUrlEncoded(StringBuilder sb, string value)
    {
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            if (b == 0x20) sb.Append('+');
            else if (b is (byte)'*' or (byte)'-' or (byte)'.' or (byte)'_' || char.IsAsciiLetterOrDigit((char)b)) sb.Append((char)b);
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
    }

    // obj.prop for a JSON value: null/undefined -> null; null receiver throws like JS.
    private static JsonElement? GetJsProperty(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            throw new InvalidDataException($"Cannot read properties of null (reading '{name}')");
        }
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null)
        {
            return value;
        }
        return null;
    }

    private static bool IsJsTruthy(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.Object or JsonValueKind.Array => true,
        JsonValueKind.String => element.GetString()!.Length > 0,
        JsonValueKind.Number => element.GetDouble() is var d && d != 0 && !double.IsNaN(d),
        _ => false,
    };

    private static string JsValueToString(JsonElement element) =>
        element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText();

    private static long DoubleToInt64Saturating(double value)
    {
        if (double.IsNaN(value)) return 0;
        if (value >= long.MaxValue) return long.MaxValue;
        if (value <= long.MinValue) return long.MinValue;
        return (long)value;
    }

    // a.localeCompare(b, 'en', { numeric: true, sensitivity: 'base' }) under ICU root collation, without ICU
    // (InvariantGlobalization). ASCII is exact: control chars are ignorable, punctuation/symbols sort in CLDR
    // root order before digits, digit runs compare by numeric value (leading zeros ignored), letters compare
    // case-insensitively. Non-ASCII characters sort after letters by lower-cased code unit.
    private const string AsciiPunctuationOrder = "\t\n\v\f\r _-,;:!?.'\"()[]{}@*/\\&#%`^+<=>|~$";
    private const int DigitRank = 100;
    private const int LetterRankBase = 200;
    private const int NonAsciiRankBase = 1000;

    private static int CollationRank(char ch)
    {
        if (ch >= 0x80) return NonAsciiRankBase + char.ToLowerInvariant(ch);
        if (char.IsAsciiLetter(ch)) return LetterRankBase + (char.ToLowerInvariant(ch) - 'a');
        var p = AsciiPunctuationOrder.IndexOf(ch, StringComparison.Ordinal);
        return p >= 0 ? 1 + p : 0; // 0 = completely ignorable control character
    }

    private static int LocaleCompareEnNumericBase(string a, string b)
    {
        var i = 0;
        var j = 0;
        while (true)
        {
            var (rankA, numA) = NextCollationKey(a, ref i);
            var (rankB, numB) = NextCollationKey(b, ref j);
            if (rankA != rankB) return rankA < rankB ? -1 : 1;
            if (rankA < 0) return 0; // both exhausted
            if (numA is not null && numB is not null)
            {
                if (numA.Length != numB.Length) return numA.Length < numB.Length ? -1 : 1;
                var c = string.CompareOrdinal(numA, numB);
                if (c != 0) return c < 0 ? -1 : 1;
            }
        }
    }

    // Returns (-1, null) at end of input; (DigitRank, digitsWithoutLeadingZeros) for a digit run; (rank, null) otherwise.
    private static (int Rank, string? Number) NextCollationKey(string s, ref int index)
    {
        while (index < s.Length)
        {
            var ch = s[index];
            if (char.IsAsciiDigit(ch))
            {
                var start = index;
                while (index < s.Length && char.IsAsciiDigit(s[index])) index++;
                var digits = s[start..index].TrimStart('0');
                return (DigitRank, digits.Length == 0 ? "0" : digits);
            }
            index++;
            var rank = CollationRank(ch);
            if (rank != 0) return (rank, null);
        }
        return (-1, null);
    }
}
