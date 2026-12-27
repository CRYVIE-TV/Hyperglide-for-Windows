using Hyperglide.Assistant.Goals;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Tests;

/// <summary>Goals next to Initiative in a fake app, on a Warsaw clock. It starts on Wednesday, 4 March 2026, at 10:00; the first look is due on Sunday, 8 March, at 17:00.</summary>
internal sealed class GoalsRig : IDisposable
{
    public static readonly DateTimeOffset Sunday = InitiativeRig.At(3, 8, 17);
    public readonly FakeHost Host = new();
    public GoalsFeature It = null!;
    public GoalsRig() => Start();
    public void Start()
    {
        Host.Features = new(Host, (w, e) => Assert.Fail(w + e), h => [new InitiativeFeature(h, InitiativeRig.Warsaw), new GoalsFeature(h, InitiativeRig.Warsaw)]);
        It = Host.Features.Get<GoalsFeature>();
        Host.Features.Get<InitiativeFeature>().Settings.IsReportOn = false;
        Host.OnStart = Host.Features.TaskBegan;
        Host.Features.Launched();
    }
    public void Restart() { Host.Features!.Dispose(); Start(); }
    public void Go(DateTimeOffset at) { Host.Now = at; Tick(); }
    public void Tick() { Host.Features!.Tick(); It.Looking.Wait(5000); }
    public void Settle() { for (int i = 0; i < 8; i++) { Host.Now += TimeSpan.FromSeconds(5); Tick(); } }
    public bool Say(string text) { bool taken = Host.Features!.Take(text, InputSource.Voice); It.Looking.Wait(5000); It.Removing.Wait(5000); return taken; }
    public Goal Goal(string name) => It.Data.Goals.Single(g => g.Name == name);
    public string Shown => Host.Told[^1].Shown;
    public FeatureRow Row(string id) => It.Card!.Rows.Single(r => r.Id == id);
    public void Press(string row, string button) { ((FeatureRow.Entry)Row(row)).Buttons.Single(b => b.Id == button).Press(); It.Looking.Wait(5000); It.Removing.Wait(5000); }
    public Task<string> Use(string tool, params string[] a) => Host.Tools.RunAsync(tool, a, q => { Host.Asked.Add(q); return Host.Answer(q) ? Task.CompletedTask : throw new OperationCanceledException(); }, default);
    public void Dispose() { Host.Features!.Dispose(); Host.Dispose(); }
}
