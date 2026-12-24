using System.Diagnostics;
using System.Globalization;
using System.Text;
namespace Hyperglide.Backends;

/// <summary>The model backend for HTTP APIs: Anthropic Messages-compatible, OpenAI Chat Completions-compatible, a local
/// Ollama server, or Codex. Behaves like the persistent CLI process: every Send gives exactly one Result, in order, even
/// on failure; a Send while a turn runs is queued; Interrupt aborts the running turn, which reports "interrupted";
/// Restart and Shutdown drop everything silently. Events never arrive from inside a call into the session.</summary>
public sealed class HTTPModelSession : IModelSession
{
    private static readonly HttpClient SharedClient = HTTPModelTransport.MakeClient();

    public Action<ModelEvent>? EventHandler { get; set; }
    /// <summary>Never called: there is no process that could exit.</summary>
    public Action<string?>? TerminationHandler { get; set; }
    /// <summary>Called when the built-in Anthropic preset rejects Opus 5.6 for lacking 30-day data retention. Returns a
    /// replacement message (e.g. confirming the switch to Opus 5.5), or null to keep the default.</summary>
    public Func<HTTPModelConfig, string?>? OnDataRetentionRefusal { get; set; }
    public bool IsRunning { get; private set; }

    private readonly UiContext ui = new();
    private readonly Func<HTTPModelConfig?> configProvider;
    private readonly HttpClient client;
    private readonly ReasoningEffortStore effortStore;

    private List<HTTPChatMessage> history = [];
    /// <summary>The server and key the history was collected with. A turn for another one starts without it.</summary>
    private Connection? historyConnection;
    private CodexConversationAccount? historyAccount;
    private readonly List<QueuedTurn> queue = [];
    private ActiveTurn? active;
    private ulong nextTurnID;
    private readonly Queue<ModelEvent> outbox = new();
    private bool isFlushing, flushScheduled;
    private (string Key, long At)? lastWarmUp;
    /// <summary>The models whose server rejected an optional feature this session.</summary>
    private readonly HashSet<(HTTPModelFeature, string)> rejectedFeatures = [];
    /// <summary>The effort the ladder stepped down to per model; mirrored in effortStore.</summary>
    private readonly Dictionary<string, string> loweredEffort = [];

    // Tests change these.
    internal CodexAccountTracker CodexAccounts = CodexAccountTracker.Shared;
    internal TimeSpan WarmUpInterval = TimeSpan.FromSeconds(20);
    internal int HistoryTurnLimit = 60, HistoryTrimTarget = 50;
    internal HTTPRetryPolicy RetryPolicy = HTTPRetryPolicy.Standard;
    internal Func<TimeSpan, CancellationToken, Task>? RetrySleep;
    internal IReadOnlyList<HTTPChatMessage> HistorySnapshot => history;
    internal int QueuedTurnCount => queue.Count;
    internal bool HasActiveTurn => active is not null;

    /// <summary>Kept in memory only; never printed or logged.</summary>
    private sealed record Connection(ModelBackend Backend, string BaseURL, string ApiKey)
    {
        public Connection(HTTPModelConfig c) : this(c.Backend, c.BaseURL.OriginalString, c.TrimmedAPIKey) { }
        public override string ToString() => "Connection";
    }

    /// <summary>Connection: what it was meant for when it was handed over; null when nothing could be sent then.</summary>
    private sealed record QueuedTurn(ulong Id, Connection? Connection, List<ChatBlock> Blocks);

    private sealed class ActiveTurn(ulong id, HTTPModelConfig config, HashSet<HTTPModelFeature> disabled)
    {
        public readonly ulong Id = id;
        public HTTPModelConfig Config = config;
        public readonly HashSet<HTTPModelFeature> DisabledFeatures = disabled;
        public readonly CancellationTokenSource Cancel = new();
        private readonly long startedAt = Stopwatch.GetTimestamp();
        /// <summary>A request of the turn was sent (not tracked for Codex, whose failures say so).</summary>
        public bool WentOut;
        /// <summary>False: the last check before a request didn't find the connection usable.</summary>
        public bool IsConfirmed = true;
        public bool MessageStarted, Finished;
        public readonly StringBuilder Text = new();
        public HTTPUsage Usage;
        public string? StopReason;
        /// <summary>With the output limit the request actually used, for error messages.</summary>
        public HTTPModelConfig EffectiveConfig => Config with { MaxTokens = new HTTPModelRequestPlan(Config, [], DisabledFeatures).OutputTokenLimit };
        public int DurationMs => Milliseconds(startedAt);
    }

