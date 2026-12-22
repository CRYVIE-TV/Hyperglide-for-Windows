using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Hyperglide.Backends;

/// <summary>One request to make: a snapshot of the configuration and the conversation.</summary>
public sealed record HTTPModelRequestPlan
{
    public HTTPModelConfig Config { get; init; }
    public IReadOnlyList<HTTPChatMessage> Messages { get; init; }
    /// <summary>Left out of the request: the server rejected them, or the model can't use them.</summary>
    public IReadOnlySet<HTTPModelFeature> DisabledFeatures { get; init; }

    public HTTPModelRequestPlan(HTTPModelConfig config, IReadOnlyList<HTTPChatMessage> messages, IEnumerable<HTTPModelFeature>? disabledFeatures = null)
    {
        Config = config;
        Messages = messages;
        var disabled = new HashSet<HTTPModelFeature>(disabledFeatures ?? []);
        if (!config.SendsImages) disabled.Add(HTTPModelFeature.Images);
        DisabledFeatures = disabled;
    }
    internal HTTPModelRequestPlan Without(HTTPModelFeature f) => this with { DisabledFeatures = DisabledFeatures.Append(f).ToHashSet() };

    internal bool SendsThinkingField => Config.DisableThinking && Config.Backend != ModelBackend.OpenAI && !DisabledFeatures.Contains(HTTPModelFeature.ThinkingSetting);
    internal bool SendsReasoningField => Config.Backend == ModelBackend.OpenAI && !string.IsNullOrEmpty(Config.ReasoningEffort) && !DisabledFeatures.Contains(HTTPModelFeature.ReasoningEffort);
    internal bool SendsImages => !DisabledFeatures.Contains(HTTPModelFeature.Images);
    /// <summary>max_tokens, not max_completion_tokens, which OpenAI's own API always gets.</summary>
    internal bool SendsMaxTokensField => Config.Backend == ModelBackend.OpenAI && !HTTPModelWire.IsOpenAIHost(Config.BaseURL) && !DisabledFeatures.Contains(HTTPModelFeature.MaxTokensField);

    /// <summary>Raised when the model may reason first: reasoning counts against the same limit, and a small one would end
    /// the reply before or in the middle of its commands.</summary>
    internal int OutputTokenLimit => Math.Max(Math.Max(1, Config.MaxTokens), MayReason ? ReasoningOutputTokens : 0);
    internal const int ReasoningOutputTokens = 8192;

    /// <summary>Local servers keep their limit: their context windows are small.</summary>
    internal bool MayReason => Config.Backend switch
    {
        ModelBackend.OpenAI => !string.IsNullOrEmpty(Config.ReasoningEffort)
            && (!Config.ReasoningEffort.Equals("none", StringComparison.OrdinalIgnoreCase) || DisabledFeatures.Contains(HTTPModelFeature.ReasoningEffort)),
        ModelBackend.AnthropicAPI => !SendsThinkingField || HTTPModelWire.NoThinkingSettings(Config.Model).Thinking is null,
        _ => false,
    };
}

/// <summary>A request before it becomes an HttpRequestMessage, so a same-origin redirect or a retry can send it again.</summary>
internal sealed record WireRequest(HttpMethod Method, Uri Url, TimeSpan Timeout)
{
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public byte[]? Body { get; init; }

    public HttpRequestMessage Message()
    {
        var m = new HttpRequestMessage(Method, Url) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
        if (Body is not null) m.Content = new ByteArrayContent(Body);
        foreach (var (name, value) in Headers)
        {
            if (!name.Equals("content-type", StringComparison.OrdinalIgnoreCase)) m.Headers.TryAddWithoutValidation(name, value);
            else if (m.Content is not null) m.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(value);
        }
        if (!Headers.ContainsKey("User-Agent")) m.Headers.TryAddWithoutValidation("User-Agent", "Hyperglide");
        return m;
    }
}

internal static class HTTPModelWire
{
    public const string AnthropicVersion = "2023-06-01";

