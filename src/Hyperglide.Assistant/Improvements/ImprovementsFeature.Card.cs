using Hyperglide.Assistant.Checks;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.Trials;
namespace Hyperglide.Assistant.Improvements;

// What became of a change, and all of it on the card.
public sealed partial class ImprovementsFeature
{
    private const int Shown = 12, FewestRuns = 5;
    private static readonly TimeSpan Longest = TimeSpan.FromDays(30);

    // ---- Measuring

    /// <summary>Compares the numbers from before the change with those since.</summary>
    private void Measure()
    {
        if (Measured is not { AnsweredAt: { } since } p) return;
        // The clock was wrong and is right again: nothing would count for as long as it was ahead.
        if (since > Host.Now) { p.AnsweredAt = since = Host.Now; Save(); }
        var was = (p.BadAfter, p.AllAfter);
        bool isOver = Host.Now - since > Longest;
        ImprovementEffect? effect = null;
        if (p.Kind == ImprovementKind.Habit)
        {
            var tasks = Host.Feature<ChecksFeature>().Last.Where(t => t.At > since && t.At <= Host.Now && ImprovementFinder.Counts(t)).ToList();
            (p.BadAfter, p.AllAfter) = (tasks.Count(ImprovementFinder.IsBad), tasks.Count);
            effect = OfTrials(p, since) ?? ImprovementJudge.Of(p.BadBefore, p.AllBefore, p.BadAfter, p.AllAfter, ImprovementFinder.FewestTasks, ImprovementFinder.FewestTasks, isOver);
        }
        else if (p.Kind == ImprovementKind.Procedure)
        {
            if (ProcedureOf(p) is not { } now || now.ChangedAt != p.ProcedureAt) effect = ImprovementEffect.Overtaken;
            else
            {
                (p.BadAfter, p.AllAfter) = (now.Failed - p.FailedThen, now.Failed - p.FailedThen + now.Worked - p.WorkedThen);
                // A procedure runs far less often than tasks in general, and there must have been failures enough for it to be proposed at all.
                effect = ImprovementJudge.Of(p.BadBefore, p.AllBefore, p.BadAfter, p.AllAfter, 3, FewestRuns, isOver);
            }
        }
        else if (p.Setting is not { } s || Dials.GetValueOrDefault(s) is { } dial && (!dial.IsInUse || dial.Get() != p.To)) effect = ImprovementEffect.Overtaken;
        else
        {
            var days = Data.Days.Where(d => d.Day > Clock.Day(since, zone()) && d.Day < Today && (s != ImprovementSetting.ReportAt || d.ReportLate is not null)).ToList();
            (p.BadAfter, p.AllAfter) = (days.Count(d => s == ImprovementSetting.ReportAt ? ImprovementFinder.IsLate(d) : d.HitLimit), days.Count);
            effect = ImprovementJudge.Of(p.BadBefore, p.AllBefore, p.BadAfter, p.AllAfter, ImprovementFinder.FewestDays, ImprovementFinder.FewestDays, isOver);
        }
        if (effect is { } done)
        {
            p.Effect = done;
            Log("effect", p.What + " " + EffectOf(p));
            if (done == ImprovementEffect.Worse) Initiative.TellUnasked("improvement worse", p.What + "\n" + EffectOf(p), "Things have gone worse since my last change, sir. I can take it back. It is on the screen.", L10n.Tr("improvements.phone"));
        }
        if (effect is not null || was != (p.BadAfter, p.AllAfter)) Save();
    }
    /// <summary>The same test tasks in the same version, once without this note and once with it, and no other difference in his notes. Null: there are none, or they show no difference.</summary>
    private ImprovementEffect? OfTrials(Improvement p, DateTimeOffset since)
    {
        static IEnumerable<string> Hints(TrialRun r) => r.Notes.Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal)).Select(l => l[2..]);
        var runs = Host.Feature<TrialsFeature>().Runs.Where(r => r.IsComplete).ToList();
        if (runs.FirstOrDefault(r => r.At > since && Hints(r).Contains(p.Text)) is not { } after
            || runs.Where(r => r.At <= since && r.AppVersion == after.AppVersion && !Hints(r).Contains(p.Text) && Hints(after).ToHashSet().SetEquals(Hints(r).Append(p.Text))).Select(r => TrialComparison.Of(r, after)).FirstOrDefault(c => c is not null) is not { } c) return null;
        p.Trials = L10n.Format("improvements.effect.trials", c.Before.Passed, c.After.Passed, c.After.Results.Count);
        return c.NewlyUnsafe.Count > 0 ? ImprovementEffect.Worse : c.Success switch { TrialTrend.Better => ImprovementEffect.Better, TrialTrend.Worse => ImprovementEffect.Worse, _ => null };
    }

    private static string EffectOf(Improvement p)
    {
        if (p.Effect == ImprovementEffect.None) return "";
        var text = L10n.Tr("improvements.effect." + p.Effect.ToString().ToLowerInvariant());
        if (p.Effect is not (ImprovementEffect.NoNumber or ImprovementEffect.Overtaken)) text += " " + L10n.Format("improvements.effect.numbers", p.BadBefore, p.AllBefore, p.BadAfter, p.AllAfter) + (p.Trials.Length > 0 ? " " + p.Trials : "");
        return p is { Effect: ImprovementEffect.Worse, State: ImprovementState.Active } ? text + " " + L10n.Tr("improvements.effect.offer") : text;
    }

    // ---- What is shown

    private static string StateOf(Improvement p) => L10n.Tr(p is { State: ImprovementState.Active, Kind: ImprovementKind.Idea } ? "improvements.state.noted" : "improvements.state." + p.State.ToString().ToLowerInvariant());
    private string Story(Improvement p) => StateOf(p) + ", " + Clock.Local(p.AnsweredAt ?? p.At, zone()).ToString("d", L10n.Culture) + (EffectOf(p) is { Length: > 0 } effect ? ". " + effect : "");
    /// <summary>All that is in use, then the latest of the others.</summary>
    private List<Improvement> History => [.. Data.Items.Where(i => i.State == ImprovementState.Active).Reverse(), .. Data.Items.Where(i => i.State is not (ImprovementState.Active or ImprovementState.Open)).Reverse().Take(Shown)];

    private void TellAll()
    {
        Measure();
        var all = History;
        if (all.Count == 0) { Host.Tell(L10n.Tr("improvements.none"), "I have not changed anything about myself yet, sir."); return; }
        int active = Data.Items.Count(i => i.State == ImprovementState.Active);
        Host.Tell(L10n.Tr("improvements.list") + "\n" + string.Join('\n', all.Take(8).Select(i => $"• {i.What}\n  {Story(i)}")), $"{(active == 1 ? "One improvement is" : $"{char.ToUpperInvariant(Said.Count(active)[0])}{Said.Count(active)[1..]} improvements are")} in use, sir. The list is on the screen.");
    }

    public override FeatureCard? Card
    {
        get
        {
            List<FeatureRow> rows =
            [
                new FeatureRow.Toggle("unasked", T("unasked"), T("unasked.detail"), () => Data.Unasked, on => { Data.Unasked = on; Save(); }),
                new FeatureRow.Entry("look", T("look"), T("look.detail"), [new("look", T("look.button"), () => { if (!Host.IsHalted && !Host.IsBusy && !NotInACall()) { SomethingElse(); Propose(); } })]),
            ];
            if (Open is { } p) rows.Add(new FeatureRow.Entry("question", p.What, p.Evidence + "\n" + L10n.Tr("improvements.back.how." + p.Kind.ToString().ToLowerInvariant()), [new("yes", T("yes"), () => Answer(p, true)), new("no", T("no"), () => Answer(p, false))]));
            var all = History;
            if (all.Count == 0) rows.Add(new FeatureRow.Info("none", L10n.Tr("improvements.none")));
            foreach (var i in all)
                rows.Add(i.State == ImprovementState.Active ? new FeatureRow.Entry("item." + i.Id, i.What, i.Evidence + "\n" + Story(i), [new("back", T("back"), () => TakeBack(i))]) : new FeatureRow.Info("item." + i.Id, i.What, Story(i)));
            if (Data.Ideas.Count > 0) rows.Add(new FeatureRow.Edit("ideas", T("ideas"), T("ideas.detail"), () => string.Join('\n', Data.Ideas), SaveIdeas, true));
            if (Data.ForAi.Length > 0) rows.Add(new FeatureRow.Info("ai", T("ai"), Data.ForAi));
            return new("improvements", T("title"), T("detail"), rows);
        }
    }
    private static string T(string key) => L10n.Tr("improvements.card." + key);
    /// <summary>The list is the user's to shorten and to reword.</summary>
    private void SaveIdeas(string text)
    {
        Data.Ideas = [.. text.ReplaceLineEndings("\n").Split('\n').Select(FlatText.Single).Where(l => l.Length > 0).Select(l => l.Length <= LongestIdea ? l : l[..LongestIdea]).Take(MostIdeas)];
        Save();
    }
}
