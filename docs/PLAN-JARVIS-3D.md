# Plan: Jarvis 3D na pulpicie

Stan: 23.12.2026. To tylko plan, w kodzie nic nie zmieniono. Liczby oznaczone „cel” trzeba dopiero zmierzyć.

## W skrócie

- **Polecam wygląd A (holograficzne popiersie)**: najlepiej pasuje do głosu Jarvisa, jest lekki i nie wymaga cudzego modelu postaci.
- **Technika:** osobny mały program obok Hyperglide, rysujący przez Direct3D 11 w przezroczystym oknie. Gdy się zawiesi, Hyperglide działa dalej.
- **W grach znika całkowicie**, razem z procesem, więc nie zajmuje karty graficznej.
- Zaczynamy od próby z kulą zamiast postaci. Ona pokaże, czy okno, ruch i zużycie są w porządku, zanim powstanie model.

## 1. Wygląd: trzy propozycje

| | A. Holograficzne popiersie | B. Rdzeń energii | C. Cała postać |
|---|---|---|---|
| Co widać | Głowa i ramiona ze światła, linii i cząstek; własny projekt | Kula z pierścieniami, bez twarzy | Kamerdyner w garniturze, stylizowany |
| Usta i mimika | Tak, proste i czytelne | Nie; pulsuje w rytm głosu | Pełne |
| Bycie „kompanem” | Duże | Małe | Największe |
| Ilość pracy | Średnia | Mała | Duża |
| Ryzyko | Twarz musi wyglądać celowo, nie jak błąd | Szybko się nudzi | Sztuczny ruch, cięższy model, cudze licencje |

Kula z B może być stanem spoczynku dla A: Jarvis „składa się” z niej, gdy się odzywa. Praca nad B więc się nie marnuje.

## 2. Technologia 3D na Windows

| Sposób | Za | Przeciw |
|---|---|---|
| **Direct3D 11 z C# (Vortice) + SharpGLTF** | Ten sam język co reszta, mało pamięci, pełna kontrola nad liczbą klatek | Cieniowanie, szkielet i mimikę trzeba napisać |
| WebView2 + three.js + three-vrm | Gotowa obsługa postaci VRM (materiały, włosy, ubranie) | Cała przeglądarka w pamięci; zgłaszane kłopoty z przezroczystością i mignięcie przy starcie |
| Unity lub Godot jako osobny program | Najwięcej gotowych narzędzi | Duży plik, osobne środowisko pracy, trudniej wszystko wyciszyć |
| WPF Viewport3D | Już jest | Brak własnych shaderów na modelu i mimiki: za słabe |

**Polecam** pierwszy sposób dla A i B. Dla C lepszy jest drugi, bo three-vrm robi za nas większość pracy przy postaci.

## 3. Przezroczyste okno

- Okno bez powierzchni przekierowania (`WS_EX_NOREDIRECTIONBITMAP`), obraz przez `CreateSwapChainForComposition` i DirectComposition, z przezroczystością każdego piksela. Bez `WS_EX_LAYERED`.
- Zawsze na wierzchu, bez miejsca na pasku zadań i w Alt+Tab, nigdy nie zabiera klawiatury.
- Domyślnie kliknięcia przechodzą przez nie. Przesuwanie po przytrzymaniu Ctrl albo po „odblokuj” w menu.
- **Niewidoczne dla samego Jarvisa:** zrzuty, z których czyta ekran, mają je pomijać, jak dziś pasek. Hyperglide nie może też kliknąć we własną postać.
- Zapamiętuje monitor i róg, odsuwa się, gdy zasłania miejsce, w którym Jarvis właśnie klika.
- Program postaci ma zwykłe uprawnienia. Dostaje od Hyperglide tylko: stan, głośność, kształt ust i emocję. Nigdy treści rozmów ani ekranu.

## 4. Usta zgodne z głosem

Hyperglide sam tworzy głos, więc zna dźwięk, zanim zabrzmi.

