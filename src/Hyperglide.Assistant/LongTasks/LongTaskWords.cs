using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Hyperglide.Core;
namespace Hyperglide.Assistant.LongTasks;

internal enum LongWish { GoOn, List }
/// <param name="About">What the task was about, folded. Null: not said.</param>
internal sealed record LongRequest(LongWish Wish, int? Number = null, string? About = null);

/// <summary>What of a task may be kept, and what the user says about kept ones: whole, plain sentences only.</summary>
internal static partial class LongTaskWords
{
    public const int LongestWords = 1000, LongestStep = 160;

    /// <summary>What stands in quotes is the text of something: a message, a search, a field.</summary>
    [GeneratedRegex(@"[""„”“«][^""„”“»]*[""”“»]")] private static partial Regex Quoted();
    /// <summary>The model's words: no secrets, and nothing that it typed or read.</summary>
    public static string Kept(string text) => Short(ConversationMemory.WithoutSecrets(Quoted().Replace(text, "“…”")), LongestStep);
    /// <summary>"Restart the computer", "close Hyperglide": the app's end is how it succeeds, and offering it again would do it twice. In a longer order it is only a part.</summary>
    public static bool EndsTheApp(string words) => words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 8 && Ending().IsMatch(Fold(words));
    [GeneratedRegex(@"\b(?:zamkn|zamyk|wylacz|wyloguj|zrestart|restart|uruchom ponownie|uspij|hibern|close|quit|exit|shut|turn off|log ?off|log ?out|sign out|reboot|sleep)\w*\b.*\b(?:komputer|laptop|system|windows|pc|computer|hyperglide|jarvis|program|down|off|out|mnie)\w*|\b(?:reboot|shut ?down|zrestartuj|wyloguj)\b")] private static partial Regex Ending();
    public static string KeptWords(string text) => Short(ConversationMemory.WithoutSecrets(text), LongestWords);
    public static string Short(string text, int longest)
    {
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.TruncatedForDisplay(longest);
    }

    /// <summary>Lower case, no diacritics, no punctuation, single spaces.</summary>
    internal static string Fold(string text)
    {
        var s = new StringBuilder();
        foreach (var c in text.ToLowerInvariant().Replace('ł', 'l').Replace("'", "").Replace("’", "").Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c)) s.Append(c); else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) s.Append(' ');
        return string.Join(' ', s.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private const string Lead = @"^((hej|hey|ok|okej|okay) )?(jarvis )?(prosze |please )?", End = @"( prosze| please| sir)?$";
    private const string Which = @"(to |moje |the |my |that )?(przerwane |niedokonczone |ostatnie |interrupted |unfinished |last )?";
    [GeneratedRegex(Lead + @"((dokoncz|wznow|kontynuuj) " + Which + @"zadanie|(wroc|wracaj) do " + Which + @"(przerwanego |niedokonczonego |ostatniego )?zadania|(resume|finish|continue|return to|go back to) " + Which + @"task)( (numer |nr |number )?(?<n>\d{1,2}))?" + End)]
    private static partial Regex GoesOn();
    [GeneratedRegex(Lead + @"((dokoncz|wznow|kontynuuj) (to )?zadanie|(wroc|wracaj) do (tego )?zadania|(resume|finish|continue|return to|go back to) (the |my |that )?task) (o|dotyczace|dotyczacego|zwiazane z|zwiazanego z|about|on) (?<about>.+?)" + End)]
    private static partial Regex GoesOnAbout();
    [GeneratedRegex(Lead + @"(co ((mi|nam|jeszcze) )*zostalo ((mi|nam|jeszcze) )*do (zrobienia|dokonczenia)|(pokaz )?(moje )?(niedokonczone|przerwane) zadania|(jakie|ktore) zadania (sa |zostaly )?(niedokonczone|przerwane)|(whats|what is) (still )?left to do|(show )?(me )?(my |the )?(unfinished|interrupted) tasks|(what|which) tasks are (unfinished|interrupted|left))" + End)]
    private static partial Regex Lists();

    public static LongRequest? Of(string input)
    {
        if (input.Length > 300) return null;
        var text = Fold(input);
        if (Lists().IsMatch(text)) return new(LongWish.List);
        if (GoesOn().Match(text) is { Success: true } plain) return new(LongWish.GoOn, plain.Groups["n"] is { Success: true } n ? int.Parse(n.Value, CultureInfo.InvariantCulture) : null);
        return GoesOnAbout().Match(text) is { Success: true } about ? new(LongWish.GoOn, null, about.Groups["about"].Value) : null;
    }

    /// <summary>The tasks that fit those words best; several when it isn't clear which is meant.</summary>
    public static List<LongTask> Find(string about, IEnumerable<LongTask> tasks)
    {
        var said = Words(about);
        if (said.Count == 0) return [];
        var found = tasks.Select(t => (Task: t, Hits: said.Count(w => Words(Fold(t.Words + " " + string.Join(' ', t.Steps.Select(s => s.Text)))).Any(o => IsSame(w, o))))).Where(f => f.Hits * 2 >= said.Count).ToList();
        return found.Count == 0 ? [] : [.. found.Where(f => f.Hits == found.Max(x => x.Hits)).Select(f => f.Task)];
    }
    private static List<string> Words(string folded) => [.. folded.Split(' ').Where(w => w.Length >= 3).Except(Common)];
    /// <summary>They stand in every task and say nothing about which one is meant.</summary>
    private static readonly string[] Common = ["the", "and", "for", "with", "from", "that", "this", "into", "then", "all", "dla", "oraz", "nad", "pod", "przy", "jest", "tym", "tego", "ten", "potem", "ktore", "ktory", "wszystkie"];
    /// <summary>Endings change: "o raporcie" is the "raport".</summary>
    private static bool IsSame(string a, string b)
    {
        int same = 0, shorter = Math.Min(a.Length, b.Length);
        while (same < shorter && a[same] == b[same]) same++;
        return a == b || same >= 3 && same >= shorter - 2 && Math.Abs(a.Length - b.Length) <= 4;
    }
}
