namespace Hyperglide.Core;

/// <summary>Decides whether keys may be sent to the foreground window. Two cases are unsafe: `open` gave up waiting for the app
/// to come to the front, so the next `type` would land in the previous one (the executor keeps a KeyboardHold on the opened
/// app); and a system alert came up that the model never saw, where a plain Return can press its default button. Clicks are
/// not held: they name their own target, and the executor re-checks it.</summary>
public static class KeyboardTarget
{
    public enum Verdict
    {
        Proceed,
        /// <summary>Not in front yet: poll again.</summary>
        Wait,
        /// <summary>The deadline passed and another app is still in front.</summary>
        Refuse,
    }

    /// <summary>Hyperglide's own process and an unreadable foreground window count as "not yet", never as a match.</summary>
    public static Verdict Check(int? pending, int? front, int ownPid, bool deadlinePassed) =>
        pending is null || (front is { } f && f == pending && f != ownPid) ? Verdict.Proceed : deadlinePassed ? Verdict.Refuse : Verdict.Wait;

    /// <summary>Feedback for a refused keyboard action, so the model looks before trying again.</summary>
    public static string RefusalMessage(string? front, string expected) =>
        $"keys not sent: {front ?? "another app"} is in front, not {expected}; look again";

    /// <summary>System alerts that can come up on their own: User Account Control, SmartScreen and Windows Error Reporting.
    /// Windows' credential dialogs are left out because the password-field check already refuses to type there.</summary>
    public static readonly IReadOnlySet<string> SystemPromptAppIds =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "consent", "smartscreen", "werfault", "wersvc" };

    /// <summary>The front app is one of those system alerts, and it isn't what the model last saw.</summary>
    public static bool IsUnseenSystemPrompt(string? frontAppId, string? observedAppId) =>
        frontAppId is not null && SystemPromptAppIds.Contains(frontAppId) && !frontAppId.Equals(observedAppId, StringComparison.OrdinalIgnoreCase);

    public static string SystemPromptMessage(string? front) =>
        $"keys not sent: a system dialog ({front ?? "Windows"}) came to the front; look again";

    public enum LiveAppMatch { Match, Changed, Unverifiable }

    /// <summary>Whether the live foreground app is still the one the user approved, also after waiting for confirmation or
    /// during a key sequence. Our own process and an unreadable foreground window count as Unverifiable.</summary>
    public static LiveAppMatch MatchLiveApp(int expectedPid, string? expectedAppId, int? frontPid, string? frontAppId, int ownPid)
    {
        if (frontPid is null || frontPid == ownPid) return LiveAppMatch.Unverifiable;
        if (frontPid != expectedPid) return LiveAppMatch.Changed;
        if (expectedAppId is null) return LiveAppMatch.Match;
        if (frontAppId is null) return LiveAppMatch.Unverifiable;
        return expectedAppId.Equals(frontAppId, StringComparison.OrdinalIgnoreCase) ? LiveAppMatch.Match : LiveAppMatch.Changed;
    }
}

/// <summary>The app an `open` launched that was not in front when `open` returned.</summary>
/// <param name="ObservationStamp">Timestamp of the observation the model was acting on. A newer one means the model has looked
/// again and seen what is really in front, so the hold no longer applies.</param>
/// <param name="Generation">The executor's queue generation; CancelAll starts a new one and so ends the hold.</param>
/// <param name="SetAt">System uptime in seconds.</param>
/// <param name="Refused">A keyboard action was already refused: later ones in the batch are refused without waiting again.</param>
public sealed record KeyboardHold(int Pid, string Name, DateTimeOffset? ObservationStamp, int Generation, double SetAt, bool Refused = false)
{
    /// <summary>Bounds a hold for runs that never look again, so it can't refuse keys in a later task.</summary>
    public const double Lifetime = 30;

    public bool IsStale(DateTimeOffset? observationStamp, int generation, double now) =>
        observationStamp != ObservationStamp || generation != Generation || now - SetAt >= Lifetime;
}
