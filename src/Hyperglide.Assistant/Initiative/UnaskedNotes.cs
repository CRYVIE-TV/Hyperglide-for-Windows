using Hyperglide.Core;
namespace Hyperglide.Assistant.Initiative;

internal sealed class UnaskedNote
{
    public string Key { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string Shown { get; set; } = "";
    public string Aloud { get; set; } = "";
    public string PhoneTitle { get; set; } = "";
    public bool IsUrgent { get; set; }
    /// <summary>It came at night.</summary>
    public bool IsOfNight { get; set; }
    public bool IsAlerted { get; set; }
}
internal sealed class NoteData
{
    public List<UnaskedNote> Notes { get; set; } = [];
    /// <summary>What the phone was told at night, only for the report.</summary>
    public List<UnaskedNote> Night { get; set; } = [];
    public DateOnly Day { get; set; }
    public int Told { get; set; }
}

/// <summary>What nobody asked for goes through here: never into a call or a film, at night only when the user called it urgent, and only so often a day. The rest waits for the morning report. UI thread.</summary>
internal sealed class UnaskedNotes(IAssistantHost host, Func<TimeZoneInfo> zone, Turns turns, Func<InitiativeSettings> settings)
{
    private const int Most = 50, Lines = 6;
    private readonly FeatureStore<NoteData> store = host.Store<NoteData>("notes");
    public Func<bool> ReportComes { get; set; } = () => false;

    private bool IsNight => settings().IsNight(Clock.Local(host.Now, zone()));
    public IReadOnlyList<UnaskedNote> Waiting => store.Value.Notes;
    public IReadOnlyList<UnaskedNote> OfNight => [.. store.Value.Night.Where(n => host.Now - n.At < TimeSpan.FromHours(24))];

    public int ToldToday => store.Value.Day == Clock.Day(host.Now, zone()) ? store.Value.Told : 0;

    public void Add(string key, string shown, string aloud, string phoneTitle, bool isUrgent)
    {
        var all = store.Value.Notes;
        all.RemoveAll(n => n.Key == key);
        if (all.Count >= Most) all.Remove(all.FirstOrDefault(n => !n.IsUrgent) ?? all[0]);
        all.Add(new() { Key = key, At = host.Now, Shown = shown, Aloud = aloud, PhoneTitle = phoneTitle, IsUrgent = isUrgent, IsOfNight = !isUrgent && IsNight });
        store.Save();
    }
    /// <summary>The phone rang or was told something while the user slept.</summary>
    public void KeepOfNight(string text)
    {
        if (!IsNight || !host.IsAway || text.Length == 0 || store.Value.Notes.Any(n => n.PhoneTitle == text)) return;
        var night = store.Value.Night;
        night.RemoveAll(n => n.Shown == text || host.Now - n.At >= TimeSpan.FromHours(24));
        if (night.Count >= Most) night.RemoveAt(0);
        night.Add(new() { At = host.Now, Shown = text });
        store.Save();
    }
    /// <summary>The report has told of them.</summary>
    public void WereTold(IReadOnlyList<UnaskedNote> told)
    {
        foreach (var n in told) { store.Value.Notes.Remove(n); store.Value.Night.Remove(n); }
        store.Save();
    }

    public void Tick()
    {
        var data = store.Value;
        if (data.Notes.Count == 0 || host.IsHalted || host.IsOnCall) return;
        var today = Clock.Day(host.Now, zone());
        if (data.Day != today) (data.Day, data.Told) = (today, 0);
        int most = settings().NotesADay;
        bool isNight = IsNight;
        // Urgent ones have more room, but no end of it: whoever knows the word could ring all day.
        bool May(UnaskedNote n) => (n.IsUrgent || !isNight && !(n.IsOfNight && ReportComes())) && (n.IsAlerted || data.Told < (n.IsUrgent ? 2 * most : most));
        if (host.IsAway)
        {
            foreach (var n in data.Notes.Where(n => !n.IsAlerted && !n.IsOfNight && May(n)).ToList())
            {
                (n.IsAlerted, data.Told) = (true, data.Told + 1);
                store.Save();
                host.Alert("note " + n.Key, n.PhoneTitle, "", "Something you wanted to hear of has come in.");
            }
            return;
        }
        if (!turns.IsFree || data.Notes.Where(May).ToList() is not { Count: > 0 } now) return;
        if (now.Any(n => !n.IsAlerted)) data.Told++;
        WereTold(now);
        turns.Tell(Shown(now), now.Count == 1 && Said.IsReadable(now[0].Aloud) ? now[0].Aloud : $"You have {Said.Count(now.Count, "note")}, sir. {(now.Count == 1 ? "It is" : "They are")} on the screen.");
    }
    public static string Shown(IReadOnlyList<UnaskedNote> notes) => string.Join("\n", notes.Take(Lines).Select(n => n.Shown)) + (notes.Count > Lines ? "\n" + L10n.Format("initiative.more", notes.Count - Lines) : "");
}