    /// <param name="configProvider">Read at Start, Restart, WarmUp and the start of every turn; keep it cheap. Null means no
    /// provider is configured; an exception (a key that can't be used for this server) fails the start or the turn
    /// before anything is sent.</param>
    /// <param name="client">Tests inject a stub. It must not follow redirects by itself.</param>
    public HTTPModelSession(Func<HTTPModelConfig?> configProvider, HttpClient? client = null, ReasoningEffortStore? effortStore = null)
    {
        this.configProvider = configProvider;
        this.client = client ?? SharedClient;
        this.effortStore = effortStore ?? ReasoningEffortStore.InMemoryOnly;
    }

    // ---- IModelSession

    public void Start()
    {
        if (IsRunning)
        {
            // A task the user starts now is meant for the account known now, unless it continues a conversation. One whose
            // account can't be identified is never continued.
            if (active is null && queue.Count == 0 && (history.Count == 0 || historyAccount?.IsUnidentified == true))
            {
                ForgetConversation();
                AdoptKnownAccount();
            }
            return;
        }
        Begin(ValidConfig());
    }

    private void Begin(HTTPModelConfig config)
    {
        IsRunning = true;
        AdoptKnownAccount();
        DeliverLater(new ModelEvent.Initialized(Guid.NewGuid().ToString(), config.Model));
        WarmUp();
    }

    public void Send(string text, byte[]? imageJpeg, MessagePriority? priority)
    {
        if (!IsRunning) Start();
        List<ChatBlock> blocks = imageJpeg is null ? [] : [new ChatBlock.Jpeg(imageJpeg)];
        blocks.Add(new ChatBlock.Text(text));
        Connection? connection = null;
        try { connection = new(ValidConfig()); } catch (Exception) { } // The turn reports it.
        queue.Add(new(++nextTurnID, connection, blocks));
        if (priority == MessagePriority.Now && active is not null) Interrupt(); // Also starts the next queued turn.
        else StartNextTurnIfIdle();
    }

    public void Interrupt()
    {
        if (active is not { } turn) return;
        active = null;
        turn.Cancel.Cancel();
        var text = turn.Text.ToString();
        if (text.Length > 0) history.Add(HTTPChatMessage.Assistant(text));
        DropHistoryOfUnknownAccount();
        if (turn.MessageStarted) DeliverLater(new ModelEvent.MessageStop());
        DeliverLater(new ModelEvent.Result(MakeResult(false, "interrupted", text.Length == 0 ? null : text, turn.DurationMs, turn.Usage, "interrupted")));
        StartNextTurnIfIdle();
    }

    /// <summary>Drops the conversation and keeps running with the current configuration; the argument is ignored.</summary>
    public void Restart(ModelLaunchConfig? config)
    {
        DropEverything();
        IsRunning = false;
        Begin(ValidConfig());
    }

    public void Shutdown()
    {
        DropEverything();
        IsRunning = false;
    }

    /// <summary>Codex accounts only: the server and key of other providers are part of the agent's ConnectionIdentity.</summary>
    public bool AccountHasChanged => historyConnection?.Backend == ModelBackend.Codex && historyAccount?.HasChanged(CodexAccounts.Snapshot) == true;

    /// <summary>Also true once something went to a Codex account that can't be identified, even while its reply arrives: the
    /// first reply still counts, but nothing may follow it, and "Try again" doesn't repeat it.</summary>
    public bool AccountMayHaveChanged => historyConnection?.Backend == ModelBackend.Codex && historyAccount?.MayHaveChanged(CodexAccounts.Snapshot) == true;

    /// <summary>Change lists need the full element list they build on, so this turns false well before the history
    /// outgrows its budget (at 60% of it).</summary>
    public bool KeepsEarlierScreens
    {
        get
        {
            HTTPModelConfig? config;
            try { config = configProvider(); } catch (Exception) { return true; }
            return config is null || HTTPModelHistory.EstimatedTokens(history) < (long)config.EffectiveHistoryTokenBudget * 6 / 10;
        }
    }

