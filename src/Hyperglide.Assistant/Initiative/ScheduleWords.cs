using System.Text.RegularExpressions;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Initiative;

internal abstract record ScheduleWish
{
    public sealed record Add(bool IsWork, string Text, bool IsEnglish, When When) : ScheduleWish;
    public sealed record List : ScheduleWish;
    public sealed record RemoveNumber(int Number) : ScheduleWish;
    public sealed record RemoveNamed(string Words, When? At) : ScheduleWish;
    public sealed record RemoveLast : ScheduleWish;
    public sealed record RemoveAll : ScheduleWish;
}

/// <summary>"Przypomnij mi jutro o 9 o spotkaniu", "codziennie o 18 sprawdź miejsce na dysku", "usuń przypomnienie o spotkaniu". Only whole, plain forms: anything else is the assistant's to read, and he has a tool that asks first.</summary>
internal static partial class ScheduleWords
{
    private const RegexOptions Plain = FlatText.Plain;
    private const string Polite = FlatText.Polite, End = FlatText.End;
    private const int Longest = 400;

    [GeneratedRegex(@"\G(?:(?:(?<pl>(?:czy\s+)?(?:mozesz|moglbys|moglabys)\s+(?:mi\s+przypomniec|przypomniec\s+mi)|(?:przypomnij|przypomnisz|przypominaj)\s+mi)|(?:(?:can|could|will|would)\s+you\s+(?:please\s+)?)?remind\s+me)|(?:(?<pl>(?:ustaw|dodaj|stworz|utworz|zrob)\s+(?:mi\s+)?przypomnienie)|(?:set|create|add)\s+(?:me\s+)?a\s+reminder)(?:\s+(?:na(?!\s+\d)|for))?)(?![\p{L}\d])", Plain)] private static partial Regex Reminds();
    [GeneratedRegex(@"\G(?:(?:zaplanuj|schedule)(?:\s+(?:na(?!\s+\d)|for))?\s+)?", Plain)] private static partial Regex Plans();
    [GeneratedRegex(@"\G(?:(?<o>o)|ze|zeby|aby|by|iz|to|that|about|of)\s+", Plain)] private static partial Regex Joins();
    /// <summary>A question about something that was: "przypomnij mi, o czym mówiliśmy".</summary>
    [GeneratedRegex(@"^(?:(?:co|czym|kim|kto|kogo|komu|jak|jaki\w*|gdzie|kiedy|czy|czemu|dlaczego|ile|ktor\w*|czego|what|how|who|whom|whose|where|when|why|which|whether|if)(?!\p{L})|to\s+co\b|tym\s*,?\s*(?:co|jak|ze)\b)|\b(?:wczoraj\w*|przedwczoraj|temu|yesterday|ago)\b", Plain)] private static partial Regex Asks();
    /// <summary>"O tym", and nothing says what: whoever has just been talking of it knows.</summary>
    [GeneratedRegex(@"^(?:tym|nim|niej|nich|to|it|this|that|them)(?:\s+(?:na|for))?\s*$", Plain)] private static partial Regex Bare();
    [GeneratedRegex(@"[.!?;]\s+\S|[\r\n]")] private static partial Regex Sentences();
    /// <summary>A call is the phone's to plan.</summary>
    [GeneratedRegex(@"\b(?:za|prze|od)dzwon\b|\bzadzwonisz\b|\b(?:call|ring|phone)\s+me\b|\bgive\s+me\s+a\s+(?:call|ring)\b", Plain)] private static partial Regex Calls();
    private const string Writes = @"napisz|wyslij|odpisz|przekaz|powiedz|write|send|reply|tell|text";
    private const string Does = @"sprawdz|zrob|otworz|uruchom|przygotuj|pokaz|podsumuj|przeczytaj|wlacz|wylacz|zamknij|posprzataj|policz|znajdz|poszukaj|wyszukaj|pobierz|zaktualizuj|przejrzyj|zapisz|przenies|usun|skasuj|oproznij|zbierz|porownaj|odswiez|zsynchronizuj|stresc|zajrzyj|wejdz|przelacz|pusc|odtworz|wydrukuj|skopiuj|stworz|utworz|dodaj|wyczysc|uporzadkuj"
        + @"|check|open|run|start|launch|prepare|show|read|summari[sz]e|turn|close|clean|count|find|look|search|download|update|review|save|move|delete|remove|empty|collect|compare|refresh|sync|play|print|copy|create|make|add|stop|switch|back";
    private const string PolishVerbs = @"^(?:sprawdz|zrob|otworz|uruchom|przygotuj|pokaz|podsumuj|przeczytaj|wlacz|wylacz|zamknij|po\w+|znajdz|wy\w+|za\w+|prze\w+|usun|skasuj|oproznij|zbierz|od\w+|zsynchronizuj|stresc|wejdz|skopiuj|stworz|utworz|dodaj|uporzadkuj|napisz)$";
    [GeneratedRegex(PolishVerbs, Plain)] private static partial Regex IsPolish();
    [GeneratedRegex(@"\G(?<verb>" + Does + "|" + Writes + @")\s+\S", Plain)] private static partial Regex Orders();
    /// <summary>Before words of time only what is done again and again: "dodaj trening co wtorek o 18" and "znajdź autobus codziennie o 6" tell when the thing is, not when to work.</summary>
    [GeneratedRegex(@"^(?!(?:zapisz|dodaj|stworz|utworz|znajdz|poszukaj|wyszukaj|pokaz|przenies|add|create|save|find|look|search|show|move|make\s+a\s+note)\s)(?:" + Does + @")\s", Plain)] private static partial Regex JustDoes();
    /// <summary>What belongs into a calendar has a time of its own.</summary>
    [GeneratedRegex(@"\b(?:kalendarz\w*|spotkani[ea]|wydarzeni[ea]|cykliczn\w*|calendar|meetings?|events?|recurring|appointments?)\b", Plain)] private static partial Regex Dated();
    /// <summary>"Sprawdź, co leci codziennie o 18".</summary>
    [GeneratedRegex(@"\s(?:co|kto|gdzie|jak|ile|what|who|where|how)\s", Plain)] private static partial Regex Whats();
    [GeneratedRegex("^(?:dodaj|zapisz|stworz|utworz|zrob|add|create|make|save)\\s", Plain)] private static partial Regex Adds();
    /// <summary>Another order hangs on it.</summary>
    [GeneratedRegex(@"(?:\b(?:i|oraz|a|potem|and|then)|,)\s+(?:(?:teraz|potem|zaraz|now|then|also)\s+)?(?:" + Does + "|" + Writes + @")\s", Plain)] private static partial Regex More();
    [GeneratedRegex(@",|:|""|\b(?:ze|czy|gdy|kiedy|jesli|ktor\w+|that|if|whether|when|which|who)\b", Plain)] private static partial Regex Clauses();
    [GeneratedRegex(@"\b(?:jutr\w*|pojutrz\w*|dzis\w*|dzisiejsz\w*|tomorrow|today|tonight|codzien\w*|daily|every|poniedzial\w*|wtor(?:ek|k)\w*|srod\w*|czwart(?:ek|k)\w*|piat(?:ek|k)\w*|sobot\w*|niedziel\w*|(?:mon|tues|wednes|thurs|fri|satur|sun)day\w*)\b", Plain)] internal static partial Regex OfDays();
    /// <summary>Words of time that aren't read here: "co drugi dzień", "next week", "on the 15th", "w Wigilię". Taken for a part of what it is about, they would make one reminder at the wrong day.</summary>
    [GeneratedRegex(@"\b(?:co\s+(?:drug\w+|trzeci\w*|czwart\w+|\d+|pare|kilka|dwa|dwie|trzy|cztery|piec|szesc|osiem|dwanascie|pol|godzin\w*|kwadrans|tydzien|miesiac|kwartal|rok)|raz(?:y)?\s+(?:dziennie|na\s+(?:dzien|tydzien|miesiac|kwartal|rok|dwa|trzy|\d+)|w\s+(?:tygodniu|miesiacu|roku))|(?:co)?(?:tygodniowo|miesiecznie|rocznie|kwartalnie)"
        + @"|(?:hour|week|fortnight|month|quarter|year)ly|annually|(?:once|twice|times)\s+(?:a|an|per)\s+\w+|(?:przyszl|nastepn|najblizsz)\w+\s+(?:tydzien|tygodni\w*|miesiac\w*|rok\w*|weekend\w*)|w\s+tym\s+(?:tygodniu|miesiacu|roku)|w\s+tygodniu|we?\s+(?:ten\s+)?weekend\w*|(?:next|this|coming)\s+(?:week|month|year)|(?:(?:next|this|coming)|(?:at|on|over)\s+the)\s+weekend"
        + @"|we?\s+(?:styczniu|lutym|marcu|kwietniu|maju|czerwcu|lipcu|sierpniu|wrzesniu|pazdzierniku|listopadzie|grudniu)|in\s+(?:january|february|march|april|may|june|july|august|september|october|november|december)|(?:koniec|koncu|poczatku|poczatek|polowie)\s+(?:tygodnia|miesiaca|roku)|(?:end|beginning|start|middle)\s+of\s+(?:the\s+)?(?:week|month|year)"
        + @"|on\s+the\s+(?:\d{1,2}(?:st|nd|rd|th)|first|second|third|(?:four|fif|six|seven|eigh|nin|ten|eleven|twelf|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twentie|thirtie)th|(?:twenty|thirty)[\s-]\w+)|dnia\s+\d{1,2}|\d{1,2}\s?-?\s?(?:go|ego)|(?:" + OrdinalDay + @"|dwudziestego\s+" + OrdinalDay + @"|trzydziestego\s+pierwszego)(?:\s+dnia)?$"
        + @"|(?:we?|na|przed|po)\s+(?:wigili\w+|sylwest\w+|wielkanoc\w*|swieta|swietach|majowk\w+|boz\w+\s+narodzeni\w+|now\w+\s+rok\w*)|(?:on|at|by|before|after|this|next)\s+(?:christmas|easter|new\s+year\w*|halloween|thanksgiving))\b", Plain)] private static partial Regex OtherTimes();
    private const string OrdinalDay = "(?:pierwszego|drugiego|trzeciego|czwartego|piatego|szostego|siodmego|osmego|dziewiatego|dziesiatego|jedenastego|dwunastego|trzynastego|czternastego|pietnastego|szesnastego|siedemnastego|osiemnastego|dziewietnastego|dwudziestego|trzydziestego)";

