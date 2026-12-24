using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
namespace Hyperglide.Phone.Tests;

public sealed partial class CallTests
{
    private const string Secret = "correct horse";
    private static byte[] Hex(string text) => Convert.FromHexString(text);

    // ---- Against the published examples

    [Fact]
    public void TheKeysAreThoseOfRfc3711()
    {
        using var root = Aes.Create();
        root.Key = Hex("E1F97A0D3E018BE0D64FA32C06DE4139");
        var salt = Hex("0EC675AD498AFEEBB6960B3AABE6");
        Assert.Equal("C61E7A93744F39EE10734AFE3FF7A087", Convert.ToHexString(SrtpKey.Derive(root, salt, 0, 16)));
        Assert.Equal("CEBE321F6FF7716B6FD4AB49AF256A156D38BAA4", Convert.ToHexString(SrtpKey.Derive(root, salt, 1, 20)));
        Assert.Equal("30CBBC08863D8C85D49DB34A9AE1", Convert.ToHexString(SrtpKey.Derive(root, salt, 2, 14)));
    }

    [Theory]
    [InlineData("MD5", "8ca523f5e9506fed4657c9700eebdbec")]
    [InlineData("SHA-256", "753927fa0e85d155564e2e272a28d1802ca10daf4496794697cf8db5856cb6c1")]
    public void ThePasswordIsProvenAsInRfc7616(string algorithm, string response)
    {
        var ask = $"Digest realm=\"http-auth@example.org\", qop=\"auth, auth-int\", algorithm={algorithm}, nonce=\"7ypf/xlj9XXwfDPEoM4URrv/xwf94BcCAzFZH4GiTo0v\", opaque=\"FQhe/qaU925kfnzjCev0ciny7QMkPqMAFRtzCUYo5tdS\"";
        var answer = SipDigest.Answer([ask], "Mufasa", "Circle of Life", "GET", "/dir/index.html", "f2/wE4q74E6zIJEtWaHKaf5wv/H5QzzpXusqGemxURZJ");
        Assert.Contains($"response=\"{response}\"", answer);
        Assert.DoesNotContain("Circle", answer);
    }

    [Fact]
    public void TheAddressFromOutsideIsRead()
    {
        var ask = new byte[20]; BinaryPrimitives.WriteUInt32BigEndian(ask.AsSpan(4), 0x2112A442);
        byte[] answer = [1, 1, 0, 12, .. ask[4..], 0, 0x20, 0, 8, 0, 1, 0xA1, 0x47, 0xE1, 0x12, 0xA6, 0x43];
        Assert.Equal(new(IPAddress.Parse("192.0.2.1"), 32853), CallSound.Mapped(answer, ask)); // RFC 5769.
        answer[9] ^= 1;
        Assert.Null(CallSound.Mapped(answer, ask));
    }

    [Fact]
    public void NamesAreTakenAsTheyArePasted()
    {
        Assert.Equal("jan", PhoneCalls.Name(" sip:Jan@sip.linphone.org "));
        Assert.Equal("jan-jarvis", PhoneCalls.Name("jan-jarvis"));
        foreach (var bad in new[] { "", "a b", "jan@example.com", "jan>\r\nX: y" }) Assert.Null(PhoneCalls.Name(bad));
    }

    // ---- Whole calls against a stand-in for the service and the phone

    [Fact]
    public async Task OnlyTheSavedAccountIsEverRung()
    {
        await using var s = new Service { OnInvite = (s, m) => s.Reply(m, "302 Moved Temporarily", ("Contact", "<sip:eve@sip.linphone.org>")) };
        Assert.Equal(CallResult.Refused, await s.Call().RunAsync(new CallLine(), default)); // Sent elsewhere by the service, he doesn't follow.
        Assert.All(s.Got.Where(m => m.Method == "INVITE"), m => Assert.Equal("INVITE sip:jan@sip.linphone.org SIP/2.0", m.First));
        Assert.DoesNotContain(s.Got, m => m.First.Contains("eve"));
    }

