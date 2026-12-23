using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
namespace Hyperglide.Backends;

/// <summary>Runs streaming requests on the caller's task; nothing here touches the UI thread.</summary>
public static class HTTPModelTransport
{
    /// <summary>The most bytes read of a reply in one JSON body.</summary>
    public const int DefaultReplyLimit = 8 * 1024 * 1024;
    private static readonly TimeSpan ResourceTimeout = TimeSpan.FromMinutes(10);

    /// <summary>A client tuned for streaming: no cookies, credentials or automatic redirects (the key and the screen never
    /// follow one to another origin); connections are reused, HTTP/2 where offered. A client passed in from elsewhere
    /// must not follow redirects by itself either.</summary>
    public static HttpClient MakeClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, PreAuthenticate = false, MaxConnectionsPerServer = 4,
        AutomaticDecompression = DecompressionMethods.All, PooledConnectionIdleTimeout = TimeSpan.FromMinutes(4),
        ConnectTimeout = TimeSpan.FromSeconds(60),
    }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Sends the plan and reports every event in order. Returns after the server closed a complete reply; throws
    /// HTTPModelException, CodexException or OperationCanceledException.
    /// A rejected optional feature is dropped and the request sent again. A transient failure is sent again as retry allows,
    /// but only while no visible text was emitted (after that a line may already have run) and not once the reply was
    /// reported finished (a second request would be billed).</summary>
    /// <param name="beforeSending">Called right before every request; an exception keeps it from going out.</param>
    /// <param name="isExactReply">For a caller that accepts one exact reply and lets nothing go out unasked: content as it came
    /// (think markup included), no redirects, and a second choice or reply, anything unreadable after the end and a
    /// reply over replyLimit are errors. The agent's turns never set it.</param>
    public static async Task RunAsync(HTTPModelRequestPlan plan, HttpClient client, Action<HTTPStreamEvent> emit, HTTPRetryPolicy? retry = null,
        Func<TimeSpan, CancellationToken, Task>? sleep = null, Func<Task>? beforeSending = null, bool isExactReply = false,
        int replyLimit = DefaultReplyLimit, CancellationToken cancel = default)
    {
        if (plan.Config.Backend == ModelBackend.Codex)
        {
            await CodexTransport.RunAsync(plan, null, emit, cancel).ConfigureAwait(false);
            return;
        }
        retry ??= HTTPRetryPolicy.Standard;
        bool committed = false;
        int retries = 0;
        var clock = Stopwatch.StartNew();
        void Forward(HTTPStreamEvent e)
        {
            if (e is HTTPStreamEvent.Text or HTTPStreamEvent.Finished) committed = true;
            emit(e);
        }
        while (true)
        {
            if (beforeSending is not null) await beforeSending().ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            var request = HTTPModelWire.ChatRequest(plan);
            var attempt = new Attempt();
            HTTPModelException error;
            try
            {
                await SendAsync(request, plan, client, isExactReply, replyLimit, attempt, Forward, cancel).ConfigureAwait(false);
                return;
            }
            catch (HTTPModelException e) { error = e; }
            catch (Exception e) when (!cancel.IsCancellationRequested && HTTPModelErrors.Transport(e, request.Url) is not null)
            {
                error = new(HTTPModelErrors.Transport(e, request.Url)!);
            }
            cancel.ThrowIfCancellationRequested();
            if (committed) throw error;
            if (error.Failure.RejectedFeature(plan) is { } feature)
            {
                // Each feature is dropped at most once and the ladder only moves down, so this loop ends.
                if (feature == HTTPModelFeature.ReasoningEffort && !error.Failure.RejectsParameterItself && ReasoningEffortLadder.Next(plan.Config.ReasoningEffort) is { } next)
                {
                    plan = plan with { Config = plan.Config with { ReasoningEffort = next } };
                    emit(new HTTPStreamEvent.EffortLowered(next));
                }
                else
                {
                    plan = plan.Without(feature);
                    emit(new HTTPStreamEvent.FeatureRejected(feature));
                }
                continue;
            }
            if (retry.RetryDelay(error.Failure, attempt.RetryAfter ?? (error.Failure is HTTPModelFailure.Api { Quota: { IsDaily: false, IsNotFree: false } quota } ? quota.RetryAfter : null), retries, clock.Elapsed, plan.Config.IsLoopbackHost) is not { } delay) throw error;
            retries++;
            BackendLog.Info($"Retrying {plan.Config.ProviderName} after a transient failure (attempt {retries + 1}, wait {delay.TotalMilliseconds:0} ms)");
            if (delay > TimeSpan.Zero) await (sleep ?? Task.Delay)(delay, cancel).ConfigureAwait(false);
        }
    }

    private sealed class Attempt { public TimeSpan? RetryAfter; }

    private static HTTPModelException Invalid() => new(new HTTPModelFailure.InvalidResponse());

    private static async Task SendAsync(WireRequest request, HTTPModelRequestPlan plan, HttpClient client, bool exact, int replyLimit,
        Attempt attempt, Action<HTTPStreamEvent> emit, CancellationToken cancel)
    {
        using var idle = new IdleTimeout(request.Timeout, cancel);
        using var response = await SendFollowingAsync(client, request, !exact, idle).ConfigureAwait(false);
        if (RedirectFailure(response, request.Url) is { } redirect) throw new HTTPModelException(redirect);
        if (!response.IsSuccessStatusCode)
        {
            attempt.RetryAfter = HTTPRetryPolicy.ParseRetryAfter(response.Headers.TryGetValues("Retry-After", out var v) ? v.FirstOrDefault() : null);
            throw new HTTPModelException(HTTPModelErrors.Failure((int)response.StatusCode, await ReadBodyAsync(response, 64 * 1024, false, idle).ConfigureAwait(false)));
        }
        bool isJson = (response.Content.Headers.TryGetValues("Content-Type", out var types) ? types.FirstOrDefault() ?? "" : "").Contains("json", StringComparison.OrdinalIgnoreCase);
        bool openAI = plan.Config.Backend == ModelBackend.OpenAI;
        if (isJson && plan.Config.Backend != ModelBackend.Ollama)
        {
            var body = await ReadBodyAsync(response, replyLimit, exact, idle).ConfigureAwait(false);
            if (openAI) OpenAIJson(body, exact, emit); else AnthropicJson(body, emit);
            return;
        }
        LineReader reader = plan.Config.Backend == ModelBackend.Ollama ? new OllamaReader(exact, emit)
            : openAI ? new OpenAIReader(exact, exact ? null : new ThinkTagFilter(ThinkTagFilter.MayOpenUntagged(plan.Config.Model)), emit)
            : new AnthropicReader(exact, emit);
        var splitter = new LineSplitter(keepEmpty: true);
        long total = 0;
        await foreach (var chunk in ChunksAsync(response, idle).ConfigureAwait(false))
        {
            total += chunk.Length;
            // The part within the limit still counts, as when it is read byte by byte.
            var usable = exact && total > replyLimit ? chunk[..^(int)Math.Min(chunk.Length, total - replyLimit)] : chunk;
            foreach (var line in splitter.Push(usable.Span)) reader.Handle(line);
            if (exact && total > replyLimit) throw Invalid();
        }
        if (splitter.Finish() is { } last) reader.Handle(last);
        reader.End();
    }

    // ---- HTTP

    /// <summary>Cancels when nothing arrived for the request's timeout, or the whole request ran for ten minutes.</summary>
    internal sealed class IdleTimeout : IDisposable
    {
        private readonly TimeSpan idle;
        private readonly CancellationToken outer;
        private readonly CancellationTokenSource source;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        public IdleTimeout(TimeSpan idle, CancellationToken outer)
        {
            (this.idle, this.outer) = (idle, outer);
            source = CancellationTokenSource.CreateLinkedTokenSource(outer);
        }
        public async ValueTask<T> Within<T>(Func<CancellationToken, ValueTask<T>> work)
        {
            var left = ResourceTimeout - clock.Elapsed;
            if (left <= TimeSpan.Zero) throw new TimeoutException();
            source.CancelAfter(idle < left ? idle : left);
            try { return await work(source.Token).ConfigureAwait(false); }
            catch (Exception) when (source.IsCancellationRequested) { outer.ThrowIfCancellationRequested(); throw new TimeoutException(); }
        }
        public void Dispose() => source.Dispose();
    }

    /// <summary>Follows redirects within the same origin when allowed; any other one is returned as the 3xx response itself.</summary>
    internal static async Task<HttpResponseMessage> SendFollowingAsync(HttpClient client, WireRequest request, bool follow, IdleTimeout idle)
    {
        for (int hops = 0; ; hops++)
        {
            using var message = request.Message();
            var response = await idle.Within(t => new ValueTask<HttpResponseMessage>(client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, t))).ConfigureAwait(false);
            if (!follow || hops >= 20 || !IsRedirect(response) || Location(response, request.Url) is not { } to || !IsSameOrigin(request.Url, to)) return response;
            int status = (int)response.StatusCode;
            response.Dispose();
            var next = status is 301 or 302 or 303 && request.Method != HttpMethod.Head
                ? new WireRequest(HttpMethod.Get, to, request.Timeout) : request with { Url = to };
            foreach (var (k, v) in request.Headers) next.Headers[k] = v;
            request = next;
        }
    }

    private static bool IsRedirect(HttpResponseMessage r) => (int)r.StatusCode is >= 300 and < 400 and not 304;
    private static Uri? Location(HttpResponseMessage r, Uri from) =>
        r.Headers.TryGetValues("Location", out var v) && Uri.TryCreate(from, v.FirstOrDefault(), out var to) ? to : null;

    /// <summary>The failure for a redirect that was not followed, or null.</summary>
    internal static HTTPModelFailure? RedirectFailure(HttpResponseMessage r, Uri from) =>
        IsRedirect(r) ? new HTTPModelFailure.Redirected(Location(r, from) is { } to && HTTPModelConfig.NormalizedHost(to) is { Length: > 0 } h ? h : null) : null;

    /// <summary>Same scheme, host (case and trailing dot ignored) and port.</summary>
    internal static bool IsSameOrigin(Uri a, Uri b) => a.IsAbsoluteUri && b.IsAbsoluteUri && a.Scheme == b.Scheme
        && HTTPModelConfig.NormalizedHost(a) == HTTPModelConfig.NormalizedHost(b) && a.Port == b.Port;

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> ChunksAsync(HttpResponseMessage response, IdleTimeout idle, [EnumeratorCancellation] CancellationToken _ = default)
    {
        await using var stream = await idle.Within(t => new ValueTask<Stream>(response.Content.ReadAsStreamAsync(t))).ConfigureAwait(false);
        var buffer = new byte[16 * 1024];
        while (await idle.Within(t => stream.ReadAsync(buffer, t)).ConfigureAwait(false) is var n and > 0) yield return buffer.AsMemory(0, n);
    }

    /// <summary>At most limit bytes; an exact reply that is longer is an error, never a prefix.</summary>
    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, int limit, bool exact, IdleTimeout idle) =>
        Encoding.UTF8.GetString(await ReadBytesAsync(response, limit, exact, idle).ConfigureAwait(false));

    internal static async Task<byte[]> ReadBytesAsync(HttpResponseMessage response, int limit, bool exact, IdleTimeout idle)
    {
        var data = new MemoryStream();
        await foreach (var chunk in ChunksAsync(response, idle).ConfigureAwait(false))
        {
            if (exact && data.Length + chunk.Length > limit) throw Invalid();
            data.Write(chunk.Span[..(int)Math.Min(chunk.Length, limit - data.Length)]);
            if (!exact && data.Length >= limit) break;
        }
        return data.ToArray();
    }

    // ---- Readers

    private abstract class LineReader(bool exact, Action<HTTPStreamEvent> emit)
    {
        protected readonly bool Exact = exact;
        protected readonly Action<HTTPStreamEvent> Emit = emit;
        protected bool Finished, SawStopReason;
        public abstract void Handle(string line);
        public abstract void End();
    }

    private abstract class SSEReader(bool exact, Action<HTTPStreamEvent> emit) : LineReader(exact, emit)
    {
        private readonly SSEParser parser = new();
        private readonly StringBuilder stray = new();
        protected abstract void Deliver(SSEMessage message);
        protected virtual void FinishStream() => throw new HTTPModelException(new HTTPModelFailure.Truncated());

        public override void Handle(string line)
        {
            if (Exact && (Finished || SawStopReason) && IsOutsideSSE(line)) throw Invalid();
            if (parser.Feed(line) is { } message) Deliver(message);
            // Not SSE: some gateways answer a streaming request with a plain JSON error body.
            else if (line.Length > 0 && line[0] is '{' or '[' && stray.Length < 64 * 1024) stray.Append(line);
        }
        public override void End()
        {
            if (parser.Finish() is { } message) Deliver(message);
            if (Finished) return;
            var text = stray.ToString();
            if ((Json.ParseObject(text) ?? HTTPModelErrors.FirstObjectInArray(text)) is { } o && HTTPModelErrors.Failure(o, null) is { } failure) throw new HTTPModelException(failure);
            FinishStream();
        }
        /// <summary>A line the parser would skip without a word: neither blank, a comment nor a known field.</summary>
        private static bool IsOutsideSSE(string line) =>
            !string.IsNullOrWhiteSpace(line) && line[0] != ':' && line.Split(':', 2)[0] is not ("event" or "data" or "id" or "retry");
    }

    private sealed class AnthropicReader(bool exact, Action<HTTPStreamEvent> emit) : SSEReader(exact, emit)
    {
        protected override void Deliver(SSEMessage message)
        {
            bool isOver = Finished || SawStopReason;
            var events = StreamDecoders.Anthropic(message);
            if (Exact && isOver && events.Count == 0 && message.Data.Length > 0 && Json.ParseObject(message.Data).Str("type") != "ping") throw Invalid();
            foreach (var e in events)
            {
                Finished |= e is HTTPStreamEvent.Finished;
                SawStopReason |= e is HTTPStreamEvent.StopReason;
                Emit(e);
            }
        }
    }

    /// <summary>Text until "data: [DONE]". A stream without it still counts as complete once a finish reason arrived. What
    /// follows is ignored, but contradicts an exact reply.</summary>
    private sealed class OpenAIReader(bool exact, ThinkTagFilter? filter, Action<HTTPStreamEvent> emit) : SSEReader(exact, emit)
    {
        protected override void Deliver(SSEMessage message)
        {
            if (Finished) { if (Exact) throw Invalid(); return; }
            if (Exact)
            {
                var data = message.Data.Trim();
                if (Json.ParseObject(data) is { } o) RequireOneChoice(o);
                else if (SawStopReason && data.Length > 0 && data != "[DONE]") throw Invalid();
            }
            foreach (var e in StreamDecoders.OpenAI(message))
            {
                if (e is HTTPStreamEvent.Text t)
                {
                    var visible = filter?.Feed(t.Value) ?? t.Value;
                    if (visible.Length > 0) Emit(new HTTPStreamEvent.Text(visible));
                    continue;
                }
                if (e is HTTPStreamEvent.Finished) { Finished = true; Flush(); }
                SawStopReason |= e is HTTPStreamEvent.StopReason;
                Emit(e);
            }
        }
        private void Flush()
        {
            if (filter?.Finish() is { Length: > 0 } rest) Emit(new HTTPStreamEvent.Text(rest));
        }
        protected override void FinishStream()
        {
            if (!SawStopReason) base.FinishStream();
            Flush();
            Emit(new HTTPStreamEvent.Finished());
        }
    }

    private sealed class OllamaReader(bool exact, Action<HTTPStreamEvent> emit) : LineReader(exact, emit)
    {
        private bool started;
        public override void Handle(string line)
        {
            var events = StreamDecoders.Ollama(line);
            if (Exact && Finished && events.Count == 0 && !string.IsNullOrWhiteSpace(line)) throw Invalid();
            if (events.Count == 0 && !line.Contains("\"message\"")) return;
            if (!started) { started = true; Emit(new HTTPStreamEvent.Started()); }
            foreach (var e in events)
            {
                Finished |= e is HTTPStreamEvent.Finished;
                Emit(e);
            }
        }
        public override void End() { if (!Finished) throw new HTTPModelException(new HTTPModelFailure.Truncated()); }
    }

    /// <summary>An exact reply is the only choice. A stream may bring another one in an event of its own, told by its index.</summary>
    private static void RequireOneChoice(JsonElement? o)
    {
        if (o.Get("choices").List() is { } choices && (choices.Count > 1 || (choices.FirstOrDefault().Int("index") ?? 0) != 0)) throw Invalid();
    }

    /// <summary>An error body (sometimes sent with status 200) or a complete message from a server that ignored stream: true.</summary>
    private static void AnthropicJson(string body, Action<HTTPStreamEvent> emit)
    {
        if (Json.ParseObject(body) is not { } o) throw Invalid();
        if (HTTPModelErrors.Failure(o, null) is { } failure) throw new HTTPModelException(failure);
        if (o.Get("content").List() is not { } content) throw Invalid();
        emit(new HTTPStreamEvent.Started());
        if (o.Get("usage").AsObject() is { } usage) emit(new HTTPStreamEvent.Usage(HTTPUsage.Anthropic(usage)));
        var text = string.Concat(content.Where(c => c.Str("type") == "text").Select(c => c.Str("text")));
        if (text.Length > 0) emit(new HTTPStreamEvent.Text(text));
        if (o.Get("stop_reason").Text() is { } reason) emit(new HTTPStreamEvent.StopReason(reason));
        emit(new HTTPStreamEvent.Finished());
    }

    private static void OpenAIJson(string body, bool exact, Action<HTTPStreamEvent> emit)
    {
        // Gemini wraps an error in an array. As an exact reply an array is none, whatever it holds.
        if ((Json.ParseObject(body) ?? (exact ? null : HTTPModelErrors.FirstObjectInArray(body))) is not { } o) throw Invalid();
        if (exact) RequireOneChoice(o);
        if (HTTPModelErrors.Failure(o, null) is { } failure) throw new HTTPModelException(failure);
        if (o.Get("choices").List() is null) throw Invalid();
        var filter = new ThinkTagFilter(holdsUntaggedStart: true); // The whole reply is here.
        foreach (var e in StreamDecoders.OpenAIChunk(o))
        {
            if (exact || e is not HTTPStreamEvent.Text t) { emit(e); continue; }
            var visible = filter.Feed(t.Value) + filter.Finish();
            if (visible.Length > 0) emit(new HTTPStreamEvent.Text(visible));
        }
        emit(new HTTPStreamEvent.Finished());
    }
}