    // ---- Warm-up

    /// <summary>Opens (or keeps open) the connection so the next turn doesn't pay for DNS, TCP and TLS; for Ollama, loads the
    /// model. Free, fire-and-forget, at most once per 20 s for the same server and model.</summary>
    public void WarmUp()
    {
        HTTPModelConfig? config;
        try { config = configProvider(); } catch (Exception) { return; }
        if (config is null || config.ValidationError() is not null || HTTPModelWire.WarmUpRequest(config) is not { } request) return;
        var key = $"{config.Backend.RawValue()}|{config.BaseURL}|{config.Model}";
        if (lastWarmUp is { } last && last.Key == key && Stopwatch.GetElapsedTime(last.At) < WarmUpInterval) return;
        lastWarmUp = (key, Stopwatch.GetTimestamp());
        _ = Task.Run(async () =>
        {
            try { await FetchAsync(client, request, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception e) { BackendLog.Info("Warm-up failed: " + e.GetType().Name); }
        });
    }

    /// <summary>One small request; redirects to another origin come back as the 3xx response.</summary>
    private static async Task<(HttpResponseMessage Response, byte[] Body)> FetchAsync(HttpClient client, WireRequest request, CancellationToken cancel)
    {
        using var idle = new HTTPModelTransport.IdleTimeout(request.Timeout, cancel);
        using var response = await HTTPModelTransport.SendFollowingAsync(client, request, true, idle).ConfigureAwait(false);
        return (response, await HTTPModelTransport.ReadBytesAsync(response, 32 * 1024 * 1024, false, idle).ConfigureAwait(false));
    }

    // ---- Settings helpers

    /// <summary>Sends a tiny one-line prompt and reports whether it worked and how fast, with the messages a failed turn shows.</summary>
    public static async Task<ModelConnectionTest> TestConnectionAsync(HTTPModelConfig config, HttpClient? client = null, CancellationToken cancel = default)
    {
        if (config.ValidationError() is { } problem) return new(false, null, null, problem.Description);
        if (config.Backend == ModelBackend.OpenCode) return await OpenCodeSession.TestConnectionAsync(config, cancel).ConfigureAwait(false);
        // A neutral probe: no example exchange. Reasoning models spend output tokens before the first visible one; the plan
        // raises the limit further whenever reasoning may be on.
        var probe = config with
        {
            SystemPrompt = "You are a connection test. Reply with exactly one word.", ExampleUser = "", ExampleReply = "",
            MaxTokens = config.Backend == ModelBackend.OpenAI ? 512 : 64, DisableThinking = true, PromptCaching = false, CompactOlderScreens = false,
        };
        var plan = new HTTPModelRequestPlan(probe, [HTTPChatMessage.User("Reply with the word: ready")]);
        long started = Stopwatch.GetTimestamp();
        int? firstTokenMs = null;
        try
        {
            await HTTPModelTransport.RunAsync(plan, client ?? SharedClient, e =>
            {
                if (e is HTTPStreamEvent.Text) firstTokenMs ??= Milliseconds(started);
            }, HTTPRetryPolicy.None, cancel: cancel).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            return new(false, firstTokenMs, Milliseconds(started), HTTPModelErrors.MessageFor(e, config), HTTPModelErrors.ReasonFor(e, config));
        }
        int total = Milliseconds(started);
        return new(true, firstTokenMs, total, L10n.Format("http.test.connected", config.ProviderName, config.Model)
            + (firstTokenMs is { } ms ? L10n.Format("http.test.first_token", ms.ToString()) : L10n.Tr("http.test.empty_reply")));
    }

    /// <summary>Names of the models installed in Ollama (GET /api/tags); empty on any error.</summary>
    public static async Task<IReadOnlyList<string>> OllamaModelsAsync(Uri baseURL, HttpClient? client = null)
    {
        try
        {
            var (response, body) = await FetchAsync(client ?? SharedClient,
                new(HttpMethod.Get, HTTPModelWire.OllamaURL(baseURL, "/api/tags"), TimeSpan.FromSeconds(5)), default).ConfigureAwait(false);
            if ((int)response.StatusCode != 200) return [];
            return [.. (Json.Parse(body).Get("models").List() ?? []).Select(m => m.Str("name") ?? m.Str("model")).OfType<string>()];
        }
        catch (Exception) { return []; }
    }

    /// <summary>The models the provider offers, sorted and deduplicated. modelsURL: an OpenAI-format list to use instead of the
    /// one derived from the base URL. The model in config may be empty. Throws ModelListingException.</summary>
    public static async Task<IReadOnlyList<string>> ListModelsAsync(HTTPModelConfig config, Uri? modelsURL = null, HttpClient? client = null, CancellationToken cancel = default)
    {
        if (config.Backend == ModelBackend.Codex)
        {
            try { return await CodexTransport.ListModelsAsync(cancel).ConfigureAwait(false); }
            catch (CodexException e) { throw new ModelListingException(e.Message); }
        }
        if (config.Backend == ModelBackend.OpenCode)
        {
            try { return await OpenCodeCLI.ListModelsAsync(cancel).ConfigureAwait(false); }
            catch (OpenCodeException e) { throw new ModelListingException(e.Message); }
        }
        if (config.EndpointValidationError() is { } problem && (modelsURL is null || problem.Kind != HTTPModelSessionErrorKind.MissingAPIKey))
            throw new ModelListingException(problem.Description);
        // The key belongs to the base URL's server: a list published elsewhere is asked without it.
        var listing = modelsURL is not null && !HTTPModelTransport.IsSameOrigin(config.BaseURL, modelsURL) ? config with { ApiKey = "" } : config;
        HttpResponseMessage response;
        byte[] body;
        WireRequest request;
        try
        {
            request = HTTPModelWire.ModelsRequest(listing, modelsURL);
            (response, body) = await FetchAsync(client ?? SharedClient, request, cancel).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            if (HTTPModelErrors.Transport(e, modelsURL ?? config.BaseURL) is { } t) throw new ModelListingException(HTTPModelErrors.TransportMessage(t, config));
            throw new ModelListingException(HTTPModelErrors.MessageFor(e, config));
        }
        if (HTTPModelTransport.RedirectFailure(response, request.Url) is { } redirect)
            throw new ModelListingException(HTTPModelErrors.MessageFor(new HTTPModelException(redirect), config));
        int status = (int)response.StatusCode;
        if (status is < 200 or >= 300)
            throw new ModelListingException(HTTPModelErrors.ListingMessage(status, Encoding.UTF8.GetString(body), request.Url, config), ModelListingException.ReasonFor(status));
        if (HTTPModelWire.ModelNames(body, request.Url) is not { } names) throw new ModelListingException(L10n.Format("http.error.list_unreadable", config.ProviderName));
        return SortedModels(names);
    }

    /// <summary>Deduplicated, in the order people expect: ignoring case, numbers by value.</summary>
    internal static List<string> SortedModels(IEnumerable<string> names) =>
        [.. names.Distinct().Order(StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering))];

