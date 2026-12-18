using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaPython.Tests;

/// <summary>
/// Plays AwA.Code's side of extension protocol v2 against the real <c>awa-python</c> host process (NDJSON over stdio):
/// initialize/activate/executeCommand requests, document + editor sync, and answers to the extension's callbacks
/// (messages, quick picks, input boxes, workspace edits, showTextDocument, workbench commands). This replaces the
/// mock <c>vscode</c> module of the Node tests.
/// </summary>
internal sealed class NativeHostHarness : IAsyncDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(90);

    private readonly Process process;
    private readonly Lock writeLock = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending = new();
    private readonly ConcurrentDictionary<int, int> pendingQuickPicks = new();
    private readonly List<JsonElement> events = [];
    private readonly Dictionary<string, HarnessDocument> documents = new(StringComparer.Ordinal);
    private readonly List<string> stderr = [];
    private readonly Task readLoop;
    private int nextRequestId;
    private int nextEditorId;

    private sealed class HarnessDocument(string uri, string text)
    {
        public string Uri { get; } = uri;
        public string Text { get; set; } = text;
        public int Version { get; set; } = 1;
    }

    private NativeHostHarness(Process process, bool strict)
    {
        this.process = process;
        Strict = strict;
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is { } line)
                lock (stderr) stderr.Add(line);
        };
        process.BeginErrorReadLine();
        readLoop = Task.Run(ReadLoopAsync);
    }

    /// <summary>When true, UI callbacks (messages, showTextDocument, workbench commands) fail like a minimal host.</summary>
    public bool Strict { get; }

    public Queue<int?> QuickPickSelections { get; } = new();
    public Queue<string?> InputBoxResponses { get; } = new();
    public ConcurrentQueue<(int Severity, string Message)> Messages { get; } = new();
    public ConcurrentQueue<string> WorkbenchCommands { get; } = new();
    public ConcurrentQueue<string> ShownDocuments { get; } = new();
    public ConcurrentQueue<JsonElement> RegisteredLanguageServers { get; } = new();
    public ConcurrentQueue<string> UnregisteredLanguageServers { get; } = new();
    public bool RejectLanguageServer { get; set; }

    public string Stderr
    {
        get { lock (stderr) return string.Join('\n', stderr); }
    }

    public static string ExtensionDirectory
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Join(dir.FullName, "package.json")) && Directory.Exists(Path.Join(dir.FullName, "native")))
                    return dir.FullName;
            }
            throw new InvalidOperationException("Could not locate the awa-python extension directory.");
        }
    }

    public static async Task<NativeHostHarness> StartAsync(string? workspaceRoot, string dataDir, JsonObject? workspaceConfiguration = null, bool strict = false, bool trusted = true)
    {
        // AWA_PYTHON_NATIVE_HOST points the protocol tests at a published NativeAOT executable instead of the JIT apphost.
        string? overrideExe = Environment.GetEnvironmentVariable("AWA_PYTHON_NATIVE_HOST");
        string exe = !string.IsNullOrEmpty(overrideExe) && Path.IsPathFullyQualified(overrideExe)
            ? overrideExe
            : Path.Join(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "awa-python.exe" : "awa-python");
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {exe}");
        var harness = new NativeHostHarness(process, strict);

        var init = new JsonObject
        {
            ["clientProtocolVersion"] = 2,
            ["generation"] = 7,
            ["extensionPaths"] = new JsonArray(ExtensionDirectory),
            ["dataDir"] = dataDir,
            ["uiLocale"] = "en",
            ["isWorkspaceTrusted"] = trusted,
            ["workspaceFolders"] = workspaceRoot is null
                ? new JsonArray()
                : new JsonArray(new JsonObject { ["uri"] = new Uri(workspaceRoot).AbsoluteUri, ["name"] = Path.GetFileName(workspaceRoot), ["index"] = 0 }),
            ["initialConfiguration"] = new JsonObject
            {
                ["defaults"] = new JsonObject { ["values"] = new JsonObject() },
                ["userLocal"] = new JsonObject { ["values"] = new JsonObject() },
                ["workspace"] = new JsonObject { ["values"] = workspaceConfiguration ?? new JsonObject() },
            },
        };
        await harness.RequestAsync("initialize", init);
        return harness;
    }

    // ------------------------------------------------------------------ requests

    public async Task<JsonElement> RequestAsync(string method, JsonObject? parameters = null)
    {
        int id = Interlocked.Increment(ref nextRequestId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = tcs;
        Write(new JsonObject { ["kind"] = "request", ["id"] = id, ["method"] = method, ["params"] = parameters ?? new JsonObject() });
        JsonElement response;
        try
        {
            response = await tcs.Task.WaitAsync(RequestTimeout);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"No response to '{method}'. Host stderr:\n{Stderr}");
        }
        if (!response.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException($"'{method}' failed: {response.GetRawText()}\nHost stderr:\n{Stderr}");
        return response.GetProperty("result");
    }

    public async Task<IReadOnlyList<string>> ActivateAsync()
    {
        var result = await RequestAsync("activate", new JsonObject { ["reason"] = "*" });
        return [.. result.GetProperty("registeredCommands").EnumerateArray().Select(static e => e.GetString()!)];
    }

    public async Task<JsonElement> ExecuteCommandAsync(string command, params JsonNode?[] args)
    {
        var argArray = new JsonArray();
        foreach (var a in args) argArray.Add(a?.DeepClone());
        var result = await RequestAsync("executeCommand", new JsonObject { ["command"] = command, ["args"] = argArray });
        return result.GetProperty("result");
    }

    public async Task<IReadOnlyList<JsonElement>> GetTreeChildrenAsync(string treeViewId, string? parentHandle = null)
    {
        var result = await RequestAsync("treeView/getChildren", new JsonObject { ["treeViewId"] = treeViewId, ["parentHandle"] = parentHandle });
        return [.. result.GetProperty("items").EnumerateArray()];
    }

    public async Task ShutdownAsync()
    {
        await RequestAsync("shutdown");
        try { process.StandardInput.Close(); } catch (IOException) { }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await process.WaitForExitAsync(cts.Token);
    }

    public int? ExitCode => process.HasExited ? process.ExitCode : null;

    // ------------------------------------------------------------------ documents

    public static string UriOf(string path) => new Uri(path).AbsoluteUri;

    /// <summary>Opens <paramref name="path"/> with <paramref name="text"/> in an editor and makes it the active one.</summary>
    public Task OpenEditorAsync(string path, string text, int line = 0, string languageId = "python")
    {
        string uri = UriOf(path);
        lock (documents) documents[uri] = new HarnessDocument(uri, text);
        string editorId = $"editor-{Interlocked.Increment(ref nextEditorId)}";
        return RequestAsync("syncDocumentsAndEditorsDelta", new JsonObject
        {
            ["addedDocuments"] = new JsonArray(DocumentJson(uri, text, 1, languageId)),
            ["addedEditors"] = new JsonArray(EditorJson(editorId, uri, line)),
            ["hasNewActiveEditor"] = true,
            ["newActiveEditor"] = editorId,
        });
    }

    public string? GetDocumentText(string path)
    {
        lock (documents) return documents.TryGetValue(UriOf(path), out var d) ? d.Text : null;
    }

    private static JsonObject DocumentJson(string uri, string text, int version, string languageId) => new()
    {
        ["uri"] = uri,
        ["languageId"] = languageId,
        ["versionId"] = version,
        ["lines"] = new JsonArray([.. text.Split('\n').Select(static l => (JsonNode?)JsonValue.Create(l))]),
        ["eol"] = "\n",
        ["isDirty"] = false,
    };

    private static JsonObject EditorJson(string editorId, string uri, int line) => new()
    {
        ["id"] = editorId,
        ["documentUri"] = uri,
        ["selections"] = new JsonArray(new JsonObject
        {
            ["selectionStartLineNumber"] = line + 1,
            ["selectionStartColumn"] = 1,
            ["positionLineNumber"] = line + 1,
            ["positionColumn"] = 1,
        }),
        ["viewColumn"] = 1,
    };

    // ------------------------------------------------------------------ events

    public IReadOnlyList<JsonElement> Events(string name)
    {
        lock (events)
            return [.. events.Where(e => e.GetProperty("event").GetString() == name).Select(static e => e.GetProperty("params"))];
    }

    public async Task<JsonElement> WaitForEventAsync(string name, Func<JsonElement, bool> predicate, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
        while (DateTime.UtcNow < deadline)
        {
            foreach (var e in Events(name))
            {
                if (predicate(e)) return e;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException($"Event '{name}' not observed. Host stderr:\n{Stderr}");
    }

    public IReadOnlyList<string> OutputLines() =>
        [.. Events("ui/outputChannelUpdate")
            .Where(static e => e.GetProperty("kind").GetString() == "append")
            .Select(static e => e.GetProperty("content").GetString()!.TrimEnd('\n'))];

    // ------------------------------------------------------------------ transport

    private void Write(JsonNode message)
    {
        string line = message.ToJsonString();
        lock (writeLock)
        {
            process.StandardInput.Write(line);
            process.StandardInput.Write('\n');
            process.StandardInput.Flush();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JsonElement root;
                using (var doc = JsonDocument.Parse(line))
                    root = doc.RootElement.Clone();
                switch (root.GetProperty("kind").GetString())
                {
                    case "response":
                        if (pending.TryRemove(root.GetProperty("id").GetInt32(), out var tcs))
                            tcs.TrySetResult(root);
                        break;
                    case "event":
                        lock (events) events.Add(root);
                        OnEvent(root.GetProperty("event").GetString()!, root.GetProperty("params"));
                        break;
                    case "callback":
                        OnCallback(root.GetProperty("id").GetInt32(), root.GetProperty("method").GetString()!, root.GetProperty("params"));
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            foreach (var (_, tcs) in pending)
                tcs.TrySetException(new IOException($"Host exited. stderr:\n{Stderr}"));
        }
    }

    private void OnEvent(string name, JsonElement p)
    {
        if (name == "quickPickItems" && pendingQuickPicks.TryRemove(p.GetProperty("instance").GetInt32(), out int callbackId))
        {
            int count = p.GetProperty("items").GetArrayLength();
            int? selection;
            lock (QuickPickSelections) selection = QuickPickSelections.Count > 0 ? QuickPickSelections.Dequeue() : 0;
            Respond(callbackId, selection is { } s && s < count
                ? new JsonObject { ["accepted"] = true, ["selectedHandle"] = s }
                : new JsonObject { ["accepted"] = false });
        }
    }

    private void OnCallback(int id, string method, JsonElement p)
    {
        switch (method)
        {
            case "ui/showMessage":
                Messages.Enqueue((p.GetProperty("severity").GetInt32(), p.GetProperty("message").GetString()!));
                if (Strict) RespondError(id, "Unsupported MainThread RPC: MainThreadMessageService.$showMessage");
                else Respond(id, new JsonObject());
                break;

            case "showQuickPick":
                pendingQuickPicks[p.GetProperty("instance").GetInt32()] = id;
                break;

            case "showInputBox":
            {
                string? value;
                bool hasQueued;
                lock (InputBoxResponses)
                {
                    hasQueued = InputBoxResponses.Count > 0;
                    value = hasQueued ? InputBoxResponses.Dequeue() : null;
                }
                if (!hasQueued)
                    value = p.GetProperty("options").TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
                Respond(id, value is null ? new JsonObject { ["accepted"] = false } : new JsonObject { ["accepted"] = true, ["value"] = value });
                break;
            }

            case "applyWorkspaceEdit":
                _ = Task.Run(() => ApplyWorkspaceEditAsync(id, p.Clone()));
                break;

            case "openDocument":
            {
                string uri = p.GetProperty("uri").GetString()!;
                _ = Task.Run(async () =>
                {
                    await EnsureDocumentAsync(uri, editorLine: null);
                    Respond(id, new JsonObject { ["uri"] = uri });
                });
                break;
            }

            case "showTextDocument":
            {
                string uri = p.GetProperty("uri").GetString()!;
                ShownDocuments.Enqueue(uri);
                if (Strict)
                {
                    RespondError(id, "Unsupported MainThread RPC: MainThreadDocumentsAndEditors.$tryShowTextDocument");
                    break;
                }
                int line = p.TryGetProperty("selection", out var sel) && sel.ValueKind == JsonValueKind.Object
                    ? sel.GetProperty("startLineNumber").GetInt32() - 1
                    : 0;
                _ = Task.Run(async () =>
                {
                    string editorId = await EnsureDocumentAsync(uri, line);
                    Respond(id, new JsonObject { ["editorId"] = editorId });
                });
                break;
            }

            case "executeWorkbenchCommand":
                WorkbenchCommands.Enqueue(p.GetProperty("command").GetString()!);
                Respond(id, Strict
                    ? new JsonObject { ["handled"] = false, ["rejectionReason"] = "unsupported" }
                    : new JsonObject { ["handled"] = true, ["result"] = null });
                break;

            case "saveDocument":
                Respond(id, new JsonObject { ["saved"] = true });
                break;

            case "registerLanguageServer":
                RegisteredLanguageServers.Enqueue(p.Clone());
                if (Strict || RejectLanguageServer)
                    Respond(id, new JsonObject { ["registered"] = false, ["error"] = "rejected by harness" });
                else
                    Respond(id, new JsonObject { ["registered"] = true });
                break;

            case "unregisterLanguageServer":
                if (p.TryGetProperty("id", out var lsId) && lsId.GetString() is { } idStr)
                    UnregisteredLanguageServers.Enqueue(idStr);
                Respond(id, new JsonObject());
                break;

            default:
                RespondError(id, $"Harness does not implement callback '{method}'.");
                break;
        }
    }

    /// <summary>Mirrors <paramref name="uri"/> (read from disk) and, when <paramref name="editorLine"/> is set, opens an active editor.</summary>
    private async Task<string> EnsureDocumentAsync(string uri, int? editorLine)
    {
        bool added;
        string text;
        lock (documents)
        {
            added = !documents.TryGetValue(uri, out var existing);
            if (added)
            {
                string path = new Uri(uri).LocalPath;
                existing = new HarnessDocument(uri, File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal) : "");
                documents[uri] = existing;
            }
            text = existing!.Text;
        }

        string editorId = "";
        var delta = new JsonObject();
        if (added)
            delta["addedDocuments"] = new JsonArray(DocumentJson(uri, text, 1, uri.EndsWith(".py", StringComparison.Ordinal) ? "python" : "toml"));
        if (editorLine is { } line)
        {
            editorId = $"editor-{Interlocked.Increment(ref nextEditorId)}";
            delta["addedEditors"] = new JsonArray(EditorJson(editorId, uri, line));
            delta["hasNewActiveEditor"] = true;
            delta["newActiveEditor"] = editorId;
        }
        if (delta.Count > 0)
            await RequestAsync("syncDocumentsAndEditorsDelta", delta);
        return editorId;
    }

    private async Task ApplyWorkspaceEditAsync(int callbackId, JsonElement p)
    {
        var byUri = p.GetProperty("textEdits").EnumerateArray().GroupBy(static e => e.GetProperty("uri").GetString()!);
        foreach (var group in byUri)
        {
            HarnessDocument? doc;
            lock (documents) documents.TryGetValue(group.Key, out doc);
            if (doc is null)
            {
                Respond(callbackId, new JsonObject { ["applied"] = false });
                return;
            }
            var changes = new JsonArray();
            // Apply bottom-up so earlier ranges stay valid; report each change against the text it was applied to.
            foreach (var edit in group.OrderByDescending(static e => (e.GetProperty("range").GetProperty("startLineNumber").GetInt32(), e.GetProperty("range").GetProperty("startColumn").GetInt32())))
            {
                var range = edit.GetProperty("range");
                string newText = edit.GetProperty("text").GetString()!;
                int start = Offset(doc.Text, range.GetProperty("startLineNumber").GetInt32() - 1, range.GetProperty("startColumn").GetInt32() - 1);
                int end = Offset(doc.Text, range.GetProperty("endLineNumber").GetInt32() - 1, range.GetProperty("endColumn").GetInt32() - 1);
                doc.Text = doc.Text[..start] + newText + doc.Text[end..];
                changes.Add(new JsonObject
                {
                    ["range"] = JsonNode.Parse(range.GetRawText()),
                    ["rangeOffset"] = start,
                    ["rangeLength"] = end - start,
                    ["text"] = newText,
                });
            }
            doc.Version++;
            await RequestAsync("syncDocumentChange", new JsonObject
            {
                ["uri"] = doc.Uri,
                ["versionId"] = doc.Version,
                ["changes"] = changes,
                ["eol"] = "\n",
                ["isDirty"] = true,
            });
        }
        Respond(callbackId, new JsonObject { ["applied"] = true });
    }

    private static int Offset(string text, int line, int character)
    {
        int offset = 0;
        var lines = text.Split('\n');
        for (int i = 0; i < line && i < lines.Length; i++)
            offset += lines[i].Length + 1;
        return Math.Min(text.Length, offset + character);
    }

    private void Respond(int id, JsonObject result) =>
        Write(new JsonObject { ["kind"] = "callbackResponse", ["id"] = id, ["ok"] = true, ["result"] = result });

    private void RespondError(int id, string message) =>
        Write(new JsonObject
        {
            ["kind"] = "callbackResponse",
            ["id"] = id,
            ["ok"] = false,
            ["error"] = new JsonObject { ["code"] = "UNSUPPORTED", ["message"] = message },
        });

    public async ValueTask DisposeAsync()
    {
        if (!process.HasExited)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            await process.WaitForExitAsync(CancellationToken.None);
        }
        try { await readLoop.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { }
        process.Dispose();
    }
}