    private const string Drop = "(?:usun|skasuj|anuluj|odwolaj|wykasuj|cancel|delete|remove)", Its = @"(?:(?:moje|to|the|my|that)\s+)?", OfSchedule = @"(?:\s+(?:z|w|from|in|on)\s+(?:(?:the|my)\s+)?(?:harmonogramu|harmonogramie|schedule))";
    [GeneratedRegex(Polite + @"(?:(?:pokaz|podaj|wyswietl|przeczytaj|wymien|otworz)\s+(?:(?:mi|moj|moje|swoj|caly|wszystkie|zaplanowane)\s+)*(?:harmonogram|przypomnienia|liste\s+przypomnien)|(?:jakie|ile)\s+(?:(?:mam|masz|sa)\s+)?(?:ustawione\s+|zaplanowane\s+)?przypomnie(?:nia|n)(?:\s+(?:mam|masz|sa))?(?:\s+(?:ustawione|zaplanowane))?|(?:co|jakie\s+wpisy)\s+(?:mam|masz|jest|sa)\s+w\s+harmonogramie|co\s+masz\s+zaplanowane|(?:moje\s+)?przypomnienia|lista\s+przypomnien"
        + @"|(?:show|list|read|tell)\s+(?:me\s+)?(?:(?:my|the|your|all)\s+)*(?:schedule|reminders|scheduled\s+(?:work|tasks|entries))|(?:what|which|how\s+many)\s+reminders\s+(?:do\s+i\s+have|have\s+i\s+got|are\s+(?:there|set))(?:\s+set)?|what(?:'s|\s+is)\s+(?:on|in)\s+(?:the|your)\s+schedule|what\s+(?:do\s+you\s+have|have\s+you\s+got)\s+scheduled|my\s+reminders)" + End, Plain)] private static partial Regex Lists();
    [GeneratedRegex(Polite + "(?:" + Drop + @"\s+(?:wszystkie|all)\s+(?:(?:of\s+)?(?:my|the|moje)\s+)?(?:(?:przypomnienia|reminders)" + OfSchedule + "?|(?:wpisy|entries)" + OfSchedule + @")|(?:wyczysc|oproznij|clear|empty)\s+(?:(?:the|my|moj|caly)\s+)*(?:harmonogram|schedule))" + End, Plain)] private static partial Regex DropsAll();
    [GeneratedRegex(Polite + Drop + @"\s+" + Its + "(?:(?:przypomnienie|reminder)" + No + OfSchedule + "?|(?:wpis|pozycje|entry)" + No + OfSchedule + ")" + End, Plain)] private static partial Regex DropsNumber();
    private const string No = @"\s+(?:nr\.?\s*|numer\s+|number\s+|no\.?\s*|\#)?(?<n>\d{1,3})\.?";
    [GeneratedRegex(Polite + Drop + @"\s+(?:to|ostatnie|(?:the\s+)?last|that|this)\s+(?:przypomnienie|reminder)" + End, Plain)] private static partial Regex DropsLast();
    [GeneratedRegex(Polite + "(?:" + Drop + @"\s+" + Its + @"(?:przypomnienie|reminder)\s*,?\s+(?:o|zeby|aby|about|to|for|at)\s+|(?:nie\s+przypominaj\s+mi\s+(?:juz\s+)?(?:wiecej\s+)?,?\s*(?:o|zeby|aby)|(?:don't|do\s+not|stop)\s+remind(?:ing)?\s+me\s+(?:any\s*more\s+)?(?:about|to|of))\s+)(?<words>.+?)" + End, Plain)] private static partial Regex DropsNamed();
    [GeneratedRegex(End, Plain)] private static partial Regex Tail();
    [GeneratedRegex(Polite, Plain)] private static partial Regex Head();

