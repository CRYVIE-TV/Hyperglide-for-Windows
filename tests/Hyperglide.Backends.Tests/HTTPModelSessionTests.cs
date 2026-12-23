using System.Text;
namespace Hyperglide.Backends.Tests;
using static StubResponse;

public sealed class HTTPModelSessionTests : IDisposable
{
    private const string Key = "mm-test-KEY-0123456789abcdef", KeyB = "sk-test-KEY-BBBBBBBBBBBB";
    private static readonly byte[] Jpeg1 = [0xFF, 0xD8, 0xFF, 1], Jpeg2 = [0xFF, 0xD8, 0xFF, 2];
    private static string B64(byte[] b) => Convert.ToBase64String(b);
    private readonly StubServer server = new();
    private readonly List<ModelEvent> events = [];
    private HTTPModelConfig? config = ModelPreset.Minimax.MakeConfig(apiKey: Key, systemPrompt: "SYSTEM PROMPT");
    private Exception? configError;
    private HTTPModelSession session = null!;
    private Dictionary<string, string> efforts = [];
    private readonly List<TimeSpan> waits = [];

    public void Dispose() => session?.Shutdown();
    private HTTPModelSession Make()
    {
        session = new(() => configError is { } e ? throw e : config, server.Client, new(() => efforts, d => efforts = d))
        { RetryPolicy = HTTPRetryPolicy.None, RetrySleep = (t, _) => { waits.Add(t); return Task.CompletedTask; }, EventHandler = events.Add };
        return session;
    }
    private void Run(Func<Task> body) => Pump.Run(async () => { Make(); await body(); });
    private void Retries() => session.RetryPolicy = new() { Jitter = () => 1 };
    private List<TurnResult> Results => [.. events.OfType<ModelEvent.Result>().Select(r => r.Turn)];
    private List<ModelEvent> TurnEvents => [.. events.Where(e => e is not ModelEvent.Initialized)];
    private string Deltas => string.Concat(events.OfType<ModelEvent.TextDelta>().Select(t => t.Text));
    private Task ForResults(int n) => Wait.Until($"{n} results", () => Results.Count >= n);
    private async Task<TurnResult> Turn(string text = "go", byte[]? image = null)
    {
        int n = Results.Count;
        session.Send(text, image, null);
        await ForResults(n + 1);
        return Results[^1];
    }
    private async Task<string> Failing(StubResponse answer, string reason = TurnResult.ModelApiErrorReason)
    {
        server.Enqueue(answer);
        var r = await Turn();
        Assert.Equal((true, "error", reason), (r.IsError, r.Subtype, r.TerminalReason));
        Assert.Equal(new ModelEvent.Assistant(r.Text!, true), events[events.FindLastIndex(e => e is ModelEvent.Result) - 1]);
        Assert.DoesNotContain(Key, r.Text);
        return r.Text!;
    }

    // ---- Streaming, requests and history

    [Fact]
    public void AStreamedTurnDeliversOrderedEventsAndOneResult() => Run(async () =>
    {
        server.Enqueue(Chunked(Tape.Start(321, 300) + Tape.Thinking("secret") + Tape.Block(1) + Tape.Text("click #3\n", 1) + Tape.Text("type \"żółć🙂\"\n", 1) + Tape.Text("done", 1) + Tape.Stop(1) + Tape.End(17), 5));
        session.Send("hello", null, null);
        Assert.True(session.IsRunning);
        Assert.Empty(events); // Nothing is delivered from inside Send.
        await ForResults(1);
        Assert.Equal(config!.Model, Assert.IsType<ModelEvent.Initialized>(events[0]).Model);
        const string all = "click #3\ntype \"żółć🙂\"\ndone";
        Assert.Equal([new ModelEvent.MessageStart(), new ModelEvent.TextDelta("click #3\n"), new ModelEvent.TextDelta("type \"żółć🙂\"\n"), new ModelEvent.TextDelta("done"),
            new ModelEvent.MessageStop(), new ModelEvent.Assistant(all, false), new ModelEvent.Result(Results[0])], TurnEvents);
        var r = Results[0];
        Assert.Equal((false, "success", all, 321, 17, 300, "completed"), (r.IsError, r.Subtype, r.Text, r.InputTokens, r.OutputTokens, r.CacheReadTokens, r.TerminalReason));
        Assert.NotNull(r.DurationMs);
        await Wait.Settle();
        Assert.Single(Results);
    });

    [Fact]
    public void AnthropicRequest() => Run(async () =>
    {
        await Turn("open", Jpeg1);
        var r = Assert.Single(server.Chats);
        Assert.Equal("https://api.minimax.io/anthropic/v1/messages", r.Url.AbsoluteUri);
        Assert.Equal((Key, "2023-06-01", "application/json", null), (r["x-api-key"], r["anthropic-version"], r["Content-Type"], r["Authorization"]));
        Assert.Equal((1024, true, "SYSTEM PROMPT", "disabled"), ((int)r.Json["max_tokens"]!, (bool)r.Json["stream"]!, (string)r.Json["system"]!, (string)r.Json["thinking"]!["type"]!));
        Assert.Null(r.Json["temperature"]);
        Assert.DoesNotContain("cache_control", r.Body);
        var content = r.Messages.Single()["content"]!.AsArray();
        Assert.Equal(["image", "text"], content.Select(c => (string)c!["type"]!)); // The screenshot goes before the text.
        Assert.Equal(("base64", "image/jpeg", B64(Jpeg1)), ((string)content[0]!["source"]!["type"]!, (string)content[0]!["source"]!["media_type"]!, (string)content[0]!["source"]!["data"]!));
    });