    // ---- Turns

    private HTTPModelConfig ValidConfig()
    {
        var config = configProvider() ?? throw new HTTPModelSessionException(HTTPModelSessionErrorKind.NotConfigured);
        return config.ValidationError() is { } problem ? throw new HTTPModelSessionException(problem) : config;
    }

    private static string ModelKey(HTTPModelConfig c) => $"{c.Backend.RawValue()}|{HTTPModelConfig.NormalizedHost(c.BaseURL)}|{c.Model}";

    private static bool IsConnectionChanged(Exception e) => e is HTTPModelSessionException { Error.Kind: HTTPModelSessionErrorKind.ConnectionChanged };

    private void StartNextTurnIfIdle()
    {
        while (active is null && IsRunning && queue.Count > 0)
        {
            var next = queue[0];
            queue.RemoveAt(0);
            HTTPModelConfig config;
            try { config = ValidConfig(); }
            catch (Exception e)
            {
                if (IsConnectionChanged(e)) { ConnectionChanged(e, false, 0, default); return; }
                // The provider changed under us (key removed…): this turn fails, the next one may still run. Its text isn't kept
                // either: nothing says which connection it would be sent on later.
                DeliverLater(FailureEvents(UserFacingException.Describe(e, "http.error.check_model_settings"), 0, default));
                continue;
            }
            RunTurn(next, config);
        }
    }

