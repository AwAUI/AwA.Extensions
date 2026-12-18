// Port of src/refactor/pythonRefactorEngine.ts (pure Python refactoring & scaffolding engine):
// - OrganizePythonImportsText: PEP 8 / isort grouping (__future__, stdlib, third-party, local/relative), dedup & merge
// - AddTypeAnnotationsStubText: generates type annotation stubs on Python def / async def signatures
// - BuildPyprojectTomlTemplate: generates clean PEP 621 pyproject.toml

using System.Text;
using System.Text.RegularExpressions;

namespace AwaPython;

public sealed record TypeAnnotationStubResult(string Text, bool Changed, string? FunctionName = null, bool? UsedAny = null);

public sealed record PyprojectTemplateOptions
{
    public string? Name { get; init; }
    public string? Version { get; init; }
    public string? Description { get; init; }
    public string? RequiresPython { get; init; }
}

public static partial class PythonRefactorEngine
{
    public static readonly IReadOnlySet<string> PythonStdlibModules = new HashSet<string>(StringComparer.Ordinal)
    {
        "__future__", "abc", "aifc", "argparse", "array", "ast", "asyncio", "atexit", "base64",
        "bdb", "binascii", "bisect", "builtins", "bz2", "calendar", "cgi", "cmath", "cmd", "code",
        "codecs", "codeop", "collections", "colorsys", "compileall", "concurrent", "configparser",
        "contextlib", "contextvars", "copy", "copyreg", "cProfile", "csv", "ctypes", "curses",
        "dataclasses", "datetime", "dbm", "decimal", "difflib", "dis", "doctest", "email",
        "encodings", "enum", "errno", "faulthandler", "fcntl", "filecmp", "fileinput", "fnmatch",
        "fractions", "ftplib", "functools", "gc", "getopt", "getpass", "gettext", "glob", "graphlib",
        "grp", "gzip", "hashlib", "heapq", "hmac", "html", "http", "idlelib", "imaplib", "importlib",
        "inspect", "io", "ipaddress", "itertools", "json", "keyword", "linecache", "locale", "logging",
        "lzma", "mailbox", "marshal", "math", "mimetypes", "mmap", "modulefinder", "multiprocessing",
        "netrc", "numbers", "operator", "optparse", "os", "pathlib", "pdb", "pickle", "pickletools",
        "pkgutil", "platform", "plistlib", "poplib", "posix", "posixpath", "pprint", "profile",
        "pstats", "pty", "pwd", "py_compile", "pyclbr", "pydoc", "queue", "quopri", "random", "re",
        "readline", "reprlib", "resource", "rlcompleter", "runpy", "sched", "secrets", "select",
        "selectors", "shelve", "shlex", "shutil", "signal", "site", "smtplib", "socket",
        "socketserver", "sqlite3", "ssl", "stat", "statistics", "string", "stringprep", "struct",
        "subprocess", "sys", "sysconfig", "syslog", "tabnanny", "tarfile", "tempfile", "termios",
        "test", "textwrap", "threading", "time", "timeit", "tkinter", "token", "tokenize", "tomllib",
        "trace", "traceback", "tracemalloc", "tty", "turtle", "types", "typing", "unicodedata",
        "unittest", "urllib", "uuid", "venv", "warnings", "wave", "weakref", "webbrowser", "winreg",
        "winsound", "wsgiref", "xml", "xmlrpc", "zipapp", "zipfile", "zipimport", "zlib", "zoneinfo",
    };

    private sealed record ImportName(string Name, string? Alias);

    [GeneratedRegex(@"^\(")]
    private static partial Regex LeadingParenRegex();

    [GeneratedRegex(@"\)\z")]
    private static partial Regex TrailingParenRegex();