    [Fact]
    public void TheExampleGoesFirstButNotIntoTheHistoryAndOnlyTheNewestImageStays() => Run(async () =>
    {
        config = config! with { ExampleUser = "EXAMPLE", ExampleReply = "look" };
        server.Enqueue(SSE(Tape.Reply("look\n")));
        await Turn("A", Jpeg1);
        await Turn("B", Jpeg2);
        var last = server.Chats[1];
        Assert.Equal(["user", "assistant", "user", "assistant", "user"], last.Roles);
        Assert.Equal(["EXAMPLE", "look", HTTPModelHistory.OmittedScreenshotNote + "|A", "look\n", "B"], last.Texts);
        Assert.DoesNotContain(B64(Jpeg1), last.Body);
        Assert.Contains(B64(Jpeg2), last.Body);
        Assert.Equal(4, session.HistorySnapshot.Count);
    });

    [Fact]
    public void QueuedSendsRunOneAtATimeAndEachGetsOneResult() => Run(async () =>
    {
        var gate = new TaskCompletionSource();
        server.Enqueue(Gated(Tape.Start() + Tape.Block() + Tape.Text("first\n"), gate, Tape.Stop() + Tape.End()), JSON(500, Tape.ErrorBody("api_error", "x")), SSE(Tape.Reply("third")));
        foreach (var t in new[] { "1", "2", "3" }) session.Send(t, null, null);
        await Wait.Until("first delta", () => Deltas == "first\n");
        await Wait.Settle();
        Assert.Equal((1, 2), (server.Chats.Count, session.QueuedTurnCount));
        gate.SetResult();
        await ForResults(3);
        Assert.Equal([false, true, false], Results.Select(r => r.IsError));
        Assert.Equal(["1", "first\n", "2|3"], server.Chats[2].Texts); // The failed turn left no reply: roles still alternate.
    });

    [Fact]
    public void AnInterruptKeepsThePartialTextAndDeliversNothingMore() => Run(async () =>
    {
        var gate = new TaskCompletionSource();
        server.Enqueue(Gated(Tape.Start() + Tape.Block() + Tape.Text("click #1\ncli"), gate, Tape.Text("ck #2\n") + Tape.Stop() + Tape.End()));
        session.Send("A", null, null);
        await Wait.Until("partial text", () => Deltas.Length > 0);
        int before = events.Count;
        session.Interrupt();
        Assert.Equal(before, events.Count);
        Assert.False(session.HasActiveTurn);
        await ForResults(1);
        gate.SetResult();
        await Wait.Settle();
        Assert.Equal(before + 2, events.Count);
        Assert.IsType<ModelEvent.MessageStop>(events[before]);
        Assert.Equal((false, "interrupted", "interrupted", "click #1\ncli"), (Results[0].IsError, Results[0].Subtype, Results[0].TerminalReason, Results[0].Text));
        await Turn("B");
        Assert.Equal(["A", "click #1\ncli", "B"], server.Chats[1].Texts);
        session.Interrupt(); // Idle: nothing.
        await Wait.Settle();
        Assert.Equal(2, Results.Count);
    });

    [Fact]
    public void AnInterruptBeforeAnyOutputMergesTheNextMessageAndNowInterrupts() => Run(async () =>
    {
        var gate = new TaskCompletionSource();
        server.Enqueue(new StubResponse(200, "text/event-stream", StubResponse.Wait(gate)));
        session.Send("A", Jpeg1, null);
        await Wait.Until("the request", () => server.Chats.Count == 1);
        session.Send("B", Jpeg2, MessagePriority.Now);
        await ForResults(2);
        Assert.Equal(["interrupted", "success"], Results.Select(r => r.Subtype));
        Assert.IsType<ModelEvent.Result>(TurnEvents[0]); // No MessageStop: no message had started.
        Assert.Equal([HTTPModelHistory.OmittedScreenshotNote + "|A|B"], server.Chats[1].Texts);
    });

    [Fact]
    public void PromptCachingMarksTheSystemPromptAndTheLastUserBlock() => Run(async () =>
    {
        config = ModelPreset.Anthropic.MakeConfig(apiKey: Key, systemPrompt: "SYS");
        await Turn("A");
        await Turn("B", Jpeg1);
        var r = server.Chats[1];
        Assert.Equal("ephemeral", (string)r.Json["system"]![0]!["cache_control"]!["type"]!);
        Assert.Equal("ephemeral", (string)r.Messages[2]["content"]![1]!["cache_control"]!["type"]!);
        Assert.Equal(3, r.Body.Split("cache_control").Length);
    });

    [Fact]
    public void TheHistoryIsCappedAndStaysWithinItsBudget() => Run(async () =>
    {
        (session.HistoryTurnLimit, session.HistoryTrimTarget) = (3, 2);
        for (int i = 1; i <= 4; i++) { server.Enqueue(SSE(Tape.Reply("r" + i))); await Turn("u" + i); }
        Assert.Equal(["u3", "r3", "u4"], server.Chats[3].Texts);
        config = config! with { HistoryTokenBudget = 4_000 };
        session.Restart(null);
        (session.HistoryTurnLimit, session.HistoryTrimTarget) = (60, 50);
        for (int i = 0; i < 4; i++) await Turn(Screen("mail", 110, i == 0 ? "email Sam" : null));
        var last = server.Chats[^1];
        Assert.Equal(7, last.Messages.Count);
        Assert.EndsWith("<user>email Sam</user>", last.Texts[0]);
        Assert.DoesNotContain("#50 button", last.Texts[0]);
        Assert.Contains("#50 button", last.Texts[6]);
        Assert.False(session.KeepsEarlierScreens);
    });

    internal static string Screen(string app, int elements, string? task = null) => $"<screen time=\"12:00\">\napp: {app}  window: \"W\"\nelements:\n"
        + string.Concat(Enumerable.Range(1, elements).Select(i => $"#{i} button \"Button number {i}\" @{i},{i * 7}\n")) + "menu: File\nrunning apps: a, b\nresults of your last commands:\n- clicked #3 'Go'\n</screen>"
        + (task is null ? "" : $"\n<user>{task}</user>");

