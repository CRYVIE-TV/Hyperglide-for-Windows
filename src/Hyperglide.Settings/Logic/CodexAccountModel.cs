using Hyperglide.Backends;
namespace Hyperglide.Settings;

/// <summary>The Codex account one panel shows, and the check or sign-in behind it. Either runs a local Codex process, never a
/// conversation, and ends when the panel goes away.</summary>
internal sealed class CodexAccountModel
{
    private readonly BackendAccess access;
    private readonly Func<bool> sessionInUse;
    private CancellationTokenSource? running;
    private CodexAccountStatus? account, knownAtStart;
    private bool changedMeanwhile, shown, cancelledByUser;

    public CodexAccountModel(BackendAccess access, Func<bool> sessionInUse)
    {
        (this.access, this.sessionInUse) = (access, sessionInUse);
        account = access.CodexStatus();
        ShowAccount();
        access.AccountChanged += ShowKnown;
    }
    public CodexAccountDisplay Display { get; private set; } = CodexAccountDisplay.NotChecked;
    /// <summary>Goes up with every check or sign-in here that confirmed a ChatGPT account.</summary>
    public int SignInsCompleted { get; private set; }
    /// <summary>Started with a button: worth telling a screen reader about.</summary>
    public bool StartedByUser { get; private set; }
    public event Action? Changed;

    /// <summary>Every visit makes one check that leaves the session's token alone, unless the user cancelled the last one.</summary>
    public void SetShown(bool value)
    {
        if (shown == value) return;
        shown = value;
        if (!value) Stop(); else if (!cancelledByUser) _ = CheckAsync(false, false);
    }
    public void Detach() { SetShown(false); access.AccountChanged -= ShowKnown; }

    public string? ReplacementQuestion => account is { } a ? CodexAccountDisplay.SessionChangeMessage(a) : null;
    public void Check(bool renewing) => _ = CheckAsync(renewing, true);
    public void Cancel() { if (Display.Kind == CodexDisplayKind.Checking) cancelledByUser = true; Stop(); }

    internal async Task CheckAsync(bool renewing, bool byUser)
    {
        if (Display.IsBusy) return;
        var mine = Begin(CodexAccountDisplay.Checking, byUser);
        CodexAccountStatus? status = null;
        try { status = await access.CodexCheck(renewing, mine.Token); }
        catch (OperationCanceledException) { }
        if (running != mine) return;
        running = null;
        if (status is not null) Accept(status); else ShowAccount();
        Changed?.Invoke();
    }

    /// <param name="replace">The user agreed that the account shown is replaced.</param>
    public async Task SignInAsync(bool replace)
    {
        if (Display.IsBusy) return;
        if (sessionInUse()) { (StartedByUser, Display) = (true, CodexAccountDisplay.SignInFailed(CodexLoginProblem.SessionInUse)); Changed?.Invoke(); return; }
        var mine = Begin(CodexAccountDisplay.SigningIn(false), true);
        CodexLoginOutcome? outcome = null;
        try
        {
            outcome = await access.CodexSignIn(replace ? account : null, sessionInUse, () =>
            {
                if (running != mine || Display.Kind != CodexDisplayKind.SigningIn) return;
                Display = CodexAccountDisplay.SigningIn(true);
                Changed?.Invoke();
            }, mine.Token);
        }
        catch (OperationCanceledException) { }
        if (running != mine) return;
        running = null;
        if (outcome is { Account: { } found }) Accept(found);
        else if (outcome is { Problem: { } problem }) { account = access.CodexStatus() ?? account; Display = CodexAccountDisplay.SignInFailed(problem); }
        else ShowAccount();
        Changed?.Invoke();
    }

    private CancellationTokenSource Begin(CodexAccountDisplay display, bool byUser)
    {
        (cancelledByUser, knownAtStart, changedMeanwhile, StartedByUser, Display) = (false, access.CodexStatus(), false, byUser, display);
        var mine = running = new();
        Changed?.Invoke();
        return mine;
    }
    /// <summary>A ChatGPT answer stands only while the tracker still holds one, or told of nothing since the start: otherwise the
    /// account ended after the answer was read.</summary>
    private void Accept(CodexAccountStatus status)
    {
        var now = access.CodexStatus();
        if (status.IsChatGpt() && !now.IsChatGpt() && (now != knownAtStart || changedMeanwhile)) { account = now; ShowAccount(); return; }
        account = status;
        ShowAccount();
        if (status.IsChatGpt()) SignInsCompleted++;
    }
    private void ShowAccount() => Display = account is { } a ? CodexAccountDisplay.Status(a) : CodexAccountDisplay.NotChecked;
    private void Stop()
    {
        if (running is not { } was) return;
        running = null;
        was.Cancel();
        StartedByUser = false;
        ShowAccount();
        Changed?.Invoke();
    }
    private void ShowKnown()
    {
        var now = access.CodexStatus();
        bool isNew = now != account;
        account = now;
        if (Display.IsBusy) { changedMeanwhile = true; return; } // It reports its own result.
        if (Display.Kind == CodexDisplayKind.SignInFailed && !isNew) return;
        ShowAccount();
        Changed?.Invoke();
    }
}
