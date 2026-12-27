using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
namespace Hyperglide.Phone.Tests;

public sealed class AlertTests
{
    [Theory]
    [InlineData("Zadzwoń do mnie.")]
    [InlineData("zadzwon do mnie teraz")]
    [InlineData("Jarvis, zadzwoń do mnie, proszę.")]
    [InlineData("Zadzwoń.")]
    [InlineData("Call me now, please.")]
    [InlineData("Możesz do mnie zadzwonić?")]
    [InlineData("Jarvis, czy możesz zadzwonić do mnie teraz?")]
    [InlineData("Mógłbyś do mnie zadzwonić")]
    [InlineData("Zadzwoń na mój telefon.")]
    [InlineData("Zadzwoń do mnie na mój numer")]
    [InlineData("Zadzwoń do mnie na Linphone")]
    [InlineData("Oddzwoń do mnie")]
    [InlineData("Chcę, żebyś do mnie zadzwonił.")]
    [InlineData("Can you call me?")]
    [InlineData("Give me a call, please.")]
    [InlineData("Call my phone.")]
    public void CallMe(string text) => Assert.Equal(new(CallWhen.Now, default, ""), CallRequest.Of(text));

    [Theory]
    [InlineData("Zadzwoń do mnie za 20 minut.", 20)]
    [InlineData("Zadzwoń za dwadzieścia pięć minut", 25)]
    [InlineData("Zadzwoń do mnie za pół godziny", 30)]
    [InlineData("Za godzinę zadzwoń do mnie.", 60)]
    [InlineData("zadzwoń do mnie za kwadrans", 15)]
    [InlineData("Call me in two hours", 120)]
    [InlineData("Call me in half an hour.", 30)]
    public void CallMeLater(string text, int minutes) => Assert.Equal(new(CallWhen.Later, TimeSpan.FromMinutes(minutes), ""), CallRequest.Of(text));

    [Theory]
    [InlineData("Zadzwoń, gdy skończysz.", "")]
    [InlineData("Jak skończysz, to zadzwoń do mnie.", "")]
    [InlineData("Posprzątaj folder Pobrane i zadzwoń do mnie, gdy skończysz.", "Posprzątaj folder Pobrane")]
    [InlineData("Pobierz film, a potem zadzwoń, jak będzie gotowe", "Pobierz film")]
    [InlineData("Sort my photos and call me when you're done.", "Sort my photos")]
    [InlineData("Jarvis, zadzwoń do mnie kiedy skończysz", "")]
    [InlineData("Zadzwoń do mnie po zakończeniu zadania.", "")]
    [InlineData("Zadzwoń do mnie od razu, jak zadanie się skończy, i powiedz mi, jak poszło", "")]
    [InlineData("Gdy to zadanie będzie skończone, zadzwoń do mnie z wynikiem", "")]
    [InlineData("Zadzwoń do mnie i podaj wynik, gdy skończysz", "")]
    [InlineData("Call me when the task is done and tell me how it went.", "")]
    [InlineData("Znajdź lot do Londynu i zadzwoń do mnie z wynikiem.", "Znajdź lot do Londynu")]
    [InlineData("Sprawdź pogodę, a potem zadzwoń do mnie i krótko powiedz, co wyszło", "Sprawdź pogodę")]
    [InlineData("Find a flight to London and call me with the result", "Find a flight to London")]
    [InlineData("Napisz raport i zadzwoń, gdy skończysz", "Napisz raport")]
    [InlineData("Otwórz \"Pobrane\" i zadzwoń do mnie, gdy skończysz", "Otwórz \"Pobrane\"")]
    public void CallMeWhenDone(string text, string rest) => Assert.Equal(new(CallWhen.WhenDone, default, rest), CallRequest.Of(text));