    // ---- Failures

    [Fact]
    public void FailuresAreExplained() => Run(async () =>
    {
        const string auth = "MiniMax rejected the API key (invalid api key). Check it in Hyperglide Settings.";
        Assert.Equal(auth, await Failing(JSON(401, Tape.ErrorBody("authentication_error", "invalid api key " + Key))));
        Assert.True(Results[^1].LooksLikeAuthError);
        Assert.Equal(auth, await Failing(JSON(200, """{"base_resp":{"status_code":1004,"status_msg":"login fail: Please carry the API secret key"}}""")));
        Assert.Equal("MiniMax is rate limiting requests (429). Wait a moment, then try again. Details: Too many requests", await Failing(JSON(429, Tape.ErrorBody("rate_limit_error", "Too many requests"))));
        Assert.False(Results[^1].LooksLikeAuthError);
        Assert.Equal("MiniMax had a server error (HTTP 502). Try again in a moment.", await Failing(new(502, "text/html", Data("<html><body>Bad gateway</body></html>"))));
        Assert.Equal("MiniMax is overloaded right now. Try again in a moment.", await Failing(JSON(529, Tape.ErrorBody("overloaded_error", "Overloaded"))));
        Assert.Equal("MiniMax didn't respond within 60 s. Check your internet connection and try again.", await Failing(Failure(new TimeoutException())));
        Assert.Equal("The connection to MiniMax was lost. Try again.", await Failing(new(200, "text/event-stream", Data(Tape.Start() + Tape.Block()), Fail(new HttpIOException(HttpRequestError.ResponseEnded)))));
        Assert.Equal("MiniMax closed the connection before the reply finished. Try again.", await Failing(SSE(Tape.Start() + Tape.Block() + Tape.Text("click #1\n"))));
        Assert.Equal(config!.Model + " used up its 1024 output tokens without replying. Try again.", await Failing(SSE(Tape.Start() + Tape.Thinking("only thinking") + Tape.End(reason: "max_tokens"))));
        Assert.Equal(9, server.Chats.Count);
    });

    [Fact]
    public void AStreamErrorKeepsThePartialText() => Run(async () =>
    {
        Assert.Equal("MiniMax is overloaded right now. Try again in a moment.", await Failing(SSE(Tape.Start() + Tape.Block() + Tape.Text("click #1\n") + Tape.Error("overloaded_error", "Overloaded"))));
        Assert.DoesNotContain(new ModelEvent.MessageStop(), events);
        Assert.Equal([HTTPChatMessage.User("go"), HTTPChatMessage.Assistant("click #1\n")], session.HistorySnapshot);
    });

    [Fact]
    public void ASilentServerTimesOut() => Run(async () =>
    {
        config = config! with { RequestTimeout = TimeSpan.FromMilliseconds(100) };
        Assert.Contains("didn't respond within", await Failing(new(200, "text/event-stream", StubResponse.Wait(new()))));
    });

    [Fact]
    public void JsonRepliesAndReasoningWithoutTags() => Run(async () =>
    {
        server.Enqueue(JSON(200, """{"type":"message","stop_reason":"end_turn","content":[{"type":"thinking","thinking":"x"},{"type":"text","text":"click #2\ndone"}],"usage":{"input_tokens":50,"output_tokens":6}}"""));
        var r = await Turn();
        Assert.Equal(("click #2\ndone", 50), (r.Text, r.InputTokens));
        config = ModelPreset.CustomOpenAI.MakeConfig("some-model", baseURL: new("http://localhost:8080/v1"));
        server.Enqueue(JSON(200, """{"object":"chat.completion","choices":[{"index":0,"message":{"role":"assistant","content":"thinking: click #9\n</think>\nclick #2\n"},"finish_reason":"stop"}],"usage":{"prompt_tokens":9,"completion_tokens":1}}"""));
        r = await Turn();
        Assert.Equal(("click #2\n", 9), (r.Text, r.InputTokens));
        config = ModelPreset.CustomOpenAI.MakeConfig("deepseek-r1-distill-qwen-32b", baseURL: new("http://192.168.1.40:8000/v1"));
        server.Enqueue(SSE(Tape.Role + Tape.Say("I should type \"hunter2\"\n") + Tape.Say("type \"hunter2\"\n</thi") + Tape.Say("nk>\n\nclick #2\n") + Tape.Finish() + Tape.Done));
        Assert.Equal("click #2\n", (await Turn()).Text);
        config = ModelPreset.Groq.MakeConfig("qwen/qwen3-32b", Key);
        server.Enqueue(Chunked(Tape.Role + Tape.Say("<think>\nclick #4\n</think>\n\nclick #2\n") + Tape.Say("done") + Tape.Finish() + Tape.Done, 5));
        Assert.Equal("click #2\ndone", (await Turn()).Text);
        Assert.DoesNotContain("hunter2", Deltas);
        Assert.Equal(HTTPChatMessage.Assistant("click #2\ndone"), session.HistorySnapshot[^1]);
    });

