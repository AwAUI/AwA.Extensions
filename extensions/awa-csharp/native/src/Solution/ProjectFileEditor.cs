namespace AwaCSharp;

/// <summary>In-place edits of SDK-style project files: properties, project references and package references.</summary>
internal static class ProjectFileEditor
{
    /// <summary>Properties the manager edits, with the values offered in the UI (empty: free text).</summary>
    public static readonly IReadOnlyList<(string Name, string Label, IReadOnlyList<string> Options)> EditableProperties =
    [
        ("TargetFramework", "目标框架（多个用 ; 分隔）", []),
        ("OutputType", "输出类型", ["Library", "Exe", "WinExe"]),
        ("RootNamespace", "根命名空间", []),
        ("AssemblyName", "程序集名称", []),
        ("LangVersion", "语言版本", ["latest", "preview", "default"]),
        ("Nullable", "可空引用类型", ["enable", "disable", "warnings", "annotations"]),
        ("ImplicitUsings", "隐式 using", ["enable", "disable"]),
        ("TreatWarningsAsErrors", "警告视为错误", ["true", "false"]),
        ("GenerateDocumentationFile", "生成 XML 文档", ["true", "false"]),
        ("IsPackable", "可打包", ["true", "false"]),
        ("Version", "版本", []),
        ("Authors", "作者", []),
        ("Description", "描述", []),
        ("PublishAot", "NativeAOT 发布", ["true", "false"]),
    ];

    private static XmlSpanDocument Load(string xml)
    {
        if (!XmlSpanDocument.TryParse(xml, out var doc, out string error))
            throw new SolutionEditException($"项目文件不是有效的 XML：{error}");
        return doc.Root.Is("Project") ? doc : throw new SolutionEditException("不是 MSBuild 项目文件。");
    }

    // ------------------------------------------------------------------ properties

    private static XmlSpanElement? FindProperty(XmlSpanDocument doc, string name) =>
        doc.Named(name).LastOrDefault(static e => e.Parent is { } p && p.Is("PropertyGroup") && !e.IsConditional);