    public static ScheduleWish? Of(string said, DateTimeOffset now, TimeZoneInfo zone)
    {
        var text = FlatText.Whole(said.Trim());
        if (text.Length is 0 or > Longest) return null;
        var flat = FlatText.Of(text);
        if (Lists().IsMatch(flat)) return new ScheduleWish.List();
        if (DropsAll().IsMatch(flat)) return new ScheduleWish.RemoveAll();
        if (DropsNumber().Match(flat) is { Success: true } numbered) return new ScheduleWish.RemoveNumber(int.Parse(numbered.Groups["n"].Value));
        if (DropsLast().IsMatch(flat)) return new ScheduleWish.RemoveLast();
        if (DropsNamed().Match(flat) is { Success: true } named)
        {
            var words = named.Groups["words"];
            var reader = new WhenReader(text, flat, now, zone);
            // "O 9" and "o spotkaniu" begin alike.
            var at = new[] { flat.LastIndexOf(' ', words.Index - 2) + 1, words.Index }.Select(reader.At).FirstOrDefault(r => r is { } read && read.End == words.Index + words.Length)?.When;
            return new ScheduleWish.RemoveNamed(text.Substring(words.Index, words.Length), at);
        }
        bool isAsked = flat.EndsWith('?');
        // What closes the sentence is no part of what is to be noted.
        int stop = Tail().Match(flat) is { Success: true } tail ? tail.Index : flat.Length;
        (text, flat) = (text[..stop], flat[..stop]);
        if (Sentences().IsMatch(text) || Calls().IsMatch(flat)) return null;
        return Added(text, flat, Head().Match(flat).Length, isAsked, new(text, flat, now, zone));
    }

