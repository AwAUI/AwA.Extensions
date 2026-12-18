using AwaPython;

namespace AwaPython.Tests;

/// <summary>In-memory <see cref="IPythonRuntime"/> (the mock host of the old Node tests).</summary>
internal sealed class FakeRuntime : IPythonRuntime
{
    public PythonExtensionSettings Settings { get; set; } = new();
    public List<string> Roots { get; } = [];
    public IStateStore WorkspaceStore { get; } = new InMemoryStateStore();
    public string? ActiveEditorFileName { get; set; }
    public List<string> Logs { get; } = [];

    public PythonExtensionSettings GetSettings() => Settings;

    public IReadOnlyList<string> GetWorkspaceRoots() => Roots;

    public void Log(string message) => Logs.Add(message);
}

/// <summary>A temporary directory removed on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir(string prefix)
    {
        Path = Directory.CreateTempSubdirectory(prefix).FullName;
    }

    public string Path { get; }

    public string Write(string relativePath, string content)
    {
        string full = System.IO.Path.Join(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

internal static class Lines
{
    public static string Join(params string[] lines) => string.Join('\n', lines);
}
