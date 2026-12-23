using Hyperglide.Backends;
using Hyperglide.Settings.Testing;
using static Hyperglide.Settings.Tests.Samples;
namespace Hyperglide.Settings.Tests;

/// <summary>Another AI stands in while Claude's plan is used up.</summary>
public class FallbackTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private sealed class Rig
    {
        public DateTimeOffset Now = Noon;
        public readonly LimitFallback Fallback;
        public readonly List<string> Told = [];
        public Rig(Bench b)
        {
            b.Use("opus");
            b.SetCodex(CodexAccountStatus.ChatGPT);
            b.Settings.SwitchOnLimit = true;
            b.Models.IsActivationBusy = () => true; // The task that hit the limit.
            Fallback = new(b.Settings, b.Models, () => Now) { OnSwitched = Told.Add };
        }
    }

    [Fact] public void CodexStandsInUntilThePlanIsRenewed() => Ui.Run(async b =>
    {
        var r = new Rig(b);
        Assert.Null(await r.Fallback.SwitchAsync(Noon.AddHours(2)));
        Assert.Equal("codex", b.Settings.ProviderId());
        Assert.Equal(["Codex"], r.Told.Select(n => n.Split(' ')[0]));
        Assert.True(r.Fallback.StandsIn);
        r.Now = Noon.AddHours(1); b.Models.IsActivationBusy = () => false;
        Assert.False(r.Fallback.Return());
        r.Now = Noon.AddHours(2.1); b.Models.IsActivationBusy = () => true;
        Assert.False(r.Fallback.Return()); // Not under a running task.
        Assert.Equal("codex", b.Settings.ProviderId());
        b.Models.IsActivationBusy = () => false;
        Assert.True(r.Fallback.Return());
        Assert.Equal(("opus", false), (b.Settings.Model, r.Fallback.StandsIn));
        Assert.False(r.Fallback.Return());
    });

    [Theory] [InlineData("off"), InlineData("signed out"), InlineData("another model"), InlineData("not claude")]
    public void ItStaysWithClaude(string why) => Ui.Run(async b =>
    {
        var r = new Rig(b);
        if (why == "off") b.Settings.SwitchOnLimit = false;
        if (why == "signed out") b.CodexCheck = (_, _) => { b.SetCodex(CodexAccountStatus.SignedOut, 2); return Task.FromResult(CodexAccountStatus.SignedOut); };
        if (why == "another model") b.CodexCheck = (_, _) => { b.Settings.SetModel("haiku"); return Task.FromResult(CodexAccountStatus.ChatGPT); };
        if (why == "not claude") b.Settings.Model = Astra;
        var before = b.Settings.Model;
        var problem = await r.Fallback.SwitchAsync(null);
        Assert.NotNull(problem);
        Assert.Equal(why is "off" or "not claude", problem.Length == 0);
        Assert.Equal(why == "another model" ? "haiku" : before, b.Settings.Model);
        Assert.False(r.Fallback.StandsIn);
        Assert.Empty(r.Told);
    });

    [Fact] public void TheUsersOwnChoiceStays() => Ui.Run(async b =>
    {
        var r = new Rig(b);
        Assert.Null(await r.Fallback.SwitchAsync(null));
        Assert.Equal(Noon.AddHours(1), r.Fallback.ReturnsAt); // It wasn't told.
        b.Models.IsActivationBusy = () => false;
        Assert.Null(await b.Models.SelectAsync(b.Settings.Model)); // Codex, by hand.
        r.Now = Noon.AddDays(1);
        Assert.False(r.Fallback.Return());
        Assert.Equal("codex", b.Settings.ProviderId());
    });
}