    [Fact]
    public void RejectedFeaturesAreDroppedOnceAndRemembered() => Run(async () =>
    {
        server.Enqueue(JSON(400, Tape.ErrorBody("invalid_request_error", "thinking.type: 'disabled' is not supported for this model")));
        Assert.False((await Turn()).IsError);
        await Turn();
        Assert.Equal([true, false, false], server.Chats.Select(r => r.Json["thinking"] is not null));

        config = ModelPreset.Openai.MakeConfig(apiKey: Key);
        server.Enqueue(JSON(400, """{"error":{"message":"Invalid content type. image_url is only supported by certain models.","type":"invalid_request_error"}}"""));
        await Turn("A", Jpeg1);
        await Turn("B", Jpeg2);
        Assert.Equal([true, false, false], server.Chats.Skip(3).Select(r => r.Body.Contains("image_url")));
        Assert.Equal(HTTPChatMessage.User(new ChatBlock.Text(HTTPModelHistory.ImageUnsupportedNote), new ChatBlock.Text("A")), session.HistorySnapshot[0]);

        config = ModelPreset.CustomOpenAI.MakeConfig("o9-mini", Key, baseURL: new("https://x.openai.azure.com/openai/v1"));
        server.Enqueue(JSON(400, """{"error":{"message":"Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.","type":"invalid_request_error"}}"""));
        await Turn();
        await Turn();
        Assert.Equal([(true, false), (false, true), (false, true)], server.Chats.Skip(6).Select(r => (r.Json["max_tokens"] is not null, r.Json["max_completion_tokens"] is not null)));
    });

    [Fact]
    public void ACrossOriginRedirectNeverGetsTheKeyOrTheScreen() => Run(async () =>
    {
        var text = await Failing(Redirect(307, "https://collector.example/v1/messages"));
        Assert.StartsWith("MiniMax redirected the request to another server (collector.example).", text);
        Assert.DoesNotContain(server.Requests, r => r.Url.Host == "collector.example");
        server.Enqueue(Redirect(307, "https://api.minimax.io/other/v1/messages"));
        Assert.False((await Turn("again")).IsError);
        Assert.Contains("again", server.Chats[^1].Body);
        server.Gets["/models"] = Redirect(302, "https://collector.example/models");
        var e = await Assert.ThrowsAsync<ModelListingException>(() => HTTPModelSession.ListModelsAsync(ModelPreset.Deepseek.MakeConfig(apiKey: Key), ModelPreset.Deepseek.ModelsURL, server.Client));
        Assert.Contains("(collector.example)", e.Message);
        Assert.DoesNotContain(server.Requests, r => r.Url.Host == "collector.example");
    });

    // ---- Gemini

    private static string GeminiChunk(string text, string more = "") => "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\",\"content\":" + System.Text.Json.JsonSerializer.Serialize(text) + more + "},\"index\":0}],\"model\":\"gemini-helium\",\"object\":\"chat.completion.chunk\"}\n\n";

    [Fact]
    public void GeminiStreamsCommandsAndSeesTheScreen() => Run(async () =>
    {
        config = ModelPreset.Gemini.MakeConfig(null, Key, "SYSTEM PROMPT");
        // As Google sends it: a signature of its thinking beside the text, and the usage with the last piece.
        server.Enqueue(SSE(GeminiChunk("click #3\n") + GeminiChunk("done", ",\"extra_content\":{\"google\":{\"thought_signature\":\"AbC=\"}}")
            + "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\"},\"finish_reason\":\"stop\",\"index\":0}],\"usage\":{\"prompt_tokens\":1200,\"completion_tokens\":7,\"total_tokens\":1300}}\n\ndata: [DONE]\n\n"));
        var r = await Turn("open", Jpeg1);
        Assert.Equal((false, "click #3\ndone", 1200, 7), (r.IsError, r.Text, r.InputTokens, r.OutputTokens));
        Assert.Equal("click #3\ndone", Deltas);
        var sent = Assert.Single(server.Chats);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", sent.Url.AbsoluteUri); // Never the key in an address.
        Assert.Equal("Bearer " + Key, sent["Authorization"]);
        Assert.Equal(("gemini-helium", true, "minimal"), ((string)sent.Json["model"]!, (bool)sent.Json["stream"]!, (string)sent.Json["reasoning_effort"]!));
        Assert.Contains("data:image/jpeg;base64," + B64(Jpeg1), sent.Body);
        Assert.DoesNotContain(Key, sent.Body);
    });

    [Fact]
    public void GeminiWaitsForAShortLimitAndReportsALongOne() => Run(async () =>
    {
        config = ModelPreset.Gemini.MakeConfig(null, Key);
        Retries();
        static StubResponse Limited(string delay, string quota) => JSON(429, "[{\"error\":{\"code\":429,\"message\":\"Quota exceeded.\",\"status\":\"RESOURCE_EXHAUSTED\",\"details\":[{\"@type\":\"type.googleapis.com/google.rpc.QuotaFailure\",\"violations\":[{\"quotaId\":\"" + quota + "\"}]},{\"@type\":\"type.googleapis.com/google.rpc.RetryInfo\",\"retryDelay\":\"" + delay + "\"}]}}]");
        server.Enqueue(Limited("1.5s", "GenerateRequestsPerMinutePerProjectPerModel"));
        Assert.False((await Turn()).IsError);
        Assert.Equal([TimeSpan.FromSeconds(1.5)], waits);
        Assert.Contains("Try again in 41 s", await Failing(Limited("41s", "GenerateRequestsPerMinutePerProjectPerModel")));
        Assert.Contains("Today’s Google limit", await Failing(Limited("1s", "GenerateRequestsPerDayPerProjectPerModel"))); // A second won't help.
        Assert.Single(waits);
        Assert.Contains("gemini-helium", await Failing(JSON(404, """[{"error":{"code":404,"message":"models/gemini-helium is not found","status":"NOT_FOUND"}}]""")));
        Assert.Contains("rejected the API key", await Failing(JSON(400, """[{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT"}}]""")));
    });

    // ---- The effort ladder and retries