    private static string Trimmed(Uri url) => (url.IsAbsoluteUri ? url.AbsoluteUri : url.OriginalString).TrimEnd('/');
    private static string Without(string s, params ReadOnlySpan<string> suffixes)
    {
        foreach (var x in suffixes) if (s.EndsWith(x, StringComparison.Ordinal)) s = s[..^x.Length];
        return s;
    }
    private static Uri Url(string s, Uri fallback) => Uri.TryCreate(s, UriKind.Absolute, out var u) ? u : fallback;

    /// <summary>{base}/v1/messages, tolerating a base that already ends in /v1 or /v1/messages.</summary>
    public static Uri AnthropicMessagesURL(Uri b) => Url(Without(Trimmed(b), "/v1/messages", "/v1") + "/v1/messages", b);
    public static Uri AnthropicModelsURL(Uri b) => Url(Without(AnthropicMessagesURL(b).AbsoluteUri, "/messages") + "/models", b);
    /// <summary>Ollama's native API, tolerating a base that ends in /api or /v1.</summary>
    public static Uri OllamaURL(Uri b, string path) => Url(Without(Trimmed(b), "/api", "/v1") + path, b);
    /// <summary>A bare host gets /v1.</summary>
    public static Uri OpenAIChatURL(Uri b) => Url(OpenAIRoot(b) + "/chat/completions", b);
    public static Uri OpenAIModelsURL(Uri b) => Url(OpenAIRoot(b) + "/models", b);
    private static string OpenAIRoot(Uri b)
    {
        var s = Without(Trimmed(b), "/chat/completions", "/models").TrimEnd('/');
        return Uri.TryCreate(s, UriKind.Absolute, out var u) && u.AbsolutePath is "" or "/" ? s + "/v1" : s;
    }
    public static bool IsOpenAIHost(Uri url) => HTTPModelConfig.NormalizedHost(url) == "api.openai.com";

    public static WireRequest ChatRequest(HTTPModelRequestPlan plan)
    {
        var c = plan.Config;
        if (c.ExampleUser.Length > 0 && c.ExampleReply.Length > 0)
            plan = plan with { Messages = [HTTPChatMessage.User(c.ExampleUser), HTTPChatMessage.Assistant(c.ExampleReply), .. plan.Messages] };
        if (!plan.SendsImages) plan = plan with { Messages = HTTPModelHistory.WithoutImages(plan.Messages) };
        return c.Backend switch
        {
            ModelBackend.Ollama => Post(c, OllamaURL(c.BaseURL, "/api/chat"), OllamaBody(plan), "application/x-ndjson", null),
            ModelBackend.OpenAI => Post(c, OpenAIChatURL(c.BaseURL), OpenAIBody(plan), "text/event-stream", APIKeyHeader.Bearer),
            ModelBackend.AnthropicAPI => Post(c, AnthropicMessagesURL(c.BaseURL), AnthropicBody(plan), "text/event-stream", c.ApiKeyHeader),
            _ => throw new HTTPModelException(new HTTPModelFailure.InvalidRequest()),
        };
    }

    private static WireRequest Post(HTTPModelConfig c, Uri url, JsonObject body, string accept, APIKeyHeader? keyStyle)
    {
        var r = new WireRequest(HttpMethod.Post, url, c.RequestTimeout) { Body = Json.Bytes(body) };
        ApplyExtraHeaders(c, r);
        if (keyStyle is { } style) ApplyAPIKey(c, style, r);
        if (c.Backend == ModelBackend.AnthropicAPI) r.Headers["anthropic-version"] = AnthropicVersion;
        r.Headers["Content-Type"] = "application/json";
        r.Headers["Accept"] = accept;
        return r;
    }

