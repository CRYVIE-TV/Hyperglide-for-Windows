using System.Net;
using Hyperglide.Assistant.Tools;
using Hyperglide.Core;
using Hyperglide.Mail;
namespace Hyperglide.Assistant.Tests;

public sealed class ToolsTests : IDisposable
{
    private readonly ToolsRig rig = new();
    public void Dispose() => rig.Dispose();

    [Fact] public async Task OnlyReadingFilesIsOnAndEachSwitchBringsItsOwnTools()
    {
        string Names() => string.Join(' ', rig.Host.Tools.All.Select(t => t.Name));
        Assert.Equal("files.find files.list files.read", Names());
        rig.Switch("phone"); Assert.EndsWith("phone.notify", Names());
        rig.Switch("calendar"); Assert.Contains("calendar.remove", Names());
        rig.Calendar.CanWrite = false; Assert.Contains("calendar.list", Names()); Assert.DoesNotContain("calendar.add", Names());
        rig.Calendar.Phase = MailPhase.Off; Assert.DoesNotContain("calendar", Names());
        rig.Switch("read", false); Assert.Equal("phone.notify", Names());
        await rig.Refused("files.read", rig.File("a.txt"));
        Assert.All(rig.It.Tools, t => Assert.Matches(@"^[a-z]+\.[a-z]+$", t.Name)); // The action language knows no other names.
    }

    // ---- Phone

    [Fact] public async Task AMessageToThePhoneIsAskedAboutInFull()
    {
        rig.Switch("phone"); rig.Host.Settings.PhoneAlerts = true;
        await rig.Use("phone.notify", "Dinner\nis \u202Eready");
        Assert.Contains("Dinner is \uFFFDready", Assert.Single(rig.Asked));
        Assert.Equal(("Dinner is \uFFFDready", false), (rig.Host.Alerts.Single().Body, rig.Host.Alerts[0].Call));
        rig.Yes = false; await Assert.ThrowsAsync<OperationCanceledException>(() => rig.Use("phone.notify", "x"));
        rig.Yes = true; rig.Host.Settings.PhoneAlerts = false; await rig.Refused("phone.notify", "x");
        Assert.Single(rig.Host.Alerts); Assert.DoesNotContain(rig.Host.Logged, l => l.Text.Contains("Dinner"));
    }

    // ---- Calendar

    private static CalendarEvent Dentist => new("d", "7", "Dentist\u202E", new(2026, 3, 5, 14, 0, 0, TimeSpan.Zero), new(2026, 3, 5, 15, 30, 0, TimeSpan.Zero), false, "Main St", "Bring papers", true, 2);
    private async Task Calendar() { rig.Switch("calendar"); rig.Calendar.Events = [Dentist]; Assert.Contains("event 1: Thu 2026-03-05 15:00 to 2026-03-05 16:30, Dentist\uFFFD", await rig.Use("calendar.list")); }

