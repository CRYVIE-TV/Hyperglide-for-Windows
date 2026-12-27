using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Tests;

public sealed class InitiativeWordsTests
{
    private static readonly DateTimeOffset Now = InitiativeRig.At(3, 4, 10); // Wednesday.
    private static ScheduleWish? Of(string text, DateTimeOffset? now = null) => ScheduleWords.Of(text, now ?? Now, InitiativeRig.Warsaw);
    private static string Local(DateTimeOffset at) => Clock.Local(at, InitiativeRig.Warsaw).ToString("yyyy-MM-dd HH:mm");

    [Theory]
    [InlineData("przypomnij mi jutro o 9 o spotkaniu", "2026-03-05 09:00", "o spotkaniu")]
    [InlineData("Przypomnij mi jutro o 9 o spotkaniu.", "2026-03-05 09:00", "o spotkaniu")]
    [InlineData("Jarvis, przypomnij mi o spotkaniu jutro o 9:30", "2026-03-05 09:30", "o spotkaniu")]
    [InlineData("Przypomnij mi jutro o dziewiątej trzydzieści, żeby zadzwonić do mamy", "2026-03-05 09:30", "zadzwonić do mamy")]
    [InlineData("przypomnij mi za 20 minut, żeby wyjąć pranie", "2026-03-04 10:20", "wyjąć pranie")]
    [InlineData("przypomnij mi za godzinę o obiedzie", "2026-03-04 11:00", "o obiedzie")]
    [InlineData("przypomnij mi za pół godziny że mam lekarza", "2026-03-04 10:30", "mam lekarza")]
    [InlineData("przypomnij mi za półtorej godziny o praniu", "2026-03-04 11:30", "o praniu")]
    [InlineData("przypomnij mi w piątek o wpół do ósmej wieczorem o kinie", "2026-03-06 19:30", "o kinie")]
    [InlineData("przypomnij mi o kwadrans po ósmej wieczorem o lekach", "2026-03-04 20:15", "o lekach")]
    [InlineData("przypomnij mi za kwadrans dwunasta o obiedzie", "2026-03-04 11:45", "o obiedzie")]
    [InlineData("przypomnij mi 15 marca o 12 o urodzinach Ani", "2026-03-15 12:00", "o urodzinach Ani")]
    [InlineData("przypomnij mi 2 stycznia o 12 o przeglądzie", "2027-01-02 12:00", "o przeglądzie")]
    [InlineData("przypomnij mi na 5 marca na 8 o wizycie", "2026-03-05 08:00", "o wizycie")]
    [InlineData("przypomnij mi 5.04.2026 o 7 o locie", "2026-04-05 07:00", "o locie")]
    [InlineData("przypomnij mi jutro o rachunku", "2026-03-05 09:00", "o rachunku")]
    [InlineData("przypomnij mi jutro wieczorem o rachunku", "2026-03-05 19:00", "o rachunku")]
    [InlineData("przypomnij mi o 9 o tabletce", "2026-03-05 09:00", "o tabletce")]
    [InlineData("przypomnij mi o 17 o tabletce", "2026-03-04 17:00", "o tabletce")]
    [InlineData("jutro o 9 przypomnij mi o spotkaniu", "2026-03-05 09:00", "o spotkaniu")]
    [InlineData("ustaw przypomnienie na jutro na 9: kupić mleko", "2026-03-05 09:00", "kupić mleko")]
    [InlineData("przypomnij mi jutro o 9 o spotkaniu o 10", "2026-03-05 09:00", "o spotkaniu o 10")]
    [InlineData("przypomnij mi w niedzielę o 10 o obiedzie u mamy", "2026-03-08 10:00", "o obiedzie u mamy")]
    [InlineData("remind me tomorrow at 9 about the meeting", "2026-03-05 09:00", "the meeting")]
    [InlineData("Remind me to call mom at 5:30 pm", "2026-03-04 17:30", "call mom")]
    [InlineData("remind me in 20 minutes to check the oven", "2026-03-04 10:20", "check the oven")]
    [InlineData("could you remind me on Friday at half past seven in the evening about the film?", "2026-03-06 19:30", "the film")]
    [InlineData("remind me at quarter to nine pm about the pills", null, null)]
    [InlineData("remind me tonight at 8 to lock the door", "2026-03-04 20:00", "lock the door")]
    [InlineData("remind me on March 15th at noon about the race", "2026-03-15 12:00", "the race")]
    [InlineData("set a reminder for tomorrow at 9 am to pay the rent", "2026-03-05 09:00", "pay the rent")]
    [InlineData("remind me in 3 days at 9 about the parcel", "2026-03-07 09:00", "the parcel")]
    public void AReminderIsReadInBothLanguages(string text, string? at, string? about)
    {
        var wish = Of(text);
        if (at is null) { Assert.Null(wish); return; }
        var add = Assert.IsType<ScheduleWish.Add>(wish);
        Assert.False(add.IsWork);
        Assert.Equal(at, Local(add.When.Once!.Value));
        Assert.Equal(about, add.Text);
    }

