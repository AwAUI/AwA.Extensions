using System.Text.Json;
using System.Text.Json.Nodes;
using AwaUiStudio.Features;
using AwaUiStudio.Preview;
using AwaUiStudio.Tools;

namespace AwaUiStudio.Tests;

public sealed class PreviewAndHotReloadTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("awaui-studio-preview-");

    [Fact]
    public void BuildPreviewHtmlContainsInteractiveControlsAndEscapesTitle()
    {
        string html = PreviewFeature.BuildPreviewHtml("App<script>.awaui");
        Assert.Contains("acquireVsCodeApi()", html);
        Assert.Contains("App&lt;script&gt;.awaui", html);
        Assert.DoesNotContain("App<script>.awaui", html);
        Assert.Contains("viewportSelect", html);
        Assert.Contains("zoomSelect", html);
        Assert.Contains("value=\"fit\"", html);
        Assert.Contains("themeBtn", html);
        Assert.DoesNotContain("liveBtn", html);
        Assert.Contains("pinBtn", html);
        Assert.Contains("safeBtn", html);
        Assert.Contains("trySafeBtn", html);
        Assert.Contains("refreshBtn", html);
        Assert.Contains("v.id ?? v.Id", html);
        Assert.Contains("msg.width / scale", html);
        Assert.Contains("msg.height / scale", html);
        Assert.Contains("moveInFlight", html);
        Assert.Contains("mousedown", html);
        Assert.Contains("mouseup", html);
        Assert.Contains("mouseleave", html);
        Assert.Contains("compositionend", html);
        Assert.Contains("ResizeObserver", html);
        Assert.Contains("MutationObserver", html);
        Assert.Contains("data:image/png;base64,", html);
    }

    [Fact]
    public void MatchesPreviewSessionCoversSameFileSiblingAwauiAndProjectCss()
    {
        string projDir = Path.Combine(temp.FullName, "DemoApp");
        string pagesDir = Path.Combine(projDir, "Pages");
        string stylesDir = Path.Combine(projDir, "Styles");
        string otherProjDir = Path.Combine(temp.FullName, "OtherApp");
        Directory.CreateDirectory(pagesDir);
        Directory.CreateDirectory(stylesDir);
        Directory.CreateDirectory(otherProjDir);
        File.WriteAllText(Path.Combine(projDir, "DemoApp.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(otherProjDir, "OtherApp.csproj"), "<Project />");

        string appFile = Path.Combine(projDir, "App.awaui");
        string childFile = Path.Combine(pagesDir, "Card.awaui");
        string cssFile = Path.Combine(stylesDir, "theme.css");
        string unrelatedFile = Path.Combine(otherProjDir, "Other.awaui");

        var state = new PreviewFeature.PreviewSessionState(appFile, "s1", appFile, new Uri(appFile).AbsoluteUri, panel: null!);

        Assert.True(PreviewFeature.MatchesPreviewSession(state, appFile, isAwaui: true, isCss: false));
        Assert.True(PreviewFeature.MatchesPreviewSession(state, childFile, isAwaui: true, isCss: false));
        Assert.True(PreviewFeature.MatchesPreviewSession(state, cssFile, isAwaui: false, isCss: true));
        Assert.False(PreviewFeature.MatchesPreviewSession(state, unrelatedFile, isAwaui: true, isCss: false));
    }

    [Fact]
    public void CoalescedEditQueueKeepsLatestEditAndEndsCleanly()
    {
        var state = new PreviewFeature.PreviewSessionState("k", "s", "/tmp/App.awaui", "file:///tmp/App.awaui", panel: null!);
        long gen = state.TargetGeneration;

        Assert.True(state.TryBeginOrQueueEdit("file:///tmp/App.awaui", "v1", gen));
        Assert.False(state.TryBeginOrQueueEdit("file:///tmp/App.awaui", "v2", gen));
        Assert.False(state.TryBeginOrQueueEdit("file:///tmp/App.awaui", "v3", gen));

        Assert.True(state.TryTakeNextQueuedEditOrEnd(out string uri, out string text, out long outGen));
        Assert.Equal("file:///tmp/App.awaui", uri);
        Assert.Equal("v3", text);
        Assert.Equal(gen, outGen);

        Assert.False(state.TryTakeNextQueuedEditOrEnd(out _, out _, out _));
        // Retargeting advances TargetGeneration and clears any queued edit.
        Assert.True(state.TryBeginOrQueueEdit("file:///tmp/App.awaui", "stale", gen));
        state.ClearQueuedEdit();
        state.UpdateTarget("/tmp/Other.awaui", "file:///tmp/Other.awaui");
        Assert.True(state.TargetGeneration > gen);
        Assert.False(state.TryTakeNextQueuedEditOrEnd(out _, out _, out _));

        // After draining completes, a subsequent edit starts a fresh drain cycle with the new generation.
        long newGen = state.TargetGeneration;
        Assert.True(state.TryBeginOrQueueEdit("file:///tmp/Other.awaui", "v4", newGen));
        Assert.True(state.TryTakeNextQueuedEditOrEnd(out _, out string v4, out long v4Gen));
        Assert.Equal("v4", v4);
        Assert.Equal(newGen, v4Gen);
        Assert.False(state.TryTakeNextQueuedEditOrEnd(out _, out _, out _));
    }

    [Fact]
    public void MatchesPreviewSessionSidecarCssRequiresDotSeparator()
    {
        string dirA = Path.Combine(temp.FullName, "DirA");
        Directory.CreateDirectory(dirA);
        string appFile = Path.Combine(dirA, "App.awaui");
        string sidecarCss = Path.Combine(dirA, "App.awaui.css");
        var state = new PreviewFeature.PreviewSessionState(appFile, "s1", appFile, new Uri(appFile).AbsoluteUri, panel: null!);

        Assert.True(PreviewFeature.MatchesPreviewSession(state, sidecarCss, isAwaui: false, isCss: true));
        Assert.False(PreviewFeature.MatchesPreviewSession(state, Path.Combine(temp.FullName, "App.awaui2.awaui"), isAwaui: true, isCss: false));
    }

    [Fact]
    public async Task ScheduleDebounceInvokesLatestCallbackInsteadOfStaleFirstCallback()
    {
        var gate = new Lock();
        var state = new PreviewFeature.PreviewSessionState("k", "s", "/tmp/App.awaui", "file:///tmp/App.awaui", panel: null!);
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        state.ScheduleDebounce(gate, TimeSpan.FromMilliseconds(40), () => tcs.TrySetResult("first-stale"));
        state.ScheduleDebounce(gate, TimeSpan.FromMilliseconds(40), () => tcs.TrySetResult("second-stale"));
        state.ScheduleDebounce(gate, TimeSpan.FromMilliseconds(40), () => tcs.TrySetResult("latest-value"));

        string fired = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("latest-value", fired);
    }

    [Fact]
    public void PreviewRenderSequenceRejectsStaleOutOfOrderFrames()
    {
        var state = new PreviewFeature.PreviewSessionState("k", "s", "/tmp/App.awaui", "file:///tmp/App.awaui", panel: null!);
        long s1 = state.NextRenderSequence();
        long s2 = state.NextRenderSequence();
        long s3 = state.NextRenderSequence();

        Assert.True(state.TryAcceptRenderSequence(s2));
        Assert.False(state.TryAcceptRenderSequence(s1)); // older than s2
        Assert.True(state.TryAcceptRenderSequence(s3));
        Assert.False(state.TryAcceptRenderSequence(s2)); // older than s3
    }

    [Fact]
    public void MergeStartupHooksAppendsAndDeduplicates()
    {
        string hook = Path.Combine(temp.FullName, "AwAUI.HotReload.Agent.dll");
        string other = Path.Combine(temp.FullName, "Other.Hook.dll");

        Assert.Equal(hook, HotReloadFeature.MergeStartupHooks(null, hook));
        string merged = HotReloadFeature.MergeStartupHooks(other, hook);
        Assert.Equal(other + Path.PathSeparator + hook, merged);
        Assert.Equal(merged, HotReloadFeature.MergeStartupHooks(merged, hook));
    }

    [Fact]
    public void FindWorkspaceAwauiFilesSkipsBuildDirectories()
    {
        string app = Path.Combine(temp.FullName, "src", "App.awaui");
        string page = Path.Combine(temp.FullName, "src", "Pages", "Home.awaui");
        string ignoredObj = Path.Combine(temp.FullName, "obj", "Generated.awaui");
        string ignoredBin = Path.Combine(temp.FullName, "bin", "Out.awaui");
        Directory.CreateDirectory(Path.GetDirectoryName(app)!);
        Directory.CreateDirectory(Path.GetDirectoryName(page)!);
        Directory.CreateDirectory(Path.GetDirectoryName(ignoredObj)!);
        Directory.CreateDirectory(Path.GetDirectoryName(ignoredBin)!);
        File.WriteAllText(app, "<div>App</div>");
        File.WriteAllText(page, "<div>Home</div>");
        File.WriteAllText(ignoredObj, "<div>Obj</div>");
        File.WriteAllText(ignoredBin, "<div>Bin</div>");

        var found = PreviewFeature.FindWorkspaceAwauiFiles([temp.FullName], CancellationToken.None);
        Assert.Equal([app, page], found);
    }

    [Fact]
    public async Task StudioLspClientRendersLivePreviewFrameAndStartsHotReloadHub()
    {
        string? serverDll = FindStagedServerDll();
        if (serverDll is null)
            return;

        string? dotnet = ToolResolver.FindDotnet(null, ToolEnvironment.Default);
        Assert.NotNull(dotnet);

        string awauiFile = Path.Combine(temp.FullName, "Counter.awaui");
        string source = """
            <div class="p-4">
              <text>Hello Live Preview</text>
              <Button>Click</Button>
            </div>
            """;
        File.WriteAllText(awauiFile, source);
        string uri = new Uri(awauiFile).AbsoluteUri;

        var logs = new List<string>();
        await using var client = new StudioLspClient(
            () => new LanguageServerLaunch(dotnet!, [serverDll], serverDll, LanguageServerSource.Bundled),
            () => temp.FullName,
            msg => { lock (logs) logs.Add(msg); });

        // 1. Verify Fast Hot Reload hub starts and resolves AwAUI.HotReload.Agent.dll.
        var hr = await client.RequestAsync("awaui/hotReload/start", new JsonObject());
        Assert.Equal(JsonValueKind.Object, hr.ValueKind);
        string? endpoint = hr.TryGetProperty("endpoint", out var ep) ? ep.GetString() : null;
        string? hookPath = hr.TryGetProperty("startupHookPath", out var hp) ? hp.GetString() : null;
        Assert.False(string.IsNullOrWhiteSpace(endpoint), $"Expected hotReload endpoint. Raw: {hr.GetRawText()}");
        Assert.StartsWith("ws://127.0.0.1:", endpoint);
        Assert.False(string.IsNullOrWhiteSpace(hookPath), $"Expected startupHookPath. Raw: {hr.GetRawText()}");
        Assert.True(File.Exists(hookPath), $"Expected startup hook to exist at {hookPath}");

        // 2. Verify Live Preview renders an actual PNG frame via AwAUI.PreviewWorker.
        string sessionId = Guid.NewGuid().ToString("N");
        var openReply = await client.RequestAsync("awaui/preview/open", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["uri"] = uri,
            ["text"] = source,
            ["disableProjectCode"] = true,
        });
        Assert.Equal(JsonValueKind.Object, openReply.ValueKind);
        string? replyType = openReply.TryGetProperty("type", out var t) ? t.GetString() : null;
        Assert.Equal("frame", replyType);
        string? pngBase64 = openReply.TryGetProperty("pngBase64", out var png) ? png.GetString() : null;
        Assert.False(string.IsNullOrWhiteSpace(pngBase64), $"Expected rendered PNG frame. Raw: {openReply.GetRawText()}");
        byte[] pngBytes = Convert.FromBase64String(pngBase64!);
        Assert.True(pngBytes.Length > 64);
        // PNG magic header: 89 50 4E 47
        Assert.Equal(0x89, pngBytes[0]);
        Assert.Equal(0x50, pngBytes[1]);
        Assert.Equal(0x4E, pngBytes[2]);
        Assert.Equal(0x47, pngBytes[3]);

        // 3. Verify live update re-renders without error and close succeeds cleanly.
        var updateReply = await client.RequestAsync("awaui/preview/update", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["uri"] = uri,
            ["text"] = "<div class=\"p-4\"><text>Updated Live Preview</text></div>",
        });
        Assert.Equal("frame", updateReply.TryGetProperty("type", out var ut) ? ut.GetString() : null);

        await client.RequestAsync("awaui/preview/close", new JsonObject { ["sessionId"] = sessionId });
    }

    private static string? FindStagedServerDll()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "extensions", "awa-awaui", "server", "awaui-lsp.dll");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    public void Dispose() => temp.Delete(recursive: true);
}
