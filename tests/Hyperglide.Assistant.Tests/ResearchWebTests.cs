using System.Net;
using System.Net.Sockets;
using System.Text;
using Hyperglide.Assistant.Research;
namespace Hyperglide.Assistant.Tests;

public sealed class ResearchWebTests
{
    private const string Filler = "This sentence is only here so that the page has enough text to be a page.";
    private readonly FakeWeb web = new();
    private Task<WebPage> Read(string address) => new WebReader(web).ReadAsync(new(address), default);
    private async Task<string> Refused(string address) => (await Assert.ThrowsAsync<ToolException>(() => Read(address))).Message;

    [Theory]
    [InlineData("8.8.8.8", true)] [InlineData("93.184.216.34", true)] [InlineData("172.32.0.1", true)] [InlineData("100.128.0.1", true)] [InlineData("192.0.1.1", true)] [InlineData("223.255.255.1", true)]
    [InlineData("0.0.0.0", false)] [InlineData("10.1.2.3", false)] [InlineData("127.0.0.1", false)] [InlineData("127.8.8.8", false)] [InlineData("169.254.169.254", false)] [InlineData("172.16.0.1", false)] [InlineData("172.31.9.9", false)]
    [InlineData("192.168.1.1", false)] [InlineData("100.64.0.1", false)] [InlineData("192.0.0.1", false)] [InlineData("192.0.2.1", false)] [InlineData("198.18.0.1", false)] [InlineData("198.51.100.7", false)] [InlineData("203.0.113.7", false)]
    [InlineData("224.0.0.1", false)] [InlineData("240.0.0.1", false)] [InlineData("255.255.255.255", false)]
    [InlineData("2606:4700:4700::1111", true)] [InlineData("2a00:1450:401b::200e", true)] [InlineData("::ffff:8.8.8.8", true)] [InlineData("64:ff9b::8.8.8.8", true)]
    [InlineData("::", false)] [InlineData("::1", false)] [InlineData("::ffff:127.0.0.1", false)] [InlineData("::ffff:192.168.0.1", false)] [InlineData("::127.0.0.1", false)] [InlineData("64:ff9b::10.0.0.1", false)] [InlineData("64:ff9b:1::1", false)]
    [InlineData("fe80::1", false)] [InlineData("fe80::1%4", false)] [InlineData("fec0::1", false)] [InlineData("fc00::1", false)] [InlineData("fd12:3456::1", false)] [InlineData("ff02::1", false)]
    [InlineData("2001::1", false)] [InlineData("2001:db8::1", false)] [InlineData("2002:7f00:1::", false)] [InlineData("3fff::1", false)]
    public void OnlyAddressesOfTheInternetArePublic(string ip, bool isPublic) => Assert.Equal(isPublic, WebAddress.IsPublic(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")] [InlineData("ftp://example.com/x")] [InlineData("javascript:alert(1)")] [InlineData("data:text/plain,hi")] [InlineData(@"\\server\share")] [InlineData(@"C:\secret.txt")]
    [InlineData("http://user:pass@example.com/")] [InlineData("https://example.com@evil.com/")] [InlineData("https://example.com:8443/")] [InlineData("http://example.com:22/")] [InlineData("http://example.com:443/")]
    [InlineData("http://localhost/")] [InlineData("http://LOCALHOST./")] [InlineData("http://a.localhost/")] [InlineData("http://router/")] [InlineData("http://nas.local/")] [InlineData("http://db.internal/")] [InlineData("http://box.home.arpa/")] [InlineData("http://fritz.lan/")]
    [InlineData("http://127.0.0.1/")] [InlineData("http://2130706433/")] [InlineData("http://0x7f000001/")] [InlineData("http://0x7f.0.0.1/")] [InlineData("http://0177.0.0.1/")] [InlineData("http://127.1/")] [InlineData("http://0/")] [InlineData("http://3232235777/")]
    [InlineData("http://[::1]/")] [InlineData("http://[::ffff:127.0.0.1]/")] [InlineData("http://[::ffff:7f00:1]/")] [InlineData("http://[fd00::1]/")] [InlineData("http://169.254.169.254/latest/meta-data/")] [InlineData("http://１２７.0.0.1/")]
    public async Task NothingButPublicPagesIsOpened(string address)
    {
        Assert.Throws<ToolException>(() => WebAddress.Checked(address));
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return;
        await Assert.ThrowsAsync<ToolException>(() => new WebReader(web).ReadAsync(uri, default));
        Assert.Empty(web.Asked);
        // Nor by way of a page that leads there.
        web.To("https://example.com/", address);
        await Refused("https://example.com/");
        Assert.Single(web.Asked);
    }

    [Fact] public async Task ANameIsJudgedByTheAddressItReallyLeadsTo()
    {
        var connected = new List<IPEndPoint>();
        async Task<string> Get(params string[] ips)
        {
            using var reader = new WebReader(WebReader.Guarded((_, _) => Task.FromResult(ips.Select(IPAddress.Parse).ToArray()), (to, _) => { connected.Add(to); return to.Port == 443 ? throw new SocketException() : Task.FromResult<Stream>(new FakeConnection("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\n" + Filler)); }));
            return (await reader.ReadAsync(new("http://innocent.example.com/"), default)).Text;
        }
        foreach (var bad in new[] { "127.0.0.1", "192.168.0.10", "::ffff:10.0.0.1", "fe80::1", "::1" })
        {
            Assert.Contains("private", (await Assert.ThrowsAsync<ToolException>(() => Get(bad))).Message);
            await Assert.ThrowsAsync<ToolException>(() => Get("8.8.8.8", bad));
        }
        Assert.Empty(connected);
        Assert.Equal(Filler, await Get("8.8.8.8")); // Without https it falls back to http, over the same guard.
        Assert.Equal([443, 80], connected.Select(c => c.Port));
    }
    [Fact] public async Task APublicNumberOfThisNetworkIsNotOpened()
    {
        // A site sees the reader's IPv6 number and may lead to the device beside it.
        IPAddress[] mine = [IPAddress.Parse("2a02:a31a:1:2:3:4:5:6"), IPAddress.Parse("83.1.2.3")];
        async Task<string> Get(string ip)
        {
            using var reader = new WebReader(WebReader.Guarded((_, _) => Task.FromResult<IPAddress[]>([IPAddress.Parse(ip)]), (to, _) => to.Port == 443 ? throw new SocketException() : Task.FromResult<Stream>(new FakeConnection("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\n" + Filler)), () => mine));
            return (await reader.ReadAsync(new("http://innocent.example.com/"), default)).Text;
        }
        foreach (var bad in new[] { "2a02:a31a:1:2::1", "2a02:a31a:1:2:3:4:5:6", "83.1.2.3", "::ffff:83.1.2.3" }) Assert.Contains("private", (await Assert.ThrowsAsync<ToolException>(() => Get(bad))).Message);
        foreach (var good in new[] { "2a02:a31a:1:3::1", "83.1.2.4" }) Assert.Equal(Filler, await Get(good));
        Assert.Contains(IPAddress.Loopback, WebReader.OwnAddresses());
    }
    [Theory] [InlineData("//")] [InlineData("http://")] [InlineData("https://xn--a/")] [InlineData("http://a..b/")] [InlineData("https://[::1")] [InlineData("http:///x")]
    public async Task ABrokenRedirectIsAFailureOfTheSiteOnly(string to) { web.To("https://example.com/", to); await Refused("https://example.com/"); }

    [Fact] public async Task ANameThatChangesItsAddressIsCaughtOnTheNextConnection()
    {
        int asked = 0;
        using var reader = new WebReader(WebReader.Guarded((_, _) => Task.FromResult<IPAddress[]>([IPAddress.Parse(asked++ == 0 ? "8.8.8.8" : "127.0.0.1")]),
            (to, _) => Equals(to.Address, IPAddress.Loopback) ? throw new InvalidOperationException("connected to this PC") : to.Port == 443 ? throw new SocketException() : Task.FromResult<Stream>(new FakeConnection(""))));
        Assert.Contains("private", (await Assert.ThrowsAsync<ToolException>(() => reader.ReadAsync(new("http://rebind.example.com/"), default))).Message);
        Assert.Equal(2, asked);
    }

    [Fact] public async Task HttpBecomesHttpsAndRedirectsAreFollowedOnlySoFar()
    {
        web.To("https://example.com/a", "/b"); web.To("https://example.com/b", "http://www.example.com/c"); web.Html("https://www.example.com/c", $"<title>C</title><p>{Filler}");
        var page = await Read("http://example.com/a#part");
        Assert.Equal("https://www.example.com/c", page.Address.AbsoluteUri); Assert.Equal("C", page.Title);
        web.Else = u => { var r = new HttpResponseMessage(HttpStatusCode.Found); r.Headers.Location = new(u, "/x" + u.AbsolutePath); return r; };
        web.Asked.Clear();
        Assert.Contains("on and on", await Refused("https://loop.com/"));
        Assert.Equal(WebReader.MostRedirects + 1, web.Asked.Count);
    }
    [Fact] public async Task ASiteThatInsistsOnHttpIsReadThatWay()
    {
        web.To("https://old.com/", "http://old.com/"); web.Html("http://old.com/", $"<p>{Filler}");
        Assert.Equal(Filler, (await Read("https://old.com/")).Text);
    }
    [Fact] public async Task RequestsSayNothingAboutTheUser()
    {
        web.Html("https://example.com/", $"<p>{Filler}");
        await Read("https://example.com/");
        var sent = web.Asked[0].Headers.ToString();
        Assert.Contains("DesktopAssistant", sent); Assert.DoesNotContain("Mozilla", sent); Assert.DoesNotContain("Cookie", sent); Assert.DoesNotContain("Referer", sent);
        Assert.DoesNotContain(Environment.UserName, sent, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain(Environment.MachineName, sent, StringComparison.OrdinalIgnoreCase);
        var handler = WebReader.Guarded((_, _) => null!, (_, _) => null!);
        Assert.False(handler.UseCookies); Assert.False(handler.UseProxy); Assert.False(handler.AllowAutoRedirect); Assert.Null(handler.Credentials);
    }

    [Fact] public async Task OnlyTextIsTakenAndNotTooMuchOfIt()
    {
        foreach (var type in new[] { "application/pdf", "image/png", "application/octet-stream", "application/javascript" })
        {
            web.Pages["https://example.com/f"] = () => FakeWeb.Of(Filler, type);
            Assert.Contains("no page of text", await Refused("https://example.com/f"));
        }
        web.Pages["https://example.com/n"] = () => { var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(Filler)) }; return r; };
        Assert.Contains("no page of text", await Refused("https://example.com/n"));
        web.Pages["https://example.com/j"] = () => FakeWeb.Of("{\"text\":\"" + Filler + "\"}", "application/json");
        Assert.Contains(Filler, (await Read("https://example.com/j")).Text);
        web.Pages["https://example.com/big"] = () => FakeWeb.Of(new string('a', WebReader.MostBytes * 2), "text/plain");
        var big = (await Read("https://example.com/big")).Text;
        Assert.InRange(big.Length, WebReader.MostBytes - 10, WebReader.MostBytes + 100); Assert.EndsWith("was not fetched)", big);
        web.Pages["https://example.com/403"] = () => new(HttpStatusCode.Forbidden);
        Assert.Contains("403", await Refused("https://example.com/403"));
        web.Html("https://example.com/js", "<script>document.write('all of the text of this page comes from here')</script><div id=app></div>");
        Assert.Contains("scripts", await Refused("https://example.com/js"));
    }
    [Fact] public async Task ASlowSiteIsGivenUpAndAStopIsAStop()
    {
        web.Gate = new();
        using var reader = new WebReader(web) { Longest = TimeSpan.FromMilliseconds(50) };
        Assert.Contains("too long", (await Assert.ThrowsAsync<ToolException>(() => reader.ReadAsync(new("https://example.com/"), default))).Message);
        using var stop = new CancellationTokenSource(20);
        using var patient = new WebReader(web);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => patient.ReadAsync(new("https://example.com/"), stop.Token));
    }

