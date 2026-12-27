using System.Text.RegularExpressions;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Background;

/// <summary>What a job may read besides the internet. Only the user's own words open their files, their calendar and their connections; the model's words for a job, or anything it reads, open nothing.
/// A tool that isn't named here is not there for jobs, also one that comes with a later part of the assistant.</summary>
/// <param name="OnlyNamed">The user named a certain file or folder and spoke of no others: a text in it must not lead to more of them.</param>
internal sealed partial record JobReach(bool FileNames, bool FileTexts, bool OnlyNamed, bool Calendar, bool Schedule, bool Connections, string Said)
{
    // Of the PC and nobody's private matter.
    private static readonly string[] Computer = ["care.status", "care.processes", "care.autostart", "care.updates"];
    /// <summary>Asks a service by its name, so whether it may is only known at the call.</summary>
    public const string Connection = "connect.read", ConnectionList = "connect.list", FileText = "files.read";

    public bool Allows(string tool) => Computer.Contains(tool) || tool switch
    {
        "care.bigfiles" or "files.find" or "files.list" => FileNames,
        FileText => FileTexts,
        "calendar.list" => Calendar,
        "schedule.list" => Schedule,
        ConnectionList => Connections,
        _ => false,
    };
    /// <summary>Of this one a second search at the same time is turned away.</summary>
    public static bool IsSearch(string tool) => tool is "files.find" or "care.bigfiles";
    /// <summary>A name in its forms: "Notion" is in "w Notionie", but "Dom" not in "domowy".</summary>
    public bool AllowsConnection(string name)
    {
        if (Connections) return true;
        if (FlatText.Of(FlatText.Single(name)) is not { Length: >= 3 } flat) return false;
        bool isLong = flat.Length > 4;
        return Regex.IsMatch(Said, $@"(?<!\w){Regex.Escape(isLong && flat[^1] is 'a' or 'e' or 'o' or 'y' ? flat[..^1] : flat)}\w{{0,{(isLong ? 3 : 2)}}}(?!\w)", FlatText.Plain);
    }
    /// <summary>The file by its name, or one in a folder that was named.</summary>
    public bool AllowsFile(string path)
    {
        if (!OnlyNamed) return FileTexts;
        var flat = FlatText.Of(FlatText.Whole(path)).Replace('/', '\\');
        var said = Said.Replace('/', '\\');
        if (!FileTexts || flat.Contains(@"\..", StringComparison.Ordinal)) return false;
        if (Path.GetFileName(flat) is { Length: > 0 } name && Stands(name)) return true;
        for (var at = Path.GetDirectoryName(flat); at is { Length: > 2 }; at = Path.GetDirectoryName(at)) if (Stands(at)) return true;
        return false;
        // Not "a.txt" in "data.txt", nor "c:\" in "c:\work".
        bool Stands(string what) => Regex.IsMatch(said, $@"(?<![\w.-]){Regex.Escape(what.TrimEnd('\\'))}\\?(?![\w\\])", FlatText.Plain);
    }
    /// <summary>After it nothing goes out to the internet any more.</summary>
    public static bool IsPrivate(string tool) => !Computer.Contains(tool) && !tool.StartsWith("web.", StringComparison.Ordinal);

    public static JobReach Of(string userWords)
    {
        var said = Web().Replace(FlatText.Of(FlatText.Whole(userWords)), " ");
        bool isFile = NamedFile().IsMatch(said), theirs = (Owned().IsMatch(said) || Place().IsMatch(said) || Sought().IsMatch(said)) && (!HowTo().IsMatch(said) || InMine().IsMatch(said));
        bool names = isFile || theirs || PathIn().IsMatch(said);
        return new(names, names && (isFile || Texts().IsMatch(said) || Within().IsMatch(said)), !theirs, Days().IsMatch(said), Reminders().IsMatch(said), Services().IsMatch(said), said);
    }

