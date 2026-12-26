using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
namespace Hyperglide.Phone.Tests;

/// <summary>Talking while the phone is at the ear.</summary>
public sealed partial class CallTests
{
    private static byte Loud => CallSound.MuLaw(0.5f);

    [Fact]
    public void TheEarHearsWhatTheMouthSaid()
    {
        for (int i = 0; i < 256; i++) Assert.Equal(CallSound.FromMuLaw((byte)i), CallSound.FromMuLaw(CallSound.MuLaw(CallSound.FromMuLaw((byte)i))));
        foreach (var x in new[] { 0f, 0.001f, -0.02f, 0.3f, -0.9f }) Assert.InRange(CallSound.FromMuLaw(CallSound.MuLaw(x)) - x, -0.03f, 0.03f);
    }

    [Fact]
    public void PacketsAreTakenOnceAndPastTheEndOfTheirNumbers()
    {
        var master = RandomNumberGenerator.GetBytes(30);
        using var from = new SrtpKey(master); using var to = new SrtpKey(master);
        byte[] Packet(int n) { var p = new byte[172]; p[0] = 0x80; BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), (ushort)n); p[12] = 77; return from.Protect(p); }
        bool Take(byte[] p) { var copy = p.ToArray(); return to.Open(copy) is { } r && copy[r][0] == 77; }
        var all = Enumerable.Range(65500, 120).Select(Packet).ToList();
        for (int i = 0; i < all.Count; i += 2) if (i + 1 < all.Count) { Assert.True(Take(all[i + 1])); Assert.True(Take(all[i])); } // Swapped in pairs.
        Assert.DoesNotContain(all, Take); // None a second time.
        var bad = Packet(200); bad[20] ^= 1;
        Assert.False(Take(bad));
        Assert.Null(to.Open(new byte[5]));
    }

    [Fact]
    public void GapsSwapsAndRestartsStayInTime()
    {
        var order = new SoundOrder();
        float[] X(int v, int frames = 1) => [.. Enumerable.Range(0, frames).SelectMany(f => Enumerable.Repeat((float)(v + f), 160))];
        Assert.Equal(0, order.Take()[0]);
        uint t = uint.MaxValue - 300; // Its clock runs over.
        order.Put(t, X(1)); order.Put(t + 320, X(3)); order.Put(t + 160, X(2)); order.Put(t + 160, X(2));
        Assert.Equal([1, 2, 3], [order.Take()[0], order.Take()[0], order.Take()[0]]);
        order.Put(t + 640, X(5, 3)); // The fourth never comes; three frames in one packet.
        order.Take();
        Assert.Equal([5, 6, 7], [order.Take()[0], order.Take()[0], order.Take()[0]]);
        order.Take();
        order.Put(9_000_000, X(8, 3));
        Assert.Equal([8, 9, 10], [order.Take()[0], order.Take()[0], order.Take()[0]]);
        order.Put(9_000_000 + 480, X(20, 30)); // Far too much at once: he doesn't lag behind.
        Assert.Equal(47, order.Take()[0]);
    }

    [Theory, InlineData(80), InlineData(240)]
    public void PacketsOfAnyLengthAreHeardWhole(int length)
    {
        var order = new SoundOrder();
        for (int at = 0; at < 480; at += length) order.Put((uint)at, [.. Enumerable.Range(at, length).Select(i => (float)i)]);
        Assert.Equal(Enumerable.Range(0, 480).Select(i => (float)i), [.. order.Take(), .. order.Take(), .. order.Take()]);
    }

    [Fact]
    public void AGapSoundsLikeTheRoom()
    {
        var order = new SoundOrder(); var random = new Random(1);
        double Rms(float[] x) => Math.Sqrt(x.Average(v => v * v));
        float[] Noise(double rms) => [.. Enumerable.Range(0, 160).Select(_ => (float)((random.NextDouble() * 2 - 1) * rms * Math.Sqrt(3)))];
        var gaps = new List<double>();
        for (uint n = 0; n < 500; n++)
        {
            bool speaks = n % 100 is > 40 and < 80, lost = n % 37 == 36;
            if (!lost) order.Put(n * 160, Noise(speaks ? 0.2 : 0.01));
            var x = order.Take();
            if (n > 10 && n % 37 == 1) gaps.Add(Rms(x)); // Two behind.
        }
        Assert.All(gaps, g => Assert.InRange(g, 0.007, 0.02));
    }

    [Fact]
    public async Task BothAreHeardInOneCallAndKeysArrive()
    {
        var said = new ConcurrentQueue<byte>(); var keys = new ConcurrentQueue<char>();
        SipMessage? invite = null;
        await using var s = new Service
        {
            OnInvite = (s, m) => { invite = m; return s.Pick(m); },
            Sends = n => n is >= 20 and < 28 ? ((ushort)(65530 + n), 20 * 160u, 101, [5, (byte)(n > 25 ? 0x8A : 0x0A), 0, 0]) // One long press of "5".
                : ((ushort)(65530 + n), (uint)n * 160, 0, [.. Enumerable.Repeat(n is >= 40 and < 90 ? Loud : (byte)0xFF, 160)]),
        };
        var line = new CallLine();
        line.Sound += x => { foreach (var b in x.Span) said.Enqueue(b); };
        line.Key += keys.Enqueue;
        var call = s.Call().RunAsync(line, default);
        var tone = new short[1600]; Array.Fill(tone, (short)16000);
        for (int i = 0; i < 300 && s.Packets < 5; i++) await Task.Delay(20);
        Assert.True(await line.SendAsync(MemoryMarshal.AsBytes<short>(tone).ToArray()));
        await Task.Delay(2500);
        await s.Ask(invite!, "INVITE", s.Answer("sendonly")); // The phone puts him on hold; another call came in.
        await Task.Delay(300);
        int before = s.Genuine;
        await Task.Delay(500);
        Assert.True(s.Genuine > before + 10, "the sound goes on");
        line.HangUp();
        Assert.False(await line.SendAsync(new byte[2]));
        Assert.Equal(CallResult.Answered, await call);
        Assert.Equal("5", string.Concat(keys));
        Assert.InRange(s.Heard.Count(b => CallSound.FromMuLaw(b) > 0.4), 1500, 1600);
        var x = MemoryMarshal.Cast<byte, short>(said.ToArray()).ToArray();
        Assert.InRange(x.Count(v => v > 12000), 49 * 160, 50 * 160);
        var held = s.Got.Single(m => m.Status == 200 && m.Sequence == (6, "INVITE"));
        Assert.Contains("a=recvonly", held.Body);
        Assert.EndsWith("BYE", s.Methods);
    }

    private sealed class Vault : ISecretStore
    {
        private readonly Dictionary<string, string> all = new() { ["linphone-jarvis"] = Secret };
        public string? Read(string name) => all.GetValueOrDefault(name);
        public void Write(string name, string value) => all[name] = value;
        public void Delete(string name) => all.Remove(name);
    }

    [Theory] [InlineData(true), InlineData(false)]
    public async Task AnAnsweredCallBecomesATalkUnlessItCannot(bool canTalk)
    {
        SynchronizationContext.SetSynchronizationContext(null);
        await using var s = new Service { OnInvite = (s, m) => s.Pick(m) };
        var log = new ConcurrentQueue<string>();
        var settings = new AppSettings(null) { UserSipName = "jan", JarvisSipName = "jarvis" };
        using var calls = new PhoneCalls(settings, new Vault(), w => { log.Enqueue("voice " + w); return Task.FromResult<float[]?>(new float[80]); })
        {
            MakeCall = (ringing, answered) => s.Call(ringing: ringing, answered: answered), CanTalk = () => canTalk,
            OnTalk = (line, reason) => { log.Enqueue("talk " + reason); line.HangUp(); }, OnTalkEnded = () => log.Enqueue("over"),
        };
        Assert.Equal(CallResult.Answered, await calls.CallAsync("All.", "Why."));
        Assert.Equal(canTalk ? ["voice Why.", "talk Why.", "over"] : ["voice All."], log);
        Assert.EndsWith("BYE", s.Methods);

        Assert.Throws<ArgumentException>(() => calls.SaveCode("12a4")); Assert.Throws<ArgumentException>(() => calls.SaveCode("123"));
        calls.SaveCode("2580"); settings.CallCodeFirst = true; Assert.True(calls.HasCode);
        calls.SaveCode(""); Assert.False(calls.HasCode || settings.CallCodeFirst);
    }

    [Fact]
    public async Task KeysMayComeAsMessagesAndTheLineIsKeptOpen()
    {
        var keys = new ConcurrentQueue<char>();
        await using var s = new Service { OnInvite = async (s, m) => { await s.Pick(m); await s.Ask(m, "INFO", "Signal=7\r\nDuration=160\r\n"); await s.Ask(m, "INFO", "#"); await Task.Delay(700); await s.HangUp(m); } };
        var line = new CallLine(); line.Key += keys.Enqueue;
        Assert.Equal(CallResult.Answered, await s.Call().RunAsync(line, default));
        Assert.Equal("7#", string.Concat(keys));
        Assert.False(await line.SendAsync(new byte[2])); // Over.
        Assert.Equal(null, SipCall.PressedKey("Signal=55"));
    }
}

