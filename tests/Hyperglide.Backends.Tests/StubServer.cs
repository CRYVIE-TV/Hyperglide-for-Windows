using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
namespace Hyperglide.Backends.Tests;

/// <summary>An answer of the stub server: its body arrives step by step, a step can wait or fail.</summary>
internal sealed record StubResponse(int Status, string ContentType, params Func<CancellationToken, Task<byte[]>>[] Steps)
{
    public Exception? ConnectError;
    public string? Location, RetryAfter;

    public static Func<CancellationToken, Task<byte[]>> Data(string s) => _ => Task.FromResult(Encoding.UTF8.GetBytes(s));
    public static Func<CancellationToken, Task<byte[]>> Wait(TaskCompletionSource gate) => async c => { await gate.Task.WaitAsync(c); return []; };
    public static Func<CancellationToken, Task<byte[]>> Pause(int ms) => async c => { await Task.Delay(ms, c); return []; };
    public static Func<CancellationToken, Task<byte[]>> Fail(Exception e) => _ => Task.FromException<byte[]>(e);

    public static StubResponse SSE(params string[] parts) => new(200, "text/event-stream; charset=utf-8", [.. parts.Select(Data)]);
    public static StubResponse Chunked(string body, int size) => new(200, "text/event-stream", [.. Encoding.UTF8.GetBytes(body).Chunk(size).Select(c => (Func<CancellationToken, Task<byte[]>>)(_ => Task.FromResult(c)))]);
    public static StubResponse Gated(string first, TaskCompletionSource gate, string rest) => new(200, "text/event-stream", Data(first), Wait(gate), Data(rest));
    public static StubResponse NDJSON(string body) => new(200, "application/x-ndjson", Data(body));
    public static StubResponse JSON(int status, string body) => new(status, "application/json; charset=utf-8", Data(body));
    public static StubResponse Failure(Exception e) => new(0, "") { ConnectError = e };
    public static StubResponse Redirect(int status, string to) => new(status, "text/plain") { Location = to };

    public static HttpRequestException Refused => new(HttpRequestError.ConnectionError, "refused");
    public static HttpRequestException Lost => new(HttpRequestError.ResponseEnded, "ended");
}

internal sealed record StubRequest(string Method, Uri Url, Dictionary<string, string> Headers, string Body)
{
    public string? this[string header] => Headers.GetValueOrDefault(header);
    public JsonNode Json => JsonNode.Parse(Body)!;
    public List<JsonNode> Messages => [.. Json["messages"]!.AsArray().Select(m => m!)];
    public List<string> Roles => [.. Messages.Select(m => (string)m["role"]!)];
    /// <summary>The text parts of each message, joined with "|".</summary>
    public List<string> Texts => [.. Messages.Select(m => m["content"] is JsonArray a ? string.Join("|", a.Where(p => (string?)p!["type"] == "text").Select(p => (string?)p!["text"])) : (string?)m["content"] ?? "")];
}

/// <summary>Chat requests get the queued answers in order, or a reply of "done"; HEAD, /api/generate and /api/tags have
/// defaults; other GETs answer what Gets holds for their path.</summary>
internal sealed class StubServer : HttpMessageHandler
{
    private readonly List<StubRequest> requests = [];
    public readonly Queue<StubResponse> Chat = new();
    public readonly Dictionary<string, StubResponse> Gets = [];
    public string Tags = """{"models":[]}""";
    public StubResponse? Everything;
    public HttpClient Client { get; }
    public StubServer() => Client = new(this) { Timeout = Timeout.InfiniteTimeSpan };

    public List<StubRequest> Requests { get { lock (requests) return [.. requests]; } }
    public List<StubRequest> Chats => [.. Requests.Where(r => r.Method == "POST" && IsChat(r.Url.AbsolutePath))];
    private static bool IsChat(string path) => path.EndsWith("/v1/messages") || path.EndsWith("/api/chat") || path.EndsWith("/chat/completions");
    public void Enqueue(params StubResponse[] answers) { lock (requests) foreach (var a in answers) Chat.Enqueue(a); }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())) headers[k] = string.Join(",", v);
        var r = new StubRequest(request.Method.Method, request.RequestUri!, headers, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancel));
        StubResponse a;
        lock (requests) { requests.Add(r); a = Answer(r); }
        await Task.Yield();
        if (a.ConnectError is { } e) throw e;
        var response = new HttpResponseMessage((HttpStatusCode)a.Status) { Content = new StreamContent(new StepStream(a.Steps)), RequestMessage = request };
        if (a.ContentType.Length > 0) response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(a.ContentType);
        if (a.Location is { } l) response.Headers.Location = new(l);
        if (a.RetryAfter is { } s) response.Headers.TryAddWithoutValidation("Retry-After", s);
        return response;
    }

    private StubResponse Answer(StubRequest r)
    {
        var path = r.Url.AbsolutePath;
        if (Everything is { } all) return all;
        if (r.Method == "HEAD") return new(405, "");
        if (path.EndsWith("/api/generate")) return StubResponse.JSON(200, """{"done":true}""");
        if (r.Method == "GET" && Gets.TryGetValue(path, out var g)) return g;
        if (path.EndsWith("/api/tags")) return StubResponse.JSON(200, Tags);
        if (r.Method != "POST" || !IsChat(path)) return StubResponse.JSON(404, """{"error":"not found"}""");
        if (Chat.TryDequeue(out var next)) return next;
        return path.EndsWith("/api/chat") ? StubResponse.NDJSON(Tape.OllamaReply("done")) : StubResponse.SSE(path.EndsWith("/chat/completions") ? Tape.OpenAIReply("done") : Tape.Reply("done"));
    }

    private sealed class StepStream(Func<CancellationToken, Task<byte[]>>[] steps) : Stream
    {
        private int next;
        private ReadOnlyMemory<byte> left;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            while (left.Length == 0)
            {
                if (next == steps.Length) return 0;
                left = await steps[next++](cancel);
            }
            int n = Math.Min(left.Length, buffer.Length);
            left[..n].CopyTo(buffer);
            left = left[n..];
            return n;
        }
        public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken cancel) => ReadAsync(b.AsMemory(o, c), cancel).AsTask();
        public override int Read(byte[] b, int o, int c) => ReadAsync(b.AsMemory(o, c)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
}

