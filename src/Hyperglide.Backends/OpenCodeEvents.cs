using System.Text.Json;
namespace Hyperglide.Backends;

/// <summary>What one server event means for the turn being run.</summary>
internal abstract record OpenCodeSignal
{
    /// <summary>Visible reply text, never the model's reasoning.</summary>
    public sealed record Text(string Value) : OpenCodeSignal;
    /// <summary>The assistant message finished; Finish is OpenCode's reason ("stop", "length"…).</summary>
    public sealed record Usage(int? Input, int? Output, int? CacheRead, string? Finish) : OpenCodeSignal;
    public sealed record Busy : OpenCodeSignal;
    /// <summary>The turn is over.</summary>
    public sealed record Idle : OpenCodeSignal;
    public sealed record Failed(string Message) : OpenCodeSignal;
    /// <summary>OpenCode is retrying a failed request. We give up instead: it would retry for minutes while the user waits.</summary>
    public sealed record Retrying(string Message) : OpenCodeSignal;
    /// <summary>The model called a tool and OpenCode asks whether it may run. Until someone answers, it doesn't.</summary>
    public sealed record PermissionAsked(string RequestID, string Permission) : OpenCodeSignal;
}

/// <summary>Reads the events of GET /event for one session. Reply text comes from text parts of assistant messages only: the user's own
/// message and the model's reasoning arrive through the same events.</summary>
internal sealed class OpenCodeTurnReader(string sessionID)
{
    private readonly HashSet<string> assistantMessages = [], userMessages = [], reportedUsage = [];
    private readonly Dictionary<string, string> partTypes = [], partMessages = [];
    /// <summary>Characters of each text part already reported.</summary>
    private readonly Dictionary<string, int> emitted = [];
    /// <summary>Deltas for a part not announced yet, reported once it turns out to be reply text.</summary>
    private readonly Dictionary<string, List<string>> pending = [];
    public string SessionID => sessionID;

    /// <summary>The JSON of one "data: {...}" line; null for anything else.</summary>
    public static JsonElement? Parse(string line) => line.Trim() is var t && t.StartsWith("data:", StringComparison.Ordinal) ? Json.ParseObject(t[5..]) : null;

    public List<OpenCodeSignal> Read(string line) => Parse(line) is { } e ? Read(e) : [];

    public List<OpenCodeSignal> Read(JsonElement e)
    {
        if (e.Get("type").Text() is not { } type || e.Get("properties").AsObject() is not { } p) return [];
        JsonElement? properties = p;
        if ((properties.Str("sessionID") ?? properties.Get("info").Str("sessionID") ?? properties.Get("part").Str("sessionID")) != sessionID) return [];
        switch (type)
        {
            case "message.updated": return MessageUpdated(properties.Get("info"));
            case "message.part.updated": return PartUpdated(properties.Get("part"));
            case "message.part.delta":
                if ((properties.Str("field") ?? "text") != "text" || properties.Str("partID") is not { } part || properties.Str("messageID") is not { } message
                    || properties.NonEmpty("delta") is not { } delta) return [];
                if (!partTypes.TryGetValue(part, out var kind))
                {
                    if (!pending.TryGetValue(part, out var waiting)) pending[part] = waiting = [];
                    waiting.Add(delta);
                    return [];
                }
                if (kind != "text" || !IsAssistant(message)) return [];
                emitted[part] = emitted.GetValueOrDefault(part) + delta.Length;
                return [new OpenCodeSignal.Text(delta)];
            case "session.status":
                var status = properties.Get("status");
                return status.Str("type") switch
                {
                    "busy" => [new OpenCodeSignal.Busy()],
                    "idle" => [new OpenCodeSignal.Idle()],
                    "retry" => [new OpenCodeSignal.Retrying(status.Str("message") ?? "")],
                    _ => [],
                };
            case "session.idle": return [new OpenCodeSignal.Idle()];
            case "permission.asked" or "permission.v2.asked":
                return properties.NonEmpty("id") is { } id ? [new OpenCodeSignal.PermissionAsked(id, properties.Str("permission") ?? properties.Str("action") ?? "a tool")] : [];
            case "session.error":
                var error = properties.Get("error");
                return error.Str("name") == "MessageAbortedError" ? [] : [new OpenCodeSignal.Failed(MessageOf(error))];
            default: return [];
        }
    }

    /// <summary>A part of a message whose role isn't known yet counts as the reply unless it is the user's.</summary>
    private bool IsAssistant(string messageID) => assistantMessages.Contains(messageID) || !userMessages.Contains(messageID);

    private List<OpenCodeSignal> MessageUpdated(JsonElement? info)
    {
        if (info.Str("id") is not { } id) return [];
        var role = info.Str("role");
        if (role == "user") userMessages.Add(id);
        if (role != "assistant") return [];
        assistantMessages.Add(id);
        List<OpenCodeSignal> signals = [];
        if (info.Obj("error") is { } e && ((JsonElement?)e).Str("name") != "MessageAbortedError") signals.Add(new OpenCodeSignal.Failed(MessageOf(e)));
        if (info.Get("time").Get("completed") is not null && reportedUsage.Add(id))
        {
            var tokens = info.Get("tokens");
            signals.Add(new OpenCodeSignal.Usage(tokens.Int("input"), tokens.Int("output"), tokens.Get("cache").Int("read"), info.Str("finish")));
        }
        return signals;
    }

    private List<OpenCodeSignal> PartUpdated(JsonElement? part)
    {
        if (part.Str("id") is not { } id || part.Str("type") is not { } type) return [];
        var message = part.Str("messageID") ?? partMessages.GetValueOrDefault(id) ?? "";
        (partTypes[id], partMessages[id]) = (type, message);
        pending.Remove(id, out var waiting);
        if (type != "text" || !IsAssistant(message)) return [];
        List<OpenCodeSignal> signals = [.. (waiting ?? []).Select(t => new OpenCodeSignal.Text(t))];
        int done = emitted.GetValueOrDefault(id) + (waiting?.Sum(t => t.Length) ?? 0);
        // A provider that doesn't stream sends the text whole: report what the deltas haven't.
        if (part.Str("text") is { } full && full.Length > done)
        {
            signals.Add(new OpenCodeSignal.Text(full[done..]));
            done = full.Length;
        }
        emitted[id] = done;
        return signals;
    }

    internal static string MessageOf(JsonElement? error) => error.Get("data").Str("message")?.Trim() is { Length: > 0 } m ? m : error.NonEmpty("name") ?? "";
}