    /// <summary>The assistant reads these, and asks. One reminder tomorrow would be wrong.</summary>
    [Theory]
    [InlineData("przypominaj mi o podlewaniu kwiatów co drugi dzień o 8"), InlineData("przypominaj mi o czynszu co miesiąc o 9"), InlineData("przypominaj mi o śmieciach co tydzień o 9"), InlineData("przypominaj mi o lekach dwa razy dziennie o 8")]
    [InlineData("przypomnij mi o leku co 8 godzin o 6"), InlineData("przypomnij mi o wizycie w przyszłym tygodniu o 9"), InlineData("przypomnij mi o urlopie w przyszłym miesiącu o 9"), InlineData("przypomnij mi o praniu w weekend o 10")]
    [InlineData("przypomnij mi o czynszu piętnastego o 9"), InlineData("przypomnij mi o czynszu dwudziestego piątego o 9"), InlineData("przypomnij mi o czynszu 15-go o 9"), InlineData("przypomnij mi o prezentach w Wigilię o 18"), InlineData("przypomnij mi o przeglądzie w listopadzie o 9")]
    [InlineData("remind me to pay the rent monthly at 9"), InlineData("remind me to call Bob next week at 9"), InlineData("remind me to pay the rent on the 15th at 9"), InlineData("remind me to pay the rent on the fifteenth at 9"), InlineData("remind me to call mom this weekend at 10")]
    [InlineData("remind me to call Bob on Christmas Eve at 5 pm"), InlineData("remind me to vote in November at 9 am"), InlineData("remind me to take the pills twice a day at 8"), InlineData("remind me to water the plants every other day at 8")]
    public void DaysItCantReadAreLeftToTheAssistant(string text) => Assert.Null(Of(text));

    [Theory]
    [InlineData("remind me to call Ann after lunch at 2 pm", "2026-03-04 14:00", "call Ann after lunch")]
    [InlineData("remind me to ask whether Bob may come in at 5 pm", "2026-03-04 17:00", null)]
    [InlineData("remind me to book the second room at 3 pm", "2026-03-04 15:00", "book the second room")]
    [InlineData("przypomnij mi o kupnie drugiego biletu o 15", "2026-03-04 15:00", "o kupnie drugiego biletu")]
    [InlineData("przypomnij mi o świetnym filmie o 20", "2026-03-04 20:00", "o świetnym filmie")]
    [InlineData("przypomnij mi o rocznicy Ani o 17", "2026-03-04 17:00", "o rocznicy Ani")]
    public void WordsThatOnlyLookLikeDaysDontStandInTheWay(string text, string at, string? about)
    {
        var add = Assert.IsType<ScheduleWish.Add>(Of(text));
        Assert.Equal(at, Local(add.When.Once!.Value));
        if (about is not null) Assert.Equal(about, add.Text);
    }

