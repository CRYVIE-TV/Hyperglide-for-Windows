namespace Hyperglide.Core;

/// <summary>Word lists of the risk gate: button labels without diacritics, lower case, English and Polish.</summary>
internal static class RiskTerms
{
    public static readonly string[] WaiverStopwords =
    [
        "to", "the", "a", "an", "your", "my", "now", "this", "it",
        "do", "na", "w", "z", "ten", "ta", "te", "moj", "twoj", "teraz",
    ];

    public static readonly string[] ConfirmLabels =
    [
        // EN
        "ok", "yes", "continue", "confirm", "proceed", "agree", "allow", "i understand",
        // PL
        "tak", "kontynuuj", "potwierdz", "potwierdzam", "zatwierdz", "przejdz dalej",
        "zgadzam sie", "akceptuje", "zezwol", "zrozumialem", "rozumiem", "dalej",
    ];

    public static readonly string[] WarningPhrases =
    [
        // EN
        "delete", "erase", "permanently", "cannot be undone", "can't be undone", "can not be undone",
        "remove", "discard", "overwrite", "replace the existing", "replace it", "will be lost",
        "send", "purchase", "pay", "publish", "submit", "charge", "transfer", "order",
        "empty the trash", "recycle bin", "replace the file", "replace the files", "unsaved changes will", "permanently erase", "uninstall", "factory reset", "sign out", "log out", "irreversible",
        // PL (diacritic-folded)
        "usun", "usunac", "usuniete", "usunieta", "usuniecie", "wymaz", "wymazane", "skasuj", "skasowane",
        "na stale", "nieodwracalnie", "nieodwracalne", "nie mozna cofnac", "nie bedzie mozna cofnac",
        "nie da sie cofnac", "zostana utracone", "zostanie utracone", "nadpisz", "nadpisac",
        "zastap", "zastapic", "juz istnieje", "wyslac", "wyslij", "zostanie wyslana", "zostanie wyslany",
        "zostanie wyslane", "opublikowac", "opublikuj", "zostanie opublikowany", "zostanie opublikowana",
        "zostanie opublikowane", "kup", "kupic", "zaplac", "zaplacic", "oplac", "oplacic",
        "obciazy", "obciazenie", "kwota", "platnosc", "przelew", "oproznic kosz", "oproznij kosz",
        "odinstalowac", "odinstaluj", "ustawienia fabryczne", "wylogowac", "wyloguj",
        "kosza", "trwale", "sformatowac", "sformatuj", "formatowanie", "zamien plik", "zamienic", "utracisz", "stracisz",
    ];

    public static readonly string[] ConfirmWords =
    [
        "yes", "ok", "continue", "confirm", "proceed",
        "tak", "kontynuuj", "potwierdz", "zatwierdz", "zezwol", "dalej",
    ];

    public static readonly string[] CommittingVerbs =
    [
        // EN
        "delete", "erase", "remove", "discard", "replace", "overwrite", "empty", "uninstall",
        "send", "pay", "purchase", "publish", "transfer", "submit", "order", "recycle",
        // PL
        "usun", "usunac", "skasuj", "wymaz", "odrzuc", "zastap", "nadpisz", "oproznij",
        "wyczysc", "odinstaluj", "wyslij", "zaplac", "kup", "opublikuj", "przelej", "wyloguj",
        "zresetuj", "zamow", "zamien", "sformatuj", "trwale",
    ];

    public static readonly string[][] SendPhrases =
    [
        // EN
        ["send"], ["submit"], ["reply"], ["forward"],
        // PL
        ["wyslij"], ["wyslac"], ["przeslij"], ["przeslac"], ["nadaj"],
        ["odpowiedz"], ["odpisz"], ["przeslij", "dalej"], ["przekaz", "dalej"],
    ];

    public static readonly string[][] PublishPhrases =
    [
        // EN
        ["post"], ["publish"], ["tweet"], ["repost"], ["retweet"],
        ["share", "now"], ["share", "post"], ["share", "publicly"],
        // PL
        ["opublikuj"], ["opublikowac"], ["publikuj"], ["publikowac"],
        ["zamiesc"], ["zamiescic"], ["dodaj", "post"], ["wstaw", "post"],
        ["dodaj", "komentarz"], ["opublikuj", "post"],
        ["udostepnij", "teraz"], ["udostepnij", "post"], ["udostepnij", "publicznie"],
    ];

