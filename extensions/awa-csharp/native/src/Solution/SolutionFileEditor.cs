using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaCSharp;

/// <summary>An edit the user asked for cannot be applied; the message is shown as is.</summary>
public sealed class SolutionEditException(string message) : Exception(message);

/// <summary>
/// Edits the structure <c>dotnet sln</c> cannot: solution folders (create, rename, remove, nest), project placement and
/// solution items, for <c>.slnx</c> and classic <c>.sln</c>. Every method takes and returns the file text and touches
/// only the affected lines. Folder paths use the <c>/a/b/</c> form; <c>/</c> is the solution root.
/// </summary>
internal static class SolutionFileEditor
{
    public const string DefaultItemsFolder = "/Solution Items/";

    public static bool IsSlnx(string solutionPath) => solutionPath.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? folder) => SolutionExplorerProvider.NormalizeFolderPath(folder);

    public static string Parent(string folder) => SolutionExplorerProvider.ParentFolderPath(folder);

    public static string LeafName(string folder) => folder.Trim('/').Split('/')[^1];

    public static string? ValidateFolderName(string? name)
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) return "文件夹名称不能为空。";
        if (trimmed.AsSpan().IndexOfAny("/\\:*?\"<>|#%") >= 0 || trimmed.Any(char.IsControl) || trimmed is "." or "..")
            return "文件夹名称不能包含 / \\ : * ? \" < > | # %。";
        return null;
    }

    private static ParsedSolution Parse(string text, bool slnx) =>
        slnx ? SolutionParser.ParseSlnx(text, "/s/x.slnx") : SolutionParser.ParseSln(text, "/s/x.sln");

    private static bool Exists(string text, bool slnx, string folder) =>
        SolutionExplorerProvider.CollectAllFolderPaths(Parse(text, slnx)).Contains(folder);

    private static bool SamePath(string a, string b) =>
        string.Equals(SolutionParser.NormalizeRelPath(a), SolutionParser.NormalizeRelPath(b), SolutionNodeCompat.PathComparison);

    // ------------------------------------------------------------------ folders

    /// <summary>Creates <paramref name="folder"/> and its missing ancestors.</summary>
    public static string AddFolder(string text, bool slnx, string folder)
    {
        folder = Normalize(folder);
        if (folder == "/") return text;
        foreach (string segment in folder.Trim('/').Split('/'))
        {
            if (ValidateFolderName(segment) is { } error) throw new SolutionEditException(error);
        }
        var missing = new Stack<string>();
        for (string f = folder; f != "/"; f = Parent(f)) missing.Push(f);
        foreach (string f in missing)
            text = slnx ? Slnx.AddFolder(text, f) : Sln.AddFolder(text, f);
        return text;
    }

    public static string RenameFolder(string text, bool slnx, string folder, string newName)
    {
        folder = Normalize(folder);
        if (ValidateFolderName(newName) is { } error) throw new SolutionEditException(error);
        string target = Normalize(Parent(folder) + newName.Trim());
        if (!Exists(text, slnx, folder)) throw new SolutionEditException($"解决方案文件夹 {folder} 不存在。");
        if (target == folder) return text;
        if (Exists(text, slnx, target)) throw new SolutionEditException($"已存在同名文件夹 {target}。");
        return slnx ? Slnx.RenameFolder(text, folder, target) : Sln.RenameFolder(text, folder, newName.Trim());
    }

    /// <summary>
    /// Removes <paramref name="folder"/>. Its projects and subfolders move up one level; its solution items are only
    /// unlinked (files stay on disk).
    /// </summary>
    public static string RemoveFolder(string text, bool slnx, string folder)
    {
        folder = Normalize(folder);
        if (folder == "/" || !Exists(text, slnx, folder)) throw new SolutionEditException($"解决方案文件夹 {folder} 不存在。");
        string parent = Parent(folder);
        string Lift(string path) => parent + path[folder.Length..];
        bool Inside(string? path) => path is not null && path.StartsWith(folder, StringComparison.Ordinal);

        var before = Parse(text, slnx);
        var subfolders = SolutionExplorerProvider.CollectAllFolderPaths(before)
            .Where(f => Inside(f) && f != folder).OrderByDescending(static f => f.Length).ToList();
        foreach (string sub in subfolders)
            text = AddFolder(text, slnx, Lift(sub));
        foreach (var project in before.Projects.Where(p => Inside(NormalizeOrNull(p.FolderPath))))
            text = MoveProject(text, slnx, project.RelativePath, Lift(Normalize(project.FolderPath)));
        foreach (var item in before.Items.Where(i => Inside(i.FolderPath) && i.FolderPath != folder))
            text = AddItem(RemoveItem(text, slnx, item.FolderPath, item.RelativePath), slnx, Lift(item.FolderPath), item.RelativePath);
        foreach (string f in subfolders.Append(folder))
        {
            // Lifting "/a/a/" out of "/a/" lands on "/a/" itself: that folder stays.
            if (!subfolders.Any(s => Lift(s) == f))
                text = slnx ? Slnx.DeleteFolder(text, f) : Sln.DeleteFolder(text, f);
        }
        return text;
    }

    private static string? NormalizeOrNull(string? folder) => string.IsNullOrEmpty(folder) ? null : Normalize(folder);

    // ------------------------------------------------------------------ projects and items

    /// <summary>Moves a project of the solution into <paramref name="folder"/> (created when missing).</summary>
    public static string MoveProject(string text, bool slnx, string relativeProjectPath, string folder)
    {
        folder = Normalize(folder);
        var entry = Parse(text, slnx).Projects.FirstOrDefault(p => SamePath(p.RelativePath, relativeProjectPath))
            ?? throw new SolutionEditException($"项目 {relativeProjectPath} 不在解决方案中。");
        if (Normalize(entry.FolderPath) == folder) return text;
        text = AddFolder(text, slnx, folder);
        return slnx ? Slnx.MoveProject(text, relativeProjectPath, folder) : Sln.MoveProject(text, entry.Guid!, folder);
    }

    public static string AddItem(string text, bool slnx, string folder, string relativeFile)
    {
        folder = Normalize(folder);
        // Both formats only allow files inside a folder.
        if (folder == "/") folder = DefaultItemsFolder;
        if (Parse(text, slnx).Items.Any(i => i.FolderPath == folder && SamePath(i.RelativePath, relativeFile))) return text;
        text = AddFolder(text, slnx, folder);
        return slnx ? Slnx.AddItem(text, folder, relativeFile) : Sln.AddItem(text, folder, relativeFile);
    }

    public static string RemoveItem(string text, bool slnx, string folder, string relativeFile) => slnx
        ? Slnx.RemoveItem(text, Normalize(folder), relativeFile)
        : Sln.RemoveItem(text, Normalize(folder), relativeFile);

    // ------------------------------------------------------------------ .slnx

    private static class Slnx
    {
        private static XmlSpanDocument Load(string text) =>
            XmlSpanDocument.TryParse(text, out var doc, out string error)
                ? doc
                : throw new SolutionEditException($"解决方案文件不是有效的 XML：{error}");

        /// <summary>Full path of a Folder element; the format stores full paths, nested relative names are tolerated.</summary>
        private static string PathOf(XmlSpanElement folder)
        {
            string name = folder["Name"] ?? "";
            return name.StartsWith('/') || folder.Parent is not { } p || !p.Is("Folder")
                ? Normalize(name)
                : Normalize(PathOf(p) + name.Trim('/'));
        }

        private static IEnumerable<XmlSpanElement> Folders(XmlSpanDocument doc, string path) =>
            doc.Named("Folder").Where(f => PathOf(f) == path);

        public static string AddFolder(string text, string path)
        {
            var doc = Load(text);
            if (Folders(doc, path).Any()) return text;
            return doc.InsertChild(doc.Root, $"<Folder Name=\"{XmlSpanDocument.Escape(path)}\" />",
                after: doc.Root.ChildrenNamed("Folder").LastOrDefault());
        }

        public static string RenameFolder(string text, string from, string to)
        {
            while (true)
            {
                var doc = Load(text);
                var next = doc.Named("Folder").FirstOrDefault(f =>
                    (f["Name"] ?? "").StartsWith('/') && Normalize(f["Name"]).StartsWith(from, StringComparison.Ordinal));
                if (next is null)
                {
                    var relative = Folders(doc, from).FirstOrDefault();
                    return relative is null ? text : doc.SetAttribute(relative, "Name", LeafName(to));
                }
                text = doc.SetAttribute(next, "Name", to + Normalize(next["Name"])[from.Length..]);
            }
        }

        public static string DeleteFolder(string text, string path)
        {
            while (true)
            {
                var doc = Load(text);
                if (Folders(doc, path).FirstOrDefault() is not { } folder) return text;
                text = doc.Remove(folder);
            }
        }

        public static string MoveProject(string text, string relativePath, string folder)
        {
            var doc = Load(text);
            var project = doc.Named("Project").First(p => SamePath(p["Path"] ?? "", relativePath));
            // Project elements can carry per-project configuration children: move the source, not a rebuilt tag.
            string source = Unindent(doc, project);
            doc = Load(doc.Remove(project));
            return doc.InsertChild(folder == "/" ? doc.Root : Folders(doc, folder).First(), source);
        }

        private static string Unindent(XmlSpanDocument doc, XmlSpanElement e)
        {
            var (start, _) = doc.LineSpan(e);
            string indent = doc.Text[start..e.Start];
            var lines = doc.Source(e).ReplaceLineEndings("\n").Split('\n');
            for (int i = 1; i < lines.Length; i++)
            {
                if (indent.Length > 0 && lines[i].StartsWith(indent, StringComparison.Ordinal)) lines[i] = lines[i][indent.Length..];
            }
            return string.Join('\n', lines);
        }

        public static string AddItem(string text, string folder, string file)
        {
            var doc = Load(text);
            var parent = Folders(doc, folder).First();
            return doc.InsertChild(parent, $"<File Path=\"{XmlSpanDocument.Escape(file.Replace('\\', '/'))}\" />",
                after: parent.ChildrenNamed("File").LastOrDefault());
        }

        public static string RemoveItem(string text, string folder, string file)
        {
            var doc = Load(text);
            var item = Folders(doc, folder).SelectMany(static f => f.ChildrenNamed("File")).FirstOrDefault(f => SamePath(f["Path"] ?? "", file));
            return item is null ? text : doc.Remove(item);
        }
    }

    // ------------------------------------------------------------------ classic .sln

    private static class Sln
    {
        private const string FolderType = "{" + SolutionParser.SolutionFolderTypeGuid + "}";

        private sealed class Lines
        {
            private readonly string eol;
            public List<string> Items { get; }

            public Lines(string text)
            {
                eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                Items = [.. text.ReplaceLineEndings("\n").Split('\n')];
            }

            public override string ToString() => string.Join(eol, Items);

            public int Find(Func<string, bool> match, int from = 0) => Items.FindIndex(Math.Max(0, from), l => match(l.Trim()));

            /// <summary>Line index of the <c>Project(...)</c> header of <paramref name="guid"/>.</summary>
            public int ProjectHeader(string guid) => Find(l =>
                l.StartsWith("Project(", StringComparison.OrdinalIgnoreCase) && l.EndsWith($"\"{{{guid}}}\"", StringComparison.OrdinalIgnoreCase));

            public int ProjectEnd(int header) => Find(static l => l.Equals("EndProject", StringComparison.OrdinalIgnoreCase), header);

            public (int Start, int End) NestedSection()
            {
                int start = Find(static l => l.StartsWith("GlobalSection(NestedProjects)", StringComparison.OrdinalIgnoreCase));
                if (start < 0)
                {
                    int endGlobal = Find(static l => l.Equals("EndGlobal", StringComparison.OrdinalIgnoreCase));
                    if (endGlobal < 0)
                    {
                        while (Items.Count > 0 && Items[^1].Length == 0) Items.RemoveAt(Items.Count - 1);
                        Items.AddRange(["Global", "EndGlobal", ""]);
                        endGlobal = Items.Count - 2;
                    }
                    Items.InsertRange(endGlobal, ["\tGlobalSection(NestedProjects) = preSolution", "\tEndGlobalSection"]);
                    start = endGlobal;
                }
                return (start, Find(static l => l.Equals("EndGlobalSection", StringComparison.OrdinalIgnoreCase), start));
            }

            public void SetParent(string childGuid, string? parentGuid)
            {
                var (start, end) = NestedSection();
                string prefix = $"{{{childGuid}}}";
                for (int i = end - 1; i > start; i--)
                {
                    if (Items[i].Trim().StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        Items.RemoveAt(i);
                        end--;
                    }
                }
                if (parentGuid is not null)
                    Items.Insert(end, $"\t\t{{{childGuid}}} = {{{parentGuid}}}");
                else if (end == start + 1)
                    Items.RemoveRange(start, 2);
            }
        }

        private static string? FolderGuid(string text, string path) =>
            path == "/" ? null : Parse(text, slnx: false).Folders.FirstOrDefault(f => Normalize(f.Path) == path)?.Guid;

        private static string RequireFolder(string text, string path) =>
            FolderGuid(text, path) ?? throw new SolutionEditException($"解决方案文件夹 {path} 不存在。");

        public static string AddFolder(string text, string path)
        {
            if (FolderGuid(text, path) is not null) return text;
            string? parent = FolderGuid(text, Parent(path));
            string guid = Guid.NewGuid().ToString("D").ToUpperInvariant();
            string name = LeafName(path);
            var lines = new Lines(text);
            int global = lines.Find(static l => l.Equals("Global", StringComparison.OrdinalIgnoreCase));
            if (global < 0) global = lines.Items.Count > 0 && lines.Items[^1].Length == 0 ? lines.Items.Count - 1 : lines.Items.Count;
            lines.Items.InsertRange(global, [$"Project(\"{FolderType}\") = \"{name}\", \"{name}\", \"{{{guid}}}\"", "EndProject"]);
            if (parent is not null) lines.SetParent(guid, parent);
            return lines.ToString();
        }

        public static string RenameFolder(string text, string path, string newName)
        {
            string guid = RequireFolder(text, path);
            var lines = new Lines(text);
            lines.Items[lines.ProjectHeader(guid)] = $"Project(\"{FolderType}\") = \"{newName}\", \"{newName}\", \"{{{guid}}}\"";
            return lines.ToString();
        }

        public static string DeleteFolder(string text, string path)
        {
            if (FolderGuid(text, path) is not { } guid) return text;
            var lines = new Lines(text);
            lines.SetParent(guid, null);
            int header = lines.ProjectHeader(guid);
            lines.Items.RemoveRange(header, lines.ProjectEnd(header) - header + 1);
            return lines.ToString();
        }

        public static string MoveProject(string text, string projectGuid, string folder)
        {
            string? parent = folder == "/" ? null : RequireFolder(text, folder);
            var lines = new Lines(text);
            lines.SetParent(projectGuid, parent);
            return lines.ToString();
        }

        private static (int Start, int End) ItemsSection(Lines lines, string guid)
        {
            int header = lines.ProjectHeader(guid);
            int end = lines.ProjectEnd(header);
            int start = lines.Find(static l => l.StartsWith("ProjectSection(SolutionItems)", StringComparison.OrdinalIgnoreCase), header);
            if (start < 0 || start > end) return (-1, end);
            return (start, lines.Find(static l => l.Equals("EndProjectSection", StringComparison.OrdinalIgnoreCase), start));
        }

        public static string AddItem(string text, string folder, string file)
        {
            string guid = RequireFolder(text, folder);
            string path = file.Replace('/', '\\');
            var lines = new Lines(text);
            var (start, end) = ItemsSection(lines, guid);
            if (start < 0)
                lines.Items.InsertRange(end, ["\tProjectSection(SolutionItems) = preProject", $"\t\t{path} = {path}", "\tEndProjectSection"]);
            else
                lines.Items.Insert(end, $"\t\t{path} = {path}");
            return lines.ToString();
        }

        public static string RemoveItem(string text, string folder, string file)
        {
            if (FolderGuid(text, folder) is not { } guid) return text;
            var lines = new Lines(text);
            var (start, end) = ItemsSection(lines, guid);
            if (start < 0) return text;
            int item = lines.Items.FindIndex(start + 1, end - start - 1, l => SamePath(l.Split('=')[0].Trim(), file));
            if (item < 0) return text;
            lines.Items.RemoveAt(item);
            if (end - start == 2) lines.Items.RemoveRange(start, 2);
            return lines.ToString();
        }
    }
}