    [Theory]
    [InlineData("codziennie o 18 sprawdź miejsce na dysku", "18:00", 7, "sprawdź miejsce na dysku", true)]
    [InlineData("sprawdź miejsce na dysku codziennie o 18", "18:00", 7, "sprawdź miejsce na dysku", true)]
    [InlineData("podsumuj notatki w dni robocze o 17:45", "17:45", 5, "podsumuj notatki", true)]
    [InlineData("w dni robocze o 8:15 otwórz pocztę", "08:15", 5, "otwórz pocztę", true)]
    [InlineData("w każdy poniedziałek i czwartek o 8 przygotuj listę zadań", "08:00", 2, "przygotuj listę zadań", true)]
    [InlineData("co wieczór o 9 przypomnij mi o lekach", "21:00", 7, "o lekach", false)]
    [InlineData("przypominaj mi codziennie o 20 o lekach", "20:00", 7, "o lekach", false)]
    [InlineData("przypominaj mi o lekach co poniedziałek o 7", "07:00", 1, "o lekach", false)]
    [InlineData("remind me every Monday at 8 to take out the trash", "08:00", 1, "take out the trash", false)]
    [InlineData("every day at 6 pm check disk space", "18:00", 7, "check disk space", true)]
    [InlineData("check the disk space every weekday at 18:00", "18:00", 5, "check the disk space", true)]
    [InlineData("remind me on Mondays and Fridays at 7:30 am about the bins", "07:30", 2, "the bins", false)]
    public void WhatRepeatsIsRead(string text, string time, int days, string about, bool isWork)
    {
        var add = Assert.IsType<ScheduleWish.Add>(Of(text));
        Assert.Equal((time, days, about, isWork), (add.When.Time.ToString("HH:mm"), add.When.Days.Count, add.Text, add.IsWork));
        Assert.Null(add.When.Once);
    }
    [Fact] public void WorkOnceAndEveryMonthAreRead()
    {
        var once = Assert.IsType<ScheduleWish.Add>(Of("jutro o 9 sprawdź pocztę"));
        Assert.True(once.IsWork); Assert.Equal("2026-03-05 09:00", Local(once.When.Once!.Value));
        Assert.True(Assert.IsType<ScheduleWish.Add>(Of("zaplanuj na jutro o 9: podsumuj notatki")).IsWork);
        Assert.Equal(5, Assert.IsType<ScheduleWish.Add>(Of("przypomnij mi co miesiąc 5 o 9:00 o czynszu")).When.DayOfMonth);
        Assert.Equal(5, Assert.IsType<ScheduleWish.Add>(Of("remind me every month on the 5th at 9 about the rent")).When.DayOfMonth);
        Assert.True(Assert.IsType<ScheduleWish.Add>(Of("przypomnij mi dzisiaj o 9 o spotkaniu")).When.IsPast);
    }

    [Theory]
    [InlineData("przypomnij mi, jak nazywał się ten aktor")]
    [InlineData("przypomnij mi, o czym rozmawialiśmy wczoraj o 9")]
    [InlineData("przypomnij mi jutro o 9")]
    [InlineData("przypomnij mi o spotkaniu")]
    [InlineData("przypomnij mi jutro o 2 spotkaniach")]
    [InlineData("przypomnij mi jutro o trzeciej wojnie światowej")]
    [InlineData("przypomnij mi jutro o spotkaniu o 15")]
    [InlineData("przypomnij mi o jutrzejszym spotkaniu o 9")]
    [InlineData("nie przypominaj mi jutro o 9")]
    [InlineData("napisz do Ani: przypomnij mi jutro o 9 o spotkaniu")]
    [InlineData("napisz do Ani, że będę jutro o 9")]
    [InlineData("napisz do Ani, że biegam codziennie o 18")]
    [InlineData("jutro o 9 mam spotkanie")]
    [InlineData("jutro o 9 do dentysty")]
    [InlineData("codziennie o 18 jem kolację")]
    [InlineData("sprawdź pogodę jutro o 9")]
    [InlineData("sprawdź, czy pociąg jedzie codziennie o 18")]
    [InlineData("dodaj do kalendarza spotkanie jutro o 9")]
    [InlineData("jutro sprawdź pocztę")]
    [InlineData("przypomnij mi jutro o 9 o spotkaniu i otwórz kalendarz")]
    [InlineData("Przypomnij mi jutro o 9 o spotkaniu. Teraz otwórz Spotify")]
    [InlineData("zadzwoń do mnie jutro o 9")]
    [InlineData("jutro o 9 zadzwoń do mnie")]
    [InlineData("codziennie o 9 sprawdź pocztę i zadzwoń do mnie")]
    [InlineData("zaplanuj połączenie jutro o 9")]
    [InlineData("zaplanuj spotkanie z Anną jutro o 9")]
    [InlineData("przypomnij mi w niedziele o 10 o obiedzie")]
    [InlineData("przypomnij mi o 25 o spotkaniu")]
    [InlineData("przypomnij mi 31 lutego o 9 o spotkaniu")]
    [InlineData("przypomnij mi co drugi poniedziałek o 9 o śmieciach")]
    [InlineData("call me tomorrow at 9")]
    [InlineData("tomorrow at 9 call me")]
    [InlineData("remind me what I said yesterday at 9")]
    [InlineData("remind me how to open the door at 9")]
    [InlineData("remind me tomorrow")]
    [InlineData("I have a meeting tomorrow at 9")]
    [InlineData("write to Sam that I run every day at 18:00")]
    [InlineData("find a flight tomorrow at 9")]
    [InlineData("tell Bob to remind me tomorrow at 9 about the car")]
    [InlineData("don't remind me tomorrow at 9")]
    [InlineData("otwórz Spotify")]
    [InlineData("usuń plik 3")]
    [InlineData("usuń wpis 3")]
    [InlineData("usuń wszystkie wiadomości")]
    [InlineData("co mam dzisiaj w planie")]
    [InlineData("")]
    public void OrdinarySentencesAreNotTaken(string text)
    {
        Assert.Null(Of(text));
        Assert.Null(SettingWords.Of(text, Now, InitiativeRig.Warsaw));
    }

