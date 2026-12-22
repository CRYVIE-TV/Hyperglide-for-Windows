using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Hyperglide.Backends;

internal sealed record CodexTurnRequest(string Model, string BaseInstructions, IReadOnlyList<CodexInput> Input)
{
    public string? Effort { get; init; }
    /// <summary>Fails the request when nothing arrives for this long.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Fails the request when it runs longer than this, whatever arrives.</summary>
    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(300);
    /// <summary>The account revision the earlier conversation in Input belongs to. When Codex has another account, the request fails
    /// with AccountChanged before anything is sent. Null = not checked.</summary>
    public ulong? ExpectedAccountRevision { get; init; }
}

/// <summary>What is known once a server may be used.</summary>
internal sealed record CodexServerSession(string Cwd, List<string> McpServers, List<string> Plugins, ulong AccountRevision);

/// <summary>A quick selection's answer no longer matches the tracker: says nothing about the session.</summary>
internal sealed class CodexQuickSelectionNotTrustedException : Exception;

/// <summary>Runs model requests through a local app-server signed in with the user's ChatGPT account. Every request gets its own
/// process, its own empty working directory and an ephemeral thread, all gone when it ends. The conversation is sent with
/// each request as a transcript. Nothing the user says or sees is logged.</summary>
internal static class CodexTransport
{
    private static volatile ICodexLauncher? launcherOverride;
    private static readonly ICodexLauncher RealLauncher = new CodexProcessLauncher(() => CodexAppServer.Locate(CodexAppServer.ConfiguredPath?.Invoke()));

    public static ICodexLauncher Launcher => launcherOverride ?? RealLauncher;
    /// <summary>Tests only: replaces the process (null restores it).</summary>
    public static void SetLauncherForTesting(ICodexLauncher? launcher) => launcherOverride = launcher;

    /// <summary>Sends the plan to Codex and reports the reply in the events an HTTP stream produces.</summary>
    public static Task RunAsync(HTTPModelRequestPlan plan, ulong? expectedAccountRevision, Action<HTTPStreamEvent> emit, CancellationToken cancel)
    {
        var c = plan.Config;
        var idle = c.RequestTimeout > TimeSpan.FromSeconds(5) ? c.RequestTimeout : TimeSpan.FromSeconds(5);
        return RunTurnAsync(new(c.Model.Trim(), c.SystemPrompt, InputFor(plan))
        {
            Effort = c.ReasoningEffort, IdleTimeout = idle, TotalTimeout = idle * 5 > TimeSpan.FromSeconds(300) ? idle * 5 : TimeSpan.FromSeconds(300),
            ExpectedAccountRevision = expectedAccountRevision,
        }, Launcher, CodexAccountTracker.Shared, emit, cancel);
    }

    /// <summary>Earlier turns (and the example exchange) as one transcript, then the newest user message with its screenshot.
    /// Screenshots of earlier turns are never sent again.</summary>
    public static List<CodexInput> InputFor(HTTPModelRequestPlan plan)
    {
        bool endsWithUser = plan.Messages is [.., { Role: ChatRole.User }];
        var latest = endsWithUser ? plan.Messages[^1] : HTTPChatMessage.User("Continue.");
        var earlier = endsWithUser ? plan.Messages.SkipLast(1).ToList() : [.. plan.Messages];
        var text = new StringBuilder();
        var c = plan.Config;
        if (c.ExampleUser.Length > 0 && c.ExampleReply.Length > 0)
            text.Append($"<example_exchange>\n[User]\n{c.ExampleUser}\n[Assistant]\n{c.ExampleReply}\n</example_exchange>\n\n");
        if (earlier.Count > 0)
        {
            text.Append("<conversation_so_far>\n");
            foreach (var m in earlier)
            {
                text.Append(m.Role == ChatRole.User ? "[User]\n" : "[Assistant]\n");
                foreach (var b in m.Blocks) text.Append(b is ChatBlock.Text t ? t.Value : HTTPModelHistory.OmittedScreenshotNote).Append('\n');
            }
            text.Append("</conversation_so_far>\n\nThe newest user message follows; reply to it.\n\n");
        }
        List<CodexInput> images = [];
        void Add(string part) => text.Append(text.Length == 0 || text[^1] == '\n' ? "" : "\n\n").Append(part);
        foreach (var b in latest.Blocks)
        {
            if (b is ChatBlock.Text t) Add(t.Value);
            else if (plan.SendsImages) images.Add(new CodexInput.Jpeg(((ChatBlock.Jpeg)b).Data));
            else Add(HTTPModelHistory.ImageUnsupportedNote);
        }
        return [new CodexInput.Text(text.ToString()), .. images];
    }

