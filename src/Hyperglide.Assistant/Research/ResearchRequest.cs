using System.Text.RegularExpressions;
namespace Hyperglide.Assistant.Research;

internal enum ResearchWish { Ask, Sources, Found, Stop }

/// <summary>Words of the user that are clearly for this part. Whatever may mean the screen, their files or their mail isn't: the assistant can search the web by itself, but this part can't see the PC.</summary>
internal sealed partial record ResearchRequest(ResearchWish Wish, string Text = "")
{
    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Polite = @"^\s*(?:(?:(?:hej|hey|ok|okay|okej)\s+)?jarvis\s*[,.!:]?\s*)?(?:(?:prosz[eę]|please)\s*,?\s*)?(?:(?:czy\s+)?(?:mo[zż]esz|m[oó]g[lł]by[sś]|mog[lł]aby[sś])\s+|(?:can|could|would|will)\s+you\s+)?(?:(?:prosz[eę]|please)\s*,?\s*)?", End = @"\s*(?:,?\s*(?:prosz[eę]|please))?\s*[.!?]*\s*$";
    private const string Me = @"(?:\s+(?:mi|dla\s+mnie|me|for\s+me))?";
    private const string Net = @"(?:(?:w|na)\s+(?:internecie|necie)|w\s+sieci(?!\s+(?:firmow|lokaln|domow|wi|lan|neuron))|online|on\s+the\s+(?:internet|web|net)|on\s+line)";
    private const string Seek = @"(?:sprawd[zź](?:i[cć])?|poszuka[jcć]|wyszuka[jcć]|szukaj|znajd[zź]|znale[zź][cć]|poszpera[jcć]|poczyta[jcć])";

    // The internet is named: these are meant for nobody else.
    [GeneratedRegex(Polite + "(?:" + Seek + "|zobacz|przeszukaj)" + Me + @"\s+" + Net + @"\s*[,:]?\s+(?<q>.+?)" + End, Loose)] private static partial Regex OnNetPolish();
    [GeneratedRegex(Polite + Seek + Me + @"\s+(?<q>.+?)\s+" + Net + End, Loose)] private static partial Regex NetLastPolish();
    [GeneratedRegex(Polite + @"(?:(?:look|search|check)(?:\s+" + Net + @"|\s+the\s+(?:internet|web|net)(?=\s*[,:]?\s+(?:for|about|whether|if|how|what|when|where|who|why|which)\b))|przeszukaj\s+(?:internet|sie[cć]))\s*[,:]?\s+(?:for\s+|about\s+|pod\s+k[aą]tem\s+)?(?<q>.+?)" + End, Loose)] private static partial Regex OnNetEnglish();
    [GeneratedRegex(Polite + @"(?:look\s+(?:up|for)|search\s+for|find(?:\s+out)?|check|research)" + Me + @"\s+(?<q>.+?)\s+" + Net + End, Loose)] private static partial Regex NetLastEnglish();
    // These may be about the PC as well.
    [GeneratedRegex(Polite + "(?:" + Seek + @"|zbierz|zebra[cć])" + Me + @"\s+(?:jakie[sś]\s+|jakich[sś]\s+|troch[eę]\s+|wi[eę]cej\s+)?informacj[ie]\s+(?:o|na\s+temat|dotycz[aą]c(?:ych|e))\s+(?<q>.+?)" + End, Loose)] private static partial Regex AboutPolish();
    [GeneratedRegex(Polite + @"(?:dowiedz(?:ie[cć])?\s+si[eę]\s*,?\s+(?:czego[sś]\s+o\s+)?|(?:zr[oó]b|przeprowad[zź])\s+(?:ma[lł]y\s+)?research\s+(?:o|na\s+temat|w\s+sprawie)\s+|zbadaj\s+temat\s+)(?<q>.+?)" + End, Loose)] private static partial Regex LearnPolish();
    [GeneratedRegex(Polite + @"(?:look\s+up\s+(?!at\b|from\b|to\b|and\b|here\b|there\b)|find\s+out\s+|(?:find|look\s+for|search\s+for|gather)" + Me + @"\s+(?:some\s+|more\s+)?(?:information|info|facts)\s+(?:about|on)\s+|do\s+(?:some\s+|a\s+little\s+)?research\s+(?:on|about|into)\s+|research\s+(?!(?:papers?|notes?|folder|is|was|are|were|has|have|had|shows?|showed|says?|suggests?|proves?|team|group|department|projects?|cent(?:er|re)|institute|assistant|grant|on|into|and|or)\b))(?<q>.+?)" + End, Loose)] private static partial Regex LearnEnglish();
    [GeneratedRegex(Polite + @"look\s+(?<q>(?!(?:it|this|that|them|what|who|how|where|when|i|you|we|he|she|they|at|here|there)\b)\S+(?:\s+\S+){0,5}?)\s+up" + End, Loose)] private static partial Regex LookSomethingUp();