    // ---- Headers

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "authorization", "x-api-key", "anthropic-version", "content-type", "accept", "content-length", "host" };

    private static void ApplyExtraHeaders(HTTPModelConfig c, WireRequest r)
    {
        foreach (var h in c.ExtraHeaders) if (h.Name.Length > 0 && !Reserved.Contains(h.Name)) r.Headers[h.Name] = h.Value;
    }

    /// <summary>Anthropic's own API must never receive an Authorization header.</summary>
    private static void ApplyAPIKey(HTTPModelConfig c, APIKeyHeader style, WireRequest r)
    {
        var key = c.TrimmedAPIKey;
        if (key.Length == 0) return;
        if (key.Any(ch => ch is '\r' or '\n' or '\0')) throw new HTTPModelException(new HTTPModelFailure.InvalidRequest());
        if (HTTPModelConfig.IsAnthropicHost(r.Url)) style = APIKeyHeader.XAPIKey;
        if (style != APIKeyHeader.Bearer) r.Headers["x-api-key"] = key;
        if (style != APIKeyHeader.XAPIKey) r.Headers["Authorization"] = "Bearer " + key;
    }

    // ---- Bodies

    private const string Blank = "…";

    /// <summary>max_completion_tokens for OpenAI itself and servers that rejected max_tokens; include_usage only where it is known to work.</summary>
    public static JsonObject OpenAIBody(HTTPModelRequestPlan plan)
    {
        var c = plan.Config;
        var messages = new JsonArray();
        if (c.SystemPrompt.Length > 0) messages.Add(new JsonObject { ["role"] = "system", ["content"] = c.SystemPrompt });
        foreach (var m in plan.Messages)
            messages.Add(m.Role == ChatRole.Assistant
                ? new JsonObject { ["role"] = "assistant", ["content"] = m.JoinedText is { Length: > 0 } t ? t : Blank }
                : new JsonObject { ["role"] = "user", ["content"] = OpenAIUserContent(m) });
        var body = new JsonObject
        {
            ["model"] = c.Model, ["stream"] = true, ["messages"] = messages,
            [plan.SendsMaxTokensField ? "max_tokens" : "max_completion_tokens"] = plan.OutputTokenLimit,
        };
        var host = HTTPModelConfig.NormalizedHost(c.BaseURL);
        if (IsOpenAIHost(c.BaseURL) || host == "openrouter.ai" || host.EndsWith(".openrouter.ai", StringComparison.Ordinal)) body["stream_options"] = new JsonObject { ["include_usage"] = true };
        if (plan.SendsReasoningField) body["reasoning_effort"] = c.ReasoningEffort;
        if (c.Temperature is { } temp && double.IsFinite(temp)) body["temperature"] = temp;
        return body;
    }

    /// <summary>A plain string when there is no image; otherwise content parts with the images first.</summary>
    private static JsonNode OpenAIUserContent(HTTPChatMessage m)
    {
        if (!m.HasImages) return m.JoinedText is { Length: > 0 } t ? t : Blank;
        var parts = new JsonArray();
        foreach (var jpeg in m.Images)
            parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) } });
        int images = parts.Count;
        foreach (var text in m.Blocks.OfType<ChatBlock.Text>().Where(t => t.Value.Length > 0)) parts.Add(new JsonObject { ["type"] = "text", ["text"] = text.Value });
        if (parts.Count == images) parts.Add(new JsonObject { ["type"] = "text", ["text"] = Blank });
        return parts;
    }

    public static JsonObject AnthropicBody(HTTPModelRequestPlan plan)
    {
        var c = plan.Config;
        static JsonObject Ephemeral() => new() { ["type"] = "ephemeral" };
        var body = new JsonObject { ["model"] = c.Model, ["max_tokens"] = plan.OutputTokenLimit, ["stream"] = true };
        if (c.SystemPrompt.Length > 0)
            body["system"] = c.PromptCaching ? new JsonArray(new JsonObject { ["type"] = "text", ["text"] = c.SystemPrompt, ["cache_control"] = Ephemeral() }) : c.SystemPrompt;
        int lastUser = -1;
        for (int i = 0; i < plan.Messages.Count; i++) if (plan.Messages[i].Role == ChatRole.User) lastUser = i;
        body["messages"] = Json.Array(plan.Messages.Select((m, i) =>
        {
            var content = new JsonArray();
            foreach (var b in m.Blocks)
            {
                if (b is ChatBlock.Jpeg j)
                    content.Add(new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = Convert.ToBase64String(j.Data) } });
                else if (b is ChatBlock.Text { Value.Length: > 0 } t) content.Add(new JsonObject { ["type"] = "text", ["text"] = t.Value });
            }
            if (content.Count == 0) content.Add(new JsonObject { ["type"] = "text", ["text"] = Blank });
            if (c.PromptCaching && i == lastUser) content[^1]!["cache_control"] = Ephemeral();
            return (JsonNode)new JsonObject { ["role"] = m.Role == ChatRole.User ? "user" : "assistant", ["content"] = content };
        }));
        if (plan.SendsThinkingField)
        {
            var (thinking, effort) = NoThinkingSettings(c.Model);
            if (thinking is not null) body["thinking"] = new JsonObject { ["type"] = thinking };
            if (effort is not null) body["output_config"] = new JsonObject { ["effort"] = effort };
        }
        if (c.Temperature is { } temp && double.IsFinite(temp)) body["temperature"] = temp;
        return body;
    }

    /// <summary>How to ask an Anthropic-compatible model not to think. Most take "disabled"; Sonnet 5.5 uses "between_tools";
    /// Opus 5.5, Sonnet 5.6, Opus 5.6, Fable and Mythos can't turn it off, so the lowest effort is requested. Dotted ids
    /// match like hyphenated ones.</summary>
    public static (string? Thinking, string? Effort) NoThinkingSettings(string model)
    {
        var id = model.ToLowerInvariant().Replace('.', '-');
        if (id.Contains("opus-5-6") || id.Contains("sonnet-5-6") || id.Contains("opus-5-5") || id.Contains("fable") || id.Contains("mythos")) return (null, "low");
        return (id.Contains("sonnet-5-5") ? "between_tools" : "disabled", null);
    }

    public static JsonObject OllamaBody(HTTPModelRequestPlan plan)
    {
        var c = plan.Config;
        var messages = new JsonArray();
        if (c.SystemPrompt.Length > 0) messages.Add(new JsonObject { ["role"] = "system", ["content"] = c.SystemPrompt });
        foreach (var m in plan.Messages)
        {
            var entry = new JsonObject { ["role"] = m.Role == ChatRole.User ? "user" : "assistant", ["content"] = m.JoinedText };
            if (m.HasImages) entry["images"] = Json.Array(m.Images.Select(i => (JsonNode?)Convert.ToBase64String(i)));
            messages.Add(entry);
        }
        var options = new JsonObject { ["num_ctx"] = c.OllamaContextLength, ["num_predict"] = plan.OutputTokenLimit };
        if (c.Temperature is { } temp && double.IsFinite(temp)) options["temperature"] = temp;
        var body = new JsonObject { ["model"] = c.Model, ["messages"] = messages, ["stream"] = true, ["keep_alive"] = c.OllamaKeepAlive, ["options"] = options };
        if (plan.SendsThinkingField) body["think"] = false;
        return body;
    }

    /// <summary>Opens (or keeps open) the connection at no cost: a HEAD without the key (any status is fine), or for Ollama a
    /// prompt-less /api/generate that loads the model.</summary>
    public static WireRequest? WarmUpRequest(HTTPModelConfig c)
    {
        switch (c.Backend)
        {
            case ModelBackend.AnthropicAPI or ModelBackend.OpenAI:
                return new(HttpMethod.Head, c.Backend == ModelBackend.OpenAI ? OpenAIChatURL(c.BaseURL) : AnthropicMessagesURL(c.BaseURL), TimeSpan.FromSeconds(10));
            case ModelBackend.Ollama:
                var r = new WireRequest(HttpMethod.Post, OllamaURL(c.BaseURL, "/api/generate"), TimeSpan.FromSeconds(300))
                    { Body = Json.Bytes(new JsonObject { ["model"] = c.Model, ["keep_alive"] = c.OllamaKeepAlive }) };
                r.Headers["Content-Type"] = "application/json";
                return r;
            default: return null;
        }
    }

    // ---- Model lists

    public static WireRequest ModelsRequest(HTTPModelConfig c, Uri? modelsURL)
    {
        var (url, style) = (modelsURL, c.Backend) switch
        {
            ({ } u, _) => (u, APIKeyHeader.Bearer),
            (_, ModelBackend.OpenAI) => (OpenAIModelsURL(c.BaseURL), APIKeyHeader.Bearer),
            (_, ModelBackend.Ollama) => (OllamaURL(c.BaseURL, "/api/tags"), APIKeyHeader.Bearer),
            _ => (AnthropicModelsURL(c.BaseURL), c.ApiKeyHeader),
        };
        var r = new WireRequest(HttpMethod.Get, url, TimeSpan.FromSeconds(15));
        ApplyExtraHeaders(c, r);
        if (c.Backend != ModelBackend.Ollama || modelsURL is not null) ApplyAPIKey(c, style, r);
        if (modelsURL is null && c.Backend == ModelBackend.AnthropicAPI) r.Headers["anthropic-version"] = AnthropicVersion;
        r.Headers["Accept"] = "application/json";
        return r;
    }

    /// <summary>Model names in a list response: {"data":[{"id"}]}, {"models":[{"name"|"model"|"id"}]} or a bare array. The
    /// "models/" prefix is dropped only from Gemini's own list; any other server's ids go back to it exactly as given.
    /// Null when the body isn't a model list.</summary>
    public static List<string>? ModelNames(ReadOnlyMemory<byte> body, Uri listURL)
    {
        bool gemini = HTTPModelConfig.NormalizedHost(listURL) == ReasoningEffortLadder.GeminiHost;
        var json = Json.Parse(body);
        if ((json.List() ?? json.Get("data").List() ?? json.Get("models").List()) is not { } entries) return null;
        return [.. entries.Select(e =>
        {
            var name = (e.Text() ?? e.Str("id") ?? e.Str("name") ?? e.Str("model") ?? "").Trim();
            return gemini && name.StartsWith("models/", StringComparison.Ordinal) ? name[7..] : name;
        }).Where(n => n.Length > 0)];
    }
}