/// <summary>Solution filters (<c>.slnf</c>): a subset of the projects of a <c>.sln</c> / <c>.slnx</c>.</summary>
public static class SolutionFilterFile
{
    public static bool IsFilter(string path) => path.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase);

    /// <summary>The filtered solution and the included project paths relative to it, or null when the file is invalid.</summary>
    public static (string SolutionPath, IReadOnlyList<string> Projects)? Parse(string json, string filterPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (SolutionNodeCompat.Prop(doc.RootElement, "solution") is not { ValueKind: JsonValueKind.Object } solution
                || SolutionNodeCompat.Prop(solution, "path") is not { ValueKind: JsonValueKind.String } path)
                return null;
            string resolved = SolutionNodeCompat.Resolve(SolutionNodeCompat.Dirname(filterPath), SolutionParser.NormalizeRelPath(path.GetString()!));
            return (resolved, CommandJs.StringList(solution, "projects").Select(SolutionParser.NormalizeRelPath).ToList());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Build(string filterPath, string solutionPath, IEnumerable<string> relativeProjects)
    {
        string relative = SolutionNodeCompat.Relative(SolutionNodeCompat.Dirname(filterPath), solutionPath);
        return CommandJs.Stringify(new JsonObject
        {
            ["solution"] = new JsonObject
            {
                // Visual Studio and the SDK write backslashes on every platform.
                ["path"] = relative.Replace('/', '\\'),
                ["projects"] = CommandJs.StringArray(relativeProjects.Select(static p => p.Replace('/', '\\')).Order(StringComparer.OrdinalIgnoreCase)),
            },
        }) + "\n";
    }

    /// <summary>The filter presented as a solution: the base structure without the excluded projects and empty folders.</summary>
    public static ParsedSolution Apply(string filterPath, ParsedSolution solution, IReadOnlyList<string> included)
    {
        var wanted = new HashSet<string>(
            included.Select(p => SolutionNodeCompat.Resolve(SolutionNodeCompat.Dirname(solution.FilePath), p)),
            SolutionNodeCompat.PathComparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var projects = solution.Projects.Where(p => wanted.Contains(p.FullPath)).ToList();
        return solution with
        {
            Format = "slnf",
            FilePath = filterPath,
            Name = SolutionNodeCompat.Basename(filterPath, SolutionNodeCompat.Extname(filterPath)),
            BaseSolutionPath = solution.FilePath,
            Projects = projects,
            Folders = [.. solution.Folders.Where(f => projects.Any(p =>
                SolutionExplorerProvider.NormalizeFolderPath(p.FolderPath).StartsWith(SolutionExplorerProvider.NormalizeFolderPath(f.Path), StringComparison.Ordinal)))],
            Items = [],
        };
    }
}
