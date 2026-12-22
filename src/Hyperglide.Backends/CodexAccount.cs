using System.Security.Cryptography;
using System.Text.Json;
namespace Hyperglide.Backends;

public enum CodexAccountStatusKind
{
    NotInstalled,
    /// <summary>The CLI is there but doesn't start, or stops before it answers.</summary>
    ProgramFailed,
    UpdateRequired,
    /// <summary>The configuration sends data elsewhere (Setting names the entry) or can't be read (null).</summary>
    ConfigurationRejected,
    /// <summary>No account, or OpenAI refused the session.</summary>
    SignedOut,
    /// <summary>A ChatGPT account, confirmed by Codex.</summary>
    ChatGPT,
    ApiKey, OtherAccount,
    /// <summary>The check got no usable answer: says nothing about the session.</summary>
    Unavailable,
}

public enum CodexOtherAccount { AmazonBedrock, GoogleCloud, Unknown }

/// <summary>What is known about the Codex CLI and its account. No account data or server text: safe to show and to log.</summary>
public sealed record CodexAccountStatus(CodexAccountStatusKind Kind, string? Setting = null, CodexOtherAccount? Other = null)
{
    public static readonly CodexAccountStatus NotInstalled = new(CodexAccountStatusKind.NotInstalled), ProgramFailed = new(CodexAccountStatusKind.ProgramFailed),
        UpdateRequired = new(CodexAccountStatusKind.UpdateRequired), SignedOut = new(CodexAccountStatusKind.SignedOut), ChatGPT = new(CodexAccountStatusKind.ChatGPT),
        ApiKey = new(CodexAccountStatusKind.ApiKey), Unavailable = new(CodexAccountStatusKind.Unavailable);
    public static CodexAccountStatus ConfigurationRejected(string? setting) => new(CodexAccountStatusKind.ConfigurationRejected, setting);
    public static CodexAccountStatus OtherAccount(CodexOtherAccount account) => new(CodexAccountStatusKind.OtherAccount, Other: account);

    /// <summary>The status a failure proves; null when it says nothing about the CLI, its configuration or the account.</summary>
    internal static CodexAccountStatus? Proven(CodexFailure f) => f.Kind switch
    {
        CodexFailureKind.NotInstalled => NotInstalled,
        CodexFailureKind.NotSignedIn => SignedOut,
        CodexFailureKind.NotChatGPTAccount => f.Detail switch
        {
            "apiKey" => ApiKey, "amazonBedrock" => OtherAccount(CodexOtherAccount.AmazonBedrock), "gcp" => OtherAccount(CodexOtherAccount.GoogleCloud),
            _ => OtherAccount(CodexOtherAccount.Unknown),
        },
        CodexFailureKind.UnsupportedMethod => UpdateRequired,
        CodexFailureKind.ForeignEndpoint => ConfigurationRejected(f.Detail),
        CodexFailureKind.ProtocolError when f.Detail?.StartsWith(CodexAppServer.ConfigReadMethod, StringComparison.Ordinal) == true => ConfigurationRejected(null),
        CodexFailureKind.RequestRefused when f.Detail == CodexAppServer.ConfigReadMethod => ConfigurationRejected(null),
        _ => null,
    };

    /// <summary>The ChatGPT account used before is gone: whoever is signed in next, it starts over.</summary>
    internal bool EndsTheAccount => Kind is CodexAccountStatusKind.SignedOut or CodexAccountStatusKind.ApiKey or CodexAccountStatusKind.OtherAccount;
}

/// <summary>How the account of the newest account/read relates to the one before it, in this run of the app.</summary>
public enum CodexAccountContinuity
{
    NotRead, First, Same, Changed,
    /// <summary>Codex didn't say enough to tell: treat it as another account.</summary>
    Uncertain,
}

/// <param name="Status">Null until something was learned.</param>
/// <param name="AccountRevision">Goes up whenever the account is, or may be, another one than before; 0 = none read yet. Text and
/// images collected under one revision must not be sent under another.</param>
public sealed record CodexAccountSnapshot(CodexAccountStatus? Status = null, ulong AccountRevision = 0, CodexAccountContinuity Continuity = CodexAccountContinuity.NotRead);

/// <summary>What tells two ChatGPT accounts apart in an account/read result. Lives only while the reply is handled; prints nothing.</summary>
internal sealed class CodexAccountIdentity
{
    internal byte[] Bytes { get; }
    private CodexAccountIdentity(params string[] parts) => Bytes = JsonSerializer.SerializeToUtf8Bytes(parts);
    public override string ToString() => nameof(CodexAccountIdentity);

