namespace Hyperglide.Assistant.Initiative;

/// <summary>Whether something may be shown to the user now: they are here, nothing is under way, and nothing else was told a moment ago.</summary>
internal sealed class Turns(IAssistantHost host)
{
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(15);
    private DateTimeOffset free;
    private bool wasAway;

    /// <summary>First on every tick.</summary>
    public void Look()
    {
        // Back again: the app itself sums up first what the phone was told.
        if (wasAway && !host.IsAway) Taken();
        wasAway = host.IsAway;
        if (free - host.Now > Gap) free = default; // The clock was set back.
    }
    public void Taken() => free = host.Now + Gap;
    public bool IsHere => !host.IsHalted && !host.IsAway && !host.IsOnCall;
    public bool IsFree => IsHere && !host.IsBusy && !host.MustBeQuiet && host.Now >= free;
    /// <summary>Sitting at the PC, not only not gone yet.</summary>
    public bool IsAtHand => IsFree && host.Idle < TimeSpan.FromMinutes(1);
    public void Tell(string shown, string? aloud, bool failed = false) { host.Tell(shown, aloud, failed); Taken(); }
}
