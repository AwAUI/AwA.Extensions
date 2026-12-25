using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AwA.Code.Extensibility;

namespace AwaCSharp;

// Port of src/commands/projectWizardCommands.ts — .NET Project & Solution Scaffolding Wizard:
// - awacode.csharp.newProject (runs `dotnet new list` with built-in fallback -> dotnet new -> optional sln add)
// - awacode.csharp.newSolution (creates .slnx or .sln and activates it)
// - awacode.csharp.addProjectToSolution (adds .csproj to active .slnx / .sln)
// - awacode.csharp.removeProjectFromSolution (removes .csproj from active .slnx / .sln)
// - awacode.csharp.generateEditorConfig (generates standard Roslyn-aligned C#/.NET .editorconfig)
// Regexes mirror the JS originals: \s -> JS whitespace class, \b -> ASCII look-around, multiline ^ -> look-behind on
// JS line terminators, non-multiline $ -> \z; replacement templates use JS GetSubstitution semantics.

/// <summary>A <c>dotnet new</c> template (TS <c>DotnetTemplateDescriptor</c>).</summary>
public sealed record DotnetTemplateDescriptor
{
    public string ShortName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Languages { get; init; } = [];
    public string Tags { get; init; } = "";
    /// <summary>null when the TS object had no <c>isTestTemplate</c> property.</summary>
    public bool? IsTestTemplate { get; init; }

    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["shortName"] = ShortName,
            ["displayName"] = DisplayName,
            ["description"] = Description,
            ["languages"] = ProjectWizardCommands.Js.StringArray(Languages),
            ["tags"] = Tags,
        };
        if (IsTestTemplate is { } isTest)
            o["isTestTemplate"] = isTest;
        return o;
    }
}

/// <summary>Result of <see cref="ProjectWizardCommands.DiscoverDotnetTemplatesAsync"/>; Source is "dotnet-new-list" | "builtin-fallback".</summary>
public sealed record DotnetTemplateDiscoveryResult(string Source, IReadOnlyList<DotnetTemplateDescriptor> Templates);

/// <summary>Result of <see cref="ProjectWizardCommands.AddProjectToSlnxXml"/>.</summary>
public sealed record SlnxProjectAddResult(bool Changed, string Xml, bool AlreadyPresent);

/// <summary>Result of <see cref="ProjectWizardCommands.RemoveProjectFromSlnxXml"/>.</summary>
public sealed record SlnxProjectRemoveResult(bool Changed, string Xml);

public static partial class ProjectWizardCommands
{
    private const string JsWs = @"[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]";
    // JS (non-unicode) \b tests the raw character, never case-folded, hence (?-i:...).
    private const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static readonly IReadOnlyList<DotnetTemplateDescriptor> BuiltinDotnetTemplates =
    [
        new() { ShortName = "console", DisplayName = "Console App", Description = "Command-line .NET application", Languages = ["C#"], Tags = "Common/Console" },
        new() { ShortName = "classlib", DisplayName = "Class Library", Description = "Reusable .NET class library", Languages = ["C#"], Tags = "Common/Library" },
        new() { ShortName = "webapi", DisplayName = "ASP.NET Core Web API", Description = "RESTful / Minimal HTTP API service", Languages = ["C#"], Tags = "Web/WebAPI" },
        new() { ShortName = "mvc", DisplayName = "ASP.NET Core Web App (MVC)", Description = "Model-View-Controller web application", Languages = ["C#"], Tags = "Web/MVC" },
        new() { ShortName = "blazor", DisplayName = "Blazor Web App", Description = "Interactive Razor / Blazor web app", Languages = ["C#"], Tags = "Web/Blazor" },
        new() { ShortName = "xunit", DisplayName = "xUnit Test Project", Description = "Unit test project using xUnit", Languages = ["C#"], Tags = "Test/xUnit", IsTestTemplate = true },
        new() { ShortName = "nunit", DisplayName = "NUnit 3 Test Project", Description = "Unit test project using NUnit", Languages = ["C#"], Tags = "Test/NUnit", IsTestTemplate = true },
        new() { ShortName = "mstest", DisplayName = "MSTest Test Project", Description = "Unit test project using MSTest", Languages = ["C#"], Tags = "Test/MSTest", IsTestTemplate = true },
        new() { ShortName = "worker", DisplayName = "Worker Service", Description = "Background hosted worker service", Languages = ["C#"], Tags = "Common/Worker" },
    ];

    [GeneratedRegex(@"\r?\n")]
    private static partial Regex LineSplitRegex();

    [GeneratedRegex(@"^-{3,}")]
    private static partial Regex SeparatorRegex();

    [GeneratedRegex(JsWs + "{2,}")]
    private static partial Regex ColumnSplitRegex();

    [GeneratedRegex(@"^\[|\]\z")]
    private static partial Regex LanguageBracketRegex();

    // /\btest\b/i — letters spelled out so only ASCII case variants match (like JS non-unicode /i).
    [GeneratedRegex("(?<![A-Za-z0-9_])[Tt][Ee][Ss][Tt](?![A-Za-z0-9_])")]
    private static partial Regex TestWordRegex();

