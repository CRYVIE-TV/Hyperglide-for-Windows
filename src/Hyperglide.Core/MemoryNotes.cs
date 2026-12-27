using System.Text.RegularExpressions;
namespace Hyperglide.Core;

public enum NoteResult { Kept, Updated, Known, Refused, Unclear, Secret, TooLong, Full, Unavailable }

/// <summary>What Jarvis notes down from an ordinary conversation. The AI model only proposes: an entry has to rest on words the user really said a moment ago, letter for letter,
/// and every word of it that means something has to come from there. So nothing from a screen, a page, a mail or the model itself gets in. The last entry can be taken back.
/// Unasked nothing sensitive or passing is kept; asked for in so many words, all but secrets. UI thread.</summary>
public sealed partial class MemoryNotes(LastingMemory facts, Func<bool> mayLearn, Func<DateTimeOffset>? clock = null)
{
    private static readonly TimeSpan Recent = TimeSpan.FromMinutes(5);
    private const int MostHeard = 6;
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);
    private readonly List<(DateTimeOffset At, string Text)> heard = [];
    private (LastingMemory.Fact After, LastingMemory.Fact? Before, DateTimeOffset At, bool IsNewest)? last;
    private string? owed;

    public sealed record Note(NoteResult Result, string Text = "", string? Before = null, bool WasAsked = false);

    // ---- What the user says

    public void Heard(string text)
    {
        heard.Add((now(), text));
        if (heard.Count > MostHeard) heard.RemoveAt(0);
        if (last is { } l) last = l with { IsNewest = false };
        owed = null;
    }
    /// <summary>Somebody else may be speaking, as in a call: nothing said before counts any more.</summary>
    public void Forget() { heard.Clear(); owed = null; }

    /// <summary>The user asked for this in so many words: should the model not note it, it is kept as it was said.</summary>
    public void Owe(string text) => owed = text;
    public Note? KeepOwed()
    {
        if (owed is not { } text) return null;
        owed = null;
        return Keep(text, null, true);
    }
    public void DropOwed() => owed = null;

    // ---- What the model proposes

    public Note Take(string fact, string quote, string? replaces)
    {
        heard.RemoveAll(h => now() - h.At > Recent);
        if (heard.Count == 0) return new(NoteResult.Refused);
        var newest = Plain(heard[^1].Text);
        bool asked = AsksToKeep(newest);
        if (Forbids().IsMatch(newest) || !asked && !mayLearn()) return new(NoteResult.Refused);
        Note Refuse(NoteResult why) => new(asked ? why : NoteResult.Refused, WasAsked: asked);
        if (ConversationMemory.HoldsSecret(fact) || ConversationMemory.HoldsSecret(quote)) return Refuse(NoteResult.Secret);
        var words = Plain(quote);
        // "Zapamiętaj to" is about what was said before; unasked only the newest words count.
        var source = words.Length == 0 ? null : heard.AsEnumerable().Reverse().Take(asked ? MostHeard : 1).Select(h => Plain(h.Text)).FirstOrDefault(t => At(t, words) >= 0);
        if (source is null || !asked && !words.Contains(' ')) return Refuse(NoteResult.Unclear);
        if (IsDictated(source, At(source, words))) return Refuse(NoteResult.Unclear);
        var old = replaces is null ? null : facts.All.FirstOrDefault(f => LastingMemory.IdForModel(f) == replaces.Trim('[', ']', '#').ToLowerInvariant());
        if (!IsGrounded(fact, words + " " + (asked ? newest : ""), old?.Text)) fact = quote.Trim().Trim(',', '.', ';', ':', '!');
        if (!asked && (Sensitive().IsMatch(Plain(fact) + " " + words) || Contact().IsMatch(fact + " " + quote) || Passing().IsMatch(words))) return new(NoteResult.Refused);
        return Keep(fact, old, asked);
    }

    private Note Keep(string text, LastingMemory.Fact? old, bool asked)
    {
        var before = facts.All.Select(f => f.Id).ToHashSet();
        var outcome = old is null ? facts.Add(text) : TextTools.Fold(old.Text) == TextTools.Fold(text.CollapseSpaces()) ? LastingMemory.Outcome.Known : facts.Change(old.Id, text);
        if (outcome != LastingMemory.Outcome.Kept)
        {
            if (outcome == LastingMemory.Outcome.Known) owed = null;
            return new(outcome switch { LastingMemory.Outcome.Known => NoteResult.Known, LastingMemory.Outcome.Secret => NoteResult.Secret, LastingMemory.Outcome.TooLong => NoteResult.TooLong, LastingMemory.Outcome.Full => NoteResult.Full, LastingMemory.Outcome.Empty => NoteResult.Unclear, _ => NoteResult.Unavailable }, text, WasAsked: asked);
        }
        owed = null;
        var after = facts.All.First(f => old is null ? !before.Contains(f.Id) : f.Id == old.Id);
        last = (after, old, now(), true);
        return new(old is null ? NoteResult.Kept : NoteResult.Updated, after.Text, old?.Text, asked);
    }

    // ---- Taking it back

    /// <summary>The last entry is still as it was noted.</summary>
    public bool CanUndo => last is { } l && now() - l.At <= Recent && facts.All.Contains(l.After);
    /// <summary>And nothing was said since: a lone "cofnij" means it.</summary>
    public bool IsNewest => CanUndo && last!.Value.IsNewest;
    /// <summary>What went, and what stands there again.</summary>
    public (string Gone, string? Back)? Undo()
    {
        if (!CanUndo) return null;
        var (after, before, _, _) = last!.Value;
        if ((before is null ? facts.Remove(after.Id) : facts.PutBack(before)) != LastingMemory.Outcome.Kept) return null;
        last = null;
        return (after.Text, before?.Text);
    }

    // ---- Rules. All on text without capitals, diacritics and punctuation, but for sentence ends as " | "

    private static string Plain(string text) => Spaces().Replace(Marks().Replace(Stops().Replace(TextTools.Fold(text).Replace('’', '\''), " | "), " "), " ").Trim(' ', '|');
    private static int At(string text, string words) => $" {text} ".IndexOf($" {words} ", StringComparison.Ordinal);

    [GeneratedRegex(@"[.!?;\r\n]+(?=\s|$)")] private static partial Regex Stops();
    [GeneratedRegex(@"[^\p{L}\p{N}|']+")] private static partial Regex Marks();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    [GeneratedRegex(@"(?<!\bnie )(?<!\bdo you )(?<!\bdid you )(?<!\byou )(?<!\bdon't )\b(?:zapamietaj|zapamietac|zapamietasz|zapisz (?:sobie|to sobie|w pamieci)|zanotuj sobie|pamietaj ze|nie zapomnij ze|remember (?:that|this|it|my|i|i'm|we|me)|remember$|keep in mind|make a note)\b")] private static partial Regex Asks();
    [GeneratedRegex(@"\bnie (?:zapamietuj|zapamietaj|zapisuj|notuj)\b|\bbez zapamietywania\b|\b(?:don't|do not) (?:remember|save|note|keep|store)\b")] private static partial Regex Forbids();
    [GeneratedRegex(@"\b(?:napisz|dopisz|wpisz|przepisz|wyslij|odpisz|przekaz|podyktuj|przetlumacz|wyszukaj|powiedz (?!mi\b)|write|type|send|text|reply|translate|search|google|tell (?!me\b)|say)\b")] private static partial Regex Dictates();
    [GeneratedRegex(@"\b(?:dzis|dzisiaj|jutro|pojutrze|wczoraj|zaraz|na razie|za (?:chwile|godzine|tydzien|\d+ \w+)|w tym (?:tygodniu|miesiacu)|today|tomorrow|tonight|yesterday|right now|at the moment|this (?:week|morning|evening))\b")] private static partial Regex Passing();
    [GeneratedRegex(@"\S@\S|\d{6,}")] private static partial Regex Contact();
    [GeneratedRegex(@"\b(?:choruj|chorob|jestem chor|alergi|uczulen|cukrzyc|depresj|lecze sie|lekarstw|biore leki|tabletk|diagnoz|cierpie na|nowotw|raka\b|hiv\b|terapi|psychiatr|psycholog|w ciazy|operacj|szpital|niepelnospraw|allerg|disease|illness|diabet|depress|medicat|diagnos|cancer\b|therap|pregnan|surgery|disab"
        + @"|religi|wyznani|katoli|ateist|muzulman|zydem\b|zydowk|protestant|buddyst|swiadkiem jehowy|wierze w|modle sie|catholic|atheis|muslim|jewish|christian|i pray"
        + @"|glosuj|glosowal|glosuje|poglady|partii|lewicow|prawicow|politycz|political|i vote|voted|democrat|republican"
        + @"|gej(?:em)?\b|lesbijk|homoseks|biseks|heteroseks|orientacj|seks|gay\b|lesbian|bisexual|sexual"
        + @"|zarabiam|pensj|wynagrodzeni|zadluz|mam dlug|dlugow|kredyt|oszczednosci|saldo|konto bankowe|my salary|i earn|my debt|in debt|a loan|my savings|bank account"
        + @"|pesel|paszport|dowod osobist|dowodu|nip\b|iban|passport|ssn\b|licence number|license number"
        + @"|mieszkam (?:na|przy|pod)\b|ulic[ay]\b|adres|kod pocztowy|my address|i live at|street\b|wyrok|karan[ya]\b|convicted)")] private static partial Regex Sensitive();

    private static readonly HashSet<string> Not = ["nie", "nigdy", "not", "never", "no", "don't", "doesn't", "isn't"];
    /// <summary>Words that carry no news: they may stand in an entry without having been said.</summary>
    private static readonly HashSet<string> Glue = [.. ("uzytkownik uzytkownika uzytkownikowi jest sa to ma na w z i a o do sie ze za od u dla jego jej lubi woli nazywa imie user user's je go ich mu przez po tez raczej the a an is are has of in to and that he she they his her their likes prefers name called with for on").Split(' ')];

    /// <summary>In so many words, and not as part of a text for somebody else ("napisz do Ani: zapamiętaj, że…").</summary>
    internal static bool AsksToKeep(string plain) => Asks().Match(plain) is { Success: true } ask && (!Dictates().IsMatch(plain[..ask.Index]) || Joins().IsMatch(plain[..ask.Index]));
    [GeneratedRegex(@"(?:\||\bi|\boraz|\ba|\bpotem|\btakze|\band|\bthen|\balso)\s*(?:prosze |please )?$")] private static partial Regex Joins();

    private static bool IsDictated(string text, int at)
    {
        at = Math.Clamp(at, 0, text.Length);
        int from = Asks().Matches(text[..at]).LastOrDefault() is { } ask && AsksToKeep(text) ? ask.Index : 0;
        return Dictates().IsMatch(text[from..at]);
    }

    /// <summary>The entry says no more than the user did.</summary>
    private static bool IsGrounded(string fact, string said, string? old)
    {
        var from = said.Split(' ').Concat(Plain(old ?? "").Split(' ')).Where(w => w is not ("" or "|")).ToHashSet();
        var words = Plain(fact).Split(' ').Where(w => w is not ("" or "|")).ToList();
        return words.Count > 0 && words.Any(Not.Contains) == said.Split(' ').Any(Not.Contains) && words.All(w => Glue.Contains(w) || Not.Contains(w) || from.Any(f => IsSameWord(w, f)));
    }
    /// <summary>But for the ending: "ulubione" and "ulubionym".</summary>
    private static bool IsSameWord(string a, string b)
    {
        if (a == b) return true;
        if (Math.Min(a.Length, b.Length) < 4 || a.Any(char.IsDigit) || b.Any(char.IsDigit)) return false;
        int same = 0;
        while (same < a.Length && same < b.Length && a[same] == b[same]) same++;
        return same >= Math.Max(3, Math.Min(a.Length, b.Length) - 2);
    }
}
