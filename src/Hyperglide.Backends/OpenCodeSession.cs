using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Hyperglide.Backends;

/// <summary>The model backend for OpenCode: runs opencode serve in the background and talks to it over its local HTTP API, with
/// HTTPModelSession's contract: every Send gives exactly one Result, in order, even on failure; a Send while a turn runs is
/// queued; Interrupt reports "interrupted"; Restart and Shutdown drop everything silently. OpenCode keeps the conversation
/// (one session each). A changed prompt relaunches the server. OpenCode's own retries are not waited for.</summary>
public sealed partial class OpenCodeSession : IModelSession
{
    internal sealed record Options
    {
        public Func<CliCommand?> Locate { get; init; } = OpenCodeCLI.Locate;
        public string? Folder { get; init; }
        public string? SignInFile { get; init; }
        public IReadOnlyDictionary<string, string>? Environment { get; init; }
        public TimeSpan PortTimeout { get; init; } = TimeSpan.FromSeconds(20);
        /// <summary>The server sends a heartbeat every 10 s.</summary>
        public TimeSpan StreamIdle { get; init; } = TimeSpan.FromSeconds(60);
    }

    private static readonly HttpClient Client = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };

    public Action<ModelEvent>? EventHandler { get; set; }
    /// <summary>Never called: a server that exits fails every pending turn, and the next Start launches another.</summary>
    public Action<string?>? TerminationHandler { get; set; }
    public bool IsRunning { get; private set; }

    private readonly UiContext ui = new();
    private readonly Func<HTTPModelConfig?> configProvider;
    private readonly Options options;
    private readonly string signInFile;

    private OpenCodeServer? server;
    /// <summary>The sign-ins as they were when the conversation began, just before its server was launched. A server relaunched in the
    /// middle of a conversation doesn't replace them. Null: there was no conversation yet.</summary>
    private FileMark? signIns;
    /// <summary>Whether the server's version keeps its sign-ins in signInFile; null until it was asked.</summary>
    private bool? signInsAreInFile;
    /// <summary>Something of the conversation was sent, so adding to it needs proof that the account is the same.</summary>
    private bool conversationStarted;
    /// <summary>Why the server, and the conversation with it, is gone: whatever is sent before the next Start or Restart fails with it.</summary>
    private string? lossMessage;
    private CancellationTokenSource? launchCancel, streamCancel;
    private Task launch = Task.CompletedTask;
    private string? sessionID;
    private ulong generation;

    private readonly List<(string Text, byte[]? Image)> queue = [];
    private ActiveTurn? active;
    private readonly Queue<ModelEvent> outbox = new();
    private bool isFlushing, flushScheduled;

    private sealed class ActiveTurn(string sessionID)
    {
        public readonly OpenCodeTurnReader Reader = new(sessionID);
        private readonly long startedAt = Stopwatch.GetTimestamp();
        /// <summary>Its message was handed to the server, or may have been.</summary>
        public bool WentOut;
        public bool SawBusy, MessageStarted;
        public readonly StringBuilder Text = new();
        public OpenCodeSignal.Usage Usage = new(null, null, null, null);
        /// <summary>Tools the model tried to call this turn, each one rejected.</summary>
        public readonly List<string> RejectedTools = [];
        public int DurationMs => HTTPModelSession.Milliseconds(startedAt);
    }

    public OpenCodeSession(Func<HTTPModelConfig?> configProvider) : this(configProvider, new Options()) { }
    internal OpenCodeSession(Func<HTTPModelConfig?> configProvider, Options options)
    {
        (this.configProvider, this.options) = (configProvider, options);
        signInFile = options.SignInFile ?? OpenCodeCLI.SignInFile();
    }

    internal OpenCodeServer? Server => server;
    internal int QueuedTurnCount => queue.Count;

    // ---- IModelSession

    public void Start()
    {
        if (IsRunning) return;
        ValidConfig();
        lossMessage = null;
        IsRunning = true;
        LaunchIfNeeded();
    }

    public void Send(string text, byte[]? imageJpeg, MessagePriority? priority)
    {
        if (lossMessage is not null)
        {
            // It may belong to the conversation that is gone, so it doesn't start another one.
            DeliverLater(FailureEvents(lossMessage, 0, TurnResult.ConnectionUnavailableReason));
            return;
        }
        Start();
        queue.Add((text, imageJpeg));
        if (priority == MessagePriority.Now && active is not null) Interrupt(); else StartNextTurnIfIdle();
    }

    public void Interrupt()
    {
        if (active is not { } turn) return;
        active = null;
        AbortSession();
        if (turn.MessageStarted) DeliverLater(new ModelEvent.MessageStop());
        DeliverLater(new ModelEvent.Result(MakeResult(turn, "interrupted", turn.Text.Length == 0 ? null : turn.Text.ToString(), "interrupted")));
        StartNextTurnIfIdle();
    }

    /// <summary>Drops the conversation and continues in a new OpenCode session, relaunching the server if the prompt or OpenCode's
    /// sign-ins changed. The argument is ignored.</summary>
    public void Restart(ModelLaunchConfig? config)
    {
        DropTurns();
        try { ValidConfig(); } catch { IsRunning = false; throw; }
        IsRunning = true;
        bool sameAccount = !SignInMayHaveChanged;
        lossMessage = sessionID = null;
        conversationStarted = false;
        if (server is { IsRunning: true } s && s.AgentPrompt == CurrentAgentPrompt() && sameAccount) CreateSession(s, generation);
        else { StopServer(); LaunchIfNeeded(); }
    }

    public void Shutdown()
    {
        DropTurns();
        StopServer();
        IsRunning = false;
        lossMessage = null;
        conversationStarted = false;
        signIns = null;
    }

    /// <summary>Shutdown, then waits until the server it had, or was starting, exited.</summary>
    internal async Task ShutdownAndWaitAsync(TimeSpan limit)
    {
        Task gone = Task.CompletedTask;
        await ui.InvokeAsync(() =>
        {
            gone = Task.WhenAll(launch, server?.Stopped ?? Task.CompletedTask);
            Shutdown();
        }).ConfigureAwait(false);
        await Task.WhenAny(gone, Task.Delay(limit)).ConfigureAwait(false);
    }

    /// <summary>Starts the server ahead of the first task: it takes about a second, and OpenCode's first step pays for loading its model
    /// catalog.</summary>
    public void WarmUp()
    {
        if (!IsRunning) try { ValidConfig(); } catch (Exception) { return; }
        IsRunning = true;
        LaunchIfNeeded();
    }

    // ---- Account

    /// <summary>Whether OpenCode's sign-in file changed since the conversation began. The server keeps API keys it read at its start, but
    /// reads ChatGPT and Copilot sign-ins again for every request. A renewed token looks the same as another sign-in, and ends
    /// the conversation too.</summary>
    public bool AccountHasChanged => signIns is { } then && then != new FileMark(signInFile);

    /// <summary>Also true once something was sent while nothing proves whose account it is now: the server is gone, the file can't be
    /// looked at, or the server keeps its sign-ins elsewhere or didn't say its version.</summary>
    public bool AccountMayHaveChanged => lossMessage is not null || SignInMayHaveChanged;

    private bool SignInMayHaveChanged => signIns is { } then && new FileMark(signInFile) is var now
        && (now != then || conversationStarted && !(signInsAreInFile == true && now.IsSameAs(then)));

    // ---- Server

    private HTTPModelConfig ValidConfig()
    {
        var config = configProvider() ?? throw new HTTPModelSessionException(HTTPModelSessionErrorKind.NotConfigured);
        return config.Model.Trim().Length > 0 ? config : throw new HTTPModelSessionException(HTTPModelSessionErrorKind.MissingModel, "OpenCode");
    }

    private string CurrentAgentPrompt()
    {
        try { return configProvider() is { } c ? OpenCodeCLI.AgentPrompt(c.SystemPrompt, c.ExampleUser, c.ExampleReply) : ""; }
        catch (Exception) { return ""; }
    }

    private void LaunchIfNeeded()
    {
        if (launchCancel is not null || server?.IsRunning == true) return;
        ulong gen = ++generation;
        var prompt = CurrentAgentPrompt();
        // Before the launch: a sign-in while the server starts counts as a change. Turns already waiting, and a conversation that
        // goes on, keep the mark they began with.
        if (signIns is null || queue.Count == 0 && !conversationStarted) signIns = new FileMark(signInFile);
        var cancel = launchCancel = new();
        launch = Task.Run(async () =>
        {
            try
            {
                var command = options.Locate() ?? throw new OpenCodeException(OpenCodeErrorKind.NotInstalled);
                var started = await OpenCodeServer.LaunchAsync(command, prompt, options.Folder ?? WorkFolders.Create("opencode"), options.Environment ?? ProcessEnvironment.Current(),
                    options.PortTimeout, () => ui.Post(() => ServerExited(gen)), cancel.Token).ConfigureAwait(false);
                bool kept = false;
                await ui.InvokeAsync(() =>
                {
                    if (generation != gen) return;
                    kept = true;
                    launchCancel = null;
                    server = started;
                    ReadEvents(started, gen);
                    CreateSession(started, gen);
                }).ConfigureAwait(false);
                if (kept) return;
                started.Stop();
                await started.Stopped.ConfigureAwait(false);
            }
            catch (Exception e)
            {
                ui.Post(() => { if (generation == gen) LoseServer(e is UserFacingException ? e.Message : L10n.Tr("opencode.error.not_started")); });
            }
        });
    }

    private void CreateSession(OpenCodeServer from, ulong gen)
    {
        bool asksVersion = signInsAreInFile is null;
        _ = Task.Run(async () =>
        {
            try
            {
                if (asksVersion)
                {
                    string? version = null;
                    try { version = (await CallAsync(from, HttpMethod.Get, "/global/health", null, TimeSpan.FromSeconds(5)).ConfigureAwait(false)).Str("version"); }
                    catch (Exception) { }
                    ui.Post(() => { if (generation == gen) signInsAreInFile = OpenCodeCLI.KeepsSignInsInFile(version); });
                }
                var created = await PostAsync(from, "/session", new JsonObject { ["title"] = "Hyperglide" }).ConfigureAwait(false);
                var id = created.Str("id") ?? throw new OpenCodeException(OpenCodeErrorKind.Failed, L10n.Tr("opencode.error.no_session"));
                ui.Post(() =>
                {
                    if (generation != gen || server != from) return;
                    sessionID = id;
                    string model;
                    try { model = ValidConfig().Model; } catch (Exception) { model = ""; }
                    DeliverLater(new ModelEvent.Initialized(id, model));
                    StartNextTurnIfIdle();
                });
            }
            catch (Exception e)
            {
                // Only an HTTP code or a fixed message: a transport error can quote the server's address.
                ui.Post(() => { if (generation == gen) LoseServer(e is OpenCodeException ? L10n.Format("opencode.error.prefix", e.Message) : L10n.Tr("opencode.error.no_session")); });
            }
        });
    }

    private void StopServer()
    {
        generation++;
        launchCancel?.Cancel();
        streamCancel?.Cancel();
        launchCancel = streamCancel = null;
        server?.Stop();
        server = null;
        signInsAreInFile = null;
        sessionID = null;
    }

    private void ServerExited(ulong gen)
    {
        if (generation != gen) return;
        // Before it said where it listens, it didn't start: the launch fails with the same words, whichever comes first.
        LoseServer(server is null ? new OpenCodeException(OpenCodeErrorKind.LaunchFailed).Message : L10n.Tr("opencode.error.stopped"));
    }

    /// <summary>The server didn't start or is gone, and the conversation with it. Every pending turn fails, once, and none is sent again:
    /// the server launched next may be signed in with another account.</summary>
    private void LoseServer(string message)
    {
        BackendLog.Info($"The OpenCode server is gone; {queue.Count} message(s) were waiting");
        var turn = active;
        int unsent = queue.Count;
        active = null;
        queue.Clear();
        StopServer(); // Nothing this server still reports counts from here on.
        IsRunning = false;
        lossMessage = message;
        conversationStarted = false;
        signIns = null;
        if (turn is not null) Enqueue(FailureEvents(message, turn.DurationMs, turn.WentOut ? TurnResult.ConnectionLostReason : TurnResult.ConnectionUnavailableReason));
        for (int i = 0; i < unsent; i++) Enqueue(FailureEvents(message, 0, TurnResult.ConnectionUnavailableReason));
        FlushOutbox();
    }

    // ---- Events

    private void ReadEvents(OpenCodeServer from, ulong gen)
    {
        streamCancel?.Cancel();
        var cancel = streamCancel = new();
        _ = Task.Run(async () =>
        {
            try
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
                idle.CancelAfter(options.StreamIdle);
                using var request = Request(from, HttpMethod.Get, "/event");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
                var splitter = new LineSplitter(keepEmpty: false, 64 * 1024 * 1024);
                var buffer = new byte[32 * 1024];
                while (await stream.ReadAsync(buffer, idle.Token).ConfigureAwait(false) is var n and > 0)
                {
                    idle.CancelAfter(options.StreamIdle);
                    var events = splitter.Push(buffer.AsSpan(0, n)).Select(OpenCodeTurnReader.Parse).OfType<JsonElement>().ToList();
                    if (events.Count > 0) ui.Post(() => { foreach (var e in events) if (generation == gen) Receive(e); });
                }
            }
            catch (Exception) { }
            // The stream ended while the server should be up: the running turn can't finish. Usually the server just died, and its
            // exit is reported any moment.
            if (!cancel.IsCancellationRequested) await Task.Delay(100).ConfigureAwait(false);
            ui.Post(() =>
            {
                if (generation != gen || cancel.IsCancellationRequested) return;
                if (active is not null) LoseServer(L10n.Tr("opencode.error.connection_lost"));
                else if (from.IsRunning) ReadEvents(from, gen);
            });
        });
    }

    private void Receive(JsonElement e)
    {
        if (active is not { } turn)
        {
            // A tool request after its turn ended (failed, interrupted): reject it anyway, or OpenCode's session waits for an answer
            // forever and later prompts queue behind it.
            if (sessionID is { } id)
                foreach (var asked in new OpenCodeTurnReader(id).Read(e).OfType<OpenCodeSignal.PermissionAsked>()) RejectPermission(asked.RequestID, id, false);
            return;
        }
        foreach (var signal in turn.Reader.Read(e))
        {
            if (active != turn) break;
            switch (signal)
            {
                case OpenCodeSignal.Text t:
                    if (!turn.MessageStarted) outbox.Enqueue(new ModelEvent.MessageStart());
                    turn.MessageStarted = true;
                    turn.Text.Append(t.Value);
                    outbox.Enqueue(new ModelEvent.TextDelta(t.Value));
                    break;
                case OpenCodeSignal.Usage u:
                    turn.Usage = new(u.Input ?? turn.Usage.Input, u.Output ?? turn.Usage.Output, u.CacheRead ?? turn.Usage.CacheRead, u.Finish ?? turn.Usage.Finish);
                    break;
                case OpenCodeSignal.Busy: turn.SawBusy = true; break;
                // An idle from the run before this one (an aborted turn) arrives before this turn's "busy".
                case OpenCodeSignal.Idle: if (turn.SawBusy) Complete(turn); break;
                case OpenCodeSignal.PermissionAsked p:
                    turn.RejectedTools.Add(p.Permission);
                    // The first rejection carries a message, which lets the model answer with commands in the same turn; later ones don't,
                    // which ends OpenCode's loop instead of letting it call tools forever.
                    RejectPermission(p.RequestID, turn.Reader.SessionID, turn.RejectedTools.Count == 1);
                    break;
                case OpenCodeSignal.Failed f: AbortSession(); Fail(turn, UserMessage(f.Message)); break;
                case OpenCodeSignal.Retrying r: AbortSession(); Fail(turn, UserMessage(r.Message)); break;
            }
        }
        FlushOutbox();
    }

    // ---- Turns

    private void StartNextTurnIfIdle()
    {
        while (active is null && IsRunning && server is { IsRunning: true } s && sessionID is { } id && queue.Count > 0)
        {
            HTTPModelConfig config;
            try { config = ValidConfig(); }
            catch (Exception e)
            {
                queue.RemoveAt(0);
                DeliverLater(FailureEvents(UserFacingException.Describe(e, "opencode.error.check_model"), 0));
                continue;
            }
            if (s.AgentPrompt != CurrentAgentPrompt())
            {
                // Custom instructions changed: relaunch with the new prompt, then run this turn.
                StopServer();
                LaunchIfNeeded();
                return;
            }
            var next = queue[0];
            queue.RemoveAt(0);
            BeginTurn(next.Text, config.SendsImages ? next.Image : null, config, s, id);
        }
    }

    private void BeginTurn(string text, byte[]? image, HTTPModelConfig config, OpenCodeServer to, string id)
    {
        var turn = active = new ActiveTurn(id);
        ui.Post(() =>
        {
            if (active != turn) return;
            // The last moment before anything goes out: the turn may have waited for the server or an earlier one.
            if (AccountMayHaveChanged) { Refuse(); return; }
            conversationStarted = turn.WentOut = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    var parts = new JsonArray();
                    if (image is not null) parts.Add(new JsonObject { ["type"] = "file", ["mime"] = "image/jpeg", ["filename"] = "screen.jpg", ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(image) });
                    parts.Add(new JsonObject { ["type"] = "text", ["text"] = text });
                    var (provider, model) = OpenCodeCLI.Split(config.Model);
                    await PostAsync(to, $"/session/{id}/prompt_async", new JsonObject
                    {
                        ["agent"] = OpenCodeCLI.AgentName, ["model"] = new JsonObject { ["providerID"] = provider, ["modelID"] = model }, ["parts"] = parts,
                    }).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    ui.Post(() =>
                    {
                        if (active != turn) return;
                        if (e is not OpenCodeException) { LoseServer(L10n.Tr("opencode.error.connection_lost")); return; } // No answer at all.
                        Fail(turn, L10n.Format("opencode.error.message_rejected", e.Message));
                        FlushOutbox();
                    });
                }
            });
        });
    }

    /// <summary>The account is, or may be, another one than the conversation was held with: the turn and every queued one fail unsent. So
    /// does whatever follows, until Restart or Shutdown.</summary>
    private void Refuse()
    {
        BackendLog.Info("OpenCode's sign-in may have changed: nothing was sent");
        active = null;
        int unsent = 1 + queue.Count;
        queue.Clear();
        for (int i = 0; i < unsent; i++) DeliverLater(FailureEvents(ConnectionIdentities.ChangedMessage, 0, TurnResult.ConnectionChangedReason));
    }

    private void Complete(ActiveTurn turn)
    {
        // The model called a tool instead of writing commands. This line can't parse as a command, so the agent loop reports it
        // and asks for commands, instead of the task ending on an "empty reply".
        if (turn.Text.Length == 0 && turn.RejectedTools.Count > 0) turn.Text.Append(ToolCallPlaceholder(turn.RejectedTools[0]));
        if (turn.Text.Length == 0) { Fail(turn, L10n.Format("http.error.empty_default", "OpenCode")); return; }
        active = null;
        var text = turn.Text.ToString();
        bool cutOffMidLine = turn.Usage.Finish is "length" or "content-filter" && !text.EndsWith('\n');
        if (turn.MessageStarted && !cutOffMidLine) outbox.Enqueue(new ModelEvent.MessageStop());
        outbox.Enqueue(new ModelEvent.Assistant(text, false));
        outbox.Enqueue(new ModelEvent.Result(MakeResult(turn, "success", text, cutOffMidLine ? TurnResult.OutputLimitReason : "completed")));
        StartNextTurnIfIdle();
    }

    private void Fail(ActiveTurn turn, string message)
    {
        if (active != turn) return;
        active = null;
        BackendLog.Info("An OpenCode turn failed"); // Neither the model nor the message: either can name the account.
        Enqueue(FailureEvents(message, turn.DurationMs));
        StartNextTurnIfIdle();
    }

    private static TurnResult MakeResult(ActiveTurn turn, string subtype, string? text, string reason) => new()
    {
        IsError = false, Subtype = subtype, Text = text, DurationMs = turn.DurationMs, InputTokens = turn.Usage.Input, OutputTokens = turn.Usage.Output,
        CacheReadTokens = turn.Usage.CacheRead, TerminalReason = reason,
    };

    private static ModelEvent[] FailureEvents(string message, int durationMs, string reason = TurnResult.ModelApiErrorReason) =>
        [new ModelEvent.Assistant(message, true), new ModelEvent.Result(new() { IsError = true, Subtype = "error", Text = message, DurationMs = durationMs, TerminalReason = reason })];

    /// <summary>The fixed message for the kind of error OpenCode reported. Its own words are never shown: they can quote a key, an address
    /// or a reply.</summary>
    internal static string UserMessage(string message)
    {
        var text = message.ToLowerInvariant();
        bool Mentions(params string[] words) => words.Any(text.Contains);
        // A code only as the whole message or right after "HTTP", "status" or "error", never digits inside an id.
        bool Status(string codes) => Regex.IsMatch(text, @"(?:^\s*|\b(?:http(?:/[0-9.]+)?|status(?: code)?|error)[\s:]+)(?:" + codes + @")(?![0-9a-z])");
        if (Mentions("free usage", "free limit", "free tier")) return L10n.Tr("opencode.error.free_limit");
        if (Mentions("rate limit", "too many requests", "quota") || Status("429")) return L10n.Format("http.error.429", "OpenCode", "");
        if (Mentions("unauthorized", "forbidden", "invalid api key", "invalid_api_key", "authentication", "providerautherror") || Status("401|403")) return L10n.Tr("opencode.error.auth");
        if (Mentions("model not found", "model_not_found", "modelnotfound", "unknown model", "no such model")) return L10n.Format("opencode.error.prefix", L10n.Tr("opencode.error.check_model"));
        if (Mentions("overloaded", "unavailable", "busy") || Status("503|529")) return L10n.Format("http.error.529", "OpenCode");
        if (Mentions("timeout", "timed out") || Status("504")) return L10n.Tr("opencode.error.timed_out");
        return L10n.Format("http.error.reported", "OpenCode", "");
    }

    /// <summary>Starts with "#", so the command parser reports it as invalid and the agent loop asks for commands (a line starting with a
    /// letter would pass as prose and end the task).</summary>
    internal static string ToolCallPlaceholder(string tool) => $"#tool-call {tool}: no tools exist here; write Hyperglide commands as plain lines\n";

    internal const string ToolRejection = "No tools are available. Reply only with Hyperglide commands, one per line, as plain text.";

    /// <summary>Falls back to the older endpoint. A request either endpoint no longer knows (404) was already answered, e.g. by an earlier
    /// reject or an abort. Only another failure aborts the run; an unanswered request never runs the tool either.</summary>
    private void RejectPermission(string requestID, string id, bool withMessage)
    {
        if (server is not { } to) return;
        _ = Task.Run(async () =>
        {
            var body = new JsonObject { ["reply"] = "reject" };
            // With a message, OpenCode hands the rejection back to the model in the same turn, so it can still answer.
            if (withMessage) body["message"] = ToolRejection;
            try { await PostAsync(to, $"/permission/{Uri.EscapeDataString(requestID)}/reply", body).ConfigureAwait(false); return; }
            catch (Exception e) { if (IsNotFound(e)) return; }
            try { await PostAsync(to, $"/session/{id}/permissions/{Uri.EscapeDataString(requestID)}", new JsonObject { ["response"] = "reject" }).ConfigureAwait(false); }
            catch (Exception e)
            {
                if (IsNotFound(e)) return;
                BackendLog.Info("Couldn't reject a tool permission request; aborting the run");
                await AbortAsync(to, id).ConfigureAwait(false);
            }
        });
    }
    private static bool IsNotFound(Exception e) => e is OpenCodeException { Detail: "HTTP 404" };

    private void AbortSession()
    {
        if (server is { } to && sessionID is { } id) _ = Task.Run(() => AbortAsync(to, id));
    }
    private static async Task AbortAsync(OpenCodeServer to, string id)
    {
        try { await PostAsync(to, $"/session/{id}/abort", []).ConfigureAwait(false); } catch (Exception) { }
    }

    private void DropTurns()
    {
        if (active is not null) AbortSession();
        active = null;
        queue.Clear();
        outbox.Clear();
    }

    // ---- HTTP

    private static HttpRequestMessage Request(OpenCodeServer to, HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(to.Url, path));
        request.Headers.TryAddWithoutValidation("Authorization", to.Authorization);
        return request;
    }
    private static Task<JsonElement?> PostAsync(OpenCodeServer to, string path, JsonObject body) => CallAsync(to, HttpMethod.Post, path, body, TimeSpan.FromSeconds(30));

    private static async Task<JsonElement?> CallAsync(OpenCodeServer to, HttpMethod method, string path, JsonObject? body, TimeSpan timeout)
    {
        using var limit = new CancellationTokenSource(timeout);
        using var request = Request(to, method, path);
        if (body is not null) request.Content = new ByteArrayContent(Json.Bytes(body)) { Headers = { ContentType = new("application/json") } };
        using var response = await Client.SendAsync(request, limit.Token).ConfigureAwait(false);
        var data = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
        // Its body can quote what was sent, or a key.
        if (!response.IsSuccessStatusCode) throw new OpenCodeException(OpenCodeErrorKind.Failed, $"HTTP {(int)response.StatusCode}");
        return Json.Parse(data).AsObject();
    }

    // ---- Event delivery

    private void Enqueue(params ReadOnlySpan<ModelEvent> events) { foreach (var e in events) outbox.Enqueue(e); }

    private void DeliverLater(params ReadOnlySpan<ModelEvent> events)
    {
        Enqueue(events);
        if (flushScheduled) return;
        flushScheduled = true;
        ui.Post(() => { flushScheduled = false; FlushOutbox(); });
    }

    private void FlushOutbox()
    {
        if (isFlushing) return;
        isFlushing = true;
        try { while (outbox.TryDequeue(out var e)) EventHandler?.Invoke(e); }
        finally { isFlushing = false; }
    }

    // ---- Connection test

    /// <summary>Runs one tiny turn through a server of its own, in a folder of its own, and reports whether it worked and how fast.</summary>
    public static Task<ModelConnectionTest> TestConnectionAsync(HTTPModelConfig config, CancellationToken cancel = default) =>
        TestConnectionAsync(config, new Options(), TimeSpan.FromSeconds(60), cancel);

    internal static async Task<ModelConnectionTest> TestConnectionAsync(HTTPModelConfig config, Options options, TimeSpan timeout, CancellationToken cancel)
    {
        var cancelled = new ModelConnectionTest(false, null, null, L10n.Format("http.error.cancelled", "OpenCode"));
        if (cancel.IsCancellationRequested) return cancelled;
        string folder;
        try { folder = WorkFolders.CreateTemporary("opencode-test"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(false, null, null, L10n.Tr("opencode.error.not_started")); }
        var probe = config with { SystemPrompt = "Reply with exactly the word: done", ExampleUser = "", ExampleReply = "" };
        var session = new OpenCodeSession(() => probe, options with { Folder = folder });
        long started = Stopwatch.GetTimestamp();
        int? firstToken = null;
        var ended = new TaskCompletionSource<TurnResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        static TurnResult Error(string message) => new() { IsError = true, Subtype = "error", Text = message };
        session.EventHandler = e =>
        {
            if (e is ModelEvent.TextDelta) firstToken ??= HTTPModelSession.Milliseconds(started);
            if (e is ModelEvent.Result r) ended.TrySetResult(r.Turn);
        };
        TurnResult result;
        try
        {
            await session.ui.InvokeAsync(() => session.Send("Say done.", null, null)).ConfigureAwait(false);
            result = await ended.Task.WaitAsync(timeout, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { result = Error(cancelled.Message); }
        catch (TimeoutException) { result = Error(L10n.Format("opencode.test.no_answer_within", ((int)timeout.TotalSeconds).ToString())); }
        catch (Exception e) { result = Error(UserFacingException.Describe(e)); }
        session.EventHandler = null;
        await session.ShutdownAndWaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        WorkFolders.Delete(folder);
        if (cancel.IsCancellationRequested) return cancelled;
        int total = HTTPModelSession.Milliseconds(started);
        return result.IsError ? new(false, firstToken, total, result.Text ?? L10n.Format("http.error.reported", "OpenCode", ""))
            : new(true, firstToken, total, L10n.Format("opencode.test.works", ((firstToken ?? total) / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)));
    }
}
