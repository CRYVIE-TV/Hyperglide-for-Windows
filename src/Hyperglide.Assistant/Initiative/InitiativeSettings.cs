namespace Hyperglide.Assistant.Initiative;

/// <summary>What the user has set for the report, the night and the alerts.</summary>
internal sealed class InitiativeSettings
{
    public bool IsReportOn { get; set; } = true;
    public TimeOnly ReportAt { get; set; } = new(8, 0);
    /// <summary>Of the last report.</summary>
    public DateOnly? ReportedOn { get; set; }
    /// <summary>Both the same: no quiet at night.</summary>
    public int NightFrom { get; set; } = 22;
    public int NightTo { get; set; } = 8;
    public int NotesADay { get; set; } = 10;
    public List<MailRule> Rules { get; set; } = [];

    public bool IsNight(DateTime local) => NightFrom != NightTo && (NightFrom < NightTo ? local.Hour >= NightFrom && local.Hour < NightTo : local.Hour >= NightFrom || local.Hour < NightTo);
}
