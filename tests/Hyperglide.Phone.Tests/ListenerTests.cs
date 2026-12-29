using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
namespace Hyperglide.Phone.Tests;

/// <summary>The user rings Jarvis: against a stand-in for the service, with the phone's sound on a real socket.</summary>
public sealed class ListenerTests
{
    private const string Secret = "correct horse", Ask = "Digest realm=\"sip.linphone.org\", nonce=\"n1\", qop=\"auth\", algorithm=SHA-256";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private sealed class Service : IAsyncDisposable
    {
        private readonly TcpListener door = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly byte[] key = RandomNumberGenerator.GetBytes(30);
        private readonly Socket phone = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        private NetworkStream? wire;
        public readonly BlockingCollection<SipMessage> Got = [];
        public readonly ConcurrentQueue<string> States = [];
        public int Registers, Connections, Genuine;
        public bool RefuseOnce, StaleOnce;
        public Service() { door.Start(); phone.Bind(new IPEndPoint(IPAddress.Loopback, 0)); }

        public SipListener Listener(Func<CancellationToken, Task<(CallLine?, CancellationToken, string)>> onCall, string password = Secret, Action<CallLine>? answered = null, Action<bool, int>? ended = null, Action? ringBack = null) => new("jarvis", password, "jan")
        {
            StunServer = null, FirstRetry = TimeSpan.FromMilliseconds(100), RefusedRetry = TimeSpan.FromMilliseconds(100), OnCall = onCall, OnAnswered = answered, OnEnded = ended, OnRingBack = ringBack, OnState = (s, _) => States.Enqueue(s.ToString()),
            Connect = Open,
        };
        public async Task<(Stream, IPEndPoint)> Open(CancellationToken cancel)
        {
            var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)door.LocalEndpoint, cancel);
            var server = await door.AcceptTcpClientAsync(cancel);
            Connections++;
            wire = server.GetStream();
            _ = ServeAsync(wire);
            return (client.GetStream(), (IPEndPoint)client.Client.LocalEndPoint!);
        }
        private async Task ServeAsync(NetworkStream from)
        {
            try
            {
                while (await SipMessage.ReadAsync(from, stop.Token) is { } m)
                {
                    if (m.Method != "REGISTER") { if (m.Status != 100) Got.Add(m); continue; }
                    Registers++;
                    if (m["Authorization"] is not { } proof) { await Reply(m, "401 Unauthorized", ("WWW-Authenticate", Ask)); continue; }
                    if (StaleOnce) { StaleOnce = false; await Reply(m, "401 Unauthorized", ("WWW-Authenticate", Ask + ", stale=true")); continue; }
                    if (RefuseOnce) { RefuseOnce = false; await Reply(m, "403 Forbidden"); continue; }
                    var right = SipDigest.Answer([Ask], "jarvis", Secret, "REGISTER", "sip:sip.linphone.org", proof.Split("cnonce=\"")[1].Split('"')[0]);
                    if (proof == right) await Reply(m, "200 OK", ("Contact", m["Contact"] + ";expires=600")); else await Reply(m, "403 Forbidden");
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
        }
        private Task Reply(SipMessage to, string status, params (string, string)[] more) => Send(new() { First = "SIP/2.0 " + status, Headers = [.. new[] { "Via", "From", "To", "Call-ID", "CSeq" }.Select(n => (n, to[n]!)), .. more] });
        private Task Send(SipMessage m) => wire!.WriteAsync(m.Encode()).AsTask();
        public void Drop() => wire!.Dispose();
        public Task Ring(string id = "c1", string from = "jan", string profile = "RTP/SAVPF", string? header = null, string? tag = null, string at = "10.0.0.9") => Ask_("INVITE", id, from, header: header, tag: tag, at: at, body: $"v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=-\r\nc=IN IP4 127.0.0.1\r\nt=0 0\r\nm=audio {((IPEndPoint)phone.LocalEndPoint!).Port} {profile} 96 0 97\r\na=rtpmap:96 opus/48000/2\r\na=rtpmap:97 telephone-event/8000\r\n"
            + (profile.Contains('S') ? $"a=crypto:1 AEAD_AES_128_GCM inline:AAAA\r\na=crypto:3 {SrtpKey.Suite} inline:{Convert.ToBase64String(key)}\r\n" : "") + "m=video 5000 " + profile + " 98\r\na=rtpmap:98 VP8/90000\r\n");
        public Task Ask_(string method, string id = "c1", string from = "jan", string body = "", string? tag = null, string? header = null, string at = "10.0.0.9") => Send(new()
        {
            First = method + " sip:jarvis@127.0.0.1 SIP/2.0", Body = body,
            Headers = [("Via", "SIP/2.0/TLS proxy;branch=z9hG4bK1"), ("Via", "SIP/2.0/TLS phone;branch=z9hG4bK2"), ("Record-Route", "<sip:a.example;lr>, <sip:b.example;lr>"), ("From", header ?? $"<sip:{from}@sip.linphone.org>;tag=phone"),
                ("To", "<sip:jarvis@sip.linphone.org>" + (tag is null ? "" : ";tag=" + tag)), ("Call-ID", id), ("CSeq", "20 " + (method == "CANCEL" ? "INVITE" : method)), ("Contact", $"<sip:jan@{at}:5060;transport=tls>")],
        });
        public SipMessage Next() => Got.TryTake(out var m, Limit) ? m : throw new TimeoutException("States: " + string.Join(" ", States));
        /// <summary>Sends 20 ms of sound every 20 ms and counts what can be decrypted.</summary>
        public async Task Speak(SipMessage accepted, int packets)
        {
            var there = CallSound.Read(accepted.Body)!;
            using var theirs = new SrtpKey(there.Key);
            using var mine = new SrtpKey(key);
            var buffer = new byte[2000];
            for (int i = 0; i < packets; i++)
            {
                byte[] p = [0x80, 0, 0, (byte)i, 0, 0, (byte)(i * 160 >> 8), (byte)(i * 160), 9, 9, 9, 9, .. Enumerable.Repeat((byte)0x20, 160)];
                await phone.SendToAsync(mine.Protect(p), new IPEndPoint(IPAddress.Loopback, there.To.Port));
                using var limit = new CancellationTokenSource(Limit);
                var got = await phone.ReceiveFromAsync(buffer, new IPEndPoint(IPAddress.Any, 0), limit.Token);
                if (theirs.Open(buffer.AsSpan(0, got.ReceivedBytes)) is not null) Genuine++;
            }
        }
        public async Task Until(string state)
        {
            for (var end = DateTime.UtcNow + Limit; !States.Contains(state); await Task.Delay(10)) if (DateTime.UtcNow > end) throw new TimeoutException(string.Join(" ", States));
        }
        public ValueTask DisposeAsync() { stop.Cancel(); wire?.Dispose(); door.Dispose(); phone.Dispose(); return default; }
    }
    private static Func<CancellationToken, Task<(CallLine?, CancellationToken, string)>> Gives(CallLine line, CancellationToken hangUp = default) => _ => Task.FromResult<(CallLine?, CancellationToken, string)>((line, hangUp, ""));

    [Fact]
    public async Task TheUserRingsAndIsHeardBothWaysUntilTheyHangUp()
    {
        await using var s = new Service();
        using var stop = new CancellationTokenSource();
        var line = new CallLine();
        double loudest = 0;
        line.Sound += x => { foreach (var v in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(x.Span)) loudest = Math.Max(loudest, Math.Abs(v / 32768.0)); };
        var ended = new TaskCompletionSource<(bool, int)>();
        var running = s.Listener(Gives(line), ended: (a, h) => ended.SetResult((a, h))).RunAsync(stop.Token);
        await s.Until("Ready");
        await s.Ring();
        Assert.Equal(180, s.Next().Status);
        var ok = s.Next();
        Assert.Equal(200, ok.Status);
        Assert.Equal(2, ok.All("Via").Count());
        Assert.Equal("<sip:a.example;lr>, <sip:b.example;lr>", ok["Record-Route"]);
        var sdp = ok.Body.Split("\r\n");
        Assert.Contains(sdp, l => l.StartsWith("m=audio ") && l.EndsWith(" RTP/SAVPF 0 97"));
        Assert.Contains("m=video 0 RTP/SAVPF 98", sdp);
        Assert.Contains(sdp, l => l.StartsWith("a=crypto:3 "));
        var tag = SipMessage.Tag(ok["To"]);
        await s.Ask_("ACK", tag: tag);
        await s.Speak(ok, 40);
        Assert.Equal(40, s.Genuine);
        Assert.True(loudest > 0.05, loudest.ToString());
        await s.Ask_("BYE", tag: tag);
        Assert.Equal((200, "BYE"), (s.Next() is var bye ? bye.Status : 0, bye.Sequence.Method));
        var (answered, heard) = await ended.Task.WaitAsync(Limit);
        Assert.True(answered && heard >= 39, heard.ToString());
        stop.Cancel(); await running.WaitAsync(Limit);
        Assert.Empty(s.Got); // No BYE of ours after theirs.
    }

    [Fact]
    public async Task HeHangsUpTheWayTheCallCame()
    {
        await using var s = new Service();
        using var stop = new CancellationTokenSource();
        using var hangUp = new CancellationTokenSource();
        var running = s.Listener(Gives(new(), hangUp.Token)).RunAsync(stop.Token);
        await s.Until("Ready"); await s.Ring();
        s.Next(); var ok = s.Next(); await s.Ask_("ACK", tag: SipMessage.Tag(ok["To"]));
        await s.Ring("c2"); Assert.Equal(486, s.Next().Status); // One at a time.
        hangUp.Cancel();
        var bye = s.Next();
        Assert.Equal("BYE sip:jan@10.0.0.9:5060;transport=tls SIP/2.0", bye.First);
        Assert.Equal((ok["To"], "<sip:jan@sip.linphone.org>;tag=phone"), (bye["From"], bye["To"]));
        Assert.Equal(["<sip:a.example;lr>", "<sip:b.example;lr>"], bye.All("Route"));
        stop.Cancel(); await running.WaitAsync(Limit);
    }

    [Fact]
    public async Task OnlyTheUserIsAnsweredAndNothingGoesUnencrypted()
    {
        await using var s = new Service();
        using var stop = new CancellationTokenSource();
        int asked = 0; var back = new TaskCompletionSource();
        var running = s.Listener(_ => { asked++; return Task.FromResult<(CallLine?, CancellationToken, string)>((null, default, "480 Temporarily Unavailable")); }, ringBack: back.SetResult).RunAsync(stop.Token);
        await s.Until("Ready");
        await s.Ring("a", "eve"); Assert.Equal(603, s.Next().Status);
        await s.Ring("b", "jan@example.com>;x=<sip:jan"); Assert.Equal(603, s.Next().Status);
        await s.Ring("c", profile: "RTP/AVP"); Assert.Equal(486, s.Next().Status); await back.Task.WaitAsync(Limit);
        Assert.Equal(0, asked);
        await s.Ring("d"); Assert.Equal(180, s.Next().Status); Assert.Equal(480, s.Next().Status);
        Assert.Equal(1, asked);
        stop.Cancel(); await running.WaitAsync(Limit);
    }

    /// <summary>Anyone may choose the name shown beside their address, also one that looks like the user's address.</summary>
    [Theory]
    [InlineData("\"<sip:jan@sip.linphone.org>\" <sip:eve@sip.linphone.org>;tag=x")]
    [InlineData("\"a\\\" <sip:jan@sip.linphone.org>\" <sip:eve@sip.linphone.org>;tag=x")]
    [InlineData("<sip:jan>;tag=x")]
    [InlineData("jan;tag=x")]
    public async Task ANameThatLooksLikeTheUsersAddressOpensNothing(string header)
    {
        await using var s = new Service();
        using var stop = new CancellationTokenSource();
        var running = s.Listener(Gives(new())).RunAsync(stop.Token);
        await s.Until("Ready");
        await s.Ring("a", header: header); Assert.Equal(603, s.Next().Status);
        await s.Ring("b", header: "\"Jan, \\\"J\\\"\" <sip:jan@sip.linphone.org>;tag=x"); Assert.Equal(180, s.Next().Status); // The user, whatever they are called.
        stop.Cancel(); await running.WaitAsync(Limit);
    }

    [Fact]
    public async Task AnAccountThatWorkedIsNotGivenUpAfterOneRefusal()
    {
        await using var s = new Service();
        using var stop = new CancellationTokenSource();
        var running = s.Listener(Gives(new())).RunAsync(stop.Token);
        await s.Until("Ready"); s.States.Clear(); s.RefuseOnce = true; s.Drop();
        await s.Until("Ready");
        Assert.False(s.RefuseOnce); Assert.DoesNotContain("WrongAccount", s.States);
        s.States.Clear(); s.StaleOnce = true; int before = s.Connections; s.Drop();
        await s.Until("Ready");
        Assert.Equal((false, before + 1), (s.StaleOnce, s.Connections)); // Answered at once.
        stop.Cancel(); await running.WaitAsync(Limit);
    }

    [Fact]
    public async Task ThePhoneMayMoveAndAnOldCallIsNotANewOne()
    {
        await using var s = new Service();
        using var stop = new CancellationTokenSource();
        using var hangUp = new CancellationTokenSource();
        var running = s.Listener(Gives(new(), hangUp.Token)).RunAsync(stop.Token);
        await s.Until("Ready");
        await s.Ring("old", tag: "gone"); Assert.Equal(481, s.Next().Status);
        await s.Ring(); s.Next(); var tag = SipMessage.Tag(s.Next()["To"]); await s.Ask_("ACK", tag: tag);
        await s.Ring(tag: tag, at: "10.9.9.9"); Assert.Equal(200, s.Next().Status);
        hangUp.Cancel();
        Assert.Equal("BYE sip:jan@10.9.9.9:5060;transport=tls SIP/2.0", s.Next().First);
        stop.Cancel(); await running.WaitAsync(Limit);
    }

    [Fact]
    public async Task WhoGivesUpWhileTheVoiceWakesCanRingAgainAtOnce()
    {
        await using var s = new Service();
        using var stop = new CancellationTokenSource();
        int rings = 0; bool toldGone = false;
        var running = s.Listener(async gone =>
        {
            if (rings++ > 0) return (new CallLine(), default, "");
            try { await Task.Delay(Timeout.Infinite, gone); } catch (OperationCanceledException) { toldGone = true; }
            return (null, default, "480 Temporarily Unavailable");
        }).RunAsync(stop.Token);
        await s.Until("Ready"); await s.Ring(); s.Next();
        await s.Ask_("CANCEL"); s.Next(); s.Next();
        await Task.Delay(100);
        await s.Ring("c2"); Assert.Equal(180, s.Next().Status); Assert.Equal(200, s.Next().Status);
        Assert.True(toldGone);
        stop.Cancel(); await running.WaitAsync(Limit);
    }

    [Fact]
    public async Task AVoiceThatFailsEndsOnlyTheCall()
    {
        var settings = new AppSettings(null) { JarvisSipName = "jarvis", UserSipName = "jan" };
        Func<Task<float[]?>> voice = () => throw new InvalidOperationException();
        using var calls = new PhoneCalls(settings, new Secrets(), _ => voice());
        calls.SavePassword(Secret);
        Assert.Equal((CallResult.Silent, CallPhase.Idle), (await calls.TryAsync(), calls.Phase));
        voice = () => new TaskCompletionSource<float[]?>().Task; // Hangs.
        var call = calls.TryAsync(); calls.HangUp();
        Assert.Equal(CallResult.Cancelled, await call.WaitAsync(Limit));
        Assert.Equal(CallPhase.Idle, calls.Phase);
    }

    [Fact]
    public async Task ACallTakenBackIsNotAnswered()
    {
        await using var s = new Service();
        using var stop = new CancellationTokenSource();
        var gate = new TaskCompletionSource<(CallLine?, CancellationToken, string)>(); var ended = new TaskCompletionSource<bool>();
        var running = s.Listener(_ => gate.Task, ended: (a, _) => ended.SetResult(a)).RunAsync(stop.Token);
        await s.Until("Ready"); await s.Ring(); s.Next();
        await s.Ask_("CANCEL");
        Assert.Equal(new[] { 200, 487 }, new[] { s.Next().Status, s.Next().Status });
        gate.SetResult((new(), default, ""));
        Assert.False(await ended.Task.WaitAsync(Limit));
        stop.Cancel(); await running.WaitAsync(Limit);
        Assert.Empty(s.Got);
    }

    [Fact]
    public async Task AWrongPasswordIsTriedOnceAndALostConnectionAgain()
    {
        await using (var s = new Service())
        {
            await s.Listener(Gives(new()), "wrong").RunAsync(default).WaitAsync(Limit);
            Assert.Equal((2, 1, "WrongAccount"), (s.Registers, s.Connections, s.States.Last()));
        }
        await using (var s = new Service())
        {
            using var stop = new CancellationTokenSource();
            var running = s.Listener(Gives(new())).RunAsync(stop.Token);
            await s.Until("Ready"); s.States.Clear(); s.Drop();
            await s.Until("Ready");
            Assert.Equal(2, s.Connections);
            stop.Cancel(); await running.WaitAsync(Limit);
        }
    }

    /// <summary>He names just what is still to be filled in, and never what is there.</summary>
    [Fact] public void WhatIsMissingForACallIsNamed()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var settings = new AppSettings(Path.Combine(folder.FullName, "settings.json")) { UserSipName = "", JarvisSipName = "", ReceiveCalls = false };
            using var calls = new PhoneCalls(settings, new Secrets(), _ => Task.FromResult<float[]?>([0]));
            string[] all = ["user", "jarvis", "password", "same"];
            void Lacks(params string[] parts)
            {
                foreach (var p in all) Assert.Equal(parts.Contains(p), calls.Missing?.Contains(L10n.Tr("phone.call.missing." + p)) == true);
                Assert.Equal(parts.Length == 0, calls.IsReady);
            }
            Lacks("user", "jarvis", "password");
            settings.UserSipName = "zenon-test";
            Lacks("jarvis", "password");
            settings.JarvisSipName = "zenon-test";
            Lacks("password", "same");
            Assert.DoesNotContain("zenon-test", calls.Missing);
            settings.JarvisSipName = "jarvis-test";
            calls.SavePassword("synthetic");
            Lacks();
            Assert.Null(calls.Missing);
        }
        finally { folder.Delete(true); }
    }

    private sealed class Secrets : ISecretStore
    {
        private readonly Dictionary<string, string> all = [];
        public string? Read(string name) => all.GetValueOrDefault(name);
        public void Write(string name, string value) => all[name] = value;
        public void Delete(string name) => all.Remove(name);
    }

    [Fact]
    public async Task WithoutThePasswordNoCallIsTakenAnyMore()
    {
        await using var s = new Service();
        var settings = new AppSettings(null) { JarvisSipName = "jarvis", UserSipName = "jan", ReceiveCalls = true, TalkInCalls = true };
        using var calls = new PhoneCalls(settings, new Secrets(), _ => Task.FromResult<float[]?>([0]))
        {
            CanTalk = () => true, OnTalk = (_, _) => { }, ListenAfter = TimeSpan.Zero,
            MakeListener = l => new("jarvis", Secret, "jan") { Connect = s.Open, StunServer = null, OnCall = l.OnCall, OnAnswered = l.OnAnswered, OnEnded = l.OnEnded, OnRingBack = l.OnRingBack, OnState = l.OnState },
        };
        async Task Until(CallReception state) { for (int i = 0; i < 500 && calls.Reception != state; i++) await Task.Delay(10); Assert.Equal(state, calls.Reception); }
        calls.SavePassword(Secret);
        await Until(CallReception.Ready);
        calls.SavePassword("");
        Assert.Equal(CallReception.Off, calls.Reception);
        calls.SavePassword(Secret); // And back again.
        await Until(CallReception.Ready);
        settings.ReceiveCalls = false; calls.Listen();
        Assert.Equal(CallReception.Off, calls.Reception);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheAppTalksWithWhoeverRangOrTurnsThemAway(bool canTalk)
    {
        await using var s = new Service();
        var file = Path.Combine(Path.GetTempPath(), "hyperglide-test-" + Guid.NewGuid().ToString("N"), "settings.json");
        var settings = new AppSettings(file) { JarvisSipName = "jarvis", UserSipName = "jan", ReceiveCalls = true };
        var talked = new TaskCompletionSource<string>(); var over = new TaskCompletionSource();
        using var calls = new PhoneCalls(settings, new Secrets(), _ => Task.FromResult<float[]?>([0]))
        {
            CanTalk = () => canTalk, OnTalk = (_, why) => talked.SetResult(why), OnTalkEnded = over.SetResult, ListenAfter = TimeSpan.Zero,
            MakeListener = l => new("jarvis", Secret, "jan") { Connect = s.Open, StunServer = null, OnCall = l.OnCall, OnAnswered = l.OnAnswered, OnEnded = l.OnEnded, OnRingBack = l.OnRingBack, OnState = (x, d) => { l.OnState!(x, d); s.States.Enqueue(x.ToString()); } },
        };
        calls.SavePassword(Secret);
        Assert.Equal(CallReception.Off, calls.Reception); // Not without talking in calls.
        settings.TalkInCalls = true; calls.Listen();
        await s.Until("Ready"); await s.Ring();
        s.Next(); var last = s.Next();
        if (!canTalk) { Assert.Equal((480, CallPhase.Idle), (last.Status, calls.Phase)); return; }
        Assert.Equal("", await talked.Task.WaitAsync(Limit));
        Assert.Equal(CallPhase.Answered, calls.Phase);
        Assert.Equal(CallResult.Cancelled, await calls.TalkAsync()); // On the phone already.
        calls.HangUp();
        Assert.Equal("BYE", s.Next().Method);
        await over.Task.WaitAsync(Limit);
        settings.ReceiveCalls = false; calls.Listen();
        for (int i = 0; i < 200 && (calls.Phase, calls.Reception) != (CallPhase.Idle, CallReception.Off); i++) await Task.Delay(10);
        Assert.Equal((CallPhase.Idle, CallReception.Off, CallResult.Answered), (calls.Phase, calls.Reception, calls.Last));
    }
}