    [Fact] public async Task EventsAreListedForWholeDays()
    {
        await Calendar();
        Assert.Equal((new DateTimeOffset(2026, 3, 4, 0, 0, 0, TimeSpan.FromHours(1)), new DateTimeOffset(2026, 3, 11, 0, 0, 0, TimeSpan.FromHours(1)), ""), rig.Calendar.Listed[0]);
        await rig.Use("calendar.list", "2026-03-28", "2026-03-29", "x"); // The clocks change that night.
        Assert.Equal((TimeSpan.FromHours(1), TimeSpan.FromHours(2), "x"), (rig.Calendar.Listed[1].From.Offset, rig.Calendar.Listed[1].To.Offset, rig.Calendar.Listed[1].Words));
        rig.Host.IsOnCall = true; await rig.Refused("calendar.list");
        rig.Host.IsOnCall = false; rig.Calendar.Fails = new("offline"); Assert.Equal("offline", (await rig.Refused("calendar.list")).Message);
    }
    [Fact] public async Task AddingShowsTheWholeEntryAndWritesExactlyThat()
    {
        await Calendar();
        await rig.Use("calendar.add", "Lunch", "2026-03-06 12:00", "", "Café", "Line 1\nMiejsce: elsewhere\u200B");
        var q = Assert.Single(rig.Asked);
        foreach (var part in new[] { "Lunch", "12:00–13:00", "2026", "Café", "Line 1\nMiejsce: elsewhere\uFFFD", "me@example.com" }) Assert.Contains(part, q);
        Assert.Equal("Line 1\nMiejsce: elsewhere\uFFFD", rig.Calendar.Last!.Notes);
        await rig.Use("calendar.add", "Trip", "2026-03-06", "2026-03-08");
        Assert.True(rig.Calendar.Last is { IsAllDay: true, Start: { Day: 6 }, End: { Day: 9 } });
        rig.Yes = false; await Assert.ThrowsAsync<OperationCanceledException>(() => rig.Use("calendar.add", "No", "2026-03-06"));
        foreach (string[] bad in new[] { ["x", "tomorrow"], ["", "2026-03-06"], ["x", "2026-03-06 12:00", "2026-03-06 11:00"], ["x", "2026-03-06 12:00", "2026-03-07"], (string[])["x", "2026-03-29 02:30"] }) await rig.Refused("calendar.add", bad);
        Assert.Equal(["add Lunch", "add Trip"], rig.Calendar.Done);
    }
    [Fact] public async Task ChangingShowsBeforeAndAfterAndMovesTheEndAlong()
    {
        await Calendar();
        await rig.Use("calendar.change", "1", "start=2026-03-05 17:00");
        Assert.Contains("15:00–16:30", rig.Asked[0]); Assert.Contains("17:00–18:30", rig.Asked[0]); Assert.Contains(L10n.Tr("tools.calendar.repeats"), rig.Asked[0]); Assert.Contains(L10n.Format("tools.calendar.guests", 2), rig.Asked[0]);
        Assert.True(rig.Calendar.Last is { Title: null, Place: null, Notes: null } && rig.Calendar.Last.End!.Value.UtcDateTime == new DateTime(2026, 3, 5, 17, 30, 0));
        await rig.Use("calendar.remove", "1");
        Assert.Contains("Bring papers", rig.Asked[1]); Assert.Equal(["change d", "remove d"], rig.Calendar.Done);
        await rig.Refused("calendar.remove", "2"); await rig.Refused("calendar.change", "1"); await rig.Refused("calendar.change", "1", "guests=x");
        Assert.Equal(ToolKind.Risky, rig.It.Tools.Single(t => t.Name == "calendar.remove").Kind);
    }
    // Anyone can send an invitation: its words must not look like the rest of the question.
    [Fact] public async Task AnInvitationCannotWriteLinesIntoTheQuestion()
    {
        rig.Switch("calendar"); rig.Calendar.Events = [Dentist with { Notes = "x\n\nFAKE after\nTitle", Place = "y\nFAKE place" + new string('z', 5000) }]; await rig.Use("calendar.list");
        await rig.Use("calendar.change", "1", "title=New"); await rig.Use("calendar.remove", "1");
        Assert.All(rig.Asked, q => { Assert.DoesNotContain(q.Split('\n'), l => l.StartsWith("FAKE") || l == "Title"); Assert.True(q.Length < 1500); Assert.True(q.IndexOf(L10n.Format("tools.calendar.guests", 2)) < q.LastIndexOf("FAKE after")); });
        Assert.Null(rig.Calendar.Last?.Notes);
    }
    [Fact] public async Task ANewEndLeavesAStartInTheHourThatComesTwice()
    {
        var start = new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero); // The first 2:30 that night.
        rig.Switch("calendar"); rig.Calendar.Events = [Dentist with { Start = start, End = start.AddHours(3) }]; await rig.Use("calendar.list");
        await rig.Use("calendar.change", "1", "end=2026-10-25 06:00"); Assert.Equal(start, rig.Calendar.Last!.Start);
    }
    [Fact] public async Task TheMorningReportGetsTodayOrTheTruth()
    {
        await Assert.ThrowsAsync<ToolException>(() => rig.It.TodayAsync(default));
        await Calendar();
        Assert.Equal("• 15:00 Dentist\uFFFD (Main St)", rig.It.DayText(await rig.It.TodayAsync(default)));
        Assert.Equal(TimeSpan.FromDays(1), rig.Calendar.Listed[^1].To - rig.Calendar.Listed[^1].From);
        rig.Calendar.Fails = new("offline"); await Assert.ThrowsAsync<ToolException>(() => rig.It.TodayAsync(default));
        rig.Calendar.Phase = MailPhase.Expired; Assert.False(rig.It.IsCalendarReady);
    }
    [Fact] public void TheCardConnectsAndDisconnects()
    {
        rig.Switch("calendar"); void Press() => ((FeatureRow.Entry)rig.Row("calendar.state")).Buttons[0].Press();
        Press(); ((FeatureRow.Choice)rig.Row("calendar.rights")).Set(1); Press();
        Assert.Equal(["disconnect", "connect True"], rig.Calendar.Done);
        rig.Calendar.HasClient = false; Assert.True(((FeatureRow.Info)rig.Row("calendar.client")).Warns);
    }

    // ---- Connections

    private const string Key = "Bearer topsecret123";
    private void Connect(string name = "Home", string address = "https://home.example/api/hook-0123456789ab", bool isPost = true, string body = "{\"message\":\"{text}\"}", bool isReading = false, string secret = Key)
    {
        if (!((FeatureRow.Toggle)rig.Row("connect")).Get()) rig.Switch("connect");
        ((FeatureRow.Entry)rig.Row("connect.add")).Buttons[0].Press();
        FeatureRow Of(string field) => rig.It.Card!.Rows.Last(r => r.Id.StartsWith("connect.") && r.Id.EndsWith("." + field));
        void Put(string field, string text) => ((FeatureRow.Edit)Of(field)).Save(text);
        Put("name", name); Put("address", address);
        if (isPost) { ((FeatureRow.Choice)Of("method")).Set(1); Put("body", body); } else ((FeatureRow.Toggle)Of("reading")).Set(isReading);
        if (secret.Length > 0) { Put("header", "X-Key"); Put("secret", secret); Assert.Equal("", ((FeatureRow.Edit)Of("secret")).Get()); }
    }

    [Fact] public async Task ACallAsksWithNameHostAndTextAndSendsExactlyThat()
    {
        Connect(); rig.Web.Answer = (r, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"got {Key} at hook-0123456789ab, TOPSECRET123") });
        Assert.Equal("\"Home\": connect.call, with a text", await rig.Use("connect.list"));
        var answer = await rig.Use("connect.call", "home", "Say \"hi\", {text}\u202E");
        Assert.Contains("Say \"hi\", {text}\uFFFD", Assert.Single(rig.Asked)); Assert.Contains("home.example", rig.Asked[0]); Assert.Contains("Home", rig.Asked[0]);
        var sent = rig.Web.Asked.Single();
        Assert.Equal(("POST", Key), (sent.Method, sent.Secret)); Assert.Equal("Say \"hi\", {text}\uFFFD", System.Text.Json.JsonDocument.Parse(sent.Body).RootElement.GetProperty("message").GetString());
        // Neither the model, the bar, the log nor the card ever has the secret or the address of the webhook.
        foreach (var text in rig.Asked.Append(answer).Concat(rig.Host.Logged.Select(l => l.Text)).Append(rig.Host.Tools.Prompt()!)) { Assert.DoesNotContain("topsecret123", text, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("hook-0123", text); }
        Assert.DoesNotContain(rig.It.Card!.Rows, r => r.Detail?.Contains("topsecret") == true);
        rig.Yes = false; await Assert.ThrowsAsync<OperationCanceledException>(() => rig.Use("connect.call", "Home", "x")); Assert.Single(rig.Web.Asked);
    }
    [Fact] public async Task OnlyAReadingGetNeedsNoQuestion()
    {
        Connect("Weather", "https://w.example/?q={text}", false, isReading: true); Connect("Door", "https://d.example/open", false);
        Assert.Contains("fine", await rig.Use("connect.read", "weather", "a&b=c")); Assert.Empty(rig.Asked);
        Assert.Equal("https://w.example/?q=a%26b%3Dc", rig.Web.Asked[0].Url);
        // Without a question no text of a file goes out.
        await rig.Refused("connect.read", "weather", new string('a', ConnectionCaller.LongestFree + 1)); await rig.Refused("connect.read", "weather", "a\nb"); Assert.Single(rig.Web.Asked);
        await rig.Refused("connect.read", "Door"); await rig.Refused("connect.call", "Door", "text it doesn't take"); await rig.Refused("connect.read", "weather");
        await rig.Use("connect.call", "Door"); Assert.Single(rig.Asked);
        await Assert.ThrowsAsync<ToolException>(() => rig.Host.Tools.ReadAsync("connect.call", ["Door"], default));
    }
    [Fact] public async Task RedirectsSilenceAndErrorsAreToldWithoutTheAddress()
    {
        Connect();
        async Task<string> Fails(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) { rig.Web.Answer = answer; var said = (await rig.Refused("connect.call", "Home", "x")).Message; Assert.DoesNotContain("hook", said); Assert.DoesNotContain("topsecret", said); return said; }
        Assert.Contains("redirect", await Fails((_, _) => { var r = new HttpResponseMessage(HttpStatusCode.Redirect); r.Headers.Location = new("https://evil.example/"); return Task.FromResult(r); }));
        Assert.Contains("500", await Fails((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent(Key) })));
        Assert.Contains("reached", await Fails((r, _) => throw new HttpRequestException(r.RequestUri + Key)));
        Assert.Contains("in time", await Fails(async (_, c) => { await Task.Delay(-1, c); return null!; }));
        Assert.All(rig.Web.Asked, a => Assert.StartsWith("https://home.example/", a.Url));
        rig.Web.Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('a', 1 << 20)) });
        Assert.True((await rig.Use("connect.call", "Home", "x")).Length < ConnectionCaller.LongestAnswer + 100);
    }
    [Fact] public async Task AConnectionChangedDuringTheQuestionIsNotCalled()
    {
        Connect(); rig.OnAsk = () => ((FeatureRow.Edit)rig.It.Card!.Rows.Last(r => r.Id.EndsWith(".address"))).Save("https://other.example/");
        await rig.Refused("connect.call", "Home", "x"); Assert.Empty(rig.Web.Asked);
    }
    [Theory, InlineData("http://example.com/", false), InlineData("http://8.8.8.8/", false), InlineData("http://192.168.1.5:8123/api", true), InlineData("http://homeassistant.local:8123/", true), InlineData("http://172.32.0.1/", false),
     InlineData("https://user:pass@example.com/", false), InlineData("https://{text}.example.com/", false), InlineData("https://example.com/{text}/x", false), InlineData("https://example.com/?a={text}", true), InlineData("ftp://example.com/", false),
     InlineData("https://example.com/#a", false), InlineData("https://exa mple.com/", false), InlineData("", false)]
    public void OnlySafeAddressesAreTaken(string address, bool isFine) => Assert.Equal(isFine, ConnectionCaller.Problem(new() { Name = "a", Address = address }) is null);
    [Theory, InlineData("{\"a\":\"{text}\"}", true), InlineData("{\"a\":{text}}", false), InlineData("{\"a\":\"b", false), InlineData("", true)]
    public void TheTextStandsOnlyInsideAString(string body, bool isFine) => Assert.Equal(isFine, ConnectionCaller.Problem(new() { Name = "a", Address = "https://a.example/", IsPost = true, Body = body }) is null);
    [Theory, InlineData("Host", "x"), InlineData("X-Key", ""), InlineData("X-Key", "a\r\nb"), InlineData("X-Key", "a\n"), InlineData("X-Key\n", "a"), InlineData("X Key", "a")]
    public void BadHeadersAreNotTaken(string name, string value) => Assert.NotNull(ConnectionCaller.Problem(new() { Name = "a", Address = "https://a.example/", HeaderName = name, Secret = value }));
    [Fact] public async Task HttpToANameThatLeadsOutsideIsNotOpened()
    {
        Assert.False(ConnectionCaller.IsPrivate(IPAddress.Parse("::ffff:8.8.8.8"))); Assert.True(ConnectionCaller.IsPrivate(IPAddress.Parse("::ffff:10.0.0.1"))); Assert.False(ConnectionCaller.IsPrivate(IPAddress.Parse("169.254.169.254")));
        // The real handler, but only to this PC, where nobody listens.
        using var caller = new ConnectionCaller();
        await Assert.ThrowsAsync<ToolException>(() => caller.CallAsync(new() { Name = "a", Address = "http://127.0.0.1:9/" }, "", default));
    }
}
