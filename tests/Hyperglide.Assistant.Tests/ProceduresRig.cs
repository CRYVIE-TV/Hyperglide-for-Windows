using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.Procedures;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Tests;

/// <summary>Procedures beside the schedule, which gets the words first as in the app.</summary>
internal sealed class ProceduresRig : IDisposable
{
    public readonly FakeHost Host = new();
    public ProceduresFeature It = null!;
    public InitiativeFeature Initiative = null!;
    public ProceduresRig() { Host.Answer = _ => true; Host.OnStart = t => Host.Features!.TaskBegan(t); Start(); }
    public void Start()
    {
        Host.Features = new(Host, (w, e) => Assert.Fail(w + e), h => [new InitiativeFeature(h, InitiativeRig.Warsaw), new ProceduresFeature(h)]);
        It = Host.Features.Get<ProceduresFeature>();
        Initiative = Host.Features.Get<InitiativeFeature>();
        Initiative.AddReportPart("pc", _ => Task.FromResult<ReportPart?>(null));
        Initiative.Settings.IsReportOn = false;
        Host.Features.Launched();
    }
    public bool Say(string text) { bool taken = Host.Features!.Take(text, InputSource.Typed); It.Working.Wait(5000); return taken; }
    public void Tick() { Host.Features!.Tick(); It.Working.Wait(5000); Initiative.Schedule.Running.Wait(5000); }
    public void Settle() { for (int i = 0; i < 12; i++) { Host.Now += TimeSpan.FromSeconds(5); Tick(); } }
    public void End(OutcomeKind kind = OutcomeKind.Done, OutcomeCause cause = OutcomeCause.None, TaskWork work = TaskWork.Screen)
    {
        Host.Features!.TaskChecked(new(kind, cause) { Work = work });
        Host.Features.TaskEnded(kind switch { OutcomeKind.Done => TaskEnd.Done, OutcomeKind.Stopped => TaskEnd.Stopped, _ => TaskEnd.Failed });
    }
    public void Do(string task, OutcomeKind kind = OutcomeKind.Done) { Host.Features!.TaskBegan(task); End(kind); }
    /// <summary>The procedure most tests need.</summary>
    public ProcedureInfo Invoice()
    {
        Assert.True(Say("zapisz procedurę faktura:\n1. Otwórz Excela\n2. Wpisz dane klienta {klient}\n3. Zapisz jako PDF\nWywołanie: zrób fakturę dla {klient}\nZapytaj przed: wysłaniem\nUdało się, gdy: plik PDF jest w folderze"));
        return It.All.Single();
    }
    public Task<string> Use(string tool, params string[] a) => Host.Tools.RunAsync(tool, a, async q => { if (!await Host.ConfirmAsync(q)) throw new OperationCanceledException(); }, default);
    public string Last => Host.Told[^1].Shown;
    public FeatureRow Row(string id) => It.Card!.Rows.First(r => r.Id == id);
    public void Press(string row, string button) { ((FeatureRow.Entry)Row(row)).Buttons.First(b => b.Id == button).Press(); It.Working.Wait(5000); }
    public void Dispose() { Host.Features!.Dispose(); Host.Dispose(); }
}
