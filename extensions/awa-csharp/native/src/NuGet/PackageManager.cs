using System.Text.Json;

namespace AwaCSharp;

/// <summary>One project's reference to a package.</summary>
public sealed record InstalledReference(ParsedProject Project, string? Version, string Source, string? CentralFile)
{
    /// <summary>False for ranges, wildcards and MSBuild expressions: rewriting them would lose the author's intent.</summary>
    public bool Editable => Source != "global" && ProjectFileEditor.IsPlainVersion(Version);
}

public sealed record InstalledPackage(string Id, IReadOnlyList<InstalledReference> References)
{
    public IReadOnlyList<string> Versions { get; } =
        [.. References.Select(static r => r.Version ?? "").Where(static v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(Comparer<string>.Create(NuGetClient.CompareNuGetVersions))];
}

public sealed record PackageStatus(InstalledPackage Package, string? LatestVersion, NuGetPackageMetadata? Metadata, string? Error)
{
    /// <summary>Editable references older than <see cref="LatestVersion"/>.</summary>
    public IReadOnlyList<InstalledReference> Outdated { get; } = LatestVersion is null ? [] :
        [.. Package.References.Where(r => r.Editable && NuGetClient.CompareNuGetVersions(r.Version!, LatestVersion) < 0)];
}

public sealed record PackageChange(string Id, string? FromVersion, string? ToVersion, string File);

public sealed record AuditFinding(string Id, string Version, string ProjectPath, string Framework, bool Transitive, string Kind, string Severity, string Detail);

/// <summary>Package operations over a workspace snapshot, aware of central package management and version overrides.</summary>
internal sealed class PackageManager(NuGetFeedClient client)
{
    private const int Concurrency = 8;

    public static string? CentralFile(ParsedProject project, WorkspaceModelSnapshot snapshot) => NuGetCommands.IsCpmEnabledForProject(project, snapshot);

