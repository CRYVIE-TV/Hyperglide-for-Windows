# Postęp: nauka interfejsów i mniej pytań o zgodę

Ten plik wystarcza, żeby wznowić pracę w nowej sesji. Stan na 2026-12-29 wieczorem: wersja **0.24.0** jest w lokalnym commicie na gałęzi `nauka-interfejsow`, bez pusha. **Zainstalowana lokalnie 2026-12-29 19:55** (0.24.0+841f587).

## Zasady od użytkownika
- Bez reguł pisanych pod konkretne programy. Żadnego samodzielnego klikania na próbę.
- Pytać tylko przy płatnościach i bardzo wrażliwych rzeczach. Polecenie wysłania pochodzi tylko od użytkownika, nigdy z ekranu, strony, maila ani pliku.
- Prywatność bez zmian: żadnych nazwisk, treści, tytułów okien ani zrzutów w pamięci interfejsów. Słowa interfejsu jawnie, reszta tylko jako hash.
- Nic nie publikować, nie instalować i nie wysyłać bez zgody.

## Etapy
| Etap | Co robi | Gdzie | Stan |
|---|---|---|---|
| 1 | Klik w miejsce, o którym nic nie wiadomo, pyta przed kliknięciem; pomiar `--survey` | `ActionExecutor`, `RiskGate.SaysWhatItIs`, `WindowSurvey` | gotowe |
| + | Mniej pytań o zgodę (niżej) | `SendOrder`, `SendStart`, `Toolbox`, `SystemPrompt`, `ActionExecutor` | gotowe |
| 2 | Dokument z kontrolkami to część okna; okno dzielone na obszary i lista sprawiedliwie między nie; notka, czego i gdzie brakuje; polecenie `find "…"` | `ElementWalk`, `UiNode.DocumentArea`, `ElementSelection`, `ScreenParts` | gotowe |
| 3 | Pełna wersja aplikacji i sąsiedztwo kontrolki: po aktualizacji sprawdzane jest tylko to, co się zmieniło; porównanie na pełnym drzewie; nauka z serii kroków (krótki odczyt między nimi); stany: domysł, pewne, podejrzane, odrzucone | `InterfaceMemory`, `StepWatch`, `GlanceAsync` | gotowe |
| 4 | Mapa stanów okna i drogi do funkcji, także gdy kontrolki nie widać; droga kończy się przed ryzykownym krokiem | `InterfaceMemory.Map` | gotowe |
| 5 | Okna bez kontrolek: napisy z obrazu (OCR Windows, lokalnie), sprawdzenie miejsca przed kliknięciem, zmiana obrazu liczy się jako skutek | `PictureReader`, `PerceptionEngine`, `ActionExecutor.VerifyPictureAsync` | gotowe |
| 6 | Wspólna wiedza: znaczenie słów PL/EN i co zwykle otwiera taka kontrolka, dopiero po zgodnych wynikach w 3 aplikacjach, zawsze jako domysł | `InterfaceMemory.General`, `InterfaceTerms.Meaning` | gotowe |

## Co działa bez pytania, a co pyta
**Bez pytania:** wiadomość do osoby, którą użytkownik wskazał w poleceniu (też „odpisz, że…” w otwartej rozmowie); otwarcie miejsca do pisania; zwykłe klikanie, pisanie, skróty (także Alt+F4, Win+L); cele, przypomnienia, kalendarz (dodanie i zmiana), powiadomienie na telefon; napisy z obrazu okna, jeśli nie są ryzykowne.

**Pyta:** płatności i zakupy; usuwanie i porzucanie niezapisanej pracy; publikowanie i wysyłanie na kanały; konta, hasła, zabezpieczenia, system, instalacja; wiadomość, której użytkownik nie zlecił albo z niejasnym odbiorcą; mail z załącznikiem lub do adresu, którego użytkownik nie podał; niebezpieczne polecenia w konsoli; miejsce, o którym nic nie wiadomo (raz na aplikację i zadanie, jeśli napisy okna odczytano i żaden nie jest ryzykowny; inaczej za każdym razem). Po przeczytaniu cudzej treści (mail, strona, plik) narzędzia znów pytają.

**Maile ze skrzynki Jarvisa (decyzja użytkownika z 2026-12-29, zastępuje zasadę z 2026-12-27, że każdy mail wymaga zgody):** bez pytania idzie mail bez załącznika, wysyłany tylko do użytkownika albo na adres podany w jego poleceniu (`ActionExecutor.IsOrdered(PreparedMail)`). Każdy inny mail nadal pyta.