    private static ScheduleWish.Add? Added(string text, string flat, int start, bool isAsked, WhenReader reader)
    {
        if (Reminds().Match(flat, start) is { Success: true } lead) return Reminder(text, flat, Skip(flat, lead.Index + lead.Length), lead.Groups["pl"].Success, reader);
        int from = start + Plans().Match(flat, start).Length;
        if (reader.At(from) is { } first)
        {
            int next = Skip(flat, first.End);
            if (from == start && Reminds().Match(flat, next) is { Success: true } later)
                return Subject(text, flat, Skip(flat, later.Index + later.Length), flat.Length, true) is { } about && !HasTime(flat, about.Start, flat.Length, reader) ? Make(false, about.Text, !later.Groups["pl"].Success, first.When) : null;
            if (first.When.IsGuessed || isAsked || Orders().Match(flat, next) is not { Success: true } order || More().IsMatch(flat[next..]) || Adds().IsMatch(flat[next..]) && Dated().IsMatch(flat[next..])) return null;
            return Make(true, text[next..], !IsPolish().IsMatch(order.Groups["verb"].Value), first.When);
        }
        // "Sprawdź miejsce na dysku codziennie o 18": only what repeats; "sprawdź pogodę jutro o 9" isn't about when to look.
        if (isAsked || !JustDoes().IsMatch(flat[start..]) || Last(flat, start, reader) is not { } last || !last.When.Repeats || last.When.IsGuessed) return null;
        int end = last.Start;
        while (end > start && flat[end - 1] is ' ' or ',') end--;
        if (!flat[start..end].Contains(' ') || Adds().IsMatch(flat[start..end]) && Dated().IsMatch(flat[start..end]) || Whats().IsMatch(flat[start..end])) return null;
        if (HasTime(flat, start, end, reader) || Clauses().IsMatch(flat[start..end]) || More().IsMatch(flat[start..end])) return null;
        return Make(true, text[start..end], !IsPolish().IsMatch(flat[start..].Split(' ')[0]), last.When);
    }

