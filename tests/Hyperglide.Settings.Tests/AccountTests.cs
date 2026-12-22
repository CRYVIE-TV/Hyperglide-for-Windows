using Hyperglide.Backends;
using Hyperglide.Settings.Testing;
namespace Hyperglide.Settings.Tests;

/// <summary>The Codex panel: checks and the browser sign-in (upstream CodexAccountStatus, CodexLoginUI).</summary>
public class AccountTests
{
    private static CodexAccountModel Model(Bench b, bool inUse = false) => new(b.Access, () => inUse);

    [Fact] public void ShowingThePanelChecksOnceWithoutRenewing() => Ui.Run(async b =>
    {
        List<bool> renewals = [];
        b.CodexCheck = (r, _) => { renewals.Add(r); b.SetCodex(CodexAccountStatus.ChatGPT); return Task.FromResult(CodexAccountStatus.ChatGPT); };
        var m = Model(b);
        Assert.Equal(CodexDisplayKind.NotChecked, m.Display.Kind);
        m.SetShown(true); m.SetShown(true);
        await Ui.Settle();
        Assert.Equal([false], renewals);
        Assert.Equal((CodexAccountStatus.ChatGPT, 1, false), (m.Display.AccountStatus, m.SignInsCompleted, m.StartedByUser));
        await m.CheckAsync(true, true);
        Assert.Equal([false, true], renewals);
    });
    [Fact] public void ChecksNeverOverlapAndACancelIgnoresTheLateAnswer() => Ui.Run(async b =>
    {
        var gate = new Gate<CodexAccountStatus>();
        b.CodexCheck = (_, c) => gate.Wait(c);
        var m = Model(b);
        var first = m.CheckAsync(true, true);
        await m.CheckAsync(true, true);
        Assert.Equal(1, gate.Asked);
        m.Cancel();
        gate.Answer(CodexAccountStatus.ChatGPT);
        await first;
        Assert.Equal((CodexDisplayKind.NotChecked, 0), (m.Display.Kind, m.SignInsCompleted));
        m.SetShown(true); // The user stopped it: coming back doesn't start it again.
        Assert.Equal(1, gate.Asked);
    });
    [Fact] public void LeavingCancelsAndComingBackChecksAgain() => Ui.Run(async b =>
    {
        var gate = new Gate<CodexAccountStatus>();
        b.CodexCheck = (_, c) => gate.Wait(c);
        var m = Model(b);
        m.SetShown(true); m.SetShown(false);
        Assert.True(gate.Cancel.IsCancellationRequested);
        m.SetShown(true);
        await Ui.Settle();
        Assert.Equal(2, gate.Asked);
        m.Detach();
    });
    [Fact] public void WhatOtherRequestsLearnShowsButNotOverARunningCheck() => Ui.Run(async b =>
    {
        var m = Model(b);
        b.SetCodex(CodexAccountStatus.SignedOut);
        Assert.Equal(CodexAccountStatus.SignedOut, m.Display.AccountStatus);
        var gate = new Gate<CodexAccountStatus>();
        b.CodexCheck = (_, c) => gate.Wait(c);
        var check = m.CheckAsync(false, false);
        b.SetCodex(CodexAccountStatus.ApiKey);
        Assert.Equal(CodexDisplayKind.Checking, m.Display.Kind);
        gate.Answer(CodexAccountStatus.ChatGPT);
        await check;
        Assert.Equal((CodexAccountStatus.ApiKey, 0), (m.Display.AccountStatus, m.SignInsCompleted)); // It ended after that answer was read.
    });
    [Fact] public void SigningInShowsEachStep() => Ui.Run(async b =>
    {
        var gate = new Gate<CodexLoginOutcome>();
        Action opened = null!;
        b.SignIn = (_, _, o, c) => { opened = o; return gate.Wait(c); };
        var m = Model(b);
        var login = m.SignInAsync(false);
        Assert.Equal((CodexDisplayKind.SigningIn, false), (m.Display.Kind, m.Display.BrowserOpened));
        opened();
        Assert.True(m.Display.BrowserOpened);
        m.Check(true); // Coming back from the browser starts no check.
        Assert.Equal(0, b.CodexChecks);
        b.SetCodex(CodexAccountStatus.ChatGPT);
        gate.Answer(new(CodexAccountStatus.ChatGPT, null));
        await login;
        Assert.Equal((CodexAccountStatus.ChatGPT, 1), (m.Display.AccountStatus, m.SignInsCompleted));
    });
    [Fact] public void ATaskUsingTheSessionBlocksTheSignIn() => Ui.Run(async b =>
    {
        bool asked = false;
        b.SignIn = (_, _, _, _) => { asked = true; return null!; };
        var m = Model(b, true);
        await m.SignInAsync(false);
        Assert.Equal((false, (CodexLoginProblem?)CodexLoginProblem.SessionInUse), (asked, m.Display.Problem));
    });
    [Fact] public void AFailureStaysUntilSomethingNewIsLearnedAndACancelledSignInIsForgotten() => Ui.Run(async b =>
    {
        b.SignIn = (_, _, _, _) => Task.FromResult(new CodexLoginOutcome(null, CodexLoginProblem.BrowserTimedOut));
        var m = Model(b);
        await m.SignInAsync(false);
        b.Access.NotifyAccountChanged();
        Assert.Equal(CodexDisplayKind.SignInFailed, m.Display.Kind);
        b.SetCodex(CodexAccountStatus.SignedOut);
        Assert.Equal(CodexDisplayKind.Status, m.Display.Kind);
        var gate = new Gate<CodexLoginOutcome>();
        Action opened = null!;
        b.SignIn = (_, _, o, c) => { opened = o; return gate.Wait(c); };
        var login = m.SignInAsync(false);
        m.Cancel(); opened();
        gate.Answer(new(CodexAccountStatus.ChatGPT, null));
        await login;
        Assert.Equal((CodexAccountStatus.SignedOut, 0), (m.Display.AccountStatus, m.SignInsCompleted));
    });
    [Fact] public void ReplacingAnotherAccountIsAskedAboutAndPassedOn() => Ui.Run(async b =>
    {
        b.SetCodex(CodexAccountStatus.ApiKey);
        CodexAccountStatus? replaced = null;
        b.SignIn = (r, _, _, _) => { replaced = r; return Task.FromResult(new CodexLoginOutcome(null, CodexLoginProblem.NotCompleted)); };
        var m = Model(b);
        Assert.NotNull(m.ReplacementQuestion);
        await m.SignInAsync(true);
        Assert.Equal(CodexAccountStatus.ApiKey, replaced);
        await m.SignInAsync(false);
        Assert.Null(replaced);
    });
    [Theory]
    [InlineData(0, false, 1, true, true)] [InlineData(1, true, 1, true, true)] [InlineData(1, false, 1, true, true)]
    [InlineData(1, true, 2, true, false)] [InlineData(1, true, 1, false, false)] [InlineData(1, false, 2, false, false)]
    public void AMarkHoldsOnlyForTheSameAccount(ulong was, bool wasIn, ulong now, bool nowIn, bool holds) => Assert.Equal(holds, new CodexMark(was, wasIn).Continues(new(now, nowIn)));
    [Fact] public void AFailedCheckStandsForTheSignOutItSaw() => Assert.True(new CodexMark(1, true).Continues(new(2, false), true));
}
