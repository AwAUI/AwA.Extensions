using System.Text.Json.Nodes;

namespace AwaTypeScript.Tests;

/// <summary>
/// Fixtures/node-parity.json was produced by running the former TypeScript modules (src/refactor, src/workspace,
/// src/testing, src/server) under Node with the inputs it records; the C# port must reproduce every output.
/// </summary>
internal static class Parity
{
    public static readonly JsonNode Fixture =
        JsonNode.Parse(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "Fixtures", "node-parity.json")))!;

    public static JsonArray Array(string name) => Fixture[name]!.AsArray();

    public static void AssertJson(JsonNode? expected, JsonNode? actual, string? context = null) =>
        Assert.True(JsonNode.DeepEquals(expected, actual),
            $"{context}\nExpected:\n{expected?.ToJsonString()}\nActual:\n{actual?.ToJsonString()}");

    public static string Str(JsonNode? node) => node!.GetValue<string>();
}
