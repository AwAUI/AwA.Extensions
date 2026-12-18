using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaGo.Tests;

/// <summary>
/// Runs the real awa-go host (the built awa-go.dll) and drives it over AwA.Code extension protocol v2 (NDJSON on
/// stdio), the way AwA.Code does: initialize → activate → executeCommand (answering reverse callbacks) → shutdown.
/// This covers the SDK wiring (AwaPlatform) that the in-memory platform tests cannot.
/// </summary>
public sealed class NativeProtocolSmokeTests
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(60);

    private sealed class ProtocolClient : IDisposable
    {
        private readonly Process process;
        private readonly Lock writeGate = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> pending = new();
        private readonly Func<string, JsonObject, JsonObject> callbackHandler;
        private readonly Task readLoop;
        private int nextId;

        public ProtocolClient(Process process, Func<string, JsonObject, JsonObject> callbackHandler)
        {
            this.process = process;
            this.callbackHandler = callbackHandler;
            readLoop = Task.Run(ReadLoopAsync);
        }

        public ConcurrentQueue<JsonObject> Events { get; } = new();

        public ConcurrentQueue<JsonObject> Callbacks { get; } = new();

        private async Task ReadLoopAsync()
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var msg = JsonNode.Parse(line)!.AsObject();
                switch (msg["kind"]?.GetValue<string>())
                {
                    case "response":
                        if (pending.TryRemove(msg["id"]!.GetValue<int>(), out var tcs)) tcs.TrySetResult(msg);
                        break;
                    case "event":
                        Events.Enqueue(msg);
                        break;
                    case "callback":
                    {
                        Callbacks.Enqueue(msg);
                        var result = callbackHandler(msg["method"]!.GetValue<string>(), msg["params"]!.AsObject());
                        Send(new JsonObject { ["kind"] = "callbackResponse", ["id"] = msg["id"]!.GetValue<int>(), ["ok"] = true, ["result"] = result });
                        break;
                    }
                }
            }
            foreach (var p in pending.Values)
                p.TrySetException(new IOException("awa-go closed stdout."));
        }

        private void Send(JsonObject message)
        {
            lock (writeGate)
            {
                process.StandardInput.Write(message.ToJsonString() + "\n");
                process.StandardInput.Flush();
            }
        }

        public async Task<JsonObject> RequestAsync(string method, JsonObject parameters)
        {
            int id = Interlocked.Increment(ref nextId);
            var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[id] = tcs;
            Send(new JsonObject { ["kind"] = "request", ["id"] = id, ["method"] = method, ["params"] = parameters });
            var response = await tcs.Task.WaitAsync(StepTimeout);
            Assert.True(response["ok"]!.GetValue<bool>(), $"{method} failed: {response.ToJsonString()}");
            return response["result"]!.AsObject();
        }

        public Task<JsonObject> ExecuteAsync(string command, params JsonNode?[] args) =>
            RequestAsync("executeCommand", new JsonObject { ["command"] = command, ["args"] = new JsonArray(args) });

        public void Dispose()
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }
            process.WaitForExit(10_000);
            readLoop.Wait(TimeSpan.FromSeconds(10));
            process.Dispose();
        }
    }

    private static string FindExtensionDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string manifest = Path.Join(dir.FullName, "package.json");
            if (File.Exists(manifest) && JsonNode.Parse(File.ReadAllText(manifest))?["publisher"]?.GetValue<string>() == "awacode" &&
                JsonNode.Parse(File.ReadAllText(manifest))?["name"]?.GetValue<string>() == "go")
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("extensions/awa-go/package.json not found above the test output.");
    }

    private static ProcessStartInfo HostStartInfo(string cwd)
    {
        string dll = Path.Join(AppContext.BaseDirectory, "awa-go.dll");
        string? dotnet = Environment.ProcessPath is { } p && Path.GetFileNameWithoutExtension(p) == "dotnet"
            ? p
            : Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        var psi = dotnet is not null && Path.IsPathFullyQualified(dotnet)
            ? new ProcessStartInfo(dotnet) { ArgumentList = { dll } }
            : new ProcessStartInfo(Path.Join(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "awa-go.exe" : "awa-go"));
        psi.UseShellExecute = false;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardInputEncoding = new UTF8Encoding(false);
        psi.WorkingDirectory = cwd;
        return psi;
    }

    private static IEnumerable<JsonObject> EventsNamed(ProtocolClient client, string name) =>
        client.Events.Where(e => e["event"]?.GetValue<string>() == name).Select(e => e["params"]!.AsObject());

    [Fact]
    public async Task NativeHostActivatesAndRunsCommandsOverProtocolV2()
    {
        using var temp = new TempDir("awa-go-proto-");
        temp.Write("go.mod", "module example.com/awademo\n\ngo 1.22\n");
        string mainPath = temp.Write("main.go", "package main\n\ntype Greeting struct {\n\tUserID int\n\tTitle  string\n}\n\nfunc main() {}\n");

        var appliedEdits = new ConcurrentQueue<JsonObject>();
        var process = Process.Start(HostStartInfo(temp.Path))!;
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginErrorReadLine();
        using var client = new ProtocolClient(process, (method, p) =>
        {
            switch (method)
            {
                case "applyWorkspaceEdit":
                    appliedEdits.Enqueue((JsonObject)p.DeepClone());
                    return new JsonObject { ["applied"] = true };
                case "registerLanguageServer":
                    return new JsonObject { ["registered"] = true };
                case "unregisterLanguageServer":
                    return new JsonObject { ["unregistered"] = true };
                case "openDocument":
                case "showTextDocument":
                    return new JsonObject { ["rejectionReason"] = "not supported by the test client" };
                default:
                    return new JsonObject();
            }
        });

        var init = await client.RequestAsync("initialize", new JsonObject
        {
            ["clientProtocolVersion"] = 2,
            ["generation"] = 7,
            ["extensionPaths"] = new JsonArray(FindExtensionDirectory()),
            ["workspaceFolders"] = new JsonArray(new JsonObject { ["uri"] = new Uri(temp.Path + "/").AbsoluteUri, ["name"] = "ws", ["index"] = 0 }),
            ["isWorkspaceTrusted"] = true,
            ["initialConfiguration"] = new JsonObject
            {
                ["workspace"] = new JsonObject { ["values"] = new JsonObject { ["awacode.go.structTags.defaultStyle"] = "kebab-case" } },
            },
        });
        Assert.Equal("native", init["hostKind"]!.GetValue<string>());
        Assert.Equal("selector", init["documentSync"]!.GetValue<string>());

        var activated = await client.RequestAsync("activate", new JsonObject { ["reason"] = "workspaceContains:**/go.mod" });
        Assert.True(activated["activated"]!.GetValue<bool>());
        Assert.Equal(GoExtensionCore.RegisteredCommands.Order(StringComparer.Ordinal),
            activated["registeredCommands"]!.AsArray().Select(c => c!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal(GoExtensionCore.RegisteredCommands.Count, EventsNamed(client, "commandRegistered").Count());
        Assert.Contains(EventsNamed(client, "debugTypesRegistered"), e => e["debugTypes"]!.AsArray().Any(t => t!.GetValue<string>() == "awa-delve"));
        Assert.Contains(EventsNamed(client, "languageFeatureRegistered"), e => e["kind"]!.GetValue<string>() == "codeLens");
        Assert.Contains(EventsNamed(client, "ui/treeViewRegister"), e => e["treeViewId"]!.GetValue<string>() == GoExplorerProvider.ViewId);
        Assert.Contains(EventsNamed(client, "ui/outputChannelUpdate"), e => e["kind"]!.GetValue<string>() == "register" && e["label"]!.GetValue<string>() == "AwA Go");
        var statusBar = EventsNamed(client, "ui/statusBarSet").ToList();
        Assert.Contains(statusBar, e => e["entryId"]!.GetValue<string>() == "awacode.go.module" && e["text"]!.GetValue<string>() == "Go 1.22 (awademo)" &&
            e["commandId"]!.GetValue<string>() == "awacode.go.inspectModule" && e["priority"]!.GetValue<double>() == 98);
        Assert.Contains(statusBar, e => e["entryId"]!.GetValue<string>() == "awacode.go.doctor" && e["text"]!.GetValue<string>() == "Go Doctor");

        // inspectModule: result shape + information message callback
        var inspect = (await client.ExecuteAsync("awacode.go.inspectModule"))["result"]!;
        Assert.True(inspect["ok"]!.GetValue<bool>());
        Assert.Equal("example.com/awademo", inspect["snapshot"]!["primaryModule"]!["modulePath"]!.GetValue<string>());
        Assert.Contains(client.Callbacks, c => c["method"]!.GetValue<string>() == "ui/showMessage" &&
            c["params"]!["message"]!.GetValue<string>() == "Go Module: example.com/awademo (go 1.22, 0 requires)");

        // addStructTags on a synced document + active editor; the full-document edit goes back as applyWorkspaceEdit.
        string uri = new Uri(mainPath).AbsoluteUri;
        await client.RequestAsync("syncDocumentsAndEditorsDelta", new JsonObject
        {
            ["addedDocuments"] = new JsonArray(new JsonObject
            {
                ["uri"] = uri,
                ["languageId"] = "go",
                ["versionId"] = 1,
                ["text"] = File.ReadAllText(mainPath),
                ["eol"] = "\n",
            }),
            ["addedEditors"] = new JsonArray(new JsonObject
            {
                ["id"] = "editor-1",
                ["documentUri"] = uri,
                ["selections"] = new JsonArray(new JsonObject
                {
                    ["selectionStartLineNumber"] = 4,
                    ["selectionStartColumn"] = 1,
                    ["positionLineNumber"] = 4,
                    ["positionColumn"] = 1,
                }),
            }),
            ["hasNewActiveEditor"] = true,
            ["newActiveEditor"] = "editor-1",
        });
        var tags = (await client.ExecuteAsync("awacode.go.addStructTags"))["result"]!;
        Assert.True(tags["changed"]!.GetValue<bool>());
        Assert.Equal(2, tags["updatedFields"]!.GetValue<int>());
        var edit = Assert.Single(appliedEdits);
        var textEdit = edit["textEdits"]![0]!;
        Assert.Equal(uri, textEdit["uri"]!.GetValue<string>());
        Assert.Contains("\tUserID int `json:\"user-id\"`", textEdit["text"]!.GetValue<string>()); // kebab-case from the synced configuration
        Assert.Equal(1, textEdit["range"]!["startLineNumber"]!.GetValue<int>());
        Assert.Equal(9, textEdit["range"]!["endLineNumber"]!.GetValue<int>());

        // generateLaunchJson writes the file even when the client refuses to open it.
        var launch = (await client.ExecuteAsync("awacode.go.generateLaunchJson"))["result"]!;
        Assert.True(launch["ok"]!.GetValue<bool>());
        Assert.True(File.Exists(Path.Join(temp.Path, ".vscode", "launch.json")));

        // doctor (real tool detection inside the native host)
        var doctor = (await client.ExecuteAsync("awacode.go.doctor"))["result"]!;
        Assert.Contains(doctor["health"]!.GetValue<string>(), (string[])["healthy", "degraded", "missing-go"]);
        Assert.Equal("example.com/awademo", doctor["workspace"]!["primaryModule"]!.GetValue<string>());

        await client.RequestAsync("shutdown", new JsonObject());
        Assert.True(process.WaitForExit(15_000), "awa-go did not exit after shutdown.");
        Assert.Equal(0, process.ExitCode);
        Assert.Contains(EventsNamed(client, "ui/statusBarDispose"), e => e["entryId"]!.GetValue<string>() == "awacode.go.module");
    }
}
