using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaGo;

/// <summary>A document a command acts on plus the active editor showing it (when it is the active one).</summary>
public sealed record ActiveGoDocument(IGoDocument Document, GoEditor? Editor);

/// <summary>Result of <see cref="GoHost.OpenAndShowFileAsync"/>.</summary>
public sealed record OpenFileResult(bool Opened, bool Shown, string? Uri);

/// <summary>
/// Port of host/vscodeSafe.ts (<c>createHostRuntime</c>): logging to the "AwA Go" output channel (with an in-memory
/// buffer), notifications, settings with state overrides, workspace roots, document helpers and guarded registration
/// of optional UI (status bar, debug provider) so minimal hosts never crash the extension.
/// </summary>
public sealed class GoHost : IDisposable
{
    public const string ConfigSection = "awacode.go";
    public const int MaxLogEntries = 600;
    public const string StateConfigPrefix = "awacode.go.override.";

    private readonly List<string> logs = [];
    private readonly List<IDisposable> owned = [];
    private IGoOutputChannel? outputChannel;

    public GoHost(IGoPlatform platform)
    {
        Platform = platform;
        try
        {
            outputChannel = platform.CreateOutputChannel("AwA Go");
            Capabilities.OutputChannel = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            outputChannel = null;
        }
    }

    public IGoPlatform Platform { get; }

    public HostCapabilities Capabilities { get; } = new();

    public IReadOnlyList<string> Logs
    {
        get { lock (logs) return [.. logs]; }
    }

    public void Log(string message)
    {
        string line = $"[AwA Go] {message}";
        lock (logs)
        {
            logs.Add(line);
            if (logs.Count > MaxLogEntries)
                logs.RemoveAt(0);
        }
        try
        {
            outputChannel?.AppendLine(line);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Swallow optional UI transport failures; the log buffer keeps the line.
        }
    }

