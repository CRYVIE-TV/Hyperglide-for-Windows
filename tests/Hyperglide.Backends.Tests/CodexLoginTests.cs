using System.Diagnostics;
namespace Hyperglide.Backends.Tests;
using static CodexAssert;
using static FakeCodex;

public sealed class CodexLoginTests
{
    private static readonly CodexLoginOutcome SignedIn = CodexLoginOutcome.Of(CodexAccountStatus.ChatGPT);
    private readonly CodexAccountTracker tracker = new();
    private readonly List<Uri> opened = [];
    private CodexLoginLimits limits = new() { Reply = TimeSpan.FromSeconds(3), Browser = TimeSpan.FromSeconds(3), Closing = TimeSpan.FromMilliseconds(400), SessionUpdate = TimeSpan.FromMilliseconds(50) };
    private bool browserWorks = true;

    private Task<CodexLoginOutcome> SignIn(ICodexLauncher launcher, Action? inBrowser = null, CodexAccountStatus? replacing = null, Func<bool>? inUse = null, Action? announced = null, CancellationToken cancel = default) =>
        CodexLogin.RunAsync(replacing, launcher, tracker, limits, () => Task.FromResult(inUse?.Invoke() ?? false), url =>
        {
            opened.Add(url);
            inBrowser?.Invoke();
            return Task.FromResult(browserWorks);
        }, announced, cancel);
    private Task<CodexLoginOutcome> SignIn(FakeCodex server, Action? inBrowser = null, CodexAccountStatus? replacing = null) => SignIn(FakeCodexLauncher.Of(server), inBrowser, replacing);
    private Task InBrowser() => Wait.Until("the browser", () => opened.Count > 0);
    private static async Task Cancelled(Task task) => await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    private static CodexLoginOutcome Failed(CodexLoginProblem p) => CodexLoginOutcome.Failed(p);

    [Fact]
    public async Task SignsInOnOneProcessAndReadsTheAccountAgain()
    {
        tracker.SessionRefused(); // The new session ends the need to renew the old one.
        var server = ForLogin();
        var launcher = FakeCodexLauncher.Of(server);
        Assert.Equal(SignedIn, await SignIn(launcher, server.FinishSignIn));
        Assert.Equal(GoodURL, Assert.Single(opened).OriginalString);
        Assert.Equal([.. BeforeThread, "account/login/start", "account/read"], server.Methods);
        Assert.Equal("chatgpt", server.Params("account/login/start")[0].Str("type"));
        Assert.Equal([true, false], server.RefreshFlags);
        Assert.Single(launcher.Launched);
        Assert.True(server.IsClosed);
        Assert.False(tracker.NeedsSessionRefresh);
        Assert.Equal((CodexAccountStatus.ChatGPT, 1ul), (tracker.Snapshot.Status, tracker.Snapshot.AccountRevision));
    }

    [Fact]
    public async Task AWorkingSessionIsKept()
    {
        var server = ForLogin(ChatGPT());
        Assert.Equal(SignedIn, await SignIn(server));
        Assert.Equal(BeforeThread, server.Methods);
        Assert.Empty(opened);
    }

    [Fact]
    public async Task OnlyThisSignInsOwnEndCounts()
    {
        var server = ForLogin();
        var task = SignIn(server);
        await InBrowser();
        server.Complete("\"another-login\"");
        server.Complete("null");
        server.Play(Notify("account/updated", """{"authMode":"chatgpt"}"""));
        await Wait.Settle();
        Assert.Single(server.RefreshFlags);
        server.FinishSignIn();
        Assert.Equal(SignedIn, await task);
    }

    [Fact]
    public async Task TheEndOfTheSignInAloneIsNotAnAccount()
    {
        var server = ForLogin();
        Assert.Equal(Failed(CodexLoginProblem.NotConfirmed), await SignIn(server, () => server.Complete()));
        Assert.Equal(CodexAccountStatus.SignedOut, tracker.Snapshot.Status);
    }

    [Fact]
    public async Task AnotherAccountIsReplacedOnlyWithConsent()
    {
        const string key = """{"type":"apiKey"}""";
        Assert.Equal(CodexLoginOutcome.Of(CodexAccountStatus.ApiKey), await SignIn(ForLogin(key)));
        // Consent covers only the account it was given for.
        Assert.Equal(CodexLoginOutcome.Of(CodexAccountStatus.OtherAccount(CodexOtherAccount.AmazonBedrock)), await SignIn(ForLogin("""{"type":"amazonBedrock"}"""), replacing: CodexAccountStatus.ApiKey));
        Assert.Empty(opened);
        var agreed = ForLogin(key);
        Assert.Equal(SignedIn, await SignIn(agreed, agreed.FinishSignIn, CodexAccountStatus.ApiKey));
        Assert.DoesNotContain("account/logout", agreed.Methods);
    }

