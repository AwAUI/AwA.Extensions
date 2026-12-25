namespace AwaCSharp;

/// <summary>Resolved <c>awacode.csharp.*</c> settings (port of <c>ExtensionSettings</c> in host/vscodeSafe.ts).</summary>
public sealed record ExtensionSettings
{
    /// <summary><c>auto</c> | <c>roslyn</c> | <c>csharp-ls</c> | <c>custom</c>.</summary>
    public string ServerBackend { get; init; } = "auto";
    public string ServerPath { get; init; } = "";
    /// <summary><c>off</c> | <c>messages</c> | <c>verbose</c>.</summary>
    public string ServerTrace { get; init; } = "off";
    public string DefaultSolution { get; init; } = "";
    public string StartupProject { get; init; } = "";
    /// <summary><c>Debug</c> | <c>Release</c>.</summary>
    public string BuildConfiguration { get; init; } = "Debug";
    public string TargetFramework { get; init; } = "";
    public bool UseFileScopedNamespaces { get; init; } = true;
    public bool SortSystemUsingsFirst { get; init; } = true;
    public bool RemoveUnusedUsingsOnOrganize { get; init; } = true;
    public bool InsertXmlDocHeaders { get; init; } = true;
    public bool GenerateNullChecksInConstructors { get; init; } = true;
    public bool EnableCodeLensReferences { get; init; } = true;
    public bool EnableTestCodeLens { get; init; } = true;
    public InlayHintSettings InlayHints { get; init; } = new();
    public bool EnableInlayHintsForParameters => InlayHints.EnableInlayHintsForParameters;
    public bool EnableInlayHintsForTypes => InlayHints.EnableInlayHintsForTypes;
    public bool EnableRoslynAnalyzers { get; init; } = true;
    public bool FormatOnSave { get; init; }
    public string DotnetPath { get; init; } = "";
    public string NetcoredbgPath { get; init; } = "";
    public string NugetSearchUrl { get; init; } = "";
    public string NugetFlatContainerUrl { get; init; } = "";
    /// <summary>Update and vulnerability hints above package versions in project files.</summary>
    public bool EnableNugetCodeLens { get; init; } = true;
}

public sealed record InlayHintSettings
{
    public bool EnableInlayHintsForParameters { get; init; } = true;
    public bool EnableInlayHintsForLiteralParameters { get; init; } = true;
    public bool EnableInlayHintsForObjectCreationParameters { get; init; } = true;
    public bool EnableInlayHintsForTypes { get; init; } = true;
    public bool EnableInlayHintsForImplicitVariableTypes { get; init; } = true;
    public bool EnableInlayHintsForLambdaParameterTypes { get; init; } = true;
}

public enum NotifyLevel
{
    Info,
    Warning,
    Error,
}

public enum SettingScope
{
    Workspace,
    Global,
}

/// <summary>Which optional host features registered successfully (mirrors <c>HostCapabilities</c>).</summary>
public sealed class HostCapabilities
{
    public bool OutputChannel { get; set; }
    public bool StatusBar { get; set; }
    public bool TreeViews { get; set; }
    public bool CodeLens { get; set; }
    public bool DebugProvider { get; set; }
    public bool LanguageServer { get; set; }
}
