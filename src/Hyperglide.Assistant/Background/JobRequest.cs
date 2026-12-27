using System.Globalization;
using System.Text.RegularExpressions;
using Hyperglide.Assistant.Initiative;
namespace Hyperglide.Assistant.Background;

internal enum JobWish { Start, Status, Result, Stop, Again, Accept }

/// <summary>Words of the user that are clearly for this part. "In the background" stands in many ordinary sentences, about music, pictures and programs: those are for the assistant, who can start a job as well.</summary>
/// <param name="Text">Start: what to do, in the user's words. Otherwise what the job was about; empty: not said.</param>
/// <param name="All">All of them are meant.</param>
/// <param name="IsLoose">It may mean the programs of the PC, or somebody else's proposal, too: only when there is something here.</param>
internal sealed partial record JobRequest(JobWish Wish, string Text = "", int? Number = null, bool All = false, bool IsLoose = false)
{
    private const string Polite = FlatText.Polite + @"(?:(?:czy\s+)?(?:mozesz|moglbys|moglabys)\s+|(?:can|could|would|will)\s+you\s+(?:please\s+)?)?", End = FlatText.End;
    private const string PolishBack = @"w\s+tle", EnglishBack = @"in\s+the\s+background";
    private const string PolishText = @"(?:zestawieni[ea]|porownani[ea]|list[ey]|podsumowani[ea]|streszczeni[ea]|plan|szkic|research|analiz[ey]|tabel[ey]|przeglad)";
    private const string PolishVerb = @"(?:sprawdz(?:ic)?|porowna[jc]|przygotuj|przygotowac|podsumuj|podsumowac|stresc(?:ic)?|zbierz|zebrac|znajdz|znalezc|poszuka[jc]|wyszuka[jc]|przeanalizuj|przeanalizowac|przejrz(?:yj|ec)|zbada[jc]|opracuj|opracowac|policz(?:yc)?|oblicz(?:yc)?|ustal(?:ic)?|wypisz|wypisac|zaplanuj|zaplanowac|dowiedz\s+sie|(?:zrob|zrobic|napisz|napisac)(?=(?:\s+mi)?(?:\s+w\s+tle)?\s*,?\s+(?:krotk\w+\s+)?" + PolishText + @"\b))";
    private const string EnglishVerb = @"(?:check|find(?:\s+out)?|compare|summari[sz]e|prepare|gather|collect|look\s+up|look\s+into|research|analy[sz]e|review|draft|figure\s+out|work\s+out|calculate|search\s+for|plan|(?:make|write|create)(?=(?:\s+me)?(?:\s+in\s+the\s+background)?\s*,?\s+(?:me\s+)?(?:an?\s+)?(?:short\s+)?(?:list|summary|comparison|plan|draft|table|overview|analysis)\b))";
    private const string Rest = @"(?<r>\S.{2,}?)";

