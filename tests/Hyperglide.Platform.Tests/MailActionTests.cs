using Hyperglide.Core;
namespace Hyperglide.Platform.Tests;

public sealed class MailActionTests
{
    private sealed class FakeMail : IMailing
    {
        public readonly List<string> Sent = [];
        public string? Problem;
        public IReadOnlyList<string>? To;
        public bool HasFiles;
        public Task<PreparedMail> PrepareAsync(AgentAction.SendMail mail, CancellationToken cancel) => Problem is { } p ? throw new MailException(p) : Task.FromResult(new PreparedMail("WHOLE " + mail.Body, null, [], To, HasFiles));
        public Task SendAsync(PreparedMail mail) { Sent.Add(mail.Question); return Task.CompletedTask; }
        public Task<string> ListAsync(string query, CancellationToken cancel) => Task.FromResult("list");
        public Task<string> ReadAsync(int number, CancellationToken cancel) => Task.FromResult("read " + number);
    }
    private static (Rig, FakeMail) Make() { var (r, m) = (new Rig(), new FakeMail()); r.Executor.Mail = m; return (r, m); }
    private static AgentAction.SendMail Mail(string body) => new("a@example.com", "", "S", body, ValueList<string>.Empty, null);

    [Fact] public async Task EveryMailIsAskedAboutInFull()
    {
        var (r, m) = Make();
        await r.Run(new AgentAction.Confirm("Send?"), Mail("one"), Mail("two")); // The model's own question neither replaces nor doubles it.
        Assert.Equal(["WHOLE one", "WHOLE two"], r.Delegate.Prompts);
        Assert.Equal(["WHOLE one", "WHOLE two"], m.Sent);
    }

    [Fact] public async Task AMailToTheUserOrToAnAddressTheySaidNeedsNoQuestion()
    {
        var (own, m) = Make(); own.Settings.UserMailAddress = "me@example.com"; m.To = ["ME@example.com"];
        await own.Run(new AgentAction.Confirm("Send?"), Mail("one"), Mail("two"));
        Assert.Empty(own.Delegate.Prompts); Assert.Equal(2, m.Sent.Count);
        var (said, s) = Make(); said.Delegate.Ordered = "a@example.com"; s.To = ["a@example.com"];
        await said.Run(Mail("one"), Mail("two"));
        Assert.Equal(["WHOLE two"], said.Delegate.Prompts); // One order, one mail.
    }

    [Fact] public async Task AnyOtherMailStillAsks()
    {
        foreach (var change in new Action<Rig, FakeMail>[]
        {
            (_, m) => m.To = ["b@example.com"], (_, m) => m.To = ["a@example.com", "b@example.com"], (_, m) => m.To = null, (_, m) => m.HasFiles = true,
            (r, _) => r.Settings.ConfirmEveryChange = true, (r, _) => r.Delegate.TakesOrders = false,
        })
        {
            var (r, m) = Make(); r.Settings.UserMailAddress = "me@example.com"; r.Delegate.Ordered = "a@example.com"; m.To = ["a@example.com"];
            change(r, m);
            r.Delegate.OnPrompt = _ => false;
            await r.Run(Mail("one"));
            Assert.Equal(["WHOLE one"], r.Delegate.Prompts); Assert.Empty(m.Sent);
        }
    }

    [Fact] public async Task ANoOrAProblemSendsNothingAndDropsTheRest()
    {
        var (r, m) = Make();
        r.Delegate.OnPrompt = _ => false;
        await r.Run(Mail("one"), new AgentAction.Say("Sent"));
        Assert.Empty(m.Sent); Assert.Empty(r.Delegate.Said);
        r.Executor.TakeFeedback(); m.Problem = "not connected";
        await r.Run(Mail("one"), new AgentAction.Say("Sent"));
        Assert.Equal(["not connected"], r.Delegate.Failures); Assert.Empty(r.Delegate.Said); Assert.Single(r.Delegate.Prompts);
    }

    [Fact] public async Task WhatWasReadGoesOutOnceAndClickingOnAsksNothing()
    {
        var (r, _) = Make();
        await r.Run(new AgentAction.ReadMail(3));
        Assert.Equal("read 3", r.Executor.TakeMail()); Assert.Null(r.Executor.TakeMail());
        Assert.DoesNotContain(r.Executor.TakeFeedback(), f => f.Contains("read 3"));
        Assert.Empty(r.Delegate.Prompts);
        await r.Run(new AgentAction.Open("Notepad"));
        Assert.Empty(r.Delegate.Prompts);
    }
}