    // ---- Session

    /// <summary>Codex has to answer each request that comes before the conversation within this long.</summary>
    public static readonly TimeSpan SetupLimit = TimeSpan.FromSeconds(20);

    /// <summary>The first steps on every new server: initialize, then the configuration. One that sends data elsewhere stops
    /// everything before Codex touches the account.</summary>
    public static async Task<(string Cwd, List<string> McpServers, List<string> Plugins)> PrepareAsync(CodexConnection connection, TimeSpan limit, CancellationToken cancel)
    {
        await connection.RequestAsync("initialize", CodexAppServer.InitializeParams(), cancel, limit).ConfigureAwait(false);
        connection.Channel.Send(CodexAppServer.NotificationLine("initialized"));
        var cwd = connection.Channel.WorkDirectory;
        var (servers, plugins) = CodexAppServer.ConfiguredNames(
            await connection.RequestAsync(CodexAppServer.ConfigReadMethod, new JsonObject { ["cwd"] = cwd }, cancel, limit).ConfigureAwait(false));
        return (cwd, servers, plugins);
    }

    private static async Task<CodexServerSession> OpenSessionAsync(CodexConnection connection, CodexAccountTracker tracker, bool refreshing, CodexAccountSnapshot? baseline, CancellationToken cancel)
    {
        var (cwd, servers, plugins) = await PrepareAsync(connection, SetupLimit, cancel).ConfigureAwait(false);
        ulong revision;
        if (baseline is not null)
        {
            // Never renews; a refused session may still report its account.
            if (tracker.NeedsSessionRefresh) throw new CodexQuickSelectionNotTrustedException();
            var account = await ReadAccountAsync(connection, tracker, false, SetupLimit, cancel).ConfigureAwait(false);
            CodexAppServer.CheckAccount(account);
            cancel.ThrowIfCancellationRequested();
            revision = tracker.Confirmed(CodexAccountIdentity.From(account), baseline) ?? throw new CodexQuickSelectionNotTrustedException();
        }
        else
        {
            bool refresh = refreshing || tracker.NeedsSessionRefresh;
            var account = await ReadAccountAsync(connection, tracker, refresh, SetupLimit, cancel).ConfigureAwait(false);
            CodexAppServer.CheckAccount(account);
            revision = tracker.Confirmed(CodexAccountIdentity.From(account), refresh);
        }
        connection.SessionConfirmed = true;
        return new(cwd, servers, plugins, revision);
    }

    public static async Task<JsonElement?> ReadAccountAsync(CodexConnection connection, CodexAccountTracker tracker, bool refreshing, TimeSpan limit, CancellationToken cancel)
    {
        Task<JsonElement?> Read(bool refresh) => connection.RequestAsync(CodexAppServer.AccountReadMethod, new JsonObject { ["refreshToken"] = refresh }, cancel, limit);
        if (!refreshing) return await Read(false).ConfigureAwait(false);
        try { return await Read(true).ConfigureAwait(false); }
        // A CLI that can't be asked to renew the session still says who is signed in.
        catch (CodexException e) when (e.Failure is { Kind: CodexFailureKind.RequestRefused, Code: -32602 }) { return await Read(false).ConfigureAwait(false); }
        catch (CodexException e) when (e.Kind == CodexFailureKind.NotSignedIn)
        {
            // Codex may keep the dead session and report its account to a read that doesn't renew it.
            tracker.SessionRefused();
            throw;
        }
    }

