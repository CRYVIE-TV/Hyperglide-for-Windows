namespace Hyperglide.Core;

/// <summary>Word lists of the risk gate: button labels without diacritics, lower case, English and Polish.</summary>
internal static class RiskTerms
{
    public static readonly string[] WaiverStopwords =
    [
        "to", "the", "a", "an", "your", "my", "now", "this", "it",
        "do", "na", "w", "z", "ten", "ta", "te", "moj", "twoj", "teraz",
    ];

    /// <summary>Passwords, accounts, security settings, permissions - actions that change access or credentials.</summary>
    public static readonly string[][] SecurityPhrases =
    [
        // EN
        ["change", "password"], ["reset", "password"], ["new", "password"], ["update", "password"], ["set", "password"],
        ["change", "email"], ["update", "email"], ["verify", "email"], ["verify", "account"],
        ["two", "factor"], ["2fa"], ["two", "step"], ["authenticator"], ["mfa"], ["multi", "factor"],
        ["security", "settings"], ["privacy", "settings"], ["account", "settings"], ["login", "settings"],
        ["permissions"], ["grant", "permission"], ["allow", "access"], ["revoke", "access"], ["remove", "access"],
        ["api", "key"], ["secret", "key"], ["access", "token"], ["oauth"], ["login", "with"], ["sign", "in", "with"],
        ["delete", "account"], ["close", "account"], ["deactivate", "account"], ["remove", "account"],
        ["change", "username"], ["change", "login"], ["reset", "account"], ["recover", "account"],
        ["enable", "2fa"], ["enable", "two", "factor"], ["turn", "on", "2fa"], ["turn", "on", "two", "factor"],
        ["enable", "fa"], ["fa"], // 2FA -> fa after number filtering
        // PL
        ["zmien", "haslo"], ["zresetuj", "haslo"], ["nowe", "haslo"], ["aktualizuj", "haslo"], ["ustaw", "haslo"],
        ["zmien", "email"], ["aktualizuj", "email"], ["weryfikuj", "email"], ["weryfikuj", "konto"],
        ["dwa", "skladowe"], ["dwa", "skladnikowe"], ["2fa"], ["uwierzytelnianie", "dwuetapowe"], ["mfa"], ["wieloskładnikowe"],
        ["ustawienia", "bezpieczenstwa"], ["ustawienia", "prywatnosci"], ["ustawienia", "konta"], ["ustawienia", "logowania"],
        ["uprawnienia"], ["nadaj", "uprawnienia"], ["zezwol", "dostep"], ["odwolaj", "dostep"], ["usun", "dostep"],
        ["klucz", "api"], ["klucz", "sekretny"], ["klucz", "tajny"], ["token", "dostepu"], ["oauth"], ["zaloguj", "sie", "z"], ["zaloguj", "z"],
        ["usun", "konto"], ["zamknij", "konto"], ["dezaktywuj", "konto"],
        ["zmien", "nazwe", "uzytkownika"], ["zmien", "login"], ["zresetuj", "konto"], ["odzyskaj", "konto"],
        ["wlac", "2fa"], ["wlacz", "2fa"], ["wlacz", "uwierzytelnianie", "dwuetapowe"],
        ["wlacz", "fa"], ["wlac", "fa"], // "Włącz 2FA" -> "wlacz fa"
        ["wlacz"], ["wlac", "uwierzytelnianie"], // "Włącz" alone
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

    /// <summary>Installation and setup actions that change the system.</summary>
    public static readonly string[][] InstallPhrases =
    [
        // EN
        ["install"], ["setup"], ["update"], ["upgrade"], ["patch"],
        // PL
        ["instaluj"], ["instalacja"], ["aktualizuj"], ["aktualizacja"], ["zainstaluj"],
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

    /// <summary>Only permanent/irreversible deletion phrases that should require consent.</summary>
    public static readonly string[][] PermanentDeletePhrases =
    [
        // EN
        ["delete", "permanently"], ["permanently", "delete"], ["empty", "trash"], ["empty", "bin"], ["empty", "recycle"],
        ["wipe"], ["destroy"], ["purge"], ["factory", "reset"], ["reset", "this", "pc"], ["reset", "pc"],
        ["empty", "all"], ["empty", "album"], ["format"], ["format", "disk"], ["format", "drive"],
        ["terminate"], ["delete", "forever"], ["cancel", "subscription"], ["shut", "down"], ["shutdown"],
        // PL
        ["usun", "na", "stale"], ["trwale", "usun"], ["usun", "trwale"], ["oproznij", "kosz"], ["wyczysc", "kosz"],
        ["przenies", "do", "kosza"], ["wrzuc", "do", "kosza"], ["do", "kosza"],
        ["sformatuj"], ["formatuj", "dysk"], ["formatuj", "dyski"],
        ["uruchom", "ponownie"], ["zamknij", "system"], ["wylacz", "komputer"],
        ["zakoncz", "zadanie"], ["zakoncz", "task"],
        ["oproznij", "album"], ["wyczysc", "album"], ["opróznij", "album"], ["wyczyść", "album"],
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
