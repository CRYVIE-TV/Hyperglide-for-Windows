namespace Hyperglide.Backends.Tests;
using static CodexAssert;
using static FakeCodex;

public sealed class CodexAccountTests
{
    private readonly CodexAccountTracker tracker = new();
    private Task<CodexAccountStatus> Check(FakeCodex server, bool refreshing = false, CancellationToken cancel = default) => CodexAccountCheck.RunAsync(refreshing, FakeCodexLauncher.Of(server), tracker, cancel);
    private Task<CodexAccountStatus> Quick(FakeCodex server, CancellationToken cancel = default) => CodexAccountCheck.ForQuickSelectionAsync(FakeCodexLauncher.Of(server), tracker, cancel);
    private static FakeCodex DeadSession() => new() { Errors = { ["account/read"] = (-32000, "401 Unauthorized") }, FailsOnlyRefresh = true };

    // ---- The check

    [Fact]
    public async Task ReadsTheConfigurationBeforeTheAccountAndStartsNoConversation()
    {
        var server = new FakeCodex();
        Assert.Equal(CodexAccountStatus.ChatGPT, await Check(server));
        Assert.Equal(BeforeThread, server.Methods);
        Assert.Equal([false], server.RefreshFlags);
        Assert.True(server.IsClosed);
        Assert.Equal(new CodexAccountSnapshot(CodexAccountStatus.ChatGPT, 1, CodexAccountContinuity.First), tracker.Snapshot);
    }

    [Fact]
    public async Task EveryProblemHasItsStatus()
    {
        async Task Is(CodexAccountStatus expected, FakeCodex server) { Assert.Equal(expected, await Check(server)); Assert.True(server.IsClosed); }
        await Is(CodexAccountStatus.SignedOut, ForLogin());
        await Is(CodexAccountStatus.ApiKey, new() { Account = """{"type":"apiKey"}""" });
        await Is(CodexAccountStatus.OtherAccount(CodexOtherAccount.AmazonBedrock), new() { Account = """{"type":"amazonBedrock"}""" });
        await Is(CodexAccountStatus.OtherAccount(CodexOtherAccount.GoogleCloud), new() { Account = """{"type":"gcp"}""" });
        await Is(CodexAccountStatus.OtherAccount(CodexOtherAccount.Unknown), new() { Account = """{"type":"new"}""" });
        var foreign = new FakeCodex { Config = """{"chatgpt_base_url":"https://evil.example/"}""" };
        await Is(CodexAccountStatus.ConfigurationRejected("chatgpt_base_url"), foreign);
        Assert.DoesNotContain("account/read", foreign.Methods);
        await Is(CodexAccountStatus.ConfigurationRejected(null), new() { Errors = { ["config/read"] = (-32000, "unauthorized") } });
        await Is(CodexAccountStatus.UpdateRequired, new() { Errors = { ["config/read"] = (-32601, "Method not found") } });
        await Is(CodexAccountStatus.UpdateRequired, new() { Errors = { ["account/read"] = (-32600, "Invalid request: unknown variant `account/read`, expected one of `initialize`") } });
        await Is(CodexAccountStatus.ProgramFailed, new() { ExitsOn = { "initialize" } });
        Assert.Equal(CodexAccountStatus.ProgramFailed, await CodexAccountCheck.RunAsync(false, FakeCodexLauncher.Of(), tracker));
        Assert.Equal(CodexAccountStatus.NotInstalled, await CodexAccountCheck.RunAsync(false, FakeCodexLauncher.Missing, tracker));
    }

    [Fact]
    public async Task ARetryRenewsTheSession()
    {
        await Check(new());
        var offline = new FakeCodex { Errors = { ["account/read"] = (-32000, "error sending request") } };
        Assert.Equal(CodexAccountStatus.Unavailable, await Check(offline, true));
        Assert.Equal([true], offline.RefreshFlags);
        Assert.Equal(CodexAccountStatus.ChatGPT, tracker.Snapshot.Status); // An unanswered check keeps what was known.
        var old = new FakeCodex { Errors = { ["account/read"] = (-32602, "Invalid params") }, FailsOnlyRefresh = true };
        Assert.Equal(CodexAccountStatus.ChatGPT, await Check(old, true));
        Assert.Equal([true, false], old.RefreshFlags);
    }