    /// <summary>The user and workspace ids when Codex reports both, else the e-mail with the workspace name and plan (older CLIs).</summary>
    public static CodexAccountIdentity? From(JsonElement? result)
    {
        var account = result.Get("account");
        if (result.NonEmpty("userId") is { } user && result.Get("workspaceRouting").NonEmpty("chatgptAccountId") is { } id) return new("ids", user, id);
        return account.NonEmpty("email") is { } email
            ? new("email", email.ToLowerInvariant(), account.NonEmpty("workspaceName") ?? "", account.NonEmpty("planType") ?? "") : null;
    }
}

/// <summary>The last known Codex account status and the account's revision, shared by every Codex request. In memory only, and
/// thread-safe. The identity is never kept: only an HMAC of it under a key made anew at every launch.</summary>
public sealed class CodexAccountTracker
{
    public static readonly CodexAccountTracker Shared = new();

    /// <summary>Raised, from any thread, after the snapshot changed.</summary>
    public event Action? Changed;

    private readonly Lock gate = new();
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    private CodexAccountSnapshot current = new();
    private byte[]? digest;
    /// <summary>The last account is gone and none was read since: the revision already went up for the next one.</summary>
    private bool accountEnded;
    private bool refreshPending;
    private int activeTurns;
    private ulong loginOwner, loginOwners;
    private bool loginClosing;

    internal CodexAccountTracker() { }

    public CodexAccountSnapshot Snapshot { get { lock (gate) return current; } }

    /// <summary>OpenAI refused the session since the last refresh: the next account/read asks Codex to renew it.</summary>
    internal bool NeedsSessionRefresh { get { lock (gate) return refreshPending; } }

    /// <summary>Whether a turn or a clip analysis is using the session right now.</summary>
    public bool HasActiveTurn { get { lock (gate) return activeTurns > 0; } }
    internal void BeginTurn() { lock (gate) activeTurns++; }
    internal void EndTurn() { lock (gate) activeTurns--; }

    /// <summary>Claims the only sign-in there may be; null while another one holds the claim.</summary>
    internal ulong? BeginLogin()
    {
        lock (gate)
        {
            if (loginOwner != 0) return null;
            loginClosing = false;
            return loginOwner = ++loginOwners;
        }
    }
    /// <summary>The sign-in was cancelled and only closes: the next one may wait for it.</summary>
    internal void LoginCancelled(ulong owner) { lock (gate) if (loginOwner == owner) loginClosing = true; }
    internal bool IsLoginClosing { get { lock (gate) return loginOwner != 0 && loginClosing; } }
    internal void EndLogin(ulong owner) { lock (gate) if (loginOwner == owner) loginOwner = 0; }

    /// <summary>account/read found a ChatGPT account. Returns its revision.</summary>
    internal ulong Confirmed(CodexAccountIdentity? identity, bool refreshed) => Update(() => Confirm(Digest(identity), refreshed)).AccountRevision;

    /// <summary>What a quick selection's answer must still match; null while a renewal is pending.</summary>
    internal CodexAccountSnapshot? QuickSelectionBaseline { get { lock (gate) return refreshPending ? null : current; } }

    /// <summary>Confirmed for a quick selection: null, and nothing changes, unless the state still matches baseline.</summary>
    internal ulong? Confirmed(CodexAccountIdentity? identity, CodexAccountSnapshot baseline)
    {
        bool accepted = false;
        var after = Update(() =>
        {
            if (!Matches(baseline)) return;
            accepted = true;
            Confirm(Digest(identity), false);
        });
        return accepted ? after.AccountRevision : null;
    }

    private bool Matches(CodexAccountSnapshot baseline) => !refreshPending && current == baseline;
    private byte[]? Digest(CodexAccountIdentity? identity) => identity is null ? null : HMACSHA256.HashData(key, identity.Bytes);

    private void Confirm(byte[]? found, bool refreshed)
    {
        if (refreshed) refreshPending = false;
        var (continuity, revision) = (CodexAccountContinuity.Same, current.AccountRevision);
        if (found is null || digest is null || !found.AsSpan().SequenceEqual(digest))
        {
            continuity = found is null ? CodexAccountContinuity.Uncertain : revision == 0 ? CodexAccountContinuity.First : CodexAccountContinuity.Changed;
            if (found is null || !accountEnded) revision++;
        }
        accountEnded = false;
        digest = found;
        current = new(CodexAccountStatus.ChatGPT, revision, continuity);
    }

