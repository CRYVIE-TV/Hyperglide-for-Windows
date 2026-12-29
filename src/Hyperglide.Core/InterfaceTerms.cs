namespace Hyperglide.Core;

/// <summary>The words interfaces are made of, English and Polish, without diacritics. Only names made of these alone are ever written down:
/// whatever else a button says could be somebody's name, a file or a message.</summary>
internal static partial class InterfaceTerms
{
    private static readonly HashSet<string> Words = new((
        "a an the and or of for to in on at by with from as all any this your my me it is not no more less other others new add open close save edit view show hide find search " +
        "go back forward next previous up down left right top bottom home end start stop begin finish done cancel ok yes apply reset retry refresh reload restart undo redo " +
        "cut copy paste select clear copied delete remove rename move duplicate create insert replace print share send reply post publish upload download downloads import export " +
        "file files folder folders document documents page pages tab tabs window windows screen menu menus tool tools toolbar bar panel pane sidebar ribbon group groups list lists grid " +
        "table tables column columns row rows cell sheet slide slides image images picture pictures photo photos video videos audio sound music media camera microphone speaker headphones " +
        "text font size color colour colors style styles theme themes dark light bold italic underline format layout design draw shape shapes chart charts link links comment comments note notes " +
        "option options setting settings preference preferences properties property advanced general basic custom customize default details detail about help support feedback info information " +
        "account accounts profile profiles user users people member members contact contacts team teams channel channels chat chats message messages mail email inbox outbox sent draft drafts spam junk trash bin archive archived " +
        "notification notifications alert alerts calendar event events task tasks reminder reminders meeting meetings call calls schedule status activity history recent recently favorites favourites favorite bookmarks bookmark " +
        "library collection collections playlist playlists album albums artist artists play pause record recording volume mute unmute fullscreen full zoom fit rotate crop filter filters sort order by date name type kind " +
        "privacy security password passwords permission permissions language languages region keyboard mouse display network internet wifi bluetooth device devices printer printers storage battery power system update updates version install uninstall " +
        "extension extensions plugin plugins app apps application applications store cart basket checkout product products category categories price brand " +
        "sign log login logout in out switch turn enable disable enabled disabled pin unpin lock unlock expand collapse minimize maximize restore resize split merge run debug build terminal console source code preview " +
        "navigation address location path manage manager control controls center dashboard overview report reports statistics analytics summary project projects workspace workspaces " +
        "actions action command commands palette quick access main additional see look explore discover browse learn read write unread flag label labels tag tags rules rule template templates " +
        "day week month year today tomorrow yesterday time date now later always never once automatic automatically manual change changes choose pick set value values number " +
        // PL
        "i oraz lub albo z ze w we na do od dla po za o nad pod przez bez nie tak u wiecej mniej inne inny inna nowy nowa nowe nowego dodaj otworz zamknij zapisz edytuj edycja widok pokaz ukryj znajdz szukaj wyszukaj wyszukiwanie " +
        "przejdz wstecz wroc dalej nastepny nastepna nastepne poprzedni poprzednia poprzednie gora dol lewo prawo poczatek koniec start zakoncz gotowe anuluj zastosuj resetuj ponow odswiez cofnij wykonaj ponownie " +
        "wytnij kopiuj wklej zaznacz wyczysc usun przenies zmien nazwe duplikuj utworz wstaw zamien drukuj udostepnij wyslij odpowiedz opublikuj przeslij pobierz pobrane pobieranie importuj eksportuj eksport import " +
        "plik pliki pliku plikow dokument dokumenty strona strony karta karty karte okno okna ekran menu narzedzia narzedzie pasek panel boczny wstazka grupa grupy lista listy siatka tabela kolumna kolumny wiersz wiersze komorka arkusz slajd slajdy " +
        "obraz obrazy zdjecie zdjecia wideo filmy dzwiek muzyka multimedia kamera mikrofon glosnik sluchawki tekst czcionka rozmiar kolor kolory styl style motyw motywy ciemny jasny pogrubienie kursywa podkreslenie format formatowanie uklad projekt projekty rysuj ksztalt ksztalty wykres wykresy link linki komentarz komentarze notatka notatki " +
        "opcje opcja ustawienia ustawien preferencje wlasciwosci zaawansowane ogolne podstawowe niestandardowe dostosuj domyslne szczegoly informacje pomoc wsparcie opinia " +
        "konto konta profil profile uzytkownik uzytkownicy osoby czlonkowie kontakty zespol zespoly kanal kanaly czat czaty wiadomosc wiadomosci poczta odebrane wyslane robocze kosz archiwum archiwizuj " +
        "powiadomienia powiadomienie alerty kalendarz wydarzenie wydarzenia zadanie zadania przypomnienie przypomnienia spotkanie spotkania polaczenie polaczenia harmonogram stan aktywnosc historia ostatnie ulubione zakladki zakladka " +
        "biblioteka kolekcje playlista playlisty albumy wykonawcy odtworz odtwarzaj wstrzymaj pauza nagraj nagrywanie glosnosc wycisz pelny pelnoekranowy powieksz pomniejsz powiekszenie dopasuj obroc przytnij filtr filtry filtruj sortuj sortowanie wedlug data daty nazwa nazwy typ rodzaj " +
        "prywatnosc bezpieczenstwo haslo hasla uprawnienia jezyk jezyki region klawiatura mysz wyswietlacz siec internet urzadzenie urzadzenia drukarka drukarki pamiec bateria zasilanie system aktualizacja aktualizacje wersja zainstaluj odinstaluj " +
        "rozszerzenia rozszerzenie wtyczki aplikacja aplikacje sklep koszyk produkty kategorie kategoria cena marka zaloguj wyloguj sie przelacz wlacz wylacz przypnij odepnij zablokuj odblokuj rozwin zwin minimalizuj maksymalizuj przywroc podziel scal uruchom konsola kod podglad " +
        "nawigacja adres lokalizacja sciezka zarzadzaj zarzadzanie sterowanie centrum pulpit przeglad raport raporty statystyki podsumowanie akcje dzialania polecenia szybki szybkie dostep glowna glowne dodatkowe zobacz przegladaj czytaj napisz nieprzeczytane etykiety etykieta tagi reguly szablon szablony " +
        "voice mic input output effects appearance accessibility shortcut shortcuts keybind keybinds hotkey hotkeys server servers connection connections session sessions friends thread threads threshold sensitivity quality " +
        "glos glosu glosowe wejscie wyjscie efekty wyglad ulatwienia dostepnosc skrot skroty klawiszowe klawiszowy serwer serwery serwera polaczen znajomi watek watki czulosc jakosc mikrofonu kamery " +
        "tylko te ten ta to tej tego zakladek ulubionych witryna witryny witrynie wyswietl karty site sites " +
        "opcji ustawieniach plikami folderu folderze folderow dokumentu dokumentow zdjec obrazu obrazow filmu filmow wideo tekstu koloru kolorow motywu stylu stylow widoku ekranu okna okien kart strone stron tabeli tabele wiersza kolumne slajdu wykresu komentarza komentarzy notatke notatek " +
        "konta konto profilu uzytkownika uzytkownikow osobe osob czatu kanalu zespolu wiadomosci poczty kalendarza zadania zadan wydarzenia spotkania powiadomien historii biblioteki listy liste grupe projektu projektow szablonu szablonow aplikacji sklepu koszyka jezyka urzadzen urzadzenia systemu aktualizacji rozszerzen " +
        "zaznaczone zaznaczenie zaznaczony wszystkich wszystkiego nowej nowym innych wiecej jako kopie kopia kopiowanie wyszukiwania filtrow sortowania edycji formatowania drukowanie drukowania pobierania udostepnianie udostepnij glosnosci odtwarzania odtwarzanie nagrywania pomocy wyglad wygladu dzwieku obok " +
        "dzien tydzien miesiac rok dzis dzisiaj jutro wczoraj czas teraz pozniej zawsze nigdy automatycznie recznie wybierz ustaw wszystko wszystkie wartosc liczba")
        .Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    /// <summary>The label as it may be written down, or null.</summary>
    public static string? Name(string label)
    {
        // "Save…", "Settings and more (Alt+F). Needs attention" and "Export (all)" are fine; a number, an address, a path or a file name isn't.
        var text = Sentence().Split(Shortcut().Replace(ObservationFormatter.Clean(label, 160), ""))[0].TrimEnd('…', '.', ':').Trim();
        if (text.Length is < 2 or > 40 || !text.All(c => char.IsLetter(c) || c is ' ' or '-' or '&' or ',' or '(' or ')' or '\'' or '’')) return null;
        var words = RiskGate.Words(text);
        return words.Count is > 0 and <= 6 && words.All(Words.Contains) ? text : null;
    }

    [GeneratedRegex(@"\s*\((?:ctrl|alt|shift|win)[^)]*\)|\s+(?:ctrl|alt|shift|win)\s*\+.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Shortcut();
    [GeneratedRegex(@"(?<=\.)\s")] private static partial Regex Sentence();

    /// <summary>Words of interfaces that mean the same, in both languages: what was learned under one name helps under the other.</summary>
    private static readonly Dictionary<string, string> Meanings = new[]
    {
        "settings setting preferences preference options ustawienia ustawien ustawieniach preferencje opcje opcji", "more additional wiecej dodatkowe", "search find szukaj wyszukaj znajdz wyszukiwanie wyszukiwania",
        "file files plik pliki pliku plikow", "edit edytuj edycja edycji", "view widok widoku", "help pomoc", "new nowy nowa nowe", "add dodaj", "open otworz", "close zamknij", "save zapisz", "export eksport eksportuj", "import importuj",
        "print drukuj drukowanie", "share udostepnij udostepnianie", "account accounts konto konta", "profile profiles profil profile", "user users uzytkownik uzytkownika uzytkownicy", "friends znajomi", "members member czlonkowie",
        "notifications notification powiadomienia powiadomien", "message messages wiadomosc wiadomosci", "inbox odebrane", "calendar kalendarz kalendarza", "history historia historii", "favorites favourites ulubione ulubionych",
        "library biblioteka biblioteki", "language languages jezyk jezyki", "appearance theme themes wyglad motyw motywy", "privacy prywatnosc", "security bezpieczenstwo", "sound audio dzwiek", "voice glos glosu glosowe",
        "microphone mic mikrofon mikrofonu", "speaker glosnik", "headphones sluchawki", "camera kamera kamery", "video wideo", "volume glosnosc glosnosci", "mute wycisz", "record nagraj", "play odtworz odtwarzaj", "pause wstrzymaj pauza",
        "shortcuts shortcut keybinds keybind hotkeys hotkey skroty skrot", "keyboard klawiatura", "mouse mysz", "display wyswietlacz", "screen ekran ekranu", "window okno", "tab tabs karta karty", "menu menu", "tools tool narzedzia",
        "format formatowanie", "insert wstaw", "layout uklad", "download downloads pobierz pobrane", "upload przeslij", "update updates aktualizacja aktualizacje", "about information info informacje", "advanced zaawansowane", "general ogolne",
        "devices device urzadzenia urzadzenie", "connections connection polaczenia polaczenie", "accessibility dostepnosc", "input wejscie", "output wyjscie", "quality jakosc", "sensitivity czulosc", "sort sortuj sortowanie", "filter filters filtr filtry filtruj",
        "copy kopiuj", "paste wklej", "undo cofnij", "back wstecz wroc", "next dalej nastepny nastepna", "home glowna", "channel channels kanal kanaly", "server servers serwer serwery", "call calls polaczenie", "folder folders folder foldery",
        "folder folderze", "image images picture pictures obraz obrazy", "photo photos zdjecie zdjecia", "music muzyka", "project projects projekt projekty", "task tasks zadanie zadania", "extensions extension plugins rozszerzenia wtyczki",
    }.Select(g => g.Split(' ')).SelectMany(g => g.Select(w => (Word: w, Means: g[0]))).DistinctBy(p => p.Word).ToDictionary(p => p.Word, p => p.Means, StringComparer.Ordinal);
    public static string Meaning(string word) => Meanings.GetValueOrDefault(word, word);
    /// <summary>What a control is about, whatever the language: "Więcej opcji" and "More options" are the same.</summary>
    public static string Meaning(IEnumerable<string> words) => string.Join(' ', words.Where(w => !Small.Contains(w)).Select(Meaning).Order(StringComparer.Ordinal));

    private static readonly HashSet<string> Small = ["a", "an", "the", "and", "or", "of", "for", "to", "in", "on", "at", "by", "with", "from", "as", "all", "any", "this", "your", "my", "me", "it", "is", "i", "oraz", "lub", "albo", "z", "ze", "w", "we", "na", "do", "od", "dla", "po", "za", "o"];
    /// <summary>Too common to say by themselves what somebody is after.</summary>
    private static readonly HashSet<string> Vague = ["open", "close", "show", "view", "new", "add", "save", "back", "next", "more", "find", "search", "go", "start", "stop", "end", "set", "turn", "ok", "yes", "no", "cancel", "done", "home", "menu", "window", "page", "file", "app", "please", "otworz", "zamknij", "pokaz", "widok", "nowy", "nowa", "nowe", "dodaj", "zapisz", "wstecz", "dalej", "wiecej", "znajdz", "szukaj", "wyszukaj", "przejdz", "ustaw", "anuluj", "gotowe", "tak", "nie", "okno", "strona", "plik", "wlacz", "wylacz", "aplikacja"];
    public static int WordCount(string name) => RiskGate.Words(name).Count(w => !Small.Contains(w));

    /// <summary>Whether a request speaks of this control: all its words that carry a meaning are in it, endings aside.</summary>
    public static bool IsNamedIn(string name, IReadOnlyList<string> words)
    {
        var own = RiskGate.Words(name).Where(w => !Small.Contains(w)).ToList();
        return own.Count > 0 && !own.All(Vague.Contains) && own.All(o => words.Any(w => IsSameWord(o, w)));
    }
    private static bool IsSameWord(string a, string b)
    {
        if (a == b || Meaning(a) == Meaning(b)) return true;
        int shorter = Math.Min(a.Length, b.Length), same = 0;
        while (same < shorter && a[same] == b[same]) same++;
        return same >= 4 && a.Length - same <= 3 && b.Length - same <= 3;
    }

    /// <summary>Apps that hold passwords or money.</summary>
    private static readonly string[] PrivateApps =
    [
        "1password", "bitwarden", "keepass", "dashlane", "lastpass", "nordpass", "protonpass", "proton.pass", "enpass", "roboform", "keeper", "passwordmanager", "authenticator", "authy", "credentialui", "consent", "logonui", "lockapp",
        "bank", "revolut", "paypal", "ledger", "trezor", "exodus", "electrum", "metamask", "platnik", "zus",
    ];

    /// <summary>Sites with money, passwords, health or a sign-in: parts between the dots, and parts of them.</summary>
    private static readonly HashSet<string> PrivateSites = new(StringComparer.Ordinal)
    {
        "ipko", "pkobp", "inteligo", "santander", "pekao", "pekao24", "millennium", "bnpparibas", "goonline", "credit-agricole", "ca24", "ing", "aliorbank", "nest", "velo", "citi", "chase", "wellsfargo", "hsbc", "barclays", "monzo", "n26", "wise", "revolut",
        "paypal", "stripe", "payu", "przelewy24", "tpay", "blik", "dotpay", "klarna", "paypo", "skrill", "coinbase", "binance", "kraken", "zonda", "xtb",
        "accounts", "account", "login", "logowanie", "signin", "auth", "sso", "id", "idp", "secure", "pay", "payments", "checkout", "pz", "epuap", "podatki", "zus", "mobywatel", "pacjent", "ikp", "znanylekarz", "medicover", "luxmed",
        "1password", "bitwarden", "lastpass", "dashlane", "nordpass", "keepersecurity", "passwords", "vault",
    };

    public static bool IsPrivateApp(string appId) => PrivateApps.Any(appId.Has);
    public static bool IsPrivateSite(string host) => host.Has("bank") || host.Has("password") || host.Split('.').Any(PrivateSites.Contains);
}
