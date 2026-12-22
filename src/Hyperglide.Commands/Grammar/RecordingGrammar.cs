using System.Text;
namespace Hyperglide.Commands;

/// <summary>Spoken recording commands (OBS Studio). Only short, whole utterances from a fixed list match; a phrase inside a
/// longer sentence, a negated or a quoted one never does. Bare words such as "tak", "stop" or "start" never match.
/// "Screen Studio" is still understood, so the phrases people know from the Mac keep working.</summary>
public static class RecordingGrammar
{
    public const int MaxUtteranceLength = 80;

    private static readonly HashSet<string> Disqualifying =
        ["nie", "nigdy", "cytat", "cytuje", "cudzyslow", "cudzyslowie", "napisz", "wpisz", "powiedz"];
    private static readonly string[][] AppNames = [["screen", "studio"], ["obs", "studio"], ["obs"]];

    public static RecordingCommand? Parse(string text)
    {
        if (CommandText.Length(text) > MaxUtteranceLength || text.AsSpan().IndexOfAny("\"'`„”“‟«»‹›‘’‚") >= 0) return null;
        var words = NormalizedWords(text);
        if (words.Count is 0 or > 8 || words.Any(Disqualifying.Contains)) return null;
        if (words[0] == "prosze") words.RemoveAt(0);
        if (words.Count > 0 && words[^1] == "prosze") words.RemoveAt(words.Count - 1);
        if (words.Count > 0 && words[^1] == "teraz") words.RemoveAt(words.Count - 1);
        if (words.Count == 0) return null;
        if (Phrases.TryGetValue(string.Join(' ', words), out var command)) return command;

        // "… w OBS" / "OBS, …" around a recording command.
        int count = words.Count;
        if (AppNames.FirstOrDefault(n => words.StartsWith(0, n)) is { } prefix) words.RemoveRange(0, prefix.Length);
        if (AppNames.FirstOrDefault(n => words.StartsWith(words.Count - n.Length, n)) is { } suffix)
        {
            words.RemoveRange(words.Count - suffix.Length, suffix.Length);
            if (words.Count > 0 && words[^1] == "w") words.RemoveAt(words.Count - 1);
        }
        return words.Count < count && words.Count > 0 && Phrases.TryGetValue(string.Join(' ', words), out command) ? command : null;
    }

    /// <summary>Lower-case words without diacritics or punctuation, with the usual spellings of the app names unified.</summary>
    public static List<string> NormalizedWords(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (char c in CommandText.Fold(text)) folded.Append(char.IsLetterOrDigit(c) || char.IsNumber(c) || char.IsSurrogate(c) ? c : ' ');
        var words = new List<string>();
        foreach (var word in folded.ToString().SplitWords())
            switch (word)
            {
                case "screenstudio" or "skrinstudio": words.AddRange(["screen", "studio"]); break;
                case "obsstudio": words.AddRange(["obs", "studio"]); break;
                case "skrin" or "skryn" or "scrin" or "skreen": words.Add("screen"); break;
                case "studiu" or "studia" or "studiem": words.Add("studio"); break;
                case "obsie" or "obsa" or "obsem": words.Add("obs"); break;
                case "ie" or "a" or "em" when words.Count > 0 && words[^1] == "obs": break; // "OBS-ie"
                default: words.Add(word); break;
            }
        return words;
    }

    /// <summary>"Zatrzymaj nagrywanie" (stop or pause) means pause: it can be undone, and the answer says what happened.</summary>
    private static readonly Dictionary<string, RecordingCommand> Phrases = Build();
    private static Dictionary<string, RecordingCommand> Build()
    {
        var table = new Dictionary<string, RecordingCommand>();
        void Add(RecordingCommand command, params string[] phrases) { foreach (var p in phrases) table[p] = command; }
        Add(RecordingCommand.Start, "rozpocznij nagrywanie", "rozpocznij nagrywanie ekranu", "rozpocznij nagranie",
            "zacznij nagrywanie", "zacznij nagrywanie ekranu", "zacznij nagrywac", "zacznij nagranie",
            "wlacz nagrywanie", "wlacz nagrywanie ekranu", "uruchom nagrywanie", "start nagrywania", "start nagrywanie", "nagrywaj ekran");
        Add(RecordingCommand.Pause, "wstrzymaj nagrywanie", "wstrzymaj nagranie", "zatrzymaj nagrywanie",
            "pauza nagrywania", "pauza nagrywanie", "pauzuj nagrywanie", "zapauzuj nagrywanie");
        Add(RecordingCommand.Resume, "wznow nagrywanie", "wznow nagranie", "wznow nagrywanie ekranu",
            "kontynuuj nagrywanie", "odpauzuj nagrywanie", "wznowienie nagrywania");
        Add(RecordingCommand.Marker, "dodaj marker", "dodaj markera", "dodaj marker tutaj", "dodaj marker tu", "dodaj marter",
            "postaw marker", "postaw marker tutaj", "wstaw marker", "dodaj znacznik", "postaw znacznik", "wstaw znacznik");
        Add(RecordingCommand.Finish, "zakoncz nagrywanie", "zakoncz nagranie", "zakoncz nagrywanie ekranu",
            "skoncz nagrywanie", "koniec nagrywania", "wylacz nagrywanie", "stop nagrywania", "stop nagrywanie");
        Add(RecordingCommand.Status, "status nagrywania", "stan nagrywania", "jaki jest status nagrywania", "jaki jest stan nagrywania",
            "czy nagrywam", "czy nagrywanie trwa", "status screen studio", "status obs", "status obs studio");
        Add(RecordingCommand.OpenControls, "pokaz panel nagrywania", "otworz panel nagrywania");
        foreach (var app in AppNames.Select(n => string.Join(' ', n)))
            Add(RecordingCommand.OpenControls, $"pokaz panel {app}", $"otworz panel {app}", $"pokaz {app}", $"otworz {app}",
                $"pokaz kontrolki {app}", $"pokaz panel nagrywania {app}");
        return table;
    }
}
