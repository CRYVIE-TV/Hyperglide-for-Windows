namespace Hyperglide.Phone.Tests;

public sealed class PlannedCallTests
{
    // A Thursday, 15:00 in Warsaw.
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 15, 0, 0, TimeSpan.FromHours(1));
    private static string? When(string text, DateTimeOffset? now = null) => CallRequest.Of(text) is { When: CallWhen.Later, At: { } at } ? at.Next(now ?? Now, Warsaw)?.ToString("dd HH:mm") : null;

    [Theory]
    [InlineData("O 22:15 zadzwoń do mnie", "24 22:15")]
    [InlineData("Jarvis, zadzwoń do mnie o 22.15.", "24 22:15")]
    [InlineData("zadzwoń o 22 15", "24 22:15")]
    [InlineData("Zadzwoń do mnie o godzinie 22", "24 22:00")]
    [InlineData("Zadzwoń do mnie o dwudziestej drugiej piętnaście", "24 22:15")]
    [InlineData("O dwudziestej zadzwoń do mnie, proszę.", "24 20:00")]
    [InlineData("Zadzwoń do mnie o dwudziestej zero pięć", "24 20:05")]
    [InlineData("Zadzwoń o ósmej", "25 08:00")]
    [InlineData("Zadzwoń do mnie o ósmej wieczorem", "24 20:00")]
    [InlineData("Dziś wieczorem o 8 zadzwoń do mnie", "24 20:00")]
    [InlineData("Możesz do mnie zadzwonić jutro o 8:30?", "25 08:30")]
    [InlineData("Zadzwoń jutro o 8 do mnie", "25 08:00")]
    [InlineData("Jutro rano o siódmej, zadzwoń do mnie i powiedz mi, jak poszło", "25 07:00")]
    [InlineData("Zadzwoń do mnie pojutrze o 12", "26 12:00")]
    [InlineData("W piątek o 20:00 zadzwoń do mnie", "25 20:00")]
    [InlineData("Zadzwoń do mnie w czwartek o 14", "31 14:00")]
    [InlineData("Zadzwoń do mnie o wpół do dziewiątej wieczorem", "24 20:30")]
    [InlineData("Zadzwoń do mnie jutro kwadrans po ósmej", "25 08:15")]
    [InlineData("Zadzwoń do mnie za pięć szesnasta", "24 15:55")]
    [InlineData("Zadzwoń do mnie o północy", "25 00:00")]
    [InlineData("Zadzwoń do mnie jutro w południe", "25 12:00")]
    [InlineData("Zadzwoń do mnie dziś w nocy o pierwszej", "25 01:00")]
    [InlineData("Zaplanuj połączenie na 22:15", "24 22:15")]
    [InlineData("Zaplanuj telefon do mnie na jutro na ósmą", "25 08:00")]
    [InlineData("Call me at 10:15 pm", "24 22:15")]
    [InlineData("Call me tomorrow at 8 a.m.", "25 08:00")]
    [InlineData("At ten fifteen in the evening call me, please", "24 22:15")]
    [InlineData("Call me tonight at half past ten", "24 22:30")]
    [InlineData("Can you call me on Friday at noon?", "25 12:00")]
    [InlineData("Call me at 12 am", "25 00:00")]
    [InlineData("Call me at quarter to six in the afternoon", "24 17:45")]
    public void ATimeIsUnderstood(string text, string when) => Assert.Equal(when, When(text));

    /// <summary>As the user said it on 29 December 2026, and as people correct themselves: the last time counts.</summary>
    [Theory]
    [InlineData("Zadzwoń do mnie o osiemnastej trzydzieści. Nie, zadzwoń do mnie o dwudziestej dwadzieścia trzy.", "24 20:23")]
    [InlineData("Zadzwoń do mnie o 18:30, nie, o 20:23", "24 20:23")]
    [InlineData("Zadzwoń do mnie o 18:30 nie zadzwoń do mnie o 20:23", "24 20:23")]
    [InlineData("Zadzwoń do mnie o, nie, o 20:23", "24 20:23")]
    [InlineData("Zadzwoń do mnie o 19, to znaczy o 20.", "24 20:00")]
    [InlineData("Zadzwoń do mnie jutro o 8, albo nie, jutro o 9", "25 09:00")]
    [InlineData("Zadzwoń do mnie za minutę, przepraszam, o 20:23", "24 20:23")]
    [InlineData("Zadzwoń do mnie o 19, nie, o 20, nie, czekaj, o 21", "24 21:00")]
    [InlineData("Zadzwoń do mnie o 22:15, nie?", "24 22:15")]
    [InlineData("Call me at 6 pm, no, at 8 pm", "24 20:00")]
    [InlineData("Call me at 6 pm, I mean 8 pm", "24 20:00")]
    [InlineData("No dobra, zadzwoń do mnie o 22:15", "24 22:15")]
    [InlineData("Czy zadzwonisz do mnie o 22:15?", "24 22:15")]
    public void TheLastTimeCounts(string text, string when) => Assert.Equal(when, When(text));

    [Theory]
    [InlineData("Czy zadzwon do mnie za minutę.", 60)]
    [InlineData("Możesz do mnie zadzwonić za minutę?", 60)]
    [InlineData("Zadzwoń za minutkę do mnie", 60)]
    [InlineData("Zadzwoń na mój telefon za dwie minuty", 120)]
    [InlineData("Zadzwoń do mnie na telefon za dwie minuty", 120)]
    [InlineData("Zadzwoń do mnie za 30 sekund", 30)]
    [InlineData("Zadzwoń do mnie za półtorej godziny", 5400)]
    [InlineData("Can you call me in a minute?", 60)]
    [InlineData("Zadzwoń do mnie o 18, nie, za pięć minut", 300)]
    [InlineData("Zadzwoń do mnie teraz. Nie, za minutę.", 60)]
    public void InAWhile(string text, int seconds) => Assert.Equal(new(CallWhen.Later, TimeSpan.FromSeconds(seconds), ""), CallRequest.Of(text));

    [Theory]
    [InlineData("Ty możesz do mnie zadzwonić teraz.")]
    [InlineData("Yyy, zadzwoń do mnie")]
    [InlineData("Słuchaj, zadzwoń do mnie teraz")]
    [InlineData("Zadzwoń do mnie za minutę, albo nie, teraz")]
    public void AtOnce(string text) => Assert.Equal(new(CallWhen.Now, default, ""), CallRequest.Of(text));

    /// <summary>What may mean two things, or something else, is the assistant's to read: he has a tool to call with.</summary>
    [Theory]
    [InlineData("Zadzwoń do mnie, nie na Discordzie")]
    [InlineData("Zadzwoń do mnie o 18. Nie, jednak nie dzwoń")]
    [InlineData("Zadzwoń do mnie o 18, nie, zadzwoń do mamy")]
    [InlineData("Napisz do Ani: zadzwoń do mnie o 18, nie, o 20")]
    [InlineData("Zadzwoń do Ani o 18, nie, o 20")]
    [InlineData("Nie, zadzwoń do mamy")]
    public void NotEveryNoIsACorrection(string text) => Assert.Null(CallRequest.Of(text));
    [Fact] public void ATimeThatIsOnlyRuledOutIsNotTaken() => Assert.NotEqual(CallWhen.Later, CallRequest.Of("Zadzwoń do mnie o 18, nie o 19")?.When);

    [Theory]
    [InlineData("Zadzwoń do mnie o 25:00")]
    [InlineData("Zadzwoń do mnie o 22:75")]
    [InlineData("Możesz do mnie zadzwonić jutro?")]
    [InlineData("Zadzwoń do mnie o 13 rano")]
    [InlineData("Codziennie o 8 zadzwoń do mnie")]
    [InlineData("Zadzwoń do mnie o 8 i przypomnij o lekach")]
    [InlineData("O 22 posprzątaj Pobrane i zadzwoń do mnie z wynikiem")]
    public void WhatIsNotUnderstoodIsSaid(string text) => Assert.Equal(CallWhen.Unclear, CallRequest.Of(text)?.When);

    [Theory]
    [InlineData("Zadzwoń do Ani o 22:15")]
    [InlineData("Zadzwoń o 22:15 do Ani")]
    [InlineData("Napisz do Ani: o 22:15 zadzwoń do mnie")]
    [InlineData("Odwołaj spotkanie o 8")]
    [InlineData("Odwołaj połączenie z mamą")]
    [InlineData("Pokaż listę plików")]
    [InlineData("O której jest mecz?")]
    [InlineData("Usuń pierwsze zdjęcie")]
    public void OtherThingsAreTheAssistants(string text) => Assert.Null(CallRequest.Of(text));

    [Theory]
    [InlineData("Jakie masz zaplanowane połączenia?")]
    [InlineData("Pokaż zaplanowane połączenia")]
    [InlineData("Podaj mi listę zaplanowanych połączeń.")]
    [InlineData("Lista połączeń")]
    [InlineData("Kiedy do mnie zadzwonisz?")]
    [InlineData("O której masz do mnie zadzwonić?")]
    [InlineData("List my planned calls")]
    [InlineData("What calls are scheduled?")]
    [InlineData("When will you call me?")]
    public void TheListIsAskedFor(string text) => Assert.Equal(CallWhen.List, CallRequest.Of(text)?.When);

    [Fact]
    public void OneOrAllCanBeTakenBack()
    {
        static CallRequest No(string text) { var r = CallRequest.Of(text)!; Assert.Equal(CallWhen.Never, r.When); return r; }
        foreach (var text in new[] { "Odwołaj połączenie o 22:15", "Nie dzwoń o 22:15", "Anuluj zaplanowane połączenie z 22:15", "Cancel the call at 10:15 pm" })
            Assert.Equal(new TimeOnly(22, 15), CallRequest.Of(text)?.At?.Time);
        Assert.Equal(1, No("Odwołaj jutrzejsze połączenie o 8".Replace("jutrzejsze połączenie", "połączenie jutro")).At!.InDays);
        Assert.Equal(2, No("Odwołaj połączenie nr 2").Number); Assert.Equal(2, No("Usuń drugie połączenie").Number); Assert.Equal(1, No("Cancel call number 1").Number);
        foreach (var all in new[] { "Odwołaj wszystkie połączenia", "Cancel all planned calls", "Nie dzwoń" }) Assert.Equal((null, 0), (No(all).At, No(all).Number));
        Assert.Equal(-1, No("Odwołaj połączenie").Number);
    }

    [Fact]
    public void ADayThatWasSaidIsKept()
    {
        Assert.Null(CallRequest.Of("Zadzwoń do mnie dziś o 14")!.At!.Next(Now, Warsaw)); // Over.
        Assert.Equal("25 15:00", When("Zadzwoń do mnie o 15", Now)); // This very moment is over, too.
        // Summer time: the hour on the wall counts, also across the change and in the hour that is skipped.
        var spring = new DateTimeOffset(2027, 3, 27, 20, 0, 0, TimeSpan.FromHours(1));
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 8, 0, 0, TimeSpan.FromHours(2)), new ClockTime(new(8, 0)).Next(spring, Warsaw));
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 1, 30, 0, TimeSpan.Zero), new ClockTime(new(2, 30)).Next(spring, Warsaw));
    }

    [Theory]
    [InlineData(22, 15, "ten fifteen in the evening"), InlineData(0, 0, "midnight"), InlineData(12, 0, "noon"), InlineData(0, 30, "twelve thirty at night"), InlineData(12, 5, "twelve oh five in the afternoon"), InlineData(8, 41, "eight forty one in the morning")]
    public void TheTimeIsSaidInWords(int hour, int minute, string words) => Assert.Equal(words, PlannedTime.Words(hour, minute));

    // ---- Keeping and calling

    private sealed class Rig(string? file)
    {
        public DateTimeOffset At = Now;
        public bool Busy;
        public CallResult Result = CallResult.Answered;
        public readonly List<string> Log = [];
        public readonly List<TaskCompletionSource> Waits = [];
        public AppSettings Settings = null!;
        public AlertCenter Center = null!;
        public Rig Start()
        {
            SynchronizationContext.SetSynchronizationContext(null);
            Settings = new(file);
            Center = new(Settings, new()
            {
                Now = () => At, Zone = Warsaw, Idle = () => TimeSpan.Zero, IsDark = () => false, IsFullScreen = () => false, IsPhoneOpen = () => false, MayCall = () => true, IsLineBusy = () => Busy,
                Call = a => { Log.Add(a.Spoken); return Task.FromResult(Result); }, Notify = (_, _) => { Log.Add("push"); return Task.FromResult(true); },
                Wait = (_, _) => { var w = new TaskCompletionSource(); Waits.Add(w); return w.Task; },
            }) { OnMissed = m => Log.Add("missed " + m.Count) };
            return this;
        }
        public void Say(string text) { var r = CallRequest.Of(text)!; Assert.NotNull(Center.PlanCall(r.At!)); }
        public string List => string.Join(", ", Center.Planned.Select(p => TimeZoneInfo.ConvertTime(p, Warsaw).ToString("dd HH:mm")));
        public string Go(double minutes) { At += TimeSpan.FromMinutes(minutes); Center.Tick(); var all = string.Join("; ", Log); Log.Clear(); return all; }
    }

    [Fact]
    public void TheyOutliveARestartAndEachComesOnce()
    {
        var folder = Directory.CreateTempSubdirectory("hyperglide-test-").FullName;
        try
        {
            var file = Path.Combine(folder, "settings.json");
            var r = new Rig(file).Start();
            r.Say("Zadzwoń do mnie jutro o 8"); r.Say("O 22:15 zadzwoń do mnie"); r.Say("Zadzwoń o 22:15");
            Assert.Equal("24 22:15, 25 08:00", r.List);
            r.Settings.Flush(); r.Center.Dispose();

            r.Start(); Assert.Equal("24 22:15, 25 08:00", r.List);
            Assert.Equal("", r.Go(7 * 60 + 14.9));
            Assert.StartsWith("You asked me to call you at this time.", r.Go(0.1));
            Assert.Equal("25 08:00", r.List); Assert.Equal("", r.Go(1));
            r.Settings.Flush(); r.Center.Dispose();

            r.Start(); Assert.Equal("", r.Go(60)); // Not again after the next start.
            r.At = Now.Date.AddDays(1).AddHours(8.5) is var late ? new(late, TimeSpan.FromHours(1)) : default; // Off at 8:00, on at 8:30.
            Assert.StartsWith("You asked me to call you today at eight in the morning. I am sorry to be late.", r.Go(0));
            Assert.Equal("", r.List);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void WhatCameTooLateIsTold()
    {
        var r = new Rig(null).Start();
        r.Say("Zadzwoń o 16"); r.Say("Zadzwoń o 17"); r.Say("Zadzwoń o 19"); r.Say("Zadzwoń o 23");
        Assert.Equal("You asked me to call you today at seven in the evening. I am sorry to be late.; push; missed 2; push", r.Go(4.5 * 60));
        Assert.Equal("24 23:00", r.List);
    }

    [Fact]
    public void ItWaitsForTheLineAndIsTriedOnceMore()
    {
        var r = new Rig(null) { Result = CallResult.NoAnswer }.Start();
        r.Say("Zadzwoń o 15:10"); r.Busy = true;
        Assert.Equal("", r.Go(11)); Assert.Equal("24 15:10", r.List);
        r.Busy = false; Assert.NotEqual("", r.Go(0.1));
        Assert.Single(r.Waits)!.SetResult(); Assert.StartsWith("You asked", r.Go(0));
        Assert.Single(r.Waits); Assert.Equal("", r.Go(30));
    }

    [Fact]
    public void ThePlannedOneThatIsNamedGoes()
    {
        var r = new Rig(null).Start();
        r.Say("Zadzwoń o 22:15"); r.Say("Zadzwoń jutro o 8"); r.Say("Zadzwoń pojutrze o 8");
        IReadOnlyList<DateTimeOffset> Named(string text) => r.Center.Named(CallRequest.Of(text)!);
        Assert.Empty(Named("Odwołaj połączenie o 9")); Assert.Empty(Named("Odwołaj połączenie nr 4"));
        Assert.Equal(2, Named("Odwołaj połączenie o 8").Count);
        r.Center.Unplan(Assert.Single(Named("Odwołaj połączenie jutro o 8"))); Assert.Equal("24 22:15, 26 08:00", r.List);
        r.Center.Unplan(Assert.Single(Named("Odwołaj połączenie nr 1"))); Assert.Equal("26 08:00", r.List);
        Assert.True(r.Center.CancelAsked()); Assert.Equal("", r.List); Assert.Equal("", r.Go(3 * 24 * 60));
        r.Settings.PlannedCallAt = "nonsense;" + Now.AddMinutes(5).ToString("O"); Assert.Equal("24 15:05", r.List); // Damaged by hand; and the form of 0.21.
    }
}
