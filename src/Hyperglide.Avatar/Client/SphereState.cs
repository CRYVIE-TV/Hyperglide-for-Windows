namespace Hyperglide.Avatar;

/// <summary>What Hyperglide is doing right now, as far as the sphere shows it.</summary>
public readonly record struct SphereState
{
    public bool OnPhone { get; init; }
    public bool Asking { get; init; }
    /// <summary>The voice is coming out of the loudspeakers.</summary>
    public bool Audible { get; init; }
    /// <summary>The user is saying something at this moment.</summary>
    public bool Hearing { get; init; }
    /// <summary>He listens, whether or not something is being said.</summary>
    public bool Listening { get; init; }
    public bool Working { get; init; }
    public bool Thinking { get; init; }
    /// <summary>Seconds since a task failed, or was done. Null: none.</summary>
    public double? SinceFailed { get; init; }
    public double? SinceDone { get; init; }

    private const double ShowsFailure = 4, ShowsDone = 1.6;

    /// <summary>What matters most to the user comes first: a question before the voice that reads it, the user's own words before the work.</summary>
    public AvatarMood Mood =>
        OnPhone ? AvatarMood.Phone
        : Asking ? AvatarMood.Asking
        : Audible ? AvatarMood.Speaking
        : Hearing ? AvatarMood.Listening
        : Working ? AvatarMood.Working
        : Thinking ? AvatarMood.Thinking
        : SinceFailed < ShowsFailure ? AvatarMood.Failed
        : SinceDone < ShowsDone ? AvatarMood.Done
        : Listening ? AvatarMood.Listening
        : AvatarMood.Waiting;
}

/// <summary>Away while a game or a film runs, and back a while after it: a loading screen or Alt+Tab must not bring him up at once.</summary>
public sealed class SphereAbsence(double returnsAfter = SphereAbsence.ReturnSeconds)
{
    public const double ReturnSeconds = 10;
    private double until = double.NegativeInfinity;
    /// <returns>Whether he stays away now.</returns>
    public bool Look(bool isBusyScreen, double now)
    {
        if (isBusyScreen) until = now + returnsAfter;
        return now < until;
    }

    /// <summary>"game.exe, Other Game" as program names without their ending.</summary>
    public static IReadOnlyList<string> Programs(string text) => [.. text.Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(p => Path.GetFileName(p.Trim('"'))).Select(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
}