    /// <summary>Keeps the status a failure proves, if any. sessionConfirmed: account/read had already found a ChatGPT account in
    /// this process, so a sign-in failure means OpenAI refused the session. With a quick selection's baseline: false, and
    /// nothing changes, unless the state still matches it.</summary>
    internal bool Record(CodexFailure failure, bool sessionConfirmed, CodexAccountSnapshot? baseline = null)
    {
        if (CodexAccountStatus.Proven(failure) is not { } status) return true;
        bool accepted = true;
        Update(() =>
        {
            if (baseline is not null && !Matches(baseline)) { accepted = false; return; }
            if (failure.Kind == CodexFailureKind.NotSignedIn && sessionConfirmed) refreshPending = true;
            current = current with { Status = status };
            if (status.EndsTheAccount) ForgetAccount();
        });
        return accepted;
    }

    /// <summary>Codex said that its sign-in changed, not to whom: even the same account, read again, is a new one from here on.</summary>
    internal void EndAccount() => Update(() =>
    {
        ForgetAccount();
        if (current.Status == CodexAccountStatus.ChatGPT) current = current with { Status = null };
    });

    private void ForgetAccount()
    {
        if (current.AccountRevision == 0 || accountEnded) return;
        accountEnded = true;
        digest = null;
        current = current with { Continuity = CodexAccountContinuity.Changed, AccountRevision = current.AccountRevision + 1 };
    }

    /// <summary>OpenAI refused to renew the session: reads that don't renew it can't be trusted until one succeeds.</summary>
    internal void SessionRefused() { lock (gate) refreshPending = true; }

    private CodexAccountSnapshot Update(Action change)
    {
        CodexAccountSnapshot before, after;
        lock (gate)
        {
            before = current;
            change();
            after = current;
        }
        if (before != after) Changed?.Invoke();
        return after;
    }
}

/// <summary>Finds out whether Codex can be used, without starting a conversation. Throws only OperationCanceledException.</summary>
public static class CodexAccountCheck
{
    /// <param name="refreshingSession">Asks Codex to renew the session first. Only for a retry the user asked for; a check that
    /// merely shows the status leaves the token alone.</param>
    public static Task<CodexAccountStatus> RunAsync(bool refreshingSession = false, CancellationToken cancel = default) =>
        Task.Run(() => RunAsync(refreshingSession, CodexTransport.Launcher, CodexAccountTracker.Shared, cancel), cancel);

    internal static Task<CodexAccountStatus> RunAsync(bool refreshingSession, ICodexLauncher launcher, CodexAccountTracker tracker, CancellationToken cancel = default) =>
        OutcomeAsync(() => CodexTransport.WithSessionAsync(launcher, tracker, (_, _) => Task.FromResult(true), cancel, refreshingSession), cancel);

    /// <summary>The check before a quick model choice: never renews the session. While a renewal is pending, or when the account
    /// changed during the check, it returns Unavailable and changes nothing.</summary>
    public static Task<CodexAccountStatus> ForQuickSelectionAsync(CancellationToken cancel = default) =>
        Task.Run(() => ForQuickSelectionAsync(CodexTransport.Launcher, CodexAccountTracker.Shared, cancel), cancel);

    internal static async Task<CodexAccountStatus> ForQuickSelectionAsync(ICodexLauncher launcher, CodexAccountTracker tracker, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (tracker.QuickSelectionBaseline is not { } baseline) return CodexAccountStatus.Unavailable;
        return await OutcomeAsync(() => CodexTransport.WithSessionAsync(launcher, tracker, (_, _) => Task.FromResult(true), cancel, baseline: baseline), cancel).ConfigureAwait(false);
    }

    private static async Task<CodexAccountStatus> OutcomeAsync(Func<Task> check, CancellationToken cancel)
    {
        try
        {
            await check().ConfigureAwait(false);
            return CodexAccountStatus.ChatGPT;
        }
        catch (CodexException e) when (!cancel.IsCancellationRequested)
        {
            BackendLog.Info("Codex account check: " + e.Failure.LogDescription);
            return StatusOf(e.Failure);
        }
        catch (Exception e)
        {
            cancel.ThrowIfCancellationRequested();
            if (e is OperationCanceledException) throw;
            return CodexAccountStatus.Unavailable;
        }
    }

