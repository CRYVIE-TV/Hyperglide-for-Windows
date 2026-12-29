using Hyperglide.Assistant.Calls;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

public sealed class FakeCalls : ICallUser
{
    public string? Missing { get; set; }
    public readonly List<string> Did = [];
    public bool IsCall(string text) => text.StartsWith("Zadzwoń do mnie", StringComparison.Ordinal);
    public void Now() => Did.Add("now");
    public void WhenDone() => Did.Add("when done");
    public void At(DateTimeOffset at) => Did.Add(at.ToString("dd HH:mm"));
}

public sealed class CallsTests : IDisposable
{
    private readonly FakeHost host = new() { Calls = new() };
    private readonly List<string> asked = [];
    public CallsTests() => Start();
    private void Start()
    {
        host.Features = new(host, (w, e) => Assert.Fail(w + e), h => [new InitiativeFeature(h, InitiativeRig.Warsaw), new CallsFeature(h, InitiativeRig.Warsaw)]);
        host.Features.Get<InitiativeFeature>().Settings.IsReportOn = false;
        host.Features.Launched();
    }
    public void Dispose() { host.Features!.Dispose(); host.Dispose(); }
    private Task<string> Use(string tool, params string[] a) => host.Tools.RunAsync(tool, a, q => { asked.Add(q); return Task.CompletedTask; }, default);
    private void Go(int hour, int minute, int second = 0)
    {
        host.Now = InitiativeRig.At(3, 4, hour, minute, second);
        host.Features!.Tick();
        host.Features.Get<InitiativeFeature>().Schedule.Running.Wait(5000);
    }

    [Fact] public void HeKnowsThatHeCanCall()
    {
        Assert.Contains("phone.call", host.Features!.Prompt);
        Assert.Contains("Never say you can't call", host.Features.Prompt);
        host.Calls = null;
        Assert.DoesNotContain("phone.call", host.Features.Prompt);
    }

    [Theory]
    [InlineData("now", "now")]
    [InlineData("when done", "when done")]
    [InlineData("in 1 minute", "04 10:01")]
    [InlineData("in a minute", "04 10:01")]
    [InlineData("today at 20:23", "04 20:23")]
    [InlineData("tomorrow at 8:00", "05 08:00")]
    public async Task HeRingsWhenHeIsAsked(string when, string did)
    {
        host.Tools.TrustsOrders = () => true;
        await Use("phone.call", when);
        Assert.Equal([did], host.Calls!.Did);
        Assert.Empty(asked);
    }
    [Fact] public async Task WordsOfOthersOnlyMakeHimAsk()
    {
        await Use("phone.call", "now");
        Assert.Single(asked);
    }
    [Theory]
    [InlineData("today at 9:00")]
    [InlineData("tomorrow")]
    [InlineData("every day at 8:00")]
    [InlineData("in 9 days")]
    [InlineData("soon")]
    public async Task ATimeThatCantBeIsSaid(string when)
    {
        await Assert.ThrowsAsync<ToolException>(() => Use("phone.call", when));
        Assert.Empty(host.Calls!.Did);
    }
    [Fact] public async Task WhatIsMissingIsTold()
    {
        host.Calls!.Missing = "Ustawienia › Telefon: hasło";
        Assert.Contains("Ustawienia › Telefon: hasło", (await Assert.ThrowsAsync<ToolException>(() => Use("phone.call", "now"))).Message);
        Assert.Contains("Ustawienia › Telefon: hasło", (await Assert.ThrowsAsync<ToolException>(() => Use("schedule.add", "work", "every day at 8:00", "Zadzwoń do mnie"))).Message);
        Assert.Empty(host.Calls.Did);
    }
    [Fact] public async Task OneCallIsNoEntryOfTheSchedule()
    {
        foreach (var kind in new[] { "work", "reminder" })
            Assert.Contains("phone.call", (await Assert.ThrowsAsync<ToolException>(() => Use("schedule.add", kind, "today at 20:23", "Zadzwoń do mnie"))).Message);
        await Use("schedule.add", "reminder", "today at 20:23", "Zadzwoń do mamy");
        Assert.Single(host.Features!.Get<InitiativeFeature>().Schedule.Entries);
    }

    private void Plan(string text, When when) => Assert.Equal(Schedule.AddResult.Added, host.Features!.Get<InitiativeFeature>().Schedule.Add(new(true, text, false, when)).Result);
    [Fact] public void AScheduledCallRingsWithoutTheModelOrAQuestion()
    {
        Plan("Zadzwoń do mnie", new() { Once = InitiativeRig.At(3, 4, 20, 23) });
        Go(20, 22);
        Assert.Empty(host.Calls!.Did);
        Go(20, 23, 5); Go(20, 23, 10); Go(20, 24);
        Assert.Equal(["04 20:23"], host.Calls.Did);
        Assert.Empty(host.Asked); Assert.Empty(host.Started); Assert.Empty(host.AiAsked);
        Assert.Contains(host.Logged, l => l.Kind == LogKind.Schedule && l.Text.Contains("Zadzwoń do mnie"));
    }
    [Fact] public async Task ACallThatRepeatsComesEveryTime()
    {
        await Use("schedule.add", "work", "every day at 20:23", "Zadzwoń do mnie");
        Assert.Single(asked);
        Go(20, 23);
        host.Now = InitiativeRig.At(3, 5, 20, 23); host.Features!.Tick();
        Assert.Equal(["04 20:23", "05 20:23"], host.Calls!.Did);
    }
    [Theory, InlineData(false), InlineData(true)] public void AScheduledCallSaysWhatIsMissing(bool isAway)
    {
        Plan("Zadzwoń do mnie", new() { Once = InitiativeRig.At(3, 4, 20, 23) });
        (host.Calls!.Missing, host.IsAway) = ("Ustawienia › Telefon: hasło", isAway);
        Go(20, 23); Go(20, 24);
        Assert.Empty(host.Calls.Did);
        if (isAway) Assert.Equal("Ustawienia › Telefon: hasło", Assert.Single(host.Alerts).Body);
        else Assert.Equal(("Ustawienia › Telefon: hasło", true), (host.Told[^1].Shown, host.Told[^1].Failed));
    }
    [Fact] public void OtherWorkGoesOnAsBefore()
    {
        Plan("Sprawdź miejsce na dysku", new() { Once = InitiativeRig.At(3, 4, 20, 23) });
        Go(20, 23);
        Assert.Empty(host.Calls!.Did);
    }
}
