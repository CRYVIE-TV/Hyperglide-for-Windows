using System.Text;
using System.Text.Json.Nodes;
namespace Hyperglide.Backends;

/// <summary>Decodes lines of claude -p --output-format stream-json --verbose --include-partial-messages.</summary>
public static class ClaudeStreamDecoder
{
    /// <summary>Null for blank or non-JSON lines.</summary>
    public static ModelEvent? Decode(string line)
    {
        if (Json.ParseObject(line.Trim()) is not { } o || o.Get("type").Text() is not { } type) return null;
        switch (type)
        {
            case "system":
                return o.Get("subtype").Text() == "init"
                    ? new ModelEvent.Initialized(o.Get("session_id").Text() ?? "", o.Get("model").Text() ?? "")
                    : new ModelEvent.Other("system/" + o.Get("subtype").Text());
            case "stream_event":
                var e = o.Get("event");
                switch (e.Str("type"))
                {
                    case null: return new ModelEvent.Other(type);
                    case "message_start": return new ModelEvent.MessageStart();
                    case "content_block_start": return new ModelEvent.BlockStart(e.Get("content_block").Str("type") ?? "unknown");
                    case "content_block_delta":
                        var delta = e.Get("delta");
                        return delta.Str("type") switch
                        {
                            "text_delta" when delta.Str("text") is { } text => new ModelEvent.TextDelta(text),
                            "thinking_delta" => new ModelEvent.ThinkingDelta(),
                            _ => new ModelEvent.Other("stream_event/content_block_delta"),
                        };
                    case "message_stop": return new ModelEvent.MessageStop();
                    case var other: return new ModelEvent.Other("stream_event/" + other);
                }
            case "assistant":
                if (o.Get("message").AsObject() is not { } message) return new ModelEvent.Other(type);
                return new ModelEvent.Assistant(string.Concat((message.Get("content").List() ?? []).Where(b => b.Str("type") == "text").Select(b => b.Str("text"))),
                    message.Get("model").Text() == "<synthetic>");
            case "result":
                var usage = o.Get("usage");
                var subtype = o.Get("subtype").Text() ?? "";
                var errors = o.Get("errors").List()?.Select(x => x.Text()).ToList();
                return new ModelEvent.Result(new TurnResult
                {
                    IsError = o.Get("is_error").Bool() ?? subtype.StartsWith("error", StringComparison.Ordinal), Subtype = subtype,
                    Text = o.Get("result").Text() ?? (errors is { Count: > 0 } && !errors.Contains(null) ? string.Join("; ", errors) : null),
                    DurationMs = o.Get("duration_ms").Int(), ApiDurationMs = o.Get("duration_api_ms").Int(), CostUSD = ((System.Text.Json.JsonElement?)o).Double("total_cost_usd"),
                    InputTokens = usage.Int("input_tokens"), OutputTokens = usage.Int("output_tokens"), CacheReadTokens = usage.Int("cache_read_input_tokens"),
                    CacheCreationTokens = usage.Int("cache_creation_input_tokens"), TerminalReason = o.Get("terminal_reason").Text(),
                });
            case "rate_limit_event":
                var limit = o.Get("rate_limit_info");
                if (limit.Str("status") != "rejected") return new ModelEvent.Other(type);
                // Seconds since 1970; anything else than some days ahead is no time to wait for.
                return new ModelEvent.UsageLimit(((System.Text.Json.JsonElement?)limit).Double("resetsAt") is { } at and > 0 and < 1e11 ? DateTimeOffset.FromUnixTimeSeconds((long)at) : null);
            case "control_response":
                var response = o.Get("response");
                return new ModelEvent.ControlResponse(response.Str("request_id"), response.Str("subtype") == "success", response.Str("error"));
            case "control_request":
                return new ModelEvent.ControlRequest(o.Get("request_id").Text() ?? "", o.Get("request").Str("subtype") ?? "");
            default: return new ModelEvent.Other(type);
        }
    }
}