public sealed class CallTalkTests
{
    private sealed class Rig
    {
        public DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        public string? Code = "2580"; public bool First, Speaking, Busy;
        public readonly List<string> Log = [];
        public readonly CallTalk Talk; public CallLine Line = new();
        public Rig() => Talk = new(() => Code, () => Now)
        {
            Say = k => Log.Add(k), Read = t => Log.Add("\"" + t + "\""), Answer = y => { Log.Add("answer " + y); Talk!.Answered(); },
            Safe = t => t.Replace("hasło 123", "…"), CanRead = t => !t.StartsWith("Wysłać po polsku"), IsSomeoneSpeaking = () => Speaking, IsBusy = () => Busy, CodeFirst = () => First,
        };
        public Rig Begin() { Line = new(); Talk.Begin(Line, "Reason."); return this; }
        public void Type(string keys) { foreach (var k in keys) Talk.Press(k); }
        public void Pass(double seconds) { for (double i = 0; i < seconds; i += 0.5) { Now += TimeSpan.FromSeconds(0.5); Talk.Tick(); } }
        public string Take() { var all = string.Join("; ", Log); Log.Clear(); return all; }
        public bool IsOver => !Line.Next(new float[160]);
    }

    [Fact]
    public void HeSaysWhyHeCallsAndListens()
    {
        var r = new Rig().Begin();
        Assert.Equal("\"Good day, sir. This is Jarvis. Reason.\"; listening", r.Take());
        Assert.False(r.Talk.HasSpoken);
        Assert.False(r.Talk.Heard(null)); Assert.False(r.Talk.Heard(true)); // Instructions: not his to judge.
        Assert.True(r.Talk.HasSpoken);
        r.Type("2580"); Assert.Equal("", r.Take()); // Nothing to approve.
    }

