namespace Hyperglide.Commands;

public enum NoteKind { Screen, Selection, Clipboard, Text }
public enum NoteContent { Entry, Image, ImageWithCaption, Text }
/// <summary>The list a spoken number counts.</summary>
public enum NoteScope { All, Images, Texts }

public abstract record NoteCommand
{
    public sealed record Save(NoteKind Kind, string Text) : NoteCommand;
    public sealed record Show : NoteCommand;
    public sealed record CopyLatest : NoteCommand;
    public sealed record Select(int Position, NoteContent Content = NoteContent.Entry, NoteScope Scope = NoteScope.All) : NoteCommand;
    public sealed record CopyEntry(int Position, NoteContent Content = NoteContent.Entry, NoteScope Scope = NoteScope.All) : NoteCommand;
    /// <summary>Names T3 Code. ActiveOnly is the short form ("Wklej screen 4 do T3 Code") or a full one that names the current
    /// thread: only the T3 already in front takes it. Otherwise Hyperglide activates T3 itself.</summary>
    public sealed record DraftT3(bool NewThread, int? Position = null, NoteContent Content = NoteContent.Entry,
        NoteScope Scope = NoteScope.All, bool ActiveOnly = false) : NoteCommand;
    /// <summary>No destination named ("Wklej screen 4"): the place where the user worked.</summary>
    public sealed record Paste(int Position, NoteContent Content = NoteContent.Entry, NoteScope Scope = NoteScope.All) : NoteCommand;

    /// <summary>The command as the T3 Code in front takes it: a paste without a destination becomes the short form for it.</summary>
    public NoteCommand WithDestination() => this is Paste p ? new DraftT3(false, p.Position, p.Content, p.Scope, true) : this;
}

/// <summary>Short, anchored voice commands handled without the model.</summary>
public abstract record VoiceCommand
{
    public sealed record SelectModel(string Id) : VoiceCommand;
    public sealed record Effort(string Level) : VoiceCommand;
    public sealed record OpenT3 : VoiceCommand;
    public sealed record DraftT3(string Text) : VoiceCommand;
    public sealed record Note(NoteCommand Command) : VoiceCommand;
    public sealed record ClarifyNote : VoiceCommand;
    public sealed record ClarifyShelfTransfer : VoiceCommand;
    /// <summary>A paste from the Shelf that is cut off or ambiguous: refused with the right phrase, nothing is guessed. Scope is
    /// null when the kind of the entry is unknown, Position when the number is unusable. NewThread keeps the destination named.</summary>
    public sealed record ClarifyShelfPaste(NoteScope? Scope, int? Position, bool NewThread = false) : VoiceCommand;
    /// <summary>"Wklej tekst do T3": the Shelf, the clipboard or literal words. Refused with the ways to say which one.</summary>
    public sealed record ClarifyPasteSource : VoiceCommand;
    public sealed record HideBar : VoiceCommand;
    public sealed record ClearDrawings : VoiceCommand;
    public sealed record NewConversation : VoiceCommand;
    /// <summary>Starts (true) or ends the hands-free conversation.</summary>
    public sealed record Conversation(bool On) : VoiceCommand;
}

public enum RecordingCommand { Start, Pause, Resume, Marker, Finish, Status, OpenControls }

/// <summary>A short command Hyperglide runs itself, without the model.</summary>
public abstract record LocalCommand
{
    public sealed record Voice(VoiceCommand Command) : LocalCommand;
    public sealed record Recording(RecordingCommand Command) : LocalCommand;
    public sealed record Help : LocalCommand;
    public sealed record Settings : LocalCommand;

    public static LocalCommand Of(VoiceCommand c) => new Voice(c);
    public static LocalCommand Of(NoteCommand c) => new Voice(new VoiceCommand.Note(c));
    public static LocalCommand Of(RecordingCommand c) => new Recording(c);

    internal static readonly LocalCommand UnclearNote = Of(new VoiceCommand.ClarifyNote());
    internal static readonly LocalCommand UnclearShelf = Of(new VoiceCommand.ClarifyShelfTransfer());

    private static readonly HashSet<string> HelpPhrases =
    [
        "pokaz komendy", "pokaz polecenia", "pokaz komendy glosowe", "pokaz polecenia glosowe",
        "pomoc glosowa", "komendy glosowe", "polecenia glosowe", "lista komend", "jakie sa komendy",
    ];
    private static readonly HashSet<string> SettingsPhrases =
        ["ustawienia hyperglide", "otworz ustawienia hyperglide", "pokaz ustawienia hyperglide"];

    /// <summary>The local command text is, or null for free-form text meant for the assistant. strict leaves out what is
    /// recognized only by correcting a misheard paste or refusing an incomplete one: the user may give such a phrase a
    /// meaning of their own, and that one wins.</summary>
    public static LocalCommand? Recognize(string text, bool strict = false)
    {
        var phrase = string.Join(' ', ProductName.Canonicalized(RecordingGrammar.NormalizedWords(text)));
        if (HelpPhrases.Contains(phrase)) return new Help();
        if (SettingsPhrases.Contains(phrase)) return new Settings();
        if (VoiceGrammar.Parse(text, !strict) is { } voice) return new Voice(voice);
        if (RecordingGrammar.Parse(text) is { } recording) return new Recording(recording);
        return EnglishGrammar.Parse(text);
    }

    public LocalCommand WithDestination() => this is Voice { Command: VoiceCommand.Note n } ? Of(n.Command.WithDestination()) : this;
    internal bool IsShelfPasteHint => this is Voice { Command: VoiceCommand.ClarifyShelfPaste or VoiceCommand.ClarifyPasteSource };
    public bool ChangesModelOrEffort => this is Voice { Command: VoiceCommand.SelectModel or VoiceCommand.Effort };
}
