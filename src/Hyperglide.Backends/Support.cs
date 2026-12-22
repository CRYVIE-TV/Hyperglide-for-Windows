using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Hyperglide.Backends;

internal static class ModuleSetup
{
#pragma warning disable CA2255 // A library's strings must be there before anything here is used.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Register() => L10n.Register(typeof(ModuleSetup).Assembly);
}

/// <summary>Diagnostics that never carry keys, addresses, account names or content. The app may subscribe and write a file.</summary>
public static class BackendLog
{
    public static event Action<string>? Written;
    internal static void Info(string text)
    {
        Debug.WriteLine("[backends] " + text);
        Written?.Invoke(text);
    }
}

/// <summary>The UI thread a session belongs to: the SynchronizationContext current at construction. Without one (console
/// tools), work posted here runs in order on the thread pool, one at a time.</summary>
internal sealed class UiContext
{
    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    private readonly Lock gate = new();
    private Task tail = Task.CompletedTask;

    public void Post(Action action)
    {
        if (context is not null) { context.Post(static a => ((Action)a!)(), action); return; }
        lock (gate) tail = tail.ContinueWith(_ => action(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    public Task InvokeAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    public void PostAfter(TimeSpan delay, CancellationToken cancel, Action action) =>
        _ = Task.Delay(delay, cancel).ContinueWith(t => { if (t.IsCompletedSuccessfully) Post(() => { if (!cancel.IsCancellationRequested) action(); }); }, TaskScheduler.Default);
}

/// <summary>Reading of untrusted JSON: a missing member, a wrong type or a broken string is just null.</summary>
internal static class Json
{
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static JsonElement? Parse(string text)
    {
        try { using var d = JsonDocument.Parse(text); return d.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }
    public static JsonElement? Parse(ReadOnlyMemory<byte> utf8)
    {
        try { using var d = JsonDocument.Parse(utf8); return d.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }
    public static JsonElement? ParseObject(string text) => Parse(text).AsObject();

    public static JsonElement? AsObject(this JsonElement? e) => e is { ValueKind: JsonValueKind.Object } ? e : null;
    /// <summary>The member, JSON null included; null when absent.</summary>
    public static JsonElement? Get(this JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;
    public static JsonElement? Get(this JsonElement e, string name) => ((JsonElement?)e).Get(name);
    public static JsonElement? Obj(this JsonElement? e, string name) => e.Get(name).AsObject();
    public static bool IsNullOrMissing(this JsonElement? e) => e is null or { ValueKind: JsonValueKind.Null };
    public static string? Text(this JsonElement? e)
    {
        if (e is not { ValueKind: JsonValueKind.String } s) return null;
        try { return s.GetString(); } catch (InvalidOperationException) { return null; } // An unpaired surrogate.
    }
    public static string? Str(this JsonElement? e, string name) => e.Get(name).Text();
    public static string? NonEmpty(this JsonElement? e, string name) => e.Str(name) is { Length: > 0 } s ? s : null;
    public static int? Int(this JsonElement? e)
    {
        if (e is not { ValueKind: JsonValueKind.Number } n) return null;
        return n.TryGetInt32(out var i) ? i : n.TryGetDouble(out var d) && double.IsFinite(d) ? (int)Math.Clamp(d, int.MinValue, int.MaxValue) : null;
    }
    public static int? Int(this JsonElement? e, string name) => e.Get(name).Int();
    public static double? Double(this JsonElement? e, string name) => e.Get(name) is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out var d) ? d : null;
    public static bool? Bool(this JsonElement? e) => e?.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
    public static bool? Bool(this JsonElement? e, string name) => e.Get(name).Bool();
    /// <summary>Null when it isn't an array.</summary>
    public static List<JsonElement?>? List(this JsonElement? e) =>
        e is { ValueKind: JsonValueKind.Array } a ? [.. a.EnumerateArray().Select(x => (JsonElement?)x)] : null;
    public static IEnumerable<string> Keys(this JsonElement? e) => e.AsObject() is { } o ? o.EnumerateObject().Select(p => p.Name) : [];

    public static string Line(JsonNode node) => node.ToJsonString(Relaxed);
    public static byte[] Bytes(JsonNode node) => Encoding.UTF8.GetBytes(Line(node));
    public static JsonArray Array(IEnumerable<JsonNode?> items) => new([.. items]);
}

/// <summary>Splits a byte stream into lines (LF or CRLF), each decoded as UTF-8 only once complete. Every byte is scanned
/// once, so a line of several megabytes in many small reads costs linear time.</summary>
internal sealed class LineSplitter(bool keepEmpty, int maxLineBytes = int.MaxValue)
{
    private byte[] pending = new byte[4096];
    private int count;

    public List<string> Push(ReadOnlySpan<byte> chunk)
    {
        List<string> lines = [];
        while (chunk.IndexOf((byte)'\n') is var at && at >= 0)
        {
            Append(chunk[..at]);
            if (Take() is { } line) lines.Add(line);
            chunk = chunk[(at + 1)..];
        }
        Append(chunk);
        return lines;
    }

    /// <summary>The unterminated remainder at the end of the stream, if any.</summary>
    public string? Finish() => count == 0 ? null : Take();

    private void Append(ReadOnlySpan<byte> bytes)
    {
        if (count + bytes.Length > maxLineBytes) { count = 0; throw new InvalidDataException("line too long"); }
        if (count + bytes.Length > pending.Length) System.Array.Resize(ref pending, Math.Max(pending.Length * 2, count + bytes.Length));
        bytes.CopyTo(pending.AsSpan(count));
        count += bytes.Length;
    }

    private string? Take()
    {
        int end = count > 0 && pending[count - 1] == '\r' ? count - 1 : count;
        var line = end == 0 && !keepEmpty ? null : Encoding.UTF8.GetString(pending, 0, end);
        count = 0;
        if (pending.Length > 1 << 20) pending = new byte[4096];
        return line;
    }
}