    /// <summary>More than reading is wanted, or a browser to look at.</summary>
    [GeneratedRegex(@"\b(?:i|a|oraz|potem|nast[eę]pnie|and|then)\s+(?:potem\s+|nast[eę]pnie\s+|then\s+)?(?:mi\s+)?(?:otw[oó]rz|w[lł][aą]cz|wy[sś]lij|zapisz|pobierz|[sś]ci[aą]gnij|kup|zam[oó]w|zarezerwuj|wklej|wpisz|zr[oó]b|poka[zż]|napisz|zainstaluj|odtw[oó]rz|dodaj|utw[oó]rz|przygotuj|ustaw|zmie[nń]|open|send|save|download|buy|order|book|paste|type|write|install|play|show|put|make|add|create|set|change|email|e-mail|mail|tell|text|przypomnij|zadzwo[nń]|wydrukuj|skopiuj|powiedz|przeczytaj|remind|call|print|copy)\b|\b(?:w\s+przegl[aą]darce|w\s+google|w\s+chrome|w\s+edge|na\s+youtube|in\s+(?:the\s+|my\s+)?browser|in\s+chrome|in\s+edge|on\s+google|on\s+youtube)\b", Loose)] private static partial Regex WantsMore();
    /// <summary>Things this part can't see.</summary>
    [GeneratedRegex(@"\b(?:ekran\w*|zaznaczon\w*|schowk\w*|(?:this|the\s+(?:open|current|selected))\s+(?:page|site|tab|window|text|error|file|document|message|email|mail|picture|image)|(?:on|from)\s+(?:the|my)\s+screen|selected|clipboard|(?:ta|tej|t[eę]|ten|tego|tym|otwart\w+)\s+(?:stron\w*|kart\w*|okn\w*|tekst\w*|b[lł][aą]d\w*|b[lł][eę]d\w*|plik\w*|dokument\w*|wiadomo\w*|mail\w*|obraz\w*|zdj[eę]ci\w*))\b", Loose)] private static partial Regex OnScreen();
    /// <summary>Without a word of the internet: things of the user or of this PC, and what only the talk before explains.</summary>
    [GeneratedRegex(@"\b(?:aplikacj\w*|program(?:ie|u)|plik\w*|folder\w*|katalog\w*|dysk\w*|pulpi\w*|komputer\w*|systemie|okn\w*|(?:e-?)?mail\w*|poczt\w*|poczcie|skrzyn\w*|kalendarz\w*|notat\w*|dokumen\w*|zdj[eę]\w*|faktur\w*|kontak(?:t[oó]w|tach)|wiadomo[sś]ci(?:ach)?|rozmow\w*|czaci\w*|ustawie\w*|excel\w*|word(?:zie|a)|outlook\w*|slack\w*|m[oó]j|moj\w+|mnie|nasz\w*|on|ona|oni|jego|jej|ich|to|ten|ta|t[eę]|tego|tej|tym|tam|tu|tutaj"
        + @"|apps?|files?|folders?|disks?|drives?|desktop|pc|computer|laptop|windows?\s+settings|inbox|e-?mails?|calendar|notes?|documents?|photos?|invoices?|contacts?|messages?|chats?|settings|excel|outlook|my|mine|our|me|i|it|its|this|that|these|those|here|there|his|her|their|he|she|they|him|them)\b", Loose)] private static partial Regex OfThisPc();
    /// <summary>Also with the internet named: their own accounts and orders need their browser, and whether somebody is "online" is no question to a search.</summary>
    [GeneratedRegex(@"\b(?:m[oó]j|moja|moj[aą]|moje|mojej|mojego|mojemu|moim|moimi|moich|moi|nasz\w*|mam|mia[lł][ae]m|my|mine|our|me)\b|^(?:status|banking|connection|speed|settings)\b", Loose)] private static partial Regex OfTheUser();
    [GeneratedRegex(@"\b(?:jest|s[aą]|jestem|is|are|am|be|status)\s+(?:teraz\s+|now\s+)?online\W*$", Loose)] private static partial Regex Presence();
    /// <summary>What happens around the user, and questions that only the talk before explains.</summary>
    [GeneratedRegex(@"\b(?:spotka\w+|wizyt\w*|zam[oó]wieni\w*|paczk\w*|przesy[lł]k\w*|rachun\w*|przelew\w*|kont(?:o|a|em|ach)|drukar\w*|d[zź]wi[eę]k\w*|wi-?fi|bluetooth|bateri\w*|procesor\w*|pami[eę][cć]|pami[eę]ci|gra|leci|dzwoni\w*|puka\w*|meetings?|appointments?|orders?|parcels?|packages?|accounts?|bills?|printer|sound|battery|memory|playing|running|called|calling|door)\b"
        + @"|^(?:(?:some\s+|a\s+(?:bit|little)\s+)?more|wi[eę]cej|czego[sś](?:\s+wi[eę]cej)?|something|everything|wszystk\w+|why|how|who|what|when|where|dlaczego|czemu|kto|kiedy|gdzie|jak|co|what(?:\s+has)?\s+(?:happened|went\s+wrong)|what(?:['’]?s|\s+is)\s+(?:wrong|happening|going\s+on|up|new)|co\s+(?:si[eę]\s+)?(?:sta[lł]o|dzieje|posz[lł]o\s+[zź]le|nowego|jest\s+nie\s+tak)(?:\s+si[eę])?)$", Loose)] private static partial Regex Around();
    [GeneratedRegex(@"\b(?:to|tego|tym|tej|ten|ta|t[eę]|nim|niej|jego|jej|ich|it|its|this|that|them|these|those|his|her|their)\b", Loose)] private static partial Regex Points();