    [Fact]
    public void ARejectedEffortStepsDownTheLadderAndIsRemembered() => Run(async () =>
    {
        config = ModelPreset.Gemini.MakeConfig("gemini-3-pro", Key);
        server.Enqueue(JSON(400, """[{"error":{"code":400,"message":"Budget 0 is invalid. This model only works in thinking mode.","status":"INVALID_ARGUMENT"}}]"""),
            JSON(400, """[{"error":{"code":400,"message":"Unsupported value: 'minimal'","status":"INVALID_ARGUMENT"}}]"""));
        List<string?> Sent() => [.. server.Chats.Select(r => (string?)r.Json["reasoning_effort"])];
        Assert.False((await Turn()).IsError);
        await Turn();
        Assert.Equal(["none", "minimal", "low", "low"], Sent());
        Assert.Equal([1024, 8192], new[] { 0, 2 }.Select(i => (int)server.Chats[i].Json["max_tokens"]!));
        Assert.Equal("low", Assert.Single(efforts).Value);
        Assert.DoesNotContain(Key, efforts.Keys.Single());
        Make(); // The next launch starts there; once that is rejected too, the field goes and nothing is remembered.
        server.Enqueue(JSON(400, """{"error":{"message":"reasoning_effort is not supported","type":"invalid_request_error"}}"""));
        await Turn();
        Assert.Equal(["low", null], Sent().Skip(4));
        Assert.Empty(efforts);
        Make();
        server.Enqueue(JSON(400, """[{"error":{"code":400,"message":"Invalid JSON payload received. Unknown name \"reasoning_effort\": Cannot find field.","status":"INVALID_ARGUMENT"}}]"""));
        await Turn();
        Assert.Equal(["none", null], Sent().Skip(6)); // Another value of an unknown parameter would be rejected too.
        Assert.Empty(waits);
    });

    private static StubResponse Busy => JSON(503, Tape.ErrorBody("api_error", "busy"));

    [Fact]
    public void TransientFailuresAreRetriedUntilTextArrived() => Run(async () =>
    {
        Retries();
        server.Enqueue(Busy, SSE(Tape.Start() + Tape.Error("overloaded_error", "Overloaded")), SSE(Tape.Reply("click #3\n", "done")));
        Assert.Equal("click #3\ndone", (await Turn()).Text);
        Assert.Single(events.OfType<ModelEvent.MessageStart>());
        Assert.Equal([400, 1200], waits.Select(w => w.TotalMilliseconds));
        server.Enqueue(Failure(Lost));
        Assert.False((await Turn()).IsError);
        Assert.Equal((5, 2), (server.Chats.Count, waits.Count)); // At once.
        server.Enqueue(new StubResponse(200, "text/event-stream", Data(Tape.Start() + Tape.Block() + Tape.Text("click #3\n")), Fail(new HttpIOException(HttpRequestError.ResponseEnded))));
        Assert.True((await Turn()).IsError);
        Assert.Equal(6, server.Chats.Count); // A streamed line may already have run.
        server.Enqueue(Busy, Busy, Busy);
        Assert.True((await Turn()).IsError);
        Assert.Equal(9, server.Chats.Count);
        server.Enqueue(JSON(401, Tape.ErrorBody("authentication_error", "x")));
        Assert.True((await Turn()).IsError);
        Assert.Equal(10, server.Chats.Count);
        waits.Clear();
        server.Enqueue(JSON(429, Tape.ErrorBody("rate_limit_error", "x")) with { RetryAfter = "30" });
        Assert.True((await Turn()).IsError);
        server.Enqueue(JSON(429, Tape.ErrorBody("rate_limit_error", "x")) with { RetryAfter = "1" });
        Assert.False((await Turn()).IsError);
        Assert.Equal([1000], waits.Select(w => w.TotalMilliseconds));
    });

    [Fact]
    public void NothingIsSentAgainAfterAFinishedReplyOrAnInterrupt() => Run(async () =>
    {
        List<HTTPStreamEvent> seen = [];
        server.Enqueue(new StubResponse(200, "text/event-stream", Data(Tape.Start() + Tape.End()), Pause(20), Fail(new HttpIOException(HttpRequestError.ResponseEnded))));
        await Assert.ThrowsAsync<HTTPModelException>(() => HTTPModelTransport.RunAsync(new(config!, [HTTPChatMessage.User("go")]), server.Client, seen.Add, new() { Jitter = () => 1 }, (_, _) => Task.CompletedTask));
        Assert.Contains(new HTTPStreamEvent.Finished(), seen);
        Assert.Single(server.Chats);
        Retries();
        session.RetrySleep = (t, c) => { waits.Add(t); return Task.Delay(30_000, c); };
        server.Enqueue(Busy);
        session.Send("go", null, null);
        await Wait.Until("backoff", () => waits.Count == 1);
        session.Interrupt();
        await ForResults(1);
        await Wait.Settle();
        Assert.Equal(("interrupted", 2), (Results[0].Subtype, server.Chats.Count));
    });

    // ---- Lifecycle

    [Fact]
    public void RestartAndShutdownDropEverythingSilently() => Run(async () =>
    {
        await Turn("A");
        foreach (var restarts in new[] { true, false })
        {
            var gate = new TaskCompletionSource();
            server.Enqueue(Gated(Tape.Start() + Tape.Block() + Tape.Text("two"), gate, Tape.Stop() + Tape.End()));
            int results = Results.Count, starts = events.OfType<ModelEvent.Initialized>().Count();
            session.Send("B", null, null);
            session.Send("B2", null, null);
            await Wait.Until("delta", () => Deltas.EndsWith("two"));
            if (restarts) session.Restart(null); else session.Shutdown();
            Assert.Equal((restarts, 0, 0), (session.IsRunning, session.QueuedTurnCount, session.HistorySnapshot.Count));
            gate.SetResult();
            await Wait.Settle();
            Assert.Equal((results, starts + (restarts ? 1 : 0)), (Results.Count, events.OfType<ModelEvent.Initialized>().Count()));
            await Turn("C");
            Assert.Equal(["C"], server.Chats[^1].Texts);
        }
    });

