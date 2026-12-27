using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Tests;

public sealed class InitiativeLimitTests : IDisposable
{
    private readonly InitiativeRig rig = new();
    private FakeHost Host => rig.Host;
    public void Dispose() => rig.Dispose();
    private void Use(int times, AiPurpose purpose = AiPurpose.Task) { for (int i = 0; i < times; i++) Host.Features!.AiUsed(new(purpose, Host.Now, 100, 10, 0.01)); }

    [Fact] public void UnaskedWorkStopsFirstAndTheUsersTasksAtTheLimit()
    {
        rig.It.Limit.Set(10);
        Use(6); Assert.Null(Host.Features!.RefusesAi(AiPurpose.Background));
        Use(1);
        foreach (var p in new[] { AiPurpose.Background, AiPurpose.Report, AiPurpose.Research, AiPurpose.Trial }) Assert.NotNull(Host.Features!.RefusesAi(p));
        Assert.Null(Host.Features!.RefusesAi(AiPurpose.Task));
        Use(3); Assert.NotNull(Host.Features!.RefusesAi(AiPurpose.Task));
        rig.Say("wyłącz limit AI"); Assert.Null(Host.Features!.RefusesAi(AiPurpose.Task)); Assert.Null(Host.Features!.RefusesAi(AiPurpose.Trial));
    }
    [Fact] public void ItIsToldOnceNearTheLimitAndOnceAtItAlsoAfterARestart()
    {
        rig.It.Limit.Set(10);
        Use(8); Host.IsBusy = true; rig.Settle(); Assert.Empty(Host.Told);
        Host.IsBusy = false; rig.Settle(); Assert.Single(Host.Told);
        rig.Restart(); rig.Settle(); Assert.Single(Host.Told);
        Use(2); rig.Settle(); Assert.Equal(2, Host.Told.Count);
        rig.Restart(); Use(1); rig.Settle(); Assert.Equal(2, Host.Told.Count);
        Assert.NotNull(Host.Features!.RefusesAi(AiPurpose.Task));
        rig.Go(3, 5, 10); Assert.Null(Host.Features!.RefusesAi(AiPurpose.Task));
    }
    [Fact] public void ADayEndsAtTheUsersMidnight()
    {
        rig.It.Limit.Set(1);
        // 23:30 in Warsaw is still the day before in UTC, 0:30 as well.
        Host.Now = InitiativeRig.At(3, 4, 23, 30).ToUniversalTime(); Use(1);
        Assert.NotNull(Host.Features!.RefusesAi(AiPurpose.Task));
        Host.Now = InitiativeRig.At(3, 5, 0, 30).ToUniversalTime();
        Assert.Null(Host.Features!.RefusesAi(AiPurpose.Task));
        Assert.Equal(1, rig.It.Limit.Yesterday.Total);
    }
    [Fact] public void OnlyTheUserMovesItAndMoreForTodayEndsWithTheDay()
    {
        rig.Say("zwiększ dzienny limit AI do 500"); Assert.Equal(500, rig.It.Limit.Limit);
        rig.Say("zwiększ limit AI na dziś do 600"); Assert.Equal((500, 600), (rig.It.Limit.Limit, rig.It.Limit.Allowed));
        rig.Say("cofnij"); Assert.Equal(500, rig.It.Limit.Allowed);
        var card = rig.It.Card!;
        card.Rows.OfType<FeatureRow.Entry>().First(r => r.Id == "more").Buttons[0].Press(); Assert.Equal(550, rig.It.Limit.Allowed);
        Host.IsOnCall = true; rig.Say("zwiększ dzienny limit AI do 900"); Assert.Equal(500, rig.It.Limit.Limit); Host.IsOnCall = false;
        Host.Now += TimeSpan.FromDays(1); Assert.Equal(500, rig.It.Limit.Allowed);
        rig.Restart(); Assert.Equal(500, rig.It.Limit.Limit);
    }
    [Fact] public void TheUseIsToldByPurpose()
    {
        Use(3); Use(2, AiPurpose.Research);
        Host.Features!.AiUsed(new(AiPurpose.Task, Host.Now, null, null, null));
        Assert.True(rig.Say("ile AI dziś zużyłeś"));
        Assert.Contains("6", Host.Told[^1].Shown); Assert.Contains("500", Host.Told[^1].Shown);
        Assert.Equal("The AI has given six answers today, out of 300, sir.", Host.Told[^1].Aloud);
        Assert.Equal(4, rig.It.Limit.Used.Answers[AiPurpose.Task]); Assert.Equal(5, rig.It.Limit.Used.Priced);
    }
    [Fact] public void EveryRowOfTheCardWorks()
    {
        rig.Say("przypomnij mi jutro o 9 o spotkaniu");
        var card = rig.It.Card!;
        Assert.Equal(card.Rows.Count, card.Rows.Select(r => r.Id).Distinct().Count());
        Assert.All(card.Rows, r => Assert.DoesNotContain("initiative.", r.Title + r.Detail));
        foreach (var c in card.Rows.OfType<FeatureRow.Choice>()) { Assert.InRange(c.Get(), 0, c.Options.Count - 1); c.Set(1); Assert.Equal(1, c.Get()); }
        card.Rows.OfType<FeatureRow.Entry>().First(r => r.Id.StartsWith("entry.")).Buttons[0].Press();
        Assert.Empty(rig.It.Schedule.Entries);
        var rules = card.Rows.OfType<FeatureRow.Edit>().Single();
        rules.Save("od: Anna\n! temat: faktura\nbank.pl\n\nod: Anna");
        Assert.Equal([("Anna", false, false), ("faktura", true, true), ("bank.pl", false, false)], rig.It.Settings.Rules.Select(r => (r.Text, r.IsWord, r.IsUrgent)));
        rules.Save(rules.Get()); Assert.Equal(3, rig.It.Settings.Rules.Count);
    }
}
