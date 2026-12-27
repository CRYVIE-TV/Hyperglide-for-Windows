namespace Hyperglide.Phone.Tests;

public sealed class NoticeTests
{
    private const string Discord = "com.squirrel.Discord.Discord";
    private sealed class Rig
    {
        public DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
        public bool Quiet, Away, Front;
        public readonly AppSettings Settings = new(null) { ReadNotifications = true, WatchedApps = [new(Discord, "Discord")] };
        public readonly List<IReadOnlyList<NoticeGroup>> Told = [];
        public readonly List<Alert> Raised = [];
        public readonly List<Notice> Shown = [];
        public readonly NoticeCenter Center;
        private uint id;
        public Rig()
        {
            Center = new(Settings, new() { Now = () => Now, MustBeQuiet = () => Quiet, IsAway = () => Away, IsInFront = _ => Front, Announce = Told.Add, Raise = Raised.Add });
            Center.Take([]);
        }
        public void Come(string title, string body = "secret words", string app = Discord) { Shown.Add(new(++id, app, title, body, Now)); Center.Take([.. Shown]); }
        public void Pass(double seconds) { Now += TimeSpan.FromSeconds(seconds); Center.Take([.. Shown]); Center.Tick(); }
        public NoticeRequest Ask(string text) { var r = NoticeRequest.Of(text)!; Assert.True(Center.Understands(r), text); return r; }
    }

    [Fact] public void ASeriesIsToldOnceAndOnlyPrivateMessages()
    {
        var r = new Rig();
        r.Come("Ala"); r.Pass(3); r.Come("Bartek"); r.Come("Ala"); r.Come("Celina (#general, Our server)"); r.Come("Dawid", app: "other");
        r.Pass(3); Assert.Empty(r.Told);
        r.Pass(3); var group = Assert.Single(Assert.Single(r.Told));
        Assert.Equal((3, "Ala|Bartek"), (group.Notices.Count, string.Join("|", group.Senders)));
        r.Pass(60); Assert.Single(r.Told);
        r.Settings.WatchedApps = [new(Discord, "Discord", All: true)];
        r.Come("Celina (#general, Our (small) server)"); r.Pass(5);
        Assert.Equal(["Celina"], r.Told[1][0].Senders);
    }

    [Fact] public void DiscordsInvisibleMarksDoNotHideAChannel()
    {
        const string title = "\u2068Celina X\u2069 (\u2068#📍・general-chat\u2069, \u2068Our (small) server\u2069)";
        Assert.True(NoticeCenter.IsInChannel(title)); Assert.Equal("Celina X", NoticeCenter.Sender(new(1, Discord, title, "", default)));
        Assert.False(NoticeCenter.IsInChannel("\u2068Ala\u2069 (\u2068Holidays\u2069)")); // A group of friends.
    }

    [Fact] public void WhatWasThereBeforeIsOldAndNothingIsTakenWhileOff()
    {
        var r = new Rig();
        r.Center.Clear(); r.Come("Ala"); r.Pass(10); Assert.Empty(r.Told);
        r.Settings.ReadNotifications = false; r.Come("Ala"); r.Pass(10); Assert.Empty(r.Told);
        Assert.False(r.Center.Understands(NoticeRequest.Of("co mnie ominęło")!));
    }

    [Fact] public void HeWaitsWhileItWouldDisturb()
    {
        var r = new Rig { Quiet = true };
        r.Come("Ala"); r.Pass(100); r.Come("Ala"); r.Pass(100); Assert.Empty(r.Told);
        r.Quiet = false; r.Away = true; r.Pass(5); Assert.Empty(r.Told);
        r.Away = false; r.Pass(5); Assert.Equal(2, r.Told[0][0].Notices.Count);
        r.Front = true; r.Come("Ala"); r.Pass(10); r.Front = false; r.Pass(10); Assert.Single(r.Told); // Discord itself was in front.
        Assert.Equal(3, r.Center.Give(r.Ask("what did I miss?"))[0].Notices.Count);
        Assert.Empty(r.Center.Give(r.Ask("co mnie ominęło")));
        Assert.Equal(3, r.Center.Give(r.Ask("przeczytaj"))[0].Notices.Count); // Right after.
        r.Pass(300); Assert.False(r.Center.Understands(NoticeRequest.Of("przeczytaj")!));
        r.Pass(3600); Assert.Empty(r.Center.Give(r.Ask("przeczytaj powiadomienia"))); // Forgotten.
    }