    private static ScheduleWish.Add? Reminder(string text, string flat, int start, bool isPolish, WhenReader reader)
    {
        if (reader.At(start) is { } first)
        {
            if (Subject(text, flat, Skip(flat, first.End), flat.Length, flat[first.End..].TrimStart().StartsWith(':')) is not { } about) return null;
            // "Jutro o spotkaniu o 15": when that is, nobody can tell for sure.
            return first.When.IsGuessed && HasTime(flat, about.Start, flat.Length, reader) ? null : Make(false, about.Text, !isPolish, first.When);
        }
        if (Last(flat, start, reader) is not { } last) return null;
        int end = last.Start;
        while (end > start && flat[end - 1] is ' ' or ',') end--;
        return Subject(text, flat, start, end, false) is not { } what || HasTime(flat, what.Start, end, reader) || OfDays().IsMatch(flat[what.Start..end]) || OtherTimes().IsMatch(flat[what.Start..end]) ? null : Make(false, what.Text, !isPolish, last.When);
    }

    private static ScheduleWish.Add Make(bool isWork, string text, bool isEnglish, When when) => new(isWork, FlatText.Single(text.Trim(' ', ',', ':', '"', '„', '”', '“')), isEnglish, when);
    private static int Skip(string flat, int at) { while (at < flat.Length && flat[at] is ' ' or ',' or ':' or '-' or '–') at++; return at; }

    /// <summary>What it is about, with the "o" that makes it readable.</summary>
    private static (string Text, int Start)? Subject(string text, string flat, int start, int end, bool mayBeBare)
    {
        if (start >= end) return null;
        var joined = Joins().Match(flat, start);
        if (!joined.Success && !mayBeBare) return null;
        int at = start + (joined.Success ? joined.Length : 0);
        if (at >= end || Bare().IsMatch(flat[at..end]) || Asks().IsMatch(flat[at..end]) || More().IsMatch(flat[at..end])) return null;
        return (text[(joined.Groups["o"].Success ? start : at)..end], at);
    }

    /// <summary>The longest words of time that reach the end.</summary>
    private static (When When, int Start)? Last(string flat, int start, WhenReader reader)
    {
        for (int i = start; i < flat.Length; i++)
            if ((i == start || flat[i - 1] is ' ' or ',') && reader.At(i) is { } found && found.End == flat.Length) return (found.When, i);
        return null;
    }
    private static bool HasTime(string flat, int start, int end, WhenReader reader)
    {
        for (int i = start; i < end; i++) if ((i == start || flat[i - 1] == ' ') && reader.At(i) is { } found && found.End <= end) return true;
        return false;
    }
}