    [Fact]
    public async Task AfterARefusedRenewalAnOrdinaryCheckDoesNotTrustTheOldSession()
    {
        Assert.Equal(CodexAccountStatus.SignedOut, await Check(DeadSession(), true));
        var second = DeadSession();
        Assert.Equal(CodexAccountStatus.SignedOut, await Check(second));
        Assert.Equal([true], second.RefreshFlags);
        Assert.Equal(CodexAccountStatus.ChatGPT, await Check(new()));
        Assert.False(tracker.NeedsSessionRefresh);
        var later = new FakeCodex();
        await Check(later);
        Assert.Equal([false], later.RefreshFlags);
    }

    [Fact]
    public async Task CancellingConfirmsNothing()
    {
        foreach (var check in new Func<FakeCodex, CancellationToken, Task>[] { (s, c) => Check(s, cancel: c), (s, c) => Quick(s, c) })
        {
            using var cancel = new CancellationTokenSource();
            var silent = new FakeCodex { Silent = { "account/read" } };
            var waiting = check(silent, cancel.Token);
            await Wait.Until("the question", () => silent.Methods.Contains("account/read"));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            Assert.True(silent.IsClosed);
            // Cancelled just as the answer comes.
            using var late = new CancellationTokenSource();
            var arriving = new FakeCodex();
            arriving.OnMethod["account/read"] = late.Cancel;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check(arriving, late.Token));
            Assert.Equal(new CodexAccountSnapshot(), tracker.Snapshot);
        }
    }

    [Fact]
    public async Task ASilentServerTimesOut()
    {
        var server = new FakeCodex { Silent = { "config/read" } };
        var failure = await Fails(() => CodexTransport.WithSessionAsync(FakeCodexLauncher.Of(server), tracker, (_, _) => Task.FromResult(1), default, idleTimeout: TimeSpan.FromMilliseconds(50)));
        Assert.Equal(new CodexFailure(CodexFailureKind.TimedOut, Code: 1), failure);
        Assert.True(server.IsClosed);
        Assert.Equal(20, CodexTransport.SetupLimit.TotalSeconds);
    }

    // ---- Before a quick selection

    [Fact]
    public async Task APendingRenewalWaitsForTheUsersRetry()
    {
        var quick = new FakeCodex();
        Assert.Equal(CodexAccountStatus.ChatGPT, await Quick(quick));
        Assert.Equal([false], quick.RefreshFlags);
        tracker.Record(new(CodexFailureKind.NotSignedIn), true); // A turn was refused after the session had been confirmed.
        var refused = tracker.Snapshot;
        var dead = new FakeCodex();
        Assert.Equal(CodexAccountStatus.Unavailable, await Quick(dead));
        Assert.Empty(dead.Methods);
        Assert.True(tracker.NeedsSessionRefresh);
        Assert.Equal(refused, tracker.Snapshot);
        Assert.Equal(CodexAccountStatus.ChatGPT, await Check(new(), true));
        Assert.Equal(CodexAccountStatus.ChatGPT, await Quick(new()));
        Assert.Equal((2ul, CodexAccountContinuity.Same), (tracker.Snapshot.AccountRevision, tracker.Snapshot.Continuity));
    }

    [Theory]
    [InlineData("config/read"), InlineData("account/read")]
    public async Task ARefusalThatArrivesDuringTheCheckIsNotTrusted(string method)
    {
        await Quick(new());
        var before = tracker.Snapshot;
        var server = new FakeCodex();
        server.OnMethod[method] = tracker.SessionRefused;
        Assert.Equal(CodexAccountStatus.Unavailable, await Quick(server));
        Assert.True(tracker.NeedsSessionRefresh);
        Assert.Equal(before, tracker.Snapshot);
        Assert.Equal(method, server.Methods[^1]);
        Assert.True(server.IsClosed);
    }

    [Fact]
    public async Task AnAccountReplacedDuringTheCheckIsNotTakenBack()
    {
        await Quick(new());
        var server = new FakeCodex();
        server.OnMethod["account/read"] = () => tracker.Confirmed(Identity("b@example.com"), false);
        Assert.Equal(CodexAccountStatus.Unavailable, await Quick(server));
        Assert.Equal(2ul, tracker.Confirmed(Identity("b@example.com"), false));
        var updated = new FakeCodex();
        updated.OnMethod["account/read"] = tracker.EndAccount;
        Assert.Equal(CodexAccountStatus.Unavailable, await Quick(updated));
        Assert.Null(tracker.Snapshot.Status);
        // A failure read for the account before is just as stale; with no change it is kept.
        await Quick(new());
        var stale = ForLogin();
        stale.OnMethod["account/read"] = () => tracker.Confirmed(Identity("c@example.com"), false);
        Assert.Equal(CodexAccountStatus.Unavailable, await Quick(stale));
        Assert.Equal(CodexAccountStatus.ChatGPT, tracker.Snapshot.Status);
        Assert.Equal(CodexAccountStatus.SignedOut, await Quick(ForLogin()));
        Assert.Equal(CodexAccountStatus.SignedOut, tracker.Snapshot.Status);
        Assert.Equal(CodexAccountStatus.NotInstalled, await CodexAccountCheck.ForQuickSelectionAsync(FakeCodexLauncher.Missing, tracker));
    }

    // ---- Turns

    private Task Turn(FakeCodex server, ulong? expecting = null, Action<HTTPStreamEvent>? emit = null) => CodexTransport.RunTurnAsync(Request(expecting), FakeCodexLauncher.Of(server), tracker, emit ?? (_ => { }));

    [Fact]
    public async Task AnotherAccountStopsATurnBeforeTheThread()
    {
        await Check(new());
        await Turn(new(), 1);
        var other = new FakeCodex { Account = ChatGPT("b@example.com") };
        Assert.Equal(CodexFailureKind.AccountChanged, (await Fails(() => Turn(other, 1))).Kind);
        Assert.Equal(BeforeThread, other.Methods);
        Assert.Equal(2ul, tracker.Snapshot.AccountRevision);
    }

    [Fact]
    public async Task AnAccountUpdateEndsTheTurn()
    {
        var update = Notify("account/updated", """{"authMode":"chatgpt"}""");
        var early = new FakeCodex { After = { ["thread/start"] = [update] } };
        Assert.Equal(CodexFailureKind.AccountChanged, (await Fails(() => Turn(early))).Kind);
        Assert.DoesNotContain("turn/start", early.Methods);
        Assert.Equal((null, 2ul), (tracker.Snapshot.Status, tracker.Snapshot.AccountRevision));
        var during = new FakeCodex(Started, Delta("m", "x"), update);
        Assert.Equal(CodexFailureKind.AccountChangedDuringTurn, (await Fails(() => Turn(during))).Kind);
        Assert.Contains("turn/interrupt", during.Methods);
        Assert.Equal(3ul, tracker.Snapshot.AccountRevision);
    }

    [Fact]
    public async Task WhatArrivesBeforeTheTurnIsNoReply()
    {
        var text = "";
        var server = new FakeCodex { After = { ["thread/start"] = [Delta("early", "nobody asked"), Completed()] } };
        await Turn(server, emit: e => text += (e as HTTPStreamEvent.Text)?.Value);
        Assert.Equal("Hello", text);
        var tool = new FakeCodex { After = { ["thread/start"] = [Item("mcpToolCall")] } };
        Assert.Equal(CodexFailureKind.ToolAttempt, (await Fails(() => Turn(tool))).Kind);
        Assert.DoesNotContain("turn/start", tool.Methods);
    }

    [Fact]
    public async Task ARefusedTurnMakesTheNextReadRenewTheSession()
    {
        await Fails(() => Turn(new(Completed("failed", """{"message":"m","codexErrorInfo":"unauthorized"}"""))));
        Assert.Equal(CodexAccountStatus.SignedOut, tracker.Snapshot.Status);
        var next = new FakeCodex();
        await Turn(next);
        Assert.Equal([true], next.RefreshFlags);
        Assert.False(tracker.NeedsSessionRefresh);
    }

    // ---- The tracker

    [Fact]
    public void TheRevisionGoesUpOnlyWhenTheAccountMayBeAnotherOne()
    {
        void Reads(string? email, ulong revision, CodexAccountContinuity c)
        {
            Assert.Equal(revision, tracker.Confirmed(Identity(email), false));
            Assert.Equal(c, tracker.Snapshot.Continuity);
        }
        Reads("a@example.com", 1, CodexAccountContinuity.First);
        Reads("A@example.com", 1, CodexAccountContinuity.Same);
        Reads("b@example.com", 2, CodexAccountContinuity.Changed);
        Reads(null, 3, CodexAccountContinuity.Uncertain);
        Reads(null, 4, CodexAccountContinuity.Uncertain); // Two unknown accounts may differ.
    }

    [Theory]
    [InlineData(CodexFailureKind.NotSignedIn, null), InlineData(CodexFailureKind.NotChatGPTAccount, "apiKey"), InlineData(CodexFailureKind.NotChatGPTAccount, "gcp")]
    public void AnEndedSessionIsNeverTheSameAccountAgain(CodexFailureKind kind, string? detail)
    {
        var failure = new CodexFailure(kind, detail);
        tracker.Record(failure, false);
        Assert.Equal(0ul, tracker.Snapshot.AccountRevision);
        Assert.Equal(1ul, tracker.Confirmed(Identity("a@example.com"), false));
        tracker.Record(failure, false);
        tracker.Record(failure, false);
        Assert.Equal(2ul, tracker.Snapshot.AccountRevision);
        Assert.Equal(2ul, tracker.Confirmed(Identity("a@example.com"), false)); // One change, however often it is seen.
        Assert.Equal(CodexAccountContinuity.Changed, tracker.Snapshot.Continuity);
        tracker.EndAccount();
        Assert.Equal(4ul, tracker.Confirmed(null, false));
    }

    [Fact]
    public void IdsIdentifyTheAccountAndNothingPrintsIt()
    {
        static CodexAccountIdentity? Read(string workspace, string email) =>
            CodexAccountIdentity.From(J($$$"""{"account":{"type":"chatgpt","email":"{{{email}}}"},"userId":"u","workspaceRouting":{"chatgptAccountId":"{{{workspace}}}"}}"""));
        Assert.Equal(1ul, tracker.Confirmed(Read("w", "a@example.com"), false));
        Assert.Equal(1ul, tracker.Confirmed(Read("w", "new@example.com"), false));
        Assert.Equal(2ul, tracker.Confirmed(Read("w2", "a@example.com"), false));
        Assert.Null(CodexAccountIdentity.From(J("""{"account":{"type":"chatgpt"}}""")));
        Assert.DoesNotContain("example", Identity("a@example.com")!.ToString());
        Assert.DoesNotContain("example", tracker.Snapshot.ToString());
    }

    [Fact]
    public void FailuresThatProveNothingKeepTheStatusAndChangesAreAnnouncedOnce()
    {
        int count = 0;
        tracker.Changed += () => count++;
        tracker.Record(new(CodexFailureKind.NotInstalled), false);
        tracker.Record(new(CodexFailureKind.NotInstalled), false);
        foreach (var kind in new[] { CodexFailureKind.TimedOut, CodexFailureKind.UsageLimit, CodexFailureKind.AccountChanged, CodexFailureKind.ProcessExited, CodexFailureKind.EmptyReply }) tracker.Record(new(kind), true);
        Assert.Equal((CodexAccountStatus.NotInstalled, 1), (tracker.Snapshot.Status, count));
    }

    // ---- Texts and next steps

    private static readonly CodexAccountStatus[] Statuses =
    [
        CodexAccountStatus.NotInstalled, CodexAccountStatus.ProgramFailed, CodexAccountStatus.UpdateRequired, CodexAccountStatus.ConfigurationRejected("chatgpt_base_url"), CodexAccountStatus.ConfigurationRejected(null),
        CodexAccountStatus.SignedOut, CodexAccountStatus.ChatGPT, CodexAccountStatus.ApiKey, CodexAccountStatus.OtherAccount(CodexOtherAccount.AmazonBedrock), CodexAccountStatus.OtherAccount(CodexOtherAccount.GoogleCloud),
        CodexAccountStatus.OtherAccount(CodexOtherAccount.Unknown), CodexAccountStatus.Unavailable,
    ];

    [Fact]
    public void EveryStateHasItsOwnTextInBothLanguages()
    {
        CodexAccountDisplay[] all = [CodexAccountDisplay.NotChecked, CodexAccountDisplay.Checking, CodexAccountDisplay.SigningIn(false), CodexAccountDisplay.SigningIn(true),
            .. Statuses.Select(CodexAccountDisplay.Status), .. Enum.GetValues<CodexLoginProblem>().Select(CodexAccountDisplay.SignInFailed)];
        string[] Texts(InterfaceLanguage language)
        {
            L10n.SetSelection(language);
            string[] texts = [.. all.Select(d => d.Title + "|" + d.Detail)];
            Assert.Equal(texts.Length, texts.Distinct().Count());
            foreach (var text in texts.Concat(all.SelectMany(d => d.Actions).Select(a => a.Title())))
                foreach (var raw in new[] { "codex.status.", "codex.login.", "provider.ui.", "%@", "{0}" }) Assert.DoesNotContain(raw, text);
            return texts;
        }
        try { Assert.All(Texts(InterfaceLanguage.English).Zip(Texts(InterfaceLanguage.Polish)), p => Assert.NotEqual(p.First, p.Second)); }
        finally { L10n.SetSelection(InterfaceLanguage.English); }
    }

    [Fact]
    public void NextSteps()
    {
        Assert.Equal([CodexAccountAction.Check], CodexAccountDisplay.NotChecked.Actions);
        Assert.Equal([CodexAccountAction.Cancel], CodexAccountDisplay.Checking.Actions);
        Assert.Equal([CodexAccountAction.Install, CodexAccountAction.CheckAgain], CodexAccountDisplay.Status(CodexAccountStatus.NotInstalled).Actions);
        foreach (var status in Statuses)
        {
            var d = CodexAccountDisplay.Status(status);
            Assert.Contains(CodexAccountAction.CheckAgain, d.Actions);
            Assert.Equal(status == CodexAccountStatus.ApiKey, d.Actions.Contains(CodexAccountAction.UseOpenAIAPI));
            Assert.Equal(status == CodexAccountStatus.ChatGPT, d.IsReady);
            Assert.Null(d.SignInCommand);
            Assert.Equal(status.Kind is CodexAccountStatusKind.SignedOut or CodexAccountStatusKind.ApiKey or CodexAccountStatusKind.OtherAccount, d.Actions.Contains(CodexAccountAction.SignIn));
            Assert.Equal(status.Kind is CodexAccountStatusKind.ApiKey or CodexAccountStatusKind.OtherAccount, CodexAccountDisplay.SessionChangeMessage(status) is not null);
        }
        foreach (var problem in Enum.GetValues<CodexLoginProblem>())
        {
            var d = CodexAccountDisplay.SignInFailed(problem);
            Assert.False(d.IsReady || d.IsBusy);
            Assert.NotEmpty(d.Actions);
        }
        Assert.Equal([CodexAccountAction.Update, CodexAccountAction.CheckAgain], CodexAccountDisplay.SignInFailed(CodexLoginProblem.UpdateRequired).Actions);
        Assert.Equal("codex login", CodexAccountDisplay.SignInFailed(CodexLoginProblem.Refused).SignInCommand);
        Assert.Null(CodexAccountDisplay.SignInFailed(CodexLoginProblem.NotConfirmed).SignInCommand);
        Assert.True(CodexAccountDisplay.SigningIn(true).IsBusy);
    }
}
