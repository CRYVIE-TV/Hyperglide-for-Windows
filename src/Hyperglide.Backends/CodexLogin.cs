using System.Text.Json;
using System.Text.Json.Nodes;
namespace Hyperglide.Backends;

public enum CodexLoginProblem
{
    /// <summary>The CLI has no browser sign-in that can be used.</summary>
    UpdateRequired,
    Refused,
    /// <summary>Codex gave an address outside OpenAI's sign-in pages: nothing was opened.</summary>
    UnsafeAddress,
    BrowserNotOpened, BrowserTimedOut,
    /// <summary>Codex reported that this sign-in failed or was declined.</summary>
    NotCompleted,
    /// <summary>The sign-in finished, but Codex didn't confirm a ChatGPT account.</summary>
    NotConfirmed,
    /// <summary>Codex stopped, didn't answer or broke the protocol.</summary>
    Interrupted,
    /// <summary>A task or a clip is using the session.</summary>
    SessionInUse,
    /// <summary>Another sign-in is running.</summary>
    AlreadyRunning,
}

/// <summary>How a ChatGPT sign-in ended: Account holds what Codex reports (ChatGPT once confirmed, also when no sign-in was needed,
/// or why none was started), or Problem says what failed. No address, code, e-mail or server text.</summary>
public sealed record CodexLoginOutcome(CodexAccountStatus? Account, CodexLoginProblem? Problem)
{
    internal static CodexLoginOutcome Of(CodexAccountStatus account) => new(account, null);
    internal static CodexLoginOutcome Failed(CodexLoginProblem problem) => new(null, problem);
    public CodexAccountDisplay Display => Problem is { } p ? CodexAccountDisplay.SignInFailed(p) : CodexAccountDisplay.Status(Account!);
}