    public static readonly string[][] PaymentPhrases =
    [
        // EN
        ["buy"], ["purchase"], ["pay"], ["place", "order"], ["place", "your", "order"], ["order", "now"],
        ["checkout"], ["check", "out"], ["proceed", "to", "checkout"], ["transfer"],
        ["finalize", "order"], ["finalize", "purchase"], ["finalize", "payment"], ["finalise", "order"], ["finalise", "purchase"], ["finalise", "payment"],
        ["complete", "purchase"], ["complete", "order"], ["confirm", "order"], ["confirm", "payment"],
        ["confirm", "purchase"], ["submit", "order"], ["submit", "payment"], ["authorize", "payment"],
        ["authorise", "payment"], ["send", "payment"], ["send", "money"], ["subscribe"], ["donate"],
        ["book", "now"], ["start", "subscription"], ["start", "my", "subscription"], ["start", "your", "subscription"],
        ["continue", "to", "payment"], ["proceed", "to", "payment"], ["continue", "to", "pay"], ["proceed", "to", "pay"],
        // PL
        ["kup"], ["kupic"], ["kupuje"], ["kupuj"], ["zaplac"], ["zaplacic"], ["place"], ["plac"],
        ["oplac"], ["oplacic"], ["zamow"], ["zamowic"], ["zamawiam"], ["zloz", "zamowienie"],
        ["zakoncz", "zakup"], ["dokoncz", "zakup"], ["sfinalizuj"], ["finalizuj"], ["zrealizuj", "zamowienie"],
        ["przejdz", "do", "kasy"], ["do", "kasy"], ["przejdz", "do", "platnosci"],
        ["przelej"], ["przelac"], ["wykonaj", "przelew"], ["zrob", "przelew"],
        ["wyslij", "przelew"], ["wyslij", "pieniadze"], ["autoryzuj", "platnosc"],
        ["potwierdz", "platnosc"], ["potwierdz", "zamowienie"], ["potwierdz", "zakup"],
        ["potwierdz", "przelew"], ["potwierdz", "i", "zaplac"], ["potwierdz", "i", "zloz"],
        ["zatwierdz", "platnosc"], ["zatwierdz", "zamowienie"], ["zatwierdz", "zakup"],
        ["zatwierdz", "przelew"], ["zatwierdz", "i", "zaplac"],
        ["subskrybuj"], ["wykup"], ["wykupic"], ["wesprzyj"], ["wplac"], ["wplacic"],
        ["zrealizuj", "platnosc"], ["dokonaj", "platnosci"], ["zamawiam", "i", "place"], ["kupuje", "i", "place"],
        ["rezerwuje"], ["rezerwuj", "teraz"], ["zarezerwuj", "teraz"], ["rozpocznij", "subskrypcje"],
    ];

    /// <summary>What costs money wherever it stands in the label: "Agree and pay", "Zamówienie z obowiązkiem zapłaty".</summary>
    public static readonly string[][] PaymentParts =
    [
        ["and", "pay"], ["and", "buy"], ["and", "purchase"], ["and", "subscribe"], ["and", "donate"],
        ["i", "place"], ["i", "zaplac"], ["i", "zaplacic"], ["i", "oplac"], ["i", "kup"], ["i", "kupuje"], ["i", "zamow"], ["i", "zamawiam"],
        ["oraz", "place"], ["oraz", "zaplac"], ["obowiazkiem", "zaplaty"],
    ];

    /// <summary>Windows warned about a program and it is started all the same.</summary>
    public static readonly string[][] RunPhrases =
    [
        ["run", "anyway"], ["uruchom", "mimo", "to"],
    ];

    public static readonly string[][] DeletePhrases =
    [
        // EN
        ["delete"], ["remove"], ["erase"], ["discard"], ["empty", "trash"], ["empty", "bin"],
        ["move", "to", "trash"], ["move", "to", "bin"], ["uninstall"], ["sign", "out"], ["log", "out"],
        ["wipe"], ["destroy"], ["purge"], ["permanently", "delete"], ["factory", "reset"],
        ["clear", "all"], ["cancel", "subscription"], ["revoke"], ["terminate"],
        ["empty", "recycle"], ["move", "to", "recycle"], ["recycle"], ["reset", "this", "pc"], ["reset", "pc"],
        ["empty", "all"], ["empty", "album"], ["empty", "now"], ["log", "off"], ["sign", "off"], ["shut", "down"], ["restart"], ["end", "task"], ["don", "t", "save"], ["close", "without", "saving"],
        // PL
        ["usun"], ["usunac"], ["skasuj"], ["skasowac"], ["wykasuj"], ["wymaz"], ["wyczysc"],
        ["odrzuc"], ["odrzucic"], ["porzuc"], ["oproznij"], ["wyczysc", "kosz"],
        ["przenies", "do", "kosza"], ["wrzuc", "do", "kosza"], ["do", "kosza"],
        ["odinstaluj"], ["odinstalowac"], ["wyloguj"], ["wylogowac"],
        ["zresetuj"], ["przywroc", "ustawienia", "fabryczne"], ["dezaktywuj", "konto"],
        ["anuluj", "subskrypcje"], ["uniewaznij"], ["usun", "na", "stale"], ["nadpisz"],
        ["usun", "trwale"], ["trwale", "usun"], ["sformatuj"], ["resetuj", "ten", "komputer"], ["zakoncz", "zadanie"],
        ["zamknij", "system"], ["wylacz", "komputer"], ["uruchom", "ponownie"], ["nie", "zapisuj"], ["zamknij", "bez", "zapisywania"],
    ];

    public static readonly string[][] BackOutPhrases =
    [
        // EN
        ["cancel"], ["no"], ["not", "now"], ["close"], ["back"], ["go", "back"], ["dismiss"], ["keep"],
        ["don", "t"], ["do", "not"],
        // PL
        ["anuluj"], ["nie"], ["nie", "teraz"], ["zamknij"], ["wstecz"], ["wroc"], ["pomin"],
        ["zachowaj"], ["zostaw"], ["przestan"], ["rezygnuj"],
    ];

}
