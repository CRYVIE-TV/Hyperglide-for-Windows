using Hyperglide.Assistant.Background;
using Hyperglide.Assistant.Checks;
using Hyperglide.Assistant.Goals;
using Hyperglide.Assistant.Improvements;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.Procedures;
using Hyperglide.Assistant.Research;
using Hyperglide.Assistant.Trials;
namespace Hyperglide.Assistant.Tests;

/// <summary>His improvements beside all the parts whose numbers he reads, on a Warsaw clock, from Wednesday, 4 March 2026, at 10:00.</summary>
internal sealed class ImprovementsRig : IDisposable
{
    public readonly FakeHost Host = new();
    public ImprovementsFeature It = null!;
    public InitiativeFeature Initiative = null!;
    public int Warning = 80, NotesToday;
    public ImprovementsRig() { Host.OnStart = t => Host.Features!.TaskBegan(t); Start(); }
    public void Start()
    {
        Host.Features = new(Host, (w, e) => Assert.Fail(w + e), h => [new InitiativeFeature(h, InitiativeRig.Warsaw), new ChecksFeature(h), new ProceduresFeature(h), new ResearchFeature(h), new BackgroundFeature(h),
            new GoalsFeature(h, InitiativeRig.Warsaw), new TrialsFeature(h), new ImprovementsFeature(h, InitiativeRig.Warsaw)]);
        (It, Initiative) = (Host.Features.Get<ImprovementsFeature>(), Host.Features.Get<InitiativeFeature>());
        Initiative.Settings.IsReportOn = false;
        var goals = Host.Features.Get<GoalsFeature>();
        It.Dials = new Dictionary<ImprovementSetting, ImprovementDial>
        {
            [ImprovementSetting.NotesADay] = new(() => Initiative.Settings.NotesADay, n => Initiative.Settings.NotesADay = n),
            [ImprovementSetting.ReportAt] = new(() => Initiative.Settings.ReportAt.Hour * 60 + Initiative.Settings.ReportAt.Minute, n => Initiative.Settings.ReportAt = new(n / 60, n % 60)),
            [ImprovementSetting.GoalLooks] = new(() => goals.Data.Looks ? 1 : 0, n => goals.Data.Looks = n == 1),
            [ImprovementSetting.LimitWarning] = new(() => Warning, n => Warning = n),
        };
        foreach (var f in Host.Features.All) (f.HasTurn, f.IsNight, f.IsOnlyAgreed) = (() => Initiative.IsTurnFree, () => Initiative.IsNight, Host.Features.IsAgreed);
        It.NotesToday = () => NotesToday;
        Host.Features.Launched();
    }
    public void Restart() { Host.Features!.Dispose(); Start(); }
    public T Get<T>() where T : AssistantFeature => Host.Features!.Get<T>();
    private void Wait() { It.Looking.Wait(5000); It.Accepting.Wait(5000); }
    public bool Say(string text) { bool taken = Host.Features!.Take(text, InputSource.Voice); Wait(); return taken; }
    public void Tick() { Host.Features!.Tick(); Wait(); }
    public void Settle() { for (int i = 0; i < 12; i++) { Host.Now += TimeSpan.FromSeconds(5); Tick(); } }
    /// <summary>Tasks that ended, a minute apart.</summary>
    public void Tasks(int count, OutcomeKind kind = OutcomeKind.Done, OutcomeCause cause = OutcomeCause.None, string app = "chrome", TaskWork work = TaskWork.Screen)
    {
        for (int i = 0; i < count; i++) { Host.Now += TimeSpan.FromMinutes(1); Host.Features!.TaskChecked(new(kind, cause) { Work = work, AppId = app }); }
    }
    /// <summary>Four of ten tasks failed for one cause.</summary>
    public void Failing(OutcomeCause cause = OutcomeCause.StepFailed) { Tasks(6); Tasks(2, OutcomeKind.Unsure, cause, "excel"); Tasks(2, OutcomeKind.Unsure, cause); }
    public Improvement Open => It.Open!;
    public string Last => Host.Told[^1].Shown;
    public string Aloud => Host.Told[^1].Aloud!;
    public FeatureRow Row(string id) => It.Card!.Rows.Single(r => r.Id == id);
    public void Press(string row, string button) { ((FeatureRow.Entry)Row(row)).Buttons.Single(b => b.Id == button).Press(); Wait(); }
    public void Dispose() { Host.Features!.Dispose(); Host.Dispose(); }
}