    // "Which format of file is best" and "which documents does a passport need" are no questions about the user's own: they must be theirs, in a place of the PC, or what is looked for.
    private const string Mine = @"(?:moj|moja|moje|moich|mojej|mojego|moim|moimi|nasz\w*|my|our)", W = @"(?:[^\s.,;:!?]+\s+)";
    private const string File = @"(?:plik\w*|folder\w*|katalog\w*|files?\b(?!\s+(?:formats?|types?|systems?|extensions?|managers?|sharing|servers?|compression|sizes?|names?|structures?|converters?|hosting))|folders?)";
    private const string Paper = @"(?:dokument\w*|notat(?:k|ek)\w*|faktur\w*|umow(?!ic)\w*|zdjec\w*|arkusz\w*|documents?|notes?|invoices?|contracts?|photos?|pictures?|spreadsheets?)";
    private const string Thing = "(?:" + File + "|" + Paper + @")\b";
    [GeneratedRegex(@"(?:https?://|\bwww\.)\S+", FlatText.Plain)] private static partial Regex Web();
    [GeneratedRegex(@"\b[a-z]:[\\/]", FlatText.Plain)] private static partial Regex PathIn();
    [GeneratedRegex(@"[\w)\]-]\.(?:txt|md|csv|json|log|docx?|xlsx?|pptx?|pdf)\b", FlatText.Plain)] private static partial Regex NamedFile();
    // Not "mam przygotować", "I have to": that is what somebody must do.
    [GeneratedRegex(@"\b(?:" + Mine + @"\s+" + W + "{0,2}?" + Thing + @"|(?:mam|mamy)\s+(?!\w+c\b)" + W + "{0,3}?" + Thing + @"|i\s+have\s+(?!to\b)" + W + "{0,3}?" + Thing
        + "|" + Thing + @"\s+" + W + @"{0,3}?(?:mam|mamy)\b(?!\s+\w+c\b)|" + Thing + @"\s*,?\s+(?:ktor\w+|co)\s+" + W + @"{0,3}?\w+(?:lem|lam)\b|" + Thing + @"\s+(?:(?:that|which)\s+)?(?:i|we)(?:'ve)?\s+(?!(?:need|should|must|can|could|will|may)\b|have\s+to\b))", FlatText.Plain)] private static partial Regex Owned();
    [GeneratedRegex(@"\b(?:(?:w|z|ze)\s+(?:folder(?:ze|u|ow|ach)|katalog(?:u|ow|ach))\s+\S|(?:in|from)\s+the\s+(?:folder\s+\S|" + W + @"{1,2}folder\b)|(?:na|z|ze)\s+" + W + @"?pulpi(?:cie|tu)\b|(?:on|from)\s+(?:my|the)\s+desktop\b(?!\s+\w+s\b)|w\s+pobranych|my\s+downloads|downloads\s+folder|(?:in|from)\s+(?:the\s+)?downloads\s*(?:$|[,.?!]))", FlatText.Plain)] private static partial Regex Place();
    private const string Little = @"(?:(?:mi|me|w\s+tle|in\s+the\s+background|the|all|any|wszystkie|wszystkich|duze|duzych|wielkie|najwieksz\w+|star\w+|najstarsz\w+|now[ey]|najnowsz\w+|ostatni\w*|puste|podwojne|zduplikowane|te|large|largest|big|biggest|old|oldest|new|newest|latest|last|recent|duplicate|empty)\s*,?\s+){0,4}";
    [GeneratedRegex(@"\b(?:(?:znajdz|znalezc|wypisz|wypisac|policz(?:yc)?|poszuka[jc]|wyszuka[jc]|pokaz|find|list|count|look\s+for|search\s+for|stresc(?:ic)?|podsumuj|podsumowac|przejrz(?:yj|ec)|przeczyta[jc]|przeanalizuj|przeanalizowac|summari[sz]e|review|read|analy[sz]e)\s+" + Little + @"(?:plik(?:i|ow)?\b|foldery?\b|notatk\w+|faktur\w+|umowe\b|" + File + @"\b|(?<=\bthe\s+" + W + @"?)(?:notes|invoices?|contract)\b))", FlatText.Plain)] private static partial Regex Sought();
    [GeneratedRegex(@"\b(?:jak\s+(?:\w+\s+){0,2}?\w+c\b|how\s+(?:to|do|can|should)\b)", FlatText.Plain)] private static partial Regex HowTo();
    [GeneratedRegex(@"\b(?:w|z|ze|in|from|through)\s+" + Mine + @"\s+" + W + "?" + Thing, FlatText.Plain)] private static partial Regex InMine();
    [GeneratedRegex(@"\b(?:przeczyta\w*|stresc\w*|streszcz\w*|podsum\w*|porown\w*|przejrz\w*|przeanaliz\w*|analiz\w*|tresc\w*|zawart\w*|na\s+podstawie|co\s+jest\s+w|wypisz|read|summar\w*|compar\w*|review|analy[sz]\w*|extract|contents?|based\s+on|what\s+(?:is|does)|says?)\b", FlatText.Plain)] private static partial Regex Texts();
    // "Find the number of the policy in my files".
    [GeneratedRegex(@"\b(?:w|z|ze|in|from|through)\s+(?:the\s+)?(?:" + Mine + @"\s+)?" + W + @"?(?:plik(?:u|ach|ow)|dokumen(?:cie|tu|tach|tow)|notat(?:ce|ki|kach|ek)|faktur\w*|umow(?:ie|y|ach)|arkusz(?:u|a|ach|y)|files?|documents?|notes?|invoices?|contracts?|spreadsheets?)\b", FlatText.Plain)] private static partial Regex Within();