    /// <summary>The status to show for a check that ended with a failure.</summary>
    internal static CodexAccountStatus StatusOf(CodexFailure f) => CodexAccountStatus.Proven(f)
        ?? (f.Kind is CodexFailureKind.LaunchFailed or CodexFailureKind.ProcessExited ? CodexAccountStatus.ProgramFailed : CodexAccountStatus.Unavailable);
}

/// <summary>The next step a Codex status offers. What it does is up to the view; only CheckAgain renews the session.</summary>
public enum CodexAccountAction
{
    /// <summary>CodexAccountCheck.RunAsync()</summary>
    Check,
    /// <summary>CodexAccountCheck.RunAsync(refreshingSession: true)</summary>
    CheckAgain,
    /// <summary>CodexLogin.RunAsync. Asks first when Codex uses another account.</summary>
    SignIn,
    Cancel,
    /// <summary>Opens the Codex CLI page.</summary>
    Install,
    /// <summary>Opens the same page.</summary>
    Update,
    /// <summary>Goes to the OpenAI API provider.</summary>
    UseOpenAIAPI,
}

public static class CodexAccountActions
{
    public static string Title(this CodexAccountAction a) => L10n.Tr(a switch
    {
        CodexAccountAction.Check => "codex.status.check", CodexAccountAction.CheckAgain => "codex.status.check_again", CodexAccountAction.SignIn => "codex.login.start",
        CodexAccountAction.Cancel => "codex.status.cancel", CodexAccountAction.Install => "provider.ui.get_codex_cli", CodexAccountAction.Update => "codex.status.update_cli",
        _ => "codex.status.use_openai_api",
    });
}

public enum CodexDisplayKind { NotChecked, Checking, SigningIn, SignInFailed, Status }

/// <summary>What to show about the Codex account: Hyperglide's own words only, never account data or server text.</summary>
public sealed record CodexAccountDisplay
{
    public CodexDisplayKind Kind { get; private init; }
    /// <summary>SigningIn: false while Codex prepares the page, true once the user is in the browser.</summary>
    public bool BrowserOpened { get; private init; }
    public CodexLoginProblem? Problem { get; private init; }
    public CodexAccountStatus? AccountStatus { get; private init; }

    private CodexAccountDisplay() { }
    public static readonly CodexAccountDisplay NotChecked = new() { Kind = CodexDisplayKind.NotChecked }, Checking = new() { Kind = CodexDisplayKind.Checking };
    public static CodexAccountDisplay SigningIn(bool browserOpened) => new() { Kind = CodexDisplayKind.SigningIn, BrowserOpened = browserOpened };
    public static CodexAccountDisplay SignInFailed(CodexLoginProblem problem) => new() { Kind = CodexDisplayKind.SignInFailed, Problem = problem };
    public static CodexAccountDisplay Status(CodexAccountStatus status) => new() { Kind = CodexDisplayKind.Status, AccountStatus = status };

    /// <summary>What to run by hand when signing in from Hyperglide doesn't work.</summary>
    public const string LoginCommand = "codex login";

    /// <summary>The only state in which Codex's models may be offered.</summary>
    public bool IsReady => AccountStatus?.Kind == CodexAccountStatusKind.ChatGPT;
    public bool IsBusy => Kind is CodexDisplayKind.Checking or CodexDisplayKind.SigningIn;

    /// <summary>What replacing the session means, to agree to before signing in with ChatGPT; null when there is nothing to replace.</summary>
    public static string? SessionChangeMessage(CodexAccountStatus status) => status.Kind switch
    {
        CodexAccountStatusKind.ApiKey => L10n.Format("codex.login.replace.message", L10n.Tr("codex.error.account.api_key")),
        CodexAccountStatusKind.OtherAccount => L10n.Format("codex.login.replace.message", NameOf(status.Other)),
        _ => null,
    };

    private static string NameOf(CodexOtherAccount? a) => L10n.Tr("codex.error.account." + a switch
        { CodexOtherAccount.AmazonBedrock => "bedrock", CodexOtherAccount.GoogleCloud => "gcp", _ => "other" });