    /// <summary>Starts a server, opens a session and runs body on it; always ends the server. What this proves about the CLI and the
    /// account goes to tracker. baseline: a quick selection's; an answer that no longer matches throws without changing tracker.</summary>
    public static async Task<T> WithSessionAsync<T>(ICodexLauncher launcher, CodexAccountTracker tracker, Func<CodexConnection, CodexServerSession, Task<T>> body,
        CancellationToken cancel, bool refreshing = false, CodexAccountSnapshot? baseline = null, TimeSpan? idleTimeout = null, TimeSpan? totalTimeout = null, Action<ICodexChannel>? onCancel = null)
    {
        cancel.ThrowIfCancellationRequested();
        void Keep(CodexFailure failure, bool sessionConfirmed)
        {
            if (baseline is not null) cancel.ThrowIfCancellationRequested();
            if (!tracker.Record(failure, sessionConfirmed, baseline)) throw new CodexQuickSelectionNotTrustedException();
        }
        ICodexChannel channel;
        try { channel = launcher.Launch(); }
        catch (CodexException e) { Keep(e.Failure, false); throw; }
        var connection = new CodexConnection(channel, idleTimeout ?? SetupLimit, totalTimeout ?? TimeSpan.FromSeconds(30));
        try
        {
            using var _ = cancel.Register(() => { onCancel?.Invoke(channel); channel.Close(); });
            return await body(connection, await OpenSessionAsync(connection, tracker, refreshing, baseline, cancel).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            cancel.ThrowIfCancellationRequested();
            if (e is CodexException c) Keep(c.Failure, connection.SessionConfirmed);
            throw;
        }
        finally { channel.Close(); }
    }

    // ---- Model list

    public static Task<List<string>> ListModelsAsync(CancellationToken cancel) => Task.Run(() => ListModelsAsync(Launcher, CodexAccountTracker.Shared, cancel), cancel);

    /// <summary>The models the account can use, default first. Codex lists models without an account too, so the list is only asked
    /// for once the account is confirmed.</summary>
    public static Task<List<string>> ListModelsAsync(ICodexLauncher launcher, CodexAccountTracker tracker, CancellationToken cancel = default) =>
        WithSessionAsync(launcher, tracker, async (connection, _) =>
        {
            var result = await connection.RequestAsync("model/list", new JsonObject { ["includeHidden"] = false }, cancel, SetupLimit).ConfigureAwait(false);
            return (result.Get("data").List() ?? []).OrderByDescending(m => m.Bool("isDefault") == true).Select(m => m.Str("id") ?? m.Str("model")).OfType<string>().ToList();
        }, cancel);

    // ---- One turn

    /// <summary>Opens a session, then a locked-down ephemeral thread, runs one turn and ends the server.</summary>
    public static async Task RunTurnAsync(CodexTurnRequest request, ICodexLauncher launcher, CodexAccountTracker tracker, Action<HTTPStreamEvent> emit, CancellationToken cancel = default)
    {
        // While it runs, the session it uses can't be replaced by a sign-in.
        tracker.BeginTurn();
        var ids = new CodexTurnIDs();
        // Stop the model first (best effort), then end the process.
        void Interrupt(ICodexChannel channel)
        {
            try { if (ids.InterruptLine() is { } line) channel.Send(line); } catch (CodexException) { }
        }
        try
        {
            await WithSessionAsync(launcher, tracker, async (connection, session) =>
            {
                try { await DriveAsync(request, connection, session, tracker, ids, emit, cancel).ConfigureAwait(false); }
                catch (CodexException)
                {
                    if (connection.AccountWasUpdated) tracker.EndAccount();
                    // A turn may still be running on the server: stop it before the process goes.
                    if (!cancel.IsCancellationRequested) Interrupt(connection.Channel);
                    throw;
                }
                return true;
            }, cancel, idleTimeout: request.IdleTimeout, totalTimeout: request.TotalTimeout, onCancel: Interrupt).ConfigureAwait(false);
        }
        catch (CodexException e)
        {
            BackendLog.Info("Codex request failed: " + e.Failure.LogDescription);
            throw;
        }
        finally { tracker.EndTurn(); }
    }

    private static async Task DriveAsync(CodexTurnRequest request, CodexConnection connection, CodexServerSession session, CodexAccountTracker tracker,
        CodexTurnIDs ids, Action<HTTPStreamEvent> emit, CancellationToken cancel)
    {
        if (request.ExpectedAccountRevision is { } expected && expected != session.AccountRevision) throw new CodexException(CodexFailureKind.AccountChanged);
        connection.ChangeOfAccount = CodexFailureKind.AccountChanged;
        var thread = await connection.RequestAsync("thread/start", CodexAppServer.ThreadStartParams(request.Model, request.BaseInstructions, session.Cwd, session.McpServers, session.Plugins), cancel).ConfigureAwait(false);
        // Nothing was sent yet: a substituted model or a project instruction file stops the request here.
        var threadID = CodexAppServer.CheckThreadStart(thread, request.Model, CodexAppServer.CodexHome());
        ids.Thread = threadID;
        // Text that comes now answers nobody. Only a tool or a hook that starts counts.
        var early = new CodexTurnState(threadID, request.Model);
        await connection.ReadArrivedAsync((m, p) => early.Handle(m, p), cancel).ConfigureAwait(false);
        // Another request may have found a different account, or none, while this one waited for its thread.
        if (tracker.Snapshot.AccountRevision != session.AccountRevision) throw new CodexException(CodexFailureKind.AccountChanged);
        var turn = new CodexTurnState(threadID, request.Model);
        void Handle(string method, JsonElement? p) { foreach (var e in turn.Handle(method, p)) emit(e); }
        connection.ChangeOfAccount = CodexFailureKind.AccountChangedDuringTurn;
        var started = await connection.RequestAsync("turn/start", CodexAppServer.TurnStartParams(threadID, request.Input, request.Effort), cancel, onNotification: Handle).ConfigureAwait(false);
        if (started.Get("turn").Str("id") is { } turnID) ids.Turn = turnID;
        while (!turn.IsDone)
        {
            switch (await connection.NextAsync(cancel).ConfigureAwait(false))
            {
                case CodexMessage.Notification n: Handle(n.Method, n.Params); break;
                case CodexMessage.Request r: connection.Reject(r); break;
            }
        }
        foreach (var e in turn.Finish()) emit(e);
    }
}

/// <summary>The ids needed to interrupt the running turn, readable from a cancellation.</summary>
internal sealed class CodexTurnIDs
{
    public volatile string? Thread, Turn;
    /// <summary>turn/interrupt for the running turn, once its ids are known.</summary>
    public byte[]? InterruptLine() => Thread is { } t && Turn is { } u
        ? CodexAppServer.RequestLine(999_999, "turn/interrupt", new JsonObject { ["threadId"] = t, ["turnId"] = u }) : null;
}

/// <summary>Requests and replies on one channel, with the request's time limits. Used by one task at a time.</summary>
internal sealed class CodexConnection(ICodexChannel channel, TimeSpan idleTimeout, TimeSpan totalTimeout)
{
    public ICodexChannel Channel => channel;
    /// <summary>account/read found a ChatGPT account on this connection.</summary>
    public bool SessionConfirmed;
    /// <summary>Set once the checked account is relied on: what account/updated means from then on. It says that the sign-in changed,
    /// never whose it is now, so nothing after it counts as the same account.</summary>
    public CodexFailureKind? ChangeOfAccount;
    /// <summary>An account/updated ended the request.</summary>
    public bool AccountWasUpdated { get; private set; }
    public int LastRequestID { get; private set; }
    private readonly TimeSpan deadline = Clock.Now + totalTimeout;

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    /// <summary>The next JSON-RPC message (other lines are skipped). Throws ProcessExited at the end of the output and TimedOut past
    /// either limit, or past limit after since.</summary>
    public async Task<CodexMessage> NextAsync(CancellationToken cancel, TimeSpan? limit = null, TimeSpan? since = null)
    {
        var start = since ?? Clock.Now;
        while (true)
        {
            var now = Clock.Now;
            if (now >= deadline) throw CodexException.TimedOut(totalTimeout);
            var remaining = Min(idleTimeout, deadline - now);
            if (limit is { } l)
            {
                if (now >= start + l) throw CodexException.TimedOut(l);
                remaining = Min(remaining, start + l - now);
            }
            var line = await channel.NextLineAsync(remaining, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (line is null) throw new CodexException(CodexFailureKind.ProcessExited);
            if (Read(line) is { } message) return message;
        }
    }

    /// <summary>Handles the messages that have already arrived. A server that never stops sending runs into the time limit.</summary>
    public async Task ReadArrivedAsync(Action<string, JsonElement?> onNotification, CancellationToken cancel)
    {
        while (true)
        {
            if (Clock.Now >= deadline) throw CodexException.TimedOut(totalTimeout);
            string? line;
            try { line = await channel.NextLineAsync(TimeSpan.Zero, cancel).ConfigureAwait(false); }
            catch (CodexException e) when (e.Kind == CodexFailureKind.TimedOut) { return; }
            if (line is null) throw new CodexException(CodexFailureKind.ProcessExited);
            switch (Read(line))
            {
                case CodexMessage.Request r: Reject(r); break;
                case CodexMessage.Notification n: onNotification(n.Method, n.Params); break;
            }
        }
    }

    private CodexMessage? Read(string line)
    {
        var message = CodexAppServer.Parse(line);
        if (ChangeOfAccount is not { } change || message is not CodexMessage.Notification { Method: CodexAppServer.AccountUpdatedMethod }) return message;
        AccountWasUpdated = true;
        throw new CodexException(change);
    }

    /// <summary>Sends a request without waiting for its reply; returns its id.</summary>
    public int Send(string method, JsonObject parameters)
    {
        channel.Send(CodexAppServer.RequestLine(++LastRequestID, method, parameters));
        return LastRequestID;
    }

    /// <summary>Sends a request and waits for its reply, at most limit (whatever else arrives).</summary>
    public async Task<JsonElement?> RequestAsync(string method, JsonObject parameters, CancellationToken cancel, TimeSpan? limit = null, Action<string, JsonElement?>? onNotification = null)
    {
        var start = Clock.Now;
        int id = Send(method, parameters);
        while (true)
        {
            switch (await NextAsync(cancel, limit, start).ConfigureAwait(false))
            {
                case CodexMessage.Response r when r.Id == id: return r.Result;
                case CodexMessage.ErrorResponse e when e.Id == id: throw new CodexException(CodexTurnState.RpcFailure(method, e.Code, e.Message));
                case CodexMessage.Request r: Reject(r); break;
                case CodexMessage.Notification n: onNotification?.Invoke(n.Method, n.Params); break;
            }
        }
    }

    /// <summary>Rejects a server request. Anything but a token refresh or attestation also ends the request.</summary>
    public void Reject(CodexMessage.Request r)
    {
        try { channel.Send(CodexAppServer.RejectionLine(r.Id)); } catch (CodexException) { }
        if (!CodexAppServer.HarmlessServerRequests.Contains(r.Method)) throw new CodexException(CodexFailureKind.ServerRequest, r.Method);
    }
}

/// <summary>What one turn has produced so far, and the safety checks on what it does.</summary>
internal sealed partial class CodexTurnState(string threadID, string model)
{
    public bool IsDone { get; private set; }
    private string? status;
    private JsonElement? turnError, lastError;
    private HTTPUsage usage;
    private string? currentMessageID;
    private bool endsWithNewline = true;
    private readonly HashSet<string> messagesWithDeltas = [];