    // /^(xunit|nunit|mstest)/i
    [GeneratedRegex("^(?:[Xx][Uu][Nn][Ii][Tt]|[Nn][Uu][Nn][Ii][Tt]|[Mm][Ss][Tt][Ee][Ss][Tt])")]
    private static partial Regex TestTemplateNameRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.\-]*\z")]
    private static partial Regex DotnetNameRegex();

    [GeneratedRegex(@"^\./")]
    private static partial Regex LeadingDotSlashRegex();

    [GeneratedRegex(@"([ \t]*</Solution>)", Ci)]
    private static partial Regex CloseSolutionRegex();

    // /\.(slnx|sln)$/i
    [GeneratedRegex(@"\.(?:[Ss][Ll][Nn][Xx]|[Ss][Ll][Nn])\z")]
    private static partial Regex SolutionExtensionRegex();

    public static IReadOnlyList<DotnetTemplateDescriptor> ParseDotnetNewListOutput(string stdout)
    {
        var lines = LineSplitRegex().Split(stdout);
        var templates = new List<DotnetTemplateDescriptor>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool passedSeparator = false;

        foreach (string rawLine in lines)
        {
            string trimmed = Js.Trim(rawLine);
            if (trimmed.Length == 0) continue;
            if (SeparatorRegex().IsMatch(trimmed))
            {
                passedSeparator = true;
                continue;
            }
            if (!passedSeparator) continue;

            // Columns are separated by 2+ spaces: Template Name | Short Name | Language | Tags
            var cols = ColumnSplitRegex().Split(Js.Trim(rawLine));
            if (cols.Length < 2) continue;
            string displayName = Js.Trim(cols[0]);
            var shortNames = cols[1].Split(',').Select(Js.Trim).Where(s => s.Length > 0).ToList();
            string langCol = Js.Trim(cols.Length > 2 ? cols[2] : "");
            string tags = Js.Trim(cols.Length > 3 ? cols[3] : "");
            string? shortName = shortNames.Count > 0 ? shortNames[0] : null;
            if (string.IsNullOrEmpty(shortName) || seen.Contains(shortName.ToLowerInvariant())) continue;

            // Keep C#-compatible templates (or language-agnostic templates like sln/editorconfig excluded if not project)
            var langs = langCol.Length > 0
                ? langCol.Split(',').Select(l => Js.Trim(LanguageBracketRegex().ReplaceLiteral(l, ""))).Where(l => l.Length > 0).ToList()
                : [];
            if (langs.Count > 0 && !langs.Any(l => l.ToLowerInvariant() == "c#"))
                continue;

            seen.Add(shortName.ToLowerInvariant());
            bool isTest = TestWordRegex().IsMatch(tags) || TestTemplateNameRegex().IsMatch(shortName);
            templates.Add(new DotnetTemplateDescriptor
            {
                ShortName = shortName,
                DisplayName = displayName,
                Description = tags.Length > 0 ? tags : displayName,
                Languages = langs.Count > 0 ? langs : ["C#"],
                Tags = tags,
                IsTestTemplate = isTest,
            });
        }

        return templates;
    }

    public static async Task<DotnetTemplateDiscoveryResult> DiscoverDotnetTemplatesAsync(string? dotnetPath, CancellationToken cancellation = default)
    {
        if (!string.IsNullOrEmpty(dotnetPath))
        {
            var res = await ProcessRunner.RunAsync(dotnetPath, ["new", "list", "--language", "C#"], timeout: TimeSpan.FromSeconds(10), cancellation: cancellation);
            if (res.Ok)
            {
                var parsed = ParseDotnetNewListOutput(res.Stdout);
                if (parsed.Count > 0)
                {
                    // Prioritize well-known templates at the top while keeping all discovered C# templates
                    var priorityOrder = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (int i = 0; i < BuiltinDotnetTemplates.Count; i++)
                        priorityOrder[BuiltinDotnetTemplates[i].ShortName] = i;
                    var sorted = parsed
                        .OrderBy(t => priorityOrder.TryGetValue(t.ShortName, out int p) ? p : 999)
                        .ThenBy(t => t.ShortName, SolutionNodeCompat.LocaleComparer)
                        .ToList();
                    return new DotnetTemplateDiscoveryResult("dotnet-new-list", sorted);
                }
            }
            // Fall back cleanly to built-in catalog below.
        }
        return new DotnetTemplateDiscoveryResult("builtin-fallback", [.. BuiltinDotnetTemplates]);
    }

    public static string? ValidateDotnetProjectOrSolutionName(string? input)
    {
        string t = Js.Trim(input ?? "");
        if (t.Length == 0) return "Name cannot be empty / 名称不能为空。";
        if (!DotnetNameRegex().IsMatch(t) || t.Contains("..", StringComparison.Ordinal))
            return "Invalid .NET name (letters, digits, dot, underscore, hyphen; no \"..\").";
        return null;
    }

    private static string NormalizeSlnxRelativePath(string rel) =>
        LeadingDotSlashRegex().ReplaceLiteral(rel.Replace('\\', '/'), "", 1);

    public static string BuildEmptySlnxXml(IReadOnlyList<string>? projectRelativePaths = null)
    {
        if (projectRelativePaths is null || projectRelativePaths.Count == 0)
            return "<Solution>\n</Solution>\n";
        var lines = new List<string> { "<Solution>" };
        foreach (string rel in projectRelativePaths)
            lines.Add($"  <Project Path=\"{NormalizeSlnxRelativePath(rel)}\" />");
        lines.Add("</Solution>");
        return string.Join('\n', lines) + "\n";
    }

    public static string BuildEmptySlnContent() => string.Join('\n',
    [
        "",
        "Microsoft Visual Studio Solution File, Format Version 12.00",
        "# Visual Studio Version 17",
        "VisualStudioVersion = 17.0.31903.59",
        "MinimumVisualStudioVersion = 10.0.40219.1",
        "Global",
        "\tGlobalSection(SolutionConfigurationPlatforms) = preSolution",
        "\t\tDebug|Any CPU = Debug|Any CPU",
        "\t\tRelease|Any CPU = Release|Any CPU",
        "\tEndGlobalSection",
        "\tGlobalSection(SolutionProperties) = preSolution",
        "\t\tHideSolutionNode = FALSE",
        "\tEndGlobalSection",
        "EndGlobal",
        "",
    ]);

    public static SlnxProjectAddResult AddProjectToSlnxXml(string xml, string relativeProjectPath, string? folderName = null)
    {
        string normalized = NormalizeSlnxRelativePath(relativeProjectPath);
        if (SlnxContainsProjectPath(xml, normalized))
            return new SlnxProjectAddResult(false, xml, true);

        string eol = xml.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (!string.IsNullOrEmpty(folderName))
        {
            string cleanFolder = $"/{folderName.Trim('/')}/";
            if (FindSlnxFolder(xml, cleanFolder) is { } folder)
            {
                string next = $"{xml.AsSpan(0, folder.Index)}{folder.Groups[1]}{folder.Groups[2]}    <Project Path=\"{normalized}\" />{eol}{folder.Groups[3]}{xml.AsSpan(folder.Index + folder.Length)}";
                return new SlnxProjectAddResult(true, next, false);
            }
            if (CloseSolutionRegex().Match(xml) is { Success: true } closeForFolder)
            {
                string folderBlock = $"  <Folder Name=\"{cleanFolder}\">{eol}    <Project Path=\"{normalized}\" />{eol}  </Folder>{eol}";
                string next = string.Concat(xml.AsSpan(0, closeForFolder.Index), folderBlock, xml.AsSpan(closeForFolder.Index));
                return new SlnxProjectAddResult(true, next, false);
            }
        }

        if (CloseSolutionRegex().Match(xml) is { Success: true } closeMatch)
        {
            string projectLine = $"  <Project Path=\"{normalized}\" />{eol}";
            string next = string.Concat(xml.AsSpan(0, closeMatch.Index), projectLine, xml.AsSpan(closeMatch.Index));
            return new SlnxProjectAddResult(true, next, false);
        }

        return new SlnxProjectAddResult(false, xml, false);
    }

    public static SlnxProjectRemoveResult RemoveProjectFromSlnxXml(string xml, string relativeProjectPath)
    {
        string normalized = NormalizeSlnxRelativePath(relativeProjectPath);
        // Regex-free equivalent of Replace(xml, "") with the formerly runtime-built pattern
        // JsMultilineStart[ \t]*<Project(?!W)[^>]*?Path JsWs*=JsWs*"<escaped path>"[^>]*/?>[ \t]*\r?\n? (Ci).
        StringBuilder? sb = null;
        int copied = 0;
        int start = 0;
        while (start >= 0 && start <= xml.Length)
        {
            if (CiXmlScanner.IsJsLineStart(xml, start) && MatchSlnxProjectLine(xml, start, normalized) is var end and >= 0)
            {
                sb ??= new StringBuilder(xml.Length);
                sb.Append(xml, copied, start - copied);
                copied = start = end;
                continue;
            }
            start = CiXmlScanner.NextJsLineStart(xml, start);
        }
        if (sb is null) return new SlnxProjectRemoveResult(false, xml);
        sb.Append(xml, copied, xml.Length - copied);
        string next = sb.ToString();
        return new SlnxProjectRemoveResult(!string.Equals(next, xml, StringComparison.Ordinal), next);
    }

    /// <summary><c>new Regex("&lt;Project(?!W)[^&gt;]*?Path JsWs*=JsWs*\"" + EscapeRegex(path) + "\"", Ci).IsMatch(xml)</c>.</summary>
    internal static bool SlnxContainsProjectPath(string xml, string path)
    {
        for (int lt = xml.IndexOf('<'); lt >= 0; lt = xml.IndexOf('<', lt + 1))
        {
            int afterName = CiXmlScanner.MatchOpenTagName(xml, lt, "Project");
            if (afterName < 0) continue;
            int limit = CiXmlScanner.IndexOfOrEnd(xml, '>', afterName);
            for (int q = afterName; q < limit; q++)
            {
                if (CiXmlScanner.MatchQuotedAttr(xml, q, "Path", path) >= 0) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The project line removed by <see cref="RemoveProjectFromSlnxXml"/> starting at line start <paramref name="start"/>:
    /// <c>[ \t]*&lt;Project(?!W)[^&gt;]*?Path JsWs*=JsWs*"path"[^&gt;]*/?&gt;[ \t]*\r?\n?</c>. Returns the match end, or -1.
    /// </summary>
    private static int MatchSlnxProjectLine(string xml, int start, string path)
    {
        int lt = CiXmlScanner.SkipSpacesAndTabs(xml, start);
        if (lt >= xml.Length || xml[lt] != '<') return -1;
        int afterName = CiXmlScanner.MatchOpenTagName(xml, lt, "Project");
        if (afterName < 0) return -1;
        // Lazy [^>]*? before Path: try every attribute position up to the first '>' in order.
        int limit = CiXmlScanner.IndexOfOrEnd(xml, '>', afterName);
        for (int q = afterName; q < limit; q++)
        {
            int afterPath = CiXmlScanner.MatchQuotedAttr(xml, q, "Path", path);
            if (afterPath < 0) continue;
            // Greedy [^>]*/?> ends right after the first '>'.
            int gt = xml.IndexOf('>', afterPath);
            if (gt < 0) continue;
            return CiXmlScanner.SkipTrailingLineBreak(xml, gt + 1);
        }
        return -1;
    }

    /// <summary>A regex-free match: index/length of the whole match plus its groups (null = group did not participate).</summary>
    internal sealed record ScanMatch(string?[] Groups, int Index, int Length);

    /// <summary>
    /// The first match of <c>(&lt;Folder(?!W)[^&gt;]*?Name JsWs*=JsWs*"name"[^&gt;]*&gt;)([\s\S]*?)([ \t]*&lt;/Folder&gt;)</c> (Ci).
    /// </summary>
    internal static ScanMatch? FindSlnxFolder(string xml, string folderName)
    {
        for (int lt = xml.IndexOf('<'); lt >= 0; lt = xml.IndexOf('<', lt + 1))
        {
            int afterName = CiXmlScanner.MatchOpenTagName(xml, lt, "Folder");
            if (afterName < 0) continue;
            int limit = CiXmlScanner.IndexOfOrEnd(xml, '>', afterName);
            for (int q = afterName; q < limit; q++)
            {
                int afterValue = CiXmlScanner.MatchQuotedAttr(xml, q, "Name", folderName);
                if (afterValue < 0) continue;
                // Greedy [^>]*> ends at the first '>'.
                int gt = xml.IndexOf('>', afterValue);
                if (gt < 0) continue;
                int bodyStart = gt + 1;
                // Lazy ([\s\S]*?) then greedy [ \t]*: group 3 starts at the [ \t] run directly before the first
                // </Folder>, but never before the body.
                int close = CiXmlScanner.IndexOfCloseTag(xml, bodyStart, "Folder");
                if (close < 0) continue;
                int indent = close;
                while (indent > bodyStart && xml[indent - 1] is ' ' or '\t') indent--;
                int end = close + "</Folder>".Length;
                return new ScanMatch(
                    [xml[lt..end], xml[lt..bodyStart], xml[bodyStart..indent], xml[indent..end]],
                    lt,
                    end - lt);
            }
        }
        return null;
    }

    public static string BuildStandardCSharpEditorConfig(bool? useFileScopedNamespaces = null, bool? sortSystemUsingsFirst = null)
    {
        string nsStyle = (useFileScopedNamespaces ?? true) ? "file_scoped:suggestion" : "block_scoped:suggestion";
        string sortSys = (sortSystemUsingsFirst ?? true) ? "true" : "false";

        return $"""
            # Standard C# / .NET Roslyn .editorconfig (generated by AwA C# v{CSharpExtension.Version})
            root = true

            [*]
            charset = utf-8
            end_of_line = lf
            insert_final_newline = true
            trim_trailing_whitespace = true
            indent_style = space
            indent_size = 4

            [*.{"{"}json,yml,yaml,xml,csproj,fsproj,vbproj,props,targets,slnx,razor,cshtml,awaui{"}"}]
            indent_size = 2

            [*.md]
            trim_trailing_whitespace = false

            [*.{"{"}cs,csx{"}"}]
            indent_style = space
            indent_size = 4

            # Organize usings
            dotnet_sort_system_directives_first = {sortSys}
            dotnet_separate_import_directive_groups = false
            csharp_using_directive_placement = outside_namespace:silent

            # Namespace & code-block preferences
            csharp_style_namespace_declarations = {nsStyle}
            csharp_prefer_braces = when_multiline:silent
            csharp_new_line_before_open_brace = all
            csharp_new_line_before_else = true
            csharp_new_line_before_catch = true
            csharp_new_line_before_finally = true

            # Language keywords & var preferences
            dotnet_style_predefined_type_for_locals_parameters_members = true:suggestion
            dotnet_style_predefined_type_for_member_access = true:suggestion
            csharp_style_var_for_built_in_types = false:silent
            csharp_style_var_when_type_is_apparent = true:suggestion
            csharp_style_var_elsewhere = false:silent

            # Modern C# expression & pattern matching preferences
            csharp_style_expression_bodied_methods = when_on_single_line:silent
            csharp_style_expression_bodied_constructors = false:silent
            csharp_style_expression_bodied_properties = true:silent
            csharp_style_expression_bodied_accessors = true:silent
            csharp_style_pattern_matching_over_is_with_cast_check = true:suggestion
            csharp_style_pattern_matching_over_as_with_null_check = true:suggestion
            csharp_style_prefer_switch_expression = true:suggestion
            csharp_style_prefer_pattern_matching = true:suggestion
            csharp_style_prefer_not_pattern = true:suggestion
            csharp_style_prefer_index_operator = true:suggestion
            csharp_style_prefer_range_operator = true:suggestion
            csharp_prefer_simple_using_statement = true:suggestion
            csharp_style_implicit_object_creation_when_type_is_apparent = true:suggestion
            dotnet_style_collection_initializer = true:suggestion
            dotnet_style_object_initializer = true:suggestion
            dotnet_style_coalesce_expression = true:suggestion
            dotnet_style_null_propagation = true:suggestion
            dotnet_style_prefer_is_null_check_over_reference_equality_method = true:suggestion

            # Qualification & modifier preferences
            dotnet_style_qualification_for_field = false:silent
            dotnet_style_qualification_for_property = false:silent
            dotnet_style_qualification_for_method = false:silent
            dotnet_style_qualification_for_event = false:silent
            dotnet_style_require_accessibility_modifiers = for_non_interface_members:suggestion
            dotnet_style_readonly_field = true:suggestion
            csharp_preferred_modifier_order = public,private,protected,internal,file,static,extern,new,virtual,abstract,sealed,override,readonly,unsafe,required,volatile,async:suggestion

            # Naming conventions
            dotnet_naming_style.pascal_case.capitalization = pascal_case
            dotnet_naming_style.camel_case.capitalization = camel_case
            dotnet_naming_style.interface_style.capitalization = pascal_case
            dotnet_naming_style.interface_style.required_prefix = I
            dotnet_naming_style.private_field_style.capitalization = camel_case
            dotnet_naming_style.private_field_style.required_prefix = _

            dotnet_naming_symbols.interfaces.applicable_kinds = interface
            dotnet_naming_rule.interfaces_begin_with_i.severity = suggestion
            dotnet_naming_rule.interfaces_begin_with_i.symbols = interfaces
            dotnet_naming_rule.interfaces_begin_with_i.style = interface_style

            dotnet_naming_symbols.private_fields.applicable_kinds = field
            dotnet_naming_symbols.private_fields.applicable_accessibilities = private
            dotnet_naming_rule.private_fields_camel_underscore.severity = silent
            dotnet_naming_rule.private_fields_camel_underscore.symbols = private_fields
            dotnet_naming_rule.private_fields_camel_underscore.style = private_field_style

            dotnet_naming_symbols.types_and_members.applicable_kinds = class,struct,enum,property,method,event
            dotnet_naming_symbols.types_and_members.applicable_accessibilities = public,internal,protected
            dotnet_naming_rule.public_members_pascal_case.severity = suggestion
            dotnet_naming_rule.public_members_pascal_case.symbols = types_and_members
            dotnet_naming_rule.public_members_pascal_case.style = pascal_case

            """.ReplaceLineEndings("\n");
    }

    // ------------------------------------------------------------------ solution file mutation

    internal sealed record SolutionEditResult(bool Ok, string Method, bool? AlreadyPresent = null, bool? Changed = null, string? Error = null)
    {
        public JsonObject ToJson()
        {
            var o = new JsonObject { ["ok"] = Ok, ["method"] = Method };
            if (AlreadyPresent is { } a) o["alreadyPresent"] = a;
            if (Changed is { } c) o["changed"] = c;
            if (Error is not null) o["error"] = Error;
            return o;
        }
    }

    /// <summary>
    /// A filter can only include projects of its solution, so adding also adds to that solution when needed; removing
    /// only takes the project out of the filter.
    /// </summary>
    private static async Task<SolutionEditResult> EditFilterAsync(string filterPath, string projectPath, bool add, string? dotnetPath)
    {
        if (SolutionFilterFile.Parse(Js.ReadUtf8(filterPath), filterPath) is not { } filter)
            return new SolutionEditResult(false, "slnf", Error: $"Invalid solution filter: {filterPath}");
        string relative = SolutionNodeCompat.Relative(SolutionNodeCompat.Dirname(filter.SolutionPath), projectPath).Replace('\\', '/');
        bool present = filter.Projects.Contains(relative, StringComparer.OrdinalIgnoreCase);
        if (add)
        {
            var added = await AddProjectFileToSolutionFileAsync(filter.SolutionPath, projectPath, dotnetPath);
            if (!added.Ok) return added;
        }
        if (present != add)
        {
            var projects = add ? filter.Projects.Append(relative) : filter.Projects.Where(p => !p.Equals(relative, StringComparison.OrdinalIgnoreCase));
            Js.WriteUtf8(filterPath, SolutionFilterFile.Build(filterPath, filter.SolutionPath, projects));
        }
        return add ? new SolutionEditResult(true, "slnf", AlreadyPresent: present) : new SolutionEditResult(true, "slnf", Changed: present);
    }

    internal static async Task<SolutionEditResult> AddProjectFileToSolutionFileAsync(string solutionPath, string projectPath, string? dotnetPath)
    {
        string slnAbs = SolutionNodeCompat.Resolve(solutionPath);
        string projAbs = SolutionNodeCompat.Resolve(projectPath);
        if (SolutionFilterFile.IsFilter(slnAbs))
            return await EditFilterAsync(slnAbs, projAbs, add: true, dotnetPath);
        string relPath = SolutionNodeCompat.Relative(SolutionNodeCompat.Dirname(slnAbs), projAbs).Replace('\\', '/');

        if (slnAbs.ToLowerInvariant().EndsWith(".slnx", StringComparison.Ordinal))
        {
            string raw = Js.ReadUtf8(slnAbs);
            string? folderHint = relPath.StartsWith("src/", StringComparison.Ordinal) ? "src"
                : relPath.StartsWith("tests/", StringComparison.Ordinal) ? "tests"
                : null;
            var updated = AddProjectToSlnxXml(raw, relPath, folderHint);
            if (updated.Changed)
                Js.WriteUtf8(slnAbs, updated.Xml);
            return new SolutionEditResult(true, "slnx-xml", AlreadyPresent: updated.AlreadyPresent);
        }

        if (string.IsNullOrEmpty(dotnetPath))
            return new SolutionEditResult(false, "dotnet-sln", Error: "dotnet CLI not found to modify classic .sln file.");
        string[] cliArgs = ["sln", slnAbs, "add", projAbs];
        var res = await ProcessRunner.RunAsync(dotnetPath, cliArgs, SolutionNodeCompat.Dirname(slnAbs), TimeSpan.FromSeconds(30));
        return res.Ok
            ? new SolutionEditResult(true, "dotnet-sln")
            : new SolutionEditResult(false, "dotnet-sln", Error: "Error: " + Js.ExecFailureMessage(dotnetPath, cliArgs, res));
    }

    internal static async Task<SolutionEditResult> RemoveProjectFileFromSolutionFileAsync(string solutionPath, string projectPath, string? dotnetPath)
    {
        string slnAbs = SolutionNodeCompat.Resolve(solutionPath);
        string projAbs = SolutionNodeCompat.Resolve(projectPath);
        if (SolutionFilterFile.IsFilter(slnAbs))
            return await EditFilterAsync(slnAbs, projAbs, add: false, dotnetPath);
        string relPath = SolutionNodeCompat.Relative(SolutionNodeCompat.Dirname(slnAbs), projAbs).Replace('\\', '/');

        if (slnAbs.ToLowerInvariant().EndsWith(".slnx", StringComparison.Ordinal))
        {
            string raw = Js.ReadUtf8(slnAbs);
            var updated = RemoveProjectFromSlnxXml(raw, relPath);
            if (updated.Changed)
                Js.WriteUtf8(slnAbs, updated.Xml);
            return new SolutionEditResult(true, "slnx-xml", Changed: updated.Changed);
        }

        if (string.IsNullOrEmpty(dotnetPath))
            return new SolutionEditResult(false, "dotnet-sln", Error: "dotnet CLI not found to modify classic .sln file.");
        string[] cliArgs = ["sln", slnAbs, "remove", projAbs];
        var res = await ProcessRunner.RunAsync(dotnetPath, cliArgs, SolutionNodeCompat.Dirname(slnAbs), TimeSpan.FromSeconds(30));
        return res.Ok
            ? new SolutionEditResult(true, "dotnet-sln", Changed: true)
            : new SolutionEditResult(false, "dotnet-sln", Error: "Error: " + Js.ExecFailureMessage(dotnetPath, cliArgs, res));
    }

    // ------------------------------------------------------------------ commands

    public static void Register(CSharpHost host, CSharpWorkspaceModel workspaceModel, Action? onMutated = null)
    {
        var subs = host.Context.Subscriptions;

        // 1. New .NET Project from `dotnet new list` templates
        subs.Add(host.Commands.Register("awacode.csharp.newProject", async (rawArgs, ct) =>
        {
            var args = Js.ObjectArg(rawArgs);
            var settings = host.GetSettings();
            var tooling = ServerDetector.DetectCSharpTooling(settings);
            var roots = Js.RootsFor(host, args);
            string? parentDirectory = Js.Str(args, "parentDirectory");
            string? baseRoot = !string.IsNullOrEmpty(parentDirectory) ? SolutionNodeCompat.Resolve(parentDirectory) : roots.FirstOrDefault();
            if (baseRoot is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "Open a workspace folder before creating a new .NET project.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-workspace" };
            }

            var discovered = Js.Truthy(args, "skipTemplateDiscovery")
                ? new DotnetTemplateDiscoveryResult("builtin-fallback", [.. BuiltinDotnetTemplates])
                : await DiscoverDotnetTemplatesAsync(tooling.Dotnet.Path, ct);

            string? template = Js.Str(args, "template");
            if (string.IsNullOrEmpty(template))
            {
                var items = discovered.Templates
                    .Select(t => new QuickPickItem($"{t.DisplayName} ({t.ShortName})") { Description = t.Tags, Detail = t.Description })
                    .ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "C#: 从 dotnet 模板新建项目 (New .NET Project)",
                    PlaceHolder = $"Select template ({discovered.Templates.Count} available via {discovered.Source})",
                    MatchOnDescription = true,
                    MatchOnDetail = true,
                }, ct);
                int index = Js.IndexOfReference(items, picked);
                if (index < 0) return Js.Cancelled();
                template = discovered.Templates[index].ShortName;
            }

            string? projectName = Js.Str(args, "name");
            if (string.IsNullOrEmpty(projectName))
            {
                projectName = await host.Window.ShowInputBoxAsync(new InputBoxOptions
                {
                    Title = $"New .NET {template} Project",
                    Prompt = "Enter project name (e.g. MyApp.Core)",
                    PlaceHolder = "MyApp.Core",
                    ValidateInput = static val => Task.FromResult(ValidateDotnetProjectOrSolutionName(val)),
                }, ct);
                if (string.IsNullOrEmpty(projectName)) return Js.Cancelled();
            }
            else
            {
                string? err = ValidateDotnetProjectOrSolutionName(projectName);
                if (err is not null) return new JsonObject { ["ok"] = false, ["error"] = err };
            }

            string trimmedName = Js.Trim(projectName);
            bool isTestTemplate = TestTemplateNameRegex().IsMatch(template);
            string targetParent = baseRoot;
            if (string.IsNullOrEmpty(parentDirectory))
            {
                if (isTestTemplate && Js.Exists(SolutionNodeCompat.Join(baseRoot, "tests")))
                    targetParent = SolutionNodeCompat.Join(baseRoot, "tests");
                else if (!isTestTemplate && Js.Exists(SolutionNodeCompat.Join(baseRoot, "src")))
                    targetParent = SolutionNodeCompat.Join(baseRoot, "src");
            }

            string outDir = SolutionNodeCompat.Join(targetParent, trimmedName);
            string expectedCsproj = SolutionNodeCompat.Join(outDir, $"{trimmedName}.csproj");

            if (Js.Truthy(args, "dryRun"))
            {
                return new JsonObject
                {
                    ["ok"] = true,
                    ["dryRun"] = true,
                    ["template"] = template,
                    ["templateSource"] = discovered.Source,
                    ["availableTemplateCount"] = discovered.Templates.Count,
                    ["projectName"] = trimmedName,
                    ["projectDirectory"] = outDir,
                    ["csprojPath"] = expectedCsproj,
                };
            }

            if (!tooling.Dotnet.Available || string.IsNullOrEmpty(tooling.Dotnet.Path))
            {
                await host.NotifyAsync(NotifyLevel.Error, "dotnet CLI was not found. Configure awacode.csharp.dotnetPath or install the .NET SDK.");
                return new JsonObject { ["ok"] = false, ["reason"] = "dotnet-not-found" };
            }

            string dotnetPath = tooling.Dotnet.Path;
            string[] newArgs = ["new", template, "-n", trimmedName, "-o", outDir];
            var run = await ProcessRunner.RunAsync(dotnetPath, newArgs, baseRoot, TimeSpan.FromSeconds(60), cancellation: ct);
            if (!run.Ok)
            {
                string message = Js.ExecFailureMessage(dotnetPath, newArgs, run);
                await host.NotifyAsync(NotifyLevel.Error, $"dotnet new failed: {message}");
                return new JsonObject
                {
                    ["ok"] = false,
                    ["error"] = message,
                    ["stdout"] = run.Stdout,
                    ["stderr"] = run.Stderr,
                };
            }

            string? addedToSolution = null;
            var snapshot = workspaceModel.Scan(roots.Count > 0 ? roots : [baseRoot], new WorkspaceScanOptions
            {
                WorkspaceState = host.WorkspaceStore,
                DefaultSolutionSetting = settings.DefaultSolution,
            });

            var addToSolutionProp = Js.Prop(args, "addToSolution");
            bool shouldAdd = addToSolutionProp is { } addValue && SolutionNodeCompat.Truthy(addValue);
            if (addToSolutionProp is null && snapshot.ActiveSolution is { } activeForPrompt && Js.Exists(expectedCsproj))
            {
                var choices = new[]
                {
                    new QuickPickItem($"Add to {SolutionNodeCompat.Basename(activeForPrompt.FilePath)}") { Description = "Recommended" },
                    new QuickPickItem("Skip adding to solution") { Description = "Keep standalone project" },
                };
                var choice = await host.Window.ShowQuickPickAsync(choices, new QuickPickOptions
                {
                    Title = "Add New Project to Active Solution?",
                    PlaceHolder = activeForPrompt.FilePath,
                }, ct);
                shouldAdd = Js.IndexOfReference(choices, choice) == 0;
            }

            if (shouldAdd && snapshot.ActiveSolution is { } active && Js.Exists(expectedCsproj))
            {
                var addRes = await AddProjectFileToSolutionFileAsync(active.FilePath, expectedCsproj, dotnetPath);
                if (addRes.Ok)
                    addedToSolution = active.FilePath;
            }

            onMutated?.Invoke();
            var opened = Js.Exists(expectedCsproj)
                ? await host.OpenAndShowFileAsync(expectedCsproj)
                : new OpenFileResult(false, false, null);

            await host.NotifyAsync(NotifyLevel.Info, $"Created .NET {template} project '{trimmedName}'.");
            var result = new JsonObject
            {
                ["ok"] = true,
                ["template"] = template,
                ["templateSource"] = discovered.Source,
                ["projectName"] = trimmedName,
                ["projectDirectory"] = outDir,
                ["csprojPath"] = expectedCsproj,
                ["addedToSolution"] = addedToSolution,
                ["stdout"] = run.Stdout,
                ["stderr"] = run.Stderr,
            };
            return Js.SpreadOpened(result, opened);
        }));

        // 2. New Solution (.slnx / .sln)
        subs.Add(host.Commands.Register("awacode.csharp.newSolution", async (rawArgs, ct) =>
        {
            var args = Js.ObjectArg(rawArgs);
            var roots = host.GetWorkspaceRoots();
            string? directory = Js.Str(args, "directory");
            string? targetDir = !string.IsNullOrEmpty(directory) ? SolutionNodeCompat.Resolve(directory) : roots.FirstOrDefault();
            if (targetDir is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "Open a workspace folder before creating a solution.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-workspace" };
            }

            string? format = Js.Str(args, "format");
            if (string.IsNullOrEmpty(format))
            {
                var items = new[]
                {
                    new QuickPickItem(".slnx (Modern XML Solution — Recommended)") { Description = ".NET 9/10/11" },
                    new QuickPickItem(".sln (Classic Visual Studio Solution)") { Description = "Legacy compatibility" },
                };
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = "C#: 新建解决方案 (.slnx / .sln)",
                    PlaceHolder = "Select solution format",
                }, ct);
                int index = Js.IndexOfReference(items, picked);
                if (index < 0) return Js.Cancelled();
                format = index == 0 ? "slnx" : "sln";
            }

            string? rawName = Js.Str(args, "name");
            if (string.IsNullOrEmpty(rawName))
            {
                rawName = await host.Window.ShowInputBoxAsync(new InputBoxOptions
                {
                    Title = $"New .{format} Solution",
                    Prompt = "Enter solution name",
                    Value = SolutionNodeCompat.Basename(targetDir),
                    ValidateInput = static val => Task.FromResult(ValidateDotnetProjectOrSolutionName(val)),
                }, ct);
                if (string.IsNullOrEmpty(rawName)) return Js.Cancelled();
            }
            else
            {
                string? err = ValidateDotnetProjectOrSolutionName(rawName);
                if (err is not null) return new JsonObject { ["ok"] = false, ["error"] = err };
            }

            string cleanName = SolutionExtensionRegex().ReplaceLiteral(Js.Trim(rawName), "", 1);
            string filePath = SolutionNodeCompat.Join(targetDir, $"{cleanName}.{format}");
            if (Js.Exists(filePath) && !Js.Truthy(args, "overwrite"))
            {
                await host.NotifyAsync(NotifyLevel.Warning, $"Solution already exists: {filePath}");
                return new JsonObject { ["ok"] = false, ["reason"] = "already-exists", ["filePath"] = filePath };
            }

            Directory.CreateDirectory(targetDir);
            var snap = workspaceModel.Scan([targetDir]);
            var relProjects = Js.Truthy(args, "includeWorkspaceProjects")
                ? snap.Projects.Select(p => SolutionNodeCompat.Relative(targetDir, p.FilePath).Replace('\\', '/')).ToList()
                : [];

            if (format == "slnx")
            {
                Js.WriteUtf8(filePath, BuildEmptySlnxXml(relProjects));
            }
            else
            {
                Js.WriteUtf8(filePath, BuildEmptySlnContent());
                if (relProjects.Count > 0)
                {
                    var tooling = ServerDetector.DetectCSharpTooling(host.GetSettings());
                    foreach (var p in snap.Projects)
                        await AddProjectFileToSolutionFileAsync(filePath, p.FilePath, tooling.Dotnet.Path);
                }
            }

            await host.WorkspaceStore.UpdateAsync(CSharpWorkspaceModel.StateActiveSolution, JsonValue.Create(filePath));
            await host.UpdateSettingAsync("defaultSolution", filePath, SettingScope.Workspace);
            onMutated?.Invoke();
            var opened = await host.OpenAndShowFileAsync(filePath);
            await host.NotifyAsync(NotifyLevel.Info, $"Created solution '{SolutionNodeCompat.Basename(filePath)}'.");

            var result = new JsonObject
            {
                ["ok"] = true,
                ["format"] = format,
                ["name"] = cleanName,
                ["filePath"] = filePath,
                ["includedProjects"] = relProjects.Count,
            };
            return Js.SpreadOpened(result, opened);
        }));

        // 3. Add Project to Active Solution
        subs.Add(host.Commands.Register("awacode.csharp.addProjectToSolution", async (rawArgs, ct) =>
        {
            var args = Js.ObjectArg(rawArgs);
            var settings = host.GetSettings();
            var roots = Js.RootsFor(host, args);
            var snap = workspaceModel.Scan(roots, new WorkspaceScanOptions
            {
                WorkspaceState = host.WorkspaceStore,
                DefaultSolutionSetting = settings.DefaultSolution,
            });

            string? solutionArg = Js.Str(args, "solutionPath");
            string? solutionPath = !string.IsNullOrEmpty(solutionArg) ? SolutionNodeCompat.Resolve(solutionArg) : snap.ActiveSolution?.FilePath;
            if (string.IsNullOrEmpty(solutionPath) || !Js.Exists(solutionPath))
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active .slnx or .sln solution found.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-active-solution" };
            }

            string? projectArg = Js.Str(args, "projectPath");
            string? projectPath = !string.IsNullOrEmpty(projectArg) ? SolutionNodeCompat.Resolve(projectArg) : null;
            if (projectPath is null)
            {
                var existingInSln = new HashSet<string>(
                    (snap.ActiveSolution?.Projects ?? []).Select(p => SolutionNodeCompat.Resolve(p.FullPath)),
                    StringComparer.Ordinal);
                var unadded = snap.Projects.Where(p => !existingInSln.Contains(SolutionNodeCompat.Resolve(p.FilePath))).ToList();
                var candidates = unadded.Count > 0 ? unadded : [.. snap.Projects];
                if (candidates.Count == 0)
                {
                    await host.NotifyAsync(NotifyLevel.Info, "No .csproj / .fsproj projects found in workspace.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-projects" };
                }
                var items = candidates.Select(p => new QuickPickItem(p.Name)
                {
                    Description = existingInSln.Contains(SolutionNodeCompat.Resolve(p.FilePath)) ? "Already in solution" : "Not yet in solution",
                    Detail = p.FilePath,
                }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = $"Add Project to {SolutionNodeCompat.Basename(solutionPath)}",
                    PlaceHolder = "Select project to add",
                }, ct);
                int index = Js.IndexOfReference(items, picked);
                if (index < 0) return Js.Cancelled();
                projectPath = candidates[index].FilePath;
            }

            var tooling = ServerDetector.DetectCSharpTooling(settings);
            var res = await AddProjectFileToSolutionFileAsync(solutionPath, projectPath, tooling.Dotnet.Path);
            if (res.Ok)
            {
                onMutated?.Invoke();
                await host.NotifyAsync(NotifyLevel.Info,
                    $"Added {SolutionNodeCompat.Basename(projectPath, SolutionNodeCompat.Extname(projectPath))} to {SolutionNodeCompat.Basename(solutionPath)}.");
            }
            var json = res.ToJson();
            json["solutionPath"] = solutionPath;
            json["projectPath"] = projectPath;
            return json;
        }));

        // 4. Remove Project from Active Solution
        subs.Add(host.Commands.Register("awacode.csharp.removeProjectFromSolution", async (rawArgs, ct) =>
        {
            var args = Js.ObjectArg(rawArgs);
            var settings = host.GetSettings();
            var roots = Js.RootsFor(host, args);
            var snap = workspaceModel.Scan(roots, new WorkspaceScanOptions
            {
                WorkspaceState = host.WorkspaceStore,
                DefaultSolutionSetting = settings.DefaultSolution,
            });

            string? solutionArg = Js.Str(args, "solutionPath");
            string? solutionPath = !string.IsNullOrEmpty(solutionArg) ? SolutionNodeCompat.Resolve(solutionArg) : snap.ActiveSolution?.FilePath;
            if (string.IsNullOrEmpty(solutionPath) || !Js.Exists(solutionPath))
            {
                await host.NotifyAsync(NotifyLevel.Warning, "No active .slnx or .sln solution found.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-active-solution" };
            }

            string? projectArg = Js.Str(args, "projectPath");
            string? projectPath = !string.IsNullOrEmpty(projectArg) ? SolutionNodeCompat.Resolve(projectArg) : null;
            if (projectPath is null)
            {
                var slnProjects = snap.ActiveSolution?.Projects ?? [];
                if (slnProjects.Count == 0)
                {
                    await host.NotifyAsync(NotifyLevel.Info, "Active solution has no projects to remove.");
                    return new JsonObject { ["ok"] = false, ["reason"] = "no-solution-projects" };
                }
                var items = slnProjects.Select(p => new QuickPickItem(p.Name)
                {
                    Description = p.RelativePath,
                    Detail = p.FullPath,
                }).ToList();
                var picked = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = $"Remove Project from {SolutionNodeCompat.Basename(solutionPath)}",
                    PlaceHolder = "Select project to remove",
                }, ct);
                int index = Js.IndexOfReference(items, picked);
                if (index < 0) return Js.Cancelled();
                projectPath = slnProjects[index].FullPath;
            }

            var tooling = ServerDetector.DetectCSharpTooling(settings);
            var res = await RemoveProjectFileFromSolutionFileAsync(solutionPath, projectPath, tooling.Dotnet.Path);
            if (res.Ok)
            {
                onMutated?.Invoke();
                await host.NotifyAsync(NotifyLevel.Info,
                    $"Removed {SolutionNodeCompat.Basename(projectPath, SolutionNodeCompat.Extname(projectPath))} from {SolutionNodeCompat.Basename(solutionPath)}.");
            }
            var json = res.ToJson();
            json["solutionPath"] = solutionPath;
            json["projectPath"] = projectPath;
            return json;
        }));

        // 5. Generate Standard Roslyn .editorconfig
        subs.Add(host.Commands.Register("awacode.csharp.generateEditorConfig", async (rawArgs, ct) =>
        {
            var args = Js.ObjectArg(rawArgs);
            var roots = host.GetWorkspaceRoots();
            string? workspaceRoot = Js.Str(args, "workspaceRoot");
            string? targetRoot = !string.IsNullOrEmpty(workspaceRoot) ? SolutionNodeCompat.Resolve(workspaceRoot) : roots.FirstOrDefault();
            if (targetRoot is null)
            {
                await host.NotifyAsync(NotifyLevel.Warning, "Open a workspace folder before generating .editorconfig.");
                return new JsonObject { ["ok"] = false, ["reason"] = "no-workspace" };
            }

            string filePath = SolutionNodeCompat.Join(targetRoot, ".editorconfig");
            bool allowOverwrite = Js.Truthy(args, "overwrite");
            if (Js.Exists(filePath) && !allowOverwrite)
            {
                if (Js.Truthy(args, "nonInteractive"))
                    return new JsonObject { ["ok"] = true, ["filePath"] = filePath, ["written"] = false, ["skipped"] = true };
                var items = new[]
                {
                    new QuickPickItem("Open existing .editorconfig") { Description = "Keep current file" },
                    new QuickPickItem("Overwrite with standard Roslyn .editorconfig") { Description = "Replace file contents" },
                };
                var choice = await host.Window.ShowQuickPickAsync(items, new QuickPickOptions
                {
                    Title = ".editorconfig already exists",
                    PlaceHolder = filePath,
                }, ct);
                int index = Js.IndexOfReference(items, choice);
                if (index < 0) return Js.Cancelled();
                allowOverwrite = index == 1;
                if (!allowOverwrite)
                {
                    var openedExisting = await host.OpenAndShowFileAsync(filePath);
                    var skipped = new JsonObject { ["ok"] = true, ["filePath"] = filePath, ["written"] = false, ["skipped"] = true };
                    return Js.SpreadOpened(skipped, openedExisting);
                }
            }

            var settings = host.GetSettings();
            string content = BuildStandardCSharpEditorConfig(settings.UseFileScopedNamespaces, settings.SortSystemUsingsFirst);
            Directory.CreateDirectory(targetRoot);
            Js.WriteUtf8(filePath, content);
            var opened = await host.OpenAndShowFileAsync(filePath);
            host.Log($"Generated standard C#/.NET .editorconfig at {filePath}");
            await host.NotifyAsync(NotifyLevel.Info, "Generated standard C# / .NET .editorconfig.");

            var result = new JsonObject
            {
                ["ok"] = true,
                ["filePath"] = filePath,
                ["written"] = true,
                ["skipped"] = false,
                ["content"] = content,
            };
            return Js.SpreadOpened(result, opened);
        }));
    }

    /// <summary>
    /// JS/Node semantics shared by the NuGet, project and project-wizard command ports (argument objects, truthiness,
    /// fs.readFileSync/writeFileSync utf8, String.prototype.replace templates, execFile error messages).
    /// </summary>
    internal static class Js
    {
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        /// <summary><c>rawArgs &amp;&amp; typeof rawArgs === 'object' ? rawArgs : undefined</c> (arrays have no named properties).</summary>
        public static JsonElement? ObjectArg(CommandArgs args) =>
            args.Count > 0 && args[0].ValueKind == JsonValueKind.Object ? args[0] : null;

        public static JsonElement? Prop(JsonElement? obj, string name) => SolutionNodeCompat.Prop(obj, name);

        public static string? Str(JsonElement? obj, string name) =>
            Prop(obj, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

        public static bool Truthy(JsonElement? obj, string name) => SolutionNodeCompat.Truthy(Prop(obj, name));

        /// <summary><c>args?.workspaceRoot ? [resolve(args.workspaceRoot)] : runtime.getWorkspaceRoots()</c>.</summary>
        public static IReadOnlyList<string> RootsFor(CSharpHost host, JsonElement? args) =>
            Str(args, "workspaceRoot") is { Length: > 0 } root ? [SolutionNodeCompat.Resolve(root)] : host.GetWorkspaceRoots();

        public static string Trim(string s) => SolutionNodeCompat.JsTrim(s);

        public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

        /// <summary><c>readFileSync(path, 'utf8')</c>: a leading BOM stays in the string (and is written back).</summary>
        public static string ReadUtf8(string path) => Encoding.UTF8.GetString(File.ReadAllBytes(path));

        public static void WriteUtf8(string path, string content) => File.WriteAllText(path, content, Utf8NoBom);

        public static JsonObject Cancelled() => new() { ["ok"] = false, ["cancelled"] = true };

        public static JsonArray StringArray(IEnumerable<string> values)
        {
            var array = new JsonArray();
            foreach (string v in values)
                array.Add((JsonNode?)JsonValue.Create(v));
            return array;
        }

        /// <summary><c>{ ...result, ...opened }</c> with <c>{ opened, shown, uri? }</c>.</summary>
        public static JsonObject SpreadOpened(JsonObject result, OpenFileResult opened)
        {
            result["opened"] = opened.Opened;
            result["shown"] = opened.Shown;
            if (opened.Uri is not null)
                result["uri"] = opened.Uri;
            return result;
        }

        /// <summary>Index of the quick pick item instance the user chose (items are records, so compare references).</summary>
        public static int IndexOfReference(IReadOnlyList<QuickPickItem> items, QuickPickItem? picked)
        {
            if (picked is null) return -1;
            for (int i = 0; i < items.Count; i++)
            {
                if (ReferenceEquals(items[i], picked)) return i;
            }
            return -1;
        }

        /// <summary>The message of the Error node's execFile rejects with (<c>Command failed: cmd\nstderr</c>).</summary>
        public static string ExecFailureMessage(string file, IReadOnlyList<string> args, ProcessResult result)
        {
            if (result.ExitCode == -1 && !result.TimedOut && result.Stdout.Length == 0 && !File.Exists(file))
                return $"spawn {file} ENOENT";
            return $"Command failed: {string.Join(' ', [file, .. args])}\n{result.Stderr}";
        }

        /// <summary><c>String.prototype.replace(regex, template)</c> for a non-global regex (JS GetSubstitution rules).</summary>
        public static string ReplaceFirst(Regex regex, string input, string template)
        {
            int captureCount = regex.GetGroupNumbers().Length - 1;
            return regex.Replace(input, m =>
            {
                var groups = new string?[captureCount + 1];
                for (int n = 0; n <= captureCount; n++)
                    groups[n] = m.Groups[n].Success ? m.Groups[n].Value : null;
                return GetSubstitution(input, m.Index, m.Length, groups, template);
            }, 1);
        }

        /// <summary><see cref="ReplaceFirst(Regex, string, string)"/> for a match found without a regex.</summary>
        public static string ReplaceFirst(string input, ScanMatch match, string template) =>
            string.Concat(
                input.AsSpan(0, match.Index),
                GetSubstitution(input, match.Index, match.Length, match.Groups, template),
                input.AsSpan(match.Index + match.Length));

        /// <param name="groups">groups[0] is the whole match; null marks a group that did not participate.</param>
        private static string GetSubstitution(string input, int index, int length, string?[] groups, string template)
        {
            int captureCount = groups.Length - 1;
            var sb = new StringBuilder(template.Length + length);
            int i = 0;
            while (i < template.Length)
            {
                char ch = template[i];
                if (ch != '$' || i + 1 >= template.Length)
                {
                    sb.Append(ch);
                    i++;
                    continue;
                }
                char next = template[i + 1];
                switch (next)
                {
                    case '$':
                        sb.Append('$');
                        i += 2;
                        continue;
                    case '&':
                        sb.Append(groups[0]);
                        i += 2;
                        continue;
                    case '`':
                        sb.Append(input, 0, index);
                        i += 2;
                        continue;
                    case '\'':
                        sb.Append(input, index + length, input.Length - (index + length));
                        i += 2;
                        continue;
                }
                if (char.IsAsciiDigit(next))
                {
                    int one = next - '0';
                    if (i + 2 < template.Length && char.IsAsciiDigit(template[i + 2]))
                    {
                        int two = one * 10 + (template[i + 2] - '0');
                        if (two >= 1 && two <= captureCount)
                        {
                            sb.Append(groups[two]);
                            i += 3;
                            continue;
                        }
                    }
                    if (one >= 1 && one <= captureCount)
                    {
                        sb.Append(groups[one]);
                        i += 2;
                        continue;
                    }
                }
                sb.Append('$');
                i++;
            }
            return sb.ToString();
        }
    }
}