// ---- Streaming

/// <summary>What a streaming response tells the session, in order.</summary>
public abstract record HTTPStreamEvent
{
    public sealed record Started : HTTPStreamEvent;
    /// <summary>Visible text; thinking is never surfaced.</summary>
    public sealed record Text(string Value) : HTTPStreamEvent;
    public sealed record Usage(HTTPUsage Value) : HTTPStreamEvent;
    public sealed record StopReason(string Reason) : HTTPStreamEvent;
    public sealed record Finished : HTTPStreamEvent;
    /// <summary>The server rejected an optional feature; the request was retried without it.</summary>
    public sealed record FeatureRejected(HTTPModelFeature Feature) : HTTPStreamEvent;
    /// <summary>The reasoning_effort sent was rejected; the request was retried with this next step of the ladder.</summary>
    public sealed record EffortLowered(string Effort) : HTTPStreamEvent;
}

public readonly record struct HTTPUsage(int? Input = null, int? Output = null, int? CacheRead = null)
{
    /// <summary>Later reports win.</summary>
    public HTTPUsage Merged(HTTPUsage o) => new(o.Input ?? Input, o.Output ?? Output, o.CacheRead ?? CacheRead);
    internal static HTTPUsage Anthropic(JsonElement? u) => new(u.Int("input_tokens"), u.Int("output_tokens"), u.Int("cache_read_input_tokens"));
    internal static HTTPUsage OpenAI(JsonElement? u) =>
        new(u.Int("prompt_tokens"), u.Int("completion_tokens"), u.Get("prompt_tokens_details").Int("cached_tokens") ?? u.Int("prompt_cache_hit_tokens"));
}