    [Fact]
    public async Task AForeignAddressIsNeverOpenedAndTheSignInIsWithdrawn()
    {
        var server = ForLogin();
        server.Results["account/login/start"] = LoginReply("https://auth.openai.com.evil.example/");
        Assert.Equal(Failed(CodexLoginProblem.UnsafeAddress), await SignIn(server));
        Assert.Empty(opened);
        Assert.Equal(["login-1"], server.Cancelled);
        Assert.True(server.IsClosed);
        var blocked = new FakeCodex { Config = """{"chatgpt_base_url":"https://evil.example/"}""" };
        Assert.Equal(CodexLoginOutcome.Of(CodexAccountStatus.ConfigurationRejected("chatgpt_base_url")), await SignIn(blocked));
        Assert.Equal("config/read", blocked.Methods[^1]);
    }

    [Theory]
    [InlineData(-32601, "Method not found", CodexLoginProblem.UpdateRequired)]
    [InlineData(-32600, "Invalid request: unknown variant `account/login/start`, expected one of `initialize`", CodexLoginProblem.UpdateRequired)]
    [InlineData(-32600, "Invalid request: unknown variant `chatgpt`, expected `apiKey`", CodexLoginProblem.UpdateRequired)]
    [InlineData(-32600, "Invalid request: unknown variant `foo`, expected `chatgpt` or `login`", CodexLoginProblem.Refused)]
    [InlineData(-32000, "login is disabled", CodexLoginProblem.Refused)]
    [InlineData(-32000, "unauthorized", CodexLoginProblem.Refused)]
    public async Task ARefusedStart(int code, string message, CodexLoginProblem problem)
    {
        var server = ForLogin();
        server.Errors["account/login/start"] = (code, message);
        Assert.Equal(Failed(problem), await SignIn(server));
        Assert.Empty(server.Cancelled);
        Assert.True(server.IsClosed);
    }

    [Fact]
    public async Task FailuresInTheBrowser()
    {
        var declined = ForLogin();
        Assert.Equal(Failed(CodexLoginProblem.NotCompleted), await SignIn(declined, () => declined.Complete(success: false)));
        Assert.Single(declined.RefreshFlags);
        var dead = ForLogin();
        Assert.Equal(Failed(CodexLoginProblem.Interrupted), await SignIn(dead, () => dead.Play(Exit)));
        var asking = ForLogin();
        Assert.Equal(Failed(CodexLoginProblem.Interrupted), await SignIn(asking, () => asking.Play(Ask("item/commandExecution/requestApproval"))));
        Assert.Single(asking.Cancelled);
        browserWorks = false;
        var closed = ForLogin();
        Assert.Equal(Failed(CodexLoginProblem.BrowserNotOpened), await SignIn(closed));
        Assert.Single(closed.Cancelled);
        browserWorks = true;
        limits = limits with { Browser = TimeSpan.FromMilliseconds(60) };
        var slow = ForLogin();
        Assert.Equal(Failed(CodexLoginProblem.BrowserTimedOut), await SignIn(slow));
        Assert.Single(slow.Cancelled);
        Assert.True(slow.IsClosed);
        Assert.Equal((20, 300, 2), (new CodexLoginLimits().Reply.TotalSeconds, new CodexLoginLimits().Browser.TotalSeconds, new CodexLoginLimits().Closing.TotalSeconds));
    }

    [Fact]
    public async Task ASignInWithoutAnIdOrAProgramOpensNothing()
    {
        var nameless = ForLogin();
        nameless.Results["account/login/start"] = LoginReply(id: "");
        Assert.Equal(Failed(CodexLoginProblem.Interrupted), await SignIn(nameless));
        Assert.Empty(nameless.Cancelled);
        Assert.Equal(CodexLoginOutcome.Of(CodexAccountStatus.NotInstalled), await SignIn(FakeCodexLauncher.Missing));
        Assert.Equal(CodexAccountStatus.NotInstalled, tracker.Snapshot.Status);
        Assert.Empty(opened);
    }

    [Fact]
    public async Task CancellingInTheBrowserWithdrawsTheSignInAndARetryWorks()
    {
        FakeCodex first = ForLogin(), second = ForLogin();
        var launcher = FakeCodexLauncher.Of(first, second);
        using var cancel = new CancellationTokenSource();
        var task = SignIn(launcher, cancel: cancel.Token);
        await InBrowser();
        cancel.Cancel();
        Assert.Equal(SignedIn, await SignIn(launcher, second.FinishSignIn)); // Waits for the attempt that is closing.
        await Cancelled(task);
        Assert.Equal(["login-1"], first.Cancelled);
        Assert.True(first.IsClosed);
        Assert.Equal(2, launcher.Launched.Length);
    }

