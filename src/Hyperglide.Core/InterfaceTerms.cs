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