    /// <summary>Takes in one notification; returns the events it produces. Throws when the turn started a tool or a hook.</summary>
    public List<HTTPStreamEvent> Handle(string method, JsonElement? p)
    {
        List<HTTPStreamEvent> events = [];
        if (p.Str("threadId") is { } thread && thread != threadID) return events;
        void Append(string part)
        {
            endsWithNewline = part.EndsWith('\n');
            events.Add(new HTTPStreamEvent.Text(part));
        }
        // A new agent message is separated from the text before it by a line break, so lines never merge.
        void Begin(string id)
        {
            if (id == currentMessageID) return;
            currentMessageID = id;
            if (!endsWithNewline) Append("\n");
        }
        switch (method)
        {
            case "turn/started": events.Add(new HTTPStreamEvent.Started()); break;
            case "item/started" or "item/completed":
                var item = p.Get("item");
                if (item.Str("type") is not { } type) break;
                if (!CodexAppServer.AllowedItemTypes.Contains(type)) throw new CodexException(CodexFailureKind.ToolAttempt, type);
                if (type != "agentMessage" || item.Str("id") is not { } id) break;
                if (method == "item/started") Begin(id);
                else if (!messagesWithDeltas.Contains(id) && item.NonEmpty("text") is { } full)
                {
                    Begin(id); // It arrived whole, without deltas.
                    messagesWithDeltas.Add(id);
                    Append(full);
                }
                break;
            case "item/agentMessage/delta":
                if (p.NonEmpty("delta") is not { } delta) break;
                var source = p.Str("itemId") ?? currentMessageID ?? "";
                Begin(source);
                messagesWithDeltas.Add(source);
                Append(delta);
                break;
            case "hook/started": throw new CodexException(CodexFailureKind.ToolAttempt, "hook");
            case "thread/tokenUsage/updated":
                if (p.Get("tokenUsage").Obj("last") is { } last)
                    usage = new(last.Get("inputTokens").Int(), last.Get("outputTokens").Int(), last.Get("cachedInputTokens").Int());
                break;
            case "error":
                if (p.Bool("willRetry") != true) lastError = p.Obj("error");
                break;
            case "turn/completed":
                status = p.Get("turn").Str("status");
                turnError = p.Get("turn").Obj("error");
                IsDone = true;
                break;
        }
        return events;
    }

