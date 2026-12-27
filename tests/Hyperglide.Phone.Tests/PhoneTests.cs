using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
namespace Hyperglide.Phone.Tests;

public sealed class PhoneTests
{
    private const string Pin = "482915", Host = "dom.tail1.ts.net", Owner = "me@example.com";
    private sealed class Rig
    {
        public DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        public string? Saved;
        public PhoneAccess Open() => new(() => Saved, s => Saved = s, () => Saved = null, () => Now);
    }

    // ---- Pairing and the PIN

    [Fact]
    public void ACodePairsOnceAndThePinOpens()
    {
        var r = new Rig(); var a = r.Open();
        var code = a.NewCode().Text;
        Assert.Equal(PairResult.WeakPin, a.Pair(code, "123456", out _));
        Assert.Equal(PairResult.Paired, a.Pair(code.ToLower().Insert(4, "-"), Pin, out var phone));
        Assert.Equal(PairResult.NoCode, a.Pair(code, Pin, out _));
        a = r.Open(); // After a restart.
        Assert.Equal(EnterResult.Entered, a.Enter(phone, Pin, out var session, out _));
        Assert.True(a.IsOpen(phone, session));
        Assert.False(a.IsOpen("other", session));
        Assert.Equal(EnterResult.NotPaired, a.Enter("other", Pin, out _, out _));
        Assert.DoesNotContain(phone, r.Saved); Assert.DoesNotContain(Pin, r.Saved);
        r.Now += PhoneAccess.Idle + TimeSpan.FromSeconds(1);
        Assert.False(a.IsOpen(phone, session));
    }

    [Fact]
    public void CodesExpireAndCantBeGuessed()
    {
        var r = new Rig(); var a = r.Open();
        var code = a.NewCode().Text;
        for (int i = 0; i < PhoneAccess.CodeTries; i++) Assert.Equal(PairResult.WrongCode, a.Pair("AAAAAAAA", Pin, out _));
        Assert.Equal(PairResult.NoCode, a.Pair(code, Pin, out _));
        code = a.NewCode().Text;
        r.Now += PhoneAccess.CodeLife;
        Assert.Equal(PairResult.NoCode, a.Pair(code, Pin, out _));
    }

    [Fact]
    public void WrongPinsLockAndThenRemove()
    {
        var r = new Rig(); var a = r.Open();
        a.Pair(a.NewCode().Text, Pin, out var phone);
        Assert.Equal(EnterResult.WrongPin, a.Enter(phone, "000001", out _, out int left));
        Assert.Equal(4, left);
        for (int i = 0; i < 3; i++) a.Enter(phone, "000001", out _, out _);
        Assert.Equal(EnterResult.Locked, a.Enter(phone, "000001", out _, out _));
        a = r.Open(); // A restart doesn't help.
        Assert.Equal(EnterResult.Locked, a.Enter(phone, Pin, out _, out _));
        for (int i = 0; i < 10; i++) { r.Now += PhoneAccess.LockTime; a.Enter(phone, "000001", out _, out _); }
        Assert.False(a.IsPaired);
        Assert.Null(r.Saved);
    }

    [Theory]
    [InlineData("12345", true), InlineData("111111", true), InlineData("654321", true), InlineData("48291a", true), InlineData("482915", false), InlineData("112233", false)]
    public void WeakPins(string pin, bool weak) => Assert.Equal(weak, PhoneAccess.IsWeak(pin));

    // ---- Tailscale

    private sealed class FakeTailscale
    {
        public string State = "Running", Serve = "{}";
        public bool Certificates = true, IsGone;
        public readonly List<string> Calls = [];
        public Tailscale Make() => new((args, _) =>
        {
            var line = string.Join(' ', args); Calls.Add(line);
            if (IsGone) return Task.FromResult<Tailscale.Result?>(new(1, "", "failed to connect to local tailscaled"));
            if (line == "status --json") return Done($$"""{"BackendState":"{{State}}","Self":{"DNSName":"{{Host}}.","UserID":7},"User":{"7":{"LoginName":"{{Owner}}"} },"CertDomains":{{(Certificates ? $"[\"{Host}\"]" : "null")}} }""");
            if (line == "serve status --json") return Done(Serve);
            Serve = line.EndsWith(" off") ? "{}" : Serving(args[^1]);
            return Done("");
        });
        public static string Serving(string to, string funnel = "") => """{"TCP":{"443":{"HTTPS":true}},"Web":{"HOST:443":{"Handlers":{"/":{"Proxy":"TARGET"}}}}FUNNEL}""".Replace("HOST", Host).Replace("TARGET", to).Replace("FUNNEL", funnel);
        private static Task<Tailscale.Result?> Done(string output) => Task.FromResult<Tailscale.Result?>(new(0, output, ""));
    }