/// <summary>Lines for --input-format stream-json, each ending in a newline.</summary>
public static class ClaudeStreamEncoder
{
    /// <summary>The image (if any) goes before the text.</summary>
    public static string UserMessage(string text, byte[]? imageJpeg = null, MessagePriority? priority = null)
    {
        var content = new JsonArray();
        if (imageJpeg is not null)
            content.Add(new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = Convert.ToBase64String(imageJpeg) } });
        content.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        var o = new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = content }, ["parent_tool_use_id"] = null };
        if (priority is { } p) o["priority"] = p.ToString().ToLowerInvariant();
        return Json.Line(o) + "\n";
    }

    public static string Interrupt(string requestID) =>
        Json.Line(new JsonObject { ["type"] = "control_request", ["request_id"] = requestID, ["request"] = new JsonObject { ["subtype"] = "interrupt" } }) + "\n";

    /// <summary>Declines a control request (keeps the CLI from waiting forever).</summary>
    public static string ControlError(string requestID, string message) =>
        Json.Line(new JsonObject { ["type"] = "control_response", ["response"] = new JsonObject { ["subtype"] = "error", ["request_id"] = requestID, ["error"] = message } }) + "\n";
}

public static class ClaudeLaunch
{
    /// <summary>A prompt that takes more of the command line (32 767 characters at most) goes through a file.</summary>
    internal const int MaxInlinePrompt = 20_000;

    /// <summary>The CLI flags, tuned for latency: a persistent process with streaming input, token-level streaming, no built-in tools,
    /// MCP servers, plugins, hooks, skills or CLAUDE.md, our own system prompt, no session files.</summary>
    /// <param name="promptFile">The system prompt is read from this file instead of the command line.</param>
    public static List<string> Arguments(this ModelLaunchConfig c, string? promptFile = null) =>
    [
        "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
        "--model", c.Model, "--effort", c.Effort, "--tools", "", "--strict-mcp-config", "--mcp-config", """{"mcpServers":{}}""",
        "--safe-mode", "--disable-slash-commands", "--no-session-persistence",
        .. promptFile is null ? new[] { "--system-prompt", c.SystemPrompt } : ["--system-prompt-file", promptFile],
        .. c.ExtraArguments ?? [],
    ];

    /// <summary>Quotes and backslashes may each take two characters on a Windows command line.</summary>
    internal static bool NeedsPromptFile(string prompt) => prompt.Length + prompt.Count(ch => ch is '"' or '\\') > MaxInlinePrompt;
}

internal static class ClaudeEnvironment
{
    private static readonly string[] UserPrefixes = ["CLAUDE_CODE_USE_", "CLAUDE_CODE_SKIP_", "CLAUDE_CODE_CLIENT_"];
    private static readonly string[] UserNames = ["CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_API_KEY_HELPER_TTL_MS", "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"];

    /// <summary>The user's environment minus variables that would make the CLI think it is nested inside another Claude Code session.
    /// CLAUDE_CODE_* is dropped except for the user's own configuration: the API provider (without it the CLI would quietly
    /// fall back to the first-party API), credentials, client certificates and the traffic switch. PATH also finds tools
    /// installed since the app started.</summary>
    public static Dictionary<string, string> Sanitized(IReadOnlyDictionary<string, string> source)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in source) if (Keeps(key.ToUpperInvariant())) env[key] = value;
        var home = env.GetValueOrDefault("USERPROFILE") is { Length: > 0 } h ? h : CliSearch.Home;
        var current = (env.GetValueOrDefault("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var extra = new[] { Path.Combine(home, ".local", "bin") }.Where(p => !current.Contains(p, StringComparer.OrdinalIgnoreCase));
        env["PATH"] = string.Join(';', extra.Concat(current));
        return env;
    }

    private static bool Keeps(string key) => key.StartsWith("CLAUDE_CODE_", StringComparison.Ordinal)
        ? UserPrefixes.Any(p => key.StartsWith(p, StringComparison.Ordinal)) || UserNames.Contains(key)
        : !(key is "CLAUDECODE" or "CLAUDE_PID" or "CLAUDE_EFFORT" || key.StartsWith("CLAUDE_AGENT_SDK", StringComparison.Ordinal));
}