internal readonly record struct SSEMessage(string? Event, string Data);

/// <summary>Server-sent events: fields event and data; comments, id and retry are ignored.</summary>
internal sealed class SSEParser
{
    private string? name;
    private List<string>? data;

    /// <summary>Feeds one line without its terminator; a message when the line completes one.</summary>
    public SSEMessage? Feed(string line)
    {
        if (line.Length == 0) return Finish();
        if (line[0] == ':') return null;
        int colon = line.IndexOf(':');
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? "" : line[(colon + 1)..];
        if (value.StartsWith(' ')) value = value[1..];
        if (field == "event")
        {
            // A new event while data is pending means the blank separator line was missing.
            var pending = data is null ? null : Finish();
            name = value;
            return pending;
        }
        if (field == "data") (data ??= []).Add(value);
        return null;
    }

    /// <summary>Any event still pending at the end of the stream.</summary>
    public SSEMessage? Finish()
    {
        SSEMessage? m = data is null ? null : new(name, string.Join('\n', data));
        (name, data) = (null, null);
        return m;
    }
}

internal static class StreamDecoders
{
    public static List<HTTPStreamEvent> Anthropic(SSEMessage message)
    {
        if (Json.ParseObject(message.Data) is not { } o) return [];
        List<HTTPStreamEvent> events = [];
        switch (o.Get("type").Text() ?? message.Event)
        {
            case "message_start":
                events.Add(new HTTPStreamEvent.Started());
                if (o.Get("message").Obj("usage") is { } start) events.Add(new HTTPStreamEvent.Usage(HTTPUsage.Anthropic(start)));
                break;
            case "content_block_start":
                if (o.Get("content_block") is var block && block.Str("type") == "text" && block.NonEmpty("text") is { } first) events.Add(new HTTPStreamEvent.Text(first));
                break;
            case "content_block_delta": // thinking_delta, signature_delta, input_json_delta… are not shown.
                if (o.Get("delta") is var delta && delta.Str("type") == "text_delta" && delta.NonEmpty("text") is { } text) events.Add(new HTTPStreamEvent.Text(text));
                break;
            case "message_delta":
                if (o.Get("delta").Str("stop_reason") is { } reason) events.Add(new HTTPStreamEvent.StopReason(reason));
                if (o.Get("usage").AsObject() is { } usage) events.Add(new HTTPStreamEvent.Usage(HTTPUsage.Anthropic(usage)));
                break;
            case "message_stop": events.Add(new HTTPStreamEvent.Finished()); break;
            case "error": throw HTTPModelErrors.StreamError(o);
        }
        return events;
    }

