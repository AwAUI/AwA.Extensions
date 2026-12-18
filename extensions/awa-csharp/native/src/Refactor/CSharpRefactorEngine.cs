// Port of src/refactor/csharpRefactorEngine.ts.
// Pure, zero-dependency C# 1..15 refactoring & code generation text transformation engines:
// 1. Organize Usings (sort System.* first, deduplicate, remove provably unused)
// 2. Convert Namespace Style (block-scoped <-> file-scoped)
// 3. Generate Constructor (with optional ArgumentNullException.ThrowIfNull)
// 4. Generate XML Documentation Comment (<summary>, <typeparam>, <param>, <returns>)
// 5. Extract Interface (public members -> I<ClassName> + base list wiring)
// 6. Implement Interface (missing member stubs from workspace/local interfaces)
// 7. Add Missing Using (90+ .NET BCL types + workspace symbol map)
// 8. Toggle Async / Sync Method (void <-> async Task, T <-> async Task<T>)

using System.Text.RegularExpressions;
using static AwaCSharp.CSharpAstLite;

namespace AwaCSharp;

public sealed record OrganizeUsingsOptions
{
    public bool SortSystemFirst { get; init; } = true;
    public bool RemoveUnused { get; init; } = true;
    /// <summary>Namespace → type names declared in the workspace (TS <c>Map&lt;string, Set&lt;string&gt;&gt;</c>).</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>>? WorkspaceNamespaceTypes { get; init; }
}

public sealed record OrganizeUsingsResult(bool Changed, string Text, int KeptCount, int RemovedCount, IReadOnlyList<string> RemovedUsings);

/// <param name="FromStyle">'block-scoped' | 'file-scoped' | 'none'.</param>
/// <param name="ToStyle">'block-scoped' | 'file-scoped' | 'none'.</param>
public sealed record ConvertNamespaceResult(bool Changed, string Text, string FromStyle, string ToStyle, string? NamespaceName);

public sealed record GenerateConstructorOptions
{
    public int CursorLine { get; init; }
    /// <summary>null = all eligible members; an empty list selects nothing (TS truthiness of <c>[]</c>).</summary>
    public IReadOnlyList<string>? SelectedMemberNames { get; init; }
    public bool GenerateNullChecks { get; init; } = true;
}

public sealed record GenerateConstructorResult(bool Changed, string Text, string? TypeName, IReadOnlyList<string> MemberNames);

public sealed record GenerateXmlDocResult(bool Changed, string Text, string? TargetKind, string? TargetName);

public sealed record ExtractInterfaceOptions
{
    /// <summary>null or empty → <c>I{TypeName}</c>.</summary>
    public string? InterfaceName { get; init; }
}

public sealed record ExtractInterfaceResult(bool Changed, string Text, string? InterfaceName, string? InterfaceCode, IReadOnlyList<string> ExtractedMembers);

public sealed record ImplementInterfaceResult(bool Changed, string Text, IReadOnlyList<string> ImplementedInterfaces, IReadOnlyList<string> AddedMembers);

public sealed record AddMissingUsingOptions
{
    public string? PreferredNamespace { get; init; }
    /// <summary>Symbol → candidate namespaces from the workspace (TS <c>Map&lt;string, string[]&gt;</c>).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? WorkspaceSymbolToNamespaces { get; init; }
    public bool SortSystemFirst { get; init; } = true;
}

public sealed record AddMissingUsingResult(bool Changed, string Text, string Symbol, string? ResolvedNamespace, IReadOnlyList<string> Candidates, bool AlreadyImported);

/// <summary>Return shape of TS <c>insertUsingDirective</c>.</summary>
public sealed record InsertUsingDirectiveResult(bool Changed, string Text, bool AlreadyImported);

public sealed record ToggleAsyncMethodOptions
{
    public bool SortSystemFirst { get; init; } = true;
}

/// <param name="Direction">'sync-to-async' | 'async-to-sync' | 'none'.</param>
public sealed record ToggleAsyncMethodResult(bool Changed, string Text, string? MethodName, string Direction, bool AddedTasksUsing);

public static partial class CSharpRefactorEngine
{
    // Comprehensive built-in .NET BCL type-to-namespace catalog (100+ core types)
    public static readonly IReadOnlyDictionary<string, string> BclTypeToNamespace = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // System
        ["Action"] = "System",
        ["ArgumentException"] = "System",
        ["ArgumentNullException"] = "System",
        ["ArgumentOutOfRangeException"] = "System",
        ["Array"] = "System",
        ["BitConverter"] = "System",
        ["Buffer"] = "System",
        ["Console"] = "System",
        ["Convert"] = "System",
        ["DateOnly"] = "System",
        ["DateTime"] = "System",
        ["DateTimeOffset"] = "System",
        ["Environment"] = "System",
        ["EventArgs"] = "System",
        ["EventHandler"] = "System",
        ["Exception"] = "System",
        ["Func"] = "System",
        ["GC"] = "System",
        ["Guid"] = "System",
        ["IAsyncDisposable"] = "System",
        ["IComparable"] = "System",
        ["IDisposable"] = "System",
        ["IEquatable"] = "System",
        ["IFormatProvider"] = "System",
        ["InvalidOperationException"] = "System",
        ["Lazy"] = "System",
        ["Math"] = "System",
        ["Memory"] = "System",
        ["NotImplementedException"] = "System",
        ["NotSupportedException"] = "System",
        ["OperatingSystem"] = "System",
        ["Predicate"] = "System",
        ["Random"] = "System",
        ["ReadOnlyMemory"] = "System",
        ["ReadOnlySpan"] = "System",
        ["Span"] = "System",
        ["StringComparer"] = "System",
        ["StringComparison"] = "System",
        ["TimeOnly"] = "System",
        ["TimeProvider"] = "System",
        ["TimeSpan"] = "System",
        ["Uri"] = "System",
        ["Version"] = "System",

        // System.Collections.Generic
        ["Comparer"] = "System.Collections.Generic",
        ["Dictionary"] = "System.Collections.Generic",
        ["EqualityComparer"] = "System.Collections.Generic",
        ["HashSet"] = "System.Collections.Generic",
        ["IAsyncEnumerable"] = "System.Collections.Generic",
        ["ICollection"] = "System.Collections.Generic",
        ["IDictionary"] = "System.Collections.Generic",
        ["IEnumerable"] = "System.Collections.Generic",
        ["IEnumerator"] = "System.Collections.Generic",
        ["IList"] = "System.Collections.Generic",
        ["IReadOnlyCollection"] = "System.Collections.Generic",
        ["IReadOnlyDictionary"] = "System.Collections.Generic",
        ["IReadOnlyList"] = "System.Collections.Generic",
        ["IReadOnlySet"] = "System.Collections.Generic",
        ["KeyNotFoundException"] = "System.Collections.Generic",
        ["KeyValuePair"] = "System.Collections.Generic",
        ["LinkedList"] = "System.Collections.Generic",
        ["List"] = "System.Collections.Generic",
        ["PriorityQueue"] = "System.Collections.Generic",
        ["Queue"] = "System.Collections.Generic",
        ["SortedDictionary"] = "System.Collections.Generic",
        ["SortedSet"] = "System.Collections.Generic",
        ["Stack"] = "System.Collections.Generic",

