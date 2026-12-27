<div align="center">

<img src="docs/images/icon.png" width="112" alt="Ikona Hyperglide">

# Hyperglide dla Windows

**Pasek, któremu mówisz albo piszesz, co zrobić na komputerze.**<br>
Czyta aktywne okno, klika i pisze za Ciebie albo pokazuje na ekranie, jak to zrobić.

[English](README.md) · **Polski**

<img src="docs/images/listening.png" width="720" alt="Pasek Hyperglide słucha i zapisuje wypowiedziane słowa">

</div>

To nieoficjalny port (C#, WPF) programu [Hyperglide](https://github.com/Szewowsky/Hyperglide) dla macOS, opartego na [Glide](https://github.com/kendrekaran/glide).

## Co potrafi

- **Działa w Twoich programach.** Mówisz lub piszesz zadanie, a Hyperglide odczytuje kontrolki okna, klika, pisze i przewija.
- **Pokazuje, jak coś zrobić.** Zakreśla przyciski i numeruje kroki na ekranie.
- **Rozpoznaje mowę lokalnie.** Parakeet lub Whisper działa na Twoim komputerze, więc głos go nie opuszcza.
- **Mówi jak Jarvis.** Włączysz to w Ustawienia › Głos: odpowiedzi, pytania i błędy czyta po angielsku spokojny brytyjski kamerdyner. Mówić do niego możesz po polsku. Głos jest syntetyczny, powstaje na Twoim komputerze i nie jest kopią głosu aktora z filmu.
- **Pamięta, jeśli chcesz.** Włącz pamięć rozmów w Ustawienia › Zachowanie: po ponownym uruchomieniu wie, o czym ostatnio rozmawialiście. Zapis jest zaszyfrowany, zostaje na Twoim komputerze i nie zawiera treści ekranu.
- **Działa bez rąk, jeśli chcesz.** Powiedz „Jarvis, otwórz Notatnik”, a na pytania odpowiadaj głosem: „tak” albo „nie”. Potem po prostu rozmawiaj dalej, bez wołania, aż do minuty ciszy albo słów „to wszystko”. Gdy wejdziesz mu w słowo, zamilknie i posłucha, a praca pobiegnie dalej. Wszystko to jest wyłączone, dopóki nie włączysz tego w Ustawienia › Głos. Przy włączonym „Jarvis” mikrofon działa cały czas; dźwięk jest rozpoznawany na Twoim komputerze, nie jest zapisywany ani wysyłany.
- **Może mieszkać na pulpicie.** Włącz kulę w Ustawienia › Zachowanie: pierścienie światła rozsuwają się, gdy Jarvis słucha, wirują, gdy pracuje, i pulsują z jego głosem. Kliknięcia przez nią przechodzą, nagrania jej nie zawierają, a przy grach i filmach na pełnym ekranie znika.
- **Pasek albo awatar.** W Ustawienia › Zachowanie wybierasz wygląd Hyperglide: pasek u góry ekranu albo kulę z tym samym panelem obok, bez niczego u góry. Oba tryby mają te same funkcje.
- **Znajdzie Cię, gdy Cię nie ma.** Rozmawiasz z Jarvisem z telefonu przez prywatną stronę (Tailscale, nigdy publicznie w internecie), a ryzykowne kroki zatwierdzasz tam przyciskiem. Powiedz „zadzwoń, gdy skończysz”, a po zadaniu zadzwoni przez darmowe konto Linphone i krótko poda wynik; „o 22:15 zadzwoń do mnie” planuje połączenie, także na czas po ponownym uruchomieniu. Gdy nie odbierzesz, spróbuje jeszcze tylko raz. Gdy zadanie się nie uda, coś czeka na decyzję, dysk jest prawie pełny albo karta graficzna się przegrzewa, przychodzi powiadomienie; jeśli na to pozwolisz, dzwoni wtedy też sam, z zachowaniem godzin ciszy i limitów. Wszystko jest wyłączone, dopóki nie skonfigurujesz tego w Ustawienia › Telefon.
- **Rozmawia przez telefon.** Gdy Jarvis dzwoni przez Linphone albo Ty dzwonisz do niego, możesz mówić do niego i słyszeć odpowiedzi w tym samym połączeniu. Ryzykowny krok zatwierdza tylko kod rozmowy wpisany na klawiaturze telefonu, nigdy samo „tak”; zdania o hasłach i kodach są pomijane. Wyłączone, dopóki nie włączysz tego w Ustawienia › Telefon.
- **Nie staje na limicie.** Gdy skończy się limit Claude, zadanie może dokończyć inne skonfigurowane AI (np. Codex): dostaje listę wykonanych kroków, nie powtarza ich i o zgodę pyta od nowa. Po odnowieniu limitu Hyperglide wraca do Claude. Wyłączone, dopóki nie włączysz tego w Ustawienia › AI.
- **Słucha Ciebie, nie siebie.** Usuwa z mikrofonu to, co gra w głośnikach, a po nagraniu krótkiej próbki w Ustawienia › Głos reaguje tylko na Twój głos. Nagranie nie jest zapisywane, a zaszyfrowany opis głosu zostaje na tym komputerze. To wygoda, nie zabezpieczenie.
- **Korzysta z AI, które już masz.** Claude Code lub Codex z Twoim logowaniem, OpenCode, Ollama, LM Studio albo własny klucz API.
- **Najpierw pyta.** Wysyłka, publikacja, płatność i usuwanie wymagają Twojej zgody. Haseł nie wpisuje.
- **Ma Półkę.** Zapisujesz głosem zrzuty, zaznaczenia i notatki, a potem je wklejasz.

| Pyta przed ryzykownym krokiem | Pokazuje wskazówki na ekranie |
|:---:|:---:|
| <img src="docs/images/confirm.pl.png" alt="Pytanie o zgodę na działanie"> | <img src="docs/images/overlay.png" alt="Numerowane wskazówki narysowane na oknie"> |

<details>
<summary><b>Ustawienia: wybór AI</b></summary>
<br>
<img src="docs/images/settings.pl.png" width="760" alt="Dostawcy AI w ustawieniach">
</details>

## Start

**[Pobierz najnowszy instalator](https://github.com/CRYVIE-TV/hyperglide-For-Windows/releases/latest)** dla Windows 11 (x64) i wykonaj kroki poniżej.

Jeśli wolisz zbudować program samodzielnie, potrzebujesz [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0) i PowerShell 7.

```powershell
git clone https://github.com/CRYVIE-TV/hyperglide-For-Windows.git
cd hyperglide-For-Windows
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
| <kbd>Esc</kbd> <kbd>Esc</kbd> | Zatrzymuje zadanie |

Ruch myszą lub pisanie wstrzymuje zadanie. Skróty globalne zmienisz w ustawieniach. Jeśli główny jest zajęty, kreator wybierze inny. Listę poleceń działających bez AI pokaże „pokaż komendy”.

## Prywatność

- Gdy zlecasz zadanie, tekst okna i ewentualny zrzut ekranu trafiają do wybranego AI.
- Trafia tam też to, co Jarvis przeczyta narzędziami: pliki (domyślnie włączone, można wyłączyć), a gdy je włączysz, także kalendarz i połączone usługi. Zadania w tle i z harmonogramu czytają tylko to, o czym mówią ich słowa, a cotygodniowy przegląd wysyła cel, którego dotyczy. Przy własnych ulepszeniach Jarvisa AI dostaje tylko liczby i przyczyny niepowodzeń.
- Szukanie w internecie wysyła słowa zapytania do Wikipedii i Mwmbl albo do Brave lub własnego SearXNG, jeśli je wybierzesz, a czytane strony widzą Twój adres internetowy.
- Cele, procedury, harmonogram, plany i wyniki są zaszyfrowane na tym komputerze. Są też w codziennych kopiach, a przy odinstalowaniu można usunąć wszystko.
- Głos jest rozpoznawany na tym komputerze.
- Klucze API są w Menedżerze poświadczeń Windows, reszta w `%LOCALAPPDATA%\Hyperglide`.
- Dziennik błędów nie zapisuje poleceń ani treści ekranu.

## Warto wiedzieć

- Prawdziwe mikrofony, klipy Astry, OBS Studio, T3 Code i dostawcy z kluczem API wymagają jeszcze testów w codziennym użyciu. Zgłoszenia mile widziane.
- Okien uruchomionych jako administrator nie da się czytać ani klikać, dopóki Hyperglide sam nie działa jako administrator albo nie zainstalujesz go skryptem `packaging/install-administrator-windows.ps1`. Skrypt podpisuje program certyfikatem, któremu ufa tylko Twój komputer, i umieszcza go w Program Files, więc obsługuje te okna bez praw administratora. Pytania Kontroli konta użytkownika zawsze zostają Tobie.
- Nagrywaniem steruje OBS Studio, a nie Screen Studio jak na Macu.
- Jeśli okna są puste, uruchom program z `--software-rendering`.

Informacje dla programistów są w [angielskim README](README.md#development).

## Kontakt

- **Discord:** `cryvie`
- **E-mail:** [cryvie@outlook.com](mailto:cryvie@outlook.com)
- **Błędy i pomysły:** [zgłoszenia na GitHubie](https://github.com/CRYVIE-TV/hyperglide-For-Windows/issues)

## Licencja

[MIT](LICENSE). Podziękowania dla autorów [Hyperglide](https://github.com/Szewowsky/Hyperglide) i [Glide](https://github.com/kendrekaran/glide). Biblioteki i modele mowy: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