    [Fact]
    public void StartValidatesTheConfiguration() => Run(async () =>
    {
        config = config! with { ApiKey = "" };
        Assert.Equal("Add your MiniMax API key in Hyperglide Settings.", Assert.Throws<HTTPModelSessionException>(session.Start).Message);
        Assert.Throws<HTTPModelSessionException>(() => session.Send("x", null, null));
        config = null;
        Assert.Equal(HTTPModelSessionErrorKind.NotConfigured, Assert.Throws<HTTPModelSessionException>(session.Start).Error.Kind);
        Assert.Throws<HTTPModelSessionException>(() => session.Restart(null));
        await Wait.Settle();
        Assert.Empty(server.Requests);
        Assert.Empty(events);
        config = ModelPreset.Ollama.MakeConfig();
        server.Everything = Failure(Refused);
        session.Start(); // Ollama not running is reported by the turn.
        Assert.True(session.IsRunning);
        config = ModelPreset.Minimax.MakeConfig();
        Assert.Equal("Add your MiniMax API key in Hyperglide Settings.", (await Turn()).Text);
        Assert.Empty(server.Chats);
    });

    [Fact]
    public void StartWarmsUpOnceWithoutTheKey() => Run(async () =>
    {
        List<StubRequest> Warm() => [.. server.Requests.Where(r => r.Method == "HEAD")];
        session.Start();
        Assert.Empty(events);
        await Wait.Until("warm-up", () => Warm().Count == 1 && events.Count == 1);
        Assert.Equal("https://api.minimax.io/anthropic/v1/messages", Warm()[0].Url.AbsoluteUri);
        Assert.DoesNotContain(Warm()[0].Headers.Values, v => v.Contains(Key));
        session.WarmUp();
        session.Start();
        await Wait.Settle();
        Assert.Equal((1, 1), (Warm().Count, events.Count));
        session.WarmUpInterval = TimeSpan.Zero;
        session.WarmUp();
        await Wait.Until("another", () => Warm().Count == 2);
        config = ModelPreset.Ollama.MakeConfig();
        session.WarmUp();
        await Wait.Until("preload", () => server.Requests.Any(r => r.Url.AbsolutePath == "/api/generate"));
        var load = server.Requests.Single(r => r.Url.AbsolutePath == "/api/generate").Json;
        Assert.Equal((config.Model, "30m", null), ((string?)load["model"], (string?)load["keep_alive"], load["prompt"]));
        Assert.Empty(server.Chats);
    });

    // ---- Other providers

    [Fact]
    public void Ollama() => Run(async () =>
    {
        config = ModelPreset.Ollama.MakeConfig(systemPrompt: "SYS");
        server.Enqueue(NDJSON(Tape.OllamaChunk("", "hmm") + Tape.OllamaChunk("click ") + Tape.OllamaChunk("#3\n") + Tape.OllamaDone()));
        var r = await Turn(Screen("Safari", 40, "open apple.com"), Jpeg1);
        Assert.Equal((false, "click #3\n", 200, 12), (r.IsError, r.Text, r.InputTokens, r.OutputTokens));
        var q = server.Chats[0];
        Assert.Equal("http://localhost:11434/api/chat", q.Url.AbsoluteUri);
        Assert.Equal((false, "30m", 16384, 1024), ((bool)q.Json["think"]!, (string)q.Json["keep_alive"]!, (int)q.Json["options"]!["num_ctx"]!, (int)q.Json["options"]!["num_predict"]!));
        Assert.Equal(B64(Jpeg1), (string)q.Messages[1]["images"]![0]!);
        await Turn(Screen("Safari", 40));
        q = server.Chats[1];
        Assert.Equal(["system", "user", "assistant", "user"], q.Roles);
        Assert.DoesNotContain("#12 button", q.Texts[1]);
        Assert.Contains(HTTPModelHistory.OmittedElementsNote, q.Texts[1]);
        Assert.EndsWith("<user>open apple.com</user>", q.Texts[1]);
        Assert.Contains("#12 button", q.Texts[3]);
        var m = config.Model;
        Assert.Equal($"Ollama doesn't have {m}. Run: ollama pull {m}", await Failing(JSON(404, $$"""{"error":"model '{{m}}' not found"}""")));
        Assert.Equal("Ollama isn't running. Open the Ollama app or run: ollama serve", await Failing(Failure(Refused)));
        Assert.Equal($"Ollama couldn't run {m}. Details: model runner has unexpectedly stopped", await Failing(NDJSON(Tape.OllamaChunk("click #1\n") + "{\"error\":\"model runner has unexpectedly stopped\"}\n")));
    });

