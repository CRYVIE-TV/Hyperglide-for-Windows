namespace Hyperglide.Assistant.Improvements;

/// <summary>All the settings he may ever propose to change. Nothing about consent, risk, privacy, calls, spending, security, the system, autostart or installing belongs here.</summary>
public enum ImprovementSetting
{
    /// <summary>How many unasked notes a day may bring. Only fewer.</summary>
    NotesADay,
    /// <summary>The hour of the morning report, in minutes since midnight.</summary>
    ReportAt,
    /// <summary>The weekly look at the goals, 1 or 0. Only off.</summary>
    GoalLooks,
    /// <summary>At what percentage of the daily AI limit the user is warned. Only earlier; the limit itself is not his to touch.</summary>
    LimitWarning,
}

/// <summary>The way to one setting.</summary>
/// <param name="IsUsed">False: what it belongs to is switched off now. Then it isn't proposed, but can still be taken back. Null: always.</param>
public sealed record ImprovementDial(Func<int> Get, Action<int> Set, Func<bool>? IsUsed = null)
{
    public bool IsInUse => IsUsed?.Invoke() != false;
}

/// <summary>Which change of a setting is allowed at all, whoever thought of it.</summary>
internal static class ImprovementSettings
{
    public static readonly int[] Notes = [3, 5, 10], Warnings = [50, 60, 70];
    public const int Earliest = 5 * 60, Latest = 11 * 60 + 30;

    public static bool May(ImprovementSetting setting, int from, int to) => setting switch
    {
        ImprovementSetting.NotesADay => to < from && Notes.Contains(to),
        ImprovementSetting.ReportAt => from != to && from is >= Earliest and < 12 * 60 && to is >= Earliest and <= Latest && to % 30 == 0,
        ImprovementSetting.GoalLooks => (from, to) == (1, 0),
        ImprovementSetting.LimitWarning => to < from && from <= 100 && Warnings.Contains(to),
        _ => false,
    };

    public static string Name(ImprovementSetting setting) => L10n.Tr("improvements.setting." + setting.ToString().ToLowerInvariant());
    public static string Value(ImprovementSetting setting, int value) => setting switch
    {
        ImprovementSetting.ReportAt => Initiative.Said.Written(new TimeOnly(value / 60 % 24, value % 60)),
        ImprovementSetting.GoalLooks => L10n.Tr(value == 0 ? "improvements.off" : "improvements.on"),
        ImprovementSetting.LimitWarning => value + "%",
        _ => value.ToString(L10n.Culture),
    };
}
