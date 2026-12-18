namespace AwaPython;

/// <summary>Resolved <c>awacode.python.*</c> settings (port of <c>PythonExtensionSettings</c> in host/vscodeSafe.ts).</summary>
public sealed record PythonExtensionSettings
{
    public string DefaultInterpreterPath { get; init; } = "python3";
    /// <summary><c>off</c> | <c>basic</c> | <c>standard</c> | <c>strict</c>.</summary>
    public string TypeCheckingMode { get; init; } = "basic";
    public bool AutoImportCompletions { get; init; } = true;
    /// <summary><c>openFilesOnly</c> | <c>workspace</c>.</summary>
    public string DiagnosticMode { get; init; } = "openFilesOnly";
    public bool PytestEnabled { get; init; } = true;
    public bool UnittestEnabled { get; init; }
    public IReadOnlyList<string> PytestArgs { get; init; } = [];
    public string TestingCwd { get; init; } = "";
    /// <summary><c>ruff</c> | <c>black</c> | <c>autopep8</c> | <c>none</c>.</summary>
    public string FormattingProvider { get; init; } = "ruff";
    public PythonInlayHintSettings InlayHints { get; init; } = new();
    public string ServerPath { get; init; } = "";
}

public sealed record PythonInlayHintSettings
{
    public bool VariableTypes { get; init; } = true;
    public bool FunctionReturnTypes { get; init; } = true;
    /// <summary><c>off</c> | <c>partial</c> | <c>all</c>.</summary>
    public string CallArgumentNames { get; init; } = "partial";
    public bool PytestParameters { get; init; } = true;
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
    public bool DebugProvider { get; set; }
    public bool CodeLens { get; set; }
    public bool LanguageServer { get; set; }

    public string ToJsonText() =>
        $"{{\"outputChannel\":{Js(OutputChannel)},\"statusBar\":{Js(StatusBar)},\"treeViews\":{Js(TreeViews)},\"debugProvider\":{Js(DebugProvider)},\"codeLens\":{Js(CodeLens)},\"languageServer\":{Js(LanguageServer)}}}";

    private static string Js(bool value) => value ? "true" : "false";
}

/// <summary>
/// The host services the models, providers and the debug manager need (settings, workspace roots, workspace state,
/// the active editor and logging). <see cref="PythonHost"/> implements it on top of AwA.Code; tests use a fake.
/// </summary>
public interface IPythonRuntime
{
    PythonExtensionSettings GetSettings();

    IReadOnlyList<string> GetWorkspaceRoots();

    /// <summary><c>context.workspaceState</c>.</summary>
    IStateStore WorkspaceStore { get; }

    /// <summary><c>window.activeTextEditor?.document.fileName</c>.</summary>
    string? ActiveEditorFileName { get; }

    void Log(string message);
}
