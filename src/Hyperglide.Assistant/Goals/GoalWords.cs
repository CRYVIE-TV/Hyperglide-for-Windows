using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Hyperglide.Assistant.Initiative;
using Hyperglide.Core;
namespace Hyperglide.Assistant.Goals;

internal abstract record GoalWish
{
    public sealed record Add(string Name, string Why, DateOnly? Date) : GoalWish;
    /// <param name="Goal">The words that name it.</param>
    /// <param name="IsSure">They can only be meant as a name; else "w celu zakupu" is just a purpose.</param>
    public sealed record Note(string Goal, string Text, bool IsSure) : GoalWish;
    public sealed record Step(string Goal, string Text, DateOnly? Due) : GoalWish;
    public sealed record Turn(string Goal, GoalState State) : GoalWish;
    public sealed record Remove(string Goal) : GoalWish;
    public sealed record Next(string Goal) : GoalWish;
    public sealed record Look : GoalWish;
    public sealed record List : GoalWish;
    /// <param name="At">Null: the hour stays.</param>
    public sealed record Plan(DayOfWeek Day, TimeOnly? At) : GoalWish;
    public sealed record Switch(bool IsOn) : GoalWish;
}
internal enum GoalReply { Yes, No, Remind }

/// <summary>"Mój cel: …", "zrobiłem … w celu …", "co dalej z …". Whole, plain forms only: all else is the assistant's to read, and he has tools that ask first.</summary>
internal static partial class GoalWords
{
    private const RegexOptions Plain = FlatText.Plain;
    private const int Longest = 600;