    public static IReadOnlyList<InstalledPackage> Installed(WorkspaceModelSnapshot snapshot) =>
    [
        .. snapshot.Projects
            .SelectMany(p => p.PackageReferences.Select(r => (r.Id, Reference: new InstalledReference(p, r.ResolvedVersion, r.VersionSource, CentralFile(p, snapshot)))))
            .GroupBy(static x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Select(static g => new InstalledPackage(g.Key, [.. g.Select(static x => x.Reference)]))
            .OrderBy(static p => p.Id, SolutionNodeCompat.LocaleComparer),
    ];

    /// <summary>Looks up the newest version of every installed package.</summary>
    public async Task<IReadOnlyList<PackageStatus>> CheckAsync(
        IReadOnlyList<InstalledPackage> packages, NuGetFeedConfiguration feeds, bool prerelease, Action<int>? progress, CancellationToken cancellation)
    {
        var results = new PackageStatus[packages.Count];
        int done = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, packages.Count), new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = cancellation }, async (i, ct) =>
        {
            var package = packages[i];
            try
            {
                var metadata = await client.GetMetadataAsync(feeds.FeedsFor(package.Id), package.Id, ct).ConfigureAwait(false);
                // Someone already on a prerelease wants to hear about newer prereleases, too.
                bool includePrerelease = prerelease || package.Versions.Any(NuGetClient.IsPrereleaseVersion);
                results[i] = new PackageStatus(package, metadata?.Latest(includePrerelease), metadata, metadata is null ? "未在已启用的源中找到" : null);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or JsonException or IOException or TimeoutException)
            {
                results[i] = new PackageStatus(package, null, null, ex.Message);
            }
            progress?.Invoke(Interlocked.Increment(ref done));
        }).ConfigureAwait(false);
        return results;
    }

    // ------------------------------------------------------------------ edits

    /// <summary>
    /// Sets <paramref name="id"/> to <paramref name="version"/> in every project. Centrally managed projects get a
    /// versionless reference and one <c>PackageVersion</c>; a project's <c>VersionOverride</c> is updated in place.
    /// All new texts are computed before the first write, so a rejected edit leaves every file untouched.
    /// </summary>
    public static IReadOnlyList<PackageChange> Install(WorkspaceModelSnapshot snapshot, IReadOnlyList<ParsedProject> projects, string id, string version)
    {
        if (DotnetCliCommands.ValidateNuGetPackageId(id) is { } invalid) throw new SolutionEditException(invalid);
        if (!ProjectFileEditor.IsPlainVersion(version)) throw new SolutionEditException($"无效的版本号：{version}");
        var batch = new FileBatch();
        var changes = new List<PackageChange>();
        foreach (var project in projects)
        {
            string? from = project.PackageReferences.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.ResolvedVersion;
            string? central = CentralFile(project, snapshot);
            if (central is null)
            {
                batch.Edit(project.FilePath, xml => ProjectFileEditor.SetPackageReference(xml, id, version));
            }
            else if (ProjectFileEditor.HasVersionOverride(batch.Read(project.FilePath), id))
            {
                batch.Edit(project.FilePath, xml => ProjectFileEditor.SetPackageReference(xml, id, version, "VersionOverride"));
            }
            else
            {
                batch.Edit(project.FilePath, xml => ProjectFileEditor.SetPackageReference(xml, id, null));
                batch.Edit(central, xml => ProjectFileEditor.SetCentralVersion(xml, id, version));
            }
            changes.Add(new PackageChange(id, from, version, project.FilePath));
        }
        batch.Commit();
        return changes;
    }

    /// <summary>Removes the package; a central version nobody references any more goes with it.</summary>
    public static IReadOnlyList<PackageChange> Uninstall(WorkspaceModelSnapshot snapshot, IReadOnlyList<ParsedProject> projects, string id)
    {
        var batch = new FileBatch();
        var changes = new List<PackageChange>();
        foreach (var project in projects)
        {
            var reference = project.PackageReferences.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && r.VersionSource != "global");
            if (reference is null) continue;
            if (!ProjectFileEditor.HasPackage(batch.Read(project.FilePath), id))
                throw new SolutionEditException($"{project.Name} 中的 {id} 来自导入的文件，请在该文件中移除。");
            batch.Edit(project.FilePath, xml => ProjectFileEditor.RemovePackage(xml, id));
            changes.Add(new PackageChange(id, reference.ResolvedVersion, null, project.FilePath));
        }

        var removed = changes.Select(static c => c.File).ToHashSet(StringComparer.Ordinal);
        foreach (string central in projects.Select(p => CentralFile(p, snapshot)).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            bool stillUsed = snapshot.Projects.Any(p => !removed.Contains(p.FilePath) && CentralFile(p, snapshot) == central
                && p.PackageReferences.Any(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
            if (!stillUsed) batch.Edit(central, xml => ProjectFileEditor.RemovePackage(xml, id, "PackageVersion"));
        }
        batch.Commit();
        return changes;
    }

    /// <summary>Pending file texts, written together.</summary>
    private sealed class FileBatch
    {
        private readonly Dictionary<string, (string Original, string Text, bool Bom)> files = new(StringComparer.Ordinal);

        public string Read(string path)
        {
            if (!files.TryGetValue(path, out var file))
            {
                var (text, bom) = TextFile.Read(path);
                files[path] = file = (text, text, bom);
            }
            return file.Text;
        }

        public void Edit(string path, Func<string, string> edit)
        {
            string next = edit(Read(path));
            files[path] = files[path] with { Text = next };
        }

        public void Commit()
        {
            foreach (var (path, file) in files)
            {
                if (file.Text != file.Original) TextFile.Write(path, file.Text, file.Bom);
            }
        }
    }

    // ------------------------------------------------------------------ audit

    /// <summary>Parses <c>dotnet list package --vulnerable|--deprecated --include-transitive --format json</c>.</summary>
    public static IReadOnlyList<AuditFinding> ParseAudit(string json)
    {
        int start = json.IndexOf('{');
        if (start < 0) throw new SolutionEditException("审计没有返回结果。");
        using var doc = JsonDocument.Parse(json.AsMemory(start));
        var problems = Items(doc.RootElement, "problems").Where(static p => CommandJs.Str(p, "level") == "error").Select(static p => CommandJs.Str(p, "text")).ToList();
        if (problems.Count > 0) throw new SolutionEditException($"审计失败：\n{string.Join('\n', problems.Take(5))}");
        var findings = new List<AuditFinding>();
        foreach (var project in Items(doc.RootElement, "projects"))
        {
            string path = CommandJs.Str(project, "path") ?? "";
            foreach (var framework in Items(project, "frameworks"))
            {
                string tfm = CommandJs.Str(framework, "framework") ?? "";
                foreach (bool transitive in (ReadOnlySpan<bool>)[false, true])
                {
                    foreach (var package in Items(framework, transitive ? "transitivePackages" : "topLevelPackages"))
                    {
                        string id = CommandJs.Str(package, "id") ?? "";
                        string version = CommandJs.Str(package, "resolvedVersion") ?? "";
                        foreach (var v in Items(package, "vulnerabilities"))
                        {
                            findings.Add(new AuditFinding(id, version, path, tfm, transitive, "vulnerable",
                                CommandJs.Str(v, "severity") ?? "Unknown", CommandJs.Str(v, "advisoryurl") ?? ""));
                        }
                        var reasons = CommandJs.StringList(package, "deprecationReasons");
                        if (reasons.Count > 0)
                        {
                            string? alternative = CommandJs.Prop(package, "alternativePackage") is { ValueKind: JsonValueKind.Object } alt ? CommandJs.Str(alt, "id") : null;
                            findings.Add(new AuditFinding(id, version, path, tfm, transitive, "deprecated", string.Join(", ", reasons), alternative ?? ""));
                        }
                    }
                }
            }
        }
        return findings;
    }

    private static IEnumerable<JsonElement> Items(JsonElement? e, string name) =>
        CommandJs.Prop(e, name) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];
}
