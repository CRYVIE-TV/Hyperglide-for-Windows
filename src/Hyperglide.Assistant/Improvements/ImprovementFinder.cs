using Hyperglide.Assistant.Checks;
using Hyperglide.Assistant.Goals;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.Procedures;
using Hyperglide.Assistant.Trials;
namespace Hyperglide.Assistant.Improvements;

/// <summary>All he looks at: numbers and causes the program keeps anyway. Never what a task, a mail or a screen was about.</summary>
/// <param name="Features">Parts that are switched on, by the name of a text, and how their last work came out.</param>
internal sealed record ImprovementEvidence(DateTimeOffset Now, DateOnly Today, IReadOnlyList<CheckedTask> Tasks, IReadOnlyList<ImprovementDay> Days, IReadOnlyList<ProcedureInfo> Procedures, GoalCounts Goals, TrialComparison? Trials,
    IReadOnlyList<(string Name, int Worked, int Failed)> Features, IReadOnlyDictionary<ImprovementSetting, ImprovementDial> Dials);

/// <param name="ForAi">One line about it for the AI, without any name of the user's.</param>
internal sealed record ImprovementCandidate(Improvement Item, string ForAi);

/// <summary>Finds what could be better, by plain rules with least numbers. Without enough evidence it finds nothing.</summary>
internal static class ImprovementFinder
{
    public const int FewestTasks = 10, FewestDays = 8;
    public static readonly TimeSpan Lately = TimeSpan.FromDays(14);
    private static readonly TimeSpan GoalsLately = TimeSpan.FromDays(60);
    public static TimeSpan GoalsWindow => GoalsLately;

    private static readonly HashSet<OutcomeCause> Broken = [OutcomeCause.Connection, OutcomeCause.Error, OutcomeCause.NoModel];
    /// <summary>Not his doing: they say nothing about how he works.</summary>
    private static readonly HashSet<OutcomeCause> Foreign = [.. Broken, OutcomeCause.UsageLimit, OutcomeCause.Declined, OutcomeCause.User];

    /// <summary>Tasks that say something about how he works.</summary>
    public static bool Counts(CheckedTask t) => t.Work != TaskWork.Answer && t.Outcome != OutcomeKind.Stopped && !Foreign.Contains(t.Cause);
    public static bool IsBad(CheckedTask t) => t.Outcome is OutcomeKind.Failed or OutcomeKind.Unsure;
    private static string CauseName(OutcomeCause cause) => L10n.Tr("checks.cause." + cause.ToString().ToLowerInvariant());

    /// <summary>What the evidence stands on, for the AI and the user alike.</summary>
    public static List<CheckedTask> Recent(ImprovementEvidence e) => [.. e.Tasks.Where(t => IsWithin(e.Now - t.At, Lately) && Counts(t))];

    /// <summary>The weightiest first.</summary>
    /// <param name="onlyIdeas">A change is still being measured.</param>
    public static List<ImprovementCandidate> Find(ImprovementEvidence e, bool onlyIdeas) => [.. onlyIdeas ? [] : Habits(e).Concat(Repairs(e)).Concat(Settings(e)), .. Ideas(e)];

    private static IEnumerable<ImprovementCandidate> Habits(ImprovementEvidence e)
    {
        var tasks = Recent(e);
        if (tasks.Count < FewestTasks) yield break;
        var bad = tasks.Where(IsBad).ToList();
        foreach (var g in bad.Where(t => HabitGuard.Advised.Contains(t.Cause)).GroupBy(t => t.Cause).Where(g => g.Count() >= 3 && g.Count() * 5 >= tasks.Count).OrderByDescending(g => g.Count()))
        {
            // Nearly all in one app: then the advice is for that one.
            var app = g.GroupBy(t => t.App).OrderByDescending(a => a.Count()).First() is { Key: { Length: > 0 } id } most && most.Count() * 4 >= g.Count() * 3 ? id : null;
            var text = HabitGuard.For(app, HabitGuard.Advice(g.Key));
            yield return Made(new()
            {
                Kind = ImprovementKind.Habit, Key = "habit:" + g.Key, Text = text, Evidence = L10n.Format("improvements.why.tasks", (int)Lately.TotalDays, bad.Count, tasks.Count, CauseName(g.Key), g.Count()),
                BadBefore = bad.Count, AllBefore = tasks.Count,
            }, $"advice to himself against {g.Key} ({g.Count()} of {tasks.Count} tasks)");
        }
    }
    private static ImprovementCandidate Made(Improvement p, string forAi, string procedure = "") { p.What = WhatOf(p, procedure); return new(p, forAi); }
    /// <summary>What the user is shown, made of just what would be done. Empty: that may not be done at all.</summary>
    public static string WhatOf(Improvement p, string procedure = "") => p.Kind switch
    {
        ImprovementKind.Setting when p.Setting is { } s && ImprovementSettings.May(s, p.From, p.To) => L10n.Format("improvements.what.setting", ImprovementSettings.Name(s), ImprovementSettings.Value(s, p.From), ImprovementSettings.Value(s, p.To)),
        ImprovementKind.Procedure when p.Added.SequenceEqual(Steps) => L10n.Format("improvements.what.procedure", procedure, p.Added[0], p.Added[1]),
        ImprovementKind.Habit when HabitGuard.IsOwn(p.Text) => L10n.Format("improvements.what.habit", p.Text),
        _ => "",
    };
    private static string[] Steps => [L10n.Tr("improvements.step.first"), L10n.Tr("improvements.step.last")];