        // System.Collections.Concurrent
        ["BlockingCollection"] = "System.Collections.Concurrent",
        ["ConcurrentBag"] = "System.Collections.Concurrent",
        ["ConcurrentDictionary"] = "System.Collections.Concurrent",
        ["ConcurrentQueue"] = "System.Collections.Concurrent",
        ["ConcurrentStack"] = "System.Collections.Concurrent",

        // System.Collections.Immutable
        ["ImmutableArray"] = "System.Collections.Immutable",
        ["ImmutableDictionary"] = "System.Collections.Immutable",
        ["ImmutableHashSet"] = "System.Collections.Immutable",
        ["ImmutableList"] = "System.Collections.Immutable",

        // System.Collections.Frozen
        ["FrozenDictionary"] = "System.Collections.Frozen",
        ["FrozenSet"] = "System.Collections.Frozen",

        // System.Linq
        ["Enumerable"] = "System.Linq",
        ["IGrouping"] = "System.Linq",
        ["ILookup"] = "System.Linq",
        ["IOrderedEnumerable"] = "System.Linq",
        ["IQueryable"] = "System.Linq",

        // System.Text
        ["Encoding"] = "System.Text",
        ["Rune"] = "System.Text",
        ["StringBuilder"] = "System.Text",

        // System.Text.Json
        ["JsonDocument"] = "System.Text.Json",
        ["JsonElement"] = "System.Text.Json",
        ["JsonException"] = "System.Text.Json",
        ["JsonSerializer"] = "System.Text.Json",
        ["JsonSerializerOptions"] = "System.Text.Json",
        ["Utf8JsonReader"] = "System.Text.Json",
        ["Utf8JsonWriter"] = "System.Text.Json",

        // System.Text.Json.Serialization
        ["JsonConverter"] = "System.Text.Json.Serialization",
        ["JsonIgnoreAttribute"] = "System.Text.Json.Serialization",
        ["JsonIgnore"] = "System.Text.Json.Serialization",
        ["JsonPropertyName"] = "System.Text.Json.Serialization",
        ["JsonPropertyNameAttribute"] = "System.Text.Json.Serialization",
        ["JsonSerializable"] = "System.Text.Json.Serialization",
        ["JsonSerializerContext"] = "System.Text.Json.Serialization",
        ["JsonSourceGenerationOptions"] = "System.Text.Json.Serialization",

        // System.Text.RegularExpressions
        ["Capture"] = "System.Text.RegularExpressions",
        ["GeneratedRegex"] = "System.Text.RegularExpressions",
        ["Match"] = "System.Text.RegularExpressions",
        ["Regex"] = "System.Text.RegularExpressions",
        ["RegexOptions"] = "System.Text.RegularExpressions",

        // System.Threading & System.Threading.Tasks
        ["CancellationToken"] = "System.Threading",
        ["CancellationTokenSource"] = "System.Threading",
        ["Interlocked"] = "System.Threading",
        ["Lock"] = "System.Threading",
        ["ManualResetEventSlim"] = "System.Threading",
        ["PeriodicTimer"] = "System.Threading",
        ["ReaderWriterLockSlim"] = "System.Threading",
        ["SemaphoreSlim"] = "System.Threading",
        ["Thread"] = "System.Threading",
        ["Channel"] = "System.Threading.Channels",
        ["ChannelReader"] = "System.Threading.Channels",
        ["ChannelWriter"] = "System.Threading.Channels",
        ["Parallel"] = "System.Threading.Tasks",
        ["Task"] = "System.Threading.Tasks",
        ["TaskCompletionSource"] = "System.Threading.Tasks",
        ["ValueTask"] = "System.Threading.Tasks",

        // System.IO
        ["BinaryReader"] = "System.IO",
        ["BinaryWriter"] = "System.IO",
        ["Directory"] = "System.IO",
        ["DirectoryInfo"] = "System.IO",
        ["File"] = "System.IO",
        ["FileInfo"] = "System.IO",
        ["FileMode"] = "System.IO",
        ["FileStream"] = "System.IO",
        ["IOException"] = "System.IO",
        ["MemoryStream"] = "System.IO",
        ["Path"] = "System.IO",
        ["Stream"] = "System.IO",
        ["StreamReader"] = "System.IO",
        ["StreamWriter"] = "System.IO",
        ["TextReader"] = "System.IO",
        ["TextWriter"] = "System.IO",

        // System.Net & System.Net.Http
        ["HttpClient"] = "System.Net.Http",
        ["HttpContent"] = "System.Net.Http",
        ["HttpMethod"] = "System.Net.Http",
        ["HttpRequestException"] = "System.Net.Http",
        ["HttpRequestMessage"] = "System.Net.Http",
        ["HttpResponseMessage"] = "System.Net.Http",
        ["StringContent"] = "System.Net.Http",
        ["HttpStatusCode"] = "System.Net",
        ["IPAddress"] = "System.Net",
        ["IPEndPoint"] = "System.Net",

        // System.Diagnostics
        ["Activity"] = "System.Diagnostics",
        ["Debug"] = "System.Diagnostics",
        ["Debugger"] = "System.Diagnostics",
        ["Process"] = "System.Diagnostics",
        ["ProcessStartInfo"] = "System.Diagnostics",
        ["Stopwatch"] = "System.Diagnostics",
        ["Trace"] = "System.Diagnostics",
        ["NotNullWhen"] = "System.Diagnostics.CodeAnalysis",
        ["MaybeNullWhen"] = "System.Diagnostics.CodeAnalysis",
        ["DynamicallyAccessedMembers"] = "System.Diagnostics.CodeAnalysis",

        // System.Globalization & Security & Xml & Reflection & Interop
        ["CultureInfo"] = "System.Globalization",
        ["NumberStyles"] = "System.Globalization",
        ["Assembly"] = "System.Reflection",
        ["MethodInfo"] = "System.Reflection",
        ["PropertyInfo"] = "System.Reflection",
        ["RuntimeInformation"] = "System.Runtime.InteropServices",
        ["Marshal"] = "System.Runtime.InteropServices",
        ["HashAlgorithmName"] = "System.Security.Cryptography",
        ["IncrementalHash"] = "System.Security.Cryptography",
        ["RandomNumberGenerator"] = "System.Security.Cryptography",
        ["SHA256"] = "System.Security.Cryptography",
        ["XmlDocument"] = "System.Xml",
        ["XmlReader"] = "System.Xml",
        ["XAttribute"] = "System.Xml.Linq",
        ["XDocument"] = "System.Xml.Linq",
        ["XElement"] = "System.Xml.Linq",
        ["XName"] = "System.Xml.Linq",