## Co robią podobne projekty
- **ChatGPT agent / Operator:** pyta przed działaniem ze skutkiem na zewnątrz (zakup, mail), hasła i płatności oddaje użytkownikowi. <https://openai.com/index/operator-system-card>
- **Claude in Chrome:** tryby ręczny, automatyczny i bez pytań; zawsze pyta o trwałe usuwanie, uprawnienia i dane wrażliwe. <https://support.claude.com/en/articles/12902446-claude-in-chrome-permissions-guide>
- **Claude Code, tryb auto:** użytkownicy akceptowali 93% pytań, więc przestawały chronić; ocenia, czy użytkownik to zlecił, i nie bierze pod uwagę treści z narzędzi. <https://anthropic.com/engineering/claude-code-auto-mode>
- **Clawd Cursor:** pyta o wysłanie, którego użytkownik nie zlecił; pytania o wysyłanie, usuwanie i płacenie są do wyboru. <https://github.com/amrdab/clawdcursor>
- **GitHub Copilot (sterowanie komputerem):** zgoda na sesję albo na stałe dla aplikacji. <https://docs.github.com/en/copilot/concepts/agents/computer-use>
- Microsoft UFO, Agent-S, UI-TARS: na przeczytanych stronach prawie nic o zgodach.
- Wniosek użyty u nas: pytać według wagi skutku, nie przy każdym kroku; wyraźne polecenie użytkownika jest zgodą.

## Pomiar
`src/Hyperglide.App/bin/Debug/net10.0-windows10.0.22621.0/win-x64/Hyperglide.exe --survey` (same liczby, bez nazw i treści).

| Okno | Kontrolki na liście: przed | po | Teksty osiągalne: przed | po |
|---|---|---|---|---|
| Discord | 75 z 110 | 110 z 111 | 80 z 231 | 158 z 232 |
| Claude | 93 z 95 | 87 z 89 | 16 z 31 | 20 z 32 |
| Chrome | – | 57 z 68 | – | 2 z 2 |
| Ustawienia | – | 17 z 17 | – | 4 z 12 |
| Kalkulator | – | 36 z 36 | – | 1 z 3 |
| Notatnik | – | 22 z 26 | – | 6 z 12 |

- Część „nieosiągalnych” tekstów powtarza nazwę kontrolki, w której leży, i jest pomijana celowo.
- Symulacja 8 zmyślonych aplikacji (`WarmHintsAreRight`): 314 z 319 podpowiedzi trafnych (98%). Przed powiązaniem wiedzy ze stanem okna było 316 z 415 (76%).
- Widżet De-Bland: odczyt obrazu nie znalazł w nim własnych napisów, bo to same ikony. Klik w nim to nadal zrzut i współrzędne, z jednym pytaniem na zadanie albo z pytaniem za każdym razem, gdy obrazu nie odczytano.

## Próba na żywo z modelem (Opus 5.6, 2026-12-29)
Wersja testowa z osobną, pustą na początku pamięcią (`--run-task … --interfaces plik`), każde zadanie trzy razy. `--harmless` przerywa przed pisaniem, Enterem i mailem; `--test-window` przerywa, gdy na wierzchu jest inna aplikacja.

| Zadanie | Ukończone | Tury | Kliknięcia po współrzędnych |
|---|---|---|---|
| Discord: ustawienia, Wygląd, zamknij | 3 z 3 | 5, 5, 5 | 0 |
| Ustawienia: System, Dźwięk | 3 z 3 | 6, 6, 6 | 0 |
| Eksplorator: menu Widok | 3 z 3 | 3, 5, 5 | 0 |
| Paint: menu Plik | 3 z 3 | 3, 3, 3 | 0 |
| Kalkulator: tryb naukowy i z powrotem | 3 z 3 | 5, 5, 5 | 0 |
| Okno testowe bez kontrolek (rysowane) | 1 z 1 | 2 | 0 |

- Podpowiedzi pojawiały się od trzeciego przebiegu (w Kalkulatorze od drugiego), po dwóch zgodnych wynikach. Liczby tur nie zmniejszyły: te zadania model trafiał od razu.
- Wiadomości w udawanym czacie: zlecona do otwartej osoby poszła bez pytania; niezlecona zapytała; do osoby spoza listy nic nie wysłano; do innej osoby z listy model przeszedł do właściwej rozmowy i sam zapytał, bo tytuł okna testowego nadal pokazywał poprzednią. Nic nie poszło do prawdziwych ludzi.
- Znalezione i naprawione: pozycja paska menu była odrzucana jako „inny rodzaj elementu” (`ElementCheck.IsSameKind`); „File Explorer” otwierał skrót do folderu Windows SDK (`AppIndex.ItselfFirst`).

## Instalacja 2026-12-29
Kopia danych: `%LOCALAPPDATA%\Hyperglide-backup-2026-12-29-nauka` (bez modeli mowy). Poprzedni program: `artifacts/previous` i `artifacts/previous-2026-12-29`. Powrót: `pwsh packaging/install-administrator-windows.ps1 -Previous`.