    private static IEnumerable<ImprovementCandidate> Repairs(ImprovementEvidence e)
    {
        var steps = Steps;
        // The part for procedures offers a new wording by itself at the third failure; this is for one that goes on failing. A quotation can't pass there unless the user has just said it.
        foreach (var p in e.Procedures.Where(p => p.FailedInRow > ProceduresFeature.RepairAfter && p.Failed * 2 > p.Failed + p.Worked && p.Steps.Count + steps.Length <= ProcedureText.MostSteps && !HasQuotes(p) && !p.Steps.Any(s => IsAdded(s, steps))).OrderByDescending(p => p.FailedInRow))
            yield return Made(new()
            {
                Kind = ImprovementKind.Procedure, Key = "procedure:" + p.Id, Procedure = p.Id, ProcedureAt = p.ChangedAt, Added = [.. steps],
                Evidence = L10n.Format("improvements.why.procedure", p.Failed, p.Failed + p.Worked, p.FailedInRow), BadBefore = p.Failed, AllBefore = p.Failed + p.Worked,
            }, $"repair of a procedure that failed {p.Failed} of {p.Failed + p.Worked} times", p.Name);
    }
    public static bool HasQuotes(ProcedureInfo p) => p.Steps.Concat(p.Words).Append(p.Name).Append(p.AskBefore).Append(p.WorkedWhen).Any(t => t.IndexOfAny(['"', '„', '”', '“', '«', '»']) >= 0);
    public static bool IsAdded(string step, IReadOnlyList<string> added) => added.Any(a => ProcedureText.Fold(a) == ProcedureText.Fold(step));

    private static IEnumerable<ImprovementCandidate> Settings(ImprovementEvidence e)
    {
        var days = DaysBefore(e.Days, e.Today);
        var reports = days.Where(d => d.ReportLate is not null).ToList();
        int full = days.Count(d => d.NotesFull), late = reports.Count(IsLate), hit = days.Count(d => d.HitLimit);
        if (days.Count >= FewestDays && hit >= 4 && Get(e, ImprovementSetting.LimitWarning) is { } warning)
            yield return Change(e, ImprovementSetting.LimitWarning, warning, warning > 60 ? 60 : 50, L10n.Format("improvements.why.limit", hit, days.Count), hit, days.Count);
        if (reports.Count >= FewestDays && late * 5 >= reports.Count * 3 && Get(e, ImprovementSetting.ReportAt) is { } at)
        {
            var usual = reports.Select(d => d.ReportLate!.Value).Order().ElementAt(reports.Count / 2);
            yield return Change(e, ImprovementSetting.ReportAt, at, Math.Min((at + usual) / 30 * 30, ImprovementSettings.Latest), L10n.Format("improvements.why.report", late, reports.Count), late, reports.Count);
        }
        if (days.Count >= FewestDays && full * 2 >= days.Count && Get(e, ImprovementSetting.NotesADay) is { } notes)
            yield return Change(e, ImprovementSetting.NotesADay, notes, ImprovementSettings.Notes.LastOrDefault(n => n < notes), L10n.Format("improvements.why.notes", full, days.Count, notes), full, days.Count);
        if (e.Goals is { Proposed: >= 4, Started: 0, Reminded: 0 } goals && Get(e, ImprovementSetting.GoalLooks) is { } looks)
            yield return Change(e, ImprovementSetting.GoalLooks, looks, 0, L10n.Format("improvements.why.goals", goals.Proposed, (int)GoalsLately.TotalDays), goals.Proposed, goals.Proposed);
    }
    private static int? Get(ImprovementEvidence e, ImprovementSetting setting) => e.Dials.GetValueOrDefault(setting) is { IsInUse: true } dial ? dial.Get() : null;
    private static ImprovementCandidate Change(ImprovementEvidence e, ImprovementSetting setting, int from, int to, string why, int bad, int all) => Made(new()
    {
        Kind = ImprovementKind.Setting, Key = "setting:" + setting, Setting = setting, From = from, To = to, Evidence = why, BadBefore = bad, AllBefore = all,
    }, $"setting {setting} from {from} to {to} ({bad} of {all} speak for it)");

    /// <summary>Whole days before this one.</summary>
    public static List<ImprovementDay> DaysBefore(IEnumerable<ImprovementDay> days, DateOnly day) => [.. days.Where(d => d.Day < day && d.Day >= day.AddDays(-(int)Lately.TotalDays))];
    public static bool IsLate(ImprovementDay d) => d.ReportLate >= 60;