    [Fact]
    public async Task ItServesOnlyWhereNothingElseIsAndNeverInPublic()
    {
        var f = new FakeTailscale(); var t = f.Make();
        Assert.Equal(ServeResult.Serving, await t.ServeAsync(Host, 5));
        Assert.Contains("serve --bg --yes --https=443 http://127.0.0.1:5", f.Calls);
        f.Serve = FakeTailscale.Serving("http://127.0.0.1:3000");
        Assert.Equal(ServeResult.Taken, await t.ServeAsync(Host, 5));
        await t.StopServingAsync(Host, 5);
        Assert.Contains("3000", f.Serve);
        f.Serve = FakeTailscale.Serving("http://127.0.0.1:5", $$""","AllowFunnel":{"{{Host}}:443":true}""");
        Assert.Equal(ServeResult.Public, await t.ServeAsync(Host, 5));
        Assert.DoesNotContain(f.Calls, c => c.Contains("funnel"));
    }

    // ---- The page

    private static int FreePort() { using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); return ((IPEndPoint)l.LocalEndpoint).Port; }
    private static HttpClient Client(int port, string? owner = Owner, string host = Host)
    {
        var c = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = new($"http://127.0.0.1:{port}") };
        c.DefaultRequestHeaders.Host = host;
        if (owner is not null) c.DefaultRequestHeaders.Add("Tailscale-User-Login", owner);
        return c;
    }
    private static HttpRequestMessage Post(string path, object body, string? cookie = null, string origin = "https://" + Host)
    {
        var m = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        m.Headers.Add("Origin", origin);
        if (cookie is not null) m.Headers.Add("Cookie", cookie);
        return m;
    }
    private static async Task<string> Result(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result").GetString()!;
    private static async Task<ClientWebSocket> Line(int port, string cookie, string session, string origin = "https://" + Host)
    {
        var s = new ClientWebSocket();
        s.Options.SetRequestHeader("Host", Host); s.Options.SetRequestHeader("Origin", origin); s.Options.SetRequestHeader("Cookie", cookie); s.Options.SetRequestHeader("Tailscale-User-Login", Owner);
        await s.ConnectAsync(new($"ws://127.0.0.1:{port}/api/live"), default);
        await s.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { session })), WebSocketMessageType.Text, true, default);
        return s;
    }
    private static async Task<(string Text, string? Closed)> Next(ClientWebSocket s)
    {
        using var limit = new CancellationTokenSource(5000);
        var b = new byte[1000]; var r = await s.ReceiveAsync(b, limit.Token);
        return (Encoding.UTF8.GetString(b, 0, r.Count), r.MessageType == WebSocketMessageType.Close ? s.CloseStatusDescription : null);
    }

    [Fact]
    public async Task OnlyTheOwnerThroughTailscaleGetsIn()
    {
        var a = new Rig().Open(); int port = FreePort();
        await using var server = new PhoneServer(a, Host, Owner, port, _ => { });
        await server.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await Client(port).GetAsync("/")).StatusCode);
        foreach (var file in new[] { "/app.js", "/app.css", "/icon.png", "/manifest.webmanifest", "/worker.js", "/sound.js" }) Assert.NotEmpty(await Client(port).GetByteArrayAsync(file));
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(port, null).GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(port, "guest@example.com").GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(port, host: "evil.example").GetAsync("/")).StatusCode);
        var code = a.NewCode().Text;
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(port).SendAsync(Post("/api/pair", new { code, pin = Pin }, origin: "https://evil.example"))).StatusCode);
        Assert.False(a.IsPaired);
        await Assert.ThrowsAsync<WebSocketException>(() => Line(port, "", "", "https://evil.example"));
    }

    [Fact]
    public async Task APhonePairsTalksAndIsHungUp()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var f = new FakeTailscale(); var secrets = new Secrets(); int port = FreePort();
        using var center = new PhoneCenter(new AppSettings(), secrets, f.Make(), port);
        var lines = new List<PhoneLine>();
        center.Connected += l => { lock (lines) lines.Add(l); _ = l.SendAsync(new { type = "hello" }); };
        f.State = "NeedsLogin"; await center.SetOnAsync(true); Assert.Equal(PhonePhase.SignedOut, center.Status.Phase);
        f.State = "Running"; f.Certificates = false; await center.CheckAsync(); Assert.Equal(PhonePhase.NoCertificates, center.Status.Phase);
        Assert.Null(center.Invite());
        f.Certificates = true; await center.CheckAsync(); Assert.Equal(PhonePhase.Ready, center.Status.Phase);

        var client = Client(port);
        var paired = await client.SendAsync(Post("/api/pair", new { code = center.Invite()!.Code, pin = Pin }));
        Assert.Equal("Paired", await Result(paired));
        var set = paired.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("httponly", set); Assert.Contains("secure", set); Assert.Contains("samesite=strict", set);
        var cookie = set.Split(';')[0];
        Assert.Equal("WrongPin", await Result(await client.SendAsync(Post("/api/enter", new { pin = "000001" }, cookie))));
        var session = (await (await client.SendAsync(Post("/api/enter", new { pin = Pin }, cookie))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("session").GetString()!;

        Assert.Equal("pin", (await Next(await Line(port, cookie, "wrong"))).Closed);
        var first = await Line(port, cookie, session);
        Assert.Equal("""{"type":"hello"}""", (await Next(first)).Text);
        Assert.True(center.Status is { IsPaired: true, IsConnected: true });
        var heard = new TaskCompletionSource<int>(); lines[0].Sound += s => heard.TrySetResult(s.Length);
        await first.SendAsync(new byte[640], WebSocketMessageType.Binary, true, default);
        Assert.Equal(640, await heard.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        var second = await Line(port, cookie, session); // The same phone again: the old line goes.
        Assert.Equal("""{"type":"hello"}""", (await Next(second)).Text);
        Assert.Equal("elsewhere", (await Next(first)).Closed);
        center.Unpair();
        Assert.Equal("pin", (await Next(second)).Closed);
        Assert.Equal("NotPaired", await Result(await client.SendAsync(Post("/api/enter", new { pin = Pin }, cookie))));

        await center.SetOnAsync(false);
        Assert.Equal((PhonePhase.Off, "{}"), (center.Status.Phase, f.Serve));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/"));
    }

    // ---- What goes on over the page

    [Fact]
    public async Task ThePageTalksAndOnlyItsButtonApproves()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var f = new FakeTailscale(); int port = FreePort(); var now = DateTimeOffset.UtcNow;
        using var center = new PhoneCenter(new AppSettings(), new Secrets(), f.Make(), port);
        var desk = new PhoneDesk(center, () => now);
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        desk.OnText = t => log.Enqueue("text " + t); desk.OnTalk = l => log.Enqueue("talk " + (l is not null)); desk.OnAnswer = y => log.Enqueue("answer " + y); desk.OnStop = () => log.Enqueue("stop");
        center.Connected += desk.Take;
        await center.SetOnAsync(true);
        var client = Client(port);
        var cookie = (await client.SendAsync(Post("/api/pair", new { code = center.Invite()!.Code, pin = Pin }))).Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        async Task<ClientWebSocket> Open()
        {
            var session = (await (await client.SendAsync(Post("/api/enter", new { pin = Pin }, cookie))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("session").GetString()!;
            return await Line(port, cookie, session);
        }
        async Task<JsonElement> Read(ClientWebSocket s, string type)
        {
            while (true) { var (text, closed) = await Next(s); Assert.Null(closed); var j = JsonDocument.Parse(text).RootElement; if (j.GetProperty("type").GetString() == type) return j; }
        }
        async Task Send(ClientWebSocket s, object m) => await s.SendAsync(JsonSerializer.SerializeToUtf8Bytes(m), WebSocketMessageType.Text, true, default);
        async Task Logged(string what) { for (int i = 0; i < 200 && !log.Contains(what); i++) await Task.Delay(10); Assert.Contains(what, log); }

        desk.Say("jarvis", "Earlier.");
        var phone = await Open();
        var hello = await Read(phone, "hello");
        Assert.Equal("Earlier.", hello.GetProperty("said")[0].GetProperty("text").GetString());
        Assert.False(hello.GetProperty("pushes").GetBoolean());
        await Read(phone, "state");
        await Send(phone, new { type = "text", text = " Open Notepad " }); await Logged("text Open Notepad");
        await Send(phone, new { type = "talk", on = true }); await Logged("talk True");
        Assert.True((await Read(phone, "state")).GetProperty("talking").GetBoolean());

        desk.Ask("Pay?");
        var old = (await Read(phone, "state")).GetProperty("asks").GetProperty("id").GetString();
        desk.Ask("Pay 100?");
        var id = (await Read(phone, "state")).GetProperty("asks").GetProperty("id").GetString();
        await Send(phone, new { type = "answer", id = old, yes = true });
        await Send(phone, new { type = "answer", id, yes = false }); await Logged("answer False");
        Assert.DoesNotContain("answer True", log); // The tap was meant for the question before.
        desk.Answered();

        await Send(phone, new { type = "push", subscription = new { endpoint = "https://evil.example/x", keys = new { p256dh = "x", auth = "y" } } });
        Assert.False((await Read(phone, "pushes")).GetProperty("on").GetBoolean());
        await Send(phone, new { type = "push", subscription = new { endpoint = "https://web.push.apple.com/x", keys = new { p256dh = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", auth = "BTBZMqHH6r4Tts7J_aSIgg" } } });
        Assert.True((await Read(phone, "pushes")).GetProperty("on").GetBoolean());

        // Gone in the middle of a question: a minute later it counts as a no, if nobody is at the PC either.
        log.Clear(); desk.Ask("Delete?"); await Read(phone, "state");
        phone.Abort(); await Logged("talk False");
        for (int i = 0; i < 200 && desk.IsOpen; i++) await Task.Delay(10);
        now += PhoneDesk.GoneFor + TimeSpan.FromSeconds(1);
        desk.Tick(false); Assert.DoesNotContain("answer False", log);
        desk.Tick(true); Assert.Contains("answer False", log);
        center.Unpair();
        for (int i = 0; i < 200 && center.CanNotify; i++) await Task.Delay(10); // Removed on the UI thread.
        Assert.False(center.CanNotify);
    }

    [Fact]
    public async Task APublicAddressOrATakenPortStopsIt()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        int port = FreePort();
        var f = new FakeTailscale { Serve = FakeTailscale.Serving($"http://127.0.0.1:{port}", $$""","AllowFunnel":{"{{Host}}:443":true}""") };
        using var center = new PhoneCenter(new AppSettings(), new Secrets(), f.Make(), port);
        await center.SetOnAsync(true);
        Assert.Equal(PhonePhase.Public, center.Status.Phase);
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(port).GetAsync("/"));
        f.Serve = "{}";
        using var taken = new TcpListener(IPAddress.Loopback, port); taken.Start();
        await center.CheckAsync();
        Assert.Equal(PhonePhase.PortTaken, center.Status.Phase);
        f.Serve = FakeTailscale.Serving($"http://127.0.0.1:{port}"); // Left on by an earlier run.
        await center.CheckAsync();
        Assert.Equal((PhonePhase.PortTaken, "{}"), (center.Status.Phase, f.Serve)); // Whoever has the port doesn't get the page's address.
    }

    [Fact]
    public async Task AfterTheProgramNothingIsServed()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var f = new FakeTailscale(); int port = FreePort();
        using (var center = new PhoneCenter(new AppSettings(), new Secrets(), f.Make(), port))
        {
            await center.SetOnAsync(true);
            Assert.Contains($"{port}", f.Serve);
        }
        Assert.Equal("{}", f.Serve);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatWasServedIsTakenBackAlsoWhenTailscaleWasOffMeanwhile(bool restarts)
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var f = new FakeTailscale(); int port = FreePort(); var settings = new AppSettings(null);
        var center = new PhoneCenter(settings, new Secrets(), f.Make(), port);
        await center.SetOnAsync(true); Assert.Equal(PhonePhase.Ready, center.Status.Phase);
        f.IsGone = true;
        await center.CheckAsync(); Assert.Equal(PhonePhase.TailscaleOff, center.Status.Phase);
        await center.SetOnAsync(false);
        Assert.Equal(PhonePhase.Off, center.Status.Phase); Assert.Contains($"{port}", f.Serve);
        if (restarts) { center.Dispose(); center = new(settings, new Secrets(), f.Make(), port); }
        f.IsGone = false;
        center.Launch();
        for (int i = 0; i < 500 && settings.PhoneServedAt.Length > 0; i++) await Task.Delay(10);
        Assert.Equal(("{}", ""), (f.Serve, settings.PhoneServedAt));
        f.Calls.Clear(); center.Launch(); Assert.Empty(f.Calls); // Off and clean: Tailscale is left alone.
        center.Dispose();
    }

    [Fact]
    public async Task AnOpenPageHearsNothingOnceItsVisitIsOver()
    {
        var r = new Rig(); var a = r.Open(); int port = FreePort();
        var opened = new TaskCompletionSource<PhoneLine>();
        await using var server = new PhoneServer(a, Host, Owner, port, opened.SetResult);
        await server.StartAsync();
        var set = await Client(port).SendAsync(Post("/api/pair", new { code = a.NewCode().Text, pin = Pin }));
        var cookie = set.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        Assert.Equal(EnterResult.Entered, a.Enter(cookie[(cookie.IndexOf('=') + 1)..], Pin, out var session, out _));
        var page = await Line(port, cookie, session!);
        var line = await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await line.SendAsync(new { type = "a" });
        Assert.Equal("""{"type":"a"}""", (await Next(page)).Text);
        r.Now += PhoneAccess.Idle + TimeSpan.FromSeconds(1);
        await line.SendAsync(new { type = "secret" });
        Assert.Equal("pin", (await Next(page)).Closed);
    }

    private sealed class Secrets : ISecretStore
    {
        private readonly Dictionary<string, string> all = [];
        public string? Read(string name) => all.GetValueOrDefault(name);
        public void Write(string name, string value) => all[name] = value;
        public void Delete(string name) => all.Remove(name);
    }
}
