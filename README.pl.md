<div align="center">

<img src="docs/images/icon.png" width="112" alt="Ikona Hyperglide">

# Hyperglide dla Windows

**Pasek, któremu mówisz albo piszesz, co zrobić na komputerze.**<br>
Czyta aktywne okno, klika i pisze za Ciebie albo pokazuje na ekranie, jak to zrobić.

[English](README.md) · **Polski**

<img src="docs/images/listening.pl.png" width="720" alt="Pasek Hyperglide słucha i zapisuje wypowiedziane słowa">

</div>

To nieoficjalny port (C#, WPF) programu [Hyperglide](https://github.com/Szewowsky/Hyperglide) dla macOS, opartego na [Glide](https://github.com/kendrekaran/glide).

## Co potrafi

Mówisz lub piszesz zadanie, a Hyperglide wykonuje je w programach, których już używasz. Jego asystent to **Jarvis**: rozmawia, pamięta, dba o komputer i znajdzie Cię przez telefon. Wszystko, co wykracza poza bieżące zadanie, można wyłączyć w ustawieniach.

| Pyta przed ryzykownym krokiem | Pokazuje wskazówki na ekranie |
|:---:|:---:|
| <img src="docs/images/confirm.pl.png" alt="Pytanie przed przeniesieniem plików do Kosza"> | <img src="docs/images/overlay.pl.png" alt="Numerowane wskazówki narysowane na oknie"> |
| **Odpowiada na pasku** | **Widać, kiedy Cię nie słyszy** |
| <img src="docs/images/answer.pl.png" alt="Odpowiedź w trzech numerowanych krokach"> | <img src="docs/images/muted.pl.png" alt="Pasek z mikrofonem wyciszonym dla Jarvisa"> |

### W Twoich programach

- **Działa za Ciebie.** Odczytuje kontrolki okna, klika, pisze i przewija. Gdy ruszysz myszą albo zaczniesz pisać, wstrzymuje się.
- **Pokazuje, jak coś zrobić.** Zakreśla przyciski i numeruje kroki na ekranie.
- **Najpierw pyta.** Wysyłka, publikacja, płatność i usuwanie wymagają Twojej zgody, a haseł nie wpisuje. Polecenie napisania do konkretnej osoby jest zgodą na jedną wiadomość do niej.
- **Korzysta z AI, które już masz.** Claude Code lub Codex z Twoim logowaniem, OpenCode, Ollama, LM Studio albo własny klucz API. Gdy skończy się limit Claude, zadanie może dokończyć inne skonfigurowane AI, jeśli włączysz to w Ustawienia › AI.
- **Uczy się interfejsów.** Zapamiętuje, co otwierają przyciski, karty i skróty programów i stron, i korzysta z tego następnym razem. Zapisuje tylko typowe słowa interfejsu, nigdy Twoich tekstów.
- **Ma Półkę.** Zapisujesz głosem zrzuty, zaznaczenia i notatki, a potem je wklejasz.

### Głos

- **Rozpoznaje mowę lokalnie.** Parakeet lub Whisper działa na Twoim komputerze, więc głos go nie opuszcza.
- **Mówi jak Jarvis.** Odpowiedzi, pytania i błędy czyta spokojny brytyjski kamerdyner, zawsze po angielsku. Mówić do niego możesz po polsku. Głos jest syntetyczny, powstaje na Twoim komputerze i nie jest kopią głosu aktora z filmu.
- **Działa bez rąk, jeśli chcesz.** Powiedz „Jarvis, otwórz Notatnik”, a potem po prostu rozmawiaj dalej, bez wołania, aż do minuty ciszy albo słów „to wszystko”. Gdy wejdziesz mu w słowo, zamilknie i posłucha, a praca pobiegnie dalej. Na pytania odpowiadasz głosem: „tak” albo „nie”.
- **Wyciszenie tylko dla niego.** <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>J</kbd> albo przycisk na pasku zamyka mikrofon dla Hyperglide, także po ponownym uruchomieniu. Discord i inne programy słyszą Cię dalej.
- **Słucha Ciebie, nie siebie.** Usuwa z mikrofonu to, co gra w głośnikach, a po nagraniu krótkiej próbki reaguje tylko na Twój głos. Nagranie nie jest zapisywane. To wygoda, nie zabezpieczenie.

### Pasek albo kula

W Ustawienia › Zachowanie wybierasz wygląd Hyperglide: pasek u góry ekranu albo kulę światła z tym samym panelem obok. Kliknięcia przez kulę przechodzą, nagrania jej nie zawierają, a przy grach i filmach na pełnym ekranie znika.

<div align="center">
<img src="docs/images/sphere.png" width="820" alt="Kula w czterech stanach: słucha, pracuje, mówi i czeka na odpowiedź"><br>
<sub>Słucha · pracuje · mówi · czeka na Twoją odpowiedź</sub>
</div>

### Asystent

Każda część ma własną kartę w Ustawienia › Asystent.

- **Dba o komputer.** Temperatury, dyski, obciążające programy, aktualizacje, autostart i duże pliki. Sam tylko odczytuje, a przed każdą zmianą pyta.
- **Pilnuje harmonogramu.** „Przypomnij mi jutro o 9”, powtarzane prace, raport poranny, godziny ciszy i dzienny limit AI.
- **Kończy długie zadania.** Plan i postęp przetrwają ponowne uruchomienie, a Jarvis zaproponuje dokończenie. Każde zadanie kończy się jasno: zrobione, niezrobione albo brak pewności.
- **Szuka informacji.** Przegląda internet w tle i podaje źródła, które naprawdę przeczytał.
- **Używa narzędzi.** Znajduje i czyta pliki. Porządkowanie plików (z cofaniem), Kalendarz Google, wiadomości na telefon i własne połączenia są wyłączone, dopóki ich nie włączysz.
- **Pracuje w tle.** Do trzech zadań naraz, bez Twojej myszy i klawiatury. Takie zadania tylko czytają i przygotowują, a proponowana zmiana czeka na Twoje „tak”.
- **Zna procedury i pilnuje celów.** Cały tekst procedury widzisz i możesz poprawić przed zapisaniem. Raz w tygodniu przygląda się celowi i proponuje jeden następny krok.
- **Proponuje własne ulepszenia.** Najwyżej raz na dwa tygodnie, tylko z uzasadnieniem i za Twoją zgodą. Zadania testowe, które uruchamiasz tylko Ty, mierzą, czy działa coraz lepiej.

### Gdy Cię nie ma

- **Na telefonie.** Rozmawiasz z Jarvisem przez prywatną stronę (Tailscale, nigdy publicznie w internecie), a ryzykowne kroki zatwierdzasz tam przyciskiem.
- **Przez połączenie.** „Zadzwoń, gdy skończysz” albo „o 22:15 zadzwoń do mnie”: Jarvis dzwoni przez darmowe konto Linphone. Możesz też zadzwonić do niego i porozmawiać. Ryzykowny krok zatwierdza wtedy tylko kod wpisany na klawiaturze telefonu, nigdy samo „tak”.
- **Powiadomienia.** Może mówić o wiadomościach z wybranych aplikacji, na początek z Discorda. Ich treść nie trafia do żadnego AI. Na telefon przychodzi powiadomienie, gdy zadanie się nie uda, coś czeka na decyzję albo komputer ma problem.
- **Własna skrzynka.** Konto Gmail z adresem wpisanym na stałe w kodzie. Maila widzisz w całości, zanim wyjdzie, chyba że nie ma załącznika i idzie tylko do Ciebie albo na adres podany w poleceniu.

Wszystko to jest wyłączone, dopóki nie skonfigurujesz tego w Ustawienia › Telefon i Ustawienia › Zachowanie.

### Pamięć i kontrola

- **Pamięta, co mu powiesz.** Wystarczy „moje ulubione jedzenie to pizza”: potwierdzi zapis, a Ty możesz go cofnąć. Haseł i kodów nie zapisuje nigdy.
- **Zatrzymuje się od razu.** <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Q</kbd> albo „zatrzymaj wszystko” kończy zadania, mowę i połączenia. Nic nie ruszy, także po ponownym uruchomieniu, dopóki nie powiesz „wznów”.
- **Pokazuje, co zrobił.** W Ustawienia › Kontrola są dziennik działań, pamięć, zasady, jakie dane trafiają do AI, i codzienne kopie, do których można wrócić.

Interfejs jest po polsku i po angielsku.

<details>
<summary><b>Ustawienia: AI, Asystent i Kontrola</b></summary>
<br>
<img src="docs/images/settings.pl.png" width="760" alt="Dostawcy AI w ustawieniach">
<br><br>
<img src="docs/images/assistant.pl.png" width="760" alt="Części asystenta w ustawieniach">
<br><br>
<img src="docs/images/control.pl.png" width="760" alt="Zatrzymanie, pamięć, dane, dziennik i kopie w ustawieniach">
</details>

<sub>Zdjęcia rysuje sama aplikacja, na wymyślonych danych.</sub>

## Start

**[Pobierz najnowszy instalator](https://github.com/CRYVIE-TV/Hyperglide-for-Windows/releases/latest)** dla Windows 11 (x64) i wykonaj kroki poniżej. Ta strona opisuje obecny kod, który może być nowszy niż instalator. Czego jeszcze nie wydano, podaje [lista zmian](CHANGELOG.md) (po angielsku).

Jeśli wolisz zbudować program samodzielnie, potrzebujesz [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0) i PowerShell 7.

```powershell
git clone https://github.com/CRYVIE-TV/Hyperglide-for-Windows.git
cd Hyperglide-for-Windows
pwsh packaging/build.ps1
```

1. Uruchom pobrany `Hyperglide-<wersja>-setup.exe` (własna kompilacja jest w `artifacts\release`). Instaluje się tylko dla Ciebie, bez uprawnień administratora. Plik nie jest podpisany cyfrowo, więc SmartScreen może ostrzec.
2. W kreatorze wybierz AI. Claude Code i Codex używają kont, na których są już zalogowane w terminalu.
3. Jeśli chcesz mówić, pobierz model mowy (Parakeet, ok. 670 MB).

## Skróty

| Skrót | Działanie |
|---|---|
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Spacja</kbd>, krótko | Pokazuje lub chowa pasek |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Spacja</kbd>, przytrzymane | Mówisz, puszczenie wysyła |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>D</kbd> | Rozmowa bez trzymania klawisza |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>V</kbd>, przytrzymane | Klip Astry: do 10 s ekranu i dźwięku, opis z Codex (po włączeniu w ustawieniach) |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>J</kbd> | Wycisza lub włącza mikrofon, tylko dla Jarvisa |
| <kbd>Esc</kbd> <kbd>Esc</kbd> | Zatrzymuje zadanie |
| <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>Q</kbd> | Zatrzymuje Jarvisa całkowicie, do wznowienia |

Ruch myszą lub pisanie wstrzymuje zadanie. Skróty globalne zmienisz w ustawieniach. Jeśli główny jest zajęty, kreator wybierze inny. Listę poleceń działających bez AI pokaże „pokaż komendy”.

## Prywatność

- Ustawienia › Kontrola mówi prostymi słowami, które dane trafiają do AI, a które nigdy. Na tej samej stronie zatrzymasz wszystko, zobaczysz dziennik działań i pamięć Jarvisa oraz wrócisz do wcześniejszej kopii pamięci i ustawień.
- Gdy zlecasz zadanie, tekst okna i ewentualny zrzut ekranu trafiają do wybranego AI.
- Trafia tam też to, co Jarvis przeczyta narzędziami: pliki (domyślnie włączone, można wyłączyć), a gdy je włączysz, także kalendarz i połączone usługi. Zadania w tle i z harmonogramu czytają tylko to, o czym mówią ich słowa, a cotygodniowy przegląd wysyła cel, którego dotyczy. Przy własnych ulepszeniach Jarvisa AI dostaje tylko liczby i przyczyny niepowodzeń.
- Szukanie w internecie wysyła słowa zapytania do Wikipedii i Mwmbl albo do Brave lub własnego SearXNG, jeśli je wybierzesz, a czytane strony widzą Twój adres internetowy.
- Cele, procedury, harmonogram, plany i wyniki są zaszyfrowane na tym komputerze. Są też w codziennych kopiach, a przy odinstalowaniu można usunąć wszystko.
- Głos jest rozpoznawany na tym komputerze. Przy włączonym - Klucze API są w Menedżerze poświadczeń Windows, reszta w `%LOCALAPPDATA%\Hyperglide`.
- Jeśli podasz link do zgłoszenia na GitHubie, program co 3 minuty pyta GitHub o nowe komentarze, bez logowania.
- Dziennik błędów nie zapisuje poleceń ani treści ekranu. Dziennik działań zawiera Twoje polecenia: jest zaszyfrowany, nie trafia do AI i znika po 90 dniach.

## Warto wiedzieć

- Prawdziwe mikrofony, klipy Astry, OBS Studio, T3 Code i dostawcy z kluczem API wymagają jeszcze testów w codziennym użyciu. Zgłoszenia mile widziane.
- Okien uruchomionych jako administrator nie da się czytać ani klikać, dopóki Hyperglide sam nie działa jako administrator albo nie zainstalujesz go skryptem `packaging/install-administrator-windows.ps1`. Skrypt podpisuje program certyfikatem, któremu ufa tylko Twój komputer, i umieszcza go w Program Files, więc obsługuje te okna bez praw administratora. Pytania Kontroli konta użytkownika zawsze zostają Tobie.
- Nagrywaniem steruje OBS Studio, a nie Screen Studio jak na Macu.
- Jeśli okna są puste, uruchom program z `--software-rendering`.

Informacje dla programistów są w [angielskim README](README.md#development).

## Kontakt

- **Discord:** `cryvie`
- **E-mail:** [cryvie@outlook.com](mailto:cryvie@outlook.com)
- **Błędy i pomysły:** [zgłoszenia na GitHubie](https://github.com/CRYVIE-TV/Hyperglide-for-Windows/issues)

## Licencja

[MIT](LICENSE). Podziękowania dla autorów [Hyperglide](https://github.com/Szewowsky/Hyperglide) i [Glide](https://github.com/kendrekaran/glide). Biblioteki i modele mowy: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