    private void RunTurn(QueuedTurn next, HTTPModelConfig config)
    {
        var connection = new Connection(config);
        // It waited behind another turn, and the connection changed meanwhile: it stays with the one it was meant for.
        if (next.Connection != connection)
        {
            ConnectionChanged(new HTTPModelSessionException(HTTPModelSessionErrorKind.ConnectionChanged), false, 0, default);
            return;
        }
        if (historyConnection != connection) ForgetConversation();
        historyConnection = connection;

        CodexConversationAccount? account = null;
        ulong? expectedRevision = null;
        if (config.Backend == ModelBackend.Codex)
        {
            var known = CodexAccounts.Snapshot;
            account = historyAccount ??= new(known);
            var (changed, expected) = account.Continue(known);
            if (changed) { ConnectionChanged(new CodexException(CodexFailureKind.AccountChanged), false, 0, default); return; }
            expectedRevision = expected;
        }

        var key = ModelKey(config);
        config = config with
        {
            ReasoningEffort = ReasoningEffortLadder.Resolved(config.ReasoningEffort, loweredEffort.GetValueOrDefault(key) ?? effortStore.Effort(config)),
        };
        var disabled = Enum.GetValues<HTTPModelFeature>().Where(f => rejectedFeatures.Contains((f, key))).ToHashSet();
        if (!config.SendsImages) disabled.Add(HTTPModelFeature.Images);
        // A model that can't see images keeps the note in the history, not the screenshot.
        var blocks = disabled.Contains(HTTPModelFeature.Images) ? HTTPModelHistory.WithoutImages(next.Blocks) : next.Blocks;
        history = HTTPModelHistory.AppendingUser(blocks, history, config.CompactOlderScreens);
        history = HTTPModelHistory.Trimmed(history, HistoryTurnLimit, HistoryTrimTarget);
        history = HTTPModelHistory.Budgeted(history, config.EffectiveHistoryTokenBudget);

        var turn = active = new ActiveTurn(next.Id, config, disabled);
        var plan = new HTTPModelRequestPlan(config, [.. history], disabled);
        var (retry, sleep, accounts, token) = (RetryPolicy, RetrySleep, CodexAccounts, turn.Cancel.Token);
        void Emit(HTTPStreamEvent e) => ui.Post(() => Receive(e, turn.Id));
        _ = Task.Run(async () =>
        {
            Exception error = new HTTPModelException(new HTTPModelFailure.Truncated());
            try
            {
                if (account is not null)
                    // The account is read again in the process that runs the turn, before it gets anything. Another one than
                    // expected ends the turn: only the user can send it there.
                    await CodexTransport.RunAsync(plan, expectedRevision, e =>
                    {
                        account.NoteAnswer(accounts.Snapshot);
                        Emit(e);
                    }, token).ConfigureAwait(false);
                else
                    await HTTPModelTransport.RunAsync(plan, client, Emit, retry, sleep,
                        () => ui.InvokeAsync(() => ConfirmConnection(connection, turn.Id)), cancel: token).ConfigureAwait(false);
            }
            catch (Exception e) { error = e; }
            ui.Post(() =>
            {
                if (LiveTurn(turn.Id) is not { } live) return;
                Fail(live, error);
                FlushOutbox();
            });
        }, CancellationToken.None);
    }

    private ActiveTurn? LiveTurn(ulong id) => active is { Finished: false } t && t.Id == id ? t : null;

    private void Receive(HTTPStreamEvent e, ulong turnID)
    {
        if (LiveTurn(turnID) is not { } turn) return;
        void MessageStart()
        {
            if (turn.MessageStarted) return;
            turn.MessageStarted = true;
            outbox.Enqueue(new ModelEvent.MessageStart());
        }
        switch (e)
        {
            case HTTPStreamEvent.Started: MessageStart(); break;
            case HTTPStreamEvent.Text t:
                MessageStart();
                turn.Text.Append(t.Value);
                outbox.Enqueue(new ModelEvent.TextDelta(t.Value));
                break;
            case HTTPStreamEvent.Usage u: turn.Usage = turn.Usage.Merged(u.Value); break;
            case HTTPStreamEvent.StopReason s: turn.StopReason = s.Reason; break;
            case HTTPStreamEvent.FeatureRejected f:
                rejectedFeatures.Add((f.Feature, ModelKey(turn.Config)));
                turn.DisabledFeatures.Add(f.Feature);
                if (f.Feature == HTTPModelFeature.Images) history = HTTPModelHistory.WithoutImages(history);
                if (f.Feature == HTTPModelFeature.ReasoningEffort)
                {
                    // Every step of the ladder was rejected: the field is left out, and nothing is remembered.
                    loweredEffort.Remove(ModelKey(turn.Config));
                    effortStore.Forget(turn.Config);
                }
                BackendLog.Info($"{turn.Config.ProviderName} rejected {f.Feature} for {turn.Config.Model}; sending without it");
                break;
            case HTTPStreamEvent.EffortLowered l:
                loweredEffort[ModelKey(turn.Config)] = l.Effort;
                effortStore.Remember(l.Effort, turn.Config);
                turn.Config = turn.Config with { ReasoningEffort = l.Effort };
                BackendLog.Info($"{turn.Config.ProviderName} rejected the reasoning effort for {turn.Config.Model}; trying {l.Effort}");
                break;
            case HTTPStreamEvent.Finished: Complete(turn); break;
        }
        FlushOutbox();
    }