internal sealed record CodexLoginLimits
{
    /// <summary>For the reply to one request.</summary>
    public TimeSpan Reply { get; init; } = CodexTransport.SetupLimit;
    /// <summary>For the user: the page, the password and the second factor.</summary>
    public TimeSpan Browser { get; init; } = TimeSpan.FromSeconds(300);
    /// <summary>From the end of an attempt until its process is gone.</summary>
    public TimeSpan Closing { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>How long Codex may take to switch to the new session after it announced the sign-in.</summary>
    public TimeSpan SessionUpdate { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>Signs the Codex CLI in with ChatGPT, through its own app-server and the user's browser. Codex runs the callback and keeps
/// the tokens; Hyperglide only opens the page. The session is shared with the Codex CLI.</summary>
public static class CodexLogin
{
    /// <summary>Runs one attempt on one process, which is gone (with the sign-in withdrawn) when this returns or throws. Throws only
    /// OperationCanceledException. The delegates are called on the caller's SynchronizationContext, if it has one.</summary>
    /// <param name="openBrowser">Opens the checked address; false when that failed.</param>
    /// <param name="replacing">The account the user agreed to replace. Any other one than ChatGPT ends the attempt with its status, untouched.</param>
    /// <param name="isSessionInUse">Whether a task uses the session; asked again right before the sign-in starts.</param>
    public static Task<CodexLoginOutcome> RunAsync(Func<Uri, Task<bool>> openBrowser, Action? browserOpened = null, CodexAccountStatus? replacing = null,
        Func<bool>? isSessionInUse = null, CancellationToken cancel = default)
    {
        var context = SynchronizationContext.Current;
        Task<T> OnCaller<T>(Func<Task<T>> work)
        {
            if (context is null) return work();
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            context.Post(async _ =>
            {
                try { done.SetResult(await work()); } catch (Exception e) { done.SetException(e); }
            }, null);
            return done.Task;
        }
        return Task.Run(() => RunAsync(replacing, CodexTransport.Launcher, CodexAccountTracker.Shared, new(),
            () => isSessionInUse is null ? Task.FromResult(false) : OnCaller(() => Task.FromResult(isSessionInUse())),
            url => OnCaller(() => openBrowser(url)),
            () => { if (context is null) browserOpened?.Invoke(); else context.Post(_ => browserOpened?.Invoke(), null); }, cancel), CancellationToken.None);
    }

    internal static async Task<CodexLoginOutcome> RunAsync(CodexAccountStatus? replacing, ICodexLauncher launcher, CodexAccountTracker tracker, CodexLoginLimits limits,
        Func<Task<bool>> isSessionInUse, Func<Uri, Task<bool>> openBrowser, Action? browserOpened, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (await ClaimAsync(tracker, limits, cancel).ConfigureAwait(false) is not { } owner) return CodexLoginOutcome.Failed(CodexLoginProblem.AlreadyRunning);
        // Runs inside Cancel(): a retry that starts right after it finds this attempt closing.
        using var registration = cancel.Register(() => tracker.LoginCancelled(owner));
        try
        {
            if (tracker.HasActiveTurn || await isSessionInUse().ConfigureAwait(false)) return CodexLoginOutcome.Failed(CodexLoginProblem.SessionInUse);
            cancel.ThrowIfCancellationRequested();
            ICodexChannel channel;
            try { channel = launcher.Launch(); }
            catch (CodexException e)
            {
                tracker.Record(e.Failure, false);
                return CodexLoginOutcome.Of(CodexAccountCheck.StatusOf(e.Failure));
            }
            var attempt = new CodexLoginAttempt(channel, tracker, limits, replacing, isSessionInUse, openBrowser, browserOpened);
            CodexLoginOutcome? outcome = null;
            CodexFailure? failure = null;
            try { outcome = await attempt.SignInAsync(cancel).ConfigureAwait(false); }
            catch (CodexException e) { failure = e.Failure; }
            catch (Exception e) when (e is not OperationCanceledException) { failure = new(CodexFailureKind.ProtocolError, "sign-in"); }
            finally { await attempt.CloseAsync().ConfigureAwait(false); }
            if (failure is null) return outcome!;
            cancel.ThrowIfCancellationRequested();
            return attempt.OutcomeOf(failure);
        }
        finally { tracker.EndLogin(owner); }
    }

    /// <summary>One sign-in at a time. Only an attempt that was cancelled and closes is waited for, so a retry right after a
    /// cancellation works; one that still runs turns this one down at once.</summary>
    private static async Task<ulong?> ClaimAsync(CodexAccountTracker tracker, CodexLoginLimits limits, CancellationToken cancel)
    {
        var deadline = Clock.Now + limits.Closing + TimeSpan.FromMilliseconds(250);
        while (true)
        {
            if (tracker.BeginLogin() is { } owner) return owner;
            if (!tracker.IsLoginClosing || Clock.Now >= deadline) return null;
            await Task.Delay(25, cancel).ConfigureAwait(false);
        }
    }
}

/// <summary>One sign-in on one process. Used by one task at a time: SignInAsync, then CloseAsync.</summary>
internal sealed class CodexLoginAttempt(ICodexChannel channel, CodexAccountTracker tracker, CodexLoginLimits limits, CodexAccountStatus? replacing,
    Func<Task<bool>> isSessionInUse, Func<Uri, Task<bool>> openBrowser, Action? browserOpened)
{
    private enum Login
    {
        NotStarted,
        /// <summary>account/login/start was sent and not answered yet.</summary>
        Starting,
        Open,
        /// <summary>Finished, refused or withdrawn: nothing to cancel.</summary>
        Ended,
    }

    // Every wait below has its own limit; this one only has to be longer than all of them together.
    private readonly CodexConnection connection = new(channel, limits.Browser + limits.Reply * 8, limits.Browser + limits.Reply * 8);
    private Login login;
    private string loginID = "";

    public async Task<CodexLoginOutcome> SignInAsync(CancellationToken cancel)
    {
        await CodexTransport.PrepareAsync(connection, limits.Reply, cancel).ConfigureAwait(false);
        if (await AccountToKeepAsync(cancel).ConfigureAwait(false) is { } status) return CodexLoginOutcome.Of(status);
        if (tracker.HasActiveTurn || await isSessionInUse().ConfigureAwait(false)) return CodexLoginOutcome.Failed(CodexLoginProblem.SessionInUse);
        cancel.ThrowIfCancellationRequested();

        Dictionary<string, bool> finished = [];
        JsonElement? reply;
        login = Login.Starting;
        try
        {
            reply = await connection.RequestAsync(CodexAppServer.LoginStartMethod, new JsonObject { ["type"] = "chatgpt" }, cancel, limits.Reply, (method, p) =>
            {
                if (Completion(method, p) is var (id, success)) finished[id] = success;
            }).ConfigureAwait(false);
        }
        catch (CodexException e) when (e.Kind is CodexFailureKind.RequestRefused or CodexFailureKind.UnsupportedMethod or CodexFailureKind.NotSignedIn)
        {
            login = Login.Ended; // Codex said no.
            throw;
        }
        if (reply.NonEmpty("loginId") is not { } newID)
        {
            login = Login.Ended;
            throw CodexException.Protocol(CodexAppServer.LoginStartMethod + " without a login id");
        }
        (login, loginID) = (Login.Open, newID);
        cancel.ThrowIfCancellationRequested();
        if (CodexAppServer.LoginURL(reply.Str("authUrl")) is not { } url)
        {
            BackendLog.Info("Codex sign-in: address not allowed");
            return CodexLoginOutcome.Failed(CodexLoginProblem.UnsafeAddress);
        }
        if (!finished.TryGetValue(newID, out bool succeeded))
        {
            bool opened = await openBrowser(url).ConfigureAwait(false);
            // Cancelled while the page was opening: the sign-in is withdrawn, so neither the page nor a failure to show it is announced.
            cancel.ThrowIfCancellationRequested();
            if (!opened) return CodexLoginOutcome.Failed(CodexLoginProblem.BrowserNotOpened);
            browserOpened?.Invoke();
            try { succeeded = await WaitForCompletionAsync(cancel).ConfigureAwait(false); }
            catch (CodexException e) when (e.Kind == CodexFailureKind.TimedOut) { return CodexLoginOutcome.Failed(CodexLoginProblem.BrowserTimedOut); }
        }
        login = Login.Ended;
        return succeeded ? await ConfirmAccountAsync(cancel).ConfigureAwait(false) : CodexLoginOutcome.Failed(CodexLoginProblem.NotCompleted);
    }

    /// <summary>The status to report instead of signing in: a working ChatGPT session, or an account the user didn't agree to
    /// replace. Null when the sign-in may start.</summary>
    private async Task<CodexAccountStatus?> AccountToKeepAsync(CancellationToken cancel)
    {
        bool refresh = tracker.NeedsSessionRefresh;
        try
        {
            var account = await CodexTransport.ReadAccountAsync(connection, tracker, refresh, limits.Reply, cancel).ConfigureAwait(false);
            CodexAppServer.CheckAccount(account);
            tracker.Confirmed(CodexAccountIdentity.From(account), refresh);
            return CodexAccountStatus.ChatGPT;
        }
        catch (CodexException e) when (e.Kind is CodexFailureKind.NotSignedIn or CodexFailureKind.NotChatGPTAccount)
        {
            tracker.Record(e.Failure, false);
            var found = CodexAccountCheck.StatusOf(e.Failure);
            return e.Kind == CodexFailureKind.NotSignedIn || found == replacing ? null : found;
        }
    }

    /// <summary>Waits for the end of exactly this sign-in; any other notification proves nothing.</summary>
    private async Task<bool> WaitForCompletionAsync(CancellationToken cancel)
    {
        var start = Clock.Now;
        while (true)
        {
            switch (await connection.NextAsync(cancel, limits.Browser, start).ConfigureAwait(false))
            {
                case CodexMessage.Notification n:
                    if (Completion(n.Method, n.Params) is var (id, success) && id == loginID) return success;
                    break;
                case CodexMessage.Request r: connection.Reject(r); break;
            }
        }
    }

    /// <summary>The end of the sign-in isn't proof of an account: Codex has to report it.</summary>
    private async Task<CodexLoginOutcome> ConfirmAccountAsync(CancellationToken cancel)
    {
        try
        {
            await WaitForSessionUpdateAsync(cancel).ConfigureAwait(false);
            var account = await connection.RequestAsync(CodexAppServer.AccountReadMethod, new JsonObject { ["refreshToken"] = false }, cancel, limits.Reply).ConfigureAwait(false);
            CodexAppServer.CheckAccount(account);
            tracker.Confirmed(CodexAccountIdentity.From(account), true); // The session that needed renewing, if any, is replaced.
            return CodexLoginOutcome.Of(CodexAccountStatus.ChatGPT);
        }
        catch (CodexException e)
        {
            tracker.Record(e.Failure, false);
            BackendLog.Info("Codex sign-in not confirmed: " + e.Failure.LogDescription);
            return CodexLoginOutcome.Failed(CodexLoginProblem.NotConfirmed);
        }
    }

    /// <summary>Codex announces the end of a sign-in before it loads the new session, then says so; a read in between would still find
    /// the old account. A CLI that says nothing gets the same time.</summary>
    private async Task WaitForSessionUpdateAsync(CancellationToken cancel)
    {
        var start = Clock.Now;
        try
        {
            while (true)
            {
                var message = await connection.NextAsync(cancel, limits.SessionUpdate, start).ConfigureAwait(false);
                if (message is CodexMessage.Notification { Method: CodexAppServer.AccountUpdatedMethod } n && n.Params.Str("authMode") == "chatgpt") return;
                if (message is CodexMessage.Request r) connection.Reject(r);
            }
        }
        catch (CodexException e) when (e.Kind == CodexFailureKind.TimedOut) { }
    }

    /// <summary>Withdraws the sign-in if it is still open, then ends the process; both within limits.Closing.</summary>
    public async Task CloseAsync()
    {
        var deadline = Clock.Now + limits.Closing;
        try { await WithdrawAsync(deadline - limits.Closing / 4).ConfigureAwait(false); }
        catch (Exception e) when (e is CodexException or OperationCanceledException) { } // Ending the process ends the sign-in too.
        var left = deadline - Clock.Now;
        connection.Channel.Close(left > TimeSpan.Zero ? left : TimeSpan.Zero);
    }

    private async Task WithdrawAsync(TimeSpan deadline)
    {
        if (login == Login.Starting)
        {
            // The id may still be on its way: without it there is nothing to cancel.
            if ((await ResponseAsync(connection.LastRequestID, deadline).ConfigureAwait(false)).NonEmpty("loginId") is not { } id) return;
            (login, loginID) = (Login.Open, id);
        }
        if (login != Login.Open) return;
        login = Login.Ended;
        await ResponseAsync(connection.Send(CodexAppServer.LoginCancelMethod, new JsonObject { ["loginId"] = loginID }), deadline).ConfigureAwait(false);
    }

    /// <summary>The result of a request already sent; null when it was refused.</summary>
    private async Task<JsonElement?> ResponseAsync(int id, TimeSpan deadline)
    {
        while (true)
        {
            switch (await connection.NextAsync(CancellationToken.None, deadline - Clock.Now).ConfigureAwait(false))
            {
                case CodexMessage.Response r when r.Id == id: return r.Result;
                case CodexMessage.ErrorResponse e when e.Id == id: return null;
            }
        }
    }

    /// <summary>What a failure means: before the sign-in started, something about the CLI or the account.</summary>
    public CodexLoginOutcome OutcomeOf(CodexFailure failure)
    {
        BackendLog.Info("Codex sign-in: " + failure.LogDescription);
        if (login == Login.NotStarted)
        {
            tracker.Record(failure, false);
            return CodexLoginOutcome.Of(CodexAccountCheck.StatusOf(failure));
        }
        return CodexLoginOutcome.Failed(failure.Kind switch
        {
            CodexFailureKind.UnsupportedMethod => CodexLoginProblem.UpdateRequired,
            CodexFailureKind.RequestRefused or CodexFailureKind.NotSignedIn => CodexLoginProblem.Refused,
            _ => CodexLoginProblem.Interrupted,
        });
    }

    private static (string Id, bool Success)? Completion(string method, JsonElement? p) =>
        method == CodexAppServer.LoginCompletedMethod && p.NonEmpty("loginId") is { } id ? (id, p.Bool("success") == true) : null;
}