    // A calendar of vaccinations, an app for meetings and ideas for one are not the user's days.
    private const string Event = @"(?:spotka(?:n|nia|nie|niu|niach|niami)|wizyt\w*|termin\w*|wydarzen\w*|meetings?|appointments?|events?)", Soon = @"(?:dzis\w*|jutr\w*|pojutrze|tym\s+tygodniu|ten\s+tydzien|przyszl\w+\s+tyg\w*|today|tomorrow|this\s+week|next\s+week)";
    [GeneratedRegex(@"\b(?:" + Mine + @"\s+" + W + "?(?:kalendarz\\w*|calendar|day|week|dzien|dnia|tydzien|tygodnia|schedule|agenda|" + Event + @")\b(?!\s+apps?\b)|(?:w|z)\s+kalendarz(?:u|a)\b(?!\s+(?:szczepien|ksiezyc\w*|rozgryw\w*|wydarzen|imprez|mecz\w*|majow\w*|juliansk\w*|gregorian\w*))|(?:in|on|from|check)\s+the\s+calendar\b|(?:mam|mamy)\s+(?!\w+c\b)" + W + "{0,3}?" + Event + @"|\b" + Event + @"\s+" + W + @"{0,2}?(?:mam|mamy)\b(?!\s+\w+c\b)|(?:do\s+)?i\s+have\s+(?!to\b)" + W + "{0,3}?" + Event + "|" + Event + @"\s+(?:do\s+)?i\s+have\b(?!\s+to\b)|"
        + Event + @"\s+(?:(?:na|w|z|for|of)\s+)?" + Soon + @"|(?:jutrzejsz\w+|dzisiejsz\w+|najblizsz\w+|nadchodzac\w+|today's|tomorrow's|upcoming)\s+" + Event + @"|plan\w*\s+(?:dnia|tygodnia)\s*(?:$|[,.?!]|na\s+(?:dzis|jutro|ten|przyszly)\b))", FlatText.Plain)] private static partial Regex Days();
    private const string Reminder = @"(?:przypomnie(?:n|nia|nie|niach)|reminders?)";
    [GeneratedRegex(@"\b(?:" + Mine + @"\s+" + W + "?(?:" + Reminder + @"|harmonogram\w*|schedule)|(?:wypisz|sprawdz|przejrzyj|podsumuj|policz|list|review|check|count|summari[sz]e)\s+" + Little + Reminder + @"\b(?!\s+apps?\b)|(?:mam|mamy|i\s+have)\s+" + W + "{0,2}?" + Reminder + "|" + Reminder + @"\s+(?:mam|(?:do\s+)?i\s+have)\b)", FlatText.Plain)] private static partial Regex Reminders();
    // "Compare the integrations of Slack and Teams" is about them.
    [GeneratedRegex(@"\b(?:(?:po|pod)laczon\w+\s+uslug\w*|uslug\w*\s+(?:po|pod)laczon\w*|" + Mine + @"\s+(?:integracj\w*|polaczon\w+\s+uslug\w*|connections?|integrations?)|connected\s+services?)\b", FlatText.Plain)] private static partial Regex Services();
}