    [Theory]
    [InlineData("Zadzwoń, gdy skończysz kopiować zdjęcia na dysk", "kopiować zdjęcia na dysk")]
    [InlineData("Zadzwoń do mnie po zakończeniu kopiowania zdjęć i powiedz mi wynik", "kopiowania zdjęć")]
    [InlineData("Jak skończysz porządkować Pobrane, to zadzwoń do mnie.", "porządkować Pobrane")]
    [InlineData("Call me when you're done with the photos.", "the photos")]
    public void ItMayNameTheTask(string text, string named) => Assert.Equal(new(CallWhen.WhenDone, default, "", named), CallRequest.Of(text));

    [Theory]
    [InlineData("Zadzwoń do mnie i powiedz, jak poszło.")]
    [InlineData("Zadzwoń do mnie od razu z wynikiem")]
    [InlineData("Call me and tell me the result")]
    public void CallMeWithTheResult(string text) => Assert.Equal(new(CallWhen.Now, default, ""), CallRequest.Of(text));

    [Theory]
    [InlineData("Jednak nie dzwoń")]
    [InlineData("Napisz do Ani: nie dzwoń do mnie")]
    [InlineData("Nie dzwoń do mamy")]
    public void OnlyPlainWordsTakeItBack(string text)
    {
        Assert.Null(CallRequest.Of(text));
        foreach (var plain in new[] { "Nie dzwoń.", "Już nie dzwoń do mnie", "Odwołaj połączenie", "Don't call me anymore", "Cancel the call" }) Assert.Equal(CallWhen.Never, CallRequest.Of(plain)?.When);
    }

    [Theory]
    [InlineData("Zadzwoń do Ani, gdy skończysz")]
    [InlineData("Zadzwoń na numer 000000000")]
    [InlineData("Zadzwoń do ani@sip.linphone.org")]
    [InlineData("Call Anna when you're done")]
    [InlineData("Napisz do Ani: zadzwoń do mnie, gdy skończysz")]
    [InlineData("Napisz do Ani, żeby sprawdziła cenę i zadzwoń do mnie z wynikiem")]
    [InlineData("Wpisz \"zadzwoń do mnie, gdy skończysz\"")]
    [InlineData("Zadzwoń, gdy skończysz kopiować i wyłącz komputer")]
    [InlineData("Zadzwoń do mamy")]
    [InlineData("Możesz zadzwonić do mamy?")]
    [InlineData("Zadzwoń na mój telefon stacjonarny")]
    [InlineData("Can you call me a taxi?")]
    [InlineData("Zadzwoń do mnie na Discordzie")]
    [InlineData("Call me Tony")]
    [InlineData("Call me a taxi")]
    [InlineData("Napisz do Ani: zadzwoń do mnie jutro")]
    [InlineData("Zadzwoń do mnie za jakiś czas")]
    [InlineData("Otwórz Notatnik")]
    public void OtherWordsAreTheAssistants(string text) => Assert.Null(CallRequest.Of(text));

    // ---- Away, and what gets through