        // Testing & DI & Logging & AwAUI
        ["Assert"] = "Xunit",
        ["Fact"] = "Xunit",
        ["InlineData"] = "Xunit",
        ["Theory"] = "Xunit",
        ["IServiceCollection"] = "Microsoft.Extensions.DependencyInjection",
        ["IServiceProvider"] = "Microsoft.Extensions.DependencyInjection",
        ["ILogger"] = "Microsoft.Extensions.Logging",
        ["ILoggerFactory"] = "Microsoft.Extensions.Logging",
        ["LogLevel"] = "Microsoft.Extensions.Logging",
        ["LoggerMessage"] = "Microsoft.Extensions.Logging",
        ["IConfiguration"] = "Microsoft.Extensions.Configuration",
        ["ComponentBase"] = "AwAUI.Components",
        ["Parameter"] = "AwAUI.Components",
    };

    // Known identifiers & extension methods per BCL namespace for provably-unused detection
    private static readonly Dictionary<string, List<string>> KnownNamespaceMembers = BuildKnownNamespaceMembers();

    private static Dictionary<string, List<string>> BuildKnownNamespaceMembers()
    {
        var known = new Dictionary<string, List<string>>(StringComparer.Ordinal)
        {
            ["System.Linq"] =
            [
                "Where", "Select", "SelectMany", "First", "FirstOrDefault", "Single", "SingleOrDefault",
                "Last", "LastOrDefault", "Any", "All", "Count", "LongCount", "Sum", "Min", "Max", "Average",
                "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "GroupBy", "Distinct", "DistinctBy",
                "ToList", "ToArray", "ToDictionary", "ToHashSet", "ToLookup", "Skip", "Take", "TakeWhile", "SkipWhile",
                "Concat", "Union", "Intersect", "Except", "Zip", "Aggregate", "OfType", "Cast", "Contains", "SequenceEqual",
                "Enumerable", "IQueryable", "IGrouping", "ILookup", "IOrderedEnumerable",
            ],
        };
        // Populate from BclTypeToNamespace automatically
        foreach (var (typeName, ns) in BclTypeToNamespace)
        {
            if (!known.TryGetValue(ns, out var list))
            {
                list = [];
                known[ns] = list;
            }
            if (!list.Contains(typeName))
            {
                list.Add(typeName);
            }
        }
        return known;
    }

    private static readonly HashSet<string> ValueTypes = new(StringComparer.Ordinal)
    {
        "bool", "byte", "sbyte", "char", "decimal", "double", "float",
        "int", "uint", "long", "ulong", "short", "ushort", "nint", "nuint",
        "Guid", "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "TimeSpan",
        "CancellationToken", "Index", "Range",
    };

    // /<.*>$/
    [GeneratedRegex("<" + JsDot + "*>\\z")]
    private static partial Regex GenericSuffixRegex();

    // /<.*>/
    [GeneratedRegex("<" + JsDot + "*>")]
    private static partial Regex GenericArgsRegex();

    // /^(?:m_|s_|_)+/
    [GeneratedRegex("^(?:m_|s_|_)+")]
    private static partial Regex FieldPrefixRegex();

    // /^\s*\[/
    [GeneratedRegex("^" + JsWs + "*\\[")]
    private static partial Regex AttributeLineRegex();

    // /^\s*\/\/\//
    [GeneratedRegex("^" + JsWs + "*///")]
    private static partial Regex XmlDocLineRegex();

    // /^(?:Task|ValueTask)(?:<.+>)?$/
    [GeneratedRegex("^(?:Task|ValueTask)(?:<" + JsDot + "+>)?\\z")]
    private static partial Regex TaskTypeRegex();

    // /^(?:Task|ValueTask)<(.+)>$/
    [GeneratedRegex("^(?:Task|ValueTask)<(" + JsDot + "+)>\\z")]
    private static partial Regex GenericTaskTypeRegex();

    // /\basync\s+/
    [GeneratedRegex(WordStart + "async" + JsWs + "+")]
    private static partial Regex AsyncKeywordRegex();

    // /^ {1,4}/
    [GeneratedRegex("^ {1,4}")]
    private static partial Regex UpToFourSpacesRegex();

    private static bool IsSystemNamespace(string target) => target == "System" || target.StartsWith("System.", StringComparison.Ordinal);

    private static string LastSegment(string s)
    {
        int dot = s.LastIndexOf('.');
        return dot >= 0 ? s[(dot + 1)..] : s;
    }

    private static T[] Slice<T>(T[] arr, int start, int end)
    {
        start = Math.Clamp(start, 0, arr.Length);
        end = Math.Clamp(end, 0, arr.Length);
        return end <= start ? [] : arr[start..end];
    }

    /// <summary>Stable sort (JS <c>Array.prototype.sort</c> is stable; <see cref="List{T}.Sort(Comparison{T})"/> is not).</summary>
    private static void StableSort<T>(List<T> list, Comparison<T> comparison)
    {
        var indexed = new (T Item, int Index)[list.Count];
        for (int k = 0; k < list.Count; k++) indexed[k] = (list[k], k);
        Array.Sort(indexed, (x, y) =>
        {
            int c = comparison(x.Item, y.Item);
            return c != 0 ? c : x.Index.CompareTo(y.Index);
        });
        for (int k = 0; k < indexed.Length; k++) list[k] = indexed[k].Item;
    }

    // ICU root collation primary order for printable ASCII (as produced by V8's
    // `a.localeCompare(b, 'en', { sensitivity: 'base' })`): whitespace, punctuation & symbols, digits, letters (case-folded).
    private const string IcuAsciiPunctuationOrder = " _-,;:!?.'\"()[]{}@*/\\&#%`^+<=>|~$";

    private static int IcuPrimaryWeight(char c)
    {
        if (c >= 'a' && c <= 'z') return 200 + (c - 'a');
        if (c >= 'A' && c <= 'Z') return 200 + (c - 'A');
        if (c >= '0' && c <= '9') return 100 + (c - '0');
        int p = IcuAsciiPunctuationOrder.IndexOf(c);
        if (p >= 0) return p;
        // Outside printable ASCII: approximate by code unit after all ASCII (never occurs in parsed using targets).
        return 1000 + c;
    }

    /// <summary>
    /// Emulates <c>a.localeCompare(b, 'en', { sensitivity: 'base' })</c> (ICU root collation, base strength) exactly for
    /// printable ASCII, which covers everything the using-directive parser can capture. Returns -1/0/1.
    /// InvariantGlobalization makes .NET culture comparisons ordinal, so this cannot delegate to CompareInfo.
    /// </summary>
    internal static int LocaleCompareEnBase(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int k = 0; k < n; k++)
        {
            int wa = IcuPrimaryWeight(a[k]);
            int wb = IcuPrimaryWeight(b[k]);
            if (wa != wb) return wa < wb ? -1 : 1;
        }
        return a.Length == b.Length ? 0 : (a.Length < b.Length ? -1 : 1);
    }

    private static int CompareUsings(CSharpUsingDirective a, CSharpUsingDirective b, bool sortSystemFirst)
    {
        // Group order: 0 = global normal, 1 = normal, 2 = static, 3 = alias
        static int GroupOf(CSharpUsingDirective u)
        {
            int globalOffset = u.IsGlobal ? 0 : 4;
            if (!string.IsNullOrEmpty(u.Alias)) return globalOffset + 3;
            if (u.IsStatic) return globalOffset + 2;
            return globalOffset + 1;
        }
        int ga = GroupOf(a);
        int gb = GroupOf(b);
        if (ga != gb) return ga - gb;

        if (string.IsNullOrEmpty(a.Alias) && string.IsNullOrEmpty(b.Alias) && sortSystemFirst)
        {
            bool aSys = IsSystemNamespace(a.Target);
            bool bSys = IsSystemNamespace(b.Target);
            if (aSys != bSys) return aSys ? -1 : 1;
        }

        string keyA = !string.IsNullOrEmpty(a.Alias) ? $"{a.Alias}={a.Target}" : a.Target;
        string keyB = !string.IsNullOrEmpty(b.Alias) ? $"{b.Alias}={b.Target}" : b.Target;
        return LocaleCompareEnBase(keyA, keyB);
    }

    private static string FormatUsingDirective(CSharpUsingDirective u)
    {
        var parts = new List<string>();
        if (u.IsGlobal) parts.Add("global");
        parts.Add("using");
        if (u.IsStatic) parts.Add("static");
        parts.Add(!string.IsNullOrEmpty(u.Alias) ? $"{u.Alias} = {u.Target};" : $"{u.Target};");
        return string.Join(' ', parts);
    }

    private static bool IsUsingProvablyUnused(
        CSharpUsingDirective u,
        IReadOnlySet<string> codeIdentifiers,
        IReadOnlyDictionary<string, IReadOnlySet<string>>? workspaceNamespaceTypes)
    {
        if (u.IsGlobal || u.IsStatic)
        {
            return false;
        }
        if (!string.IsNullOrEmpty(u.Alias))
        {
            return !codeIdentifiers.Contains(u.Alias);
        }
        if (KnownNamespaceMembers.TryGetValue(u.Target, out var knownBcl))
        {
            string lastSeg = LastSegment(u.Target);
            if (lastSeg.Length > 0 && codeIdentifiers.Contains(lastSeg)) return false;
            return !knownBcl.Exists(codeIdentifiers.Contains);
        }
        if (workspaceNamespaceTypes is not null && workspaceNamespaceTypes.TryGetValue(u.Target, out var typesInNs))
        {
            string lastSeg = LastSegment(u.Target);
            if (lastSeg.Length > 0 && codeIdentifiers.Contains(lastSeg)) return false;
            foreach (string t in typesInNs)
            {
                if (codeIdentifiers.Contains(t)) return false;
            }
            return true;
        }
        return false;
    }

    public static OrganizeUsingsResult OrganizeUsingsText(string source, OrganizeUsingsOptions? options = null)
    {
        var doc = ParseCSharpDocument(source);
        if (doc.Usings.Count == 0)
        {
            return new OrganizeUsingsResult(false, source, 0, 0, []);
        }

        bool sortSystemFirst = options?.SortSystemFirst ?? true;
        bool removeUnused = options?.RemoveUnused ?? true;

        // Only reorganize contiguous top-level header usings (those appearing before the first type decl)
        int firstTypeOffset = doc.Types.Count > 0 ? doc.Types[0].HeaderOffsetStart : source.Length;
        var headerUsings = doc.Usings.Where(u => u.OffsetStart < firstTypeOffset).ToList();
        if (headerUsings.Count == 0)
        {
            return new OrganizeUsingsResult(false, source, 0, 0, []);
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<CSharpUsingDirective>();
        var removedUsings = new List<string>();

        foreach (var u in headerUsings)
        {
            string dedupKey = $"{(u.IsGlobal ? "g:" : "")}{(u.IsStatic ? "s:" : "")}{u.Alias ?? ""}={u.Target}";
            if (seenKeys.Contains(dedupKey))
            {
                removedUsings.Add(u.Raw);
                continue;
            }
            seenKeys.Add(dedupKey);
            if (removeUnused && IsUsingProvablyUnused(u, doc.CodeIdentifiers, options?.WorkspaceNamespaceTypes))
            {
                removedUsings.Add(u.Raw);
                continue;
            }
            kept.Add(u);
        }

        StableSort(kept, (a, b) => CompareUsings(a, b, sortSystemFirst));

        string[] lines = SplitLines(source);
        var usingLineSet = new HashSet<int>();
        int firstUsingLine = int.MaxValue;
        foreach (var u in headerUsings)
        {
            for (int l = u.LineStart; l <= u.LineEnd; l++)
            {
                usingLineSet.Add(l);
                if (l < firstUsingLine) firstUsingLine = l;
            }
        }

        string indent = LeadingIndent(firstUsingLine < lines.Length ? lines[firstUsingLine] : null);
        var formatted = kept.Select(u => $"{indent}{FormatUsingDirective(u)}").ToList();

        var resultLines = new List<string>();
        bool inserted = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (usingLineSet.Contains(i))
            {
                if (!inserted)
                {
                    resultLines.AddRange(formatted);
                    inserted = true;
                }
                continue;
            }
            // Avoid leaving extra leading blank lines if all usings were removed
            if (formatted.Count == 0 && inserted && resultLines.Count == firstUsingLine && JsTrim(lines[i]).Length == 0)
            {
                continue;
            }
            resultLines.Add(lines[i]);
        }

        string newText = string.Join(doc.Eol, resultLines);
        return new OrganizeUsingsResult(newText != source, newText, kept.Count, removedUsings.Count, removedUsings);
    }

    public static ConvertNamespaceResult ConvertNamespaceStyleText(string source)
    {
        var doc = ParseCSharpDocument(source);
        var ns = doc.NamespaceDecl;
        if (ns is null)
        {
            return new ConvertNamespaceResult(false, source, "none", "none", null);
        }

        string[] lines = SplitLines(source);

        if (ns.Kind == "block-scoped" && ns.OpenBraceOffset is int openBraceOffset && ns.CloseBraceLine is int closeBraceLine)
        {
            int openBraceLine = OffsetToLine(BuildLineStarts(source), openBraceOffset);
            string nsIndent = LeadingIndent(ns.LineStart < lines.Length ? lines[ns.LineStart] : null);

            var before = Slice(lines, 0, ns.LineStart);
            var bodyRaw = Slice(lines, openBraceLine + 1, closeBraceLine);
            var after = Slice(lines, closeBraceLine + 1, lines.Length);

            var dedentedBody = bodyRaw.Select(line =>
            {
                if (JsTrim(line).Length == 0) return "";
                if (line.StartsWith("    ", StringComparison.Ordinal)) return line[4..];
                if (line.StartsWith('\t')) return line[1..];
                return UpToFourSpacesRegex().ReplaceLiteral(line, "", 1);
            }).ToList();

            // Trim leading blank lines directly after `{` and trailing blank lines directly before `}`
            while (dedentedBody.Count > 0 && JsTrim(dedentedBody[0]).Length == 0) dedentedBody.RemoveAt(0);
            while (dedentedBody.Count > 0 && JsTrim(dedentedBody[^1]).Length == 0) dedentedBody.RemoveAt(dedentedBody.Count - 1);

            var outLines = new List<string>(before) { $"{nsIndent}namespace {ns.Name};" };
            if (dedentedBody.Count > 0)
            {
                outLines.Add("");
                outLines.AddRange(dedentedBody);
            }
            outLines.AddRange(after);
            string newText = string.Join(doc.Eol, outLines);
            return new ConvertNamespaceResult(newText != source, newText, "block-scoped", "file-scoped", ns.Name);
        }

        if (ns.Kind == "file-scoped")
        {
            string nsIndent = LeadingIndent(ns.LineStart < lines.Length ? lines[ns.LineStart] : null);
            var before = Slice(lines, 0, ns.LineStart);
            var bodyRaw = Slice(lines, ns.LineEnd + 1, lines.Length).ToList();

            // Preserve trailing empty line if source ends with newline
            bool hasTrailingNewline = source.EndsWith('\n');
            if (hasTrailingNewline && bodyRaw.Count > 0 && bodyRaw[^1] == "")
            {
                bodyRaw.RemoveAt(bodyRaw.Count - 1);
            }
            while (bodyRaw.Count > 0 && JsTrim(bodyRaw[0]).Length == 0) bodyRaw.RemoveAt(0);
            while (bodyRaw.Count > 0 && JsTrim(bodyRaw[^1]).Length == 0) bodyRaw.RemoveAt(bodyRaw.Count - 1);

            var outLines = new List<string>(before)
            {
                $"{nsIndent}namespace {ns.Name}",
                $"{nsIndent}{{",
            };
            outLines.AddRange(bodyRaw.Select(line => JsTrim(line).Length == 0 ? "" : $"    {line}"));
            outLines.Add($"{nsIndent}}}");
            if (hasTrailingNewline) outLines.Add("");

            string newText = string.Join(doc.Eol, outLines);
            return new ConvertNamespaceResult(newText != source, newText, "file-scoped", "block-scoped", ns.Name);
        }

        return new ConvertNamespaceResult(false, source, "none", "none", null);
    }

    private static string ToCamelParamName(string memberName)
    {
        string cleaned = FieldPrefixRegex().ReplaceLiteral(memberName, "", 1);
        if (cleaned.Length == 0) cleaned = "value";
        return char.ToLowerInvariant(cleaned[0]) + cleaned[1..];
    }

    private static bool IsNonNullableReferenceType(string typeName)
    {
        string trimmed = JsTrim(typeName);
        if (trimmed.EndsWith('?')) return false;
        string withoutGeneric = GenericSuffixRegex().ReplaceLiteral(trimmed, "", 1);
        if (withoutGeneric.EndsWith("[]", StringComparison.Ordinal)) withoutGeneric = withoutGeneric[..^2];
        string baseName = LastSegment(withoutGeneric);
        if (trimmed.EndsWith("[]", StringComparison.Ordinal)) return true;
        return !ValueTypes.Contains(baseName);
    }

    public static GenerateConstructorResult GenerateConstructorText(string source, GenerateConstructorOptions? options = null)
    {
        var doc = ParseCSharpDocument(source);
        var targetType = FindEnclosingType(doc, options?.CursorLine ?? 0);
        if (targetType is null || targetType.OpenBraceOffset is not int openBraceOffset || targetType.CloseBraceOffset is null)
        {
            return new GenerateConstructorResult(false, source, null, []);
        }

        var eligible = targetType.Members.Where(m => (m.Kind == "field" || m.Kind == "property") && !m.IsStatic).ToList();
        var selected = options?.SelectedMemberNames;
        var chosen = selected is not null ? eligible.Where(m => selected.Contains(m.Name)).ToList() : eligible;

        if (chosen.Count == 0)
        {
            return new GenerateConstructorResult(false, source, targetType.Name, []);
        }

        string memberIndent = $"{targetType.Indent}    ";
        string bodyIndent = $"{memberIndent}    ";
        bool emitNullChecks = options?.GenerateNullChecks ?? true;

        var paramDecls = new List<string>();
        var nullChecks = new List<string>();
        var assignments = new List<string>();

        foreach (var mem in chosen)
        {
            string paramName = ToCamelParamName(mem.Name);
            paramDecls.Add($"{mem.Type} {paramName}");
            if (emitNullChecks && IsNonNullableReferenceType(mem.Type))
            {
                nullChecks.Add($"{bodyIndent}ArgumentNullException.ThrowIfNull({paramName});");
            }
            string lhs = mem.Name == paramName ? $"this.{mem.Name}" : mem.Name;
            assignments.Add($"{bodyIndent}{lhs} = {paramName};");
        }

        var ctorLines = new List<string>
        {
            $"{memberIndent}public {targetType.Name}({string.Join(", ", paramDecls)})",
            $"{memberIndent}{{",
        };
        ctorLines.AddRange(nullChecks);
        ctorLines.AddRange(assignments);
        ctorLines.Add($"{memberIndent}}}");

        string[] lines = SplitLines(source);
        var lineStarts = BuildLineStarts(source);
        int openLine = OffsetToLine(lineStarts, openBraceOffset);
        int lastFieldOrPropLine = chosen.Aggregate(openLine, (max, m) => Math.Max(max, m.LineEnd));
        int insertAt = Math.Min(lines.Length, lastFieldOrPropLine + 1);

        var outLines = new List<string>(Slice(lines, 0, insertAt)) { "" };
        outLines.AddRange(ctorLines);
        outLines.AddRange(Slice(lines, insertAt, lines.Length));

        return new GenerateConstructorResult(true, string.Join(doc.Eol, outLines), targetType.Name, chosen.Select(m => m.Name).ToList());
    }

    private sealed record DocTarget(
        string Kind,
        string Name,
        int LineStart,
        string Indent,
        IReadOnlyList<string> TypeParameters,
        IReadOnlyList<(string Name, string Type)> Parameters,
        string? ReturnType);

    public static GenerateXmlDocResult GenerateXmlDocText(string source, int cursorLine = 0)
    {
        var doc = ParseCSharpDocument(source);
        string[] lines = SplitLines(source);

        // Find closest type or member at or below cursorLine
        var candidates = new List<DocTarget>();
        foreach (var t in doc.Types)
        {
            candidates.Add(new DocTarget(t.Kind, t.Name, t.LineStart, t.Indent, t.TypeParameters, [], null));
            foreach (var mem in t.Members)
            {
                candidates.Add(new DocTarget(
                    mem.Kind,
                    mem.Name,
                    mem.LineStart,
                    mem.Indent,
                    mem.TypeParameters,
                    mem.Parameters.Select(p => (p.Name, p.Type)).ToList(),
                    mem.Kind == "method" ? mem.Type : null));
            }
        }

        StableSort(candidates, (a, b) => a.LineStart - b.LineStart);
        var target = candidates.Find(c => c.LineStart >= cursorLine)
            ?? candidates.LastOrDefault(c => c.LineStart <= cursorLine);

        if (target is null)
        {
            return new GenerateXmlDocResult(false, source, null, null);
        }

        // Walk upward past attribute lines `[Fact]` so XML doc goes above attributes
        int insertLine = target.LineStart;
        while (insertLine > 0 && AttributeLineRegex().IsMatch(lines[insertLine - 1]))
        {
            insertLine--;
        }
        if (insertLine > 0 && XmlDocLineRegex().IsMatch(lines[insertLine - 1]))
        {
            return new GenerateXmlDocResult(false, source, target.Kind, target.Name);
        }

        string summaryText = target.Kind == "constructor"
            ? $"Initializes a new instance of the <see cref=\"{target.Name}\"/> class."
            : $"Represents or performs <c>{target.Name}</c>.";

        var docLines = new List<string>
        {
            $"{target.Indent}/// <summary>",
            $"{target.Indent}/// {summaryText}",
            $"{target.Indent}/// </summary>",
        };

        foreach (string tp in target.TypeParameters)
        {
            docLines.Add($"{target.Indent}/// <typeparam name=\"{tp}\">Type parameter {tp}.</typeparam>");
        }
        foreach (var param in target.Parameters)
        {
            docLines.Add($"{target.Indent}/// <param name=\"{param.Name}\">The {param.Name} parameter.</param>");
        }
        if (!string.IsNullOrEmpty(target.ReturnType) && target.ReturnType != "void")
        {
            bool isVoidTask = target.ReturnType == "Task" || target.ReturnType == "ValueTask";
            string returns = isVoidTask
                ? "A task representing the asynchronous operation."
                : $"The resulting <see cref=\"{GenericArgsRegex().ReplaceLiteral(target.ReturnType, "", 1)}\"/> value.";
            docLines.Add($"{target.Indent}/// <returns>{returns}</returns>");
        }

        var outLines = new List<string>(Slice(lines, 0, insertLine));
        outLines.AddRange(docLines);
        outLines.AddRange(Slice(lines, insertLine, lines.Length));

        return new GenerateXmlDocResult(true, string.Join(doc.Eol, outLines), target.Kind, target.Name);
    }

    public static ExtractInterfaceResult ExtractInterfaceText(string source, int cursorLine = 0, ExtractInterfaceOptions? options = null)
    {
        var doc = ParseCSharpDocument(source);
        var targetType = FindEnclosingType(doc, cursorLine);
        if (targetType is null || targetType.Kind == "interface" || targetType.Kind == "enum")
        {
            return new ExtractInterfaceResult(false, source, null, null, []);
        }

        var publicMembers = targetType.Members
            .Where(m => m.IsPublic && !m.IsStatic && (m.Kind == "method" || m.Kind == "property" || m.Kind == "event"))
            .ToList();
        if (publicMembers.Count == 0)
        {
            return new ExtractInterfaceResult(false, source, null, null, []);
        }

        string genericSuffix = targetType.TypeParameters.Count > 0
            ? $"<{string.Join(", ", targetType.TypeParameters)}>"
            : "";
        string interfaceName = !string.IsNullOrEmpty(options?.InterfaceName) ? options.InterfaceName : $"I{targetType.Name}";
        string fullInterfaceRef = $"{interfaceName}{genericSuffix}";
        string memberIndent = $"{targetType.Indent}    ";

        var interfaceLines = new List<string>
        {
            $"{targetType.Indent}public interface {fullInterfaceRef}",
            $"{targetType.Indent}{{",
        };
        interfaceLines.AddRange(publicMembers.Select(m => $"{memberIndent}{m.Signature}"));
        interfaceLines.Add($"{targetType.Indent}}}");
        string interfaceCode = string.Join(doc.Eol, interfaceLines);

        // Wire `: I<ClassName>` into the class header if not already present
        bool alreadyImplements = targetType.BaseTypes.Any(
            b => JsTrim(GenericSuffixRegex().ReplaceLiteral(b, "", 1)) == interfaceName);

        string updatedSource = source;
        if (!alreadyImplements)
        {
            string headerChunk = JsSlice(source, targetType.HeaderOffsetStart, targetType.HeaderOffsetEnd);
            int braceIdx = headerChunk.LastIndexOf('{');
            if (braceIdx >= 0)
            {
                string beforeBrace = JsTrimEnd(headerChunk[..braceIdx]);
                string trailingWs = JsSlice(headerChunk, beforeBrace.Length, braceIdx);
                string patchedHeader = targetType.BaseTypes.Count > 0
                    ? $"{beforeBrace}, {fullInterfaceRef}{trailingWs}{{"
                    : $"{beforeBrace} : {fullInterfaceRef}{trailingWs}{{";
                updatedSource = JsSlice(source, 0, targetType.HeaderOffsetStart)
                    + patchedHeader
                    + JsSlice(source, targetType.HeaderOffsetEnd, source.Length);
            }
        }

        // Insert interface declaration above the target type (above its attributes/xml docs)
        string[] lines = SplitLines(updatedSource);
        int insertLine = targetType.LineStart;
        while (insertLine > 0 && (AttributeLineRegex().IsMatch(lines[insertLine - 1]) || XmlDocLineRegex().IsMatch(lines[insertLine - 1])))
        {
            insertLine--;
        }

        var outLines = new List<string>(Slice(lines, 0, insertLine));
        outLines.AddRange(interfaceLines);
        outLines.Add("");
        outLines.AddRange(Slice(lines, insertLine, lines.Length));

        return new ExtractInterfaceResult(true, string.Join(doc.Eol, outLines), interfaceName, interfaceCode, publicMembers.Select(m => m.Name).ToList());
    }

    public static ImplementInterfaceResult ImplementInterfaceText(string source, int cursorLine = 0, IEnumerable<CSharpTypeDecl>? externalInterfaces = null)
    {
        var doc = ParseCSharpDocument(source);
        var targetType = FindEnclosingType(doc, cursorLine);
        if (targetType is null || targetType.Kind == "interface" || targetType.CloseBraceOffset is not int closeBraceOffset)
        {
            return new ImplementInterfaceResult(false, source, [], []);
        }

        var interfaceCatalog = new Dictionary<string, CSharpTypeDecl>(StringComparer.Ordinal);
        foreach (var iface in externalInterfaces ?? [])
        {
            if (iface.Kind == "interface")
            {
                interfaceCatalog[iface.Name] = iface;
            }
        }
        foreach (var t in doc.Types)
        {
            if (t.Kind == "interface")
            {
                interfaceCatalog[t.Name] = t;
            }
        }

        var existingMemberKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in targetType.Members)
        {
            existingMemberKeys.Add(m.Kind == "method" ? $"m:{m.Name}/{m.Parameters.Count}" : $"o:{m.Name}");
        }

        string memberIndent = $"{targetType.Indent}    ";
        string bodyIndent = $"{memberIndent}    ";
        var stubs = new List<string>();
        var implementedInterfaces = new List<string>();
        var addedMembers = new List<string>();

        foreach (string rawBase in targetType.BaseTypes)
        {
            string simpleBase = JsTrim(LastSegment(GenericSuffixRegex().ReplaceLiteral(rawBase, "", 1)));
            if (!interfaceCatalog.TryGetValue(simpleBase, out var iface)) continue;
            implementedInterfaces.Add(iface.Name);

            foreach (var mem in iface.Members)
            {
                if (mem.Kind == "method")
                {
                    string key = $"m:{mem.Name}/{mem.Parameters.Count}";
                    if (!existingMemberKeys.Add(key)) continue;
                    string gen = mem.TypeParameters.Count > 0 ? $"<{string.Join(", ", mem.TypeParameters)}>" : "";
                    string parameters = string.Join(", ", mem.Parameters.Select(p => p.Raw));
                    stubs.Add($"{memberIndent}public {mem.Type} {mem.Name}{gen}({parameters})");
                    stubs.Add($"{memberIndent}{{");
                    stubs.Add($"{bodyIndent}throw new NotImplementedException();");
                    stubs.Add($"{memberIndent}}}");
                    addedMembers.Add(mem.Name);
                }
                else if (mem.Kind == "property")
                {
                    string key = $"o:{mem.Name}";
                    if (!existingMemberKeys.Add(key)) continue;
                    bool hasSet = SetWordRegex().IsMatch(mem.Signature);
                    bool hasInit = InitWordRegex().IsMatch(mem.Signature);
                    if (hasSet)
                    {
                        stubs.Add($"{memberIndent}public {mem.Type} {mem.Name}");
                        stubs.Add($"{memberIndent}{{");
                        stubs.Add($"{bodyIndent}get => throw new NotImplementedException();");
                        stubs.Add($"{bodyIndent}set => throw new NotImplementedException();");
                        stubs.Add($"{memberIndent}}}");
                    }
                    else if (hasInit)
                    {
                        stubs.Add($"{memberIndent}public {mem.Type} {mem.Name} {{ get; init; }}");
                    }
                    else
                    {
                        stubs.Add($"{memberIndent}public {mem.Type} {mem.Name} => throw new NotImplementedException();");
                    }
                    addedMembers.Add(mem.Name);
                }
                else if (mem.Kind == "event")
                {
                    string key = $"o:{mem.Name}";
                    if (!existingMemberKeys.Add(key)) continue;
                    stubs.Add($"{memberIndent}public event {mem.Type} {mem.Name};");
                    addedMembers.Add(mem.Name);
                }
            }
        }

        if (stubs.Count == 0)
        {
            return new ImplementInterfaceResult(false, source, implementedInterfaces, []);
        }

        var lineStarts = BuildLineStarts(source);
        int closeLine = OffsetToLine(lineStarts, closeBraceOffset);
        string[] lines = SplitLines(source);
        bool needsLeadingBlank = closeLine > 0 && JsTrim(lines[closeLine - 1]).Length > 0 && JsTrim(lines[closeLine - 1]) != "{";

        var outLines = new List<string>(Slice(lines, 0, closeLine));
        if (needsLeadingBlank) outLines.Add("");
        outLines.AddRange(stubs);
        outLines.AddRange(Slice(lines, closeLine, lines.Length));

        return new ImplementInterfaceResult(true, string.Join(doc.Eol, outLines), implementedInterfaces, addedMembers);
    }

    public static IReadOnlyList<string> ResolveNamespaceCandidatesForSymbol(
        string symbol,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? workspaceSymbolToNamespaces = null)
    {
        string cleanSymbol = JsTrim(GenericSuffixRegex().ReplaceLiteral(symbol, "", 1));
        var output = new List<string>();
        void AddUnique(string? ns)
        {
            if (!string.IsNullOrEmpty(ns) && !output.Contains(ns)) output.Add(ns);
        }

        if (BclTypeToNamespace.TryGetValue(cleanSymbol, out var bclNs) || BclTypeToNamespace.TryGetValue($"{cleanSymbol}Attribute", out bclNs))
        {
            AddUnique(bclNs);
        }

        if (workspaceSymbolToNamespaces is not null && workspaceSymbolToNamespaces.TryGetValue(cleanSymbol, out var wsMatches))
        {
            foreach (string ns in wsMatches) AddUnique(ns);
        }
        return output;
    }

    public static InsertUsingDirectiveResult InsertUsingDirective(string source, string namespaceToAdd, bool sortSystemFirst = true)
    {
        var doc = ParseCSharpDocument(source);
        if (doc.NamespaceDecl?.Name == namespaceToAdd)
        {
            return new InsertUsingDirectiveResult(false, source, true);
        }
        if (doc.Usings.Any(u => string.IsNullOrEmpty(u.Alias) && !u.IsStatic && u.Target == namespaceToAdd))
        {
            return new InsertUsingDirectiveResult(false, source, true);
        }

        string[] lines = SplitLines(source);
        string newDirective = $"using {namespaceToAdd};";

        if (doc.Usings.Count > 0)
        {
            int insertAfter = doc.Usings[^1].LineEnd;
            string indent = LeadingIndent(doc.Usings[0].LineStart < lines.Length ? lines[doc.Usings[0].LineStart] : null);
            var withInsertedLines = new List<string>(Slice(lines, 0, insertAfter + 1)) { $"{indent}{newDirective}" };
            withInsertedLines.AddRange(Slice(lines, insertAfter + 1, lines.Length));
            string withInserted = string.Join(doc.Eol, withInsertedLines);
            var organized = OrganizeUsingsText(withInserted, new OrganizeUsingsOptions { SortSystemFirst = sortSystemFirst, RemoveUnused = false });
            return new InsertUsingDirectiveResult(true, organized.Text, false);
        }

        // No existing usings — insert after leading file header comments / #nullable directives
        int insertLine = 0;
        while (insertLine < lines.Length)
        {
            string trimmed = JsTrim(lines[insertLine]);
            if (trimmed.Length == 0
                || trimmed.StartsWith("//", StringComparison.Ordinal)
                || trimmed.StartsWith("#nullable", StringComparison.Ordinal)
                || trimmed.StartsWith("#pragma", StringComparison.Ordinal))
            {
                insertLine++;
                continue;
            }
            break;
        }

        var outLines = new List<string>(Slice(lines, 0, insertLine)) { newDirective };
        if (insertLine < lines.Length && JsTrim(lines[insertLine]).Length > 0) outLines.Add("");
        outLines.AddRange(Slice(lines, insertLine, lines.Length));
        return new InsertUsingDirectiveResult(true, string.Join(doc.Eol, outLines), false);
    }

    public static AddMissingUsingResult AddMissingUsingText(string source, string symbol, AddMissingUsingOptions? options = null)
    {
        var candidates = ResolveNamespaceCandidatesForSymbol(symbol, options?.WorkspaceSymbolToNamespaces);
        string? chosen = options?.PreferredNamespace ?? (candidates.Count > 0 ? candidates[0] : null);
        if (string.IsNullOrEmpty(chosen))
        {
            return new AddMissingUsingResult(false, source, symbol, null, [], false);
        }

        var inserted = InsertUsingDirective(source, chosen, options?.SortSystemFirst ?? true);
        return new AddMissingUsingResult(inserted.Changed, inserted.Text, symbol, chosen, candidates, inserted.AlreadyImported);
    }

    public static ToggleAsyncMethodResult ToggleAsyncMethodText(string source, int cursorLine = 0, ToggleAsyncMethodOptions? options = null)
    {
        var doc = ParseCSharpDocument(source);
        var targetType = FindEnclosingType(doc, cursorLine);
        if (targetType is null)
        {
            return new ToggleAsyncMethodResult(false, source, null, "none", false);
        }

        var methods = targetType.Members.Where(m => m.Kind == "method").ToList();
        var method = methods.Find(m => cursorLine >= m.LineStart && cursorLine <= m.LineEnd)
            ?? methods.Find(m => m.LineStart >= cursorLine)
            ?? (methods.Count > 0 ? methods[0] : null);

        if (method is null)
        {
            return new ToggleAsyncMethodResult(false, source, null, "none", false);
        }

        string masked = MaskCommentsAndStrings(source);
        string headerSlice = JsSlice(source, method.OffsetStart, method.OffsetEnd);
        string maskedSlice = JsSlice(masked, method.OffsetStart, method.OffsetEnd);
        int openBraceRel = maskedSlice.IndexOf('{');
        int arrowRel = maskedSlice.IndexOf("=>", StringComparison.Ordinal);
        int sigEndRel = openBraceRel >= 0 && (arrowRel < 0 || openBraceRel < arrowRel)
            ? openBraceRel
            : (arrowRel >= 0 ? arrowRel : headerSlice.Length);

        string sig = JsSlice(headerSlice, 0, sigEndRel);
        string restOfMember = JsSlice(headerSlice, sigEndRel, headerSlice.Length);

        // Restrict return-type/async edits strictly to the prefix before the method name & parameter list
        int parenIdx = sig.IndexOf('(');
        string beforeParams = parenIdx >= 0 ? sig[..parenIdx] : sig;
        string fromParams = parenIdx >= 0 ? sig[parenIdx..] : "";
        int nameIdx = beforeParams.LastIndexOf(method.Name, StringComparison.Ordinal);
        string beforeName = nameIdx >= 0 ? beforeParams[..nameIdx] : beforeParams;
        string nameAndAfter = (nameIdx >= 0 ? beforeParams[nameIdx..] : "") + fromParams;

        string newBeforeName = beforeName;
        string direction;
        bool addedTasksUsing = false;

        if (method.IsAsync || TaskTypeRegex().IsMatch(method.Type))
        {
            // Async -> Sync
            direction = "async-to-sync";
            newBeforeName = AsyncKeywordRegex().ReplaceLiteral(newBeforeName, "", 1);
            var genericTaskMatch = GenericTaskTypeRegex().Match(method.Type);
            int retIdx = newBeforeName.LastIndexOf(method.Type, StringComparison.Ordinal);
            if (retIdx >= 0)
            {
                string unwrapped = genericTaskMatch.Success ? JsTrim(genericTaskMatch.Groups[1].Value) : "void";
                newBeforeName = newBeforeName[..retIdx] + unwrapped + newBeforeName[(retIdx + method.Type.Length)..];
            }
        }
        else
        {
            // Sync -> Async
            direction = "sync-to-async";
            string wrappedReturn = method.Type == "void" ? "Task" : $"Task<{method.Type}>";
            int retIdx = newBeforeName.LastIndexOf(method.Type, StringComparison.Ordinal);
            if (retIdx >= 0)
            {
                newBeforeName = newBeforeName[..retIdx] + $"async {wrappedReturn}" + newBeforeName[(retIdx + method.Type.Length)..];
            }
        }

        string newSig = newBeforeName + nameAndAfter;
        if (newSig == sig)
        {
            return new ToggleAsyncMethodResult(false, source, method.Name, "none", false);
        }

        string updated = JsSlice(source, 0, method.OffsetStart) + newSig + restOfMember + JsSlice(source, method.OffsetEnd, source.Length);
        if (direction == "sync-to-async")
        {
            var ins = InsertUsingDirective(updated, "System.Threading.Tasks", options?.SortSystemFirst ?? true);
            if (ins.Changed)
            {
                updated = ins.Text;
                addedTasksUsing = true;
            }
        }

        return new ToggleAsyncMethodResult(updated != source, updated, method.Name, direction, addedTasksUsing);
    }
}
