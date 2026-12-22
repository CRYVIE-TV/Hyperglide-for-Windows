namespace Hyperglide.Commands;

/// <summary>One local action together with every way of saying it. It is what Settings → Commands turns off and on.</summary>
public static class CommandFamilyRules
{
    /// <summary>The three groups an interpretation by the model can end in. With all of them off nothing is ever sent.</summary>
    public static readonly IReadOnlySet<CommandFamily> ShelfInterpretation = new HashSet<CommandFamily> { CommandFamily.ShelfT3, CommandFamily.Recall, CommandFamily.Show };

    /// <summary>Null for the refusals of an unclear command and for opening OBS, which has no entry in the catalog: they can't be
    /// turned off.</summary>
    public static CommandFamily? Family(this LocalCommand command) => command switch
    {
        LocalCommand.Help => CommandFamily.Help,
        LocalCommand.Settings => CommandFamily.OpenSettings,
        LocalCommand.Voice { Command: var c } => c switch
        {
            VoiceCommand.SelectModel => CommandFamily.Model,
            VoiceCommand.Effort => CommandFamily.Effort,
            VoiceCommand.OpenT3 => CommandFamily.OpenT3,
            VoiceCommand.DraftT3 => CommandFamily.DraftT3,
            VoiceCommand.Note n => FamilyOf(n.Command),
            // These hints name the exact paste to say, which would be turned off too.
            VoiceCommand.ClarifyShelfPaste or VoiceCommand.ClarifyPasteSource => CommandFamily.ShelfT3,
            VoiceCommand.HideBar => CommandFamily.HideBar,
            VoiceCommand.ClearDrawings => CommandFamily.ClearDrawings,
            VoiceCommand.NewConversation => CommandFamily.NewConversation,
            VoiceCommand.Conversation { On: var on } => on ? CommandFamily.StartConversation : CommandFamily.EndConversation,
            _ => null,
        },
        LocalCommand.Recording { Command: var r } => r switch
        {
            RecordingCommand.Start => CommandFamily.Start, RecordingCommand.Marker => CommandFamily.Marker,
            RecordingCommand.Pause => CommandFamily.Pause, RecordingCommand.Resume => CommandFamily.Resume,
            RecordingCommand.Finish => CommandFamily.Finish, RecordingCommand.Status => CommandFamily.Status, _ => null,
        },
        _ => null,
    };

    private static CommandFamily FamilyOf(NoteCommand note) => note switch
    {
        NoteCommand.Save { Kind: NoteKind.Screen } => CommandFamily.SaveScreen,
        NoteCommand.Save { Kind: NoteKind.Text } => CommandFamily.Note,
        NoteCommand.Save { Kind: NoteKind.Selection } => CommandFamily.Quote,
        NoteCommand.Save => CommandFamily.Paste,
        NoteCommand.Show or NoteCommand.Select => CommandFamily.Show,
        NoteCommand.CopyLatest or NoteCommand.CopyEntry => CommandFamily.Recall,
        _ => CommandFamily.ShelfT3,
    };

    /// <summary>The family text belongs to, also for a command that takes dictated words said without them ("Zapisz na półce",
    /// "Wpisz w T3 Code"), which the parser alone refuses or leaves to the model.</summary>
    public static CommandFamily? OwnerOf(string text, bool strict = false)
    {
        if (LocalCommand.Recognize(text, strict) is { } command && command != LocalCommand.UnclearNote) return command.Family();
        if (LocalCommand.Recognize(text + ": x", strict) is LocalCommand.Voice
            { Command: VoiceCommand.DraftT3 or VoiceCommand.Note { Command: NoteCommand.Save } } dictation) return dictation.Family();
        // A closing colon hides a short paste from the parser ("Wklej pierwszy tekst:"). Only the exact phrase counts.
        int end = text.Length;
        while (end > 0 && (text[end - 1] == ':' || char.IsWhiteSpace(text[end - 1]))) end--;
        return end == text.Length ? null : LocalCommand.Recognize(text[..end], true)?.Family();
    }

    /// <summary>The family a hint for the unclear command text sends the user to. While it is off, the hint would be useless.</summary>
    public static CommandFamily? SuggestedFor(string text) => LocalCommand.Recognize(text) switch
    {
        LocalCommand.Voice { Command: VoiceCommand.ClarifyNote } => CommandFamily.Note,
        LocalCommand.Voice { Command: VoiceCommand.ClarifyShelfTransfer } => CommandFamily.ShelfT3,
        _ => null,
    };
}