    [Fact] public void MutedForAWhile()
    {
        var r = new Rig();
        r.Come("Ala");
        Assert.Equal(r.Now.AddMinutes(30), r.Center.Mute(r.Ask("wycisz Discorda na pół godziny")).Until);
        r.Pass(10); r.Come("Ala"); r.Pass(10); Assert.Empty(r.Told);
        r.Pass(1800); r.Come("Ala"); r.Pass(5); Assert.Single(r.Told[0][0].Notices);
        r.Center.Mute(r.Ask("mute discord")); r.Center.Unmute(r.Ask("odcisz discorda")); r.Come("Ala"); r.Pass(5); Assert.Equal(2, r.Told.Count);
    }

    [Fact] public void ThePhoneGetsNoWordsAndNoNameUnlessWanted()
    {
        var r = new Rig { Away = true };
        r.Come("Ala"); Assert.Empty(r.Raised);
        r.Settings.WatchedApps = [new(Discord, "Discord", Phone: true)];
        r.Come("Ala"); r.Settings.SayNoticeSender = true; r.Come("Ala");
        Assert.All(r.Raised, a => { Assert.Equal(AlertWay.Notify, a.Way); Assert.DoesNotContain("secret", a.ToString()); Assert.DoesNotContain("Ala", a.Spoken); });
        Assert.Equal(["Discord", "Discord: Ala"], r.Raised.Select(a => a.Body));
        Assert.True(r.Raised[1].StillMatters()); r.Center.Give(r.Ask("co mnie ominęło")); Assert.False(r.Raised[1].StillMatters());
    }

    [Fact] public void OnlyWhatIsWantedIsWritten()
    {
        NoticeGroup g = new(new(Discord, "Discord"), [new(1, Discord, "Ala", "secret\nwords", default), new(2, Discord, "Bo", new string('x', 900), default)]);
        var count = NoticeText.Written([g], NoticeDetail.Count); Assert.Contains("2", count); Assert.DoesNotContain("Ala", count);
        var sender = NoticeText.Written([g], NoticeDetail.Sender); Assert.Contains("Ala, Bo", sender); Assert.DoesNotContain("secret", sender);
        var text = NoticeText.Written([g], NoticeDetail.Text); Assert.Contains("Ala: secret words", text); Assert.True(text.Length < 400);
        Assert.Equal("You have two new messages on Discord, sir.", NoticeText.Spoken([g], false));
        Assert.Equal("You have two new messages on Discord from Ala and Bo, sir.", NoticeText.Spoken([g], true));
        Assert.DoesNotContain("secret", g.Notices[0].ToString());
    }

    [Theory]
    [InlineData("Co mnie ominęło?", NoticeWish.List, ""), InlineData("co mnie ominęło na Discordzie", NoticeWish.List, "Discordzie"), InlineData("czy mam nowe wiadomości na Discordzie?", NoticeWish.List, "Discordzie"), InlineData("jakie mam powiadomienia", NoticeWish.List, "")]
    [InlineData("Jarvis, przeczytaj mi powiadomienia", NoticeWish.Read, ""), InlineData("read my messages on Discord", NoticeWish.Read, "Discord"), InlineData("mute notifications for 2 hours", NoticeWish.Mute, ""), InlineData("włącz z powrotem powiadomienia", NoticeWish.Unmute, "")]
    public void Understood(string text, NoticeWish wish, string app) { var r = NoticeRequest.Of(text)!; Assert.Equal((wish, app), (r.Wish, r.App)); Assert.True(r.Names("Discord")); }

    [Theory]
    [InlineData("czy mam nowe wiadomości"), InlineData("przeczytaj wiadomości od Ani i odpisz"), InlineData("przeczytaj ten artykuł"), InlineData("wycisz Discorda do jutra"), InlineData("co mnie ominęło w pracy wczoraj wieczorem"), InlineData("napisz do Ani, co mnie ominęło")]
    public void LeftToTheAssistant(string text) => Assert.Null(NoticeRequest.Of(text));

    [Fact] public void AnotherAppIsNotMeant()
    {
        var r = new Rig();
        Assert.False(r.Center.Understands(NoticeRequest.Of("wycisz Spotify")!)); Assert.False(r.Center.Understands(NoticeRequest.Of("wycisz mikrofon")!)); Assert.False(r.Center.Understands(NoticeRequest.Of("przeczytaj to")!));
    }
}
