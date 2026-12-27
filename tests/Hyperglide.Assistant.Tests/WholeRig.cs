using Hyperglide.Assistant.Background;
using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Checks;
using Hyperglide.Assistant.Goals;
using Hyperglide.Assistant.Improvements;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.LongTasks;
using Hyperglide.Assistant.Procedures;
using Hyperglide.Assistant.Research;
using Hyperglide.Assistant.Tools;
using Hyperglide.Assistant.Trials;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

/// <summary>All parts of the assistant as the app has them: the same ones in the same order, joined by FeatureLinks. Only the PC, the internet, the calendar and the model are fakes. Wednesday, 4 March 2026, 10:00 in Warsaw.</summary>
internal sealed class WholeRig : IDisposable
{
    public readonly FakeHost Host = new();
    public readonly CareFakePc Pc = new();
    public readonly FakeWeb Web = new();
    public readonly FakeService Service = new();
    public readonly FakeCalendar Calendar = new();
    public WholeRig(bool withReport = false) { Host.OnStart = t => Host.Features!.TaskBegan(t); Start(withReport); }
    public void Start(bool withReport = false)
    {
        Host.Features = new(Host, (w, e) => Assert.Fail(w + e), h =>
        [
            new CareFeature(h, Pc) { SampleTime = TimeSpan.Zero }, new InitiativeFeature(h, InitiativeRig.Warsaw), new LongTasksFeature(h), new ChecksFeature(h), new ProceduresFeature(h),
            new ToolsFeature(h, new FileDesk(new PcCare(), new CarePlaces(Host.Folder, [], [Host.Folder])) { AsksWindows = false }, new ConnectionCaller(Service)) { Calendar = Calendar, Zone = InitiativeRig.Warsaw },
            new ResearchFeature(h, Web, new FakeWeb(), TimeSpan.Zero), new BackgroundFeature(h), new GoalsFeature(h, InitiativeRig.Warsaw), new TrialsFeature(h), new ImprovementsFeature(h, InitiativeRig.Warsaw),
        ]);
        FeatureLinks.Connect(Host.Features);
        Of<InitiativeFeature>().Settings.IsReportOn = withReport;
        Host.Features.Launched();
    }
    public void Restart(bool withReport = false) { Host.Features!.Dispose(); Start(withReport); }
    public T Of<T>() where T : AssistantFeature => Host.Features!.Get<T>();

    /// <summary>Who takes the words, in the order of the app: "app" for what the app itself takes first, "" for nobody, so that they go on to the commands and the model.</summary>
    public string Say(string text)
    {
        var control = ControlRequest.Of(text);
        if (control?.Wish is ControlWish.Halt or ControlWish.Remember or ControlWish.Recall || Host.IsBusy && control?.Wish == ControlWish.Stop) return "app";
        var by = Host.Features!.All.FirstOrDefault(f => f.Take(text, InputSource.Typed));
        Wait();
        return by?.GetType().Name.Replace("Feature", "") ?? "";
    }
    public void Wait()
    {
        foreach (var t in new[] { Of<GoalsFeature>().Looking, Of<GoalsFeature>().Removing, Of<ProceduresFeature>().Working, Of<LongTasksFeature>().Offering, Of<BackgroundFeature>().Accepting, Of<InitiativeFeature>().Schedule.Running, Of<InitiativeFeature>().Report.Running, Of<CareFeature>().Running, Of<ResearchFeature>().Running, Of<ImprovementsFeature>().Looking, Of<ImprovementsFeature>().Accepting })
            t.Wait(5000);
    }
    public void Tick() { Host.Features!.Tick(); Wait(); }
    /// <summary>The app's own rhythm. Gives when each thing was told, in seconds.</summary>
    public List<(int At, string Shown)> Ticks(int seconds)
    {
        List<(int, string)> told = [];
        for (int s = 0; s < seconds; s += 5)
        {
            int before = Host.Told.Count;
            Tick();
            told.AddRange(Host.Told.Skip(before).Select(t => (s, t.Shown)));
            Host.Now += TimeSpan.FromSeconds(5);
        }
        return told;
    }
    public void End(OutcomeKind kind = OutcomeKind.Done)
    {
        Host.Features!.TaskChecked(new(kind, OutcomeCause.None) { Work = TaskWork.Screen });
        Host.Features.TaskEnded(kind switch { OutcomeKind.Done => TaskEnd.Done, OutcomeKind.Stopped => TaskEnd.Stopped, _ => TaskEnd.Failed });
    }
    public Task<string> Use(string tool, params string[] a) => Host.Tools.RunAsync(tool, a, q => { Host.Asked.Add(q); return Host.Answer(q) ? Task.CompletedTask : throw new OperationCanceledException(); }, default);

    // ---- Something for every part to be asked about

    public void HasGoal() { Of<GoalsFeature>().Data.Goals.Add(new() { Name = "Hiszpański", MadeAt = Host.Now.AddDays(-10), MovedAt = Host.Now.AddDays(-3) }); ((FeatureRow.Toggle)Of<GoalsFeature>().Card!.Rows.First(r => r.Id == "on")).Set(true); } // The switch writes it down.
    /// <summary>He has just asked whether to do the next step.</summary>
    public void GoalAsks(string step = "Znajdź kurs hiszpańskiego")
    {
        if (Of<GoalsFeature>().Data.Goals.Count == 0) HasGoal();
        Host.Ai = (_, _) => $"PC: {step}";
        Assert.Equal("Goals", Say("co dalej z celem hiszpański"));
    }
    public void HasProcedure()
    {
        Host.Answer = _ => true;
        Assert.Equal("Procedures", Say("zapisz procedurę faktura:\n1. Otwórz Excela\n2. Wpisz dane klienta {klient}\nWywołanie: zrób fakturę dla {klient}"));
        Host.Answer = _ => false;
    }
    public void HasLongTask(string words = "przygotuj ofertę dla szkoły", OutcomeKind end = OutcomeKind.Failed)
    {
        Host.Features!.TaskBegan(words);
        Use("task.plan", "zbierz ceny", "napisz ofertę").Wait();
        End(end);
    }
    public JobResult HasProposal(string proposal = "Usuń stare faktury z pulpitu")
    {
        var r = new JobResult("job1", 1, Host.Now, "porównaj ceny pralek", JobEnd.Done, "Najtańsza jest A.", null, [], [], proposal, false, true);
        Host.Store<BackgroundData>("background").Also(s => { s.Value.Results.Add(r); s.Value.Untold.Add(r.Id); s.Save(); });
        return r;
    }
    /// <summary>He has just asked whether to change something about himself.</summary>
    public void ImprovementAsks(OutcomeCause cause = OutcomeCause.StepFailed)
    {
        for (int i = 0; i < 12; i++) Host.Features!.TaskChecked(new(i < 6 ? OutcomeKind.Done : OutcomeKind.Unsure, i < 6 ? OutcomeCause.None : cause) { Work = TaskWork.Screen });
        Assert.Equal("Improvements", Say("jak możesz się poprawić"));
        Assert.NotNull(Of<ImprovementsFeature>().Open);
    }
    public void HasEverything()
    {
        HasProposal();
        Restart();
        HasGoal(); HasProcedure(); HasLongTask();
        ImprovementAsks(); Assert.Equal("Improvements", Say("tak"));
        Assert.Equal("Initiative", Say("przypomnij mi jutro o 9 o śmieciach"));
        Ticks(60);
    }
    public void Dispose() { Host.Features!.Dispose(); Host.Dispose(); }
}
internal static class Also_ { public static void Also<T>(this T it, Action<T> act) => act(it); }
