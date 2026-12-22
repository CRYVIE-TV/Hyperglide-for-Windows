using System.Text.Json;
namespace Hyperglide.Commands;

/// <summary>Reading JSON written by another program: null instead of an exception for whatever isn't there.</summary>
internal static class JsonRead
{
    public static JsonElement? ParseObject(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }
    public static JsonElement? Get(this JsonElement? e, string name) => e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;
    public static JsonElement? Get(this JsonElement e, string name) => ((JsonElement?)e).Get(name);
    public static JsonElement? AsObject(this JsonElement? e) => e is { ValueKind: JsonValueKind.Object } ? e : null;
    public static bool IsNullOrMissing(this JsonElement? e) => e is null or { ValueKind: JsonValueKind.Null };
    public static string? Text(this JsonElement? e) => e is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;
    public static string? NonEmpty(this JsonElement? e, string name) => e.Get(name).Text() is { Length: > 0 } s ? s : null;
    public static int? Int(this JsonElement? e, string name) => e.Get(name) is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out int i) ? i : null;
    public static bool? Bool(this JsonElement? e) => e?.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
    public static List<JsonElement>? List(this JsonElement? e) => e is { ValueKind: JsonValueKind.Array } a ? [.. a.EnumerateArray()] : null;
    public static IEnumerable<string> Keys(this JsonElement? e) => e.AsObject() is { } o ? o.EnumerateObject().Select(p => p.Name) : [];
}
