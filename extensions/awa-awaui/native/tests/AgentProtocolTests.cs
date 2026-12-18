using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using AwaUiStudio.Agent;

namespace AwaUiStudio.Tests;

public sealed class AgentProtocolTests
{
    private static readonly string Id = Guid.NewGuid().ToString("N");
    private static readonly string Run = Guid.NewGuid().ToString("N");

    [Fact]
    public void RequestIsCamelCaseJsonLikeTheCli()
    {
        using var doc = JsonDocument.Parse(new AgentRequest("verify", Target: ".title", Since: 7).ToUtf8());
        var root = doc.RootElement;
        Assert.Equal("verify", root.GetProperty("command").GetString());
        Assert.Equal(".title", root.GetProperty("target").GetString());
        Assert.Equal(7, root.GetProperty("since").GetInt32());
        Assert.False(root.GetProperty("screenshot").GetBoolean());

        using var status = JsonDocument.Parse(new AgentRequest("status").ToUtf8());
        Assert.False(status.RootElement.TryGetProperty("target", out _));
        Assert.Equal(-1, status.RootElement.GetProperty("since").GetInt32());
    }

    [Fact]
    public void ReplyParsesNodesStylesMetricsAndPng()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        string json = $$$"""
            {"revision":3,"frame":120,"pending":false,"truncated":true,
             "nodes":[{"ref":"e1","tag":"div","id":"root","classes":"p-4 flex","text":"Hi","component":"App","width":320.5,"height":200,"depth":0},
                      {"ref":"e2","parent":"e1","tag":"button","depth":1,"source":"App.awaui:3"}],
             "styles":{"font-size":"30px"},"inputEnabled":false,
             "metrics":{"lastFrame":{"frameId":120,"rendered":true,"totalMs":4.5,"buildMs":0.5,"styleMs":0.5,"layoutMs":1,"paintMs":2,"rasterMs":0.5},
                        "droppedFrames":2,"memory":{"managedBytes":1024,"elementCount":42,"componentCount":5,"displayListBytes":0}},
             "png":"{{{Convert.ToBase64String(png)}}}"}
            """;
        var reply = AgentReply.Parse(Encoding.UTF8.GetBytes(json));

        Assert.Equal(3, reply.Revision);
        Assert.Equal(120, reply.Frame);
        Assert.True(reply.Truncated);
        Assert.Equal(2, reply.Nodes.Count);
        Assert.Equal("div#root.p-4.flex \"Hi\" 320.5x200 App", reply.Nodes[0].Describe());
        Assert.Equal("e1", reply.Nodes[1].Parent);
        Assert.Equal("30px", reply.Styles["font-size"]);
        Assert.False(reply.InputEnabled);
        Assert.Equal(4.5, reply.Metrics!.LastFrame.TotalMs);
        Assert.Equal(2, reply.Metrics.DroppedFrames);
        Assert.Equal(42, reply.Metrics.Memory!.ElementCount);
        Assert.Equal(png, reply.Png);
    }

    [Fact]
    public void ErrorReplyKeepsCode()
    {
        var reply = AgentReply.Parse("""{"error":"Selector matched nothing.","errorCode":"no_match","revision":1}"""u8);
        Assert.Equal("Selector matched nothing.", reply.Error);
        Assert.Equal("no_match", reply.ErrorCode);
        Assert.Throws<JsonException>(() => AgentReply.Parse("[]"u8));
    }

    [Theory]
    [InlineData("""{"id":"ID","run":"RUN","pid":42,"project":"/abs/App/App.csproj"}""", true)]
    [InlineData("""{"id":"not-a-guid","run":"RUN","pid":42,"project":"/abs/App/App.csproj"}""", false)]
    [InlineData("""{"id":"ID","run":"RUN","pid":42,"project":"relative/App.csproj"}""", false)]
    [InlineData("""{"id":"ID","run":"RUN","pid":0,"project":"/abs/App/App.csproj"}""", false)]
    [InlineData("""{"id":"ID","pid":42,"project":"/abs/App/App.csproj"}""", false)]
    [InlineData("not json", false)]
    public void MarkerValidationMatchesTheCli(string json, bool valid)
    {
        if (OperatingSystem.IsWindows())
            json = json.Replace("/abs/", "C:/abs/", StringComparison.Ordinal);
        var window = AgentWindow.Parse(json.Replace("ID", Id, StringComparison.Ordinal).Replace("RUN", Run, StringComparison.Ordinal));
        Assert.Equal(valid, window is not null);
        if (window is not null)
        {
            Assert.Equal("awaui-" + Id, window.PipeName);
            Assert.Equal("App", window.ProjectName);
        }
    }
}

