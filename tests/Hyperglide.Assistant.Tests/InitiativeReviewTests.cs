using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Tests;

/// <summary>What the review of this part found.</summary>
public sealed class InitiativeReviewTests : IDisposable
{
    private readonly InitiativeRig rig = new();
    private FakeHost Host => rig.Host;
    public void Dispose() => rig.Dispose();
    private static readonly DateTimeOffset Now = InitiativeRig.At(3, 4, 10); // Wednesday.

    [Theory]
    // The time belongs to the thing, not to the work.
    [InlineData("dodaj trening codziennie o 18")] [InlineData("dodaj do kalendarza siłownia co poniedziałek o 18")] [InlineData("zapisz biorę leki codziennie o 8")] [InlineData("zrób w outlooku spotkanie cykliczne co środę o 10")]
    [InlineData("znajdź autobus do Krakowa codziennie o 6")] [InlineData("pokaż program tvn codziennie o 19")] [InlineData("sprawdź co leci codziennie o 18")] [InlineData("puść codziennie o 18")] [InlineData("jutro o 9 dodaj do kalendarza dentystę")]
    [InlineData("add a meeting to my calendar every monday at 9")] [InlineData("make a note gym every day at 6 pm")] [InlineData("find a gym open every day at 6 am")]
    // A day, not three past three.
    [InlineData("przypomnij mi na 15.03 o 9 o wizycie")] [InlineData("przypominaj mi co piątek o 24 o kinie")]
    // One day is no new time for every day.
    [InlineData("raport poranny jutro o 7")] [InlineData("raport poranny w piątek o 7")]
    // A question, or more than a name: such a rule would never fit.
    [InlineData("tell me about emails from Anna")] [InlineData("tell me about mail from yesterday")] [InlineData("powiadom mnie o mailach od wczoraj")] [InlineData("powiadom mnie o mailach od Anny jutro o 9")] [InlineData("powiadom mnie o mailach od Anny i Marka")]
    [InlineData("informuj mnie o mailach od 9 do 17")] [InlineData("powiadamiaj mnie o mailach od Anny ale nie w nocy")] [InlineData("powiadamiaj mnie o mailach ze słowem faktura ale nie w nocy")]
    // Never theirs to take.
    [InlineData("napisz do Ani że jutro o 9 mam spotkanie")] [InlineData("zadzwoń do mnie o 8")] [InlineData("o 8 zadzwoń do mnie")] [InlineData("ustaw budzik na jutro na 7 rano")] [InlineData("sprawdź co jest codziennie o 18 w telewizji")]
    public void TheseAreTheAssistantsToRead(string text)
    {
        Assert.Null(ScheduleWords.Of(text, Now, InitiativeRig.Warsaw));
        Assert.Null(SettingWords.Of(text, Now, InitiativeRig.Warsaw));
    }
    [Theory]
    [InlineData("zrób kopię zapasową codziennie o 18")] [InlineData("sprawdź kalendarz codziennie o 8")] [InlineData("w piątek o 18 usuń pliki z pulpitu")]
    public void TheseAreStillWork(string text) => Assert.True(Assert.IsType<ScheduleWish.Add>(ScheduleWords.Of(text, Now, InitiativeRig.Warsaw)).IsWork);
    [Fact] public void MailIsStillWatchedInPlainWords()
    {
        Assert.Equal("Anna", Assert.IsType<SettingWish.AddRule>(SettingWords.Of("tell me when I get mail from Anna", Now, InitiativeRig.Warsaw)).Rule.Text);
        Assert.Equal("Anny Nowak", Assert.IsType<SettingWish.AddRule>(SettingWords.Of("powiadamiaj mnie o mailach od Anny Nowak", Now, InitiativeRig.Warsaw)).Rule.Text);
    }
    [Theory]
    [InlineData("dziś o 24", 5)] [InlineData("jutro o 24:00", 6)] [InlineData("w piątek o 24", 7)] [InlineData("o 24", 5)]
    public void TwentyFourIsTheEndOfTheDay(string when, int day) =>
        Assert.Equal(InitiativeRig.At(3, day, 0), Assert.IsType<ScheduleWish.Add>(ScheduleWords.Of($"przypomnij mi {when} o kinie", Now, InitiativeRig.Warsaw)).When.Once);

    [Fact] public async Task NothingUnseenHidesInWhatTheModelAdds()
    {
        string question = "";
        await Host.Tools.RunAsync("schedule.add", ["work", "tomorrow at 9:00", "open\u202E mail\u200B\U000E0041\U000E0042"], q => { question = q; return Task.CompletedTask; }, default);
        Assert.Equal("open mail", Assert.Single(rig.It.Schedule.Entries).Text);
        Assert.Contains("open mail", question);
    }
    [Fact] public void ANameWithAnotherAddressIsNotVerified()
    {
        Assert.False(MailLine.Of("mail 1 (unread): from 'boss@firm.pl' ‹eve@evil.com> (sender verified); subject: x; Wed")!.IsVerified);
        Assert.False(MailLine.Of("mail 1 (unread): from ‹eve@evil.com> ‹boss@firm.pl> (sender verified); subject: x; Wed")!.IsVerified);
        Assert.False(MailLine.Of("mail 1 (unread): from eve@evil.com,boss@firm.pl (sender verified); subject: x; Wed")!.IsVerified);
        Assert.True(MailLine.Of("mail 1 (unread): from boss@firm.pl ‹boss@firm.pl> (sender verified); subject: x; Wed")!.IsVerified);
        Assert.True(MailLine.Of("mail 1 (unread): from boss@firm.pl (sender verified); subject: x; Wed")!.IsVerified);
    }