    [Fact]
    public void OnlyTheCodeApprovesARiskyStep()
    {
        var r = new Rig();
        r.Talk.Ask("Wysłać do Ani?"); // Before he called.
        r.Begin();
        Assert.EndsWith("Reason.\"; \"Wysłać do Ani?\"; approve", r.Take());
        Assert.True(r.Talk.Heard(true)); Assert.Equal("approve", r.Take()); // A yes is not enough.
        Assert.True(r.Talk.Heard(null)); Assert.Equal("\"Wysłać do Ani?\"; approve", r.Take()); // "What?"
        r.Type("1111"); Assert.Equal("wrong_code", r.Take());
        r.Type("25*2580"); Assert.Equal("answer True; approved", r.Take());
        r.Talk.Ask("Zapłacić?"); r.Take();
        r.Talk.Heard(false); Assert.Equal("answer False", r.Take());

        r.Talk.Ask("Pierwsze?"); r.Type("258"); r.Talk.Ask("Drugie?"); r.Take(); // The code began for the question before.
        r.Type("0"); Assert.Equal("", r.Take());
    }

    [Fact]
    public void WhatHeMayNotSayCannotBeApproved()
    {
        var r = new Rig().Begin(); r.Take();
        r.Talk.Ask("Wpisać hasło 123?"); Assert.Equal("private_question", r.Take());
        r.Type("2580"); Assert.Equal("private_question", r.Take());
        r.Code = null; r.Talk.Ask("Usunąć?"); Assert.Equal("\"Usunąć?\"; approve_page", r.Take());
        r.Type("2580"); Assert.Equal("approve_page", r.Take());
        r.Talk.Heard(false); Assert.Equal("answer False", r.Take());
    }

    [Fact]
    public void AQuestionHisVoiceCannotReadIsNotApprovedByTheCode()
    {
        var r = new Rig().Begin(); r.Take();
        r.Talk.Ask("Wysłać po polsku?"); Assert.Equal("foreign_question", r.Take());
        r.Type("2580"); Assert.Equal("foreign_question", r.Take());
        r.Talk.Heard(true); Assert.Equal("foreign_question", r.Take());
        r.Talk.Heard(false); Assert.Equal("answer False", r.Take());
        r.Talk.Ask("Send it?"); r.Take(); // The next one is judged anew.
        r.Type("2580"); Assert.Equal("answer True; approved", r.Take());
    }

    [Fact]
    public void GuessingEndsTheCallAndThenTheCodes()
    {
        var r = new Rig();
        for (int call = 0; call < 3; call++)
        {
            r.Begin(); r.Talk.Ask("Usunąć?"); r.Take();
            r.Type("111122223333"); Assert.Equal("wrong_code; wrong_code; locked", r.Take());
            r.Type("2580"); Assert.Equal("", r.Take()); // Too late.
            Assert.False(r.IsOver); r.Pass(0.5); Assert.True(r.IsOver);
            r.Talk.End();
        }
        r.Begin(); r.Talk.Ask("Usunąć?"); r.Take();
        r.Type("2580"); Assert.Equal("approve_page", r.Take());
    }