/// <summary>A real named-pipe server speaking the AwAUI agent protocol (one request per connection).</summary>
internal sealed class FakeAgentServer : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    private readonly Func<JsonElement, int, string> respond;

    public FakeAgentServer(Func<JsonElement, int, string> respond)
    {
        this.respond = respond;
        Window = new AgentWindow(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Environment.ProcessId,
            Path.Combine(Path.GetTempPath(), "FakeApp", "FakeApp.csproj"));
        loop = Task.Run(ServeAsync);
    }

    public AgentWindow Window { get; }

    public List<string> Requests { get; } = [];

    private async Task ServeAsync()
    {
        int count = 0;
        while (!stop.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(Window.PipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await server.WaitForConnectionAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            var header = new byte[4];
            await server.ReadExactlyAsync(header, stop.Token);
            var body = new byte[BitConverter.ToInt32(header)];
            await server.ReadExactlyAsync(body, stop.Token);
            string request = Encoding.UTF8.GetString(body);
            lock (Requests)
                Requests.Add(request);
            using var doc = JsonDocument.Parse(request);
            var reply = Encoding.UTF8.GetBytes(respond(doc.RootElement, count++));
            await server.WriteAsync(reply, stop.Token);
            await server.FlushAsync(stop.Token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        try
        {
            await loop;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
        }
        stop.Dispose();
    }
}

public sealed class AgentClientTests
{
    [Fact]
    public async Task RequestPollsWhilePendingOverTheNamedPipe()
    {
        await using var server = new FakeAgentServer((request, n) => n < 2
            ? """{"revision":4,"pending":true}"""
            : """{"revision":4,"frame":99,"pending":false}""");
        var client = new AgentClient(NamedPipeAgentTransport.Instance);

        var reply = await client.StatusAsync(server.Window, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Equal(99, reply.Frame);
        Assert.Equal(3, server.Requests.Count);
        Assert.All(server.Requests, r => Assert.Contains("\"command\":\"status\"", r, StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifySendsTheBaselineAndReportsTheNewRevision()
    {
        await using var server = new FakeAgentServer((request, n) =>
        {
            int since = request.GetProperty("since").GetInt32();
            // The window is pending until a hot reload produces a revision above the baseline.
            return n == 0 ? $$"""{"revision":{{since}},"pending":true}""" : $$"""{"revision":{{since + 1}},"frame":7}""";
        });
        var client = new AgentClient(NamedPipeAgentTransport.Instance);

        var result = await client.VerifyAsync(server.Window, 5, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.True(result.Verified, result.Error);
        Assert.Equal(6, result.Revision);
        Assert.Equal(7, result.Frame);
        Assert.Contains("\"since\":5", server.Requests[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifyTimesOutWithoutThrowing()
    {
        await using var server = new FakeAgentServer((_, _) => """{"revision":1,"pending":true}""");
        var client = new AgentClient(NamedPipeAgentTransport.Instance);

        var result = await client.VerifyAsync(server.Window, 1, TimeSpan.FromMilliseconds(600), CancellationToken.None);

        Assert.False(result.Verified);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task ErrorRepliesThrowAgentException()
    {
        await using var server = new FakeAgentServer((_, _) => """{"error":"Input is disabled.","errorCode":"input_disabled"}""");
        var client = new AgentClient(NamedPipeAgentTransport.Instance);

        var ex = await Assert.ThrowsAsync<AgentException>(() =>
            client.RequestAsync(server.Window, new AgentRequest("snapshot"), TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Equal("input_disabled", ex.Code);
    }

    [Fact]
    public async Task MissingWindowFailsFast()
    {
        var window = new AgentWindow(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), 1, Path.Combine(Path.GetTempPath(), "x.csproj"));
        if (!OperatingSystem.IsWindows())
            Assert.False(SessionDiscovery.IsPipeAvailable(window));
        var result = await new AgentClient(NamedPipeAgentTransport.Instance)
            .VerifyAsync(window, 0, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.False(result.Verified);
        Assert.Contains("pid 1", result.Error ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task PipeAvailabilityMatchesLiveNamedPipeServer()
    {
        await using var server = new FakeAgentServer((_, _) => """{"revision":1,"frame":1,"pending":false}""");
        // Wait until the server loop has bound its NamedPipeServerStream by doing one status round-trip.
        var reply = await new AgentClient(NamedPipeAgentTransport.Instance)
            .StatusAsync(server.Window, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(1, reply.Frame);
        Assert.True(SessionDiscovery.IsPipeAvailable(server.Window));
    }
}