    [GeneratedRegex(Polite + @"(?:(?:poka[zż]|podaj|wypisz|jakie\s+(?:s[aą]|masz|by[lł]y))" + Me + @"\s+(?:swoje\s+|te\s+)?[zź]r[oó]d[lł]a|(?:(?:show|give|tell)(?:\s+me)?|list|what\s+(?:are|were))\s+(?:the\s+|your\s+)?sources)" + End, Loose)] private static partial Regex AsksSources();
    [GeneratedRegex(Polite + @"(?:co\s+(?:ju[zż]\s+)?znalaz[lł]e[sś](?:\s+" + Net + @")?(?:\s*,?\s+(?:o|na\s+temat|w\s+sprawie)\s+(?<q>.+?))?|what\s+(?:did\s+you|have\s+you)\s+(?:find|found)(?:\s+out)?(?:\s+" + Net + @")?(?:\s+(?:about|on)\s+(?<q>.+?))?)" + End, Loose)] private static partial Regex AsksFound();
    [GeneratedRegex(Polite + @"(?:(?:przerwij|zatrzymaj|sko[nń]cz|zako[nń]cz|anuluj|przesta[nń])\s+(?:szuka[cć]|szukanie|wyszukiwanie|poszukiwania|research)(?:\s+(?:informacji|" + Net + @"))?|(?:stop|cancel|abort|end)\s+(?:the\s+|your\s+|that\s+)?(?:research(?:ing)?|web\s+search|searching(?:\s+" + Net + ")?|looking\\s+(?:it|that)\\s+up))" + End, Loose)] private static partial Regex AsksStop();

    /// <summary>Null: not for this part.</summary>
    public static ResearchRequest? Of(string input)
    {
        if (input.Length > 500 || input.Contains('\n')) return null;
        if (AsksStop().IsMatch(input)) return new(ResearchWish.Stop);
        if (AsksSources().IsMatch(input)) return new(ResearchWish.Sources);
        if (AsksFound().Match(input) is { Success: true } found) return new(ResearchWish.Found, found.Groups["q"].Value.Trim());
        if (WantsMore().IsMatch(input) || OnScreen().IsMatch(input) || Presence().IsMatch(input)) return null;
        Regex[] named = [OnNetPolish(), NetLastPolish(), OnNetEnglish(), NetLastEnglish()], other = [AboutPolish(), LearnPolish(), LearnEnglish(), LookSomethingUp()];
        if (named.Select(r => Question(r.Match(input))).FirstOrDefault(q => q is not null) is { } clear)
            // "Check that online": what "that" is, only the assistant knows.
            return OfTheUser().IsMatch(clear) || Points().IsMatch(clear) && clear.Split(' ').Length <= 4 ? null : new(ResearchWish.Ask, clear);
        return other.Select(r => Question(r.Match(input))).FirstOrDefault(q => q is not null) is { } q && !OfThisPc().IsMatch(q) && !OfTheUser().IsMatch(q) && !Around().IsMatch(q) ? new(ResearchWish.Ask, q) : null;
    }
    private static string? Question(Match m)
    {
        if (!m.Success) return null;
        var q = m.Groups["q"].Value.Trim(' ', ',', ':', '"', '„', '”', '“');
        return q.Count(char.IsLetterOrDigit) >= 3 ? q : null;
    }
}