    [Fact]
    public async Task CancellingBeforeTheIdArrives()
    {
        limits = limits with { Closing = TimeSpan.FromSeconds(2) };
        var late = ForLogin();
        late.Silent.Add("account/login/start");
        using var cancel = new CancellationTokenSource();
        var task = SignIn(FakeCodexLauncher.Of(late), cancel: cancel.Token);
        await Wait.Until("the start", () => late.Methods.Contains("account/login/start"));
        cancel.Cancel();
        await Wait.Settle(40);
        Assert.Empty(late.Cancelled);
        late.AnswerHeld("account/login/start");
        await Cancelled(task);
        Assert.Equal(["login-1"], late.Cancelled);

        limits = limits with { Closing = TimeSpan.FromMilliseconds(400) };
        var silent = ForLogin();
        silent.Silent.Add("account/login/start");
        using var again = new CancellationTokenSource();
        var other = SignIn(FakeCodexLauncher.Of(silent), cancel: again.Token);
        await Wait.Until("the start", () => silent.Methods.Contains("account/login/start"));
        var clock = Stopwatch.StartNew();
        again.Cancel();
        await Cancelled(other);
        Assert.True(clock.Elapsed.TotalSeconds < 2, "closing has its own short limit");
        Assert.Empty(silent.Cancelled);
        Assert.True(silent.IsClosed);
        Assert.Empty(opened);
    }

    [Theory]
    [InlineData(true), InlineData(false)]
    public async Task CancellingWhileTheBrowserOpensAnnouncesNothing(bool works)
    {
        browserWorks = works;
        var server = ForLogin();
        using var cancel = new CancellationTokenSource();
        bool announced = false;
        await Cancelled(SignIn(FakeCodexLauncher.Of(server), cancel.Cancel, announced: () => announced = true, cancel: cancel.Token));
        Assert.False(announced);
        Assert.Equal(["login-1"], server.Cancelled);
        Assert.Single(server.RefreshFlags);
        Assert.True(server.IsClosed);
        Assert.NotNull(tracker.BeginLogin());
    }

    [Fact]
    public async Task ASecondSignInIsTurnedDownAtOnce()
    {
        limits = limits with { Closing = TimeSpan.FromSeconds(2) };
        var server = ForLogin();
        var launcher = FakeCodexLauncher.Of(server);
        var first = SignIn(launcher);
        await InBrowser();
        var clock = Stopwatch.StartNew();
        Assert.Equal(Failed(CodexLoginProblem.AlreadyRunning), await SignIn(launcher));
        Assert.True(clock.Elapsed < limits.Closing);
        server.FinishSignIn();
        Assert.Equal(SignedIn, await first);
        Assert.Single(launcher.Launched);
        Assert.Single(opened);
    }

    [Fact]
    public void OnlyTheOwnerOfASignInEndsItOrMarksItClosing()
    {
        ulong owner = tracker.BeginLogin()!.Value;
        Assert.Null(tracker.BeginLogin());
        tracker.LoginCancelled(owner + 1);
        Assert.False(tracker.IsLoginClosing);
        tracker.LoginCancelled(owner);
        Assert.True(tracker.IsLoginClosing);
        tracker.EndLogin(owner + 1);
        Assert.Null(tracker.BeginLogin());
        tracker.EndLogin(owner);
        Assert.NotEqual(owner, tracker.BeginLogin());
        tracker.LoginCancelled(owner);
        Assert.False(tracker.IsLoginClosing);
    }

    [Fact]
    public async Task ARunningTaskKeepsItsSession()
    {
        var launcher = FakeCodexLauncher.Of();
        Assert.Equal(Failed(CodexLoginProblem.SessionInUse), await SignIn(launcher, inUse: () => true));
        tracker.BeginTurn();
        Assert.Equal(Failed(CodexLoginProblem.SessionInUse), await SignIn(launcher));
        tracker.EndTurn();
        Assert.Empty(launcher.Launched);
        // The task started while Codex was being asked about the account.
        var server = ForLogin();
        int asked = 0;
        Assert.Equal(Failed(CodexLoginProblem.SessionInUse), await SignIn(FakeCodexLauncher.Of(server), inUse: () => ++asked > 1));
        Assert.Equal(BeforeThread, server.Methods);
    }

    [Fact]
    public void NothingPrivateIsShown()
    {
        var failure = CodexTurnState.RpcFailure("account/login/start", -32000, "SECRETCODE https://auth.openai.com/ test@example.com login-1");
        Assert.Contains("-32000", failure.LogDescription);
        foreach (var text in Enum.GetValues<CodexLoginProblem>().SelectMany(p => new[] { Failed(p).Display.Title, Failed(p).Display.Detail, Failed(p).ToString() }).Concat([failure.Description, failure.LogDescription]))
            foreach (var secret in new[] { "SECRETCODE", "example.com", "auth.openai.com", "login-1" }) Assert.DoesNotContain(secret, text);
    }
}
