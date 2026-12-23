# Jarvis 3D na pulpicie: holograficzna kula

Decyzja z 23.12.2026: Jarvis to **sama kula ze światła**, bez postaci, twarzy i ust. Jest kulą od pierwszej chwili i w każdym stanie.

## Wygląd

- Powłoki z łuków i punktów obracają się jedna w drugiej wokół jasnego rdzenia, dookoła są pierścienie ze skalą.
- Kolor pomarańczowo-złoty. Projekt jest własny i powstaje w całości z kodu (`src/Hyperglide.Avatar/Jarvis.hlsl`), bez cudzych modeli i grafik, więc może być w publicznym repozytorium.
- Przygaszone szkło w środku sprawia, że kulę widać też na białej stronie.

| Stan | Co robi kula |
|---|---|
| Słucha | Rozsuwa się, fale biegną do środka |
| Myśli lub pracuje | Obraca się szybciej, zwraca się ku klikanemu miejscu |
| Mówi | Rdzeń i powierzchnia pulsują z głosem: osobno głośność, tony niskie i wysokie |
| Pyta o zgodę | Zatrzymuje się, układa w równe linie, żółty kolor i podpis |
| Błąd | Na chwilę czerwona i przygaszona, z podpisem |
| Gotowe | Jeden krąg światła na zewnątrz |
| Rozmowa przez telefon | Przygaszona, z podpisem; nie pulsuje |
| Czeka | Znika; można włączyć, żeby zostawała |

Kolor nigdy nie jest jedynym znakiem.

## Technika

- Osobny program `Hyperglide.Avatar.exe` ze zwykłymi uprawnieniami. Dostaje tylko stan, głośność głosu i miejsce kliknięcia, nigdy treści rozmów ani ekranu. Jego awaria nie zatrzymuje Hyperglide.
- Direct3D 11 i DirectComposition (Vortice, MIT). Kliknięcia przechodzą przez okno, nagrania i zrzuty go nie zawierają.
- Prawy dolny róg głównego monitora, 300 px. Z wciśniętym Ctrl można kulę przeciągnąć; miejsce zostaje zapamiętane.
- Odsuwa się, gdy Jarvis klika tam, gdzie stoi.
- 60 klatek, gdy mówi, 30, gdy słucha lub pracuje, 15 w spoczynku, 0, gdy jej nie widać.
- Znika w każdym pełnym ekranie i przy programach z listy; jej proces się wtedy kończy i wraca około 10 s później.
- Bez „płynnych animacji” kula stoi spokojnie.

## Zużycie

| | Cel | Zmierzone (RTX 5070 Ti, 300 px) |
|---|---|---|
| GPU podczas mówienia | poniżej 4% | 0,7% |
| GPU, gdy jej nie widać | poniżej 1% | 0% |
| Pamięć karty | poniżej 150 MB | 13 MB |
| RAM | poniżej 120 MB | 78 MB |

## Etapy

0. Okno, kula i pomiar. **Gotowe.**
1. Podłączenie do Hyperglide: stany, głos, ustawienia.
2. Zachowanie: spojrzenie i odsuwanie się, pełny ekran, lista programów, telefon.
3. Wydanie: testy, opis, licencje. Domyślnie wyłączone dla innych.
