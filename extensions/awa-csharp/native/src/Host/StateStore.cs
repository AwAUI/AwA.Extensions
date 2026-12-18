using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>
/// Key/value persistence used by the workspace model and commands (the <c>Memento</c> subset the TS code uses).
/// Production code wraps <see cref="Memento"/>; tests use <see cref="InMemoryStateStore"/>.
/// </summary>
public interface IStateStore
{
    JsonNode? Get(string key);

    Task UpdateAsync(string key, JsonNode? value);

    string? GetString(string key) => Get(key) is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String ? v.ToString() : null;
}

public sealed class MementoStateStore(Memento memento) : IStateStore
{
    public JsonNode? Get(string key) => memento.Get(key);

    public Task UpdateAsync(string key, JsonNode? value) => memento.UpdateAsync(key, value);
}

public sealed class InMemoryStateStore : IStateStore
{
    private readonly Dictionary<string, JsonNode?> values = new(StringComparer.Ordinal);

    public JsonNode? Get(string key) => values.TryGetValue(key, out var v) ? v?.DeepClone() : null;

    public Task UpdateAsync(string key, JsonNode? value)
    {
        if (value is null) values.Remove(key);
        else values[key] = value.DeepClone();
        return Task.CompletedTask;
    }
}