    /// <summary>Logs and shows a notification. Never throws: minimal hosts may not implement messages.</summary>
    public async Task NotifyAsync(NotifyLevel level, string message)
    {
        Log($"[{level switch { NotifyLevel.Error => "ERROR", NotifyLevel.Warning => "WARNING", _ => "INFO" }}] {message}");
        try
        {
            await Platform.ShowMessageAsync(level, message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The log buffer retains the output.
        }
    }

    // ------------------------------------------------------------------ settings

    /// <summary>Reads <c>awacode.go.&lt;key&gt;</c>: state override first, then configuration; null when unset.</summary>
    public JsonElement? ReadConfigOrState(string key, SettingScope scope = SettingScope.Workspace)
    {
        try
        {
            if (Platform.GetState(scope, StateConfigPrefix + key) is { } overridden)
            {
                using var doc = JsonDocument.Parse(overridden.ToJsonString());
                return doc.RootElement.Clone();
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException)
        {
            // Fall back to configuration.
        }
        try
        {
            if (Platform.TryGetSetting($"{ConfigSection}.{key}", out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                return value;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // Fallback to default.
        }
        return null;
    }

    private string ReadString(string key, string fallback, SettingScope scope = SettingScope.Workspace) =>
        ReadConfigOrState(key, scope) is { ValueKind: JsonValueKind.String } e ? e.GetString() ?? fallback : fallback;

    /// <summary><c>Boolean(readConfigOrState(key, fallback))</c>.</summary>
    private bool ReadTruthy(string key, bool fallback) =>
        ReadConfigOrState(key) is { } value ? Js.Truthy(value) : fallback;

    public GoExtensionSettings GetSettings()
    {
        IReadOnlyList<string> testFlags = ["-v"];
        if (ReadConfigOrState("test.flags") is { ValueKind: JsonValueKind.Array } flags)
        {
            testFlags = [.. flags.EnumerateArray()
                .Where(static f => f.ValueKind == JsonValueKind.String && f.GetString()!.Trim().Length > 0)
                .Select(static f => f.GetString()!)];
        }

        string lint = ReadString("lint.tool", "go-vet");
        string fmt = ReadString("format.tool", "gofmt");
        string style = ReadString("structTags.defaultStyle", "snake_case");
        string timeout = ReadString("test.timeout", "30s");
        string goplsPath = ReadString("gopls.path", "", SettingScope.Global);
        if (goplsPath.Length == 0)
            goplsPath = ReadString("goplsPath", "", SettingScope.Global);

        return new GoExtensionSettings
        {
            GoPath = ReadString("goPath", "", SettingScope.Global),
            Goroot = ReadString("goroot", ""),
            Gopath = ReadString("gopath", ""),
            GoplsPath = goplsPath,
            GoplsStaticcheck = ReadTruthy("gopls.staticcheck", true),
            GoplsUsePlaceholders = ReadTruthy("gopls.usePlaceholders", true),
            InlayHints = new GoInlayHintSettings
            {
                ParameterNames = ReadTruthy("gopls.inlayHints.parameterNames", true),
                AssignVariableTypes = ReadTruthy("gopls.inlayHints.assignVariableTypes", true),
            },
            TestFlags = testFlags,
            TestRace = ReadTruthy("test.race", false),
            TestTimeout = timeout.Length > 0 ? timeout : "30s",
            LintTool = lint is "staticcheck" or "golangci-lint" ? lint : "go-vet",
            FormatTool = fmt == "goimports" ? "goimports" : "gofmt",
            StructTagsDefaultStyle = style is "camelCase" or "pascalCase" or "kebab-case" ? style : "snake_case",
        };
    }

    // ------------------------------------------------------------------ workspace and documents

    public IReadOnlyList<string> GetWorkspaceRoots()
    {
        var roots = new List<string>();
        foreach (string folder in Platform.WorkspaceFolderPaths)
        {
            string path = folder.TrimEnd('/', '\\');
            if (path.Length == 0 || path.EndsWith(':')) path = folder; // keep "/" and "C:\" roots
            if (path.Length > 0 && !roots.Contains(path, StringComparer.Ordinal))
                roots.Add(path);
        }
        return roots;
    }

    /// <summary>
    /// The document a command should act on: <paramref name="target"/> (uri or path; opened when needed), else the
    /// active editor, else the first open Go document.
    /// </summary>
    public async Task<ActiveGoDocument?> GetActiveDocumentAsync(string? target = null, CancellationToken cancellation = default)
    {
        if (!string.IsNullOrEmpty(target))
        {
            foreach (var doc in Platform.TextDocuments)
            {
                if (doc.Uri == target || doc.FileName == target)
                {
                    var active = Platform.ActiveEditor;
                    return new ActiveGoDocument(doc, active is not null && active.Document.Uri == doc.Uri ? active : null);
                }
            }
            try
            {
                return new ActiveGoDocument(await Platform.OpenTextDocumentAsync(target, cancellation), null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return null;
            }
        }

        if (Platform.ActiveEditor is { } editor)
            return new ActiveGoDocument(editor.Document, editor);

        var firstGo = Platform.TextDocuments.FirstOrDefault(static d => d.LanguageId == "go" || d.FileName.EndsWith(".go", StringComparison.Ordinal));
        return firstGo is null ? null : new ActiveGoDocument(firstGo, null);
    }

    /// <summary>Replaces the whole document text (no-op when unchanged).</summary>
    public async Task<bool> ApplyFullDocumentEditAsync(IGoDocument document, string newText, CancellationToken cancellation = default)
    {
        if (document.GetText() == newText)
            return true;
        try
        {
            return await Platform.ApplyFullDocumentEditAsync(document, newText, cancellation);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"applyEdit failed for {document.FileName}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Opens <paramref name="filePath"/> and shows it; <paramref name="line"/> is 1-based.</summary>
    public async Task<OpenFileResult> OpenAndShowFileAsync(string filePath, int? line = null, CancellationToken cancellation = default)
    {
        IGoDocument doc;
        try
        {
            doc = await Platform.OpenTextDocumentAsync(filePath, cancellation);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new OpenFileResult(false, false, null);
        }

        bool shown;
        try
        {
            await Platform.ShowTextDocumentAsync(doc, line is >= 1 ? Math.Max(0, line.Value - 1) : null, cancellation);
            shown = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            shown = false;
        }
        return new OpenFileResult(true, shown, doc.Uri);
    }

    // ------------------------------------------------------------------ guarded registrations

    public IGoStatusBarItem? SafeCreateStatusBarItem(string id, double priority)
    {
        try
        {
            var item = Platform.CreateStatusBarItem(id, priority);
            Capabilities.StatusBar = true;
            owned.Add(item);
            return item;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Gracefully skip on minimal hosts.
            return null;
        }
    }

    public bool SafeRegisterDebugConfigurationProvider(string debugType, DebugConfigurationProvider provider)
    {
        try
        {
            var registration = Platform.RegisterDebugConfigurationProvider(debugType, provider);
            Capabilities.DebugProvider = true;
            owned.Add(registration);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Host does not support debug provider registration.
            return false;
        }
    }

    public bool SafeRegisterCodeLensProvider(IReadOnlyList<DocumentFilter> selector, CodeLensProvider provider)
    {
        try
        {
            var registration = Platform.RegisterCodeLensProvider(selector, provider);
            owned.Add(registration);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    public IGoTreeView? SafeCreateTreeView<T>(string viewId, TreeDataProvider<T> provider, TreeViewOptions? options = null) where T : notnull
    {
        try
        {
            var view = Platform.CreateTreeView(viewId, provider, options);
            owned.Add(view);
            return view;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    public async Task<bool> StartDebuggingAsync(JsonObject configuration, CancellationToken cancellation = default)
    {
        try
        {
            return await Platform.StartDebuggingAsync(configuration, cancellation);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"StartDebugging failed: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        foreach (var d in owned)
        {
            try { d.Dispose(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        owned.Clear();
        try { outputChannel?.Dispose(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        outputChannel = null;
    }
}