    private void Complete(ActiveTurn turn)
    {
        var text = turn.Text.ToString();
        if (text.Length == 0) { Fail(turn, new HTTPModelException(new HTTPModelFailure.EmptyReply(turn.StopReason))); return; }
        turn.Finished = true;
        active = null;
        history.Add(HTTPChatMessage.Assistant(text));
        // A reply cut off by the output limit mid-line is not a complete message: its last line must not run (`click #1` of
        // `click #12`), so no MessageStop (which would parse it) and a reason saying why. Ollama says "length".
        bool cutOffMidLine = turn.StopReason is "max_tokens" or "length" or "refusal" or "model_context_window_exceeded" && !text.EndsWith('\n');
        if (turn.MessageStarted && !cutOffMidLine) outbox.Enqueue(new ModelEvent.MessageStop());
        outbox.Enqueue(new ModelEvent.Assistant(text, false));
        outbox.Enqueue(new ModelEvent.Result(MakeResult(false, "success", text, turn.DurationMs, turn.Usage, cutOffMidLine ? TurnResult.OutputLimitReason : "completed")));
        // The request may still be reading the stream's last bytes; it finishes on its own so the connection stays reusable.
        StartNextTurnIfIdle();
    }

    private void Fail(ActiveTurn turn, Exception error)
    {
        turn.Finished = true;
        active = null;
        turn.Cancel.Cancel();
        var codex = (error as CodexException)?.Failure.Kind;
        if (codex is CodexFailureKind.AccountChanged or CodexFailureKind.AccountChangedDuringTurn || IsConnectionChanged(error))
        {
            bool wasSent = turn.WentOut || codex == CodexFailureKind.AccountChangedDuringTurn;
            BackendLog.Info($"The connection changed (turn sent: {wasSent}): nothing more is sent");
            ConnectionChanged(error, wasSent, turn.DurationMs, turn.Usage);
            return;
        }
        var effective = turn.EffectiveConfig;
        var message = HTTPModelErrors.MessageFor(error, effective);
        var reason = TurnResult.ModelApiErrorReason;
        if (HTTPModelErrors.ReasonFor(error, effective) == HTTPModelErrorReason.DataRetentionRequired)
        {
            reason = TurnResult.DataRetentionRefusalReason;
            message = OnDataRetentionRefusal?.Invoke(effective) ?? message;
        }
        BackendLog.Info($"Turn failed ({turn.Config.ProviderName}, {turn.Config.Model}): {LogDescription(error)}");
        // Keep roles alternating: partial output stays as the reply; with none, the next user message merges into this one.
        if (turn.Text.Length > 0) history.Add(HTTPChatMessage.Assistant(turn.Text.ToString()));
        // The key or the configuration is gone: nothing says which connection the conversation would go on with.
        if (!turn.IsConfirmed) ForgetConversation();
        DropHistoryOfUnknownAccount();
        foreach (var e in FailureEvents(message, turn.DurationMs, turn.Usage, reason)) outbox.Enqueue(e);
        StartNextTurnIfIdle();
    }

