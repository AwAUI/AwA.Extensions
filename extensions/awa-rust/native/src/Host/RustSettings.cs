using System.Text.Json;

namespace AwaRust;

/// <summary>Resolved <c>awacode.rust.*</c> settings (port of <c>RustExtensionSettings</c> in host/vscodeSafe.ts).</summary>
public sealed record RustExtensionSettings
{
    public static readonly IReadOnlyList<string> DefaultClippyExtraArgs = ["--all-targets"];
    public static readonly IReadOnlyList<string> DefaultTestExtraArgs = ["--", "--nocapture"];
    public static readonly IReadOnlyList<string> DefaultDeriveTraits = ["Debug", "Clone", "PartialEq", "Eq"];

    public string CargoPath { get; init; } = "";
    public string RustcPath { get; init; } = "";
    public string RustAnalyzerPath { get; init; } = "";
    /// <summary><c>check</c> | <c>clippy</c>.</summary>
    public string CheckCommand { get; init; } = "clippy";
    public bool AllFeatures { get; init; }
    public RustInlayHintSettings InlayHints { get; init; } = new();
    public IReadOnlyList<string> ClippyExtraArgs { get; init; } = DefaultClippyExtraArgs;
    /// <summary><c>auto</c> | <c>2021</c> | <c>2024</c>.</summary>
    public string RustfmtEdition { get; init; } = "auto";
    public IReadOnlyList<string> TestExtraArgs { get; init; } = DefaultTestExtraArgs;
    public bool BuildRelease { get; init; }
    public IReadOnlyList<string> DeriveDefaultTraits { get; init; } = DefaultDeriveTraits;

    /// <summary>
    /// Port of <c>getSettings()</c>: <paramref name="read"/> returns the state override or configuration value of
    /// <c>awacode.rust.&lt;key&gt;</c> (null when unset) for the given scope.
    /// </summary>
    public static RustExtensionSettings Read(Func<string, SettingScope, JsonElement?> read)
    {
        string ReadString(string key, string fallback, SettingScope scope = SettingScope.Workspace) =>
            read(key, scope) is { ValueKind: JsonValueKind.String } e ? e.GetString() ?? fallback : fallback;

        // Boolean(readConfigOrState(...)): JS truthiness of whatever is stored.
        bool ReadBool(string key, bool fallback) =>
            read(key, SettingScope.Workspace) is { } e ? Js.Truthy(e) : fallback;

        IReadOnlyList<string> ReadArgs(string key, IReadOnlyList<string> fallback) =>
            read(key, SettingScope.Workspace) is { ValueKind: JsonValueKind.Array } e ? Js.NonBlankStrings(e) : fallback;

        string rawCheck = ReadString("rustAnalyzer.check.command", "clippy");
        string rawLifetime = ReadString("rustAnalyzer.inlayHints.lifetimeElisionHints", "skip_trivial");
        string rawEdition = ReadString("rustfmt.edition", "auto");
        IReadOnlyList<string> traits = read("derive.defaultTraits", SettingScope.Workspace) is { ValueKind: JsonValueKind.Array } t && t.GetArrayLength() > 0
            ? Js.NonBlankStrings(t)
            : DefaultDeriveTraits;

        return new RustExtensionSettings
        {
            CargoPath = ReadString("cargoPath", "", SettingScope.Global),
            RustcPath = ReadString("rustcPath", "", SettingScope.Global),
            RustAnalyzerPath = ReadString("rustAnalyzer.path", "", SettingScope.Global),
            CheckCommand = rawCheck == "check" ? "check" : "clippy",
            AllFeatures = ReadBool("rustAnalyzer.cargo.allFeatures", false),
            InlayHints = new RustInlayHintSettings
            {
                TypeHints = ReadBool("rustAnalyzer.inlayHints.typeHints", true),
                ParameterHints = ReadBool("rustAnalyzer.inlayHints.parameterHints", true),
                ChainingHints = ReadBool("rustAnalyzer.inlayHints.chainingHints", true),
                LifetimeElisionHints = rawLifetime is "never" or "always" ? rawLifetime : "skip_trivial",
            },
            ClippyExtraArgs = ReadArgs("clippy.extraArgs", DefaultClippyExtraArgs),
            RustfmtEdition = rawEdition is "2021" or "2024" ? rawEdition : "auto",
            TestExtraArgs = ReadArgs("test.extraArgs", DefaultTestExtraArgs),
            BuildRelease = ReadBool("build.release", false),
            DeriveDefaultTraits = traits,
        };
    }
}

public sealed record RustInlayHintSettings
{
    public bool TypeHints { get; init; } = true;
    public bool ParameterHints { get; init; } = true;
    public bool ChainingHints { get; init; } = true;
    /// <summary><c>never</c> | <c>always</c> | <c>skip_trivial</c>.</summary>
    public string LifetimeElisionHints { get; init; } = "skip_trivial";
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
        $"{{\"outputChannel\":{B(OutputChannel)},\"statusBar\":{B(StatusBar)},\"debugProvider\":{B(DebugProvider)}}}";

    private static string B(bool value) => value ? "true" : "false";
}