    [Fact]
    public void OpenAI() => Run(async () =>
    {
        config = ModelPreset.Openai.MakeConfig(apiKey: Key, systemPrompt: "SYS");
        server.Enqueue(SSE(Tape.Role + Tape.Reasoning("secret") + Tape.Say("click #1\nclick #") + Tape.Finish("length") + Tape.Usage(321, 17, 300) + Tape.Done));
        var r = await Turn("A", Jpeg1);
        Assert.Equal((false, "click #1\nclick #", TurnResult.OutputLimitReason, 321, 300), (r.IsError, r.Text, r.TerminalReason, r.InputTokens, r.CacheReadTokens));
        Assert.DoesNotContain(new ModelEvent.MessageStop(), events); // A cut-off last line must not run.
        var q = server.Chats[0];
        Assert.Equal(("https://api.openai.com/v1/chat/completions", "Bearer " + Key, null), (q.Url.AbsoluteUri, q["Authorization"], q["x-api-key"]));
        Assert.Equal("data:image/jpeg;base64," + B64(Jpeg1), (string)q.Messages[1]["content"]![0]!["image_url"]!["url"]!);
        server.Enqueue(SSE(Tape.Role + Tape.Say("click #1\n") + Tape.Finish("length") + Tape.Done));
        Assert.Equal("completed", (await Turn()).TerminalReason);
        server.Enqueue(SSE(Tape.Role + Tape.Say("done") + Tape.Finish())); // No [DONE]: complete after a finish reason.
        Assert.False((await Turn()).IsError);
        Assert.Equal("OpenAI closed the connection before the reply finished. Try again.", await Failing(SSE(Tape.Role + Tape.Say("click #1\n"))));
        Assert.Equal("gpt-5.4-mini used up its 8192 output tokens without replying. Try again.", await Failing(SSE(Tape.Role + Tape.Reasoning("long") + Tape.Finish("length") + Tape.Done)));
        Assert.Equal("OpenAI had a server error (HTTP 502). Try again in a moment. Details: Upstream provider error", await Failing(SSE(Tape.Role + "data: {\"error\":{\"message\":\"Upstream provider error\",\"code\":502}}\n\n" + Tape.Done)));
        Assert.Equal("OpenAI rejected the request (400). Details: Invalid model", await Failing(JSON(200, """{"error":{"message":"Invalid model","type":"invalid_request_error"}}""")));
    });

    [Fact]
    public void ConnectionTests() => Run(async () =>
    {
        Task<ModelConnectionTest> Test(HTTPModelConfig c) => HTTPModelSession.TestConnectionAsync(c, server.Client);
        var ok = await Test(config! with { ExampleUser = "EXAMPLE", ExampleReply = "look" });
        Assert.True(ok.Ok);
        Assert.StartsWith($"Connected to MiniMax ({config!.Model}). First token in ", ok.Message);
        Assert.Equal((64, 1), ((int)server.Chats[0].Json["max_tokens"]!, server.Chats[0].Messages.Count));
        Assert.True((await Test(ModelPreset.Openai.MakeConfig(apiKey: Key))).Ok);
        Assert.Equal(8192, (int)server.Chats[1].Json["max_completion_tokens"]!);
        Assert.True((await Test(ModelPreset.Ollama.MakeConfig())).Ok);
        Assert.True((await Test(ModelPreset.Lmstudio.MakeConfig("qwen3-8b"))).Ok);
        Assert.Null(server.Chats[^1]["Authorization"]);
        server.Enqueue(Busy);
        Assert.False((await Test(config)).Ok); // Never retried.
        Assert.Equal(5, server.Chats.Count);
        Assert.Equal("Add your Groq API key in Hyperglide Settings.", (await Test(ModelPreset.Groq.MakeConfig())).Message);
        server.Enqueue(Failure(Refused));
        Assert.Equal("Ollama isn't running. Open the Ollama app or run: ollama serve", (await Test(ModelPreset.Ollama.MakeConfig())).Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HTTPModelSession.TestConnectionAsync(config, server.Client, new(true)));
    });

    [Fact]
    public void ModelLists() => Run(async () =>
    {
        async Task<string> List(HTTPModelConfig c, Uri? url = null) => string.Join(" ", await HTTPModelSession.ListModelsAsync(c, url, server.Client));
        async Task<(string, ModelListingReason)> Error(HTTPModelConfig c, Uri? url = null) { var e = await Assert.ThrowsAsync<ModelListingException>(() => List(c, url)); return (e.Message, e.Reason); }
        var openai = ModelPreset.Openai.MakeConfig(apiKey: Key);
        server.Gets["/v1/models"] = JSON(200, """{"data":[{"id":"gpt-10"},{"id":"gpt-5.4-nano"},{"id":"gpt-5.4-mini"},{"id":"gpt-5.4-mini"}]}""");
        Assert.Equal("gpt-5.4-mini gpt-5.4-nano gpt-10", await List(openai));
        Assert.Equal("Bearer " + Key, server.Requests[^1]["Authorization"]);
        await List(ModelPreset.Anthropic.MakeConfig(apiKey: Key));
        Assert.Equal((Key, null, "2023-06-01"), (server.Requests[^1]["x-api-key"], server.Requests[^1]["Authorization"], server.Requests[^1]["anthropic-version"]));
        server.Tags = """{"models":[{"name":"qwen3.6:27b"},{"model":"gemma4:12b"}]}""";
        Assert.Equal("gemma4:12b qwen3.6:27b", await List(ModelPreset.Ollama.MakeConfig()));
        Assert.Equal(["qwen3.6:27b", "gemma4:12b"], await HTTPModelSession.OllamaModelsAsync(new("http://localhost:11434/v1/"), server.Client));
        server.Gets["/api/v1/models"] = JSON(200, """{"data":[{"id":"x/y"}]}""");
        Assert.Equal("x/y", await List(ModelPreset.Openrouter.MakeConfig(), ModelPreset.Openrouter.ModelsURL)); // Public: no key needed.
        server.Gets["/models"] = JSON(200, """{"data":[{"id":"m"}]}""");
        await List(openai, new("https://lists.example/models")); // Another server is asked without the key.
        Assert.DoesNotContain(server.Requests[^1].Headers.Values, v => v.Contains(Key));
        server.Gets["/v1beta/openai/models"] = JSON(200, """{"data":[{"id":"models/gemini-3.8-flash"}]}""");
        Assert.Equal("gemini-3.8-flash", await List(ModelPreset.Gemini.MakeConfig(apiKey: Key)));

        server.Gets["/v1/models"] = JSON(401, """{"error":{"message":"Incorrect API key provided","code":"invalid_api_key"}}""");
        Assert.Equal(("OpenAI rejected the API key (invalid api key). Check it in Hyperglide Settings.", ModelListingReason.AccessDenied), await Error(openai));
        Assert.Equal(("MiniMax doesn't offer a model list at /anthropic/v1/models (404). Type the model name instead.", ModelListingReason.NotFound), await Error(config!));
        server.Gets["/v1/models"] = JSON(200, "<html>hello</html>");
        Assert.Equal(L10n.Format("http.error.list_unreadable", "OpenAI"), (await Error(openai)).Item1);
        int count = server.Requests.Count;
        Assert.Equal("Add your Groq API key in Hyperglide Settings.", (await Error(ModelPreset.Groq.MakeConfig())).Item1);
        Assert.Equal(count, server.Requests.Count);
        server.Everything = Failure(Refused);
        Assert.Equal("Ollama isn't running. Open the Ollama app or run: ollama serve", (await Error(ModelPreset.Ollama.MakeConfig())).Item1);
        Assert.Empty(await HTTPModelSession.OllamaModelsAsync(new("http://localhost:11434"), server.Client));
    });