    /// <summary>The conversation may belong to another account: drops it and fails the turn, and every queued one, which are
    /// never sent. wasSent: the turn itself had gone out already.</summary>
    private void ConnectionChanged(Exception error, bool wasSent, int durationMs, HTTPUsage usage)
    {
        var message = UserFacingException.Describe(error);
        int unsent = queue.Count;
        queue.Clear();
        ForgetConversation();
        historyAccount = CodexConversationAccount.Refusing(); // Until the next Start(): the user's next task.
        for (int i = 0; i <= unsent; i++)
            DeliverLater(FailureEvents(message, durationMs, usage, i == 0 && wasSent ? TurnResult.ConnectionLostReason : TurnResult.ConnectionChangedReason));
    }

    /// <summary>Called before every request of a turn: throws unless it still goes out on the connection it was begun with.</summary>
    private void ConfirmConnection(Connection connection, ulong turnID)
    {
        var turn = LiveTurn(turnID) ?? throw new OperationCanceledException();
        turn.IsConfirmed = false;
        if (new Connection(ValidConfig()) != connection) throw new HTTPModelSessionException(HTTPModelSessionErrorKind.ConnectionChanged);
        turn.IsConfirmed = turn.WentOut = true;
    }

    private void ForgetConversation()
    {
        history = [];
        historyConnection = null;
    }

    private void AdoptKnownAccount() => historyAccount = new(CodexAccounts.Snapshot);

    /// <summary>A Codex turn ended before any answer while no account was known: nothing says whom its text was for.</summary>
    private void DropHistoryOfUnknownAccount()
    {
        if (historyConnection?.Backend != ModelBackend.Codex || historyAccount?.IsUndetermined != true) return;
        history = [];
        historyAccount = CodexConversationAccount.AfterUnansweredTurn(CodexAccounts.Snapshot);
    }

    private static TurnResult MakeResult(bool isError, string subtype, string? text, int durationMs, HTTPUsage usage, string reason) => new()
    {
        IsError = isError, Subtype = subtype, Text = text, DurationMs = durationMs, InputTokens = usage.Input,
        OutputTokens = usage.Output, CacheReadTokens = usage.CacheRead, TerminalReason = reason,
    };

    private static ModelEvent[] FailureEvents(string message, int durationMs, HTTPUsage usage, string reason = TurnResult.ModelApiErrorReason) =>
        [new ModelEvent.Assistant(message, true), new ModelEvent.Result(MakeResult(true, "error", message, durationMs, usage, reason))];

    private void DropEverything()
    {
        if (active is { } turn) { turn.Finished = true; turn.Cancel.Cancel(); }
        active = null;
        queue.Clear();
        outbox.Clear();
        ForgetConversation();
    }

    // ---- Event delivery

    /// <summary>Queues events and delivers them later, never from inside the caller's call.</summary>
    private void DeliverLater(params ReadOnlySpan<ModelEvent> events)
    {
        foreach (var e in events) outbox.Enqueue(e);
        if (flushScheduled) return;
        flushScheduled = true;
        ui.Post(() => { flushScheduled = false; FlushOutbox(); });
    }

    /// <summary>Re-entrant calls (a handler calling back into the session) only queue; the outer loop delivers.</summary>
    private void FlushOutbox()
    {
        if (isFlushing) return;
        isFlushing = true;
        try { while (outbox.TryDequeue(out var e)) EventHandler?.Invoke(e); }
        finally { isFlushing = false; }
    }

    private static string LogDescription(Exception e) => e switch
    {
        HTTPModelException h => h.Failure.LogDescription,
        HTTPModelSessionException s => "config: " + s.Error.Kind,
        CodexException c => "codex: " + c.Failure.LogDescription,
        _ => e.GetType().Name,
    };

    internal static int Milliseconds(long since) => (int)Stopwatch.GetElapsedTime(since).TotalMilliseconds;
}

public enum ModelListingReason
{
    /// <summary>404: the server may still take a model id typed by hand.</summary>
    NotFound,
    /// <summary>401 or 403: typing an id doesn't get around that.</summary>
    AccessDenied,
    Other,
}

/// <summary>Why listing models failed, as a message for the user.</summary>
public sealed class ModelListingException(string message, ModelListingReason reason = ModelListingReason.Other) : UserFacingException
{
    public override string Message => message;
    public ModelListingReason Reason => reason;
    public static ModelListingReason ReasonFor(int status) => status switch { 404 => ModelListingReason.NotFound, 401 or 403 => ModelListingReason.AccessDenied, _ => ModelListingReason.Other };
}