    [Fact]
    public void WithTheCodeFirstAStrangerLearnsNothing()
    {
        var r = new Rig { First = true };
        r.Talk.Ask("Wysłać do Ani?"); r.Begin();
        Assert.Equal("\"Good day, sir. This is Jarvis. Reason.\"; code_first", r.Take());
        Assert.True(r.Talk.IsLocked);
        Assert.True(r.Talk.Heard(null)); Assert.True(r.Talk.Heard(false)); Assert.Equal("code_first; code_first", r.Take());
        r.Talk.Ask("Zapłacić?"); Assert.Equal("", r.Take());
        r.Type("2580#"); Assert.Equal("\"Zapłacić?\"; approve", r.Take()); // Lets in, approves nothing yet.
        Assert.False(r.Talk.IsLocked);
        r.Type("2580"); Assert.Equal("answer True; approved", r.Take());
    }

    [Fact]
    public void TheResultIsToldOnceAndOnlyToWhoeverMayKnow()
    {
        var r = new Rig(); r.Talk.Result = "Done: 3 files."; r.Begin();
        Assert.Equal("\"Good day, sir. This is Jarvis. Reason.\"; \"Done: 3 files.\"; listening", r.Take());
        r.Talk.End(); r.Begin(); Assert.DoesNotContain("files", r.Take());

        r = new Rig { First = true }; r.Talk.Result = "Done: 3 files."; r.Begin();
        r.Talk.Heard(null); r.Type("1111"); Assert.DoesNotContain("files", r.Take());
        r.Type("2580"); Assert.Equal("\"Done: 3 files.\"; listening", r.Take());

        r = new Rig { First = true, Code = null }; r.Talk.Result = "Done: 3 files."; r.Begin(); r.Type("2580#");
        Assert.DoesNotContain("files", r.Take());
    }

    [Fact]
    public void WithoutAReadableCodeNobodyGetsIn()
    {
        var r = new Rig { First = true, Code = null }.Begin();
        Assert.Equal("\"Good day, sir. This is Jarvis. Reason.\"; no_code", r.Take());
        Assert.True(r.Talk.IsLocked); Assert.True(r.Talk.Heard(null));
        r.Type("2580#"); Assert.True(r.Talk.IsLocked);
        r.Pass(2); Assert.True(r.IsOver);
    }

    [Fact]
    public void SilenceEndsTheCallButATaskMayTakeItsTime()
    {
        var r = new Rig().Begin(); r.Take();
        r.Speaking = true; r.Pass(60); r.Speaking = false; Assert.Equal("", r.Take());
        r.Pass(16); Assert.Equal("still", r.Take());
        r.Pass(15); Assert.Equal("goodbye", r.Take()); Assert.True(r.IsOver);

        r.Begin(); r.Talk.Heard(null); r.Busy = true; r.Take();
        r.Pass(9 * 60); Assert.Equal("", r.Take());
        r.Pass(61); Assert.Equal("goodbye", r.Take());

        r.Busy = false; r.Begin(); r.Take(); r.Talk.Close(); r.Speaking = true; r.Pass(3);
        Assert.False(r.IsOver); r.Speaking = false; r.Pass(1); Assert.True(r.IsOver); // Said to the end.
    }

    [Fact]
    public async Task AfterATalkNothingMoreIsSent()
    {
        foreach (var talked in new[] { true, false })
        {
            var log = new List<string>();
            SynchronizationContext.SetSynchronizationContext(null);
            var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
            var center = new AlertCenter(new AppSettings(null) { PhoneAlerts = true, CallOnlyWhenAsked = false, QuietFrom = 0, QuietTo = 6 }, new()
            {
                Now = () => now, Idle = () => TimeSpan.FromHours(4), IsDark = () => true, IsFullScreen = () => false, IsPhoneOpen = () => false, MayCall = () => true,
                Call = a => { log.Add(a.Spoken); return Task.FromResult(CallResult.Answered); }, HasTalked = () => talked, Notify = (_, _) => { log.Add("push"); return Task.FromResult(true); },
            });
            center.Tick();
            center.Raise(new("a", AlertWay.Call, "Why.", "", "", ""));
            await Task.Yield();
            Assert.Equal(talked ? ["Why."] : ["Why.", "push"], log);
        }
    }
}
