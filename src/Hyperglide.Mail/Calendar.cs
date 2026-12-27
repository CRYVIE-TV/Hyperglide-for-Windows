namespace Hyperglide.Mail;

/// <param name="Start">Of an event of whole days: midnight.</param>
/// <param name="End">Not part of it any more; of whole days the midnight after the last one.</param>
/// <param name="Mark">Google's mark of this state of it: a changed one has another.</param>
/// <param name="Guests">How many others are invited.</param>
public sealed record CalendarEvent(string Id, string Mark, string Title, DateTimeOffset Start, DateTimeOffset End, bool IsAllDay, string Place, string Notes, bool IsRepeated, int Guests);

/// <summary>An event as it is to be. What is null stays as it was; a new one needs a title and both times.</summary>
public sealed record CalendarDraft(string? Title = null, DateTimeOffset? Start = null, DateTimeOffset? End = null, bool IsAllDay = false, string? Place = null, string? Notes = null);

/// <summary>The calendar the user connected. Reading and writing throw MailException, whose words are for the user and hold no token. UI thread.</summary>
public interface ICalendar
{
    /// <summary>The user's client from Google Cloud is there.</summary>
    bool HasClient { get; }
    MailPhase Phase { get; }
    /// <summary>Why the last attempt failed; empty when there is nothing to say.</summary>
    string Problem { get; }
    /// <summary>The name of the connected calendar, usually the account's address.</summary>
    string Account { get; }
    bool CanWrite { get; }
    /// <summary>Signs in with the browser. Never throws; Phase and Problem tell.</summary>
    Task ConnectAsync(bool toWrite);
    void CancelConnecting();
    Task DisconnectAsync();
    event Action? Changed;

    /// <summary>What touches that time, the first one first, at most Most of them.</summary>
    Task<IReadOnlyList<CalendarEvent>> ListAsync(DateTimeOffset from, DateTimeOffset to, string words, CancellationToken cancel);
    // Only after the user approved exactly this. Never tried again by themselves; nobody invited gets a message.
    Task<CalendarEvent> AddAsync(CalendarDraft draft);
    /// <summary>Refused by Google when the event is no longer as it was read.</summary>
    Task<CalendarEvent> ChangeAsync(CalendarEvent old, CalendarDraft draft);
    Task RemoveAsync(CalendarEvent old);
    public const int Most = 100;
}