    [Theory]
    [InlineData("pokaż harmonogram")] [InlineData("Jakie mam przypomnienia?")] [InlineData("co masz zaplanowane")] [InlineData("show my reminders")] [InlineData("What reminders do I have?")]
    public void TheListIsAskedFor(string text) => Assert.IsType<ScheduleWish.List>(Of(text));
    [Fact] public void RemovingIsRead()
    {
        Assert.Equal(new ScheduleWish.RemoveNumber(2), Of("usuń przypomnienie 2"));
        Assert.Equal(new ScheduleWish.RemoveNumber(3), Of("remove entry number 3 from the schedule"));
        Assert.Equal(new ScheduleWish.RemoveNamed("spotkaniu", null), Of("usuń przypomnienie o spotkaniu"));
        Assert.Equal(new ScheduleWish.RemoveNamed("the meeting", null), Of("cancel the reminder about the meeting"));
        Assert.Equal("lekach", Assert.IsType<ScheduleWish.RemoveNamed>(Of("nie przypominaj mi już o lekach")).Words);
        Assert.Equal(new TimeOnly(9, 0), Assert.IsType<ScheduleWish.RemoveNamed>(Of("usuń przypomnienie o 9")).At!.Time);
        Assert.IsType<ScheduleWish.RemoveAll>(Of("usuń wszystkie przypomnienia"));
        Assert.IsType<ScheduleWish.RemoveAll>(Of("clear the schedule"));
        Assert.IsType<ScheduleWish.RemoveLast>(Of("usuń ostatnie przypomnienie"));
    }