/// <summary>Streams as the providers send them.</summary>
internal static class Tape
{
    private static string Quote(string s) => JsonValue.Create(s).ToJsonString();
    private static string Event(string name, string json) => $"event: {name}\ndata: {json}\n\n";

    public static string Start(int input = 120, int cacheRead = 0) => Event("message_start", "{\"type\":\"message_start\",\"message\":{\"role\":\"assistant\",\"content\":[],\"usage\":{\"input_tokens\":" + input + ",\"cache_read_input_tokens\":" + cacheRead + ",\"output_tokens\":1}}}");
    public const string Ping = "event: ping\ndata: {\"type\": \"ping\"}\n\n";
    public static string Block(int i = 0) => Event("content_block_start", "{\"type\":\"content_block_start\",\"index\":" + i + ",\"content_block\":{\"type\":\"text\",\"text\":\"\"}}");
    public static string Text(string t, int i = 0) => Event("content_block_delta", "{\"type\":\"content_block_delta\",\"index\":" + i + ",\"delta\":{\"type\":\"text_delta\",\"text\":" + Quote(t) + "}}");
    public static string Stop(int i = 0) => Event("content_block_stop", "{\"type\":\"content_block_stop\",\"index\":" + i + "}");
    public static string Thinking(string t) => Event("content_block_start", """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""")
        + Event("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":""" + Quote(t) + "}}")
        + Event("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"c2ln"}}""") + Stop();
    public static string End(int output = 9, string reason = "end_turn") => Event("message_delta", "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"" + reason + "\",\"stop_sequence\":null},\"usage\":{\"output_tokens\":" + output + "}}")
        + Event("message_stop", """{"type":"message_stop"}""");
    public static string Error(string type, string message) => Event("error", "{\"type\":\"error\",\"error\":{\"type\":\"" + type + "\",\"message\":" + Quote(message) + "}}");
    public static string Reply(params string[] texts) => Start() + Ping + Block() + string.Concat(texts.Select(t => Text(t))) + Stop() + End();
    public static string ErrorBody(string type, string message) => "{\"type\":\"error\",\"error\":{\"type\":\"" + type + "\",\"message\":" + Quote(message) + "}}";

    private static string Chunk(string delta, string finish = "null") => "data: {\"id\":\"c\",\"object\":\"chat.completion.chunk\",\"choices\":[{\"index\":0,\"delta\":" + delta + ",\"finish_reason\":" + finish + "}]}\n\n";
    public static readonly string Role = Chunk("""{"role":"assistant","content":""}""");
    public static string Say(string t) => Chunk("{\"content\":" + Quote(t) + "}");
    public static string Reasoning(string t) => Chunk("{\"reasoning_content\":" + Quote(t) + ",\"content\":null}") + Chunk("{\"reasoning\":" + Quote(t) + "}");
    public static string Finish(string reason = "stop") => Chunk("{}", Quote(reason));
    public static string Usage(int prompt, int completion, int cached) => "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":" + prompt + ",\"completion_tokens\":" + completion + ",\"prompt_tokens_details\":{\"cached_tokens\":" + cached + "}}}\n\n";
    public const string Done = "data: [DONE]\n\n";
    public static string OpenAIReply(params string[] texts) => Role + string.Concat(texts.Select(Say)) + Finish() + Usage(100, 7, 0) + Done;

    public static string OllamaChunk(string t, string? thinking = null) => "{\"model\":\"m\",\"message\":{\"role\":\"assistant\",\"content\":" + Quote(t) + (thinking is null ? "" : ",\"thinking\":" + Quote(thinking)) + "},\"done\":false}\n";
    public static string OllamaDone(int prompt = 200, int eval = 12) => "{\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\",\"prompt_eval_count\":" + prompt + ",\"eval_count\":" + eval + "}\n";
    public static string OllamaReply(params string[] texts) => string.Concat(texts.Select(t => OllamaChunk(t))) + OllamaDone();
}
