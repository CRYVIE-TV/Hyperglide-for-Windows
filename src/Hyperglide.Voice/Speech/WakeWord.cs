using System.Text.RegularExpressions;
using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>Finds "Jarvis" in what the speech model heard. A lone name often comes back misspelled ("Javis", "Darwis", "Jar vice").</summary>
internal static partial class WakeWord
{
    private static readonly HashSet<string> Greetings = [.. "hej hey ej hi hello ok okay okej no dobra sluchaj czesc prosze please kej key".Split(' ').Select(Folded)];
    /// <summary>Real words and names that would pass for a misspelling.</summary>
    private static readonly HashSet<string> Others = ["jovisz", "jovisza", "jarvisov", "zarviesz"];

    [GeneratedRegex(@"[\p{L}\p{M}'’]+")] private static partial Regex Word();
    [GeneratedRegex("^jarvis(?:[aesu]|ie)?$")] private static partial Regex Exact();
    [GeneratedRegex("^(?:j[aeo]r?[vb][ie]{1,2}[sz]|(?:g|k|c?h|cz|z)arv[ie]{1,2}[sz]|darv[ie]{1,2}[sz])[a-z]{0,2}$")] private static partial Regex Close();

    /// <summary>What a quickly spoken lone name comes back as, when that is all there is.</summary>
    [GeneratedRegex("^(?:(?:hej|hey) )?(?:j|jar|jad|jell) (?:out )?of this$")] private static partial Regex Garbled();

    /// <summary>Letters as they sound to an English reader: "Dżarwis" is "jarvis".</summary>
    private static string Folded(string word) => ConsentGuard.FoldPolishAndLower(word).Replace("'", "").Replace("’", "").Replace("dz", "j").Replace("dj", "j").Replace('w', 'v').Replace('y', 'i');

    /// <summary>What was said after the name ("" for the name alone), or null without it. It has to open the sentence, after a greeting
    /// at most, so talk about Jarvis doesn't call him; with high sensitivity it may be anywhere.</summary>
    public static string? After(string text, WakeSensitivity sensitivity)
    {
        var words = Word().Matches(text);
        if (sensitivity != WakeSensitivity.Low && words.Count <= 5 && Garbled().IsMatch(string.Join(' ', words.Select(w => w.Value.ToLowerInvariant())))) return "";
        for (int i = 0; i < words.Count; i++)
        {
            var word = Folded(words[i].Value);
            if (Is(word, sensitivity)) return Rest(words[i]);
            if (sensitivity != WakeSensitivity.Low && i + 1 < words.Count && word is "jar" or "ja" or "dar" && Is(word + Folded(words[i + 1].Value).Replace("vice", "vis"), WakeSensitivity.Normal)) return Rest(words[i + 1]);
            if (sensitivity != WakeSensitivity.High && (i > 1 || !Greetings.Contains(word))) return null;
        }
        return null;

        string Rest(Match name)
        {
            var rest = text[(name.Index + name.Length)..].TrimStart(' ', ',', '.', '!', '?', ':', ';', '-', '–', '—', '…').Trim();
            return rest.Length == 0 ? "" : char.ToUpper(rest[0]) + rest[1..];
        }
    }

    /// <summary>The same where he may be called in the middle of a talk: the name opens any of the sentences that were heard.</summary>
    public static string? Called(string text, WakeSensitivity sensitivity)
    {
        if (After(text, sensitivity) is { } rest) return rest;
        for (int i = 1; i < text.Length; i++)
            if (text[i - 1] is '.' or '?' or '!' or '…' && After(text[i..], sensitivity) is { } later) return later;
        return null;
    }

    private static bool Is(string word, WakeSensitivity sensitivity) => sensitivity switch
    {
        WakeSensitivity.Low => Exact().IsMatch(word),
        WakeSensitivity.Normal => Exact().IsMatch(word) || Close().IsMatch(word) && !Others.Contains(word),
        _ => Is(word, WakeSensitivity.Normal) || word.Length is >= 5 and <= 7 && word[0] is 'j' or 'g' && !Others.Contains(word) && WordErrorRate.EditDistance([.. word.Select(c => c.ToString())], [.. "jarvis".Select(c => c.ToString())]) <= 2,
    };
}