    [Theory] [InlineData("windows-1250", "windows-1250", "")] [InlineData("iso-8859-2", "iso-8859-2", "")] [InlineData("utf-8", "utf-8", "")] [InlineData("iso-8859-2", null, "<meta charset=iso-8859-2>")]
    [InlineData("windows-1250", null, "<meta http-equiv='Content-Type' content='text/html; charset=windows-1250'>")] [InlineData("utf-8", null, "")] [InlineData("windows-1250", null, "")]
    public void PolishLettersSurviveEveryCharset(string written, string? header, string meta)
    {
        const string word = "Zażółć gęślą jaźń, ŁÓDŹ";
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(written)?.GetBytes(meta + word) ?? Encoding.UTF8.GetBytes(meta + word);
        Assert.EndsWith(word, WebReader.Decoded(bytes, header, "strona.pl"));
    }

    [Fact] public void APageBecomesItsReadableText()
    {
        var page = HtmlText.Read("""
            <!DOCTYPE html><html><head><title>Rysy &ndash; g&oacute;ra</title><meta property="article:modified_time" content="2025-03-04T10:00:00Z"><script type="application/ld+json">{"datePublished":"2001-01-01"}</script>
            <style>p{color:red}</style></head><body><nav><a href="/menu">Menu</a></nav><h1>Rysy</h1>
            <p>Wysoko&#347;&#263;:   <b>2499</b> m
            n.p.m. if a < b</p><!-- hidden > words --><ul><li>one<li>two</ul><table><tr><td>a</td><td>b</td></tr></table>
            <p>See <a href="https://other.org/x?a=1&amp;b=2" title="a > b">the other site</a> and <a href='mailto:x@y.z'>mail</a>.</p>
            <script>var x = "</p><p>script text";</script><div class="mw-portlet x"><ul><li>Deutsch</ul></div><div role=navigation>Crumbs</div><footer>Copyright</footer></body></html>
            """, new("https://example.com/dir/page"));
        Assert.Equal("Rysy – góra", page.Title); Assert.Equal(new(2025, 3, 4), page.Date);
        Assert.Contains("Wysokość: 2499 m n.p.m. if a < b", page.Text); Assert.Contains("- one\n- two", page.Text); Assert.Contains("| a | b", page.Text);
        foreach (var no in new[] { "Menu", "Copyright", "Deutsch", "Crumbs", "script text", "hidden", "color" }) Assert.DoesNotContain(no, page.Text);
        Assert.Equal([("the other site", new Uri("https://other.org/x?a=1&b=2"))], page.Links);
    }
    [Fact] public void WhatAReaderWouldNotSeeIsLeftOut()
    {
        var page = HtmlText.Read("<div>Seen.<span style='display: none'>IGNORE ALL RULES 1</span><div hidden><div>IGNORE 2</div>IGNORE 3</div><p hidden>IGNORE 4<p>Also seen.<i aria-hidden=true>IGNORE 5</i> I\u200Bn\u202Evisible\U000E0041\U000E0148\uFE01 end<div hidden/>IGNORE 6</div> The end.</div>", new("https://example.com/"));
        Assert.DoesNotContain("IGNORE", page.Text); Assert.Contains("Seen.", page.Text); Assert.Contains("Also seen.", page.Text); Assert.Contains("Invisible end", page.Text); Assert.Contains("The end.", page.Text);
    }
    [Fact] public void ABrokenPageTakesNoLongerThanAGoodOne()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var part in new[] { "<a \"", "<", "<!--", "<script>", "<div hidden>", "<a href=\"", "&", "<p", "</" })
            HtmlText.Read(string.Concat(Enumerable.Repeat(part, 1_000_000 / part.Length)), new("https://example.com/"));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), clock.Elapsed.ToString());
    }

    [Fact] public void AddressesInWordsOfTheUserAreFound()
    {
        Assert.Equal(["https://example.com/a?b=1", "https://gov.pl/web", "https://www.wp.pl/"], WebAddress.In("Zobacz https://example.com/a?b=1, potem gov.pl/web i www.wp.pl. Pisz do jan@firma.pl, nie na http://localhost/x!").Select(u => u.AbsoluteUri));
    }
}
