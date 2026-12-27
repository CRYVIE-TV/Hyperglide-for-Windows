using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant;

/// <summary>What the parts give each other. Here, so that none of them has to know the others.</summary>
public static class FeatureLinks
{
    /// <summary>Once, before Launched.</summary>
    public static void Connect(Features all)
    {
        var (care, initiative) = (all.Get<CareFeature>(), all.Get<InitiativeFeature>());
        initiative.AddReportPart("pc", async cancel =>
        {
            if (!care.IsOn) return await MorningReport.ComputerAsync(cancel);
            var report = await care.ReadAsync(cancel);
            return CareText.Summary(report, L10n.Language) is { Length: > 0 } text
                ? new(L10n.Tr("initiative.report.pc"), text, report.Findings.Count switch { 0 => "Your computer is in good order.", 1 => "One thing on your computer needs a look.", var n => $"{n} things on your computer need a look." }) : null;
        });
    }
}