    private sealed class Service : IAsyncDisposable
    {
        public readonly List<SipMessage> Got = [];
        public readonly Socket Phone = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        public Func<Service, SipMessage, Task> OnInvite = (_, _) => Task.CompletedTask;
        public int Packets, Genuine;
        /// <summary>How long the service says nothing at all.</summary>
        public TimeSpan Slow;
        /// <summary>What the phone sends for its n-th packet: number, time, kind and sound.</summary>
        public Func<int, (ushort, uint, byte, byte[])>? Sends;
        public readonly List<byte> Heard = [];
        private readonly byte[] key = RandomNumberGenerator.GetBytes(30);
        private readonly CancellationTokenSource stop = new();
        private readonly Pipe there = new(), back = new();
        public string Methods => string.Join(" ", Got.Select(m => m.Method));

        private sealed class Both(Stream read, Stream write) : Stream
        {
            public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
            public override long Length => 0; public override long Position { get; set; }
            public override void Flush() { } public override int Read(byte[] b, int o, int c) => read.Read(b, o, c);
            public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken c = default) => read.ReadAsync(b, c);
            public override void Write(byte[] b, int o, int c) => write.Write(b, o, c);
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken c = default) => write.WriteAsync(b, c);
            public override Task FlushAsync(CancellationToken c) => write.FlushAsync(c);
            public override long Seek(long o, SeekOrigin s) => 0; public override void SetLength(long v) { }
        }

        public SipCall Call(string password = Secret, double ring = 5, Action? ringing = null, Action? answered = null) => new("jarvis", password, "jan")
        {
            OnRinging = ringing, OnAnswered = answered,
            StunServer = null, RingFor = TimeSpan.FromSeconds(ring),
            Connect = cancel => { _ = Task.Run(ServeAsync, cancel); return Task.FromResult<(Stream, IPEndPoint)>((new Both(back.Reader.AsStream(), there.Writer.AsStream()), new(IPAddress.Loopback, 5555))); },
        };

        private async Task ServeAsync()
        {
            Phone.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            var stream = there.Reader.AsStream();
            while (await SipMessage.ReadAsync(stream, stop.Token) is { } m)
            {
                lock (Got) Got.Add(m);
                if (m.Method == "INVITE")
                {
                    if (m["Proxy-Authorization"] is not { } proof) { await Reply(m, "407 Proxy Authentication Required", ("Proxy-Authenticate", "Digest realm=\"sip.linphone.org\", nonce=\"n1\", qop=\"auth\", algorithm=SHA-256")); continue; }
                    var client = proof.Split("cnonce=\"")[1].Split('"')[0];
                    var right = SipDigest.Answer(["Digest realm=\"sip.linphone.org\", nonce=\"n1\", qop=\"auth\", algorithm=SHA-256"], "jarvis", Secret, "INVITE", "sip:jan@sip.linphone.org", client);
                    if (proof != right) { await Reply(m, "403 Forbidden"); continue; }
                    await Task.Delay(Slow); await Reply(m, "100 Trying");
                    _ = OnInvite(this, m);
                }
                else if (m.Method is "BYE" or "CANCEL")
                {
                    await Reply(m, "200 OK");
                    if (m.Method == "CANCEL") await Reply(Got.Last(g => g.Method == "INVITE"), "487 Request Terminated");
                }
            }
        }

        public async Task Reply(SipMessage to, string status, params (string, string)[] more)
        {
            var headers = to.All("Via").Select(v => ("Via", v)).Concat(new[] { "From", "Call-ID", "CSeq" }.Select(n => (n, to[n]!))).Append(("To", to["To"] + ";tag=phone")).Concat(more);
            await back.Writer.WriteAsync(new SipMessage { First = "SIP/2.0 " + status, Headers = [.. headers] }.Encode());
        }
        public async Task Pick(SipMessage invite, bool encrypted = true)
        {
            await Reply(invite, "180 Ringing");
            var body = $"v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=-\r\nc=IN IP4 127.0.0.1\r\nt=0 0\r\nm=audio {((IPEndPoint)Phone.LocalEndPoint!).Port} RTP/{(encrypted ? "S" : "")}AVP 0\r\na=crypto:1 {SrtpKey.Suite} inline:{Convert.ToBase64String(key)}\r\n";
            await back.Writer.WriteAsync(new SipMessage
            {
                First = "SIP/2.0 200 OK", Body = body,
                Headers = [("v", invite["Via"]!), ("f", invite["From"]!), ("t", invite["To"] + ";tag=phone"), ("i", invite["Call-ID"]!), ("CSeq", invite["CSeq"]!),
                    ("Record-Route", "<sip:a.example;lr>, <sip:b.example;lr>"), ("m", "<sip:jan@10.0.0.9:5060;transport=tls>")],
            }.Encode());
            _ = Listen(invite);
        }
        private async Task Listen(SipMessage invite)
        {
            using var theirs = new SrtpKey(CallSound.Read(invite.Body)!.Key);
            using var mine = new SrtpKey(key);
            var buffer = new byte[2000];
            var packet = new byte[172]; packet[0] = 0x80;
            try
            {
                while (true)
                {
                    var got = await Phone.ReceiveFromAsync(buffer, new IPEndPoint(IPAddress.Any, 0), stop.Token);
                    Packets++;
                    if (theirs.Open(buffer.AsSpan(0, got.ReceivedBytes)) is { } where) { Genuine++; Heard.AddRange(buffer.AsSpan(0, got.ReceivedBytes)[where]); }
                    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)Packets);
                    if (Sends is null) { await Phone.SendToAsync(mine.Protect(packet), got.RemoteEndPoint); continue; }
                    var (number, time, kind, sound) = Sends(Packets - 1);
                    byte[] p = [0x80, kind, 0, 0, 0, 0, 0, 0, 9, 9, 9, 9, .. sound];
                    BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(2), number); BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(4), time);
                    var closed = mine.Protect(p);
                    await Phone.SendToAsync(closed, got.RemoteEndPoint);
                    if (Packets % 10 == 0) await Phone.SendToAsync(closed, got.RemoteEndPoint); // Now and then twice.
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }
        public async Task Ask(SipMessage invite, string method, string body) => await back.Writer.WriteAsync(new SipMessage
        {
            First = method + " sip:jarvis@127.0.0.1 SIP/2.0", Body = body, Headers = [("Via", "SIP/2.0/TLS x;branch=z9hG4bKr"), ("From", invite["To"] + ";tag=phone"), ("To", invite["From"]!), ("Call-ID", invite["Call-ID"]!), ("CSeq", "6 " + method)],
        }.Encode());
        public string Answer(string direction) => $"v=0\r\nc=IN IP4 127.0.0.1\r\nm=audio {((IPEndPoint)Phone.LocalEndPoint!).Port} RTP/SAVP 0\r\na={direction}\r\na=crypto:1 {SrtpKey.Suite} inline:{Convert.ToBase64String(key)}\r\n";
        public async Task HangUp(SipMessage invite) => await back.Writer.WriteAsync(new SipMessage
        {
            First = "BYE sip:jarvis@127.0.0.1 SIP/2.0", Headers = [("Via", "SIP/2.0/TLS x;branch=z9hG4bKq"), ("From", invite["To"] + ";tag=phone"), ("To", invite["From"]!), ("Call-ID", invite["Call-ID"]!), ("CSeq", "7 BYE")],
        }.Encode());
        public ValueTask DisposeAsync() { stop.Cancel(); Phone.Dispose(); return default; }
    }

    [Fact]
    public async Task ItRingsSpeaksAndHangsUp()
    {
        await using var s = new Service { OnInvite = (s, m) => s.Pick(m) };
        var call = s.Call();
        Assert.Equal(CallResult.Answered, await call.RunAsync(CallLine.Saying(new float[800]), default));
        Assert.True(call.HeardPhone, call.Detail);
        Assert.InRange(s.Genuine, 150, 210); // About 4.2 s in packets of 20 ms.
        Assert.Equal(s.Packets, s.Genuine);
        Assert.Equal("INVITE ACK INVITE ACK BYE", s.Methods);
        var bye = s.Got[^1];
        Assert.Equal(("BYE sip:jan@10.0.0.9:5060;transport=tls SIP/2.0", "3 BYE"), (bye.First, bye["CSeq"]));
        Assert.Equal(["<sip:b.example;lr>", "<sip:a.example;lr>"], bye.All("Route"));
        Assert.All(s.Got, m => Assert.DoesNotContain(Secret, System.Text.Encoding.UTF8.GetString(m.Encode())));
    }

    [Fact]
    public async Task UnansweredItIsTakenBack()
    {
        await using var s = new Service { OnInvite = (s, m) => s.Reply(m, "180 Ringing") };
        Assert.Equal(CallResult.NoAnswer, await s.Call(ring: 0.5).RunAsync(CallLine.Saying(new float[80]), default));
        Assert.Equal("INVITE ACK INVITE CANCEL ACK", s.Methods);
    }

    [Fact]
    public async Task StoppedBeforeTheServiceAnswersItIsStillTakenBack()
    {
        await using var s = new Service { Slow = TimeSpan.FromMilliseconds(600), OnInvite = (s, m) => s.Reply(m, "180 Ringing") };
        using var stop = new CancellationTokenSource(200);
        Assert.Equal(CallResult.Cancelled, await s.Call().RunAsync(CallLine.Saying(new float[80]), stop.Token));
        Assert.Equal("INVITE ACK INVITE CANCEL ACK", s.Methods);
    }

    [Fact]
    public async Task TheUserCanStopItAndHangUpOnThePhone()
    {
        await using (var s = new Service { OnInvite = (s, m) => s.Reply(m, "180 Ringing") })
        {
            using var stop = new CancellationTokenSource(400);
            Assert.Equal(CallResult.Cancelled, await s.Call().RunAsync(CallLine.Saying(new float[80]), stop.Token));
            Assert.Contains("CANCEL", s.Methods);
        }
        await using (var s = new Service { OnInvite = async (s, m) => { await s.Pick(m); await Task.Delay(500); await s.HangUp(m); } })
        {
            Assert.Equal(CallResult.Answered, await s.Call().RunAsync(CallLine.Saying(new float[80000]), default));
            Assert.DoesNotContain("BYE", s.Methods);
        }
    }

    [Theory]
    [InlineData("486 Busy Here", CallResult.Declined)]
    [InlineData("404 Not Found", CallResult.NoSuchPhone)]
    [InlineData("480 Temporarily Unavailable", CallResult.PhoneOffline)]
    [InlineData("488 Not Acceptable Here", CallResult.Refused)]
    public async Task ARefusalSaysWhy(string status, CallResult expected)
    {
        await using var s = new Service { OnInvite = (s, m) => s.Reply(m, status) };
        Assert.Equal(expected, await s.Call().RunAsync(CallLine.Saying(new float[80]), default));
        Assert.Equal("INVITE ACK INVITE ACK", s.Methods);
    }

    [Fact]
    public async Task AWrongPasswordIsTriedOnceAndNothingGoesUnencrypted()
    {
        await using (var s = new Service())
        {
            Assert.Equal(CallResult.WrongAccount, await s.Call("wrong").RunAsync(CallLine.Saying(new float[80]), default));
            Assert.Equal("INVITE ACK INVITE ACK", s.Methods);
        }
        await using (var s = new Service { OnInvite = (s, m) => s.Pick(m, encrypted: false) })
        {
            Assert.Equal(CallResult.Silent, await s.Call().RunAsync(CallLine.Saying(new float[80]), default));
            Assert.Equal((0, "INVITE ACK INVITE ACK BYE"), (s.Packets, s.Methods));
        }
    }
}
