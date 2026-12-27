using Hyperglide.Assistant.Background;
using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Goals;
using Hyperglide.Assistant.Improvements;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.Tools;
using Hyperglide.Assistant.Trials;
namespace Hyperglide.Assistant;

/// <summary>What the parts give each other. Here, so that none of them has to know the others.</summary>
public static class FeatureLinks
{
    /// <summary>Once, before Launched.</summary>
    public static void Connect(Features all)
    {
        var (care, initiative) = (all.Get<CareFeature>(), all.Get<InitiativeFeature>());
        foreach (var f in all.All) (f.HasTurn, f.IsNight, f.IsOnlyAgreed) = (() => initiative.IsTurnFree, () => initiative.IsNight, all.IsAgreed);
        if (all.All.OfType<BackgroundFeature>().FirstOrDefault() is { } background) initiative.Schedule.ToolsFor = background.ToolsForAsync;
        initiative.AddReportPart("pc", async cancel =>
        {
            if (!care.IsOn) return await MorningReport.ComputerAsync(cancel);
            var report = await care.ReadAsync(cancel);
            return CareText.Summary(report, L10n.Language) is { Length: > 0 } text
                ? new(L10n.Tr("initiative.report.pc"), text, report.Findings.Count switch { 0 => "Your computer is in good order.", 1 => "One thing on your computer needs a look.", var n => $"{n} things on your computer need a look." }) : null;
        });
        var goals = all.Get<GoalsFeature>();
        initiative.AddReportPart("goals", _ => Task.FromResult(goals.ForReport()));
        var tools = all.Get<ToolsFeature>();
        initiative.AddReportPart("calendar", async cancel =>
        {
            if (!tools.UsesCalendar) return null;
            IReadOnlyList<Mail.CalendarEvent> day;
            // Left out without a word, it would look like a free day.
            try { day = await tools.TodayAsync(cancel); }
            catch (ToolException e) { return new(L10n.Tr("tools.calendar.report"), e.Message, "I could not read your calendar."); }
            return new(L10n.Tr("tools.calendar.report"), day.Count == 0 ? L10n.Tr("tools.calendar.free") : tools.DayText(day), day.Count switch { 0 => "Your calendar is free today.", 1 => "You have one event today.", var n => $"You have {n} events today." });
        });
        if (all.All.OfType<ImprovementsFeature>().FirstOrDefault() is not { } improvements) return;
        var s = initiative.Settings;
        // All he may ever propose to change; ImprovementSettings says to what.
        improvements.Dials = new Dictionary<ImprovementSetting, ImprovementDial>
        {
            [ImprovementSetting.NotesADay] = new(() => s.NotesADay, n => { s.NotesADay = n; initiative.SaveSettings(); }),
            [ImprovementSetting.ReportAt] = new(() => s.ReportAt.Hour * 60 + s.ReportAt.Minute, n => { s.ReportAt = new(n / 60, n % 60); initiative.SaveSettings(); }, () => s.IsReportOn),
            [ImprovementSetting.GoalLooks] = new(() => goals.Data.Looks ? 1 : 0, n => goals.SetLooks(n == 1), () => goals.Data.IsOn),
            [ImprovementSetting.LimitWarning] = new(() => initiative.Limit.WarnAt, n => initiative.Limit.WarnAt = n, () => initiative.Limit.Limit > 0),
        };
        improvements.NotesToday = () => initiative.NotesToday;
        all.Get<TrialsFeature>().Habits = () => improvements.Habits;
        all.Toolbox.OnRan = improvements.ToolRan;
    }
}
