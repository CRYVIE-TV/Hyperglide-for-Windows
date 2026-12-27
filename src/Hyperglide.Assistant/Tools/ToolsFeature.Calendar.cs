using System.Globalization;
using System.Text;
using Hyperglide.Assistant.Care;
using Hyperglide.Mail;
namespace Hyperglide.Assistant.Tools;

// The calendar. Reading is free; every change shows the whole entry first.
public sealed partial class ToolsFeature
{
    private const int LongestTitle = 250, LongestPlace = 300, LongestNotes = 2000;
    private ICalendar? calendar;
    /// <summary>The model names events by short numbers, the same one for the same event until the app ends.</summary>
    private readonly List<CalendarEvent> events = [];
    internal TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

    /// <summary>Set by the app, before Launched. Null: there is no calendar.</summary>
    public ICalendar? Calendar
    {
        get => calendar;
        set { if (calendar is not null) calendar.Changed -= NoteChange; calendar = value; if (calendar is not null) calendar.Changed += NoteChange; NoteChange(); }
    }
    /// <summary>Switched on and signed in.</summary>
    public bool IsCalendarReady => Data.UsesCalendar && calendar?.Phase == MailPhase.Ready;
    /// <summary>Switched on and signed in once, though the sign-in may have run out.</summary>
    public bool UsesCalendar => ReadsCalendar;
    // Also when the sign-in has run out: then the model is told so, instead of knowing of no calendar.
    private bool ReadsCalendar => Data.UsesCalendar && calendar is { Phase: MailPhase.Ready or MailPhase.Expired };
    private bool WritesCalendar => ReadsCalendar && calendar!.CanWrite;

    /// <summary>The events that touch today, for the morning report. ToolException when the calendar is off or doesn't answer: that is not a day without events.</summary>
    public async Task<IReadOnlyList<CalendarEvent>> TodayAsync(CancellationToken cancel)
    {
        if (!IsCalendarReady) throw new ToolException(L10n.Tr("tools.calendar.off"));
        using var both = Linked(cancel);
        var day = Local(Host.Now).Date;
        var found = await Asking(() => calendar!.ListAsync(At(day), At(day.AddDays(1)), "", both.Token));
        both.Token.ThrowIfCancellationRequested();
        return found;
    }
    /// <summary>The events in lines for the user, times first.</summary>
    public string DayText(IEnumerable<CalendarEvent> day) => string.Join('\n', day.Select(e => $"• {(e.IsAllDay ? L10n.Tr("tools.calendar.allday") : Local(e.Start).ToString("HH:mm", CultureInfo.InvariantCulture))} {Title(e.Title)}{(e.Place.Length > 0 ? $" ({Short(Line(e.Place), 80)})" : "")}"));

