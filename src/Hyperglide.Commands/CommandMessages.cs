namespace Hyperglide.Commands;

internal static class CommandMessages
{
    public static string EffortLabel(string level) =>
        level is "low" or "medium" or "high" or "xhigh" or "max" ? L10n.Tr("local_cmd.effort." + level) : level;

    /// <summary>The phrases that paste what an incomplete command may have meant, with its number, or 1 when it had none. The short
    /// form pastes into the current draft, so a command for a new thread gets the full one.</summary>
    public static string ShelfPasteHelp(NoteScope? scope, int? position, bool newThread = false)
    {
        var number = (position ?? 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (scope is null) return newThread ? L10n.Format("notes.paste_help.any_new_thread", number) : L10n.Format("notes.paste_help.any", number, number, number);
        var noun = scope switch { NoteScope.Texts => "tekst", NoteScope.Images => "screen", _ => "wpis" };
        return L10n.Format("notes.paste_help.one", $"Wklej {noun} {number}{(newThread ? " z półki do nowego wątku w T3 Code" : "")}");
    }

    public static string Describe(Exception e) => e is OperationCanceledException ? L10n.Tr("local_change.cancelled") : e.Message;
}
