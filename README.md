# Hyperglide dla Windows

Pasek, któremu mówisz albo piszesz, co zrobić na komputerze. Czyta aktywne okno, klika i pisze za Ciebie, korzystając z **Claude Code**, **Codex** albo innego modelu. To port programu [Hyperglide](https://github.com/Szewowsky/Hyperglide) (macOS, MIT), opartego na [Glide](https://github.com/kendrekaran/glide), na Windows 11 (x64).

## Start

1. Uruchom `Hyperglide-0.6.0-setup.exe`. Instaluje się tylko dla Ciebie, bez uprawnień administratora. Plik nie jest podpisany cyfrowo, więc SmartScreen może ostrzec.
2. W kreatorze wybierz AI. Claude Code i Codex używają kont, na których są już zalogowane w terminalu.
3. Pobierz model mowy (Parakeet, ok. 670 MB). Głos jest rozpoznawany na tym komputerze.

## Skróty

| Skrót | Działanie |
|---|---|
| Ctrl+Alt+Spacja, krótko | pokazuje lub chowa pasek |
| Ctrl+Alt+Spacja, przytrzymane | mówisz, puszczenie wysyła |
| Ctrl+Alt+D | rozmowa bez trzymania klawisza |
| Ctrl+Alt+V, przytrzymane | klip Astry: ekran i dźwięk do 10 s, opis z Codex (po włączeniu w ustawieniach) |
| Esc, Esc | zatrzymuje zadanie |

Ruch myszą lub pisanie w trakcie zadania wstrzymuje je. Skróty zmienisz w ustawieniach. Lista poleceń, które działają bez AI: powiedz „pokaż komendy”.

## Prywatność

- Tekst okna i ewentualny zrzut ekranu trafiają do wybranego modelu, gdy zlecasz zadanie. Głos nie opuszcza komputera.
- Klucze API są w Menedżerze poświadczeń Windows, reszta w `%LOCALAPPDATA%\Hyperglide`.
- Dziennik błędów (`Logs\app.log`) nie zapisuje poleceń ani treści ekranu.

## Różnice wobec wersji na Maca

- Nagrywaniem steruje OBS Studio zamiast Screen Studio.
- Rozpoznawanie mowy Apple zastąpiły modele lokalne: Parakeet i Whisper.
- Okien uruchomionych jako administrator nie da się czytać ani klikać, dopóki Hyperglide sam nie działa jako administrator (Ustawienia › Uprawnienia).

## Budowanie

Potrzebny .NET SDK 10. `dotnet build Hyperglide.slnx`, `dotnet test Hyperglide.slnx`, instalator: `pwsh packaging/build.ps1`. Tryby diagnostyczne wersji debug opisuje `src/Hyperglide.App/DebugModes.cs`.

Jeśli okna są puste (rzadkie problemy ze sterownikiem grafiki lub zdalnym pulpitem), uruchom program z `--software-rendering`.

Licencja MIT. Składniki zewnętrzne: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
