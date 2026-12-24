using System.Text;
using System.Text.Json.Nodes;
using Failure = Hyperglide.Backends.HTTPModelFailure;
using Ev = Hyperglide.Backends.HTTPStreamEvent;
namespace Hyperglide.Backends.Tests;

public sealed class HTTPModelConfigTests
{
    private const string Key = "mm-test-KEY-0123456789abcdef";
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 1];
    private static HTTPModelConfig C(ModelPreset p, string? model = null, string? url = null, string key = Key) =>
        p.MakeConfig(model ?? (p.DefaultModel.Length == 0 ? "m" : p.DefaultModel), key, "S", url is null ? null : new(url));
    private static HTTPModelRequestPlan Plan(HTTPModelConfig c, params HTTPModelFeature[] off) => new(c, [HTTPChatMessage.User(new ChatBlock.Jpeg(Jpeg), new ChatBlock.Text("x"))], off);
    private static WireRequest Request(HTTPModelConfig c, params HTTPModelFeature[] off) => HTTPModelWire.ChatRequest(Plan(c, off));
    private static JsonNode Body(HTTPModelConfig c, params HTTPModelFeature[] off) => JsonNode.Parse(Request(c, off).Body!)!;
    private static Failure.Api Api(int? status, string? type = null, string? message = null, int? code = null) => new(status, type, message, code);
    private static string Message(Failure f, HTTPModelConfig c) => HTTPModelErrors.MessageFor(new HTTPModelException(f), c);

    [Fact]
    public void EveryPresetHasItsEndpointAndAuth()
    {
        var expected = new Dictionary<string, (string Url, bool XKey, bool Bearer)>
        {
            ["minimax"] = ("https://api.minimax.io/anthropic/v1/messages", true, false),
            ["deepseek"] = ("https://api.deepseek.com/anthropic/v1/messages", true, false),
            ["kimi"] = ("https://api.moonshot.ai/anthropic/v1/messages", false, true),
            ["openrouter"] = ("https://openrouter.ai/api/v1/messages", false, true),
            ["openai"] = ("https://api.openai.com/v1/chat/completions", false, true),
            ["gemini"] = ("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", false, true),
            ["groq"] = ("https://api.groq.com/openai/v1/chat/completions", false, true),
            ["anthropic"] = ("https://api.anthropic.com/v1/messages", true, false),
            ["ollama"] = ("http://localhost:11434/api/chat", false, false),
            ["lmstudio"] = ("http://localhost:1234/v1/chat/completions", false, true),
            ["custom"] = ("https://api.example.com/anthropic/v1/messages", true, true),
            ["custom-openai"] = ("https://api.example.com/v1/chat/completions", false, true),
        };
        Assert.Equal(["opencode", "codex", "minimax", "deepseek", "kimi", "openrouter", "openai", "gemini", "groq", "anthropic", "ollama", "lmstudio", "custom", "custom-openai"], ModelPreset.All.Select(p => p.Id));
        foreach (var p in ModelPreset.All.Where(p => p.Backend is not (ModelBackend.OpenCode or ModelBackend.Codex)))
        {
            var c = C(p);
            Assert.Null(c.ValidationError());
            Assert.NotEmpty(p.LocalizedSetupNote);
            if (p.Models.Count > 0) Assert.Contains(p.DefaultModel, p.Models);
            if (p.NeedsAPIKey && !p.AllowsCustomBaseURL) Assert.NotNull(p.KeyHelpURL);
            var r = Request(c);
            var (url, xKey, bearer) = expected[p.Id];
            Assert.Equal((url, xKey ? Key : null, bearer ? "Bearer " + Key : null), (r.Url.AbsoluteUri, r.Headers.GetValueOrDefault("x-api-key"), r.Headers.GetValueOrDefault("Authorization")));
            Assert.NotNull(HTTPModelWire.WarmUpRequest(c));
        }
        Assert.Equal(["claude-haiku-5-5", "claude-sonnet-5-6", "claude-opus-5-6"], ModelPreset.Anthropic.Models);
        Assert.Equal(["opencode", "codex", "ollama", "lmstudio", "custom-openai"], ModelPreset.All.Where(p => !p.NeedsAPIKey).Select(p => p.Id));
        Assert.Equal("", C(ModelPreset.Ollama).ApiKey);
        Assert.Equal(120_000, C(ModelPreset.Minimax).EffectiveHistoryTokenBudget);
    }

    [Fact]
    public void AnthropicNeverGetsAnAuthorizationHeaderAndExtrasReplaceNothing()
    {
        foreach (var style in Enum.GetValues<APIKeyHeader>())
        {
            var r = Request(C(ModelPreset.Anthropic) with { ApiKeyHeader = style, ExtraHeaders = [new("Authorization", "Bearer smuggled"), new("X-Title", "H")] });
            Assert.False(r.Headers.ContainsKey("Authorization"));
            Assert.Equal((Key, "H"), (r.Headers["x-api-key"], r.Headers["X-Title"]));
        }
        Assert.False(Request(C(ModelPreset.Custom, url: "https://API.anthropic.com./")).Headers.ContainsKey("Authorization"));
        Assert.False(Request(new(ModelBackend.OpenAI, new("https://api.anthropic.com/v1/"), "m", Key)).Headers.ContainsKey("Authorization"));
        var c = C(ModelPreset.Openrouter);
        var o = Request(c with { ExtraHeaders = [.. c.ExtraHeaders, new("Authorization", "Bearer other"), new("content-type", "text/plain"), new("X-Custom", "1")] });
        Assert.Equal(("Bearer " + Key, "application/json", "1", "Hyperglide for Windows"), (o.Headers["Authorization"], o.Headers["Content-Type"], o.Headers["X-Custom"], o.Headers["X-Title"]));
        Assert.Equal("https://github.com/CRYVIE-TV/Hyperglide-for-Windows", o.Headers["HTTP-Referer"]); // This port, not the original project.
        Assert.False(Request(C(ModelPreset.Lmstudio, key: "")).Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public void NothingSecretIsPrinted()
    {
        var c = C(ModelPreset.CustomOpenAI, url: "https://user:tok-SECRET-1@gateway.example/v1?key=SECRET-2#SECRET-3") with { ExtraHeaders = [new("X-Secret", "header-SECRET")] };
        foreach (var text in new[] { c.ToString(), new { c }.ToString()!, HTTPModelConfig.RedactedURLString(c.BaseURL), ReasoningEffortStore.Key(c) })
        {
            Assert.DoesNotContain("SECRET", text);
            Assert.DoesNotContain("0123456789", text);
        }
        Assert.Contains("https://gateway.example/v1", c.ToString());
    }

    [Fact]
    public void Endpoints()
    {
        void Is(string expected, Func<Uri, Uri> f, params string[] bases) => Assert.All(bases, b => Assert.Equal(expected, f(new(b)).AbsoluteUri));
        Is("https://api.minimax.io/anthropic/v1/messages", HTTPModelWire.AnthropicMessagesURL, "https://api.minimax.io/anthropic", "https://api.minimax.io/anthropic/");
        Is("https://gw.example.org/v1/messages", HTTPModelWire.AnthropicMessagesURL, "https://gw.example.org", "https://gw.example.org/v1", "https://gw.example.org/v1/messages/");
        Is("https://gw.example.org/v1/models", HTTPModelWire.AnthropicModelsURL, "https://gw.example.org", "https://gw.example.org/v1/messages");
        Is("http://localhost:11434/api/chat", u => HTTPModelWire.OllamaURL(u, "/api/chat"), "http://localhost:11434", "http://localhost:11434/v1/", "http://localhost:11434/api");
        Is("https://api.openai.com/v1/chat/completions", HTTPModelWire.OpenAIChatURL, "https://api.openai.com/v1", "https://api.openai.com/v1/", "https://api.openai.com/v1/chat/completions/", "https://api.openai.com");
        Is("https://api.groq.com/openai/v1/models", HTTPModelWire.OpenAIModelsURL, "https://api.groq.com/openai/v1", "https://api.groq.com/openai/v1/chat/completions");
    }

    [Fact]
    public void ThinkingAndOutputLimitsPerModel()
    {
        foreach (var (p, model, thinking, effort, limit) in new (ModelPreset, string, string?, string?, int)[]
        {
            (ModelPreset.Minimax, "MiniMax-M3", "disabled", null, 1024), (ModelPreset.Anthropic, "claude-haiku-5-5", "disabled", null, 1024),
            (ModelPreset.Anthropic, "claude-sonnet-5-5", "between_tools", null, 1024), (ModelPreset.Anthropic, "Claude-Opus-5-5", null, "low", 8192),
            (ModelPreset.Anthropic, "claude-sonnet-5-6", null, "low", 8192), (ModelPreset.Anthropic, "claude-opus-5-6", null, "low", 8192),
            (ModelPreset.Openrouter, "anthropic/claude-opus-5.6", null, "low", 8192), (ModelPreset.Openrouter, "anthropic/claude-sonnet-5.5", "between_tools", null, 1024),
        })
        {
            var b = Body(C(p, model));
            Assert.Equal((model, thinking, effort, limit), (model, (string?)b["thinking"]?["type"], (string?)b["output_config"]?["effort"], (int)b["max_tokens"]!));
            b = Body(C(p, model), HTTPModelFeature.ThinkingSetting);
            Assert.Equal((null, null, 8192), (b["thinking"], b["output_config"], (int)b["max_tokens"]!)); // It may think at its default now.
            Assert.Equal(20_000, (int)Body(C(p, model) with { MaxTokens = 20_000 })["max_tokens"]!);
        }
        var c = C(ModelPreset.Anthropic) with { DisableThinking = false, Temperature = 0.2 };
        Assert.Equal((null, 0.2), (Body(c)["thinking"], (double)Body(c)["temperature"]!));
        Assert.Null(Body(c with { Temperature = double.NaN })["temperature"]);
        Assert.Null(Body(C(ModelPreset.Ollama) with { DisableThinking = false })["think"]);
        foreach (var (p, model, effort, limit) in new (ModelPreset, string?, string?, int)[]
        {
            (ModelPreset.Openai, null, "low", 8192), (ModelPreset.Groq, null, "low", 8192), (ModelPreset.Gemini, null, "minimal", 8192), (ModelPreset.Gemini, "gemini-3.8-flash", "low", 8192),
            (ModelPreset.Gemini, "gemini-2.5-flash", "none", 1024), (ModelPreset.Lmstudio, "qwen3-8b", null, 1024),
        })
        {
            var b = Body(C(p, model));
            Assert.Equal((effort, limit), ((string?)b["reasoning_effort"], (int)(b["max_tokens"] ?? b["max_completion_tokens"])!));
            Assert.Equal(p == ModelPreset.Openai, b["max_tokens"] is null);
            Assert.Equal(p == ModelPreset.Openai, b["stream_options"] is not null);
        }
    }

    [Fact]
    public void ImagesPerModel()
    {
        Assert.Contains("image_url", Body(C(ModelPreset.Openai)).ToJsonString());
        foreach (var c in new[] { C(ModelPreset.Groq), C(ModelPreset.Groq, "OpenAI/GPT-OSS-20B"), C(ModelPreset.Deepseek), C(ModelPreset.Ollama) with { SendsImages = false } })
        {
            var b = Encoding.UTF8.GetString(Request(c).Body!);
            Assert.DoesNotContain(Convert.ToBase64String(Jpeg), b);
            Assert.Contains("this model can", b);
        }
        Assert.True(C(ModelPreset.Groq, "meta-models/muse-spark-open").SendsImages);
    }

    [Fact]
    public void Validation()
    {
        static HTTPModelSessionErrorKind? Kind(HTTPModelConfig c) => c.ValidationError()?.Kind;
        Assert.Equal(new(HTTPModelSessionErrorKind.MissingAPIKey, "MiniMax"), C(ModelPreset.Minimax, key: " \n").ValidationError());
        Assert.Equal(new(HTTPModelSessionErrorKind.MissingModel, "api.example.com"), ModelPreset.Custom.MakeConfig(apiKey: Key).ValidationError());
        Assert.Equal(new(HTTPModelSessionErrorKind.InvalidBaseURL, "x.y"), C(ModelPreset.Minimax, url: "ftp://x.y").ValidationError());
        Assert.Equal(HTTPModelSessionErrorKind.UnsupportedBackend, Kind(C(ModelPreset.Minimax) with { Backend = ModelBackend.ClaudeCode }));
        // A key never crosses the internet in the clear; to a server on the user's own network it is their choice.
        Assert.Equal(new(HTTPModelSessionErrorKind.InsecureBaseURL, "203.0.113.7"), C(ModelPreset.CustomOpenAI, url: "http://203.0.113.7:8000/v1").ValidationError());
        Assert.Equal(HTTPModelSessionErrorKind.MissingAPIKey, Kind(C(ModelPreset.CustomOpenAI, url: "http://172.40.1.1/v1", key: "")));
        Assert.Null(Kind(C(ModelPreset.CustomOpenAI, url: "https://203.0.113.7:8000/v1")));
        foreach (var local in new[] { "http://localhost:1234", "http://127.0.0.2", "http://[::1]:8000", "http://gpu-box.local:1234/v1", "http://172.16.0.1", "http://192.168.1.2", "http://10.1.2.3", "http://[fd12:3456::1]:8000", "http://box.lan", "http://gpu-box.local./v1" })
        {
            var c = C(ModelPreset.CustomOpenAI, url: local, key: "");
            Assert.True(HTTPModelConfig.IsLocalNetwork(new(local)), local);
            Assert.Null(Kind(c));
            Assert.True(c.CompactOlderScreens && c.HasSmallContextWindow && c.EffectiveHistoryTokenBudget < 16_384);
        }
        foreach (var remote in new[] { "http://localhost.example.com", "http://api.localai.app/v1", "http://172.32.0.1", "http://10.example.com", "http://203.0.113.7:8000", "https://api.openai.com/v1" })
            Assert.False(HTTPModelConfig.IsLocalNetwork(new(remote)), remote);
    }

    [Theory]
    [InlineData("https://api.openai.com./v1", ModelBackend.OpenAI, "openai", "OpenAI")]
    [InlineData("https://api.groq.com/openai/v1/", ModelBackend.OpenAI, "groq", "Groq")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai", ModelBackend.OpenAI, "gemini", "Google Gemini")]
    [InlineData("http://127.0.0.1:1234", ModelBackend.OpenAI, "lmstudio", "LM Studio")]
    [InlineData("http://127.0.0.1:11434/v1", ModelBackend.OpenAI, "custom-openai", "Ollama")]
    [InlineData("https://api.together.xyz/v1", ModelBackend.OpenAI, "custom-openai", "api.together.xyz")]
    [InlineData("https://api.minimax.io/anthropic/", ModelBackend.AnthropicAPI, "minimax", "MiniMax")]
    [InlineData("https://api.moonshot.cn/anthropic", ModelBackend.AnthropicAPI, "custom", "Kimi")]
    [InlineData("https://openrouter.ai/api", ModelBackend.AnthropicAPI, "openrouter", "OpenRouter")]
    [InlineData("http://gpu-box.lan:11434", ModelBackend.Ollama, "ollama", "Ollama")]
    public void PresetsAndNamesByAddress(string url, ModelBackend backend, string preset, string name)
    {
        Assert.Equal(preset, ModelPreset.Preset(new(url), backend).Id);
        Assert.Equal(name, new HTTPModelConfig(backend, new(url), "m").ProviderName);
    }

    // ---- Decoding

    private static List<Ev> Decode(IEnumerable<byte[]> chunks, Func<SSEMessage, List<Ev>> decode)
    {
        var (splitter, parser, events) = (new LineSplitter(true), new SSEParser(), new List<Ev>());
        void Line(string l) { if (parser.Feed(l) is { } m) events.AddRange(decode(m)); }
        foreach (var c in chunks) foreach (var l in splitter.Push(c)) Line(l);
        if (splitter.Finish() is { } last) Line(last);
        if (parser.Finish() is { } end) events.AddRange(decode(end));
        return events;
    }

    [Fact]
    public void StreamsSurviveAnyChunkBoundary()
    {
        var anthropic = Tape.Start(321, 300) + ": keep-alive\n\n" + Tape.Thinking("secret") + Tape.Block(1) + Tape.Text("type \"café ✓ 日本🙂\"\n", 1) + Tape.Stop(1) + Tape.End(17);
        var openAI = Tape.Role + Tape.Reasoning("secret") + Tape.Say("zażółć🙂\n") + Tape.Finish() + Tape.Usage(321, 17, 300) + Tape.Done;
        var random = new Random(42);
        foreach (var (body, decode) in new (string, Func<SSEMessage, List<Ev>>)[] { (anthropic, StreamDecoders.Anthropic), (openAI, StreamDecoders.OpenAI) })
        {
            var whole = Decode([Encoding.UTF8.GetBytes(body)], decode);
            Assert.Single(whole.OfType<Ev.Text>());
            Assert.Equal((new Ev.Started(), new Ev.Finished()), (whole[0], whole[^1]));
            Assert.Contains(new Ev.StopReason("end_turn"), whole);
            foreach (var variant in new[] { body, body.Replace("\n", "\r\n") })
                for (int round = 0; round < 40; round++)
                {
                    var data = Encoding.UTF8.GetBytes(variant);
                    List<byte[]> chunks = [];
                    for (int at = 0, n; at < data.Length; at += n) { n = Math.Min(round == 0 ? 1 : random.Next(1, 20), data.Length - at); chunks.Add(data[at..(at + n)]); }
                    Assert.Equal(whole, Decode(chunks, decode));
                }
        }
    }

    [Fact]
    public void SSERules()
    {
        var p = new SSEParser();
        foreach (var l in new[] { ": comment", "event: a", "data:one", "data: two", "id: 7", "retry: 100" }) Assert.Null(p.Feed(l));
        Assert.Equal(new SSEMessage("a", "one\ntwo"), p.Feed(""));
        Assert.Null(p.Feed(""));
        p.Feed("data: x");
        Assert.Equal(new SSEMessage(null, "x"), p.Feed("event: b"));
        p.Feed("data: y");
        Assert.Equal(new SSEMessage("b", "y"), p.Finish());
        Assert.Null(p.Finish());
    }

    [Fact]
    public void DecoderDetails()
    {
        static List<Ev> A(string json, string? name = null) => StreamDecoders.Anthropic(new(name, json));
        foreach (var quiet in new[] { """{"type":"content_block_delta","delta":{"type":"input_json_delta","partial_json":"{"}}""", """{"type":"ping"}""", "[DONE]" }) Assert.Empty(A(quiet));
        Assert.Equal(Api(null, "overloaded_error", "Overloaded"), Assert.Throws<HTTPModelException>(() => A("""{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""")).Failure);
        Assert.Throws<HTTPModelException>(() => A("""{"error":{"type":"api_error","message":"boom"}}""", "error"));
        Assert.Equal([new Ev.Usage(new(50, 5)), new Ev.StopReason("stop"), new Ev.Finished()], StreamDecoders.Ollama(Tape.OllamaDone(50, 5)));
        Assert.Equal(Api(null, null, "model 'x' not found"), Assert.Throws<HTTPModelException>(() => StreamDecoders.Ollama("""{"error":"model 'x' not found"}""")).Failure);
        static List<Ev> O(string json) => StreamDecoders.OpenAI(new(null, json));
        Assert.Equal([new Ev.Finished()], O(" [DONE] "));
        Assert.Empty(O(": not json"));
        Assert.Equal([new Ev.Started(), new Ev.StopReason("max_tokens")], O("""{"choices":[{"delta":{"content":null},"finish_reason":"length"}]}"""));
        Assert.Equal([new Ev.Started(), new Ev.StopReason("refusal")], O("""{"choices":[{"delta":{},"finish_reason":"content_filter"}]}"""));
        Assert.Equal([new Ev.Started(), new Ev.Text("ab")], O("""{"choices":[{"delta":{"content":[{"type":"text","text":"a"},{"type":"text","text":"b"}]}}],"error":null}"""));
        Assert.Equal([new Ev.Started(), new Ev.Usage(new(5, 2, 4))], O("""{"choices":[],"usage":{"prompt_tokens":5,"completion_tokens":2,"prompt_cache_hit_tokens":4}}"""));
        Assert.Equal(502, ((Failure.Api)Assert.Throws<HTTPModelException>(() => O("""{"error":{"message":"Upstream","code":502}}""")).Failure).Code);
    }

    [Theory]
    [InlineData("<think>\nclick #4\n</think>\n\nclick #2\ndone", "click #2\ndone", false)]
    [InlineData("\n<think>plan</think>look\n", "look\n", false)]
    [InlineData("click #1\n<think>hmm</think>\ndone", "click #1\ndone", false)]
    [InlineData("click #1\ntype \"a < b\"\n", "click #1\ntype \"a < b\"\n", false)]
    [InlineData("<think>never closed\nclick #9", "", false)]
    [InlineData("click #1\n</think>done", "click #1\ndone", false)]
    [InlineData("I should click #4\n</think>\n\nclick #2\n", "click #2\n", true)]
    [InlineData("click #2\ndone", "click #2\ndone", true)]
    [InlineData("<think>a</think>click #2\n</think>x", "click #2\nx", true)]
    public void ThinkTagsAreFilteredHoweverTheyAreSplit(string text, string expected, bool holds)
    {
        for (int cut = 0; cut <= text.Length; cut++)
        {
            var f = new ThinkTagFilter(holds);
            Assert.Equal(expected, f.Feed(text[..cut]) + f.Feed(text[cut..]) + f.Finish());
        }
        var single = new ThinkTagFilter(holds);
        Assert.Equal(expected, string.Concat(text.Select(c => single.Feed(c.ToString()))) + single.Finish());
    }

    [Fact]
    public void VisibleTextStreamsWithoutDelay()
    {
        var f = new ThinkTagFilter();
        Assert.Equal(["click #1\nclick", " #2\n", "ok"], new[] { "click #1\nclick", " #2\n<thi", "nk>secret</think>ok" }.Select(f.Feed));
        foreach (var m in new[] { "deepseek-r1-distill-qwen-32b", "Qwen/QwQ-32B", "deepseek-reasoner" }) Assert.True(ThinkTagFilter.MayOpenUntagged(m));
        foreach (var m in new[] { "gpt-5.4-mini", "openai/gpt-oss-120b", "llama-r10" }) Assert.False(ThinkTagFilter.MayOpenUntagged(m));
    }

    [Fact]
    public void ModelNamesInLists()
    {
        static List<string>? N(string json, string url = "https://api.openai.com/v1/models") => HTTPModelWire.ModelNames(Encoding.UTF8.GetBytes(json), new(url));
        const string gemini = "https://generativelanguage.googleapis.com/v1beta/openai/models";
        Assert.Equal(["a", "b"], N("""{"data":[{"id":"a"},{"id":" b "}]}"""));
        Assert.Equal(["gemini-3.8-flash"], N("""{"models":[{"name":"models/gemini-3.8-flash"},{"name":"models/"}]}""", gemini));
        Assert.Equal(["models/coder:7b"], N("""{"models":[{"name":"models/coder:7b"}]}""", "http://192.168.1.50:11434/api/tags")); // Only Gemini's prefix goes.
        Assert.Equal(["models/x"], N("""{"data":[{"id":"models/x"}]}""", "https://generativelanguage.googleapis.com.proxy.example/v1/models"));
        Assert.Equal(["a", "b"], N("""["a",{"id":"b"},{"id":""},3]"""));
        Assert.Null(N("""{"error":{"message":"nope"}}"""));
        Assert.Null(N("<html>"));
    }

    // ---- History

    [Fact]
    public void HistoryRules()
    {
        ChatBlock text(string t) => new ChatBlock.Text(t);
        var h = HTTPModelHistory.AppendingUser([new ChatBlock.Jpeg(Jpeg), text("A")], [], false);
        h.Add(HTTPChatMessage.Assistant("r"));
        h = HTTPModelHistory.AppendingUser([new ChatBlock.Jpeg(Jpeg), text("B")], h, false);
        h = HTTPModelHistory.AppendingUser([new ChatBlock.Jpeg(Jpeg), text("C")], h, false);
        var note = text(HTTPModelHistory.OmittedScreenshotNote);
        Assert.Equal([HTTPChatMessage.User(note, text("A")), HTTPChatMessage.Assistant("r"), HTTPChatMessage.User(note, text("B"), new ChatBlock.Jpeg(Jpeg), text("C"))], h);

        List<HTTPChatMessage> pairs = [.. Enumerable.Range(1, 61).SelectMany(i => new[] { HTTPChatMessage.User("u" + i), HTTPChatMessage.Assistant("a" + i) })];
        Assert.Equal(120, HTTPModelHistory.Trimmed(pairs[..120], 60, 50).Count);
        var trimmed = HTTPModelHistory.Trimmed([.. pairs, HTTPChatMessage.User("u62")], 60, 50);
        Assert.Equal((99, "u13", "u62"), (trimmed.Count, trimmed[0].JoinedText, trimmed[^1].JoinedText));

        List<HTTPChatMessage> big = [.. Enumerable.Range(1, 20).SelectMany(i => new[] { HTTPChatMessage.User(new string('x', 3000)), HTTPChatMessage.Assistant("a") }), HTTPChatMessage.User("latest")];
        Assert.Equal(big, HTTPModelHistory.Fitted(big, 100_000));
        var fitted = HTTPModelHistory.Fitted(big, 10_000);
        Assert.True(HTTPModelHistory.EstimatedTokens(fitted) <= 7_500 && fitted[0].Role == ChatRole.User && fitted[^1] == big[^1]);
        Assert.Equal([big[^1]], HTTPModelHistory.Fitted(big, 1));
    }

    [Fact]
    public void OlderScreensAreCompactedBeforeTurnsAreDropped()
    {
        var screen = HTTPModelSessionTests.Screen("Mail", 110);
        List<HTTPChatMessage> h = [HTTPChatMessage.User(HTTPModelSessionTests.Screen("Mail", 110, "email Sam"))];
        for (int i = 0; i < 6; i++) { h.Add(HTTPChatMessage.Assistant("look\n")); h.Add(HTTPChatMessage.User(screen)); }
        int size = HTTPModelHistory.EstimatedTokens(h);
        Assert.Equal(h, HTTPModelHistory.Budgeted(h, size));
        var half = HTTPModelHistory.Budgeted(h, size / 2);
        Assert.Equal(h.Count, half.Count);
        Assert.True(HTTPModelHistory.EstimatedTokens(half) <= size / 2);
        Assert.Equal(h[^1], half[^1]);
        Assert.True(HTTPModelHistory.Budgeted(h, HTTPModelHistory.EstimatedTokens([h[^1]]) + 50).Count < h.Count);
        var compact = HTTPModelHistory.CompactScreens(h[0].JoinedText);
        foreach (var kept in new[] { "<screen time=", "app: Mail  window: \"W\"", HTTPModelHistory.OmittedElementsNote, "- clicked #3 'Go'", "</screen>" }) Assert.Contains(kept, compact);
        foreach (var gone in new[] { "#7 button", "menu: ", "running apps" }) Assert.DoesNotContain(gone, compact);
        Assert.EndsWith("<user>email Sam</user>", compact);
        Assert.Equal(compact, HTTPModelHistory.CompactScreens(compact));
        Assert.Equal("no screen #1", HTTPModelHistory.CompactScreens("no screen #1"));
    }

    // ---- Errors

    [Fact]
    public void MessagesNeverContainTheKey()
    {
        var c = C(ModelPreset.Minimax, key: $"  {Key}\n");
        foreach (var status in new[] { 400, 401, 403, 404, 429, 500, 529 })
            foreach (var body in new[] { Tape.ErrorBody("invalid_request_error", "bad key " + Key), """{"error":{"message":"key mm-test-KEY-01234… is not valid"}}""", $"plain {Key} text", $$$"""{"base_resp":{"status_code":2013,"status_msg":"invalid params, key={{{Key}}}"}}""" })
                Assert.DoesNotContain("mm-test-KEY", Message(HTTPModelErrors.Failure(status, body), c));
        Assert.Equal("x [redacted] y", HTTPModelErrors.Redacted($"x {Key} y", Key));
        Assert.Null(HTTPModelErrors.Redacted("x mm-test-KEY-0123 y", Key));
        Assert.Null(HTTPModelErrors.SanitizedDetail("<html><body>502</body></html>", Key));
        Assert.Equal(240, HTTPModelErrors.SanitizedDetail(new('a', 500), Key)!.Length);
    }

    [Fact]
    public void ProviderErrors()
    {
        foreach (var (p, status, body, expected) in new[]
        {
            (ModelPreset.Openai, 401, """{"error":{"message":"Incorrect API key provided","type":"invalid_request_error","code":"invalid_api_key"}}""", "OpenAI rejected the API key (invalid api key)"),
            (ModelPreset.Gemini, 400, """[{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT"}}]""", "Google Gemini rejected the API key"),
            (ModelPreset.Gemini, 403, """{"error":{"code":403,"message":"PERMISSION_DENIED","status":"PERMISSION_DENIED"}}""", "Google Gemini rejected the API key"),
            (ModelPreset.Openai, 404, """{"error":{"message":"The model does not exist","code":"model_not_found"}}""", "OpenAI couldn't find the model \"gpt-5.4-mini\" (404)"),
            (ModelPreset.Openai, 429, """{"error":{"message":"Rate limit reached","code":"rate_limit_exceeded"}}""", "OpenAI is rate limiting requests (429)"),
            (ModelPreset.Openai, 429, """{"error":{"message":"You exceeded your current quota","type":"insufficient_quota","code":"insufficient_quota"}}""", "can't pay for gpt-5.4-mini"),
            (ModelPreset.Gemini, 503, """[{"error":{"code":503,"message":"The model is overloaded.","status":"UNAVAILABLE"}}]""", "Google Gemini is temporarily unavailable (503)"),
            (ModelPreset.Openrouter, 402, """{"error":{"code":402,"message":"Insufficient credits"}}""", "OpenRouter says the account can't pay"),
        }) Assert.Contains(expected, Message(HTTPModelErrors.Failure(status, body), C(p)));
        Assert.StartsWith("MiniMax rejected the API key", Message(Api(null, null, "login fail", 1004), C(ModelPreset.Minimax)));
        Assert.Contains("can't pay", Message(Api(null, null, "insufficient balance", 1008), C(ModelPreset.Minimax)));
    }

    [Fact]
    public void GoogleSaysWhichLimitWasReached()
    {
        static string Limit(string quota, string more = "") => $$$"""[{"error":{"code":429,"message":"You exceeded your current quota.{{{more}}}","status":"RESOURCE_EXHAUSTED","details":[{"@type":"type.googleapis.com/google.rpc.QuotaFailure","violations":[{"quotaId":"{{{quota}}}"}]},{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"34.07s"}]}}]""";
        string Say(string body, int status = 429) => Message(HTTPModelErrors.Failure(status, body), C(ModelPreset.Gemini, "gemini-helium"));
        Assert.Contains("Try again in 35 s", Say(Limit("GenerateRequestsPerMinutePerProjectPerModel-FreeTier")));
        Assert.Contains("Today’s Google limit for gemini-helium", Say(Limit("GenerateRequestsPerDayPerProjectPerModel-FreeTier")));
        Assert.Contains("Today’s Google limit", Say("""{"error":{"code":"quota_exceeded","message":"Daily quota exceeded."}}"""));
        Assert.Contains("for free", Say(Limit("GenerateRequestsPerDayPerProjectPerModel-FreeTier", "\\n* Quota exceeded for metric: generativelanguage.googleapis.com/generate_content_free_tier_requests, limit: 0, model: gemini-helium")));
        Assert.Contains("rate limiting requests (429)", Say("""{"error":{"code":429,"message":"Slow down","status":"RESOURCE_EXHAUSTED"}}"""));
        Assert.Contains("can't pay for gemini-helium", Say("""{"error":{"code":402,"message":"Your prepay balance is depleted.","status":"FAILED_PRECONDITION"}}""", 402));
        Assert.Contains("verification", Say("""{"error":{"code":403,"message":"Your project requires verification.","status":"PERMISSION_DENIED"}}""", 403));
        // Another provider's words stay its own.
        Assert.DoesNotContain("Google", Message(HTTPModelErrors.Failure(429, """{"error":{"code":"quota_exceeded","message":"x"}}"""), C(ModelPreset.Openai)));
        // Winter and summer, midnight in California.
        Assert.Equal(DateTimeOffset.Parse("2026-12-24T08:00Z"), GoogleQuota.NextDay(DateTimeOffset.Parse("2026-12-23T23:30+01:00")));
        Assert.Equal(DateTimeOffset.Parse("2026-07-01T07:00Z"), GoogleQuota.NextDay(DateTimeOffset.Parse("2026-07-01T06:59Z")));
    }

    [Fact]
    public void RejectedFeatures()
    {
        static HTTPModelFeature? R(string message, HTTPModelConfig c, int status = 400, params HTTPModelFeature[] off) => Api(status, "invalid_request_error", message).RejectedFeature(Plan(c, off));
        Assert.Equal(HTTPModelFeature.ReasoningEffort, R("Budget 0 is invalid. This model only works in thinking mode.", C(ModelPreset.Gemini)));
        Assert.Equal(HTTPModelFeature.ReasoningEffort, R("reasoning_effort must be one of low, medium, high", C(ModelPreset.Gemini), 422));
        Assert.Null(R("reasoning_effort must be one of low", C(ModelPreset.Gemini), 400, HTTPModelFeature.ReasoningEffort, HTTPModelFeature.Images));
        const string tokens = "Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.";
        var azure = C(ModelPreset.CustomOpenAI, "o9-mini", "https://x.openai.azure.com/openai/v1");
        Assert.Equal(HTTPModelFeature.MaxTokensField, R(tokens, azure));
        Assert.Null(R(tokens, azure, 400, HTTPModelFeature.MaxTokensField));
        Assert.Null(R(tokens, C(ModelPreset.Openai)));
        Assert.Null(R(tokens, C(ModelPreset.Minimax)));
        Assert.Equal(HTTPModelFeature.Images, R("'messages.1' : for 'role:user' the following must be satisfied[('messages.1.content' : value must be a string)]", C(ModelPreset.Groq, "some-text-model")));
        foreach (var m in new[] { "output_config: Extra inputs are not permitted", "unknown field: effort" }) Assert.Equal(HTTPModelFeature.ThinkingSetting, R(m, C(ModelPreset.Openrouter, "anthropic/claude-sonnet-5.6")));
        foreach (var m in new[] { "Unrecognized request argument supplied: reasoning_effort", "Unsupported parameter: 'reasoning_effort' is not supported with this model.", "reasoning_effort: Extra inputs are not permitted" })
            Assert.True(Api(400, null, m).RejectsParameterItself, m);
        foreach (var m in new[] { "Budget 0 is invalid.", "Unsupported value: 'minimal'", "Unsupported value: 'reasoning_effort' does not support 'none' with this model." })
            Assert.False(Api(400, null, m).RejectsParameterItself, m);
    }

    [Fact]
    public void DataRetentionIsOnlyAnthropicsOwnOpus()
    {
        const string must = "your organization or workspace must have data retention enabled.";
        static HTTPModelErrorReason? Why(HTTPModelConfig c, int status, string m) => HTTPModelErrors.ReasonFor(new HTTPModelException(HTTPModelErrors.Failure(status, Tape.ErrorBody("invalid_request_error", m))), c);
        var opus = C(ModelPreset.Anthropic, "claude-opus-5-6");
        Assert.Equal(HTTPModelErrorReason.DataRetentionRequired, Why(opus, 400, must));
        foreach (var c in new[] { C(ModelPreset.Anthropic, "claude-sonnet-5-6"), C(ModelPreset.Anthropic, "claude-opus-5-60"), C(ModelPreset.Openrouter, "anthropic/claude-opus-5.6"), C(ModelPreset.Custom, "claude-opus-5-6", "https://api.anthropic.com") }) Assert.Null(Why(c, 400, must));
        foreach (var status in new[] { 401, 403, 500 }) Assert.Null(Why(opus, status, must));
        foreach (var m in new[] { "max_tokens invalid", "invalid api key: must have data retention enabled", "Invalid parameter: data retention window is unsupported" }) Assert.Null(Why(opus, 400, m));
    }

    [Fact]
    public void RedirectsStayWithinTheOrigin()
    {
        static bool Same(string a, string b) => HTTPModelTransport.IsSameOrigin(new(a), new(b));
        Assert.True(Same("https://api.example.com/v1", "https://API.example.com.:443/v1/"));
        foreach (var (a, b) in new[] { ("https://api.example.com/v1", "https://evil.example/v1"), ("https://api.example.com/v1", "http://api.example.com/v1"), ("http://localhost:1/v1", "http://127.0.0.1:1/v1"), ("http://localhost:1/v1", "http://localhost:2/v1") }) Assert.False(Same(a, b));
    }

    // ---- Effort and retries

    [Fact]
    public void Ladder()
    {
        Assert.Equal(["minimal", "low", "minimal", null, null, null], new[] { "none", "minimal", "NONE", "low", "medium", null }.Select(ReasoningEffortLadder.Next));
        foreach (var (model, start) in new[] { ("gemini-3.8-flash", "low"), ("gemini-3.10-flash", "low"), ("gemini-3.5-flash-lite", "minimal"), ("gemini-4-hydrogen", "low"), ("gemini-helium", "minimal"), ("models/gemini-helium", "minimal"), ("gemma-4-31b-it", "none"), ("models/gemini-4.1-pro", "low"), ("gemini-2.5-flash", "none"), ("gemini-3-pro", "none") })
            Assert.Equal(start, ReasoningEffortLadder.Start(model, "none", ModelPreset.Gemini.BaseURL));
        Assert.Equal("none", ReasoningEffortLadder.Start("gemini-3.8-flash", "none", new("https://openrouter.ai/api/v1")));
        Assert.Null(ReasoningEffortLadder.Start("gemini-3.8-flash", null, ModelPreset.Gemini.BaseURL));
        foreach (var (configured, remembered, resolved) in new[] { ("none", "low", "low"), ("none", null, "none"), ("low", "minimal", "low"), ("high", "low", "high"), (null, "low", null) })
            Assert.Equal(resolved, ReasoningEffortLadder.Resolved(configured, remembered));
    }

    [Fact]
    public void RetryRules()
    {
        var policy = new HTTPRetryPolicy { Jitter = () => 1 };
        double? D(Failure f, double? after = null, int attempt = 0, double elapsed = 0, bool local = false) =>
            policy.RetryDelay(f, after is { } a ? TimeSpan.FromSeconds(a) : null, attempt, TimeSpan.FromSeconds(elapsed), local)?.TotalMilliseconds;
        foreach (var f in new Failure[] { Api(500), Api(502), Api(503), Api(504), Api(529), Api(null, "overloaded_error"), Api(null, "UNAVAILABLE"), new Failure.Truncated(), new Failure.Transport(TransportError.CannotConnect), new Failure.Transport(TransportError.Tls), new Failure.Transport(TransportError.DnsLookupFailed) })
            Assert.Equal((400, 1200), (D(f), D(f, attempt: 1)));
        Assert.Equal(0, D(new Failure.Transport(TransportError.ConnectionLost)));
        foreach (var f in new Failure[] { Api(400), Api(401), Api(402), Api(403), Api(404), Api(413), Api(429), Api(null, "authentication_error"), new Failure.Transport(TransportError.TimedOut), new Failure.Transport(TransportError.Offline), new Failure.Redirected("x"), new Failure.InvalidRequest(), new Failure.InvalidResponse(), new Failure.EmptyReply(null) })
            Assert.Null(D(f));
        Assert.Null(D(new Failure.Transport(TransportError.CannotConnect), local: true));
        Assert.Equal((null, 3000, null), (D(Api(429), 30), D(Api(429), 3), D(Api(429), 2, elapsed: 5)));
        Assert.Equal((null, null, 400), (D(Api(503), attempt: 2), D(Api(503), elapsed: 5.7), D(Api(503), elapsed: 5.5)));
        Assert.Null(HTTPRetryPolicy.None.RetryDelay(Api(503), null, 0, default));
        Assert.Equal([2000, 1500, null, null, null, 86_400_000], new[] { "2", " 1.5 ", "Wed, 21 Oct 2026 07:28:00 GMT", "-1", null, "99999999999999999999" }.Select(h => HTTPRetryPolicy.ParseRetryAfter(h)?.TotalMilliseconds));
    }

    // ---- Addresses keys belong to

    [Fact]
    public void KeyBindings()
    {
        static KeyBinding? B(string url, string provider = "custom") => KeyBinding.Create(provider, new(url));
        var plain = B("https://api.example.com/anthropic")!;
        Assert.Equal(plain, B("HTTPS://API.Example.com.:443/v1?x=1"));
        Assert.Equal(("https://api.example.com", "http://192.168.1.4:8000"), (plain.Address, B("http://192.168.1.4:8000/v1")!.Address));
        foreach (var other in new[] { B("http://api.example.com"), B("https://api.example.com:8443"), B("https://api.example.com.evil.test"), B("https://api.example.com", "openai") }) Assert.NotEqual(plain, other);
        Assert.Null(B("ftp://api.example.com"));
        Assert.Null(B("file:///tmp/x"));
        var saved = B("https://user:hunter2@gw.example.com/v1?key=secret")!;
        Assert.Equal(saved, KeyBinding.Decode(saved.Encoded));
        Assert.DoesNotContain("hunter2", saved.Encoded);
        Assert.DoesNotContain("secret", saved.Encoded);
        Assert.Null(KeyBinding.Decode("not json"));
        var identity = ConnectionIdentities.Create("custom", new("https://u:hunter2@gw.example/v1?key=secret"), 1);
        Assert.DoesNotContain("hunter2", identity.ToString());
        Assert.DoesNotContain("secret", identity.ToString());
        Assert.False(ConnectionIdentity.Continues(identity, ConnectionIdentities.Create("custom", new("https://other.example/v1"), 1)));
    }
}

public sealed class StringsTests
{
    /// <summary>No text this project shows may speak of another system's programs.</summary>
    [Fact]
    public void EveryKeyUsedHereIsTranslatedAndSpeaksOfWindows()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Hyperglide.Backends"))) root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException();
        var source = string.Concat(Directory.GetFiles(Path.Combine(root, "src", "Hyperglide.Backends"), "*.cs").Select(File.ReadAllText));
        var keys = System.Text.RegularExpressions.Regex.Matches(source, @"""([a-z_0-9]+(?:\.[a-z_0-9]+)+)""").Select(m => m.Groups[1].Value)
            .Concat(ModelPreset.All.SelectMany(p => new[] { $"preset.{p.Id.Replace('-', '_')}.note" })).Distinct().ToList();
        int known = 0;
        try
        {
            foreach (var language in new[] { InterfaceLanguage.English, InterfaceLanguage.Polish })
            {
                L10n.SetSelection(language);
                foreach (var key in keys)
                {
                    var text = L10n.Tr(key);
                    if (text == key) continue; // Not a text key: a file or method name.
                    known++;
                    foreach (var foreign in new[] { "Mac", "macOS", "Terminal", "Keychain", "Pęk", "pęk", "Finder", "⌘", "Homebrew", "brew " }) Assert.False(text.Contains(foreign), $"{language} {key}: {text}");
                }
            }
        }
        finally { L10n.SetSelection(InterfaceLanguage.English); }
        Assert.True(known > 150, known + " keys");
        var (en, pl) = (Keys("en"), Keys("pl"));
        Assert.Equal(en, pl);
        List<string> Keys(string l) => [.. JsonNode.Parse(File.ReadAllText(Path.Combine(root, "src", "Hyperglide.Backends", "Strings", $"backends.{l}.json")))!.AsObject().Select(p => p.Key).Order()];
    }
}