1. **Najpierw:** otwarcie ust z głośności, kształt z barwy dźwięku. Działa też dla polskiego głosu Windows.
2. **Potem:** kształty z głosek. Potrzebne są pięć ust „aa, ih, ou, ee, oh” (te same nazwy ma format VRM). Kokoro liczy czas każdej głoski, a inne wydania modelu go podają; **nie potwierdziłem, czy podaje go nasz silnik sherpa-onnx**. Jeśli nie, czas dzielimy według listy głosek i korygujemy głośnością.
3. Zegarem jest odtwarzany dźwięk, nie zegar ekranu. Cel: różnica poniżej 80 ms. Gdy wejdziesz Jarvisowi w słowo, usta zamykają się od razu.
4. Gdy mówi przez telefon, postać na pulpicie milczy i pokazuje „rozmawiam przez telefon”.

## 5. Mimika i animacje

| Stan Hyperglide | Co robi |
|---|---|
| Czeka | Oddech, mruganie, drobne ruchy głowy; po minucie przechodzi w kulę |
| Słucha | Patrzy na Ciebie, lekko się pochyla |
| Myśli lub pracuje | Wzrok w stronę klikanego miejsca, wolny ruch pierścieni |
| Mówi | Usta, brwi, małe gesty głowy |
| Pyta o zgodę | Wyraźna zmiana koloru, czeka bez ruchu |
| Błąd | Krótkie spojrzenie w dół, bez dramatu |
| Gotowe | Skinienie |

Ruchy z programu (oddech, mruganie, wzrok) mieszają się z krótkimi animacjami. Ustawienie „płynne animacje” ma działać i tutaj; przy ograniczonym ruchu zostaje spokojna postać. Kolor nigdy nie jest jedynym znakiem.

## 6. Karta graficzna i pamięć

Twój komputer: RTX 5070 Ti (16 GB), i7-14700F, 32 GB RAM, 2560 × 1440 przy 239 Hz. Mocy jest dużo, więc ważniejsze są cisza, ciepło i gry.

| Cel do zmierzenia | A i B | C przez WebView2 |
|---|---|---|
| GPU w spoczynku | poniżej 1% | poniżej 3% |
| GPU podczas mówienia | poniżej 4% | poniżej 8% |
| Pamięć karty | poniżej 150 MB | poniżej 400 MB |
| RAM | poniżej 120 MB | poniżej 450 MB |

- 60 klatek podczas mówienia, 30 gdy słucha, 10–15 w spoczynku, 0 gdy nic się nie zmienia, jest zasłonięty albo ekran jest wyłączony. Nigdy 239.
- Przekroczony cel oznacza prostszy model, nie wyższy limit.

## 7. Gry

- Hyperglide już rozpoznaje pełny ekran (`Presence.IsFullScreen`, `SHQueryUserNotificationState`). To za mało dla gier w oknie bez ramek, więc dochodzi porównanie okna z rozmiarem monitora i lista programów, którą uzupełniasz.
- Gdy gra się zaczyna: postać znika i jej proces się kończy. Wraca około 10 s po grze. Głos działa bez niej.
- Film na pełnym ekranie: tak samo.
- **Gry z ochroną przed oszustami:** nic nie wstrzykujemy i nie rysujemy w grze, ale okno zawsze na wierzchu może budzić podejrzenia. Dlatego koniec procesu, nie samo ukrycie.

## 8. Licencje

| Źródło | Co wiadomo | Wniosek |
|---|---|---|
| Własny model (Blender) | Prawa są Twoje | **Najlepsze dla A i B**; można go dać do publicznego repozytorium |
| VRoid Studio | Wytyczne pozwalają używać i sprzedawać wyeksportowane modele, chyba że przy danym elemencie zapisano inaczej | Dobre dla C; styl anime |
| MetaHuman | Od czerwca 2025 według prasy branżowej można go używać w innych silnikach; darmowy przy przychodzie poniżej 1 mln USD | Realistyczny, ale ciężki; przed użyciem przeczytać aktualną umowę |
| Ready Player Me | Publiczna usługa zamknięta 31.01.2026 | Odpada |
| Mixamo (animacje) | Wolno używać w produkcie; nie wolno rozdawać samych plików | Nie do publicznego repozytorium |
| three-vrm, SharpGLTF | MIT | Można; dopisać do `THIRD_PARTY_NOTICES.md` |
| Vortice | Nie sprawdziłem licencji | Sprawdzić w etapie 0 |