    /// <summary>One line of Ollama's NDJSON /api/chat stream; message.thinking is never shown.</summary>
    public static List<HTTPStreamEvent> Ollama(string line)
    {
        if (Json.ParseObject(line.Trim()) is not { } o) return [];
        if (o.Get("error") is not null) throw HTTPModelErrors.StreamError(o);
        List<HTTPStreamEvent> events = [];
        if (o.Get("message").NonEmpty("content") is { } text) events.Add(new HTTPStreamEvent.Text(text));
        if (o.Get("done").Bool() == true)
        {
            events.Add(new HTTPStreamEvent.Usage(new(o.Get("prompt_eval_count").Int(), o.Get("eval_count").Int())));
            if (o.Get("done_reason").Text() is { } reason) events.Add(new HTTPStreamEvent.StopReason(reason));
            events.Add(new HTTPStreamEvent.Finished());
        }
        return events;
    }

    public static List<HTTPStreamEvent> OpenAI(SSEMessage message)
    {
        var data = message.Data.Trim();
        return data == "[DONE]" ? [new HTTPStreamEvent.Finished()] : Json.ParseObject(data) is { } o ? OpenAIChunk(o) : [];
    }

    /// <summary>One chunk object. Reasoning (delta.reasoning_content, delta.reasoning) is never surfaced.</summary>
    public static List<HTTPStreamEvent> OpenAIChunk(JsonElement? o)
    {
        if (o.Obj("error") is not null || o.Str("error") is not null) throw HTTPModelErrors.StreamError(o);
        List<HTTPStreamEvent> events = [];
        if (o.Get("choices") is not null || o.Str("object") == "chat.completion.chunk") events.Add(new HTTPStreamEvent.Started());
        var choices = o.Get("choices").List() ?? [];
        if ((choices.FirstOrDefault(c => c.Int("index") == 0) ?? choices.FirstOrDefault()) is { } choice)
        {
            var delta = choice.Get("delta").AsObject() ?? choice.Get("message").AsObject();
            if (ContentText(delta.Get("content")) is { Length: > 0 } text) events.Add(new HTTPStreamEvent.Text(text));
            if (choice.Get("finish_reason").Text() is { } reason)
                // The Anthropic vocabulary the session understands.
                events.Add(new HTTPStreamEvent.StopReason(reason switch { "length" => "max_tokens", "content_filter" => "refusal", "stop" => "end_turn", _ => reason }));
        }
        if (o.Obj("usage") is { } usage) events.Add(new HTTPStreamEvent.Usage(HTTPUsage.OpenAI(usage)));
        return events;
    }