    [GeneratedRegex(@"#[^\n]*")]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"^([A-Za-z_*][A-Za-z0-9_]*)\s+as\s+([A-Za-z_][A-Za-z0-9_]*)\z")]
    private static partial Regex FromAliasRegex();

    [GeneratedRegex(@"#[^\n]*\z")]
    private static partial Regex LineCommentRegex();

    [GeneratedRegex(@"\\\s*\z")]
    private static partial Regex ContinuationRegex();

    [GeneratedRegex(@"^import\s+(.+)\z")]
    private static partial Regex PlainImportRegex();

    [GeneratedRegex(@"^from\s+(\.+[A-Za-z0-9_.]*|[A-Za-z0-9_.]+)\s+import\s+([\s\S]+)\z")]
    private static partial Regex FromImportRegex();

    [GeneratedRegex(@"^([A-Za-z0-9_.]+)\s+as\s+([A-Za-z_][A-Za-z0-9_]*)\z")]
    private static partial Regex PlainAliasRegex();

    [GeneratedRegex(@"^-?[0-9]+\z")]
    private static partial Regex IntRegex();

    [GeneratedRegex(@"^-?[0-9]+\.[0-9]+\z")]
    private static partial Regex FloatRegex();

    [GeneratedRegex(@"^return(?:\s+(.*))?\z")]
    private static partial Regex ReturnRegex();

    [GeneratedRegex(@"^(?:f?[""'])")]
    private static partial Regex StringExprRegex();

    [GeneratedRegex(@"^(\s*)((?:async\s+)?def\s+)([A-Za-z_][A-Za-z0-9_]*)(\[[^\]]+\])?\s*\(([^)]*)\)(\s*->\s*[^:]+)?\s*:(.*)\z")]
    private static partial Regex DefSignatureRegex();

    [GeneratedRegex(@"\bfrom\s+typing\s+import\b[^\n]*\bAny\b")]
    private static partial Regex TypingAnyImportRegex();

    [GeneratedRegex(@"[^a-z0-9_-]")]
    private static partial Regex ProjectNameInvalidCharRegex();

    private static int ClassifyPythonImportGroup(string moduleName, HashSet<string> localPackages)
    {
        if (moduleName == "__future__") return 0;
        if (moduleName.StartsWith('.')) return 3;
        string top = moduleName.Split('.')[0];
        if (localPackages.Contains(top)) return 3;
        if (PythonStdlibModules.Contains(top)) return 1;
        return 2;
    }

    private static List<ImportName> ParseFromNames(string rawNames)
    {
        string cleaned = CommentRegex().Replace(TrailingParenRegex().Replace(LeadingParenRegex().Replace(rawNames, "", 1), "", 1), "");
        var results = new List<ImportName>();
        foreach (var part in cleaned.Split(','))
        {
            string trimmed = part.Trim();
            if (trimmed.Length == 0) continue;
            var aliasMatch = FromAliasRegex().Match(trimmed);
            results.Add(aliasMatch.Success
                ? new ImportName(aliasMatch.Groups[1].Value, aliasMatch.Groups[2].Value)
                : new ImportName(trimmed, null));
        }
        return results;
    }

    private static int CountChar(string text, char c)
    {
        int n = 0;
        foreach (char ch in text)
        {
            if (ch == c) n++;
        }
        return n;
    }

    public static string OrganizePythonImportsText(string source, IReadOnlyList<string>? localPackages = null)
    {
        string normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized.Split('\n');
        var localSet = new HashSet<string>(localPackages ?? [], StringComparer.Ordinal);

        // Preserve leading shebang, encoding comments, blank lines, and module docstring
        int idx = 0;
        var headerLines = new List<string>();
        while (idx < lines.Length)
        {
            string trimmed = lines[idx].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                headerLines.Add(lines[idx]);
                idx++;
                continue;
            }
            if (trimmed.StartsWith("\"\"\"", StringComparison.Ordinal) || trimmed.StartsWith("'''", StringComparison.Ordinal))
            {
                string delim = trimmed[..3];
                headerLines.Add(lines[idx]);
                if (trimmed.Length >= 6 && trimmed.EndsWith(delim, StringComparison.Ordinal))
                {
                    idx++;
                    continue;
                }
                idx++;
                while (idx < lines.Length)
                {
                    headerLines.Add(lines[idx]);
                    bool closed = lines[idx].Contains(delim, StringComparison.Ordinal);
                    idx++;
                    if (closed) break;
                }
                continue;
            }
            break;
        }

        var plainImports = new OrderedDictionary<string, (string Module, string? Alias)>(StringComparer.Ordinal);
        var fromImports = new OrderedDictionary<string, List<ImportName>>(StringComparer.Ordinal);
        int scanIdx = idx;
        int lastImportEnd = idx;
        int parsedCount = 0;

        while (scanIdx < lines.Length)
        {
            string rawLine = lines[scanIdx];
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                scanIdx++;
                continue;
            }
            // Stop on indented lines or non-import statements
            if ((rawLine.Length > 0 && char.IsWhiteSpace(rawLine[0])) ||
                (!trimmed.StartsWith("import ", StringComparison.Ordinal) && !trimmed.StartsWith("from ", StringComparison.Ordinal)))
            {
                break;
            }

            // Accumulate parenthesized or backslash-continued multi-line import
            var chunk = new List<string> { rawLine };
            int endIdx = scanIdx;
            int parenDepth = CountChar(rawLine, '(') - CountChar(rawLine, ')');
            while ((parenDepth > 0 || chunk[^1].TrimEnd().EndsWith('\\')) && endIdx + 1 < lines.Length)
            {
                endIdx++;
                string nextLine = lines[endIdx];
                chunk.Add(nextLine);
                parenDepth += CountChar(nextLine, '(') - CountChar(nextLine, ')');
            }

            string joined = string.Join(' ', chunk.Select(static l =>
                ContinuationRegex().Replace(LineCommentRegex().Replace(l, "", 1), "", 1).Trim())).Trim();

            var mPlain = PlainImportRegex().Match(joined);
            var mFrom = FromImportRegex().Match(joined);

            if (mPlain.Success)
            {
                foreach (var spec in mPlain.Groups[1].Value.Split(',').Select(static s => s.Trim()).Where(static s => s.Length > 0))
                {
                    var aliasM = PlainAliasRegex().Match(spec);
                    string mod = aliasM.Success ? aliasM.Groups[1].Value : spec;
                    string? alias = aliasM.Success ? aliasM.Groups[2].Value : null;
                    plainImports.TryAdd($"{mod}|{alias ?? ""}", (mod, alias));
                }
                parsedCount++;
                scanIdx = endIdx + 1;
                lastImportEnd = scanIdx;
                continue;
            }

            if (mFrom.Success)
            {
                string mod = mFrom.Groups[1].Value;
                var names = ParseFromNames(mFrom.Groups[2].Value);
                if (!fromImports.TryGetValue(mod, out var list))
                {
                    list = [];
                    fromImports[mod] = list;
                }
                foreach (var n in names)
                {
                    if (!list.Contains(n)) list.Add(n);
                }
                parsedCount++;
                scanIdx = endIdx + 1;
                lastImportEnd = scanIdx;
                continue;
            }

            break;
        }

        if (parsedCount == 0)
            return normalized;

        var entries = new List<(int Group, int KindRank, string Module, string Line)>();
        foreach (var (_, (module, alias)) in plainImports)
        {
            entries.Add((ClassifyPythonImportGroup(module, localSet), 0, module, alias is not null ? $"import {module} as {alias}" : $"import {module}"));
        }
        foreach (var (module, names) in fromImports)
        {
            var sortedNames = names.ToList();
            StableSort(sortedNames, static (a, b) => JsLocaleCompare(a.Name, b.Name));
            string formatted = string.Join(", ", sortedNames.Select(static n => n.Alias is not null ? $"{n.Name} as {n.Alias}" : n.Name));
            entries.Add((ClassifyPythonImportGroup(module, localSet), 1, module, $"from {module} import {formatted}"));
        }

        StableSort(entries, static (a, b) =>
        {
            if (a.Group != b.Group) return a.Group - b.Group;
            if (a.KindRank != b.KindRank) return a.KindRank - b.KindRank;
            int byModule = JsLocaleCompare(a.Module, b.Module);
            return byModule != 0 ? byModule : JsLocaleCompare(a.Line, b.Line);
        });

        var groupBlocks = new List<string>();
        int currentGroup = -1;
        var currentBlock = new List<string>();
        foreach (var e in entries)
        {
            if (e.Group != currentGroup)
            {
                if (currentBlock.Count > 0) groupBlocks.Add(string.Join('\n', currentBlock));
                currentGroup = e.Group;
                currentBlock = [];
            }
            currentBlock.Add(e.Line);
        }
        if (currentBlock.Count > 0) groupBlocks.Add(string.Join('\n', currentBlock));

        while (headerLines.Count > 0 && headerLines[^1].Trim().Length == 0)
            headerLines.RemoveAt(headerLines.Count - 1);

        int restStart = lastImportEnd;
        while (restStart < lines.Length && lines[restStart].Trim().Length == 0)
            restStart++;
        var restLines = lines[restStart..];

        var sections = new List<string>();
        if (headerLines.Count > 0) sections.Add(string.Join('\n', headerLines));
        sections.Add(string.Join("\n\n", groupBlocks));
        if (restLines.Length > 0) sections.Add(string.Join('\n', restLines));

        string result = string.Join("\n\n", sections);
        return normalized.EndsWith('\n') && !result.EndsWith('\n') ? result + "\n" : result;
    }

    private static string InferTypeFromDefaultValue(string rawDefault)
    {
        string v = rawDefault.Trim();
        if (v is "True" or "False") return "bool";
        if (IntRegex().IsMatch(v)) return "int";
        if (FloatRegex().IsMatch(v)) return "float";
        if ((v.StartsWith('"') && v.EndsWith('"')) || (v.StartsWith('\'') && v.EndsWith('\''))) return "str";
        if (v == "[]") return "list[Any]";
        if (v == "{}") return "dict[str, Any]";
        if (v == "None") return "Any | None";
        return "Any";
    }

    private static int LeadingWhitespace(string line)
    {
        int i = 0;
        while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
        return i;
    }

    private static string InferReturnTypeFromBody(string[] lines, int defLineIdx, int defIndent, string fnName)
    {
        if (fnName == "__init__") return "None";
        bool sawReturnWithValue = false, sawStringReturn = false, sawIntReturn = false, sawBoolReturn = false;

        for (int i = defLineIdx + 1; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            if (LeadingWhitespace(line) <= defIndent) break;

            var retMatch = ReturnRegex().Match(trimmed);
            if (retMatch.Success)
            {
                string expr = retMatch.Groups[1].Success ? retMatch.Groups[1].Value.Trim() : "";
                if (expr.Length == 0 || expr == "None") continue;
                sawReturnWithValue = true;
                if (expr is "True" or "False") sawBoolReturn = true;
                else if (IntRegex().IsMatch(expr)) sawIntReturn = true;
                else if (StringExprRegex().IsMatch(expr)) sawStringReturn = true;
            }
        }

        if (!sawReturnWithValue) return "None";
        if (sawBoolReturn && !sawIntReturn && !sawStringReturn) return "bool";
        if (sawIntReturn && !sawBoolReturn && !sawStringReturn) return "int";
        if (sawStringReturn && !sawIntReturn && !sawBoolReturn) return "str";
        return "Any";
    }

    private static List<string> SplitTopLevelParams(string rawParams)
    {
        var output = new List<string>();
        var current = new StringBuilder();
        int depth = 0;
        foreach (char ch in rawParams)
        {
            if (ch is '[' or '(' or '{') depth++;
            else if (ch is ']' or ')' or '}') depth = Math.Max(0, depth - 1);
            if (ch == ',' && depth == 0)
            {
                output.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }
        if (current.ToString().Trim().Length > 0) output.Add(current.ToString());
        return output;
    }

    /// <summary>Adds type annotation stubs to a Python <c>def</c> / <c>async def</c> at or near <paramref name="cursorLine"/> (0-based).</summary>
    public static TypeAnnotationStubResult AddTypeAnnotationsStubText(string source, int cursorLine = 0)
    {
        string normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized.Split('\n');
        int clamped = Math.Max(0, Math.Min(cursorLine, Math.Max(0, lines.Length - 1)));

        var searchOrder = new List<int> { clamped };
        for (int d = 1; d <= 10; d++)
        {
            if (clamped - d >= 0) searchOrder.Add(clamped - d);
        }
        for (int d = 1; d <= 5; d++)
        {
            if (clamped + d < lines.Length) searchOrder.Add(clamped + d);
        }

        int targetLine = -1;
        Match? match = null;
        foreach (int lineIdx in searchOrder)
        {
            var m = DefSignatureRegex().Match(lines[lineIdx]);
            if (m.Success)
            {
                targetLine = lineIdx;
                match = m;
                break;
            }
        }

        if (targetLine < 0 || match is null)
            return new TypeAnnotationStubResult(normalized, false);

        string indent = match.Groups[1].Value;
        string defPrefix = match.Groups[2].Value;
        string fnName = match.Groups[3].Value;
        string generics = match.Groups[4].Success ? match.Groups[4].Value : "";
        string rawParams = match.Groups[5].Value;
        string? existingReturn = match.Groups[6].Success ? match.Groups[6].Value : null;
        string trailing = match.Groups[7].Value;

        bool usedAny = false;
        var parameters = rawParams.Trim().Length > 0 ? SplitTopLevelParams(rawParams) : [];
        var annotatedParams = parameters.Select(raw =>
        {
            string p = raw.Trim();
            if (p.Length == 0 || p is "self" or "cls" or "/" or "*")
                return p;
            // Already annotated if it has `:` outside brackets
            if (p.Contains(':'))
                return p;
            int eqIdx = p.IndexOf('=', StringComparison.Ordinal);
            if (eqIdx >= 0)
            {
                string namePart = p[..eqIdx].Trim();
                string defaultPart = p[(eqIdx + 1)..].Trim();
                string inferred = InferTypeFromDefaultValue(defaultPart);
                if (inferred.Contains("Any", StringComparison.Ordinal)) usedAny = true;
                return $"{namePart}: {inferred} = {defaultPart}";
            }
            usedAny = true;
            return $"{p}: Any";
        }).ToList();

        string returnAnnotation = existingReturn ?? "";
        if (returnAnnotation.Length == 0)
        {
            string inferredRet = InferReturnTypeFromBody(lines, targetLine, indent.Length, fnName);
            if (inferredRet.Contains("Any", StringComparison.Ordinal)) usedAny = true;
            returnAnnotation = $" -> {inferredRet}";
        }

        string nextDefLine = $"{indent}{defPrefix}{fnName}{generics}({string.Join(", ", annotatedParams)}){returnAnnotation}:{trailing}";
        if (nextDefLine == lines[targetLine])
            return new TypeAnnotationStubResult(normalized, false, fnName, false);

        lines[targetLine] = nextDefLine;
        string updated = string.Join('\n', lines);

        if (usedAny && !TypingAnyImportRegex().IsMatch(updated))
        {
            // Insert `from typing import Any` after the shebang or at line 0
            int insertAt = updated.StartsWith("#!", StringComparison.Ordinal) ? updated.IndexOf('\n', StringComparison.Ordinal) + 1 : 0;
            updated = updated[..insertAt] + "from typing import Any\n" + updated[insertAt..];
        }

        return new TypeAnnotationStubResult(updated, true, fnName, usedAny);
    }

    public static string BuildPyprojectTomlTemplate(PyprojectTemplateOptions? options = null)
    {
        string rawName = string.IsNullOrEmpty(options?.Name) ? "my-python-project" : options.Name;
        string name = ProjectNameInvalidCharRegex().Replace(rawName.ToLowerInvariant(), "-");
        string version = string.IsNullOrEmpty(options?.Version) ? "0.1.0" : options.Version;
        string description = string.IsNullOrEmpty(options?.Description) ? "Python project configured for AwA.Code & Pytest" : options.Description;
        string requiresPython = string.IsNullOrEmpty(options?.RequiresPython) ? ">=3.12" : options.RequiresPython;

        return string.Join('\n',
            "[build-system]",
            "requires = [\"hatchling\"]",
            "build-backend = \"hatchling.build\"",
            "",
            "[project]",
            $"name = \"{name}\"",
            $"version = \"{version}\"",
            $"description = \"{description}\"",
            $"requires-python = \"{requiresPython}\"",
            "dependencies = []",
            "",
            "[project.optional-dependencies]",
            "dev = [",
            "    \"pytest>=8.0\",",
            "    \"pyright>=1.1.380\",",
            "    \"ruff>=0.6.0\",",
            "    \"debugpy>=1.8.0\",",
            "]",
            "",
            "[tool.pytest.ini_options]",
            "minversion = \"8.0\"",
            "addopts = \"-ra -q\"",
            "testpaths = [\"tests\"]",
            "",
            "[tool.pyright]",
            "pythonVersion = \"3.12\"",
            "typeCheckingMode = \"standard\"",
            "",
            "[tool.ruff]",
            "line-length = 100",
            "target-version = \"py312\"",
            "");
    }

    // ---------------------------------------------------------------- JS sort semantics

    /// <summary><c>Array.prototype.sort</c> is stable; <see cref="List{T}.Sort(Comparison{T})"/> is not.</summary>
    internal static void StableSort<T>(List<T> list, Comparison<T> comparison)
    {
        var indexed = list.Select(static (item, index) => (item, index)).ToList();
        indexed.Sort((a, b) =>
        {
            int c = comparison(a.item, b.item);
            return c != 0 ? c : a.index.CompareTo(b.index);
        });
        for (int i = 0; i < indexed.Count; i++)
            list[i] = indexed[i].item;
    }

    // CLDR root collation order of the ASCII punctuation and symbols (all sort before digits and letters).
    private const string AsciiPunctuationOrder = " _-,;:!?.'\"()[]{}@*/\\&#%`^+<=>|~$";

    private static int PrimaryWeight(char c)
    {
        if (c is >= 'a' and <= 'z') return 2000 + (c - 'a') * 2;
        if (c is >= 'A' and <= 'Z') return 2000 + (c - 'A') * 2;
        if (c is >= '0' and <= '9') return 1000 + (c - '0');
        int p = AsciiPunctuationOrder.IndexOf(c, StringComparison.Ordinal);
        if (p >= 0) return 100 + p;
        if (char.IsWhiteSpace(c) || char.IsControl(c)) return 50;
        return 10_000 + c;
    }

    /// <summary>
    /// Approximation of Node's ICU <c>String.prototype.localeCompare</c> (root collation) for identifiers: punctuation
    /// before digits before letters, letters compared case-insensitively first, then lowercase before uppercase.
    /// </summary>
    public static int JsLocaleCompare(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            int wa = PrimaryWeight(a[i]), wb = PrimaryWeight(b[i]);
            if (wa != wb) return wa < wb ? -1 : 1;
        }
        if (a.Length != b.Length) return a.Length < b.Length ? -1 : 1;
        for (int i = 0; i < n; i++)
        {
            bool la = char.IsLower(a[i]), lb = char.IsLower(b[i]);
            if (la != lb) return la ? -1 : 1;
        }
        return 0;
    }
}