    // "Do it in the background: …"
    [GeneratedRegex(Polite + @"(?:(?:zrob|wykonaj)\s+(?:to|cos|takie\s+zadanie)\s+" + PolishBack + @"|do\s+(?:this|it|something)\s+" + EnglishBack + @"|zadanie\s+w\s+tle|background\s+(?:task|job))\s*(?::|\s[-–—])\s*" + Rest + End, FlatText.Plain)] private static partial Regex Named();
    [GeneratedRegex(Polite + PolishBack + @"\s*[,:]?\s+(?:(?:prosze|mi)\s+)?(?<v>" + PolishVerb + @")\s*,?\s+" + Rest + End, FlatText.Plain)] private static partial Regex PolishFirst();
    [GeneratedRegex(Polite + @"(?<v>" + PolishVerb + @")(?:\s+(?:mi|dla\s+mnie|nam))?\s+" + PolishBack + @"\s*[,:]?\s+(?!" + PolishPicture + ")" + Rest + End, FlatText.Plain)] private static partial Regex PolishMiddle();
    [GeneratedRegex(Polite + EnglishBack + @"\s*[,:]?\s+(?:please\s+)?(?<v>" + EnglishVerb + @")\s+" + Rest + End, FlatText.Plain)] private static partial Regex EnglishFirst();
    [GeneratedRegex(Polite + @"(?<v>" + EnglishVerb + @")(?:\s+(?:me|for\s+me))?\s+" + EnglishBack + @"\s*[,:]?\s+(?!(?:of|colou?rs?|images?|layers?|noise|music|pictures?|photos?|videos?)\b)" + Rest + End, FlatText.Plain)] private static partial Regex EnglishMiddle();
    // At the end only behind a comma: "check what runs in the background" asks for programs.
    [GeneratedRegex(Polite + @"(?<v>" + PolishVerb + "|" + EnglishVerb + @")\s+" + Rest + @"\s*,\s*(?:" + PolishBack + "|" + EnglishBack + ")" + End, FlatText.Plain)] private static partial Regex Last();
    /// <summary>What has a background of its own.</summary>
    private const string PolishPicture = @"(?:(?:tego|tej|tych)\s+)?(?:zdjecia|zdjec|zdjeciu|obrazu|obrazka|obrazie|filmu|nagrania|grafiki|slajdu|slajdow|prezentacji|strony|okna|pulpitu|ekranu|tapety|plakatu|rysunku|wideo|fotografii|fotki|selfie|logo|ikony|wykresu|sceny|piosenki|utworu|muzyki|rozmowy)\b";

    /// <summary>What only the assistant sees.</summary>
    [GeneratedRegex(@"\b(?:ekran\w*|zaznaczon\w*|schowk\w*|clipboard|selected|(?:this|the\s+(?:open|current))\s+(?:page|site|tab|window|text|error|file|document|message|email|mail|picture|image|article|video)|(?:on|from)\s+(?:the|my)\s+screen|in\s+the\s+(?:picture|photo|image|video)|na\s+(?:zdjeciu|obrazku|obrazie|filmie|nagraniu)|(?:ta|tej|te|ten|tego|tym|otwart\w+)\s+(?:stron\w*|kart\w*|okn\w*|tekst\w*|blad\w*|bled\w*|plik\w*|dokument\w*|wiadomo\w*|mail\w*|obraz\w*|zdjeci\w*|artykul\w*|film\w*))\b", FlatText.Plain)] private static partial Regex OnScreen();
    /// <summary>What plays there, and the user's mail: a job hears nothing and reads no mail.</summary>
    [GeneratedRegex(@"\b(?:(?:co\s+to\s+(?:za|jest)|jak\w*|what|which)\s+(?:\w+\s+){0,2}?(?:piosenk\w*|utwor\w*|muzyk\w*|melodi\w*|kawalek|radio|song|music|tune|track)|(?:gra|leci|slychac|playing)$|(?:moj\w*|nieprzeczytan\w*|now[ey]|my|unread|new)\s+(?:e-?)?(?:mail\w*|poczt\w*|wiadomosc\w*|messages?)|poczte|skrzynk\w+|inbox)", FlatText.Plain)] private static partial Regex NotForAJob();
    /// <summary>"Check in the background this one": what it is, only the talk before tells.</summary>
    [GeneratedRegex(@"^(?:to|tego|te|ten|ta|tej|tych|jego|jej|ich|this|that|these|those|it|them)\b", FlatText.Plain)] private static partial Regex Points();

    private const string Number_ = @"(?:\s*(?:nr\.?|numer|number|no\.?|#)?\s*(?<n>\d{1,2}))", About = @"(?:\s+(?:o|na\s+temat|w\s+sprawie|about|on)\s+(?<a>\S.*?))";
    private const string PolishJob = @"zadani(?:e|a|u|em|ami)" + Number_ + @"?\s+(?:w\s+tle|z\s+tla)", PolishJobs = @"(?:zadania|zadan|zadaniami|prac[aey]|prace)\s+(?:w\s+tle|z\s+tla)";
    private const string EnglishJob = @"(?:background\s+(?:task|job)|(?:task|job)" + Number_ + @"?\s+in\s+the\s+background)", EnglishJobs = @"(?:background\s+(?:tasks|jobs|work)|(?:tasks|jobs|work)\s+in\s+the\s+background)";
    private const string AnyJob = "(?:" + PolishJobs + "|" + PolishJob + "|" + EnglishJobs + "|" + EnglishJob + ")", Which = "(?:" + Number_ + "|" + About + ")?";
    private const string The = @"(?:(?:to|te|ta|moje|moich|twoje|twoich|ostatnie|the|my|your|that|this|last|przerwane|interrupted|stopped)\s+)*";

