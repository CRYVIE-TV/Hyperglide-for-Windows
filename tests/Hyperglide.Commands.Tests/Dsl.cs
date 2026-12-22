using System.Runtime.CompilerServices;
namespace Hyperglide.Commands.Tests;

/// <summary>Short names for the expected values in the tables of the ported tests.</summary>
internal static class Dsl
{
    /// <summary>"text" and the like name a kind of entry, a scope and what is saved.</summary>
    internal readonly struct AnyText
    {
        public static implicit operator NoteKind(AnyText _) => NoteKind.Text;
        public static implicit operator NoteContent(AnyText _) => NoteContent.Text;
    }
    internal static readonly AnyText text = default;
    internal const NoteKind screen = NoteKind.Screen, selection = NoteKind.Selection, clipboard = NoteKind.Clipboard;
    internal const NoteContent entry = NoteContent.Entry, image = NoteContent.Image, imageWithCaption = NoteContent.ImageWithCaption;
    internal const NoteScope all = NoteScope.All, images = NoteScope.Images, texts = NoteScope.Texts;

    internal static NoteCommand save(NoteKind kind, string words) => new NoteCommand.Save(kind, words);
    internal static readonly NoteCommand show = new NoteCommand.Show(), copyLatest = new NoteCommand.CopyLatest();
    internal static NoteCommand select(int position, NoteContent content = entry, NoteScope scope = all) => new NoteCommand.Select(position, content, scope);
    internal static NoteCommand copyEntry(int position, NoteContent content = entry, NoteScope scope = all) => new NoteCommand.CopyEntry(position, content, scope);
    internal static NoteCommand paste(int position, NoteContent content = entry, NoteScope scope = all) => new NoteCommand.Paste(position, content, scope);
    internal static NoteCommand draftT3(bool newThread, int? position = null, NoteContent content = entry, NoteScope scope = all, bool activeT3Only = false) =>
        new NoteCommand.DraftT3(newThread, position, content, scope, activeT3Only);

    internal static VoiceCommand note(NoteCommand c) => new VoiceCommand.Note(c);
    internal static VoiceCommand draftT3(string words) => new VoiceCommand.DraftT3(words);
    internal static VoiceCommand selectModel(string id) => new VoiceCommand.SelectModel(id);
    internal static VoiceCommand effort(string level) => new VoiceCommand.Effort(level);
    internal static VoiceCommand conversation(bool on) => new VoiceCommand.Conversation(on);
    internal static readonly VoiceCommand openT3 = new VoiceCommand.OpenT3(), clarifyNote = new VoiceCommand.ClarifyNote(),
        clarifyShelfTransfer = new VoiceCommand.ClarifyShelfTransfer(), clarifyPasteSource = new VoiceCommand.ClarifyPasteSource(),
        hideBar = new VoiceCommand.HideBar(), clearDrawings = new VoiceCommand.ClearDrawings(), newConversation = new VoiceCommand.NewConversation();
    internal static VoiceCommand clarifyShelfPaste(NoteScope? scope, int? position, bool newThread = false) => new VoiceCommand.ClarifyShelfPaste(scope, position, newThread);

    internal static VoiceCommand? Parse(string words, bool tolerant = true) => VoiceGrammar.Parse(words, tolerant);

    /// <summary>Equality with the utterance in the message.</summary>
    internal static void Equal<T>(T actual, T expected, string? about = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) Assert.Fail($"{about}\nExpected: {expected}\nActual:   {actual}");
    }
    internal static void Null(object? actual, string? about = null) { if (actual is not null) Assert.Fail($"{about}\nExpected null\nActual: {actual}"); }
    internal static void NotNull(object? actual, string? about = null) { if (actual is null) Assert.Fail($"{about}\nUnexpected null"); }
    internal static void Yes(bool value, string? about = null) => Assert.True(value, about);
    internal static void No(bool value, string? about = null) => Assert.False(value, about);
}