    private sealed class Rig
    {
        public DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero), Input = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        public bool Dark, Film, PhoneOpen, Busy, Ready = true, CanPush = true;
        public CallResult Result = CallResult.Answered;
        public readonly List<string> Log = [];
        public readonly List<TaskCompletionSource> Waits = [];
        public readonly AppSettings Settings = new(null) { PhoneAlerts = true, CallOnlyWhenAsked = false, QuietFrom = 0, QuietTo = 6 };
        public readonly AlertCenter Center;
        public Rig()
        {
            SynchronizationContext.SetSynchronizationContext(null);
            Center = new(Settings, new()
            {
                Now = () => Now, Idle = () => Now - Input, IsDark = () => Dark, IsFullScreen = () => Film, IsPhoneOpen = () => PhoneOpen, MayCall = () => Ready, IsLineBusy = () => Busy, Zone = TimeZoneInfo.Utc,
                Call = w => { Log.Add("call"); return Task.FromResult(Result); }, Notify = (t, _) => { Log.Add("push " + t); return Task.FromResult(CanPush); },
                Wait = (t, _) => { Assert.Equal(AlertCenter.RetryAfter, t); var w = new TaskCompletionSource(); Waits.Add(w); return w.Task; },
            }) { OnReturned = (s, n) => Log.Add($"back {string.Join(",", s.Select(a => a.Story))} {n}"), OnCallFailed = r => Log.Add("failed " + r), OnMissed = m => Log.Add("missed " + m.Count), OnUnheard = a => Log.Add("shown " + a.Key) };
        }
        public void Pass(double minutes) { Now += TimeSpan.FromMinutes(minutes); Center.Tick(); }
        public void Touch() { Input = Now; Center.Tick(); }
        public string Take() { var all = string.Join("; ", Log); Log.Clear(); return all; }
        public static Alert A(string key, AlertWay way = AlertWay.Call) => new(key, way, "x", key, "", key);
    }

    [Fact]
    public void NobodyIsCalledWhileHere()
    {
        var r = new Rig();
        r.Center.Raise(Rig.A("a"));
        r.Pass(1); r.Touch(); r.Pass(11); // Seen at the PC, then left.
        Assert.Equal("", r.Take());
        Assert.True(r.Center.IsAway);
        r.Center.Raise(Rig.A("b"));
        r.Center.Raise(Rig.A("small", AlertWay.Notify));
        Assert.Equal("call; push b; push small", r.Take());
        r.Touch();
        Assert.Equal("back b,small 1", r.Take());
        Assert.False(r.Center.IsAway);
    }

    [Fact]
    public void WhoHasJustLeftIsToldOnceItShows()
    {
        var r = new Rig();
        r.Pass(3);
        r.Center.Raise(Rig.A("a"));
        r.Pass(3); Assert.Equal("", r.Take());
        r.Pass(4); Assert.Equal("call; push a", r.Take());
        r.Pass(1); Assert.Equal("", r.Take());
    }

    [Fact]
    public void WhileHeIsStoppedNothingGoesOutAndPlannedCallsWait()
    {
        var r = new Rig { Dark = true };
        r.Pass(1); r.Settings.Halted = true;
        r.Center.Raise(Rig.A("a")); r.Pass(5); Assert.Equal("", r.Take());
        r.Settings.Halted = false; r.Center.Raise(Rig.A("b")); Assert.Equal("call; push b", r.Take());
    }

    [Fact]
    public void ANotificationThatCouldNotBeSentIsTriedAgain()
    {
        var r = new Rig { Dark = true, CanPush = false };
        r.Pass(1);
        r.Center.Raise(Rig.A("a", AlertWay.Notify)); Assert.Equal("push a", r.Take());
        r.Pass(1); Assert.Equal("", r.Take());
        r.CanPush = true; r.Pass(2); Assert.Equal("push a", r.Take());
        r.Pass(5); Assert.Equal("", r.Take());
        r.CanPush = false; r.Center.Raise(Rig.A("b", AlertWay.Notify)); r.Take();
        r.Dark = false; r.Touch(); r.Take(); r.Pass(4); Assert.Equal("", r.Take()); // Back again: the bar has told.
    }

    [Fact]
    public void AFilmMeansHereAndADarkScreenAway()
    {
        var r = new Rig { Film = true };
        r.Pass(60); Assert.False(r.Center.IsAway);
        r.Pass(150); Assert.True(r.Center.IsAway); // Left running.
        r = new Rig { Dark = true };
        r.Pass(0.1); Assert.True(r.Center.IsAway);
    }

    [Fact]
    public void UnansweredItRingsOnceMoreAndThenSendsAMessage()
    {
        var r = new Rig { Dark = true, Result = CallResult.NoAnswer };
        r.Pass(1);
        r.Center.Raise(Rig.A("a"));
        Assert.Equal("call", r.Take());
        r.Waits[0].SetResult();
        Assert.Equal("call; push a", r.Take());

        r.Result = CallResult.Declined;
        r.Center.Raise(Rig.A("b"));
        Assert.Equal("call; push b", r.Take());

        r.Result = CallResult.NoAnswer; r.Pass(70);
        bool asks = true;
        r.Center.Raise(Rig.A("c") with { StillMatters = () => asks });
        asks = false; r.Waits[^1].SetResult(); // Answered at the PC meanwhile.
        Assert.Equal("call", r.Take());
    }

    [Fact]
    public void NightLimitsAndTheOpenPageMakeItAMessage()
    {
        var r = new Rig { Dark = true };
        for (int i = 0; i < 4; i++) { r.Pass(6); r.Center.Raise(Rig.A("k" + i)); }
        Assert.Equal("call; push k0; call; push k1; call; push k2; push k3", r.Take());
        for (int i = 0; i < 9; i++) { r.Pass(61); r.Now = r.Now.Hour is < 6 ? r.Now.AddHours(6) : r.Now; r.Center.Raise(Rig.A("d" + i)); }
        Assert.Equal(AlertCenter.CallsADay - 3, r.Take().Split("; ").Count(x => x == "call"));

        r = new Rig { Dark = true, Now = new(2026, 12, 23, 23, 59, 0, TimeSpan.Zero) };
        Assert.False(r.Center.IsQuiet(r.Now)); Assert.True(r.Center.IsQuiet(r.Now.AddMinutes(1))); Assert.True(r.Center.IsQuiet(r.Now.AddHours(6))); Assert.False(r.Center.IsQuiet(r.Now.AddHours(6.1)));
        r.Pass(2); r.Center.Raise(Rig.A("n")); Assert.Equal("push n", r.Take());
        r.Center.Raise(AlertCenter.Asked("x")); Assert.StartsWith("call", r.Take()); // Asked for: at any hour.

        r = new Rig { Dark = true, PhoneOpen = true }; r.Pass(1);
        r.Center.Raise(Rig.A("p")); Assert.Equal("push p", r.Take());
        r = new Rig { Dark = true }; r.Settings.PhoneAlerts = false; r.Pass(1);
        r.Center.Raise(Rig.A("off")); Assert.Equal("", r.Take());
    }

    [Fact]
    public void AReplyRingsAlsoAtThePcButNotAtNight()
    {
        static Alert Reply(string key) => Rig.A(key) with { IsAnywhere = true };
        var r = new Rig();
        r.Center.Raise(Reply("a")); Assert.Equal("call; push a", r.Take());
        r.Pass(11); r.Touch(); Assert.Equal("", r.Take()); // Nothing to sum up: it was told at once.
        r = new Rig { Now = new(2026, 12, 24, 2, 0, 0, TimeSpan.Zero) }; r.Touch();
        r.Center.Raise(Reply("n")); Assert.Equal("push n", r.Take());
        r.CanPush = false; r.Center.Raise(Reply("m")); Assert.Equal("push m; shown m", r.Take()); // No phone that takes notifications: on the screen.
        r.Settings.PhoneAlerts = false; r.Center.Raise(Reply("off")); Assert.Equal("", r.Take());
    }

    [Fact]
    public void ACallCanBePlannedAndSaysWhenItFails()
    {
        var r = new Rig { Result = CallResult.Declined };
        r.Center.PlanCall(TimeSpan.FromMinutes(20));
        r.Pass(19); Assert.Equal("", r.Take());
        r.Pass(2); Assert.Contains("call", r.Take());
        Assert.Equal("", r.Settings.PlannedCallAt);
        r.Pass(5); Assert.Equal("", r.Take());
        r.Center.PlanCall(TimeSpan.FromMinutes(1)); r.Pass(120); // The PC was off.
        Assert.StartsWith("missed 1; push", r.Take());
        r.Center.Raise(AlertCenter.Asked("x"));
        Assert.EndsWith("failed Declined", r.Take());
    }

    [Fact]
    public void OnItsOwnNothingRingsUnlessAllowed()
    {
        Assert.True(new AppSettings(null).CallOnlyWhenAsked);
        var r = new Rig { Dark = true }; r.Settings.CallOnlyWhenAsked = true; r.Pass(1);
        r.Center.Raise(Rig.A("urgent")); r.Center.Raise(Rig.A("reply") with { IsAnywhere = true });
        Assert.Equal("push urgent; push reply", r.Take());
        r.Center.Raise(AlertCenter.Asked("x")); Assert.StartsWith("call; push", r.Take());
        r.Center.PlanCall(TimeSpan.FromMinutes(5)); r.Pass(6); Assert.StartsWith("call; push", r.Take());
    }

    [Fact]
    public void AnAskedCallRingsAtMostTwice()
    {
        foreach (var result in Enum.GetValues<CallResult>())
        {
            var r = new Rig { Result = result };
            r.Center.Raise(AlertCenter.Asked("x"));
            for (int i = 0; i < r.Waits.Count; i++) r.Waits[i].SetResult();
            r.Pass(60); r.Pass(600);
            var calls = r.Take().Split("; ").Count(x => x == "call");
            Assert.Equal(result is CallResult.NoAnswer or CallResult.PhoneOffline or CallResult.Unreachable or CallResult.Refused ? 2 : 1, calls);
            Assert.False(r.Center.IsCalling);
        }
    }

    [Fact]
    public void ANewerRequestOrNoCallAfterAllEndsTheSecondTry()
    {
        var r = new Rig { Result = CallResult.NoAnswer };
        r.Center.Raise(AlertCenter.Asked("first"));
        r.Center.Raise(AlertCenter.Asked("second")); Assert.Equal("call; call", r.Take());
        r.Waits[0].SetResult(); Assert.Equal("", r.Take()); // The first is no longer tried.
        Assert.True(r.Center.IsCalling);
        r.Waits[1].SetResult(); Assert.StartsWith("call; push", r.Take());

        r.Center.Raise(AlertCenter.Asked("x")); r.Center.PlanCall(TimeSpan.FromMinutes(5)); r.Take();
        Assert.True(r.Center.CancelAsked()); r.Waits[^1].SetResult(); r.Pass(10);
        Assert.Equal("", r.Take()); Assert.False(r.Center.CancelAsked());
    }

    // ---- The result

    [Fact]
    public void APromisedCallComesOnceWithTheResult()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var p = new CallPromise(t => t.Replace("hasło 123", "…"), () => now);
        Alert? End(bool failed = false, bool stopped = false) => p.End(failed, stopped, "t", "b", "s");
        p.Began(); p.Said("Sorted."); Assert.Null(End()); // Not asked for.

        p.Give(); p.Began(); p.Said("Working."); p.Said("I found 3.5 GB of films,\n sir. hasło 123");
        var call = End()!;
        Assert.Equal((true, AlertWay.Call, "I found 3.5 GB of films, sir. …"), (call.IsAsked, call.Way, call.Result));
        Assert.DoesNotContain("films", call.Spoken + call.Title + call.Body + call.Words); // What a locked line or lock screen shows.
        Assert.Equal("Good day, sir. This is Jarvis. Your task has ended. Sorted. Goodbye.", call.WordsWith("Sorted."));
        p.Began(); p.Said("Next."); Assert.Null(End()); // Another task: nobody asked.

        p.Give(); p.Began(); Assert.Equal(("Your task did not work out.", ""), (p.End(true, false, "", "", "")!.Spoken, "")); // Nothing said, nothing from before.
        p.Give(); Assert.Null(End(stopped: true)); Assert.False(p.IsGiven);
        p.Give(); Assert.True(p.Drop()); Assert.Null(End()); Assert.False(p.Drop());
    }

    [Fact]
    public void AskedForNowItTellsHowThingsStand()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var p = new CallPromise(t => t, () => now);
        Assert.Equal(("You asked me to call you.", ""), (p.Now(false).Spoken, p.Now(false).Result));
        p.Began(); p.Said("Sorted."); p.End(false, false, "", "", "");
        Assert.Equal("Your task has ended. Sorted.", p.Now(false).Result);
        Assert.Contains("still working", p.Now(true).Spoken); Assert.Equal("", p.Now(true).Result);
        now += TimeSpan.FromHours(2); Assert.Equal("", p.Now(false).Result);
        Assert.True(p.Now(false).IsAsked);
    }

    [Fact]
    public void ALongResultIsCutAtASentence()
    {
        Assert.Equal("a b", CallPromise.Short(" a \n b "));
        var two = "The first sentence is about 3.5 gigabytes of films. " + new string('x', 300);
        Assert.Equal("The first sentence is about 3.5 gigabytes of films.", CallPromise.Short(two));
        foreach (var text in new[] { new string('x', 300), string.Join(' ', Enumerable.Repeat("word", 90)), "3.5" + new string('5', 300), new string('.', 300) })
            Assert.InRange(CallPromise.Short(text).Length, 20, CallPromise.Longest);
    }

    [Fact]
    public void DisksAndHeatAreToldOnce()
    {
        long free = 50; int? degrees = 60;
        var w = new PcWatch(() => [("C:", free, 100)], () => degrees);
        Assert.Empty(w.Look());
        free = 9; Assert.Equal(AlertWay.Notify, Assert.Single(w.Look()).Way);
        free = 11; Assert.Empty(w.Look()); free = 9; Assert.Empty(w.Look());
        free = 1; Assert.Equal(AlertWay.Call, Assert.Single(w.Look()).Way);
        free = 50; Assert.Empty(w.Look()); free = 9; Assert.Single(w.Look());
        degrees = 90; Assert.Empty(w.Look()); Assert.Empty(w.Look()); Assert.Equal("heat", Assert.Single(w.Look()).Key); Assert.Empty(w.Look());
        degrees = null; Assert.Empty(w.Look());
    }

    // ---- Notifications

    private const string Theirs = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", Auth = "BTBZMqHH6r4Tts7J_aSIgg";

    [Fact]
    public void AMessageIsEncryptedAsInRfc8291()
    {
        var own = Base64Url.DecodeFromChars("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var mine = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = Base64Url.DecodeFromChars("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"), Q = new() { X = own[1..33], Y = own[33..] } });
        var body = WebPush.Encrypt("When I grow up, I want to be a watermelon"u8, new("https://web.push.apple.com/x", Theirs, Auth), mine, Base64Url.DecodeFromChars("DGv6ra1nlYgDCS1FRnbzlw"));
        Assert.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN", Base64Url.EncodeToString(body));
    }

    [Theory]
    [InlineData("https://web.push.apple.com/QabC", true), InlineData("https://fcm.googleapis.com/fcm/send/x", true), InlineData("http://web.push.apple.com/x", false), InlineData("https://127.0.0.1/x", false),
     InlineData("https://evil.example/.push.apple.com", false), InlineData("https://web.push.apple.com.evil.example/x", false), InlineData("https://a@web.push.apple.com/x", false), InlineData("https://web.push.apple.com:8443/x", false)]
    public void OnlyThePushServicesAreEverCalled(string address, bool valid) => Assert.Equal(valid, new PushTarget(address, Theirs, Auth).IsValid);

    private sealed class Answering(HttpStatusCode code) : HttpMessageHandler
    {
        public HttpRequestMessage? Got;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage m, CancellationToken c) { Got = m; return Task.FromResult(new HttpResponseMessage(code)); }
    }

    [Fact]
    public async Task ItIsSignedAndAPhoneThatIsGoneIsForgotten()
    {
        var web = new Answering(HttpStatusCode.Created);
        var key = WebPush.NewKey();
        using var push = new WebPush(key, web);
        Assert.True(await push.SendAsync(new("https://web.push.apple.com/x", Theirs, Auth), "a", "b", "https://h/"));
        var sent = web.Got!.Headers.Authorization!;
        Assert.Equal("vapid", sent.Scheme);
        var token = sent.Parameter!.Split(", k=")[0][2..]; var parts = token.Split('.');
        var point = Base64Url.DecodeFromChars(sent.Parameter.Split(", k=")[1]);
        using var check = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = point[1..33], Y = point[33..] } });
        Assert.True(check.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256));
        Assert.Contains("\"aud\":\"https://web.push.apple.com\"", Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[1])));
        using var gone = new WebPush(key, new Answering(HttpStatusCode.Gone));
        Assert.Null(await gone.SendAsync(new("https://web.push.apple.com/x", Theirs, Auth), "a", "b", "https://h/"));
    }
}
