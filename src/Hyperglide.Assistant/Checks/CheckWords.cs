using Hyperglide.Core;
namespace Hyperglide.Assistant.Checks;

/// <summary>What the user is told of a task that isn't done, or that nobody can be sure of.</summary>
public static class CheckWords
{
    private const int Longest = 240;

    /// <summary>For the bar, in the user's language.</summary>
    public static string Shown(TaskOutcome o)
    {
        var note = Note(o);
        return o switch
        {
            { Cause: OutcomeCause.StepFailed } => L10n.Format("checks.told.step", note),
            { Cause: OutcomeCause.NotSeen } => L10n.Tr("checks.told.not_seen"),
            { Kind: OutcomeKind.Unsure } => note.Length > 0 ? L10n.Format("checks.told.unsure", note) : L10n.Tr("checks.told.unsure.plain"),
            _ => note.Length > 0 ? L10n.Format("checks.told.failed", note) : L10n.Tr("checks.told.failed.plain"),
        };
    }

    /// <summary>For the voice, which knows only English: the note only when it is English and holds nothing secret.</summary>
    public static string Aloud(TaskOutcome o, Func<string, bool> canRead)
    {
        var plain = o.Kind == OutcomeKind.Unsure ? "I am not certain that it worked, sir." : "I am afraid that is not done, sir.";
        var note = o.Cause == OutcomeCause.Model ? Note(o) : "";
        return note.Length > 0 && canRead(note) && !ConversationMemory.HoldsSecret(note) ? $"{plain} {char.ToUpperInvariant(note[0])}{note[1..]}." : plain + " The details are on your screen.";
    }

    private static string Note(TaskOutcome o) => (o.Note ?? "").TruncatedForDisplay(Longest).Trim(' ', '.', ':');
}
