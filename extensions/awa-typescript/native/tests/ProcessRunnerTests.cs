using System.Diagnostics;

namespace AwaTypeScript.Tests;

/// <summary>Shell-free process launches: PATH resolution, timeouts and cancellation kill the whole tree.</summary>
public sealed class ProcessRunnerTests
{
    private static string Node => ToolPaths.SearchPath(ToolPaths.ExeNames("node")) ?? throw new InvalidOperationException("node is required");

    private const string SpawnGrandchild =
        "const c = require('child_process').spawn(process.execPath, ['-e', 'setTimeout(() => {}, 60000)'], { stdio: 'inherit' });" +
        "console.log('pids', process.pid, c.pid); setTimeout(() => {}, 60000);";

    private static bool IsAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static async Task<bool> EventuallyDeadAsync(int pid)
    {
        for (int i = 0; i < 50 && IsAlive(pid); i++)
            await Task.Delay(100, CancellationToken.None);
        return !IsAlive(pid);
    }

    [Fact]
    public async Task ResolvesBareNamesThroughPathAndCapturesOutput()
    {
        var result = await ProcessRunner.RunAsync("node", ["-e", "process.stdout.write('out'); process.stderr.write('err'); process.exit(3)"], null, TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal(3, result.ExitCode);
        Assert.Equal("out", result.Stdout);
        Assert.Equal("err", result.Stderr);
        Assert.False(result.TimedOut);
    }

    [Fact]
    public async Task StdinIsClosedForChildren()
    {
        // A child reading stdin must see EOF immediately (the extension's stdin carries the AwA.Code protocol).
        var result = await ProcessRunner.RunAsync(Node, ["-e", "let n = 0; process.stdin.on('data', d => n += d.length); process.stdin.on('end', () => console.log('eof', n));"], null, TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.True(result.Ok, result.Stderr);
        Assert.Equal("eof 0", result.Stdout.Trim());
    }

    [Fact]
    public async Task MissingAndRelativeExecutablesAreNotLaunched()
    {
        var missing = await ProcessRunner.RunAsync("definitely-not-a-real-tool-awa", [], null, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.False(missing.Ok);
        Assert.Equal(1, missing.ExitCode);
        Assert.Equal("spawnSync definitely-not-a-real-tool-awa ENOENT", missing.Stderr);

        Assert.Null(ToolPaths.ResolveExecutable("./node_modules/.bin/tsc"));
        Assert.Null(ToolPaths.ResolveExecutable("bin/node"));
        Assert.Null(ToolPaths.ResolveExecutable(""));

        using var dir = new TempDir("awa-ts-proc-");
        var badCwd = await ProcessRunner.RunAsync(Node, ["-v"], Path.Join(dir.Path, "missing"), TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.False(badCwd.Ok);
    }

    [Fact]
    public async Task OutputIsBounded()
    {
        var result = await ProcessRunner.RunAsync(Node, ["-e", "process.stdout.write('x'.repeat(3 * 1024 * 1024))"], null, TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(ProcessRunner.MaxOutputChars, result.Stdout.Length);
    }

    [Fact]
    public async Task TimeoutKillsTheWholeProcessTree()
    {
        var result = await ProcessRunner.RunAsync(Node, ["-e", SpawnGrandchild], null, TimeSpan.FromSeconds(2), CancellationToken.None);
        Assert.True(result.TimedOut);
        Assert.False(result.Ok);
        Assert.Equal(1, result.ExitCode);
        var pids = result.Stdout.Trim().Split(' ');
        Assert.Equal("pids", pids[0]);
        Assert.True(await EventuallyDeadAsync(int.Parse(pids[1], System.Globalization.CultureInfo.InvariantCulture)), "child survived");
        Assert.True(await EventuallyDeadAsync(int.Parse(pids[2], System.Globalization.CultureInfo.InvariantCulture)), "grandchild survived");
    }

    [Fact]
    public async Task CancellationKillsTheTreeAndThrows()
    {
        using var dir = new TempDir("awa-ts-cancel-");
        string pidFile = Path.Join(dir.Path, "pids.txt");
        string script = SpawnGrandchild.Replace("console.log('pids', process.pid, c.pid);",
            $"require('fs').writeFileSync({System.Text.Json.JsonSerializer.Serialize(pidFile, TestJsonContext.Default.String)}, process.pid + ' ' + c.pid);", StringComparison.Ordinal);
        using var cts = new CancellationTokenSource();
        var run = ProcessRunner.RunAsync(Node, ["-e", script], null, TimeSpan.FromSeconds(60), cts.Token);
        for (int i = 0; i < 100 && !File.Exists(pidFile); i++)
            await Task.Delay(100, CancellationToken.None);
        await Task.Delay(200, CancellationToken.None);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        var pids = File.ReadAllText(pidFile).Split(' ').Select(static p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.True(await EventuallyDeadAsync(pids[0]), "child survived");
        Assert.True(await EventuallyDeadAsync(pids[1]), "grandchild survived");
    }

    [Theory]
    [InlineData("test&calc", true)]
    [InlineData("test|calc", true)]
    [InlineData("test<in", true)]
    [InlineData("test>out", true)]
    [InlineData("test^x", true)]
    [InlineData("%PATH%", true)]
    [InlineData("!VAR!", true)]
    [InlineData("line1\nline2", true)]
    [InlineData("line1\rline2", true)]
    [InlineData("normal-test_name.spec", false)]
    public void WindowsBatchMetacharactersAreRejectedForCmdAndBat(string arg, bool shouldReject)
    {
        string? cmdErr = ProcessRunner.ValidateBatchInvocation(@"C:\tools\npm.cmd", ["run", arg], isWindows: true);
        string? batErr = ProcessRunner.ValidateBatchInvocation(@"C:\tools\tool.bat", [arg], isWindows: true);
        string? exeErr = ProcessRunner.ValidateBatchInvocation(@"C:\tools\node.exe", [arg], isWindows: true);
        string? unixErr = ProcessRunner.ValidateBatchInvocation("/usr/bin/npm.cmd", [arg], isWindows: false);

        Assert.Equal(shouldReject, cmdErr is not null);
        Assert.Equal(shouldReject, batErr is not null);
        Assert.Null(exeErr);
        Assert.Null(unixErr);
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class TestJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
