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
- **Działa bez rąk, jeśli chcesz.** Powiedz „Jarvis, otwórz Notatnik”, a na pytania odpowiadaj głosem: „tak” albo „nie”. Gdy wejdziesz mu w słowo, zamilknie i posłucha, a praca pobiegnie dalej. Wszystko to jest wyłączone, dopóki nie włączysz tego w Ustawienia › Głos. Przy włączonym „Jarvis” mikrofon działa cały czas; dźwięk jest rozpoznawany na Twoim komputerze, nie jest zapisywany ani wysyłany.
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

Potrzebujesz Windows 11 (x64), [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0) i PowerShell 7.

```powershell
git clone https://github.com/CRYVIE-TV/hyperglide-For-Windows.git
cd hyperglide-For-Windows
pwsh packaging/build.ps1
```

1. Uruchom `artifacts\release\Hyperglide-0.8.2-setup.exe`. Instaluje się tylko dla Ciebie, bez uprawnień administratora. Plik nie jest podpisany cyfrowo, więc SmartScreen może ostrzec.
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
- Głos jest rozpoznawany na tym komputerze.
- Klucze API są w Menedżerze poświadczeń Windows, reszta w `%LOCALAPPDATA%\Hyperglide`.
- Dziennik błędów nie zapisuje poleceń ani treści ekranu.

## Warto wiedzieć

- Prawdziwe mikrofony, klipy Astry, OBS Studio, T3 Code i dostawcy z kluczem API wymagają jeszcze testów w codziennym użyciu. Zgłoszenia mile widziane.
- Okien uruchomionych jako administrator nie da się czytać ani klikać, dopóki Hyperglide sam nie działa jako administrator.
- Nagrywaniem steruje OBS Studio, a nie Screen Studio jak na Macu.
- Jeśli okna są puste, uruchom program z `--software-rendering`.

Informacje dla programistów są w [angielskim README](README.md#development).

## Kontakt

- **Discord:** `cryvie`
- **E-mail:** [cryvie@outlook.com](mailto:cryvie@outlook.com)
- **Błędy i pomysły:** [zgłoszenia na GitHubie](https://github.com/CRYVIE-TV/hyperglide-For-Windows/issues)

## Licencja

[MIT](LICENSE). Podziękowania dla autorów [Hyperglide](https://github.com/Szewowsky/Hyperglide) i [Glide](https://github.com/kendrekaran/glide). Biblioteki i modele mowy: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
