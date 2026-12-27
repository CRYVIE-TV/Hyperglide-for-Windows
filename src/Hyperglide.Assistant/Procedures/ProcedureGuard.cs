using System.Text.RegularExpressions;
using Hyperglide.Assistant.Care;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Assistant.LongTasks;
using Hyperglide.Assistant.Research;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Procedures;

/// <summary>Words that already mean something: a procedure must never stand in front of a full stop, an answer, or a command. This part gets the user's words before the local commands do.</summary>
internal static partial class ProcedureGuard
{
    /// <summary>The local commands know their own grammar, which this part can't see: here is every subject they have, read broadly.</summary>
    [GeneratedRegex(@"\b(?:polk[aieou]\w*|shelf|t3|schowk\w*|clipboard|nagrywani\w*|recording|marker\w*|rozumowania|effort|reasoning|adnotacj\w*|annotations?|drawings|hyperglide\w*)\b"
        + @"|^(?:przelacz|wroc|zapisz\s+(?:ekran|zaznaczenie|to\b)|(?:wklej|skopiuj|kopiuj|zaznacz|cofnij|ponow|paste|copy|undo|redo|select)\b|switch\s+to|go\s+back|(?:pokaz|ukryj|schowaj|show|hide)\s+(?:the\s+)?(?:pasek|komendy|bar|commands|help)|(?:nowy|nowa|new)\s+(?:watek|rozmow\w*|konwersacj\w*|thread|conversation|chat)|(?:wlacz|zakoncz|rozpocznij|start|end|stop)\s+(?:the\s+)?(?:rozmowe|rozmawia\w*|conversation|talking)|(?:za|od|prze)dzwon|(?:call|ring|phone)\s+me)", FlatText.Plain)] private static partial Regex Commands();
    [GeneratedRegex(@"^(?:stop|halt|stoj|zatrzym\w*|przerwij|przerwac|przestan\w*|wstrzym\w*|anuluj|cancel|abort|wznow\w*|resume|tak|nie|ok|okej|okay|yes|no|nope|never|not|don't)(?!\p{L})|^(?:dobra|dobrze|potwierdzam|zatwierdz|confirm)\W*$|^(?:przestaj|zamilknij|cisza|silence|be\s+quiet)", FlatText.Plain)] private static partial Regex Answers();
    /// <summary>What begins an order or a question, so that it isn't the value somebody was asked for. "Zrób", "kup" and the like are no names of clients.</summary>
    [GeneratedRegex(@"^(?:zrob|napisz|wyslij|odpisz|przeslij|odpowiedz|powiedz|zapytaj|spytaj|zadzwon|otworz|pokaz|znajdz|poszukaj|wyszukaj|sprawdz|uruchom|wlacz|wylacz|zamknij|dodaj|usun|skasuj|zapisz|zapamietaj|przypomnij|ustaw|pobierz|przeczytaj|kup|zamow|jak|jaka|jaki|jakie|ile|czy|gdzie|kiedy|dlaczego|czemu|write|send|tell|ask|open|show|find|search|check|run|start|close|delete|remove|save|remember|remind|set|download|read|buy|order|what|which|how|where|when|why|who|can\s+you|could\s+you)\s+\S", FlatText.Plain)] private static partial Regex Orders();
    public static bool IsOrder(string words) => FlatText.Of(words) is var flat && Orders().IsMatch(flat[Polite().Match(flat).Length..]);
    [GeneratedRegex(FlatText.Polite, FlatText.Plain)] private static partial Regex Polite();

    private static readonly HashSet<string> Apps = [.. KnownApps.BrowserAppIds, .. KnownApps.TerminalAppIds, .. KnownApps.MessagingAppIds, .. KnownApps.MailAppIds, .. AppNotes.BuiltIn.Keys,
        "word", "edge", "powerpoint", "onenote", "terminal", "notatnik", "kalkulator", "calculator", "paint", "steam", "obs", "photoshop", "ustawienia", "settings", "eksplorator", "kalendarz", "calendar", "poczta", "mail", "aparat", "camera", "zdjecia", "photos", "youtube", "netflix"];
    public static bool IsAppName(string name) => Apps.Contains(ProcedureText.Fold(name));

    /// <param name="isCommand">The app's own check, when it gave one.</param>
    public static bool IsTaken(string words, IAssistantHost host, Func<string, bool>? isCommand)
    {
        words = ProcedureText.Clean(words);
        var flat = FlatText.Of(words);
        flat = flat[Polite().Match(flat).Length..];
        if (Answers().IsMatch(flat) || Commands().IsMatch(flat) || ControlRequest.Of(words, true) is not null || ControlRequest.IsUndo(words, true)) return true;
        // As if a browser were in front and something had just been scrolled, so that every phrase counts.
        if (InstantCommands.Actions(words, "chrome", false, (host.Now, 1), host.Now) is not null) return true;
        var said = ProcedureText.Fold(flat);
        if (host.Settings.CommandAliases.Select(a => ProcedureText.Fold(a.Phrase)).Any(p => p.Length > 0 && (said == p || said.StartsWith(p + " ", StringComparison.Ordinal)))) return true;
        if (CareFeature.QuestionIn(words) is not null || LongTaskWords.Of(words) is not null || ResearchRequest.Of(words) is not null) return true;
        return SettingWords.Of(words, host.Now, TimeZoneInfo.Local) is not null || ScheduleWords.Of(words, host.Now, TimeZoneInfo.Local) is not null || isCommand?.Invoke(words) == true;
    }
}
