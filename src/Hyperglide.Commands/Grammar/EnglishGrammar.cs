namespace Hyperglide.Commands;

/// <summary>Exact English phrases for the plain commands. Upstream understands Polish only; dictation, numbered Shelf entries
/// and corrected mishearings stay Polish here too. A phrase must be the whole utterance, except for "please".</summary>
internal static class EnglishGrammar
{
    private static readonly Dictionary<string, LocalCommand> Phrases = Build();

    public static LocalCommand? Parse(string text)
    {
        if (text.Length > 80 || CommandText.ContainsQuotes(text) || text.Contains(':') || text.Contains('?')) return null;
        var words = CommandText.Tokenize(text.Trim()).Words();
        if (words.Count > 1 && words[0] == "please") words.RemoveAt(0);
        if (words.Count > 1 && words[^1] == "please") words.RemoveAt(words.Count - 1);
        return Phrases.GetValueOrDefault(string.Join(' ', ProductName.Canonicalized(words)));
    }

    private static Dictionary<string, LocalCommand> Build()
    {
        var table = new Dictionary<string, LocalCommand>();
        void Add(LocalCommand command, params string[] phrases) { foreach (var p in phrases) table[p] = command; }
        foreach (var (name, id) in new[]
        {
            ("astra", "codex/gpt-6.3-astra"), ("gpt 6.3 astra", "codex/gpt-6.3-astra"), ("gpt 6.2 astra", "codex/gpt-6.2-astra"),
            ("gpt 6.2 sol", "codex/gpt-6.2-sol"), ("sonnet", "sonnet"), ("opus", "opus"), ("haiku", "haiku"),
        })
            Add(LocalCommand.Of(new VoiceCommand.SelectModel(id)), $"switch to {name}", $"use {name}", $"change model to {name}", $"switch model to {name}");
        foreach (var level in new[] { "low", "medium", "high", "xhigh", "max", "ultra" })
        {
            var spoken = level == "xhigh" ? "extra high" : level;
            Add(LocalCommand.Of(new VoiceCommand.Effort(level)), $"set effort to {spoken}", $"effort {spoken}", $"{spoken} effort", $"set reasoning to {spoken}");
        }
        Add(LocalCommand.Of(new NoteCommand.Show()), "show the shelf", "show shelf", "open the shelf", "open shelf");
        Add(LocalCommand.Of(new NoteCommand.CopyLatest()), "copy the last entry from the shelf", "copy the latest entry from the shelf");
        Add(LocalCommand.Of(new NoteCommand.Save(NoteKind.Screen, "")), "save the screen to the shelf", "save screen to shelf", "save this screen to the shelf");
        Add(LocalCommand.Of(new NoteCommand.Save(NoteKind.Selection, "")), "save the selection to the shelf", "save selection to shelf");
        Add(LocalCommand.Of(new NoteCommand.Save(NoteKind.Clipboard, "")), "save the clipboard to the shelf", "save clipboard to shelf");
        Add(LocalCommand.Of(new VoiceCommand.OpenT3()), "open t3 code", "open t3", "switch to t3 code", "switch to t3");
        Add(LocalCommand.Of(RecordingCommand.Start), "start recording", "start recording the screen", "start screen recording");
        Add(LocalCommand.Of(RecordingCommand.Pause), "pause recording", "pause the recording");
        Add(LocalCommand.Of(RecordingCommand.Resume), "resume recording", "resume the recording");
        Add(LocalCommand.Of(RecordingCommand.Finish), "stop recording", "stop the recording", "finish recording", "finish the recording", "end recording");
        Add(LocalCommand.Of(RecordingCommand.Marker), "add marker", "add a marker");
        Add(LocalCommand.Of(RecordingCommand.Status), "recording status", "am i recording");
        Add(LocalCommand.Of(RecordingCommand.OpenControls), "open obs", "open obs studio", "show obs", "show obs studio");
        Add(LocalCommand.Of(new VoiceCommand.HideBar()), "hide the bar", "hide bar", "hide hyperglide");
        Add(LocalCommand.Of(new VoiceCommand.ClearDrawings()), "clear drawings", "clear the drawings", "clear annotations", "clear the annotations");
        Add(LocalCommand.Of(new VoiceCommand.NewConversation()), "new conversation", "start a new conversation", "new thread", "start a new thread");
        Add(LocalCommand.Of(new VoiceCommand.Conversation(true)), "start conversation mode", "turn on conversation", "start listening");
        Add(LocalCommand.Of(new VoiceCommand.Conversation(false)), "end conversation", "end the conversation", "stop conversation mode", "turn off conversation", "stop listening");
        Add(new LocalCommand.Settings(), "open hyperglide settings", "hyperglide settings", "show hyperglide settings");
        Add(new LocalCommand.Help(), "show commands", "voice commands", "list commands");
        return table;
    }
}