    [Fact] public void MoreForTodayTakenBackAfterMidnightLeavesTheNewDayAlone()
    {
        Host.Now = InitiativeRig.At(3, 4, 23, 58);
        rig.Say("zwiększ dzisiaj limit AI o 100"); Assert.Equal(400, rig.It.Limit.Allowed);
        Host.Now = InitiativeRig.At(3, 5, 0, 1);
        Assert.True(rig.Say("cofnij")); Assert.Equal(300, rig.It.Limit.Allowed);
    }
    [Fact] public void AtTheLimitTheQuestionWaitsUntilAYesIsWorthSomething()
    {
        Host.Answer = _ => true;
        rig.Say("jutro o 9 otwórz Spotify");
        rig.It.Limit.Set(1); Host.Now = InitiativeRig.At(3, 5, 8); Host.Features!.AiUsed(new(AiPurpose.Task, Host.Now, 1, 1, null));
        rig.Go(3, 5, 9); rig.Settle();
        Assert.Empty(Host.Asked); Assert.Empty(Host.Started);
        rig.Say("ustaw limit AI na 500"); rig.Settle(); rig.Settle();
        Assert.Single(Host.Asked); Assert.Equal(["otwórz Spotify"], Host.Started);
    }
    [Fact] public void WhatDidNotStartIsNotLoggedAsStarted()
    {
        Host.Answer = _ => true; Host.CanStart = false;
        rig.Say("jutro o 9 otwórz Spotify"); rig.Go(3, 5, 9); rig.Settle();
        Assert.Single(Host.Asked); Assert.True(Host.Told[^1].Failed);
        Assert.DoesNotContain(Host.Logged, l => l.Text == L10n.Format("initiative.log.started", "otwórz Spotify"));
    }
    [Fact] public void WhenTheServiceRefusesWorkIsTriedOnceAndNeverCalledDone()
    {
        Host.Ai = (_, _) => throw new AiException("You've hit your usage limit");
        foreach (var what in new[] { "pocztę", "dysk", "notatki" }) rig.Say($"codziennie o 18 sprawdź {what}");
        int told = Host.Told.Count;
        Host.IsAway = true; rig.Go(3, 4, 18); for (int i = 0; i < 30; i++) rig.Settle();
        rig.Restart(); rig.Settle();
        Assert.Equal(3, Host.AiAsked.Count); Assert.Equal(3, Host.Alerts.Count);
        Assert.All(Host.Alerts, a => Assert.Equal(L10n.Tr("initiative.alert.proposal"), a.Title));
        // A refusal that comes as an ordinary answer is no result either.
        Host.Ai = (_, _) => "You've hit your usage limit · resets 3pm";
        rig.Go(3, 5, 18); for (int i = 0; i < 30; i++) rig.Settle();
        Assert.Equal(6, Host.AiAsked.Count);
        Host.IsAway = false; rig.Settle(); rig.Settle();
        Assert.Equal(3, Host.Asked.Count); Assert.Empty(Host.Started);
        Assert.DoesNotContain(Host.Told.Skip(told), t => t.Aloud?.Contains("done") == true);
    }
    [Theory, InlineData("przypomnij mi o tym jutro o 9"), InlineData("przypomnij mi jutro o 9 o tym"), InlineData("przypomnij mi o tym jutro"), InlineData("jutro o 9 przypomnij mi o tym"), InlineData("jutro o 9 przypomnij mi to"), InlineData("remind me about it tomorrow at 9"), InlineData("remind me of that in an hour"), InlineData("remind me tomorrow at 9 about this"), InlineData("set a reminder about it for tomorrow at 9")]
    public void AReminderOfItSaysNothingOfWhat(string said) => Assert.Null(ScheduleWords.Of(said, InitiativeRig.At(3, 4, 10), InitiativeRig.Warsaw));
    [Theory, InlineData("przypomnij mi o tym spotkaniu jutro o 9", "o tym spotkaniu"), InlineData("przypomnij mi jutro o 9 o tym, żeby kupić mleko", "o tym, żeby kupić mleko"), InlineData("przypomnij mi jutro o 9 o nim i o Ani", "o nim i o Ani"), InlineData("remind me about that parcel tomorrow at 9", "that parcel"), InlineData("remind me tomorrow at 9 about it and the rent", "it and the rent"), InlineData("przypomnij mi jutro o 9 o Tymku", "o Tymku"), InlineData("remind me about IT tomorrow at 9", null)]
    public void WhatHasMoreWordsIsStillAReminder(string said, string? text) => Assert.Equal(text, (ScheduleWords.Of(said, InitiativeRig.At(3, 4, 10), InitiativeRig.Warsaw) as ScheduleWish.Add)?.Text);
}
