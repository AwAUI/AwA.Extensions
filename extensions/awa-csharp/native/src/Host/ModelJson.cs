// Generated from the record declarations in Solution/, Server/, Testing/TrxParser.cs and NuGet/NuGetClient.cs.
// Keys are the camelCase TS property names, so command results match the Node build's JSON exactly.
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaCSharp;

/// <summary>AOT-safe JSON writers for the ported model records (no reflection).</summary>
public static partial class ModelJson
{
    /// <summary>Serializes <paramref name="write"/> output into a <see cref="JsonNode"/> (for command results).</summary>
    public static JsonNode ToNode(Action<Utf8JsonWriter> write)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer)) write(w);
        return JsonNode.Parse(buffer.WrittenSpan)!;
    }

    public static void Write(Utf8JsonWriter w, WorkspaceModelSnapshot value)
    {
        w.WriteStartObject();
        w.WriteStartArray("workspaceRoots"); foreach (var x in value.WorkspaceRoots) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteStartArray("solutions"); foreach (var x in value.Solutions) Write(w, x); w.WriteEndArray();
        w.WritePropertyName("activeSolution"); if (value.ActiveSolution is null) w.WriteNullValue(); else Write(w, value.ActiveSolution);
        w.WriteStartArray("projects"); foreach (var x in value.Projects) Write(w, x); w.WriteEndArray();
        w.WriteStartObject("dependencyGraph"); foreach (var (k, x) in value.DependencyGraph) { w.WritePropertyName(k); { w.WriteStartArray(); foreach (var y in x) w.WriteStringValue(y); w.WriteEndArray(); } } w.WriteEndObject();
        w.WritePropertyName("globalJson"); if (value.GlobalJson is null) w.WriteNullValue(); else Write(w, value.GlobalJson);
        w.WriteStartArray("directoryBuildProps"); foreach (var x in value.DirectoryBuildProps) Write(w, x); w.WriteEndArray();
        w.WriteStartArray("directoryPackagesProps"); foreach (var x in value.DirectoryPackagesProps) Write(w, x); w.WriteEndArray();
        w.WriteString("selectedConfiguration", value.SelectedConfiguration);
        w.WriteString("selectedTargetFramework", value.SelectedTargetFramework);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(WorkspaceModelSnapshot value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, LaunchProfileInfo value)
    {
        w.WriteStartObject();
        w.WriteString("name", value.Name);
        w.WriteString("commandName", value.CommandName);
        if (value.ApplicationUrl is { } v_applicationUrl) w.WriteString("applicationUrl", v_applicationUrl); else w.WriteNull("applicationUrl");
        w.WriteStartArray("applicationUrls"); foreach (var x in value.ApplicationUrls) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteBoolean("launchBrowser", value.LaunchBrowser);
        if (value.LaunchUrl is { } v_launchUrl) w.WriteString("launchUrl", v_launchUrl); else w.WriteNull("launchUrl");
        if (value.CommandLineArgs is { } v_commandLineArgs) w.WriteString("commandLineArgs", v_commandLineArgs); else w.WriteNull("commandLineArgs");
        w.WriteStartObject("environmentVariables"); foreach (var (k, x) in value.EnvironmentVariables) { w.WritePropertyName(k); w.WriteStringValue(x); } w.WriteEndObject();
        w.WriteBoolean("dotnetRunMessages", value.DotnetRunMessages);
        if (value.WorkingDirectory is { } v_workingDirectory) w.WriteString("workingDirectory", v_workingDirectory); else w.WriteNull("workingDirectory");
        if (value.ExecutablePath is { } v_executablePath) w.WriteString("executablePath", v_executablePath); else w.WriteNull("executablePath");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(LaunchProfileInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, ParsedLaunchSettings value)
    {
        w.WriteStartObject();
        w.WriteString("filePath", value.FilePath);
        w.WriteBoolean("exists", value.Exists);
        w.WriteStartArray("profiles"); foreach (var x in value.Profiles) Write(w, x); w.WriteEndArray();
        if (value.DefaultProfileName is { } v_defaultProfileName) w.WriteString("defaultProfileName", v_defaultProfileName); else w.WriteNull("defaultProfileName");
        if (value.Error is { } v_error) w.WriteString("error", v_error); else w.WriteNull("error");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(ParsedLaunchSettings value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, GlobalPackageReferenceInfo value)
    {
        w.WriteStartObject();
        w.WriteString("id", value.Id);
        if (value.Version is { } v_version) w.WriteString("version", v_version); else w.WriteNull("version");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(GlobalPackageReferenceInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, SolutionProjectEntry value)
    {
        w.WriteStartObject();
        w.WriteString("name", value.Name);
        w.WriteString("relativePath", value.RelativePath);
        w.WriteString("fullPath", value.FullPath);
        if (value.FolderPath is { } v_folderPath) w.WriteString("folderPath", v_folderPath); else w.WriteNull("folderPath");
        if (value.Guid is { } v_guid) w.WriteString("guid", v_guid); else w.WriteNull("guid");
        if (value.TypeGuid is { } v_typeGuid) w.WriteString("typeGuid", v_typeGuid); else w.WriteNull("typeGuid");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(SolutionProjectEntry value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, SolutionFolderEntry value)
    {
        w.WriteStartObject();
        w.WriteString("name", value.Name);
        w.WriteString("path", value.Path);
        if (value.Guid is { } v_guid) w.WriteString("guid", v_guid); else w.WriteNull("guid");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(SolutionFolderEntry value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, ParsedSolution value)
    {
        w.WriteStartObject();
        w.WriteString("format", value.Format);
        w.WriteString("filePath", value.FilePath);
        w.WriteString("name", value.Name);
        w.WriteStartArray("folders"); foreach (var x in value.Folders) Write(w, x); w.WriteEndArray();
        w.WriteStartArray("projects"); foreach (var x in value.Projects) Write(w, x); w.WriteEndArray();
        w.WriteStartArray("configurations"); foreach (var x in value.Configurations) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteEndObject();
    }

    public static JsonNode ToJson(ParsedSolution value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, PackageReferenceInfo value)
    {
        w.WriteStartObject();
        w.WriteString("id", value.Id);
        if (value.Version is { } v_version) w.WriteString("version", v_version); else w.WriteNull("version");
        if (value.VersionOverride is { } v_versionOverride) w.WriteString("versionOverride", v_versionOverride); else w.WriteNull("versionOverride");
        if (value.ResolvedVersion is { } v_resolvedVersion) w.WriteString("resolvedVersion", v_resolvedVersion); else w.WriteNull("resolvedVersion");
        w.WriteString("versionSource", value.VersionSource);
        if (value.PrivateAssets is { } v_privateAssets) w.WriteString("privateAssets", v_privateAssets); else w.WriteNull("privateAssets");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(PackageReferenceInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, ProjectReferenceInfo value)
    {
        w.WriteStartObject();
        w.WriteString("relativePath", value.RelativePath);
        w.WriteString("fullPath", value.FullPath);
        w.WriteString("name", value.Name);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(ProjectReferenceInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, ParsedProject value)
    {
        w.WriteStartObject();
        w.WriteString("filePath", value.FilePath);
        w.WriteString("name", value.Name);
        w.WriteString("language", value.Language);
        if (value.Sdk is { } v_sdk) w.WriteString("sdk", v_sdk); else w.WriteNull("sdk");
        w.WriteStartArray("targetFrameworks"); foreach (var x in value.TargetFrameworks) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteString("rootNamespace", value.RootNamespace);
        w.WriteString("assemblyName", value.AssemblyName);
        w.WriteString("outputType", value.OutputType);
        if (value.LangVersion is { } v_langVersion) w.WriteString("langVersion", v_langVersion); else w.WriteNull("langVersion");
        if (value.Nullable is { } v_nullable) w.WriteString("nullable", v_nullable); else w.WriteNull("nullable");
        if (value.ImplicitUsings is { } v_implicitUsings) w.WriteString("implicitUsings", v_implicitUsings); else w.WriteNull("implicitUsings");
        w.WriteBoolean("isTestProject", value.IsTestProject);
        w.WriteBoolean("isExecutable", value.IsExecutable);
        w.WriteStartArray("packageReferences"); foreach (var x in value.PackageReferences) Write(w, x); w.WriteEndArray();
        w.WriteStartArray("projectReferences"); foreach (var x in value.ProjectReferences) Write(w, x); w.WriteEndArray();
        if (value.DirectoryBuildPropsPath is { } v_directoryBuildPropsPath) w.WriteString("directoryBuildPropsPath", v_directoryBuildPropsPath); else w.WriteNull("directoryBuildPropsPath");
        if (value.DirectoryPackagesPropsPath is { } v_directoryPackagesPropsPath) w.WriteString("directoryPackagesPropsPath", v_directoryPackagesPropsPath); else w.WriteNull("directoryPackagesPropsPath");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(ParsedProject value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, DirectoryBuildPropsInfo value)
    {
        w.WriteStartObject();
        w.WriteString("filePath", value.FilePath);
        w.WriteStartObject("properties"); foreach (var (k, x) in value.Properties) { w.WritePropertyName(k); w.WriteStringValue(x); } w.WriteEndObject();
        w.WriteEndObject();
    }

    public static JsonNode ToJson(DirectoryBuildPropsInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, DirectoryPackagesPropsInfo value)
    {
        w.WriteStartObject();
        w.WriteString("filePath", value.FilePath);
        w.WriteBoolean("managePackageVersionsCentrally", value.ManagePackageVersionsCentrally);
        w.WriteStartObject("packageVersions"); foreach (var (k, x) in value.PackageVersions) { w.WritePropertyName(k); w.WriteStringValue(x); } w.WriteEndObject();
        w.WriteStartArray("globalPackageReferences"); foreach (var x in value.GlobalPackageReferences) Write(w, x); w.WriteEndArray();
        w.WriteEndObject();
    }

    public static JsonNode ToJson(DirectoryPackagesPropsInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, GlobalJsonInfo value)
    {
        w.WriteStartObject();
        w.WriteString("filePath", value.FilePath);
        if (value.SdkVersion is { } v_sdkVersion) w.WriteString("sdkVersion", v_sdkVersion); else w.WriteNull("sdkVersion");
        if (value.RollForward is { } v_rollForward) w.WriteString("rollForward", v_rollForward); else w.WriteNull("rollForward");
        if (value.AllowPrerelease is { } v_allowPrerelease) w.WriteBoolean("allowPrerelease", v_allowPrerelease); else w.WriteNull("allowPrerelease");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(GlobalJsonInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, FrameworkDependencyInfo value)
    {
        w.WriteStartObject();
        w.WriteString("name", value.Name);
        if (value.PrivateAssets is { } v_privateAssets) w.WriteString("privateAssets", v_privateAssets); else w.WriteNull("privateAssets");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(FrameworkDependencyInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, PackageDependencyNode value)
    {
        w.WriteStartObject();
        w.WriteString("id", value.Id);
        w.WriteString("version", value.Version);
        w.WriteBoolean("isDirect", value.IsDirect);
        if (value.RequestedRange is { } v_requestedRange) w.WriteString("requestedRange", v_requestedRange); else w.WriteNull("requestedRange");
        w.WriteStartArray("dependencies"); foreach (var x in value.Dependencies) Write(w, x); w.WriteEndArray();
        w.WriteNumber("analyzerCount", value.AnalyzerCount);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(PackageDependencyNode value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, ProjectGraphReference value)
    {
        w.WriteStartObject();
        w.WriteString("name", value.Name);
        w.WriteString("version", value.Version);
        w.WriteBoolean("isDirect", value.IsDirect);
        if (value.MsbuildProject is { } v_msbuildProject) w.WriteString("msbuildProject", v_msbuildProject); else w.WriteNull("msbuildProject");
        if (value.FullPath is { } v_fullPath) w.WriteString("fullPath", v_fullPath); else w.WriteNull("fullPath");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(ProjectGraphReference value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, AnalyzerReferenceInfo value)
    {
        w.WriteStartObject();
        w.WriteString("packageId", value.PackageId);
        w.WriteString("packageVersion", value.PackageVersion);
        w.WriteString("assemblyName", value.AssemblyName);
        w.WriteString("relativePath", value.RelativePath);
        if (value.FullPath is { } v_fullPath) w.WriteString("fullPath", v_fullPath); else w.WriteNull("fullPath");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(AnalyzerReferenceInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, AssetsPackageEntry value)
    {
        w.WriteStartObject();
        w.WriteString("id", value.Id);
        w.WriteString("version", value.Version);
        w.WriteBoolean("isDirect", value.IsDirect);
        w.WriteStartArray("dependencyIds"); foreach (var x in value.DependencyIds) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteEndObject();
    }

    public static JsonNode ToJson(AssetsPackageEntry value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, TargetFrameworkAssetsGraph value)
    {
        w.WriteStartObject();
        w.WriteString("targetFramework", value.TargetFramework);
        w.WriteStartArray("frameworks"); foreach (var x in value.Frameworks) Write(w, x); w.WriteEndArray();
        w.WriteStartArray("directPackages"); foreach (var x in value.DirectPackages) Write(w, x); w.WriteEndArray();
        w.WriteStartArray("allPackages"); foreach (var x in value.AllPackages) Write(w, x); w.WriteEndArray();
        w.WriteStartArray("projectReferences"); foreach (var x in value.ProjectReferences) Write(w, x); w.WriteEndArray();
        w.WriteStartArray("analyzers"); foreach (var x in value.Analyzers) Write(w, x); w.WriteEndArray();
        w.WriteEndObject();
    }

    public static JsonNode ToJson(TargetFrameworkAssetsGraph value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, ProjectAssetsGraph value)
    {
        w.WriteStartObject();
        w.WriteString("projectFilePath", value.ProjectFilePath);
        w.WriteString("assetsFilePath", value.AssetsFilePath);
        w.WriteString("restoreStatus", value.RestoreStatus);
        w.WriteString("restoreMessage", value.RestoreMessage);
        if (value.FormatVersion is { } v_formatVersion) w.WriteNumber("formatVersion", v_formatVersion); else w.WriteNull("formatVersion");
        if (value.SdkAnalysisLevel is { } v_sdkAnalysisLevel) w.WriteString("sdkAnalysisLevel", v_sdkAnalysisLevel); else w.WriteNull("sdkAnalysisLevel");
        w.WriteStartArray("packageFolders"); foreach (var x in value.PackageFolders) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteStartArray("sources"); foreach (var x in value.Sources) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteStartObject("targets"); foreach (var (k, x) in value.Targets) { w.WritePropertyName(k); Write(w, x); } w.WriteEndObject();
        w.WriteStartArray("targetFrameworks"); foreach (var x in value.TargetFrameworks) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteEndObject();
    }

    public static JsonNode ToJson(ProjectAssetsGraph value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, DotnetSdkInfo value)
    {
        w.WriteStartObject();
        w.WriteString("version", value.Version);
        w.WriteString("path", value.Path);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(DotnetSdkInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, DotnetRuntimeInfo value)
    {
        w.WriteStartObject();
        w.WriteString("name", value.Name);
        w.WriteString("version", value.Version);
        w.WriteString("path", value.Path);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(DotnetRuntimeInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, DetectedToolInfo value)
    {
        w.WriteStartObject();
        w.WriteBoolean("available", value.Available);
        if (value.Path is { } v_path) w.WriteString("path", v_path); else w.WriteNull("path");
        w.WriteString("source", value.Source);
        if (value.Version is { } v_version) w.WriteString("version", v_version); else w.WriteNull("version");
        if (value.Args is null) w.WriteNull("args"); else { w.WriteStartArray("args"); foreach (var x in value.Args!) w.WriteStringValue(x); w.WriteEndArray(); }
        w.WriteEndObject();
    }

    public static JsonNode ToJson(DetectedToolInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, DotnetToolInfo value)
    {
        w.WriteStartObject();
        w.WriteBoolean("available", value.Available);
        if (value.Path is { } v_path) w.WriteString("path", v_path); else w.WriteNull("path");
        w.WriteString("source", value.Source);
        if (value.Version is { } v_version) w.WriteString("version", v_version); else w.WriteNull("version");
        if (value.Args is null) w.WriteNull("args"); else { w.WriteStartArray("args"); foreach (var x in value.Args!) w.WriteStringValue(x); w.WriteEndArray(); }
        w.WriteStartArray("sdks"); foreach (var x in value.Sdks) Write(w, x); w.WriteEndArray();
        w.WriteStartArray("runtimes"); foreach (var x in value.Runtimes) Write(w, x); w.WriteEndArray();
        if (value.LatestSdk is { } v_latestSdk) w.WriteString("latestSdk", v_latestSdk); else w.WriteNull("latestSdk");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(DotnetToolInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, CSharpToolingStatus value)
    {
        w.WriteStartObject();
        w.WriteString("platform", value.Platform);
        w.WriteString("arch", value.Arch);
        w.WritePropertyName("dotnet"); Write(w, value.Dotnet);
        w.WritePropertyName("roslyn"); Write(w, value.Roslyn);
        w.WritePropertyName("csharpLs"); Write(w, value.CsharpLs);
        w.WritePropertyName("netcoredbg"); Write(w, value.Netcoredbg);
        w.WriteString("selectedBackend", value.SelectedBackend);
        w.WriteString("configuredBackend", value.ConfiguredBackend);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(CSharpToolingStatus value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, CSharpDoctorWorkspaceInfo value)
    {
        w.WriteStartObject();
        w.WriteStartArray("roots"); foreach (var x in value.Roots) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteNumber("solutionCount", value.SolutionCount);
        if (value.ActiveSolution is { } v_activeSolution) w.WriteString("activeSolution", v_activeSolution); else w.WriteNull("activeSolution");
        w.WriteNumber("projectCount", value.ProjectCount);
        w.WriteNumber("testProjectCount", value.TestProjectCount);
        if (value.GlobalJsonSdk is { } v_globalJsonSdk) w.WriteString("globalJsonSdk", v_globalJsonSdk); else w.WriteNull("globalJsonSdk");
        w.WriteBoolean("cpmEnabled", value.CpmEnabled);
        w.WriteString("configuration", value.Configuration);
        w.WriteString("targetFramework", value.TargetFramework);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(CSharpDoctorWorkspaceInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, CSharpDoctorReport value)
    {
        w.WriteStartObject();
        w.WriteString("health", value.Health);
        w.WritePropertyName("tooling"); Write(w, value.Tooling);
        w.WritePropertyName("workspace"); Write(w, value.Workspace);
        w.WriteStartArray("recommendations"); foreach (var x in value.Recommendations) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteStartArray("summaryLines"); foreach (var x in value.SummaryLines) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteEndObject();
    }

    public static JsonNode ToJson(CSharpDoctorReport value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, ParsedStackFrame value)
    {
        w.WriteStartObject();
        w.WriteString("method", value.Method);
        w.WriteString("filePath", value.FilePath);
        w.WriteNumber("line", value.Line);
        w.WriteString("raw", value.Raw);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(ParsedStackFrame value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, TrxTestCaseResult value)
    {
        w.WriteStartObject();
        w.WriteString("testId", value.TestId);
        w.WriteString("testName", value.TestName);
        w.WriteString("fqn", value.Fqn);
        w.WriteString("outcome", value.Outcome);
        w.WriteNumber("durationMs", value.DurationMs);
        if (value.ErrorMessage is { } v_errorMessage) w.WriteString("errorMessage", v_errorMessage); else w.WriteNull("errorMessage");
        if (value.StackTrace is { } v_stackTrace) w.WriteString("stackTrace", v_stackTrace); else w.WriteNull("stackTrace");
        w.WriteStartArray("stackFrames"); foreach (var x in value.StackFrames) Write(w, x); w.WriteEndArray();
        if (value.Stdout is { } v_stdout) w.WriteString("stdout", v_stdout); else w.WriteNull("stdout");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(TrxTestCaseResult value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, ParsedTrxReport value)
    {
        w.WriteStartObject();
        w.WriteString("outcome", value.Outcome);
        w.WriteNumber("total", value.Total);
        w.WriteNumber("executed", value.Executed);
        w.WriteNumber("passed", value.Passed);
        w.WriteNumber("failed", value.Failed);
        w.WriteNumber("skipped", value.Skipped);
        w.WriteStartArray("results"); foreach (var x in value.Results) Write(w, x); w.WriteEndArray();
        w.WriteEndObject();
    }

    public static JsonNode ToJson(ParsedTrxReport value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, NuGetSourceEntry value)
    {
        w.WriteStartObject();
        w.WriteString("name", value.Name);
        w.WriteString("url", value.Url);
        w.WriteBoolean("enabled", value.Enabled);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(NuGetSourceEntry value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, NuGetSearchResultItem value)
    {
        w.WriteStartObject();
        w.WriteString("id", value.Id);
        w.WriteString("version", value.Version);
        w.WriteString("description", value.Description);
        w.WriteStartArray("authors"); foreach (var x in value.Authors) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteNumber("totalDownloads", value.TotalDownloads);
        w.WriteBoolean("verified", value.Verified);
        w.WriteStartArray("versions"); foreach (var x in value.Versions) w.WriteStringValue(x); w.WriteEndArray();
        w.WriteEndObject();
    }

    public static JsonNode ToJson(NuGetSearchResultItem value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, NuGetPackageVersionsInfo value)
    {
        w.WriteStartObject();
        w.WriteString("id", value.Id);
        w.WriteStartArray("versions"); foreach (var x in value.Versions) w.WriteStringValue(x); w.WriteEndArray();
        if (value.LatestStable is { } v_latestStable) w.WriteString("latestStable", v_latestStable); else w.WriteNull("latestStable");
        if (value.LatestPrerelease is { } v_latestPrerelease) w.WriteString("latestPrerelease", v_latestPrerelease); else w.WriteNull("latestPrerelease");
        w.WriteEndObject();
    }

    public static JsonNode ToJson(NuGetPackageVersionsInfo value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, NuGetConfigSourcesResult value)
    {
        w.WriteStartObject();
        if (value.ConfigPath is { } v_configPath) w.WriteString("configPath", v_configPath); else w.WriteNull("configPath");
        w.WriteStartArray("sources"); foreach (var x in value.Sources) Write(w, x); w.WriteEndArray();
        w.WriteEndObject();
    }

    public static JsonNode ToJson(NuGetConfigSourcesResult value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, NuGetXmlEditResult value)
    {
        w.WriteStartObject();
        w.WriteBoolean("changed", value.Changed);
        w.WriteString("xml", value.Xml);
        w.WriteString("action", value.Action);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(NuGetXmlEditResult value) => ToNode(w => Write(w, value));

    public static void Write(Utf8JsonWriter w, NuGetXmlRemoveResult value)
    {
        w.WriteStartObject();
        w.WriteBoolean("changed", value.Changed);
        w.WriteString("xml", value.Xml);
        w.WriteEndObject();
    }

    public static JsonNode ToJson(NuGetXmlRemoveResult value) => ToNode(w => Write(w, value));

}