/// <summary>A spoken yes or no to a question about one step.</summary>
public static partial class SpokenAnswer
{
    private const int MostWords = 6;
    private static readonly string[] Yes =
    [
        // Longer ones first.
        "zgadzam sie", "wyrazam zgode", "zrob to", "tak jest", "mozesz", "potwierdzam", "potwierdz", "zatwierdzam", "zatwierdz", "kontynuuj", "wykonaj", "oczywiscie", "zgoda", "dobrze", "dobra", "jasne", "pewnie", "okej", "tak",
        "go ahead", "do it", "of course", "confirmed", "confirm", "approved", "approve", "continue", "proceed", "absolutely", "certainly", "sure", "okay", "yes", "ok",
    ];
    private static readonly HashSet<string> No =
        [.. "nie anuluj anulujemy stop przestan przerwij zatrzymaj zostaw odrzuc odmawiam rezygnuje nigdy no not don't dont nope cancel never abort decline deny wait czekaj poczekaj zaczekaj".Split(' ')];
    private static readonly HashSet<string> Fillers = [.. "sir please prosze pan panie to a i jarvis dziekuje dzieki thanks thank you".Split(' ')];
    private static readonly HashSet<string> Stops =
        [.. "stop|stops|przestan|przerwij|anuluj|zatrzymaj|zatrzymaj sie|dosc|cicho|cisza|wystarczy|cancel|cancel that|quiet|enough|be quiet|stop it|abort|zamilcz".Split('|')];

    private static readonly HashSet<string> Farewells =
        [.. "koniec|koniec rozmowy|zakoncz rozmowe|to wszystko|to juz wszystko|to tyle|to bedzie tyle|na razie|do widzenia|dobranoc|that's all|thats all|that is all|that will be all|goodbye|bye|good night|end conversation|end the conversation".Split('|')];
    /// <summary>Jarvis shall fall silent, while his work goes on.</summary>
    private static readonly HashSet<string> Hushes = [.. "cicho|cicho badz|badz cicho|cisza|zamilcz|dosc|wystarczy|quiet|be quiet|enough|silence|hush".Split('|')];

    /// <summary>"Cicho" comes back as "Chijo", "Ticho" or "Chico".</summary>
    [GeneratedRegex("^(?:c|ch|sh|h|t|ts|cz|k)[iy](?:ch|h|j|sh|c)o$")] private static partial Regex MisheardHush();

    /// <summary>How the speech model spells a short Polish "nie". So these never approve, whatever the language.</summary>
    private static readonly HashSet<string> MisheardNo = ["yeah", "yea", "yep", "yeh", "ye", "ne", "nee", "nje", "nye"];
    /// <summary>And "anuluj": "Anului", "Allui", "A nului", "Ano lui", "A noi".</summary>
    [GeneratedRegex("^a(?:n[aou]{0,2}l|ll?)[uo]{1,2}i?$|^an[ou]{1,2}i$")] private static partial Regex MisheardCancel();

    /// <summary>Null when it is neither: only words that all mean yes approve, and any no among them declines.</summary>
    /// <param name="polish">The user speaks Polish.</param>
    public static bool? Of(string text, bool polish = true)
    {
        var words = Words(text);
        if (words.Count is 0 or > MostWords) return null;
        // "No tak", "no dobra": in Polish that is a yes.
        if (words.Count > 1 && words[0] == "no" && words[1] is "tak" or "dobra" or "dobrze" or "jasne" or "pewnie") words.RemoveAt(0);
        if (words.Any(No.Contains)) return false;
        if (words.Any(MisheardNo.Contains)) return polish ? false : null;
        if (polish && MisheardCancel().IsMatch(string.Concat(words))) return false;
        var left = " " + string.Join(' ', words) + " ";
        bool said = false;
        foreach (var yes in Yes)
            while (left.Contains($" {yes} ")) { left = left.Replace($" {yes} ", " "); said = true; }
        return said && left.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(Fillers.Contains) ? true : null;
    }

    /// <summary>"Jarvis, stop": ends what he does or says, and nothing else.</summary>
    public static bool IsStop(string text) => Stops.Contains(string.Join(' ', Words(text).Where(w => w is not ("sir" or "prosze" or "please"))))
        || ControlRequest.Of(WakeWord.After(text, WakeSensitivity.Normal) ?? text)?.Wish == ControlWish.Stop;

    /// <summary>"Zatrzymaj wszystko": the full stop. It counts before anything else, also as the answer to a question.</summary>
    public static bool IsHalt(string text) => ControlRequest.Of(WakeWord.After(text, WakeSensitivity.Normal) ?? text)?.Wish == ControlWish.Halt;

    /// <summary>The user has nothing more to say: the conversation ends, a task goes on.</summary>
    public static bool IsFarewell(string text) => Farewells.Contains(string.Join(' ', Words(text).Where(w => w is not ("sir" or "prosze" or "please" or "dziekuje" or "dzieki" or "thanks" or "thank" or "you"))));

    /// <summary>A lone "Yeah" is how a short Polish "nie" comes back.</summary>
    public static string WithoutMisheardNo(string text) => Words(text) is [var only] && MisheardNo.Contains(only) ? "Nie." : text;

    public static bool IsHush(string text)
    {
        var said = string.Join(' ', Words(text).Where(w => w is not ("sir" or "prosze" or "please")));
        return Hushes.Contains(said) || MisheardHush().IsMatch(said);
    }

    private static List<string> Words(string text)
    {
        if (WakeWord.After(text, WakeSensitivity.Normal) is { } rest) text = rest;
        return TranscriptWords.Split(ConsentGuard.FoldPolishAndLower(text));
    }
}