**Wygląd musi być własny.** Repozytorium jest publiczne, a postać i nazwa z filmów należą do Marvela/Disneya. Bez kopiowania filmowego hologramu, twarzy aktora i logo. Nie znalazłem oficjalnych zasad Disneya dla takich projektów. To nie jest porada prawna.

## 9. Etapy

Po każdym etapie możesz powiedzieć „stop” i zostaje coś, co działa.

0. **Próba.** Przezroczyste okno ze świecącą kulą, przenikanie kliknięć, znikanie w grze, pomiar zużycia. Sprawdzenie czasów głosek i licencji. *Warunek przejścia dalej: cele z punktu 6 i brak wpływu na grę.*
1. **Rdzeń (B).** Stany z punktu 5 jako ruch i światło, pulsowanie z głosem, ustawienia: włącz, rozmiar, miejsce, przezroczystość.
2. **Popiersie (A).** 2–3 szkice do wyboru, potem model, shader hologramu, przejście z kuli.
3. **Usta i mimika.** Najpierw z głośności, potem z głosek.
4. **Zachowanie.** Wzrok, odsuwanie się, lista gier, telefon, dwa monitory.
5. **Wydanie.** Testy, pomiar przez kilka godzin, opis, licencje. Domyślnie wyłączone dla innych.

**Testy:** ten sam dźwięk daje te same kształty ust; stany nie zacinają się przy przerwaniu; proces znika przy pełnym ekranie; zrzut dla Jarvisa nie zawiera postaci; awaria postaci nie zatrzymuje Hyperglide.

## 10. Pytania do Ciebie

1. Który wygląd: **A (polecam)**, B czy C?
2. Twarz ludzka, maska czy coś abstrakcyjnego? Kolor niebieski, bursztynowy czy pomarańczowy jak Hyperglide?
3. Gdzie ma stać i jak duży: róg głównego monitora (polecam), drugi monitor?
4. Zawsze widoczny czy tylko, gdy słucha, mówi lub pracuje (polecam)?
5. Ma znikać w każdym pełnym ekranie, także przy filmach (polecam)?
6. Czy ma być widoczny na nagraniach i streamach? Domyślnie nie.
7. Czy model ma trafić do publicznego repozytorium, czy zostać tylko u Ciebie?
8. Robisz model sam lub zamawiasz u grafika, czy mam przygotować prostszy, tworzony z kodu?

## Źródła

- Okno i obraz: [CreateSwapChainForComposition](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgifactory2-createswapchainforcomposition), [Kenny Kerr, MSDN Magazine](https://msdn.microsoft.com/en-us/magazine/dn745861.aspx), [Vortice.DirectComposition](https://www.nuget.org/packages/Vortice.DirectComposition)
- WebView2: [DefaultBackgroundColor](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2controller.defaultbackgroundcolor), [zgłoszenie o mignięciu i przezroczystości](https://github.com/MicrosoftEdge/WebViewFeedback/issues/196)
- Modele: [three-vrm](https://github.com/pixiv/three-vrm/), [SharpGLTF](https://github.com/VPenades/SharpGLTF), [wyrazy twarzy VRM (opis wtórny)](https://www.tripo3d.ai/blog/vrm-format)
- Głoski: [Kokoro w sherpa-onnx](https://k2-fsa.github.io/sherpa/onnx/tts/pretrained_models/kokoro.html), [HeadTTS](https://unpkg.com/@met4citizen/headtts@1.0.0/README.md), [KokoroSharp](https://github.com/Lyrcaxis/KokoroSharp)
- Licencje: [VRoid Studio](https://vroid.com/en/studio/guidelines), [MetaHuman](https://www.metahuman.com/en-US/license), [CG Channel o zmianie](https://www.cgchannel.com/2025/06/you-can-now-sell-metahumans-or-use-them-in-unity-or-godot/), [Mixamo FAQ](https://helpx.adobe.com/en/creative-cloud/faq/mixamo-faq.html), [Mixamo: pliki źródłowe](https://community.adobe.com/t5/mixamo-discussions/mixamo-faq-licensing-royalties-ownership-eula-and-tos/td-p/13234775), [koniec Ready Player Me](https://avatarsdk.com/blog/2026/08/31/avatar-platforms-2026-whos-alive-whos-gone/)

Artykuły czytałem w streszczeniach wyszukiwarki, nie w całości. Umowy licencyjne trzeba przeczytać przed użyciem modelu.