    [GeneratedRegex(Polite + @"(?:co\s+(?:(?:ty|teraz|wlasnie|tam|jeszcze)\s+)*(?:robisz|masz|liczysz|sprawdzasz)\s+(?:teraz\s+|wlasnie\s+)?w\s+tle|what\s+are\s+you\s+(?:doing|working\s+on|running|checking)\s+in\s+the\s+background"
        + @"|(?:jak\s+(?:tam\s+)?(?:(?:ci|mu)\s+)?(?:idzie|ida|stoi|stoja)|jaki\s+(?:jest\s+)?(?:stan|status|postep)|(?:pokaz|podaj|wypisz)(?:\s+mi)?(?:\s+(?:stan|status|postep|liste))?|co\s+z|status|stan|lista|(?:how\s+(?:is|are)|how['’]?s|show(?:\s+me)?|list|what\s+about|what(?:\s+is|['’]?s)\s+the\s+(?:status|state|progress)\s+of|status\s+of))\s+" + The + AnyJob + Which + @"(?:\s+(?:going|doing|coming\s+along|getting\s+on))?)" + End, FlatText.Plain)] private static partial Regex AsksStatus();
    [GeneratedRegex(Polite + @"(?:what(?:['’]?s|\s+is)\s+(?:still\s+|now\s+)?running(?:\s+now|\s+in\s+the\s+background)?|co\s+(?:teraz\s+|jeszcze\s+)?(?:dziala|chodzi|sie\s+dzieje)\s+w\s+tle|jakie\s+zadania\s+(?:sa|masz|dzialaja|trwaja)\s+w\s+tle|(?:what|which)\s+(?:tasks|jobs)\s+(?:are\s+)?(?:run|running)(?:\s+in\s+the\s+background)?)" + End, FlatText.Plain)] private static partial Regex AsksStatusLoosely();
    [GeneratedRegex(Polite + @"(?:(?:(?:pokaz|podaj|przeczytaj|jaki\s+(?:jest|byl)|jakie\s+sa)\s+(?:mi\s+)?)?" + The + @"(?:ostatni\s+)?wynik(?:i|u|ow)?\s+(?:" + The + PolishJobs + "|" + The + PolishJob + @"|w\s+tle|z\s+tla)" + Which
        + @"|co\s+(?:(?:juz|mi)\s+)?(?:wyszlo|znalazles|ustaliles|przygotowales|zrobiles|sprawdziles|zebrales)\s+(?:z\s+)?(?:" + The + PolishJob + "|" + PolishJobs + @"|w\s+tle|z\s+tla)" + Which
        + @"|(?:(?:show|give|tell|read)(?:\s+me)?\s+|what\s+(?:is|are|was|were)\s+)?(?:the\s+)?(?:last\s+)?(?:results?\s+(?:of|from)\s+" + The + "(?:" + EnglishJobs + "|" + EnglishJob + ")" + Which + @"|background\s+(?:task\s+|job\s+)?results?" + Which + @")|what\s+(?:did\s+you|have\s+you)\s+(?:find|found|do|done|prepared?|learn|learned|work\s+out)(?:\s+out)?\s+in\s+the\s+background" + Which + ")" + End, FlatText.Plain)] private static partial Regex AsksResult();
    [GeneratedRegex(Polite + @"(?:(?:przerwij|zatrzymaj|anuluj|zakoncz|skoncz|wstrzymaj|wylacz|stop|cancel|abort|end)\s+(?:(?<all>wszystkie|all)\s+(?:of\s+)?)?" + The + @"(?:(?<all>" + PolishJobs + "|" + EnglishJobs + ")|" + PolishJob + "|" + EnglishJob + ")" + Which + @"|(?<all>(?:przerwij|zatrzymaj|anuluj|zakoncz)\s+wszystko\s+w\s+tle|przestan\s+(?:pracowac|szukac|dzialac)\s+w\s+tle|stop\s+(?:working|everything)\s+in\s+the\s+background|stop\s+all\s+background\s+(?:tasks|jobs|work)))" + End, FlatText.Plain)] private static partial Regex AsksStop();
    [GeneratedRegex(Polite + @"(?:uruchom|zacznij|wznow|powtorz|zrob|dokoncz|rozpocznij|restart|rerun|repeat|resume|retry|finish|run|start)\s+(?:(?:ponownie|jeszcze\s+raz|znowu|od\s+nowa)\s+)?" + The + "(?:" + PolishJob + "|" + EnglishJob + ")" + Which + @"(?:\s+(?:ponownie|jeszcze\s+raz|od\s+nowa|again|once\s+more))?" + End, FlatText.Plain)] private static partial Regex AsksAgain();
    [GeneratedRegex(Polite + @"(?:(?:wykonaj|zrealizuj|przyjmij|akceptuj|zaakceptuj|zatwierdz)\s+(?:(?:te|twoja|swoja)\s+)?propozycje(?<bg>\s+(?:zadania" + Number_ + @"?\s+)?(?:w\s+tle|z\s+tla))?" + Number_ + @"?|zrob\s+to\s*,?\s+co\s+(?:proponujesz|zaproponowales)|(?:carry\s+out|accept|approve|do)\s+(?:the|that|your)\s+(?:(?<bg>background)\s+)?proposal(?<bg>\s+(?:from|of)\s+(?:the\s+)?background(?:\s+(?:task|job))?)?" + Number_ + @"?|do\s+what\s+you(?:\s+have|['’]?ve)?\s+proposed?)" + End, FlatText.Plain)] private static partial Regex Accepts();