    public string Title => L10n.Tr(Kind switch
    {
        CodexDisplayKind.NotChecked => "codex.status.not_checked",
        CodexDisplayKind.Checking => "codex.status.checking",
        CodexDisplayKind.SigningIn => BrowserOpened ? "codex.login.browser" : "codex.login.preparing",
        CodexDisplayKind.SignInFailed => Problem switch
        {
            CodexLoginProblem.UpdateRequired => "codex.status.update",
            CodexLoginProblem.SessionInUse or CodexLoginProblem.AlreadyRunning => "codex.login.busy",
            _ => "codex.login.failed",
        },
        _ => "codex.status." + StatusKey,
    });

    private string StatusKey => AccountStatus!.Kind switch
    {
        CodexAccountStatusKind.NotInstalled => "not_installed", CodexAccountStatusKind.ProgramFailed => "failed", CodexAccountStatusKind.UpdateRequired => "update",
        CodexAccountStatusKind.ConfigurationRejected => "configuration", CodexAccountStatusKind.SignedOut => "signed_out", CodexAccountStatusKind.ChatGPT => "chatgpt",
        CodexAccountStatusKind.ApiKey => "api_key", CodexAccountStatusKind.OtherAccount => "other", _ => "unavailable",
    };

    public string Detail => Kind switch
    {
        CodexDisplayKind.NotChecked => L10n.Tr("codex.status.not_checked.detail"),
        CodexDisplayKind.Checking => L10n.Tr("codex.status.checking.detail"),
        CodexDisplayKind.SigningIn => L10n.Tr(BrowserOpened ? "codex.login.browser.detail" : "codex.login.preparing.detail"),
        CodexDisplayKind.SignInFailed => L10n.Tr("codex.login.problem." + Problem switch
        {
            CodexLoginProblem.UpdateRequired => "update", CodexLoginProblem.Refused => "refused", CodexLoginProblem.UnsafeAddress => "address",
            CodexLoginProblem.BrowserNotOpened => "browser", CodexLoginProblem.BrowserTimedOut => "timeout", CodexLoginProblem.NotCompleted => "not_completed",
            CodexLoginProblem.NotConfirmed => "not_confirmed", CodexLoginProblem.Interrupted => "interrupted", CodexLoginProblem.SessionInUse => "in_use", _ => "running",
        }),
        _ => AccountStatus!.Kind switch
        {
            CodexAccountStatusKind.ConfigurationRejected => AccountStatus.Setting is { } s ? L10n.Format("codex.status.configuration.setting", s) : L10n.Tr("codex.status.configuration.unreadable"),
            CodexAccountStatusKind.OtherAccount => L10n.Format("codex.status.other.detail", NameOf(AccountStatus.Other)),
            _ => L10n.Tr($"codex.status.{StatusKey}.detail"),
        },
    };

    /// <summary>The steps to offer, the most useful one first.</summary>
    public IReadOnlyList<CodexAccountAction> Actions => Kind switch
    {
        CodexDisplayKind.NotChecked => [CodexAccountAction.Check],
        CodexDisplayKind.Checking or CodexDisplayKind.SigningIn => [CodexAccountAction.Cancel],
        CodexDisplayKind.SignInFailed => Problem switch
        {
            CodexLoginProblem.UpdateRequired => [CodexAccountAction.Update, CodexAccountAction.CheckAgain],
            CodexLoginProblem.NotConfirmed => [CodexAccountAction.CheckAgain, CodexAccountAction.SignIn],
            CodexLoginProblem.SessionInUse or CodexLoginProblem.AlreadyRunning => [CodexAccountAction.SignIn],
            _ => [CodexAccountAction.SignIn, CodexAccountAction.CheckAgain],
        },
        _ => AccountStatus!.Kind switch
        {
            CodexAccountStatusKind.NotInstalled => [CodexAccountAction.Install, CodexAccountAction.CheckAgain],
            CodexAccountStatusKind.UpdateRequired => [CodexAccountAction.Update, CodexAccountAction.CheckAgain],
            CodexAccountStatusKind.ApiKey => [CodexAccountAction.UseOpenAIAPI, CodexAccountAction.SignIn, CodexAccountAction.CheckAgain],
            CodexAccountStatusKind.SignedOut or CodexAccountStatusKind.OtherAccount => [CodexAccountAction.SignIn, CodexAccountAction.CheckAgain],
            _ => [CodexAccountAction.CheckAgain],
        },
    };

    /// <summary>The command to show next to the status, where the text refers to one.</summary>
    public string? SignInCommand => Problem is CodexLoginProblem.UpdateRequired or CodexLoginProblem.Refused or CodexLoginProblem.UnsafeAddress or CodexLoginProblem.BrowserNotOpened ? LoginCommand : null;
}