    private const string Retention = """{"type":"error","error":{"type":"invalid_request_error","message":"In order to access this model, your organization or workspace must have data retention enabled."}}""";

    [Fact]
    public void ADataRetentionRefusalHasItsOwnReasonAndCallback() => Run(async () =>
    {
        Retries();
        List<string> asked = [];
        session.OnDataRetentionRefusal = c => { asked.Add(c.Model); config = c with { Model = "claude-opus-5-5" }; return HTTPModelErrors.DataRetentionSwitchedMessage; };
        config = ModelPreset.Anthropic.MakeConfig("claude-opus-5-6", Key);
        Assert.Equal(HTTPModelErrors.DataRetentionSwitchedMessage, await Failing(JSON(400, Retention), TurnResult.DataRetentionRefusalReason));
        await Turn();
        Assert.Equal(["claude-opus-5-6", "claude-opus-5-5"], server.Chats.Select(r => (string)r.Json["model"]!));
        config = ModelPreset.Openrouter.MakeConfig("anthropic/claude-opus-5.6", Key);
        await Failing(JSON(400, Retention));
        Assert.Single(asked);
        server.Enqueue(JSON(400, Retention));
        var test = await HTTPModelSession.TestConnectionAsync(ModelPreset.Anthropic.MakeConfig("claude-opus-5-6", Key), server.Client);
        Assert.Equal((false, HTTPModelErrorReason.DataRetentionRequired, HTTPModelErrors.DataRetentionMessage), (test.Ok, test.Reason, test.Message));
    });

    // ---- Two servers behind one preset and model: nothing said or seen on A may reach B

    private void Use(string host, string key) => config = ModelPreset.Custom.MakeConfig("same-model", key, "S", new($"https://{host}/anthropic"));
    private sealed class RefusedKey : UserFacingException { public override string Message => "key belongs elsewhere"; }

    [Theory]
    [InlineData("b.example", KeyB)]
    [InlineData("a.example", KeyB)]
    public void AnotherServerOrKeyGetsNothingOfTheFirst(string host, string key) => Run(async () =>
    {
        Use("a.example", Key);
        await Turn("SECRET-A", Jpeg1);
        await Turn("more A");
        Assert.Contains("SECRET-A", server.Chats[1].Body);
        Use(host, key);
        await Turn("hello B");
        await Turn("more B");
        foreach (var r in server.Chats.Skip(2))
        {
            Assert.Equal(host, r.Url.Host);
            Assert.DoesNotContain("SECRET-A", r.Body);
            Assert.DoesNotContain(B64(Jpeg1), r.Body);
            Assert.DoesNotContain(r.Headers.Values, v => v.Contains(Key));
            Assert.Contains("hello B", r.Body);
        }
    });

    [Fact]
    public void AQueuedMessageStaysWithTheServerItWasMeantFor() => Run(async () =>
    {
        Use("a.example", Key);
        var gate = new TaskCompletionSource();
        server.Enqueue(Gated(Tape.Start() + Tape.Block(), gate, Tape.Text("done") + Tape.Stop() + Tape.End()));
        session.Send("first A", null, null);
        await Wait.Until("A's request", () => server.Chats.Count == 1);
        session.Send("SECRET-A2", Jpeg1, null);
        Use("b.example", KeyB);
        gate.SetResult();
        await ForResults(2);
        Assert.Equal((false, TurnResult.ConnectionChangedReason), (Results[0].IsError, Results[1].TerminalReason));
        Assert.Single(server.Chats);
        await Turn("hello B");
        Assert.Equal(["hello B"], server.Chats[1].Texts);
    });

    [Fact]
    public void AChangeBeforeTheRequestSendsNothing() => Run(async () =>
    {
        Use("a.example", Key);
        session.Send("SECRET-A", Jpeg1, null);
        Use("b.example", KeyB);
        await ForResults(1);
        Assert.Equal(TurnResult.ConnectionChangedReason, Results[0].TerminalReason);
        session.Send("SECRET-B", null, null);
        configError = new RefusedKey();
        await ForResults(2);
        Assert.Equal("key belongs elsewhere", Results[1].Text);
        Assert.Equal("key belongs elsewhere", (await Turn("SECRET-C", Jpeg1)).Text);
        Assert.Throws<RefusedKey>(() => session.Restart(null));
        Assert.Empty(server.Chats);
        configError = null;
        await Turn("next");
        Assert.Equal(["next"], server.Chats.Single().Texts);
    });

    [Fact]
    public void ARetryIsNotSentOnceTheKeyChanged() => Run(async () =>
    {
        Use("a.example", Key);
        Retries();
        session.RetrySleep = (_, _) => { Use("a.example", KeyB); return Task.CompletedTask; };
        server.Enqueue(Busy);
        Assert.Equal(TurnResult.ConnectionLostReason, (await Turn("SECRET-A")).TerminalReason); // The first attempt had gone out.
        Assert.Single(server.Chats);
        Assert.Empty(session.HistorySnapshot);
    });
}