    /// <summary>After turn/completed: the closing events, or the failure.</summary>
    public HTTPStreamEvent[] Finish() => status switch
    {
        "completed" => [new HTTPStreamEvent.Usage(usage), new HTTPStreamEvent.StopReason("end_turn"), new HTTPStreamEvent.Finished()],
        "interrupted" => throw new CodexException(CodexFailureKind.TurnFailed, "the turn was interrupted"),
        _ => throw new CodexException(TurnFailure(turnError ?? lastError, model)),
    };

    internal static CodexFailure TurnFailure(JsonElement? error, string model)
    {
        var message = error.Str("message") is { } m ? Shortened(m) : null;
        var info = error.Get("codexErrorInfo");
        return (info.Text() ?? info.Keys().FirstOrDefault()) switch
        {
            "unauthorized" => new(CodexFailureKind.NotSignedIn),
            "usageLimitExceeded" => new(CodexFailureKind.UsageLimit, message),
            "modelNotFound" => new(CodexFailureKind.ModelNotFound, model),
            "contextWindowExceeded" => new(CodexFailureKind.ContextTooLong),
            _ => new(CodexFailureKind.TurnFailed, message ?? "no details"),
        };
    }

    /// <summary>A JSON-RPC error reply. The server's message only helps to tell the cases apart.</summary>
    internal static CodexFailure RpcFailure(string method, int? code, string message)
    {
        // Codex answers a method it doesn't know with -32600 and a list of those it does, so the variant it names has to be
        // exactly this method. Or the method is there, but not the sign-in through the browser.
        if (code == -32601 || (code == -32600 && (message.Contains($"unknown variant `{method}`")
            || (method == CodexAppServer.LoginStartMethod && message.Contains("unknown variant `chatgpt`"))))) return new(CodexFailureKind.UnsupportedMethod, method);
        // Neither of these depends on the account: an error there is never a missing sign-in.
        bool signedOut = method is not ("initialize" or CodexAppServer.ConfigReadMethod)
            && (message.Contains("not logged in", StringComparison.OrdinalIgnoreCase) || message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase));
        return signedOut ? new(CodexFailureKind.NotSignedIn) : new(CodexFailureKind.RequestRefused, method, Code: code);
    }

    /// <summary>The first line of a server message, at most 300 characters, without addresses, e-mails and tokens.</summary>
    internal static string Shortened(string message)
    {
        var line = message.Split(['\r', '\n'], 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        line = Private().Replace(line, "[…]").Trim();
        return line.Length > 300 ? HTTPModelErrors.Cut(line, 300) + "…" : line;
    }

    [GeneratedRegex("""[a-z][a-z0-9+.\-]*://\S+|[^\s@<>"'(]+@[^\s@<>"')]+|\bbearer\s+\S+|\b(sk|sess|rt)[-_][a-z0-9_\-]{6,}|[a-z0-9_\-.]{32,}""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Private();
}