    private DateTime Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Zone).DateTime;
    private DateTimeOffset At(DateTime local) => Zone.IsInvalidTime(local) ? throw new ToolException($"on that day the clocks go forward: there is no {local:HH:mm}") : new(local, Zone.GetUtcOffset(local));
    private static string Short(string text, int longest) => text.Length <= longest ? text : text[..longest] + "…";
    private static string Title(string title) => Line(title) is { Length: > 0 } t ? Short(t, LongestTitle) : L10n.Tr("tools.calendar.untitled");
    private static async Task<T> Asking<T>(Func<Task<T>> ask) { try { return await ask(); } catch (MailException e) { throw new ToolException(e.Message); } }

    private IEnumerable<AssistantTool> CalendarTools =>
    [
        Reading("calendar.list", "`use calendar.list \"2026-12-27\" \"2027-01-03\" \"words\"`: the user's events from the first to the last day, with numbers; all parts optional, else the next 7 days.", () => ReadsCalendar, ListEventsAsync),
        Changing("calendar.add", "`use calendar.add \"title\" \"2026-12-28 15:00\" \"2026-12-28 16:00\" \"place\" \"notes\"`: asks the user by itself; only days without hours make an event of whole days, the last day included.", ToolKind.Change, () => WritesCalendar, AskAdd, async (draft, _) =>
        {
            var made = await Asking(() => calendar!.AddAsync(draft));
            Did(L10n.Tr("tools.log.event.added"));
            return $"added as event {NumberOf(made)}";
        }),
        Changing("calendar.change", "`use calendar.change \"event number\" \"start=2026-12-28 17:00\" \"end=…\" \"title=…\" \"place=…\" \"notes=…\"`: only what changes; a new start alone moves the end too.", ToolKind.Change, () => WritesCalendar, AskChange, async (t, _) =>
        {
            NumberOf(await Asking(() => calendar!.ChangeAsync(t.Old, t.New)));
            Did(L10n.Tr("tools.log.event.changed"));
            return "changed";
        }),
        Changing("calendar.remove", "`use calendar.remove \"event number\"`.", ToolKind.Risky, () => WritesCalendar, AskRemove, async (old, _) =>
        {
            await Asking(async () => { await calendar!.RemoveAsync(old); return true; });
            Did(L10n.Tr("tools.log.event.removed"));
            return "removed";
        }),
    ];

    private int NumberOf(CalendarEvent e)
    {
        int at = events.FindIndex(x => x.Id == e.Id);
        if (at >= 0) events[at] = e; else { events.Add(e); at = events.Count - 1; }
        return at + 1;
    }
    private CalendarEvent Numbered(IReadOnlyList<string> a) => a.Count > 0 && int.TryParse(a[0], NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= 1 && n <= events.Count ? events[n - 1] : throw new ToolException("no event has that number; use calendar.list first");

    private async Task<string> ListEventsAsync(IReadOnlyList<string> a, CancellationToken cancel)
    {
        NotOnCall();
        if (a.Count > 3) throw new ToolException("calendar.list needs at most two days and words");
        var from = a.Count > 0 && a[0].Length > 0 ? Moment(a[0]).At.Date : Local(Host.Now).Date;
        var to = a.Count > 1 && a[1].Length > 0 ? Moment(a[1]).At.Date : from.AddDays(a.Count == 1 ? 0 : 6);
        if (to < from || to - from > TimeSpan.FromDays(400)) throw new ToolException("the last day must be after the first, and within 400 days");
        using var both = Linked(cancel);
        var found = await Asking(() => calendar!.ListAsync(At(from), At(to.AddDays(1)), a.Count > 2 ? Line(a[2]) : "", both.Token));
        both.Token.ThrowIfCancellationRequested();
        var s = new StringBuilder($"{found.Count} events from {from:yyyy-MM-dd} to {to:yyyy-MM-dd}{(found.Count >= ICalendar.Most ? "; there may be more" : "")}");
        foreach (var e in found)
        {
            s.Append($"\nevent {NumberOf(e)}: {(e.IsAllDay ? $"{Local(e.Start):ddd yyyy-MM-dd}{(LastDay(e.Start, e.End) is var last && last > Local(e.Start).Date ? $" to {last:yyyy-MM-dd}" : "")}, all day" : string.Create(CultureInfo.InvariantCulture, $"{Local(e.Start):ddd yyyy-MM-dd HH:mm} to {Local(e.End):yyyy-MM-dd HH:mm}"))}, {Short(Line(e.Title), LongestTitle)}");
            if (e.Place.Length > 0) s.Append("; place: ").Append(Short(Line(e.Place), 200));
            if (e.Guests > 0) s.Append($"; {e.Guests} guests");
            if (e.IsRepeated) s.Append("; repeats");
            if (e.Notes.Length > 0) s.Append("; notes: ").Append(Short(Line(e.Notes), 300));
        }
        return s.ToString();
    }

    // ---- What an entry will be

    private static (DateTime At, bool IsDay) Moment(string text)
    {
        text = text.Trim().Replace('T', ' ');
        if (DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return (day, true);
        return DateTime.TryParseExact(text, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? (at, false) : throw new ToolException($"no time: {text}; write 2026-12-28 15:00 or 2026-12-28");
    }
    private DateTime LastDay(DateTimeOffset start, DateTimeOffset end) => Local(end).Date.AddDays(-1) is var last && last < Local(start).Date ? Local(start).Date : last;
    private string When(DateTimeOffset start, DateTimeOffset end, bool isAllDay)
    {
        var (from, to) = (Local(start), Local(end));
        string Day(DateTime d) => $"{d.ToString("dddd", L10n.Culture)}, {d.ToString(L10n.Language == "pl" ? "d MMMM yyyy" : "MMMM d, yyyy", L10n.Culture)}";
        if (isAllDay) return LastDay(start, end) is var last && last > from.Date ? $"{Day(from)} – {Day(last)}" : $"{Day(from)}, {L10n.Tr("tools.calendar.allday")}";
        return from.Date == to.Date ? $"{Day(from)}, {from:HH:mm}–{to:HH:mm}" : $"{Day(from)}, {from:HH:mm} – {Day(to)}, {to:HH:mm}";
    }
    /// <summary>The whole entry; the notes come last, so that nothing in them can pass for another line.</summary>
    /// <param name="more">Lines about the event.</param>
    private string Entry(string title, DateTimeOffset start, DateTimeOffset end, bool isAllDay, string place, string notes, string more = "")
    {
        var s = new StringBuilder(Title(title)).Append('\n').Append(When(start, end, isAllDay));
        if (place.Length > 0) s.Append('\n').Append(L10n.Format("tools.calendar.place", Short(Line(place), LongestPlace)));
        s.Append(more);
        if (notes.Length > 0) s.Append('\n').Append(L10n.Format("tools.calendar.notes", Lines(notes)));
        return s.ToString();
    }
    /// <summary>As it is now. Whoever sent the invitation wrote its notes: on one line they can't look like the rest of the question.</summary>
    private string Entry(CalendarEvent e, string more = "") => Entry(e.Title, e.Start, e.End, e.IsAllDay, e.Place, Short(Line(e.Notes), LongestNotes), more);
    private static string About(CalendarEvent e) => (e.IsRepeated ? "\n" + L10n.Tr("tools.calendar.repeats") : "") + (e.Guests > 0 ? "\n" + L10n.Format("tools.calendar.guests", e.Guests) : "");
    private static void Check(CalendarDraft d)
    {
        // Never cut: what is approved is what is written.
        if (d.Title is { Length: 0 or > LongestTitle } || d.Place is { Length: > LongestPlace } || d.Notes is { Length: > LongestNotes }) throw new ToolException($"a title is needed, of at most {LongestTitle} characters; a place may have {LongestPlace}, notes {LongestNotes}");
        if (d.Start is { } start && d.End is { } end && (end < start || end - start > TimeSpan.FromDays(366))) throw new ToolException("the end must come after the start, and within a year");
    }

    private (string?, CalendarDraft) AskAdd(IReadOnlyList<string> a)
    {
        if (a.Count is < 2 or > 5) throw new ToolException("calendar.add needs a title and a start, then perhaps an end, a place and notes");
        var (start, isDay) = Moment(a[1]);
        var end = start.AddHours(isDay ? 24 : 1);
        if (a.Count > 2 && a[2].Length > 0) end = Until(a[2], isDay);
        var draft = new CalendarDraft(Line(a[0]), At(start), At(end), isDay, a.Count > 3 ? Line(a[3]) : "", a.Count > 4 ? Lines(a[4]) : "");
        Check(draft);
        return (L10n.Format("tools.ask.event.add", CareText.Plain(calendar!.Account), Entry(draft.Title!, draft.Start!.Value, draft.End!.Value, isDay, draft.Place!, draft.Notes!)), draft);
    }
    /// <summary>The user counts the last day in, Google doesn't.</summary>
    private static DateTime Until(string text, bool isDay) => Moment(text) is var (at, day) && day == isDay ? isDay ? at.AddDays(1) : at : throw new ToolException("start and end must both be days, or both have hours");

    private sealed record EventChange(CalendarEvent Old, CalendarDraft New);
    private (string?, EventChange) AskChange(IReadOnlyList<string> a)
    {
        var old = Numbered(a);
        string? title = null, place = null, notes = null, start = null, end = null;
        foreach (var part in a.Skip(1))
            switch (part.Split('=', 2) is [var name, var value] ? name.Trim().ToLowerInvariant() : "")
            {
                case "title": title = Line(part.Split('=', 2)[1]); break;
                case "place": place = Line(part.Split('=', 2)[1]); break;
                case "notes": notes = Lines(part.Split('=', 2)[1]); break;
                case "start": start = part.Split('=', 2)[1]; break;
                case "end": end = part.Split('=', 2)[1]; break;
                default: throw new ToolException("calendar.change knows title=, start=, end=, place= and notes=");
            }
        if (title is null && place is null && notes is null && start is null && end is null) throw new ToolException("nothing to change was named");
        bool isAllDay = old.IsAllDay;
        DateTimeOffset? from = null, to = null;
        if (start is not null || end is not null)
        {
            var first = start is null ? (At: Local(old.Start), IsDay: old.IsAllDay) : Moment(start);
            isAllDay = first.IsDay;
            from = start is null ? old.Start : At(first.At); // In the hour that comes twice the clock alone doesn't tell.
            // As long as before, unless it becomes something else.
            to = end is not null ? At(Until(end, isAllDay)) : isAllDay == old.IsAllDay ? At(first.At + (Local(old.End) - Local(old.Start))) : At(first.At.AddHours(isAllDay ? 24 : 1));
        }
        var draft = new CalendarDraft(title, from, to, isAllDay, place, notes);
        Check(draft);
        return (L10n.Format("tools.ask.event.change", CareText.Plain(calendar!.Account), Entry(old),
            Entry(title ?? old.Title, from ?? old.Start, to ?? old.End, isAllDay, place ?? old.Place, notes ?? Short(Line(old.Notes), LongestNotes), About(old))), new(old, draft));
    }
    private (string?, CalendarEvent) AskRemove(IReadOnlyList<string> a)
    {
        if (a.Count != 1) throw new ToolException("calendar.remove needs one event number");
        var old = Numbered(a);
        return (L10n.Format("tools.ask.event.remove", CareText.Plain(calendar!.Account), Entry(old, About(old))), old);
    }
}
