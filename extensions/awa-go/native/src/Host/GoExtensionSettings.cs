namespace AwaGo;

/// <summary>Resolved <c>awacode.go.*</c> settings (port of <c>GoExtensionSettings</c> in host/vscodeSafe.ts).</summary>
public sealed record GoExtensionSettings
{
    public string GoPath { get; init; } = "";
    public string Goroot { get; init; } = "";
    public string Gopath { get; init; } = "";
    public string GoplsPath { get; init; } = "";
    public bool GoplsStaticcheck { get; init; } = true;
    public bool GoplsUsePlaceholders { get; init; } = true;
    public GoInlayHintSettings InlayHints { get; init; } = new();
    public IReadOnlyList<string> TestFlags { get; init; } = ["-v"];
    public bool TestRace { get; init; }
    public string TestTimeout { get; init; } = "30s";
    /// <summary><c>go-vet</c> | <c>staticcheck</c> | <c>golangci-lint</c>.</summary>
    public string LintTool { get; init; } = "go-vet";
    /// <summary><c>gofmt</c> | <c>goimports</c>.</summary>
    public string FormatTool { get; init; } = "gofmt";
    /// <summary><c>snake_case</c> | <c>camelCase</c> | <c>pascalCase</c> | <c>kebab-case</c>.</summary>
    public string StructTagsDefaultStyle { get; init; } = "snake_case";
}

public sealed record GoInlayHintSettings
{
    public bool ParameterNames { get; init; } = true;
    public bool AssignVariableTypes { get; init; } = true;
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
    public bool DebugProvider { get; set; }

    public string ToJsonString() =>
        $"{{\"outputChannel\":{Js.Bool(OutputChannel)},\"statusBar\":{Js.Bool(StatusBar)},\"debugProvider\":{Js.Bool(DebugProvider)}}}";
}