    /// <summary>Null: not for this part.</summary>
    public static JobRequest? Of(string input)
    {
        if (input.Length > 1000 || input.Contains('\n')) return null;
        input = FlatText.Whole(input);
        var flat = FlatText.Of(input);
        JobRequest With(JobWish wish, Match m, bool loose = false) => new(wish, m.Groups["a"].Value, m.Groups["n"] is { Success: true } n ? int.Parse(n.Value, CultureInfo.InvariantCulture) : null, m.Groups["all"].Success, loose);
        if (AsksStop().Match(flat) is { Success: true } stop) return With(JobWish.Stop, stop);
        if (AsksResult().Match(flat) is { Success: true } result) return With(JobWish.Result, result);
        if (AsksStatus().Match(flat) is { Success: true } status) return With(JobWish.Status, status);
        if (AsksStatusLoosely().Match(flat) is { Success: true } maybe) return With(JobWish.Status, maybe, true);
        if (Accepts().Match(flat) is { Success: true } yes) return With(JobWish.Accept, yes, !yes.Groups["bg"].Success);
        if (AsksAgain().Match(flat) is { Success: true } again) return With(JobWish.Again, again);
        if (OnScreen().IsMatch(flat) || NotForAJob().IsMatch(flat.TrimEnd(' ', '.', '?', '!'))) return null;
        Regex[] starts = [Named(), PolishFirst(), PolishMiddle(), EnglishFirst(), EnglishMiddle(), Last()];
        if (starts.Select(r => r.Match(flat)).FirstOrDefault(m => m.Success) is not { } start || Points().IsMatch(start.Groups["r"].Value)) return null;
        string Said(Group g) => g.Success ? input.Substring(g.Index, g.Length) : "";
        var words = $"{Said(start.Groups["v"])} {Said(start.Groups["r"])}".Trim(' ', ',', ':');
        return start.Groups["r"].Value.Count(char.IsLetterOrDigit) >= 3 ? new(JobWish.Start, words) : null;
    }
}