    [Theory]
    [InlineData("zwiększ dzienny limit AI do 500", 500)] [InlineData("Jarvis, ustaw limit AI na 1000 odpowiedzi dziennie.", 1000)] [InlineData("zwiększ dzienny limit AI do pięciuset", 500)] [InlineData("raise the daily AI limit to 500", 500)]
    [InlineData("set my daily limit for AI to 1,000 answers", 1000)] [InlineData("wyłącz limit AI", 0)] [InlineData("turn off the AI limit", 0)]
    public void TheLimitIsSetByWords(string text, int answers) => Assert.Equal(new SettingWish.Limit(answers), SettingWords.Of(text, Now, InitiativeRig.Warsaw));
    [Fact] public void OtherSettingsAreRead()
    {
        SettingWish? S(string text) => SettingWords.Of(text, Now, InitiativeRig.Warsaw);
        foreach (var asks in new[] { "ile AI dziś zużyłeś", "Ile dzisiaj zużyliśmy AI?", "how much AI have you used today", "How much AI have I used today?", "jakie jest dzisiejsze zużycie AI", "what's the daily AI limit" }) Assert.Equal(new SettingWish.Usage(false), S(asks));
        Assert.Equal(new SettingWish.Usage(true), S("ile AI wczoraj zużyłeś"));
        Assert.Equal(new SettingWish.LimitToday(500), S("zwiększ limit AI na dziś do 500"));
        Assert.Equal(new SettingWish.MoreToday(100), S("zwiększ dzisiaj limit AI o 100"));
        Assert.Equal(new SettingWish.MoreToday(100), S("allow 100 more AI answers today"));
        Assert.Equal(new SettingWish.More(100), S("zwiększ limit AI o 100"));
        Assert.Equal(new SettingWish.Report(true, new(7, 30)), S("raport poranny o 7:30"));
        Assert.Equal(new SettingWish.Report(true, new(7, 0)), S("ustaw raport poranny na 7"));
        Assert.Equal(new SettingWish.Report(true, new(7, 30)), S("set the morning report to 7:30"));
        Assert.Equal(new SettingWish.Report(false, null), S("wyłącz raport poranny"));
        Assert.IsType<SettingWish.ReportNow>(S("pokaż raport poranny"));
        Assert.Equal(new SettingWish.Night(23, 7), S("ustaw ciszę nocną od 23 do 7"));
        foreach (var no in new[] { "zwiększ dzienny limit do 500", "zwiększ dzienny limit karty do 500", "ile dziś zużyłeś prądu", "ile zużyłem dziś wody", "raise the daily limit to 500", "napisz raport poranny dla szefa", "wyłącz limit czasu", "ile dziś zużyłeś", "powiadom mnie o wyniku", "notify me about the result" }) Assert.Null(S(no));
    }

    [Theory]
    [InlineData("powiadamiaj mnie o mailach od Anny", "Anny", false, false)] [InlineData("powiadamiaj mnie pilnie o mailach od szefa", "szefa", false, true)] [InlineData("notify me about emails from Anna Nowak", "Anna Nowak", false, false)]
    [InlineData("powiadamiaj mnie o mailach ze słowem Faktura, także w nocy", "Faktura", true, true)] [InlineData("notify me about mail from boss@firm.com also at night", "boss@firm.com", false, true)]
    public void MailRulesAreRead(string text, string words, bool isWord, bool isUrgent)
    {
        var rule = Assert.IsType<SettingWish.AddRule>(SettingWords.Of(text, Now, InitiativeRig.Warsaw)).Rule;
        Assert.Equal((words, isWord, isUrgent), (rule.Text, rule.IsWord, rule.IsUrgent));
    }
    [Fact] public void ARuleIsDroppedInOtherWords() => Assert.True(Assert.IsType<SettingWish.DropRule>(SettingWords.Of("nie powiadamiaj mnie już o mailach od Anny", Now, InitiativeRig.Warsaw)).Rule.IsSame(MailRule.Of("Anna", false, false)!));

    [Fact] public void TimesHoldAcrossTheChangeOfClocks()
    {
        // 29 March 2026: 2:00 becomes 3:00. 25 October: 3:00 becomes 2:00.
        var night = new When { Days = When.EveryDay, Time = new(2, 30) };
        Assert.Equal(InitiativeRig.At(3, 29, 3, 30).ToUniversalTime(), night.Next(InitiativeRig.At(3, 28, 12), null, InitiativeRig.Warsaw)!.Value.ToUniversalTime());
        var first = night.Next(InitiativeRig.At(10, 24, 12), null, InitiativeRig.Warsaw)!.Value;
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), first.ToUniversalTime());
        Assert.Equal(new DateOnly(2026, 10, 26), Clock.Day(night.Next(first, new(2026, 10, 25), InitiativeRig.Warsaw)!.Value, InitiativeRig.Warsaw));
        var add = Assert.IsType<ScheduleWish.Add>(Of("przypomnij mi jutro o 9 o zegarze", InitiativeRig.At(3, 28, 20)));
        Assert.Equal(TimeSpan.FromHours(12), add.When.Once!.Value - InitiativeRig.At(3, 28, 20));
        var month = new When { DayOfMonth = 31, Time = new(9, 0) };
        Assert.Equal(new DateOnly(2026, 4, 30), Clock.Day(month.Next(InitiativeRig.At(4, 1, 0), null, InitiativeRig.Warsaw)!.Value, InitiativeRig.Warsaw));
    }
}
