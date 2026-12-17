using System.Text.Json;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>Reads a tool call's JSON arguments. A missing property and a JSON null both read as "not given".</summary>
public readonly struct Args(JsonElement root)
{
    public static Args Parse(string json)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return new Args(doc.RootElement.Clone());
    }

    private bool TryGet(string name, out JsonElement value)
    {
        value = default;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null;
    }

    public bool Has(string name) => TryGet(name, out _);
    public string? Str(string name) => TryGet(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    public double? Num(string name) => TryGet(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    public bool? Bool(string name) => TryGet(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    public string[] Strings(string name) =>
        TryGet(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(e => e.ToString()).ToArray() : [];

    /// <summary>Trimmed text, or null when empty.</summary>
    public string? Blank(string name) => Str(name) is { } s && s.Trim() is { Length: > 0 } t ? t : null;
}
