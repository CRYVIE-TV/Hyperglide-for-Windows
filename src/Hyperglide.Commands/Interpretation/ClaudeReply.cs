using System.Text.Json;
namespace Hyperglide.Commands;

/// <summary>Checks every line one Claude Code process writes for a single turn, up to its end. A second end, late text, a tool, an
/// unreadable line or a contradictory stop reason make it a failure, also when the text looks right.</summary>
internal sealed class ClaudeReply
{
    private int inits, starts, stops, assistants, results, textBlocks;
    private int? openIndex;
    private string? openType, streamed, assistant, result, resultStop, terminal;
    private string subtype = "";
    private bool streamSeen, isError;
    private readonly List<string> stopReasons = [], assistantStops = [];
    private ShelfInterpretationFailure? failure;

    public void Fail(ShelfInterpretationFailure reason) => failure ??= reason;

    private sealed class Rejected(ShelfInterpretationFailure reason) : Exception { public ShelfInterpretationFailure Reason => reason; }
    private static Rejected Wrong => new(ShelfInterpretationFailure.Failed);
    private static Rejected Cut => new(ShelfInterpretationFailure.CutOff);

    /// <summary>A missing or null value is null; a value of another type is an error.</summary>
    private static string? Optional(JsonElement? e, string name) => e.Get(name) is var v && v.IsNullOrMissing() ? null : v is { ValueKind: JsonValueKind.String } s ? s.GetString() : throw Wrong;
    private static string Required(JsonElement? e, string name) => Optional(e, name) ?? throw Wrong;

    /// <summary>A line of a process that wasn't asked anything yet. False: it can't be used any more.</summary>
    public bool Idle(string line)
    {
        if (JsonRead.ParseObject(line) is not { } o) return false;
        try
        {
            return o.Get("type").Text() switch { "system" => Optional(o, "subtype") != "init" || ++inits == 1, "rate_limit_event" => true, _ => false };
        }
        catch (Rejected) { return false; }
    }

    /// <summary>True: nothing useful can follow, so the input is closed.</summary>
    public bool Take(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return false;
        try
        {
            if (JsonRead.ParseObject(line) is not { } o || o.Get("type").Text() is not { } type) throw Wrong;
            if (results > 0) throw Cut;
            switch (type)
            {
                case "system":
                    if (Optional(o, "subtype") == "init" && (++inits > 1 || streamSeen || assistants > 0)) throw Wrong;
                    return false;
                case "rate_limit_event": return false;
                case "stream_event":
                    streamSeen = true;
                    Stream(o.Get("event"));
                    return false;
                case "assistant": Assistant(o.Get("message").AsObject() ?? throw Wrong); return false;
                case "result": Result(o); return true;
                default: throw Wrong;
            }
        }
        catch (Rejected r)
        {
            Fail(r.Reason);
            return true;
        }
    }

    private void Stream(JsonElement? e)
    {
        var type = Required(e, "type");
        if (type != "message_start" && starts == 0 && type != "ping") throw Cut;
        if (stops > 0) throw Cut;
        switch (type)
        {
            case "message_start":
                if (++starts > 1 || stopReasons.Count > 0) throw Cut;
                if (e.Get("message") is var m && !m.IsNullOrMissing() && m.Get("content") is var content && !content.IsNullOrMissing() && (content.List() ?? throw Wrong).Count > 0) throw Cut;
                break;
            case "content_block_start":
                if (stopReasons.Count > 0 || openIndex is not null) throw Cut;
                int index = e.Int("index") is { } i and >= 0 ? i : throw Wrong;
                var kind = Required(e.Get("content_block"), "type");
                if (kind == "text") { if (++textBlocks > 1 || Optional(e.Get("content_block"), "text") is { Length: > 0 }) throw Cut; }
                else if (kind is not ("thinking" or "redacted_thinking")) throw Wrong;
                (openIndex, openType) = (index, kind);
                break;
            case "content_block_delta":
                if (stopReasons.Count > 0 || openIndex is null || e.Int("index") != openIndex) throw Cut;
                var delta = e.Get("delta");
                switch (Required(delta, "type"))
                {
                    case "text_delta" when openType == "text": streamed += Required(delta, "text"); break;
                    case "thinking_delta" or "signature_delta" when openType != "text": break;
                    default: throw Wrong;
                }
                break;
            case "content_block_stop":
                if (openIndex is null || e.Int("index") != openIndex) throw Cut;
                openIndex = null;
                break;
            case "message_delta":
                if (openIndex is not null) throw Cut;
                if (Optional(e.Get("delta"), "stop_reason") is { } reason) stopReasons.Add(reason);
                break;
            case "message_stop":
                if (openIndex is not null) throw Cut;
                stops++;
                break;
            case "ping": break;
            default: throw Wrong;
        }
    }

    /// <summary>The CLI writes one of these for every finished block, before or after the event that closes the block. Only one may
    /// hold a text, and it has to be the streamed one.</summary>
    private void Assistant(JsonElement message)
    {
        if (stops > 0) throw Cut;
        assistants++;
        if (Optional(message, "model") == "<synthetic>") throw Wrong;
        if (Optional(message, "stop_reason") is { } reason) assistantStops.Add(reason);
        foreach (var block in message.Get("content").List() ?? throw Wrong)
            switch (Required(block, "type"))
            {
                case "text": assistant = assistant is null ? Required(block, "text") : throw Cut; break;
                case "thinking" or "redacted_thinking": break;
                default: throw Wrong;
            }
        if (starts > 0 && assistant is not null && assistant != (streamed ?? "")) throw Cut;
    }

    private void Result(JsonElement? o)
    {
        results++;
        subtype = Optional(o, "subtype") ?? "";
        isError = o.Get("is_error") is var flag && flag.IsNullOrMissing() ? subtype.StartsWith("error", StringComparison.Ordinal) : flag.Bool() ?? throw Wrong;
        result = Optional(o, "result");
        resultStop = Optional(o, "stop_reason");
        terminal = Optional(o, "terminal_reason");
    }

    /// <summary>The text, once the process ended by itself with exitCode and its output was read to the end.</summary>
    public string Finish(int exitCode)
    {
        static ShelfInterpretationException No(ShelfInterpretationFailure f) => new(f);
        if (exitCode != 0) throw No(ShelfInterpretationFailure.Failed);
        if (failure is { } f) throw No(f);
        if (results != 1) throw No(ShelfInterpretationFailure.CutOff);
        var reasons = stopReasons.Take(1).Concat(assistantStops).Append(resultStop).OfType<string>().ToList();
        bool refused = reasons.Contains("refusal") || terminal == "refusal";
        if (isError || subtype != "success")
            throw No(refused ? ShelfInterpretationFailure.Refused : reasons.Append(terminal).Any(r => r is "max_tokens" or "length") || subtype == "error_max_turns" ? ShelfInterpretationFailure.CutOff : ShelfInterpretationFailure.Failed);
        if (refused) throw No(ShelfInterpretationFailure.Refused);
        if (stopReasons.Count > 1 || openIndex is not null || starts > 0 && stops != 1 || reasons.Any(r => r is not ("end_turn" or "stop"))
            || terminal is not (null or "completed") || reasons.Count == 0 && terminal is null) throw No(ShelfInterpretationFailure.CutOff);
        var text = streamed ?? assistant ?? result ?? throw No(ShelfInterpretationFailure.CutOff);
        return (assistant ?? text) == text && (result ?? text) == text ? text : throw No(ShelfInterpretationFailure.CutOff);
    }
}
