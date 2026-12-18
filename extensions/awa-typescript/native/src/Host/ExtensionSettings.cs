using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaTypeScript;

/// <summary>Resolved <c>awacode.typescript.*</c> settings (port of <c>TypeScriptExtensionSettings</c> in host/vscodeSafe.ts).</summary>
public sealed record TypeScriptExtensionSettings
{
    public const string ConfigSection = "awacode.typescript";

    public string Tsdk { get; init; } = "";
    /// <summary><c>auto</c> | <c>npm</c> | <c>pnpm</c> | <c>yarn</c> | <c>bun</c>.</summary>
    public string PackageManager { get; init; } = "auto";
    public string ServerPath { get; init; } = "";
    /// <summary><c>off</c> | <c>messages</c> | <c>verbose</c>.</summary>
    public string ServerTrace { get; init; } = "off";
    public InlayHintSettings InlayHints { get; init; } = new();
    /// <summary><c>ignore</c> | <c>insert</c> | <c>remove</c>.</summary>
    public string FormatSemicolons { get; init; } = "insert";
    public bool FormatSingleQuote { get; init; } = true;
    /// <summary><c>shortest</c> | <c>relative</c> | <c>non-relative</c> | <c>project-relative</c>.</summary>
    public string ImportModuleSpecifier { get; init; } = "shortest";
    /// <summary><c>auto</c> | <c>vitest</c> | <c>jest</c> | <c>node</c>.</summary>
    public string TestRunner { get; init; } = "auto";
    public bool OrganizeImportsOnSave { get; init; }

    /// <summary>
    /// <c>getSettings()</c>: <paramref name="read"/> returns the raw value of <c>awacode.typescript.&lt;key&gt;</c> (state
    /// override first, then configuration) or null when unset; unknown enum values fall back to the defaults.
    /// </summary>
    public static TypeScriptExtensionSettings Resolve(Func<string, SettingScope, JsonElement?> read)
    {
        string Str(string key, string fallback, SettingScope scope = SettingScope.Workspace) =>
            read(key, scope) is { ValueKind: JsonValueKind.String } e ? e.GetString() ?? fallback : fallback;
        bool Bool(string key, bool fallback) => read(key, SettingScope.Workspace) is { } e ? JsJson.Truthy(e) : fallback;

        string rawPm = Str("packageManager", "auto");
        string rawTrace = Str("server.trace", "off");
        string rawParamNames = Str("inlayHints.parameterNames.enabled", "literals");
        string rawSemicolons = Str("format.semicolons", "insert");
        string rawImportSpec = Str("preferences.importModuleSpecifier", "shortest");
        string rawRunner = Str("testRunner", "auto");

        return new TypeScriptExtensionSettings
        {
            Tsdk = Str("tsdk", ""),
            PackageManager = rawPm is "npm" or "pnpm" or "yarn" or "bun" ? rawPm : "auto",
            ServerPath = Str("server.path", "", SettingScope.Global),
            ServerTrace = rawTrace is "messages" or "verbose" ? rawTrace : "off",
            InlayHints = new InlayHintSettings
            {
                ParameterNames = rawParamNames is "none" or "all" ? rawParamNames : "literals",
                ParameterTypes = Bool("inlayHints.parameterTypes.enabled", true),
                VariableTypes = Bool("inlayHints.variableTypes.enabled", true),
                FunctionLikeReturnTypes = Bool("inlayHints.functionLikeReturnTypes.enabled", true),
                PropertyDeclarationTypes = Bool("inlayHints.propertyDeclarationTypes.enabled", false),
            },
            FormatSemicolons = rawSemicolons is "ignore" or "remove" ? rawSemicolons : "insert",
            FormatSingleQuote = Bool("format.singleQuote", true),
            ImportModuleSpecifier = rawImportSpec is "relative" or "non-relative" or "project-relative" ? rawImportSpec : "shortest",
            TestRunner = rawRunner is "vitest" or "jest" or "node" ? rawRunner : "auto",
            OrganizeImportsOnSave = Bool("organizeImportsOnSave", false),
        };
    }

    public JsonObject ToJson() => new()
    {
        ["tsdk"] = Tsdk,
        ["packageManager"] = PackageManager,
        ["serverPath"] = ServerPath,
        ["serverTrace"] = ServerTrace,
        ["inlayHints"] = new JsonObject
        {
            ["parameterNames"] = InlayHints.ParameterNames,
            ["parameterTypes"] = InlayHints.ParameterTypes,
            ["variableTypes"] = InlayHints.VariableTypes,
            ["functionLikeReturnTypes"] = InlayHints.FunctionLikeReturnTypes,
            ["propertyDeclarationTypes"] = InlayHints.PropertyDeclarationTypes,
        },
        ["formatSemicolons"] = FormatSemicolons,
        ["formatSingleQuote"] = FormatSingleQuote,
        ["importModuleSpecifier"] = ImportModuleSpecifier,
        ["testRunner"] = TestRunner,
        ["organizeImportsOnSave"] = OrganizeImportsOnSave,
    };
}

public sealed record InlayHintSettings
{
    /// <summary><c>none</c> | <c>literals</c> | <c>all</c>.</summary>
    public string ParameterNames { get; init; } = "literals";
    public bool ParameterTypes { get; init; } = true;
    public bool VariableTypes { get; init; } = true;
    public bool FunctionLikeReturnTypes { get; init; } = true;
    public bool PropertyDeclarationTypes { get; init; }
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

    public JsonObject ToJson() => new()
    {
        ["outputChannel"] = OutputChannel,
        ["statusBar"] = StatusBar,
        ["treeViews"] = TreeViews,
        ["debugProvider"] = DebugProvider,
        ["codeLens"] = CodeLens,
        ["languageServer"] = LanguageServer,
    };
}

/// <summary>Result of <c>updateSetting</c>.</summary>
public sealed record SettingUpdateResult(bool PersistedViaConfig, bool PersistedViaState)
{
    public JsonObject ToJson() => new()
    {
        ["persistedViaConfig"] = PersistedViaConfig,
        ["persistedViaState"] = PersistedViaState,
    };
}

/// <summary>Result of <c>openAndShowFile</c>.</summary>
public sealed record OpenFileResult(bool Opened, bool Shown, string? Uri);
