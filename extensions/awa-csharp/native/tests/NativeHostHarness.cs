using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwA.Code.Extensibility;
using AwaCSharp;

namespace AwaCSharp.Tests;

/// <summary>A one-way <c>event</c> the extension sent to the fake AwA.Code host.</summary>
internal sealed record HostEvent(string Name, JsonElement Params);

/// <summary>A reverse <c>callback</c> the extension sent to the fake AwA.Code host.</summary>
internal sealed record HostCallback(string Method, JsonElement Params);

/// <summary>
/// In-process fake AwA.Code host speaking extension protocol v2 (NDJSON) to the real native
/// <see cref="CSharpExtension"/>, so command, tree view, status bar, CodeLens and debug provider flows are exercised
/// exactly as AwA.Code drives them: <c>initialize</c> → <c>activate</c> → <c>executeCommand</c> /
/// <c>treeView/getChildren</c> → <c>shutdown</c>.
/// <para>
/// The SDK's <c>HostConnection</c>/<c>NativeHostRuntime</c> are internal and normally bound to stdin/stdout by
/// <see cref="AwaExtensionHost.RunAsync(Func{IAwaExtension}, string[])"/>; the harness constructs them over in-memory
/// pipes via reflection instead. Callbacks are answered like a non-interactive AwA.Code: quick picks, input boxes and
/// messages are dismissed, <c>showTextDocument</c>/<c>openDocument</c> publish the document (and an editor) through
/// <c>syncDocumentsAndEditorsDelta</c> before replying.
/// </para>
/// </summary>
internal sealed class NativeHostHarness : IAsyncDisposable
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly PipeOptions Unbounded = new(pauseWriterThreshold: 1L << 30, resumeWriterThreshold: 1L << 29);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(90);

    private readonly Pipe toExtension = new(Unbounded);
    private readonly Pipe fromExtension = new(Unbounded);
    private readonly Stream hostOut;
    private readonly Lock writeLock = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending = new();
    private readonly ConcurrentDictionary<string, byte> publishedDocuments = new(StringComparer.Ordinal);
    private readonly Task readLoop;
    private readonly Task<int> runtimeTask;
    private int nextRequestId;
    private int nextEditorId;
    private bool shutDown;
    private bool outputClosed;

    private NativeHostHarness(string workspaceRoot)
    {
        WorkspaceRoot = workspaceRoot;
        hostOut = toExtension.Writer.AsStream();

        var sdk = typeof(IAwaExtension).Assembly;
        var connectionType = sdk.GetType("AwA.Code.Extensibility.HostConnection", throwOnError: true)!;
        var runtimeType = sdk.GetType("AwA.Code.Extensibility.NativeHostRuntime", throwOnError: true)!;
        var extensionIn = new StreamReader(toExtension.Reader.AsStream(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false);
        object connection = Activator.CreateInstance(connectionType, AnyInstance, null, [fromExtension.Writer.AsStream(), extensionIn], null)!;
        Func<IAwaExtension> factory = () => Extension;
        object runtime = Activator.CreateInstance(runtimeType, AnyInstance, null, [connection, factory], null)!;
        runtimeTask = (Task<int>)runtimeType.GetMethod("RunAsync", AnyInstance)!.Invoke(runtime, null)!;
        readLoop = Task.Run(ReadLoopAsync);
    }

    /// <summary>The awa-csharp extension directory (contains package.json).</summary>
    public static string ExtensionDirectory { get; } = FindExtensionDirectory();

    public CSharpExtension Extension { get; } = new();
    public string WorkspaceRoot { get; }
    public ConcurrentQueue<HostEvent> Events { get; } = new();
    public ConcurrentQueue<HostCallback> Callbacks { get; } = new();
    /// <summary>When set, <c>registerLanguageServer</c> callbacks fail with this error message.</summary>
    public string? LanguageServerRejectionError { get; set; }
    /// <summary><c>registeredCommands</c> of the <c>activate</c> response.</summary>
    public IReadOnlyList<string> RegisteredCommands { get; private set; } = [];

    /// <summary>Initializes and activates the extension for <paramref name="workspaceRoot"/> and awaits the initial scan.</summary>
    public static async Task<NativeHostHarness> StartAsync(
        string workspaceRoot,
        IReadOnlyDictionary<string, JsonNode?>? settings = null,
        bool isWorkspaceTrusted = true,
        Func<ExtensionSettings, CSharpLanguageServerLaunch?>? languageServerResolver = null,
        string? languageServerRejectionError = null)
    {
        var harness = new NativeHostHarness(workspaceRoot);
        harness.Extension.LanguageServerResolverOverride = languageServerResolver;
        harness.LanguageServerRejectionError = languageServerRejectionError;
        try
        {
            var values = new JsonObject();
            foreach (var (key, value) in settings ?? new Dictionary<string, JsonNode?>())
                values[key] = value?.DeepClone();

            await harness.RequestAsync("initialize", new JsonObject
            {
                ["clientProtocolVersion"] = 2,
                ["generation"] = 1,
                ["extensionPaths"] = new JsonArray(ExtensionDirectory),
                ["uiLocale"] = "zh-cn",
                ["isWorkspaceTrusted"] = isWorkspaceTrusted,
                ["workspaceFolders"] = new JsonArray(new JsonObject
                {
                    ["uri"] = new Uri(Path.GetFullPath(workspaceRoot)).AbsoluteUri,
                    ["name"] = Path.GetFileName(workspaceRoot),
                    ["index"] = 0,
                }),
                ["initialConfiguration"] = new JsonObject { ["workspace"] = new JsonObject { ["values"] = values } },
            });

            var activated = await harness.RequestAsync("activate", new JsonObject { ["reason"] = "*" });
            harness.RegisteredCommands = [.. activated.GetProperty("registeredCommands").EnumerateArray().Select(static e => e.GetString()!)];
            await harness.Extension.InitialScanTask.WaitAsync(RequestTimeout);
            await harness.Extension.InitialLanguageServerTask.WaitAsync(RequestTimeout);
            return harness;
        }
        catch
        {
            await harness.DisposeAsync();
            throw;
        }
    }

    public Task GrantTrustAsync() => RequestAsync("grantWorkspaceTrust", new JsonObject());

    public Task UpdateConfigurationAsync(IReadOnlyDictionary<string, JsonNode?> settings)
    {
        var values = new JsonObject();
        foreach (var (key, value) in settings)
            values[key] = value?.DeepClone();
        return RequestAsync("syncConfigurationChanged", new JsonObject
        {
            ["configuration"] = new JsonObject
            {
                ["workspace"] = new JsonObject { ["values"] = values },
            },
        });
    }

    /// <summary>Runs <paramref name="command"/> through the protocol and returns its JSON result.</summary>
    public async Task<JsonElement> ExecuteCommandAsync(string command, JsonNode? argument = null)
    {
        var args = new JsonArray();
        if (argument is not null)
            args.Add(argument);
        var response = await RequestAsync("executeCommand", new JsonObject { ["command"] = command, ["args"] = args });
        Assert.Equal(command, response.GetProperty("command").GetString());
        return response.GetProperty("result");
    }

    /// <summary><c>treeView/getChildren</c> as AwA.Code sends it; null parent returns the roots.</summary>
    public async Task<IReadOnlyList<JsonElement>> GetTreeChildrenAsync(string viewId, string? parentHandle = null)
    {
        var parameters = new JsonObject { ["treeViewId"] = viewId, ["parentHandle"] = parentHandle };
        var response = await RequestAsync("treeView/getChildren", parameters);
        return [.. response.GetProperty("items").EnumerateArray()];
    }

    /// <summary>Mirrors <paramref name="filePath"/> into the extension as AwA.Code does when a document opens.</summary>
    public Task OpenDocumentAsync(string filePath) =>
        PublishDocumentAsync(new Uri(Path.GetFullPath(filePath)).AbsoluteUri, withEditor: false);

    public IEnumerable<HostEvent> EventsNamed(string name) => Events.Where(e => e.Name == name);

    public IEnumerable<HostCallback> CallbacksNamed(string method) => Callbacks.Where(c => c.Method == method);

    /// <summary>Polls until <paramref name="condition"/> holds (background refreshes are debounced in the extension).</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, string because, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Timed out waiting until {because}.");
            await Task.Delay(20);
        }
    }

    public async Task<JsonElement> RequestAsync(string method, JsonNode? parameters)
    {
        int id = Interlocked.Increment(ref nextRequestId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = tcs;
        Send(new JsonObject { ["kind"] = "request", ["id"] = id, ["method"] = method, ["params"] = parameters });
        return await tcs.Task.WaitAsync(RequestTimeout);
    }

    private void Send(JsonObject message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
        lock (writeLock)
        {
            hostOut.Write(bytes);
            hostOut.Flush();
        }
    }

    private async Task ReadLoopAsync()
    {
        using var reader = new StreamReader(fromExtension.Reader.AsStream(), new UTF8Encoding(false));
        while (await reader.ReadLineAsync() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            JsonElement root;
            using (var doc = JsonDocument.Parse(line))
                root = doc.RootElement.Clone();

            switch (root.GetProperty("kind").GetString())
            {
                case "response":
                {
                    if (!pending.TryRemove(root.GetProperty("id").GetInt32(), out var tcs))
                        break;
                    if (root.GetProperty("ok").GetBoolean())
                    {
                        tcs.TrySetResult(root.GetProperty("result"));
                    }
                    else
                    {
                        var error = root.GetProperty("error");
                        tcs.TrySetException(new InvalidOperationException(
                            $"{error.GetProperty("code").GetString()}: {error.GetProperty("message").GetString()}"));
                    }
                    break;
                }
                case "event":
                    Events.Enqueue(new HostEvent(root.GetProperty("event").GetString()!, root.GetProperty("params")));
                    break;
                case "callback":
                {
                    var callback = new HostCallback(root.GetProperty("method").GetString()!, root.GetProperty("params"));
                    Callbacks.Enqueue(callback);
                    int callbackId = root.GetProperty("id").GetInt32();
                    // Answer off the read loop: publishing documents awaits a request response read by this loop.
                    _ = Task.Run(() => AnswerCallbackAsync(callbackId, callback));
                    break;
                }
            }
        }
    }

    private async Task AnswerCallbackAsync(int id, HostCallback callback)
    {
        JsonObject result;
        try
        {
            result = callback.Method switch
            {
                "showTextDocument" => await PublishDocumentAsync(callback.Params.GetProperty("uri").GetString()!, withEditor: true),
                "openDocument" => await PublishDocumentAsync(callback.Params.GetProperty("uri").GetString()!, withEditor: false),
                "applyWorkspaceEdit" => new JsonObject { ["applied"] = true },
                "saveDocument" => new JsonObject { ["saved"] = true },
                "executeWorkbenchCommand" => new JsonObject { ["handled"] = false, ["rejectionReason"] = "not available in the test host" },
                "registerLanguageServer" => LanguageServerRejectionError is { Length: > 0 } err
                    ? new JsonObject { ["registered"] = false, ["error"] = err }
                    : new JsonObject { ["registered"] = true },
                "unregisterLanguageServer" => new JsonObject { ["unregistered"] = true },
                // ui/showMessage (dismissed), showQuickPick / showInputBox (cancelled), quick input sessions, ...
                _ => new JsonObject(),
            };
        }
        catch (Exception ex)
        {
            Send(new JsonObject
            {
                ["kind"] = "callbackResponse",
                ["id"] = id,
                ["ok"] = false,
                ["error"] = new JsonObject { ["code"] = "TEST_HOST_ERROR", ["message"] = ex.Message },
            });
            return;
        }
        Send(new JsonObject { ["kind"] = "callbackResponse", ["id"] = id, ["ok"] = true, ["result"] = result });
    }

    private async Task<JsonObject> PublishDocumentAsync(string uri, bool withEditor)
    {
        var delta = new JsonObject();
        if (publishedDocuments.TryAdd(uri, 0))
        {
            string localPath = new Uri(uri).LocalPath;
            string text = File.Exists(localPath) ? await File.ReadAllTextAsync(localPath) : "";
            var lines = new JsonArray();
            foreach (var l in text.ReplaceLineEndings("\n").Split('\n'))
                lines.Add(l);
            delta["addedDocuments"] = new JsonArray(new JsonObject
            {
                ["uri"] = uri,
                ["languageId"] = localPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? "csharp" : "plaintext",
                ["versionId"] = 1,
                ["lines"] = lines,
                ["eol"] = "\n",
            });
        }

        string? editorId = null;
        if (withEditor)
        {
            editorId = $"test-editor-{Interlocked.Increment(ref nextEditorId)}";
            delta["addedEditors"] = new JsonArray(new JsonObject { ["id"] = editorId, ["documentUri"] = uri });
            delta["hasNewActiveEditor"] = true;
            delta["newActiveEditor"] = editorId;
        }

        await RequestAsync("syncDocumentsAndEditorsDelta", delta);
        return editorId is null ? new JsonObject { ["uri"] = uri } : new JsonObject { ["editorId"] = editorId };
    }

    private static string FindExtensionDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "package.json")) && Directory.Exists(Path.Combine(dir.FullName, "native")))
                return dir.FullName;
            string nested = Path.Combine(dir.FullName, "extensions", "awa-csharp");
            if (File.Exists(Path.Combine(nested, "package.json")))
                return nested;
        }
        throw new InvalidOperationException("Could not locate extensions/awa-csharp from " + AppContext.BaseDirectory);
    }

    /// <summary>
    /// Closes the extension's output abruptly, without a <c>shutdown</c>: every later write of the extension throws
    /// (<see cref="InvalidOperationException"/> here, not the <see cref="IOException"/> the SDK swallows).
    /// </summary>
    public async Task CloseOutputAsync()
    {
        outputClosed = true;
        await fromExtension.Writer.CompleteAsync();
        await readLoop.WaitAsync(TimeSpan.FromSeconds(15));
    }

    public async ValueTask DisposeAsync()
    {
        if (shutDown)
            return;
        shutDown = true;
        try
        {
            // Without output there is no response to wait for: end of input stops the runtime below.
            if (!outputClosed)
                await RequestAsync("shutdown", new JsonObject()).WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or OperationCanceledException)
        {
            // Best effort: the runtime may already be gone.
        }
        await toExtension.Writer.CompleteAsync();
        try
        {
            await runtimeTask.WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (TimeoutException)
        {
        }
        await fromExtension.Writer.CompleteAsync();
        try
        {
            await readLoop.WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (TimeoutException)
        {
        }
    }
}
