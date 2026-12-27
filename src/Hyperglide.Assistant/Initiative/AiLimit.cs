using Hyperglide.Core;
namespace Hyperglide.Assistant.Initiative;

internal sealed class AiDay
{
    public Dictionary<AiPurpose, int> Answers { get; set; } = [];
    public long Input { get; set; }
    public long Output { get; set; }
    public double Cost { get; set; }
    /// <summary>For how many answers the service gave one.</summary>
    public int Priced { get; set; }
    public int Total => Answers.Values.Sum();
}
internal sealed class AiLimitData
{
    /// <summary>Answers a day. 0: no limit.</summary>
    public int Limit { get; set; } = AiLimit.Usual;
    /// <summary>What the user allowed on top, only for that day.</summary>
    public int Extra { get; set; }
    public DateOnly ExtraOn { get; set; }
    /// <summary>At what percentage of the limit the first note comes.</summary>
    public int WarnAt { get; set; } = 80;
    public Dictionary<DateOnly, AiDay> Days { get; set; } = [];
    /// <summary>The highest share already told on that day, and of which limit.</summary>
    public int Told { get; set; }
    public int ToldOf { get; set; }
    public DateOnly ToldOn { get; set; }
}

/// <summary>Counts what the AI is used for and how much of it a day may have. Only the user's words or the card move the limit: there is no tool for it. UI thread.</summary>
internal sealed class AiLimit(IAssistantHost host, Func<TimeZoneInfo> zone, Turns turns)
{
    public const int Usual = 300, Highest = 100_000;
    private const int DaysKept = 31;
    /// <summary>Of the limit: what nobody asked for stops here, so that the user's own tasks still have room.</summary>
    public const double UnaskedShare = 0.7;
    private readonly FeatureStore<AiLimitData> store = host.Store<AiLimitData>("ailimit");
    private bool isUnsaved;

    public int Limit => store.Value.Limit;
    private DateOnly Today => Clock.Day(host.Now, zone());
    public int Extra => store.Value.ExtraOn == Today ? store.Value.Extra : 0;
    /// <summary>What today may have. 0: no limit.</summary>
    public int Allowed => Limit == 0 ? 0 : Limit + Extra;
    public AiDay On(DateOnly day) => store.Value.Days.GetValueOrDefault(day) ?? new();
    public AiDay Used => On(Today);
    public AiDay Yesterday => On(Today.AddDays(-1));

    public void Count(AiUse use)
    {
        var (data, day) = (store.Value, Clock.Day(use.At, zone()));
        if (!data.Days.TryGetValue(day, out var d))
        {
            data.Days[day] = d = new();
            foreach (var old in data.Days.Keys.Where(k => k < day.AddDays(-DaysKept)).ToList()) data.Days.Remove(old);
        }
        d.Answers[use.Purpose] = d.Answers.GetValueOrDefault(use.Purpose) + 1;
        d.Input += use.InputTokens ?? 0;
        d.Output += use.OutputTokens ?? 0;
        if (use.CostUSD is { } cost && double.IsFinite(cost)) { d.Cost += cost; d.Priced++; }
        isUnsaved = true; // Written with the next tick: the answers of a task come fast.
    }
    public void Save() { if (isUnsaved && store.Save()) isUnsaved = false; }

    public string? Refuses(AiPurpose purpose)
    {
        int allowed = Allowed, used = Used.Total;
        if (allowed == 0) return null;
        if (used >= allowed) return L10n.Format("initiative.limit.reached", used, allowed);
        return purpose != AiPurpose.Task && used >= (int)(allowed * UnaskedShare) ? L10n.Format("initiative.limit.unasked", used, allowed) : null;
    }

    /// <summary>By the user's words or the card.</summary>
    public void Set(int limit)
    {
        store.Value.Limit = Math.Clamp(limit, 0, Highest);
        if (store.Value.Extra < 0) store.Value.Extra = 0;
        Put(Limit == 0 ? L10n.Tr("initiative.limit.none") : L10n.Format("initiative.limit.set", Limit));
    }
    /// <summary>For this day only: more, or less. What it gives takes it back, also after midnight without touching the new day.</summary>
    public Action Allow(int more)
    {
        if (Limit == 0) return () => { };
        var (extra, on) = (store.Value.Extra, store.Value.ExtraOn);
        (store.Value.Extra, store.Value.ExtraOn) = (Math.Clamp(Extra + more, 1 - Limit, Highest), Today);
        Put(L10n.Format("initiative.limit.today", Allowed));
        return () => { (store.Value.Extra, store.Value.ExtraOn) = (extra, on); Put(L10n.Format("initiative.limit.today", Allowed)); };
    }
    private void Put(string what) { isUnsaved = true; Save(); host.Log(LogKind.Limit, what); }

    /// <summary>In percent. It only moves the note, never the limit.</summary>
    public int WarnAt { get => store.Value.WarnAt; set { store.Value.WarnAt = Math.Clamp(value, 50, 95); isUnsaved = true; Save(); } }

    /// <summary>One note near the limit and one at it.</summary>
    public void Tick()
    {
        Save();
        int allowed = Allowed, used = Used.Total;
        if (allowed == 0 || !turns.IsFree) return;
        int near = WarnAt, share = used >= allowed ? 100 : used >= allowed * near / 100.0 ? near : 0;
        var data = store.Value;
        if (share <= (data.ToldOn == Today && data.ToldOf == allowed ? data.Told : 0)) return;
        (data.Told, data.ToldOf, data.ToldOn, isUnsaved) = (share, allowed, Today, true);
        Save();
        host.Log(LogKind.Limit, L10n.Format("initiative.limit.use", used, allowed));
        if (share == 100) turns.Tell(L10n.Format("initiative.limit.reached", used, allowed), "Today's limit for the AI is used up, sir. I will finish what is running, and start nothing new.");
        else turns.Tell(L10n.Format("initiative.limit.near", used, allowed), $"{(near == 80 ? "Eighty" : near)} percent of today's limit for the AI is used, sir.");
    }

    /// <summary>"120 z 300 odpowiedzi…", for the card and the user's question.</summary>
    public string Story(AiDay day, bool isToday)
    {
        var lines = isToday && Allowed > 0 ? L10n.Format("initiative.limit.use", day.Total, Allowed) : L10n.Format("initiative.limit.count", day.Total);
        if (day.Total == 0) return lines;
        lines += " " + L10n.Format("initiative.limit.tokens", day.Input, day.Output);
        if (day.Priced > 0) lines += " " + L10n.Format("initiative.limit.cost", day.Cost);
        if (day.Answers.Count > 1 || !day.Answers.ContainsKey(AiPurpose.Task))
            lines += " " + string.Join(", ", day.Answers.OrderByDescending(a => a.Value).Select(a => L10n.Tr("initiative.purpose." + a.Key.ToString().ToLowerInvariant()) + ": " + a.Value)) + ".";
        return lines;
    }
}