## Druga próba (2026-12-29 wieczorem)
**Głos i mail w zainstalowanej wersji.** Według użytkownika działały: pytanie o godzinę, otwarcie Kalkulatora i zlecenie maila do siebie. Dziennik działań (czytane tylko wpisy od 19:01): 19:04:33 polecenie, 19:04:36 krok „Przygotuj e-mail: próba”, bez pytania o zgodę i bez błędu. Program zgłasza błąd przy każdej odmowie Gmaila, więc mail został przyjęty. Dotarcia do skrzynki nikt nie potwierdził.

**Eksplorator.** Menu się nie spóźniało. Drugie kliknięcie tego samego przycisku przepadało, gdy menu zamknięto klawiszem Esc, a wskaźnik nie zszedł z przycisku (co drugie z 8). Teraz wskaźnik schodzi z kontrolki przed ponownym kliknięciem (`ActionExecutor.LeaveAsync`): 12 z 12.

**SteelSeries GG i De-Bland.** Po 3 z 3 zadań (przejście między stronami i powrót), bez współrzędnych i pytań, bez zmiany ustawień; w GG model zamknął jednorazowe okienko z nowościami. De-Bland czytany jest z obrazu okna ustawień. GG był zgłaszany jako „nie na wierzchu”, bo okno pokazuje drugi program z tego samego folderu (`AppLauncher.IsPartOf`).

**Trafność podpowiedzi na żywo.** Trafna = po kliknięciu, które zrobił model, na ekranie są wszystkie nazwy z podpowiedzi; ocenia osobny licznik (`HintJudge`), nie sama pamięć. Dziesięć zadań w sześciu aplikacjach (GG, Discord, Eksplorator, Paint, Kalkulator, Notatnik), w losowej kolejności, na początku pusta pamięć.

| Rundy | Zadania wykonane | Podpowiedzi trafne | Błędne | Nieocenione |
|---|---|---|---|---|
| 1 (pusta pamięć) | 10 z 10 | – | – | – |
| 2–4 (przed poprawką niżej) | 28 z 30 | 26 | 0 | 4 |
| 5–8 (po poprawce) | 40 z 40 | 49 | 0 | 6 |

- Ocenione: 75 z 75 trafnych (100%). Gdyby wszystkie nieocenione uznać za błędne: 75 z 85 (88%), czyli poniżej celu 90%.
- Nieocenione to jedno zadanie w Paincie, w którym model robi kilka kroków naraz i nikt nie widzi ekranu pomiędzy nimi.
- To tylko 11 różnych podpowiedzi, wielokrotnie powtórzonych w tych samych zadaniach. Cel 90% jest potwierdzony dla nich, nie dla każdego interfejsu.
- Liczba tur się nie zmniejszyła (4,4 na zadanie w rundzie 1; 4,1 w rundach 5–8).
- Obie porażki to Discord: zakładka przesuwała się, gdy okno ustawień się otwierało, i Hyperglide przerywał całe zadanie. Teraz bez wcześniejszego pytania podąża za kontrolką (`FollowAsync`), a po udzielonej zgodzie nadal przerywa.

**Testy.** `WorksInAWebPage` zawodził czasem także w kodzie sprzed zmian (1 na 14 w obu), bo składnik przeglądarki w oknie testowym na chwilę zabiera aktywność. Test powtarza próbę tylko wtedy, gdy strona naprawdę ją straciła: 60 z 60.

Narzędzia (tylko wersja testowa): `--run-task … --harmless --interfaces plik`, `--trace-click "etykieta" [--times n]`.

## Instalacja 0.24.0 (2026-12-29 19:55)
Kopia danych: `%LOCALAPPDATA%\Hyperglide-backup-2026-12-29-przed-0.24.0` (bez modeli mowy). Poprzedni program: `artifacts/previous` i `artifacts/previous-2026-12-29-wieczor`. Skrypt instalacji zapamiętywał poprzednią wersję tylko przy tym samym numerze. Poprawione: szuka w `artifacts/release` instalatora po certyfikacie zainstalowanego programu, a gdy go nie ma, ostrzega. Sprawdzona sama ta część, na kopiach folderów, bez pełnej instalacji.

## Czego nie sprawdzono
- Trafności poza zmierzonymi zadaniami: inne aplikacje, strony i dłuższe zadania.
- Czy mail z próby dotarł do skrzynki (Gmail go przyjął).
- Zadań w zainstalowanej wersji 0.24.0: sprawdzono start, podpis, pliki i dane.
- „Typowych układów okien” z planu etapu 6 nie uogólniamy: położenie zostaje osobno dla każdej aplikacji.

## Jak wznowić
1. Gałąź `nauka-interfejsow`; pełne testy: wszystkie projekty w `tests/`; testy pulpitowe to `--filter Category=Desktop`.
2. Za zgodą użytkownika: scalenie gałęzi z `main`, push.
3. Pomiar trafności na większej liczbie aplikacji i różnych zadań.
