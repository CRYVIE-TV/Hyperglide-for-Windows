using System.Globalization;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Checks;

/// <summary>One ended task, without a word of what it was about.</summary>
/// <param name="App">The app it worked in, by its id. Null: it did nothing on the screen.</param>
/// <param name="Turns">How often the model was asked.</param>
/// <param name="LookedAgain">It had to look once more before its "done" counted.</param>
public sealed record CheckedTask(DateTimeOffset At, TaskWork Work, string? App, OutcomeKind Outcome, OutcomeCause Cause, int Turns, bool LookedAgain);
/// <summary>How tasks of one kind in one app came out. Commonest: what most of those that weren't done came from.</summary>
public sealed record CheckTotal(TaskWork Work, string? App, int Done, int Failed, int Unsure, int Stopped, OutcomeCause Commonest)
{
    public int All => Done + Failed + Unsure + Stopped;
}

/// <summary>Checking his own work. The rules are the agent loop's (AgentController.Outcome); here is what became of his tasks, so that it shows what often fails.</summary>
public sealed class ChecksFeature(IAssistantHost host) : AssistantFeature(host)
{
    internal const int Most = 500, Shows = 8;
    internal static readonly TimeSpan Kept = TimeSpan.FromDays(90), Lately = TimeSpan.FromDays(30);

    internal sealed class ChecksData { public List<CheckedTask> Tasks { get; set; } = []; }
    private readonly FeatureStore<ChecksData> store = host.Store<ChecksData>("checks");

    // ---- For other parts of the assistant

    /// <summary>The newest first.</summary>
    public IReadOnlyList<CheckedTask> Last => [.. Enumerable.Reverse(store.Value.Tasks).Where(t => Host.Now - t.At <= Kept)];
    /// <summary>Those that failed most often first.</summary>
    public IReadOnlyList<CheckTotal> Totals(TimeSpan since) => [.. Last.Where(t => Host.Now - t.At <= since).GroupBy(t => (t.Work, t.App)).Select(g => new CheckTotal(g.Key.Work, g.Key.App,
        Count(g, OutcomeKind.Done), Count(g, OutcomeKind.Failed), Count(g, OutcomeKind.Unsure), Count(g, OutcomeKind.Stopped),
        g.Where(t => t.Outcome is OutcomeKind.Failed or OutcomeKind.Unsure).GroupBy(t => t.Cause).OrderByDescending(c => c.Count()).FirstOrDefault()?.Key ?? OutcomeCause.None)).OrderByDescending(t => t.Failed + t.Unsure).ThenByDescending(t => t.All)];
    private static int Count(IEnumerable<CheckedTask> tasks, OutcomeKind kind) => tasks.Count(t => t.Outcome == kind);

    // ---- Noting

    public override void TaskChecked(TaskOutcome o)
    {
        var tasks = store.Value.Tasks;
        tasks.RemoveAll(t => Host.Now - t.At > Kept);
        if (tasks.Count >= Most) tasks.RemoveRange(0, tasks.Count - Most + 1);
        tasks.Add(new(Host.Now, o.Work, o.AppId, o.Kind, o.Cause, o.Turns, o.LookedAgain));
        store.Save();
        if (o.Kind is OutcomeKind.Failed or OutcomeKind.Unsure) Host.Log(LogKind.Check, $"{Kind(o.Kind)} – {Cause(o.Cause)}");
        else if (o is { Kind: OutcomeKind.Done, LookedAgain: true }) Host.Log(LogKind.Check, L10n.Tr("checks.log.seen"));
        NoteChange();
    }

    // ---- Settings

    private static string Kind(OutcomeKind kind) => L10n.Tr("checks.kind." + kind.ToString().ToLowerInvariant());
    private static string Cause(OutcomeCause cause) => L10n.Tr("checks.cause." + cause.ToString().ToLowerInvariant());
    private static string Work(TaskWork work, string? app) => L10n.Tr("checks.work." + work.ToString().ToLowerInvariant()) + (string.IsNullOrEmpty(app) ? "" : $" ({app.Split('_')[0].TruncatedForDisplay(40)})");

    public override FeatureCard? Card
    {
        get
        {
            List<FeatureRow> rows = [];
            var last = Last;
            if (last.Count == 0) rows.Add(new FeatureRow.Info("none", L10n.Tr("checks.card.none")));
            else
            {
                var month = last.Where(t => Host.Now - t.At <= Lately).ToList();
                rows.Add(new FeatureRow.Info("total", L10n.Format("checks.card.total", Count(month, OutcomeKind.Done), Count(month, OutcomeKind.Failed), Count(month, OutcomeKind.Unsure), Count(month, OutcomeKind.Stopped))));
                if (Totals(Lately).FirstOrDefault(t => t.Failed + t.Unsure >= 3) is { } worst)
                    rows.Add(new FeatureRow.Info("worst", L10n.Format("checks.card.worst", Work(worst.Work, worst.App)), L10n.Format("checks.card.worst.detail", worst.Failed + worst.Unsure, worst.All, Cause(worst.Commonest)), true));
                rows.AddRange(last.Take(Shows).Select((t, i) => new FeatureRow.Info("last." + i.ToString(CultureInfo.InvariantCulture), $"{Work(t.Work, t.App)} – {Kind(t.Outcome)}",
                    t.At.LocalDateTime.ToString("g", L10n.Culture) + (t.Cause == OutcomeCause.None ? "" : " · " + Cause(t.Cause)), t.Outcome is OutcomeKind.Failed or OutcomeKind.Unsure)));
                rows.Add(new FeatureRow.Entry("forget", L10n.Tr("checks.card.forget"), null, [new("forget", L10n.Tr("checks.card.forget.button"), () => { store.Value.Tasks.Clear(); store.Save(); NoteChange(); }, true)]));
            }
            return new("checks", L10n.Tr("checks.card.title"), L10n.Tr("checks.card.detail"), rows);
        }
    }
}
