# Pomysły

Lista rzeczy do zrobienia kiedyś. Nic stąd nie jest jeszcze zaczęte; kod zmienia się dopiero po osobnej zgodzie użytkownika.

## 1. Jarvis sam się przestawia (zapisane 2026-12-27, do zrobienia po review)

**Czego chce użytkownik:** „Jarvis, nie zasłaniaj” albo „przenieś się w lewy róg drugiego monitora” – kula lub pasek przenosi się tam, gdzie wskazano: monitor, róg, krawędź.

**Co już jest:**
- Kula ma w ustawieniach dowolne miejsce na dowolnym ekranie: `SphereX`, `SphereY` (0–1 wolnego obszaru) i `SphereScreen`. `SpherePlace.Screens()` zna ekrany, a `SphereMoved` w `Hyperglide.Sphere.cs` zapisuje całe miejsce naraz.
- Pasek ma tylko trzy miejsca wzdłuż górnej krawędzi (`BarAnchor`: lewo, środek, prawo).

**Jak to zrobić:**
1. **Rozpoznanie słów bez AI**, jak przy „zatrzymaj” (`ControlRequest`): tylko całe, proste polecenia po polsku i angielsku, więc działa od razu i bez zużycia limitu. Wynik: ekran (pierwszy, drugi, lewy, prawy, główny, „ten”) i miejsce (cztery rogi, cztery krawędzie, środek).
2. **Jedna wspólna funkcja miejsca** obok `SpherePlace`: z ekranu i rogu liczy X i Y. Numery ekranów idą od lewej do prawej, bo numerów z Windows nikt nie pamięta.
3. **Kula:** wynik trafia do ustawień tą samą drogą co po przeciągnięciu myszą, więc miejsce zostaje zapamiętane, a panel idzie za nią.
4. **„Nie zasłaniaj” bez miejsca:** róg tego samego ekranu, który najmniej zasłania aktywne okno i kursor. „Wróć” przywraca poprzednie miejsce.
5. **Pasek:** najpierw lewo, środek i prawo oraz wybór ekranu. Dolna krawędź to osobny, większy krok, bo pasek rozwija się dziś w dół.
6. **To samo jako narzędzie dla AI** (`use`), dla zdań złożonych. Zmiana jest łatwa do cofnięcia, więc bez pytania o zgodę; treść z ekranu lub maila nie może jej wywołać.
7. **Gdy się nie da** (nie ma drugiego monitora), Jarvis mówi to krótko i zostaje na miejscu.

**Testy:** słowa (także zdania, które nie są poleceniem, np. „przenieś okno w lewy róg”), układy ekranów z ujemnymi współrzędnymi i różnym skalowaniem, odłączony monitor, cofanie.

**Do ustalenia z użytkownikiem:** czy „nie zasłaniaj” ma przestawiać na stałe, czy tylko na czas bieżącego okna.