    /// <summary>Value declared unconditionally in this file (not inherited from Directory.Build.props).</summary>
    public static string? GetProperty(string xml, string name)
    {
        var doc = Load(xml);
        if (name.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) && FindProperty(doc, "TargetFrameworks") is { } plural)
            return doc.InnerText(plural);
        return FindProperty(doc, name) is { } e ? doc.InnerText(e) : null;
    }

    /// <summary>Sets a property; an empty value removes it so the inherited or SDK default applies.</summary>
    public static string SetProperty(string xml, string name, string? value)
    {
        value = value?.Trim() ?? "";
        if (value.Any(char.IsControl)) throw new SolutionEditException($"{name} 的值无效。");
        if (name.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase))
        {
            bool many = value.Contains(';', StringComparison.Ordinal);
            string obsolete = many ? "TargetFramework" : "TargetFrameworks";
            string wanted = many ? "TargetFrameworks" : "TargetFramework";
            var current = Load(xml);
            if (value.Length > 0 && FindProperty(current, wanted) is null && FindProperty(current, obsolete) is { } old)
            {
                // Replace in place so the property keeps its position.
                return string.Concat(xml.AsSpan(0, old.Start), $"<{wanted}>{XmlSpanDocument.Escape(value)}</{wanted}>", xml.AsSpan(old.End));
            }
            if (FindProperty(current, obsolete) is { } stale) xml = current.Remove(stale);
            name = wanted;
        }

        var doc = Load(xml);
        var existing = FindProperty(doc, name);
        if (value.Length == 0) return existing is null ? xml : doc.Remove(existing);
        if (existing is not null) return doc.InnerText(existing) == value ? xml : doc.SetInnerText(existing, value);
        string element = $"<{name}>{XmlSpanDocument.Escape(value)}</{name}>";
        var group = doc.Root.ChildrenNamed("PropertyGroup").FirstOrDefault(static g => !g.IsConditional);
        return group is not null
            ? doc.InsertChild(group, element)
            : doc.InsertChild(doc.Root, $"<PropertyGroup>\n  {element}\n</PropertyGroup>");
    }

    // ------------------------------------------------------------------ project references

    public static string AddProjectReference(string xml, string relativePath)
    {
        var doc = Load(xml);
        if (FindReferences(doc, relativePath).Any()) return xml;
        return InsertItem(doc, "ProjectReference", $"<ProjectReference Include=\"{XmlSpanDocument.Escape(relativePath.Replace('/', '\\'))}\" />");
    }

    public static string RemoveProjectReference(string xml, string relativePath)
    {
        while (true)
        {
            var doc = Load(xml);
            if (FindReferences(doc, relativePath).FirstOrDefault() is not { } reference) return xml;
            xml = RemoveItem(doc, reference);
        }
    }

    private static IEnumerable<XmlSpanElement> FindReferences(XmlSpanDocument doc, string relativePath) =>
        doc.Named("ProjectReference").Where(e => string.Equals(
            SolutionParser.NormalizeRelPath(e["Include"] ?? ""), SolutionParser.NormalizeRelPath(relativePath), SolutionNodeCompat.PathComparison));

    /// <summary>The path <c>a → … → a</c> that referencing <paramref name="to"/> from <paramref name="from"/> would close, or null.</summary>
    public static IReadOnlyList<string>? FindReferenceCycle(IReadOnlyList<ParsedProject> projects, string from, string to)
    {
        var byPath = new Dictionary<string, ParsedProject>(StringComparer.Ordinal);
        foreach (var p in projects) byPath[SolutionNodeCompat.Resolve(p.FilePath)] = p;
        from = SolutionNodeCompat.Resolve(from);
        var trail = new List<string> { from };
        var visited = new HashSet<string>(StringComparer.Ordinal);

        bool Visit(string path)
        {
            trail.Add(path);
            if (path == from) return true;
            if (visited.Add(path) && byPath.TryGetValue(path, out var project))
            {
                foreach (var reference in project.ProjectReferences)
                {
                    if (Visit(SolutionNodeCompat.Resolve(reference.FullPath))) return true;
                }
            }
            trail.RemoveAt(trail.Count - 1);
            return false;
        }

        return Visit(SolutionNodeCompat.Resolve(to))
            ? [.. trail.Select(static p => SolutionNodeCompat.Basename(p, SolutionNodeCompat.Extname(p)))]
            : null;
    }

    // ------------------------------------------------------------------ packages

    /// <summary>A version that can be compared and replaced: not a range, wildcard or MSBuild expression.</summary>
    public static bool IsPlainVersion([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? version) =>
        !string.IsNullOrWhiteSpace(version) && char.IsAsciiDigit(version.Trim()[0]) && version.AsSpan().IndexOfAny("*[](),$ ") < 0;

    private static bool IsPackage(XmlSpanElement e, string id) =>
        string.Equals((e["Include"] ?? e["Update"])?.Trim(), id, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when a reference of <paramref name="id"/> overrides the central version.</summary>
    public static bool HasVersionOverride(string xml, string id) =>
        Load(xml).Named("PackageReference").Any(e => IsPackage(e, id) && (e.Attribute("VersionOverride") is not null || e.ChildrenNamed("VersionOverride").Any()));

    public static bool HasPackage(string xml, string id) => Load(xml).Named("PackageReference").Any(e => IsPackage(e, id));

    /// <summary>
    /// Adds or updates a <c>PackageReference</c>. With <paramref name="version"/> null (central management) the reference
    /// is made versionless; <paramref name="attribute"/> selects <c>Version</c> or <c>VersionOverride</c>.
    /// </summary>
    public static string SetPackageReference(string xml, string id, string? version, string attribute = "Version")
    {
        if (!HasPackage(xml, id))
        {
            string versionPart = version is null ? "" : $" {attribute}=\"{XmlSpanDocument.Escape(version)}\"";
            return InsertItem(Load(xml), "PackageReference", $"<PackageReference Include=\"{XmlSpanDocument.Escape(id)}\"{versionPart} />");
        }
        return SetVersions(xml, "PackageReference", id, version, attribute);
    }

    public static string SetCentralVersion(string xml, string id, string version) =>
        Load(xml).Named("PackageVersion").Any(e => IsPackage(e, id))
            ? SetVersions(xml, "PackageVersion", id, version, "Version")
            : InsertItem(Load(xml), "PackageVersion", $"<PackageVersion Include=\"{XmlSpanDocument.Escape(id)}\" Version=\"{XmlSpanDocument.Escape(version)}\" />");

    /// <summary>Every place in a file that states a version: (item, id, attribute or child holding the version, version).</summary>
    public static IReadOnlyList<(XmlSpanElement Element, string Id, string Kind, string Version)> VersionDeclarations(XmlSpanDocument doc)
    {
        var found = new List<(XmlSpanElement, string, string, string)>();
        foreach (var e in doc.All.Where(static e => e.Is("PackageReference") || e.Is("PackageVersion") || e.Is("GlobalPackageReference")))
        {
            if ((e["Include"] ?? e["Update"])?.Trim() is not { Length: > 0 } id) continue;
            foreach (string kind in (ReadOnlySpan<string>)["VersionOverride", "Version"])
            {
                string? version = e[kind] ?? (e.ChildrenNamed(kind).FirstOrDefault() is { } child ? doc.InnerText(child) : null);
                if (string.IsNullOrWhiteSpace(version)) continue;
                found.Add((e, id, kind, version.Trim()));
                break;
            }
        }
        return found;
    }

    /// <summary>Raises the plain versions stated for <paramref name="id"/>; ranges, expressions and newer versions stay.</summary>
    public static string UpgradeDeclarations(string xml, string id, string version)
    {
        while (true)
        {
            var doc = Load(xml);
            var next = VersionDeclarations(doc).FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase)
                && IsPlainVersion(d.Version) && NuGetClient.CompareNuGetVersions(d.Version, version) < 0);
            if (next.Element is null) return xml;
            var child = next.Element.ChildrenNamed(next.Kind).FirstOrDefault();
            xml = next.Element.Attribute(next.Kind) is null && child is not null
                ? doc.SetInnerText(child, version)
                : doc.SetAttribute(next.Element, next.Kind, version);
        }
    }

    public static string RemovePackage(string xml, string id, string element = "PackageReference")
    {
        while (true)
        {
            var doc = Load(xml);
            if (doc.Named(element).FirstOrDefault(e => IsPackage(e, id)) is not { } reference) return xml;
            xml = RemoveItem(doc, reference);
        }
    }

    /// <summary>Updates every matching item: multi-targeted projects may declare a package once per framework.</summary>
    private static string SetVersions(string xml, string element, string id, string? version, string attribute)
    {
        int count = Load(xml).Named(element).Count(e => IsPackage(e, id));
        for (int i = 0; i < count; i++)
        {
            var doc = Load(xml);
            var item = doc.Named(element).Where(e => IsPackage(e, id)).ElementAt(i);
            var child = item.ChildrenNamed(attribute).FirstOrDefault();
            string? current = item[attribute] ?? (child is null ? null : doc.InnerText(child));
            if (version is null)
            {
                xml = child is not null ? doc.Remove(child) : doc.RemoveAttribute(item, attribute);
                continue;
            }
            if (current is not null && current.Contains("$(", StringComparison.Ordinal))
                throw new SolutionEditException($"{id} 的版本由 MSBuild 属性 {current} 控制，请直接修改该属性的定义。");
            xml = child is not null ? doc.SetInnerText(child, version) : doc.SetAttribute(item, attribute, version);
        }
        return xml;
    }

    // ------------------------------------------------------------------ items

    private static string InsertItem(XmlSpanDocument doc, string kind, string element)
    {
        // Never add to a conditional group: the item would silently apply to one configuration or framework only.
        var last = doc.Named(kind).LastOrDefault(static e => e.Parent is { } p && p.Is("ItemGroup") && !e.IsConditional);
        return last is not null
            ? doc.InsertChild(last.Parent!, element, after: last)
            : doc.InsertChild(doc.Root, $"<ItemGroup>\n  {element}\n</ItemGroup>");
    }

    private static string RemoveItem(XmlSpanDocument doc, XmlSpanElement item)
    {
        bool onlyChild = item.Parent is { Children.Count: 1 } group && group.Is("ItemGroup") && group.Attributes.Count == 0
            && !doc.Text[group.OpenEnd..group.CloseStart].Contains("<!--", StringComparison.Ordinal);
        return doc.Remove(onlyChild ? item.Parent! : item);
    }
}
