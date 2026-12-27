using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Tests;

public sealed class FeatureLinksTests
{
    [Fact] public async Task TheMorningReportTellsWhatCareFound()
    {
        using var host = new FakeHost();
        using var all = host.Features = new Features(host, (w, e) => Assert.Fail(w + e), h => [new CareFeature(h, new CareFakePc()), new InitiativeFeature(h), new Tools.ToolsFeature(h)]);
        FeatureLinks.Connect(all);
        var report = all.Get<InitiativeFeature>().Report;
        report.Show(); await report.Running;
        Assert.Contains(host.Told, t => t.Aloud?.Contains("computer") == true && t.Aloud.All(char.IsAscii) && t.Shown.Contains(CareText.Summary(all.Get<CareFeature>().Latest!, L10n.Language)));
    }

    [Theory, InlineData(MailPhase.Ready, "free today"), InlineData(MailPhase.Expired, "could not read your calendar")]
    public async Task ACalendarThatCannotBeReadIsNoFreeDay(MailPhase phase, string aloud)
    {
        using var host = new FakeHost();
        using var all = host.Features = new Features(host, (w, e) => Assert.Fail(w + e), h => [new CareFeature(h, new CareFakePc()), new InitiativeFeature(h), new Tools.ToolsFeature(h)]);
        var tools = all.Get<Tools.ToolsFeature>();
        tools.Calendar = new FakeCalendar { Phase = phase };
        tools.Card!.Rows.OfType<FeatureRow.Toggle>().Single(r => r.Id == "calendar").Set(true);
        FeatureLinks.Connect(all);
        var report = all.Get<InitiativeFeature>().Report;
        report.Show(); await report.Running;
        Assert.Contains(host.Told, t => t.Aloud?.Contains(aloud) == true);
    }
}