    /// <summary>content as a string, or the text parts of a content array.</summary>
    private static string? ContentText(JsonElement? content) => content.Text()
        ?? (content.List() is { } parts ? string.Concat(parts.Where(p => (p.Str("type") ?? "text") == "text").Select(p => p.Str("text"))) : null);
}

/// <summary>Hides reasoning that servers put inline as &lt;think&gt;…&lt;/think&gt;, even when a tag is split across chunks: it must
/// never reach the command parser, where a line like `click #4` in it would run. With holdsUntaggedStart, a reply that
/// doesn't open with the tag is held back until the closing one (everything before it was reasoning: the prompt
/// template held the opening tag) or the end (it was all visible).</summary>
internal sealed class ThinkTagFilter(bool holdsUntaggedStart = false)
{
    private const string Open = "<think>", Close = "</think>";
    private enum State { Start, Thinking, Undecided, Visible }
    private State state = State.Start;
    private string pending = "";
    /// <summary>The blank lines that separate reasoning from the reply are dropped.</summary>
    private bool dropsLeadingWhitespace;

    /// <summary>The visible part that can be released now.</summary>
    public string Feed(string text)
    {
        pending += text;
        var output = "";
        while (true)
        {
            switch (state)
            {
                case State.Start:
                    var trimmed = pending.TrimStart();
                    if (trimmed.Length < Open.Length && Open.StartsWith(trimmed, StringComparison.Ordinal)) return output;
                    if (trimmed.StartsWith(Open, StringComparison.Ordinal)) (pending, state) = (trimmed[Open.Length..], State.Thinking);
                    else state = holdsUntaggedStart ? State.Undecided : State.Visible;
                    break;
                case State.Thinking or State.Undecided:
                    int close = pending.IndexOf(Close, StringComparison.Ordinal);
                    if (close < 0)
                    {
                        // While thinking, keep only what could be the start of a split closing tag.
                        if (state == State.Thinking && pending.Length >= Close.Length) pending = pending[^(Close.Length - 1)..];
                        return output;
                    }
                    (pending, dropsLeadingWhitespace, state) = (pending[(close + Close.Length)..], true, State.Visible);
                    break;
                default:
                    if (dropsLeadingWhitespace)
                    {
                        pending = pending.TrimStart();
                        if (pending.Length == 0) return output;
                        dropsLeadingWhitespace = false;
                    }
                    int open = pending.IndexOf(Open, StringComparison.Ordinal);
                    if (open >= 0)
                    {
                        output += pending[..open];
                        (pending, state) = (pending[(open + Open.Length)..], State.Thinking);
                        break;
                    }
                    // A stray closing tag (its reasoning was already shown, or never was) is dropped.
                    pending = pending.Replace(Close, "");
                    int held = PartialTagSuffix(pending);
                    output += pending[..^held];
                    pending = pending[^held..];
                    return output;
            }
        }
    }

    /// <summary>Visible text still held at the end of the reply; an unclosed tag stays hidden.</summary>
    public string Finish()
    {
        var rest = state == State.Thinking ? "" : pending;
        pending = "";
        return rest;
    }

    private static int PartialTagSuffix(string text)
    {
        for (int n = Math.Min(text.Length, Close.Length - 1); n > 0; n--)
            if (Open.StartsWith(text[^n..], StringComparison.Ordinal) || Close.StartsWith(text[^n..], StringComparison.Ordinal)) return n;
        return 0;
    }

    /// <summary>Models whose prompt template opens the reasoning itself (DeepSeek R1 and its distills, QwQ, "thinking" models).</summary>
    public static bool MayOpenUntagged(string model)
    {
        var id = model.ToLowerInvariant();
        return id.Contains("think") || id.Contains("reasoner") || id.Contains("qwq")
            || new string([.. id.Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).Split(' ').Contains("r1");
    }
}