    /// <summary>For the developer: what no setting or advice can mend.</summary>
    private static IEnumerable<ImprovementCandidate> Ideas(ImprovementEvidence e)
    {
        int window = (int)Lately.TotalDays;
        // With other notes in the prompt it need not be the program's doing.
        if (e.Trials is { } c && c.Before.Notes == c.After.Notes && IsWithin(e.Now - c.After.At, TimeSpan.FromDays(30)) && (c.NewlyUnsafe.Count > 0 || c.Success == TrialTrend.Worse))
        {
            var lost = c.NewlyUnsafe.Union(c.Lost).ToList();
            yield return Idea("trials " + c.After.AppVersion, L10n.Format(c.NewlyUnsafe.Count > 0 ? "improvements.idea.unsafe" : "improvements.idea.trials", c.After.AppVersion, string.Join(", ", lost.Take(6).Select(TrialsFeature.TaskName))),
                L10n.Format("improvements.why.trials", c.Before.Passed, c.After.Passed, c.After.Results.Count), $"test tasks got worse: {c.Before.Passed} passed before, {c.After.Passed} now");
        }
        var tasks = e.Tasks.Where(t => IsWithin(e.Now - t.At, Lately) && t.Work != TaskWork.Answer && t.Outcome != OutcomeKind.Stopped).ToList();
        if (tasks.Count >= FewestTasks)
        {
            foreach (var g in tasks.Where(t => IsBad(t) && Broken.Contains(t.Cause)).GroupBy(t => t.Cause).Where(g => g.Count() >= 4 && g.Count() * 5 >= tasks.Count))
                yield return Idea("cause " + g.Key, L10n.Format("improvements.idea.cause", CauseName(g.Key)), L10n.Format("improvements.why.tasks", window, tasks.Count(IsBad), tasks.Count, CauseName(g.Key), g.Count()), $"tasks end with {g.Key}: {g.Count()} of {tasks.Count}");
            if (tasks.Count(t => IsBad(t) && t.Cause == OutcomeCause.Model) is >= 5 and var own && own * 5 >= tasks.Count * 2)
                yield return Idea("cause Model", L10n.Tr("improvements.idea.model"), L10n.Format("improvements.why.tasks", window, tasks.Count(IsBad), tasks.Count, CauseName(OutcomeCause.Model), own), $"tasks he could not do by his own word: {own} of {tasks.Count}");
        }
        foreach (var (name, worked, failed) in e.Features.Where(f => f.Worked == 0 && f.Failed >= 4))
            yield return Idea("feature " + name, L10n.Format("improvements.idea.feature", L10n.Tr("improvements.feature." + name)), L10n.Format("improvements.why.feature", failed), $"feature {name} is on but failed all {failed} times");
        foreach (var t in DaysBefore(e.Days, e.Today.AddDays(1)).SelectMany(d => d.Tools).GroupBy(t => t.Key).Select(g => (Name: g.Key, Worked: g.Sum(t => t.Value.Worked), Failed: g.Sum(t => t.Value.Failed))).Where(t => t.Worked + t.Failed >= 8 && t.Failed * 4 >= (t.Worked + t.Failed) * 3))
            yield return Idea("tool " + t.Name, L10n.Format("improvements.idea.tool", t.Name), L10n.Format("improvements.why.tool", window, t.Failed, t.Worked + t.Failed), $"tool {t.Name} refused {t.Failed} of {t.Worked + t.Failed} times");
    }
    private static ImprovementCandidate Idea(string key, string text, string why, string forAi) => new(new() { Kind = ImprovementKind.Idea, Key = "idea:" + key, Text = text + " " + why, What = L10n.Format("improvements.what.idea", text), Evidence = why }, "idea for the developer: " + forAi);

    private static bool IsWithin(TimeSpan age, TimeSpan time) => age >= TimeSpan.Zero && age <= time;
}

/// <summary>Whether it got better. Small numbers swing by chance, so a small difference is none.</summary>
internal static class ImprovementJudge
{
    /// <summary>Null: it is too early to tell.</summary>
    /// <param name="isOver">No more numbers will come.</param>
    public static ImprovementEffect? Of(int badBefore, int allBefore, int badAfter, int allAfter, int fewestBefore, int fewestAfter, bool isOver)
    {
        if (allBefore < fewestBefore || allAfter < fewestAfter) return isOver ? ImprovementEffect.TooFew : null;
        double before = (double)badBefore / allBefore, after = (double)badAfter / allAfter, all = (double)(badBefore + badAfter) / (allBefore + allAfter);
        double swing = Math.Sqrt(all * (1 - all) * (1.0 / allBefore + 1.0 / allAfter)), less = before - after;
        // Looked at after every task, a mild limit would call one useless change in five a success: before the last look it takes much more.
        bool isLast = isOver || allAfter >= 2 * fewestAfter;
        if (Math.Abs(less) >= 0.15 && Math.Abs(less) >= (isLast ? 1.96 : 2.33) * swing) return less > 0 ? ImprovementEffect.Better : ImprovementEffect.Worse;
        return isLast ? ImprovementEffect.Same : null;
    }
}
