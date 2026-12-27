using System.Net;
using System.Net.Http;
using System.Text.Json;
namespace Hyperglide.Mail.Tests;

public sealed class CalendarTests : IDisposable
{
    private const string Me = "someone@example.com";
    private readonly Vault vault = new();
    private readonly Google google = new() { Scope = GoogleCalendar.Writes };
    private readonly List<string> opened = [];
    private DateTimeOffset now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private readonly GoogleCalendar calendar;
    private string name = Me;
    private object[] items = [];
    private Task? browser;
    private string page = "";

    public CalendarTests()
    {
        vault.Write(GoogleSignIn.ClientName, JsonSerializer.Serialize(new { Bench.Id, Bench.Secret }));
        google.Before = Answer;
        calendar = Make();
    }
    public void Dispose() => calendar.Dispose();
    private GoogleCalendar Make() => new(vault, Open, google, () => now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw"));
    private HttpResponseMessage? Answer(HttpRequestMessage r) => !r.RequestUri!.AbsolutePath.StartsWith("/calendar/") ? null
        : r.Method == HttpMethod.Get ? Google.Answer(new { summary = name, items }) : r.Method == HttpMethod.Delete ? new(HttpStatusCode.NoContent) : Google.Answer(Event("new"));
    private void Open(string address)
    {
        opened.Add(address);
        var q = Bench.Query(address);
        browser = Task.Run(async () => { using var http = new HttpClient(); page = await http.GetStringAsync(q["redirect_uri"] + "/?code=c&state=" + q["state"]); });
    }
    private static object Event(string id, string title = "Dentist") => new { id, etag = "\"7\"", summary = title, location = "Here", description = "Notes", start = new { dateTime = "2026-12-28T14:00:00Z" }, end = new { dateTime = "2026-12-28T15:00:00Z" }, attendees = new object[] { new { self = true }, new { email = "a@example.com" } } };
    private async Task Connected(bool toWrite = true)
    {
        google.Scope = toWrite ? GoogleCalendar.Writes : GoogleCalendar.Reads;
        await calendar.ConnectAsync(toWrite); await browser!;
        Assert.Equal((MailPhase.Ready, ""), (calendar.Phase, calendar.Problem));
        google.Asked.Clear();
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task ItAsksOnlyForTheCalendarAndKeepsItsOwnToken(bool toWrite)
    {
        vault.Write(GoogleSignIn.TokenName, "of the mailbox");
        await Connected(toWrite);
        var q = Bench.Query(opened.Single());
        Assert.Equal(toWrite ? GoogleCalendar.Writes : GoogleCalendar.Reads, q["scope"]);
        Assert.Contains("select_account", q["prompt"]); Assert.False(q.ContainsKey("login_hint"));
        Assert.Equal(("of the mailbox", "refresh"), (vault.Kept[GoogleSignIn.TokenName], vault.Kept[GoogleCalendar.TokenName]));
        Assert.Contains(L10n.Tr("mail.calendar.page.done"), WebUtility.HtmlDecode(page));
        Assert.Equal((Me, toWrite), (calendar.Account, calendar.CanWrite));
        using var again = Make();
        Assert.Equal((MailPhase.Ready, Me, toWrite), (again.Phase, again.Account, again.CanWrite));
    }

    [Fact] public async Task TheMailboxStillAsksForItsOwnTwoPermissions()
    {
        using var b = await new Bench().Connected();
        var q = Bench.Query(b.Opened.Single());
        Assert.Equal((string.Join(' ', GoogleSignIn.Scopes), "consent", MailAccount.Address), (q["scope"], q["prompt"], q["login_hint"]));
        Assert.False(b.Vault.Kept.ContainsKey(GoogleCalendar.TokenName));
    }

    // Google ends everything the account gave the client: the mailbox would lose its access too.
    [Theory, InlineData(true, false), InlineData(false, true)]
    public async Task DisconnectingNeverEndsTheMailbox(bool isJarvis, bool revokes)
    {
        vault.Write(GoogleSignIn.TokenName, "of the mailbox");
        name = isJarvis ? MailAccount.Address : Me;
        await Connected();
        await calendar.DisconnectAsync();
        Assert.Equal(revokes, google.Asked.Any(a => a.Url.EndsWith("/revoke")));
        Assert.Equal(revokes ? "" : L10n.Tr("mail.calendar.error.kept"), calendar.Problem);
        Assert.Equal(MailPhase.Off, calendar.Phase);
        Assert.Equal([GoogleSignIn.ClientName, GoogleSignIn.TokenName], vault.Kept.Keys.Order());
    }

    [Fact] public async Task ARefusedPermissionConnectsNothingAndLeavesTheMailbox()
    {
        vault.Write(GoogleSignIn.TokenName, "of the mailbox");
        google.Scope = "openid";
        await calendar.ConnectAsync(true); await browser!;
        Assert.Equal((MailPhase.Off, L10n.Tr("mail.calendar.error.scopes")), (calendar.Phase, calendar.Problem));
        Assert.DoesNotContain(google.Asked, a => a.Url.EndsWith("/revoke"));
        Assert.False(vault.Kept.ContainsKey(GoogleCalendar.TokenName));
        await Assert.ThrowsAsync<MailException>(() => calendar.ListAsync(now, now, "", default));
    }

    [Fact] public async Task EventsAreReadInTheUsersTime()
    {
        await Connected();
        items = [Event("a"), new { id = "b", summary = "Trip", start = new { date = "2026-12-29" }, end = new { date = "2026-12-31" }, recurringEventId = "r" }, new { id = "c", status = "cancelled" }];
        var found = await calendar.ListAsync(now, now.AddDays(7), "a&b", default);
        Assert.Contains("q=a%26b", google.Asked[0].Url); Assert.Contains("singleEvents=true", google.Asked[0].Url);
        Assert.Equal(2, found.Count);
        Assert.Equal((15, TimeSpan.FromHours(1), 1, false), (found[0].Start.Hour, found[0].Start.Offset, found[0].Guests, found[0].IsRepeated));
        Assert.True(found[1] is { IsAllDay: true, IsRepeated: true, Start: { Day: 29, Hour: 0 }, End.Day: 31 });
    }

    [Fact] public async Task ChangesNameTheStateThatWasReadAndWriteToNobody()
    {
        await Connected();
        var marks = new List<string>();
        google.Before = r => { if (r.Headers.TryGetValues("If-Match", out var m)) marks.Add(r.Method + string.Concat(m)); return Answer(r); };
        items = [Event("a b")];
        var old = (await calendar.ListAsync(now, now.AddDays(7), "", default))[0];
        await calendar.AddAsync(new("Żółw", old.Start, old.End, false, "", "x"));
        await calendar.ChangeAsync(old, new(Place: "There"));
        await calendar.RemoveAsync(old);
        Assert.Equal(["PATCH\"7\"", "DELETE\"7\""], marks);
        var writes = google.Asked.Skip(1).ToList();
        Assert.All(writes, w => Assert.EndsWith("?sendUpdates=none", w.Url));
        Assert.Equal("2026-12-28T15:00:00+01:00", JsonDocument.Parse(writes[0].Body).RootElement.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("{\"location\":\"There\"}", writes[1].Body);
        Assert.Contains("/events/a%20b?", writes[2].Url);
    }

    [Theory, InlineData(HttpStatusCode.PreconditionFailed, "", "mail.calendar.error.changed"), InlineData(HttpStatusCode.Gone, "", "mail.calendar.error.gone"),
     InlineData(HttpStatusCode.Forbidden, "accessNotConfigured", "mail.calendar.error.disabled"), InlineData(HttpStatusCode.Forbidden, "", "mail.calendar.error.forbidden")]
    public async Task GooglesRefusalsAreToldInWords(HttpStatusCode status, string reason, string key)
    {
        await Connected();
        google.Before = _ => Google.Answer(new { reason }, status);
        var old = new CalendarEvent("a", "m", "t", now, now, false, "", "", false, 0);
        Assert.Equal(L10n.Tr(key), (await Assert.ThrowsAsync<MailException>(() => calendar.RemoveAsync(old))).Message);
    }

    [Fact] public async Task ALostConnectionIsNotTriedAgainAndSaysThatItMayHaveWorked()
    {
        await Connected();
        google.Before = _ => throw new HttpRequestException("gone");
        Assert.Equal(L10n.Tr("mail.calendar.error.unsure"), (await Assert.ThrowsAsync<MailException>(() => calendar.AddAsync(new("t", now, now)))).Message);
        Assert.Single(google.Asked);
        Assert.Equal(L10n.Tr("mail.error.offline"), (await Assert.ThrowsAsync<MailException>(() => calendar.ListAsync(now, now, "", default))).Message);
    }

    [Theory, InlineData("invalid_grant"), InlineData("unauthorized_client")]
    public async Task AnExpiredSignInIsToldAndTheMailboxStays(string error)
    {
        vault.Write(GoogleSignIn.TokenName, "of the mailbox");
        await Connected();
        now += TimeSpan.FromHours(2);
        google.Before = r => r.RequestUri!.AbsolutePath == "/token" ? Google.Answer(new { error }, HttpStatusCode.BadRequest) : Answer(r);
        await Assert.ThrowsAsync<MailException>(() => calendar.ListAsync(now, now, "", default));
        Assert.Equal((MailPhase.Expired, L10n.Tr("mail.calendar.error.expired")), (calendar.Phase, calendar.Problem));
        Assert.Equal("of the mailbox", vault.Kept[GoogleSignIn.TokenName]); Assert.False(vault.Kept.ContainsKey(GoogleCalendar.TokenName));
    }

    [Fact] public async Task ReadingOnlyWritesNothing()
    {
        await Connected(false);
        Assert.Equal(L10n.Tr("mail.calendar.error.readonly"), (await Assert.ThrowsAsync<MailException>(() => calendar.AddAsync(new("t", now, now)))).Message);
        Assert.Empty(google.Asked);
    }
}