    /// <summary>On one line, without what nobody sees: what a question shows is what is kept.</summary>
    public static string Clean(string text)
    {
        var s = new StringBuilder();
        foreach (var r in FlatText.Whole(text).EnumerateRunes())
            if (Rune.IsWhiteSpace(r)) s.Append(' ');
            else if (Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) && r != Rune.ReplacementChar) s.Append(r);
        return string.Join(' ', s.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    [GeneratedRegex(FlatText.Polite, Plain)] private static partial Regex Head();
    [GeneratedRegex(FlatText.End, Plain)] private static partial Regex Tail();
    [GeneratedRegex(@"[.!?;]\s+\S|[\r\n]", Plain)] private static partial Regex Sentences();

    // ---- A new goal

    private const string Kind = @"(?:(?:nowy|kolejny|nastepny|glowny|wielki|drugi|new|next|main|big|second)\s+)?";
    [GeneratedRegex(@"^(?:moj\s+" + Kind + @"cel\s*(?::|\s[–-])|my\s+" + Kind + @"goal\s*(?::|\s[–-])|(?:(?:dodaj|zapisz|zanotuj|stworz|utworz|ustaw)\s+(?:(?:mi|sobie|moj)\s+)*)?(?:nowy\s+|kolejny\s+)?cel\s*:|(?:(?:add|save|note|create|set|make)\s+)?(?:(?:a|my|the)\s+)?(?:new\s+)?goal\s*:"
        + @"|(?:dodaj|zapisz|zanotuj)\s+(?:(?:to\s+)?jako\s+(?:(?:moj|nowy)\s+)*cel|do\s+(?:moich\s+)?celow)\s*:|(?:add|save|keep)\s+(?:(?:this\s+)?as\s+(?:a|my)\s+(?:new\s+)?goal|to\s+my\s+goals)\s*:)\s*(?<name>\S.*)$", Plain)] private static partial Regex Names();
    [GeneratedRegex(@"^(?:(?:dodaj|zapisz|zanotuj)\s+(?:(?:mi|sobie|moj|nowy|kolejny)\s+)*cel|(?:add|save|note|set)\s+(?:(?:a|my)\s+)?(?:new\s+)?goal(?:\s+(?:to|of)(?=\s))?)\s+(?<name>\S.*)$", Plain)] private static partial Regex Adds();
    [GeneratedRegex(@"^(?:moj\s+" + Kind + @"cel(?:\s+na\s+(?:(?:ten|przyszly|nowy)\s+rok|20\d\d(?:\s+rok)?))?\s+to|moim\s+(?:(?:nowym|kolejnym|glownym)\s+)?celem\s+(?:na\s+(?:ten|przyszly|nowy)\s+rok\s+)?jest|my\s+" + Kind + @"goal(?:\s+for\s+(?:this|next|the\s+new)\s+year)?\s+is(?:\s+to)?)\s+(?<name>\S.*)$", Plain)] private static partial Regex Says();
    [GeneratedRegex(@"^(?<name>(?:chce|chcialbym|chcialabym|planuje|zamierzam|i\s+(?:want|plan|would\s+like|am\s+going)\s+to|i'd\s+like\s+to|i'm\s+going\s+to)\s+[^.!?;]+?)\s*[,.;–-]?\s*(?:(?:i|and|wiec|so)\s+)?(?:(?:prosze|please)\s+)?"
        + @"(?:(?:zapisz|dodaj|zachowaj|zanotuj|potraktuj)\s+(?:(?:to|mi|sobie)\s+)*(?:jako\s+(?:(?:moj|nowy)\s+)*cel|do\s+(?:listy\s+)?(?:moich\s+)?celow)|niech\s+to\s+bedzie\s+(?:(?:moj|nowy)\s+)*cel|(?:save|keep|add|note|make|set)\s+(?:it|that|this)\s+(?:(?:as\s+)?(?:a|my)\s+(?:new\s+)?goal|to\s+my\s+goals))$", Plain)] private static partial Regex Wants();
    /// <summary>What stands in front of the thing itself.</summary>
    [GeneratedRegex(@"^(?:chce|chcialbym|chcialabym|planuje|zamierzam|i\s+(?:want|plan|would\s+like|am\s+going)\s+to|i'd\s+like\s+to|i'm\s+going\s+to|to(?=\s+\p{L}+\s))\s+", Plain)] private static partial Regex Wanting();
    [GeneratedRegex(@"\s*,?\s+(?:bo|poniewaz|gdyz|because|so\s+that)\s+|\s*,\s*(?:zeby|aby|by)\s+", Plain)] private static partial Regex Reasons();

    /// <summary>The goal of something else: a trip, a print, a football match.</summary>
    [GeneratedRegex(@"^(?:podrozy|wycieczki|wyjazdu|zebrania|zamowienia|badan\w*|pracy|ankiety|wniosku|prezentacji|artykulu|dokumentu|raportu|maila|wiadomosci|kursu|szkolenia|cwiczeni\w*|firmy|zadania|strony|gry|meczu|przelewu|platnosci|budzetu|transakcji|spotkani\w*|wydruku|druku\w*|lotu|trasy|dostawy|wizyty|rozmowy|projektu|zajec|lekcji|misji|kampanii|sprzedaz\w*|dnia|dzienn\w*|kpi|w|we|na|do|z|ze|jako|i|for|in|on|as|and|from|at|by|scor\w*|sound|track\w*|number|weight|line|post|kick|scorer|difference|keeper|seek)(?!\p{L})", Plain)] private static partial Regex Others();
    /// <summary>It belongs into another program.</summary>
    [GeneratedRegex(@"\b(?:(?:do|w|we|na)\s+(?:(?:tej|tym|tego|moim|mojej|mojego)\s+)?(?:map\w*|nawigacj\w*|gps\w*|arkusz\w*|exce\w*|tabel\w*|dokumen\w*|plik\w*|prezentacj\w*|slajd\w*|notat\w*|kalendarz\w*|aplikacj\w*|grze|gry|jir\w*|trello|notion|google|todoist|wordzie|worda|ekran\w*|stron\w*|mail\w*|duolingo|strav\w*|garmin\w*)"
        + @"|(?:to|in|on|into)\s+(?:(?:the|my|this|a)\s+)?(?:maps?|navigation|gps|sheet|spreadsheet|excel|table|document|file|presentation|slides?|notes?|calendar|app|game|jira|trello|notion|google|todoist|word|screen|page|e-?mail|fitbit|strava|garmin|duolingo))(?!\p{L})", Plain)] private static partial Regex Places();
    /// <summary>Said in passing about what is being done now, or with a request that hangs on it.</summary>
    [GeneratedRegex(@"^(?:simple|clear|not|the|that|what|just|only|prosty|prosta|jasny|jasne|nie|tylko|zeby|aby|by|podstawa)(?!\p{L})|\b(?:teraz|tutaj|tu|dzis\w*|jutro|zaraz|ekran\w*|now|here|today|tonight|tomorrow|screen|pomoz\w*|pomoc|mozesz|help\s+me|can\s+you|could\s+you|would\s+you|wiec|dlatego|so)(?!\p{L})"
        + @"|\bth(?:is|at|ese|ose)\s+(?!year|month|summer|winter|spring|autumn|fall)|\b(?:ten|ta|te|tego|tej|tym|tych)\s+(?!rok|miesi|lat|sezon|semestr)|,\s*(?:zrob|otworz|znajdz|sprawdz|poszukaj|napisz|pokaz|open|find|check|write|make|show|do)(?!\p{L})", Plain)] private static partial Regex Passing();

    /// <summary>What is done on the screen in a moment: the assistant's work, and he can still ask whether to keep it.</summary>
    [GeneratedRegex(@"^(?:otworzyc|zamknac|kliknac|uruchomic|skopiowac|wkleic|wydrukowac|pobrac|zainstalowac|zaznaczyc|przewinac|zalaczyc|dolaczyc|wyslac|przeslac|zalogowac|wlaczyc|wylaczyc|przekonwertowac|wyeksportowac|(?:to\s+)?(?:open|close|click|launch|copy|paste|print|download|upload|install|select|scroll|attach|send|export|convert|rename|log\s+in|sign\s+in|turn\s+o(?:n|ff)))(?!\p{L})", Plain)] private static partial Regex OnScreen();

    private static GoalWish.Add? Added(string text, string flat, DateOnly today)
    {
        Match m;
        if ((m = Wants().Match(flat)).Success) { }
        else if (Sentences().IsMatch(flat)) return null;
        else if ((m = Names().Match(flat)).Success) { if (!flat.StartsWith("moj", StringComparison.Ordinal) && !flat.StartsWith("my", StringComparison.Ordinal) && Places().IsMatch(m.Groups["name"].Value)) return null; }
        else if ((m = Adds().Match(flat)).Success)
        {
            var rest = GoalDates.Split(m.Groups["name"].Value, today).Text;
            if (Others().IsMatch(rest) || Places().IsMatch(rest)) return null;
        }
        else if ((m = Says().Match(flat)).Success && m.Groups["name"].Value is var said) { if (!said.Contains(' ') || OnScreen().IsMatch(said) || Passing().IsMatch(said) || Places().IsMatch(said)) return null; }
        else return null;
        return Read(text.Substring(m.Groups["name"].Index, m.Groups["name"].Length), today);
    }
    /// <summary>The name, the reason after "bo", and the day after "do".</summary>
    public static GoalWish.Add? Read(string words, DateOnly today)
    {
        words = FlatText.Whole(words).Trim();
        var why = "";
        if (Reasons().Match(FlatText.Of(words)) is { Success: true, Index: > 0 } reason) (words, why) = (words[..reason.Index], words[(reason.Index + reason.Length)..]);
        // "Chcę do czerwca nauczyć się…": the day may stand behind the wish.
        words = words[Wanting().Match(FlatText.Of(words)).Length..];
        var (name, day) = GoalDates.Split(words, today);
        name = Unquoted(name);
        return name.Length == 0 ? null : new(char.ToUpper(name[0], CultureInfo.InvariantCulture) + name[1..], Unquoted(why), day);
    }
    private static string Unquoted(string text) => text.Trim(' ', ',', ':', '"', '„', '”', '“', '«', '»');

    // ---- A goal that is there

    private const string PolishGoal = @"(?:(?:moj|moim|mojego|ten|tego)\s+)?cel(?:u|em)?\s*:?\s+(?<goal>\S.*?)", EnglishGoal = @"(?:(?:my|the)\s+)?(?:goal\s*:?\s+(?:(?:to|of|about)\s+)?(?<goal>\S.*?)|(?<goal>\S.*?)\s+goal)";
    [GeneratedRegex(@"^(?:(?:wstrzymaj|zawies|zapauzuj|pauzuj|odloz)\s+" + PolishGoal + @"|(?:pause|suspend|hold)\s+" + EnglishGoal + @"|put\s+" + EnglishGoal + @"\s+on\s+hold)$", Plain)] private static partial Regex Pauses();
    [GeneratedRegex(@"^(?:(?:wznow|przywroc|odwies|(?:wroc|wracam|wracamy)\s+do)\s+" + PolishGoal + @"|(?:resume|reactivate|unpause|(?:go|get)\s+back\s+to)\s+" + EnglishGoal + ")$", Plain)] private static partial Regex Resumes();
    private const string Did = @"(?:osiagniety|zrealizowany|ukonczony|spelniony|zakonczony)";
    [GeneratedRegex(@"^(?:(?:osiagnalem|osiagnelam|zrealizowalem|zrealizowalam|ukonczylem|ukonczylam|spelnilem|spelnilam)\s+" + PolishGoal + @"|(?:oznacz\s+)?" + PolishGoal + @"\s+(?:(?:jest|zostal|jako)\s+)?" + Did + @"|i(?:'ve|\s+have)?\s+(?:reached|achieved|completed|accomplished)\s+" + EnglishGoal + @"|mark\s+" + EnglishGoal + @"\s+(?:as\s+)?(?:reached|achieved|done|completed|finished))$", Plain)] private static partial Regex Reaches();
    [GeneratedRegex(@"^(?:(?:porzuc|porzucam|(?:rezygnuje|zrezygnuj)\s+z|odpuszczam|odpusc)\s+" + PolishGoal + @"|(?:drop|abandon|(?:i'm\s+|i\s+am\s+)?giv(?:e|ing)\s+up(?:\s+on)?)\s+" + EnglishGoal + ")$", Plain)] private static partial Regex Drops();
    [GeneratedRegex(@"^(?:(?:usun|skasuj|wykasuj)\s+" + PolishGoal + @"|(?:delete|remove)\s+" + EnglishGoal + ")$", Plain)] private static partial Regex Removes();
    [GeneratedRegex(@"^(?:co\s+dalej\s+(?:z|ze|w)\s+(?:(?:moim\s+)?cel(?:em|u)\s*:?\s+)?(?<goal>\S.*)|(?:jaki\s+(?:jest\s+|bedzie\s+)?nastepny\s+krok|co\s+jest\s+nastepne)\s+(?:w|do|dla|z)\s+(?:cel(?:em|u)\s*:?\s+)?(?<goal>\S.*)|what(?:'s|\s+is|\s+comes)?\s+next\s+(?:for|with|on|in)\s+(?:(?:my|the)\s+)?(?:goal\s*:?\s+(?:to\s+)?)?(?<goal>\S.*?)(?:\s+goal)?|what(?:'s|\s+is)\s+the\s+next\s+step\s+(?:for|with|in|on|towards?)\s+(?:(?:my|the)\s+)?(?:goal\s*:?\s+(?:to\s+)?)?(?<goal>\S.*?)(?:\s+goal)?)$", Plain)] private static partial Regex Asks();

    [GeneratedRegex(@"^(?<what>\p{L}+(?:lem|lam|lismy|lysmy)\s+.+?)\s+(?:w|dla)\s+(?<sure>(?:moim|mojego)\s+)?celu\s*(?<sure>[:""„“]\s*)?(?<goal>\S.*)$", Plain)] private static partial Regex Dones();
    [GeneratedRegex(@"^(?:chcial|mial|mogl|musial|myslal|zapomnial|planowal|probowal|widzial|slyszal|problem)", Plain)] private static partial Regex Undones();
    [GeneratedRegex(@"^(?<what>(?:i|i've|we|we've)\s+(?!want|need|would|will|should|must|can|could|have\s+(?:to|no|not)|am|don't|didn't|haven't|plan|like|think)\p{L}+\s+.+?)\s+(?:for|in|on|towards?)\s+(?:my|the)\s+(?:goal\s*:?\s+(?:(?:to|of)\s+)?(?<goal>\S.*)|(?<goal>\S.*?)\s+goal)$", Plain)] private static partial Regex EnglishDones();
    [GeneratedRegex(@"^(?:postepy?\s+(?:w|dla)\s+(?:moim\s+)?celu|(?:zaktualizuj|aktualizacja)\s+celu?|(?:moj\s+)?cel|(?:progress|update|note)\s+(?:on|in|for|to)\s+(?:my|the)\s+goal|update\s+(?:my|the)\s+goal)\s+(?<goal>[^:]+?)\s*:\s*(?<what>\S.*)$", Plain)] private static partial Regex Reports();
    [GeneratedRegex(@"^(?:(?:dodaj|dopisz|zapisz)\s+(?:(?:nowy|nastepny|kolejny)\s+)?krok\s*(?:do\s+(?:mojego\s+)?celu\s+(?<goal>[^:]+?)\s*:\s*(?<what>\S.*)|:?\s+(?<what>\S.*?)\s+do\s+(?:mojego\s+)?celu\s*:?\s+(?<goal>\S.*))"
        + @"|add\s+(?:(?:a|the)\s+)?(?:(?:new|next)\s+)?step\s*(?:to\s+(?:my|the)\s+goal\s+(?<goal>[^:]+?)\s*:\s*(?<what>\S.*)|:?\s+(?:to\s+)?(?<what>\S.*?)\s+to\s+(?:my|the)\s+(?:goal\s*:?\s+(?<goal>\S.*)|(?<goal>\S.*?)\s+goal)))$", Plain)] private static partial Regex Steps();

    // ---- All of them

    [GeneratedRegex(@"^(?:(?:jak|co)\s+(?:(?:mi|tam|nam|i)\s+)*(?:ida|wygladaja|stoja|z|u)\s+(?:mi\s+)?(?:(?:moje|moimi)\s+)?cel(?:e|ami)|co\s+dalej\s+z\s+(?:moimi\s+)?celami|(?:(?:zrob|pokaz)\s+)?(?:mi\s+)?(?:tygodniowy\s+)?przeglad\s+(?:moich\s+)?celow(?:\s+teraz)?|(?:przejrzyj|przejrzyjmy)\s+(?:moje\s+)?cele"
        + @"|how\s+are\s+my\s+goals(?:\s+(?:going|doing|coming\s+along))?|how\s+am\s+i\s+doing\s+(?:on|with)\s+my\s+goals|(?:let's\s+|let\s+us\s+)?review\s+my\s+goals|(?:do\s+|show\s+(?:me\s+)?)?(?:(?:a|the|my)\s+)?(?:weekly\s+)?goals?\s+review(?:\s+now)?)$", Plain)] private static partial Regex Looks();
    [GeneratedRegex(@"^(?:(?:pokaz|wymien|podaj|wyswietl|przeczytaj)\s+(?:mi\s+)?(?:wszystkie\s+)?moje\s+(?:wszystkie\s+)?cele|jakie\s+(?:mam|sa\s+moje)\s+cele|(?:moje\s+cele|lista\s+moich\s+celow)|(?:show|list|read)\s+(?:me\s+)?(?:all\s+)?(?:of\s+)?my\s+goals|what\s+(?:are\s+my\s+goals|goals\s+do\s+i\s+have)|my\s+goals)$", Plain)] private static partial Regex Lists();
    private const string Review = @"(?:(?:the|my|moj|tygodniowy|weekly)\s+)*(?:przeglad\s+(?:moich\s+)?celow|goals?\s+review)";
    [GeneratedRegex(@"^(?:(?<on>wlacz|turn\s+on|enable)|wylacz|turn\s+off|disable|stop)\s+" + Review + "$", Plain)] private static partial Regex Switches();
    [GeneratedRegex(@"^(?:(?:ustaw|przestaw|zmien|przenies|set|move|change)\s+)?" + Review + @"\s+(?:(?:na|to|for)\s+)?(?<when>\S.*)$", Plain)] private static partial Regex Plans();

    public static GoalWish? Of(string said, DateTimeOffset now, TimeZoneInfo zone)
    {
        var text = FlatText.Whole(said.Trim());
        if (text.Length is 0 or > Longest || text.Contains('\n')) return null;
        var flat = FlatText.Of(text);
        bool isAsked = flat.EndsWith('?');
        int from = Head().Match(flat).Length, to = Tail().Match(flat) is { Success: true } tail && tail.Index > from ? tail.Index : flat.Length;
        (text, flat) = (text[from..to], flat[from..to]);
        var today = Clock.Day(now, zone);
        string Part(Match m, string name) => Unquoted(text.Substring(m.Groups[name].Index, m.Groups[name].Length));
        Match m;

        if (Looks().IsMatch(flat)) return new GoalWish.Look();
        if (Lists().IsMatch(flat)) return new GoalWish.List();
        if ((m = Asks().Match(flat)).Success) return new GoalWish.Next(Part(m, "goal"));
        if (isAsked) return null;
        if ((m = Switches().Match(flat)).Success) return new GoalWish.Switch(m.Groups["on"].Success);
        if ((m = Plans().Match(flat)).Success) return Planned(m.Groups["when"].Value, now, zone);
        if (!Sentences().IsMatch(flat))
        {
            if ((m = Pauses().Match(flat)).Success) return new GoalWish.Turn(Part(m, "goal"), GoalState.Paused);
            if ((m = Resumes().Match(flat)).Success) return new GoalWish.Turn(Part(m, "goal"), GoalState.Active);
            if ((m = Reaches().Match(flat)).Success) return new GoalWish.Turn(Part(m, "goal"), GoalState.Reached);
            if ((m = Drops().Match(flat)).Success) return new GoalWish.Turn(Part(m, "goal"), GoalState.Dropped);
            if ((m = Removes().Match(flat)).Success) return new GoalWish.Remove(Part(m, "goal"));
            if ((m = Steps().Match(flat)).Success)
            {
                var (goal, due) = GoalDates.Split(Part(m, "goal"), today);
                var (what, day) = GoalDates.Split(Part(m, "what"), today);
                return new GoalWish.Step(goal, what, due ?? day);
            }
            if ((m = Dones().Match(flat)).Success && !Undones().IsMatch(flat)) return new GoalWish.Note(Part(m, "goal"), Part(m, "what"), m.Groups["sure"].Success);
            if ((m = EnglishDones().Match(flat)).Success) return new GoalWish.Note(Part(m, "goal"), Part(m, "what"), true);
        }
        if (Added(text, flat, today) is { } add) return add;
        return (m = Reports().Match(flat)).Success ? new GoalWish.Note(Part(m, "goal"), Part(m, "what"), true) : null;
    }

    /// <summary>One look then, not a look every week.</summary>
    [GeneratedRegex(@"\b(?:jutr|pojutrz|dzis|tomorrow|today|tonight)", Plain)] private static partial Regex JustOnce();
    private static GoalWish.Plan? Planned(string when, DateTimeOffset now, TimeZoneInfo zone)
    {
        foreach (var said in new[] { when, "w " + when, "on " + when })
            if (new WhenReader(said, said, now, zone).At(0) is { } read && read.End == said.Length)
            {
                TimeOnly? at = read.When.IsGuessed ? null : read.When.Time;
                if (read.When.Days is [var day]) return new(day, at);
                if (read.When is { Repeats: false, Once: { } once } && ScheduleWords.OfDays().IsMatch(when) && !JustOnce().IsMatch(when)) return new(Clock.Day(once, zone).DayOfWeek, at);
            }
        return null;
    }

    // ---- The answer to his question

    [GeneratedRegex(FlatText.Polite + @"(?:tak(?:\s*,?\s*(?:zrob\s+to|poprosze|chetnie))?|zrob\s+to(?:\s+teraz)?|poprosze|jasne|pewnie|yes(?:\s*,?\s*(?:do\s+it|please))?|do\s+it(?:\s+now)?|go\s+ahead|sure)" + FlatText.End, Plain)] private static partial Regex Agrees();
    [GeneratedRegex(FlatText.Polite + @"(?:nie(?:\s*,?\s*(?:teraz|dzieki|dziekuje|w\s+tym\s+tygodniu))?|(?:moze\s+)?(?:pozniej|innym\s+razem)|no(?:\s*,?\s*(?:thanks|thank\s+you|not\s+now))?|not\s+(?:now|this\s+week)|(?:maybe\s+)?later)" + FlatText.End, Plain)] private static partial Regex Refuses();
    [GeneratedRegex(FlatText.Polite + @"(?:(?:tak|yes|nie|no)\s*,?\s*)?(?:przypomnij(?:\s+mi)?(?:\s+o\s+tym)?|remind\s+me(?:\s+(?:of|about)\s+(?:it|that|this))?)(?:\s*,?\s+(?<when>\S.*?))??(?:\s+(?:o\s+tym|about\s+(?:it|that|this)))?" + FlatText.End, Plain)] private static partial Regex Postpones();

    /// <param name="At">Of a reminder; null: no time was said.</param>
    public static (GoalReply Reply, DateTimeOffset? At)? ReplyOf(string said, DateTimeOffset now, TimeZoneInfo zone)
    {
        var flat = FlatText.Of(FlatText.Whole(said.Trim()));
        if (flat.Length > 100) return null;
        if (Agrees().IsMatch(flat)) return (GoalReply.Yes, null);
        if (Refuses().IsMatch(flat)) return (GoalReply.No, null);
        if (Postpones().Match(flat) is not { Success: true } m) return null;
        if (!m.Groups["when"].Success) return (GoalReply.Remind, null);
        var when = m.Groups["when"].Value;
        return new WhenReader(when, when, now, zone).At(0) is { } read && read.End == when.Length && read.When is { IsPast: false, Once: { } once } ? (GoalReply.Remind, once) : null;
    }

    // ---- Which goal

    private static readonly HashSet<string> Common = ["the", "and", "for", "with", "from", "that", "this", "tym", "tego", "ten", "dla", "oraz", "jest", "moj", "moim", "sie", "cel", "celu", "goal", "goals", "nowy", "nowa", "nowe", "new", "next", "nad", "pod", "przy", "about", "przez"];
    [GeneratedRegex(@"[\p{L}\d]+", Plain)] private static partial Regex Word();
    private static List<string> Words(string text) => [.. Word().Matches(FlatText.Of(FlatText.Whole(text))).Select(w => w.Value)];
    private static List<string> Telling(string text) => [.. Words(text).Where(w => (w.Length >= 3 || w.Any(char.IsDigit)) && !Common.Contains(w))];
    private static string Stem(string w) => w.Any(char.IsDigit) || w.Length < 4 ? w : w.Length > 5 ? w[..^2] : w[..^1];
    private static bool Holds(List<string> words, string word) => words.Any(h => h.StartsWith(Stem(word), StringComparison.Ordinal) && (word.Length > 3 || h.Length <= word.Length + 2)); // "Dom" is no "domena".

    public static bool IsSame(string a, string b) => Words(a).SequenceEqual(Words(b));
    /// <summary>Those in whose name every word that means something occurs, whatever its ending; one of exactly that name alone.</summary>
    /// <param name="isSure">Else only words as they stand in a name: "w celu hiszpański", but not "w celu zakupu".</param>
    public static List<Goal> Find(string words, IEnumerable<Goal> goals, bool isSure = true)
    {
        var all = goals.ToList();
        if (all.Where(g => IsSame(g.Name, words)).ToList() is { Count: > 0 } exact) return exact;
        var wanted = Telling(words);
        return wanted.Count == 0 ? [] : [.. all.Where(g => Words(g.Name) is var has && wanted.All(w => isSure ? Holds(has, w) : has.Any(h => h.StartsWith(w, StringComparison.Ordinal))))];
    }
    /// <summary>What was done is this step.</summary>
    public static bool IsOf(string step, string done) => Telling(step) is { Count: > 0 } wanted && Words(done) is var has && wanted.All(w => Holds(has, w));

    [GeneratedRegex(@"\b(?:cel(?:u|em|e|ow)?|projek\w*|goals?|projects?)(?!\p{L})", Plain)] private static partial Regex NamesAGoal();
    /// <summary>An instruction that is clearly about this goal: its whole name is in it, or half of it, right next to the word "goal". "Learn about project management" is not about "learn Spanish".</summary>
    public static bool Concerns(string instruction, Goal goal)
    {
        var (name, has) = (Telling(goal.Name), Words(instruction));
        int hits = name.Count(w => Holds(has, w));
        return hits > 0 && (hits == name.Count && name.Count >= 2 || hits * 2 >= name.Count && Enumerable.Range(0, has.Count).Any(i => NamesAGoal().IsMatch(has[i]) && name.Any(w => i > 0 && Holds([has[i - 1]], w) || i + 1 < has.Count && Holds([has[i + 1]], w))));
    }

    public static bool HoldsSecret(string text) => ConversationMemory.HoldsSecret(text);
}
