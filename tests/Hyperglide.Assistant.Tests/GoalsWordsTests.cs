using Hyperglide.Assistant.Goals;
namespace Hyperglide.Assistant.Tests;

public sealed class GoalsWordsTests : IDisposable
{
    private readonly GoalsRig rig = new();
    public void Dispose() => rig.Dispose();
    private static GoalWish? Of(string said) => GoalWords.Of(said, InitiativeRig.At(3, 4, 10), InitiativeRig.Warsaw);

    [Theory]
    [InlineData("Mój cel: nauczyć się hiszpańskiego do czerwca, bo jadę do Peru", "Nauczyć się hiszpańskiego", "jadę do Peru", "2026-06-01")]
    [InlineData("Jarvis, mój nowy cel: przebiec maraton do końca roku.", "Przebiec maraton", "", "2026-12-31")]
    [InlineData("Moim celem jest przeczytać dwadzieścia książek w tym roku", "Przeczytać dwadzieścia książek w tym roku", "", null)]
    [InlineData("mój cel to schudnąć do 80 kg do końca maja", "Schudnąć do 80 kg", "", "2026-05-31")]
    [InlineData("dodaj cel nauczyć się pływać", "Nauczyć się pływać", "", null)]
    [InlineData("dodaj nowy cel: remont łazienki do 15 maja 2027", "Remont łazienki", "", "2027-05-15")]
    [InlineData("dodaj cel do czerwca nauczyć się pływać", "Nauczyć się pływać", "", "2026-06-01")]
    [InlineData("Chcę do czerwca nauczyć się grać na gitarze, zapisz to jako mój cel", "Nauczyć się grać na gitarze", "", "2026-06-01")]
    [InlineData("Chcę nauczyć się grać na gitarze. Dodaj to do moich celów.", "Nauczyć się grać na gitarze", "", null)]
    [InlineData("zapisz jako cel: rzucić palenie, żeby lepiej się czuć", "Rzucić palenie", "lepiej się czuć", null)]
    [InlineData("My goal is to learn Spanish by June because I am moving to Madrid", "Learn Spanish", "I am moving to Madrid", "2026-06-01")]
    [InlineData("my goal: run a marathon by the end of the year", "Run a marathon", "", "2026-12-31")]
    [InlineData("add a new goal to write a novel by 5 September", "Write a novel", "", "2026-09-05")]
    [InlineData("I want to read more books, save it as my goal", "Read more books", "", null)]
    [InlineData("Add a goal: save for a house by 2028-01-31", "Save for a house", "", "2028-01-31")]
    public void AGoalIsReadWithItsReasonAndDay(string said, string name, string why, string? date) =>
        Assert.Equal(new GoalWish.Add(name, why, date is null ? null : DateOnly.Parse(date)), Of(said));

    [Fact] public void WhatIsSaidOfAGoalIsRead()
    {
        Assert.Equal(new GoalWish.Note("hiszpański", "zrobiłem 3 lekcje", false), Of("zrobiłem 3 lekcje w celu hiszpański"));
        Assert.Equal(new GoalWish.Note("hiszpański", "Przeszłam pierwszy poziom", true), Of("Przeszłam pierwszy poziom w moim celu hiszpański."));
        Assert.Equal(new GoalWish.Note("maraton", "10 km bez przerwy", true), Of("postęp w celu maraton: 10 km bez przerwy"));
        Assert.Equal(new GoalWish.Note("Spanish", "I did two lessons", true), Of("I did two lessons for my Spanish goal"));
        Assert.Equal(new GoalWish.Note("learn Spanish", "I've finished the first book", true), Of("I've finished the first book for my goal to learn Spanish"));
        Assert.Equal(new GoalWish.Step("maraton", "kupić buty", new(2026, 3, 6)), Of("dodaj krok kupić buty do celu maraton do piątku"));
        Assert.Equal(new GoalWish.Step("marathon", "buy shoes", new(2026, 3, 5)), Of("add a step to buy shoes by tomorrow to my marathon goal"));
        foreach (var (said, state) in new[] { ("wstrzymaj cel maraton", GoalState.Paused), ("wznów mój cel maraton", GoalState.Active), ("osiągnęłam cel maraton!", GoalState.Reached), ("oznacz cel maraton jako osiągnięty", GoalState.Reached), ("rezygnuję z celu maraton", GoalState.Dropped),
            ("pause my goal maraton", GoalState.Paused), ("resume the maraton goal", GoalState.Active), ("I've reached my maraton goal", GoalState.Reached), ("mark my goal maraton as done", GoalState.Reached), ("give up on my goal maraton", GoalState.Dropped) }) Assert.Equal(new GoalWish.Turn("maraton", state), Of(said));
        foreach (var said in new[] { "usuń cel maraton", "delete my maraton goal" }) Assert.Equal(new GoalWish.Remove("maraton"), Of(said));
        foreach (var said in new[] { "co dalej z maraton", "Co dalej z celem maraton?", "what's next with my maraton goal?", "what is the next step for maraton" }) Assert.Equal(new GoalWish.Next("maraton"), Of(said));
        foreach (var said in new[] { "jak idą moje cele", "Jak mi idą cele?", "co z moimi celami", "co dalej z moimi celami?", "przegląd celów", "how are my goals going?", "review my goals", "goal review" }) Assert.IsType<GoalWish.Look>(Of(said));
        foreach (var said in new[] { "pokaż moje cele", "jakie mam cele?", "what are my goals?", "list all my goals" }) Assert.IsType<GoalWish.List>(Of(said));
        Assert.Equal(new GoalWish.Plan(DayOfWeek.Saturday, new(10, 0)), Of("ustaw przegląd celów na sobotę o 10"));
        Assert.Equal(new GoalWish.Plan(DayOfWeek.Monday, new(18, 30)), Of("przegląd celów w każdy poniedziałek o 18:30"));
        Assert.Equal(new GoalWish.Plan(DayOfWeek.Friday, new(19, 0)), Of("set the goal review to Friday at 7 pm"));
        Assert.Equal(new GoalWish.Plan(DayOfWeek.Tuesday, null), Of("move my goal review to Tuesday"));
        Assert.Equal(new GoalWish.Switch(false), Of("wyłącz przegląd celów")); Assert.Equal(new GoalWish.Switch(true), Of("turn on the goal review"));
    }

    public static readonly string[] OrdinaryPolish =
    [
        "celuję w dobrą ocenę", "w tym celu otwórz przeglądarkę", "chcę kupić bilet", "chcę kupić bilet do Krakowa do piątku", "otwórz projekt w Visual Studio", "projekt", "zapisz projekt", "nowy projekt", "co dalej", "co dalej z tym", "co dalej z raportem", "co dalej robić",
        "zrobiłem zakupy w celu przygotowania obiadu", "zrobiłem listę w celu zakupu mebli", "zrobiłem zrzut ekranu w celu pokazania błędu", "dodaj cel podróży do nawigacji", "dodaj cel w Duolingo", "dodaj cel do mapy", "dodaj cel sprzedażowy do arkusza", "ustaw cel podróży", "zapisz cel spotkania",
        "zapisz cel jako PDF", "jaki jest cel tej funkcji", "jaki jest cel spotkania?", "jaki jest mój cel", "mój cel to otworzyć ten plik", "mój cel to teraz znaleźć hotel", "moim celem jest wysłać dziś ofertę", "mój cel to zrobić raport, otwórz Excela", "mój cel", "cel", "cel uświęca środki", "wstrzymaj cel drona",
        "usuń cel z mapy", "usuń cel", "osiągnąłem cel", "wznów", "wstrzymaj zadanie", "wstrzymaj muzykę", "wznów pobieranie", "porzuć zmiany", "chcę nauczyć się hiszpańskiego do czerwca", "chcę schudnąć", "planuję wyjazd do Włoch", "napisz do Ani, że mój cel to maraton", "napisz: mój cel to maraton",
        "wyszukaj cele zrównoważonego rozwoju", "pokaż cele", "pokaż cele sprzedażowe", "jak idą sprawy", "jak ci idzie", "przejrzyj cele w dokumencie", "dodaj krok do instrukcji", "dodaj krok trzeci do listy", "dodaj krok do celu", "przypomnij mi o celu jutro o 9", "przeczytałem wiadomość", "chciałem kupić bilet w celu wyjazdu",
        "zrób prezentację o celach firmy", "celem projektu jest oszczędność", "cel: sprzedaż 100 sztuk w arkuszu", "zapomniałem o celu", "tak", "nie", "nie teraz", "przypomnij mi", "zrób to", "włącz przegląd zdjęć", "przegląd celów kwartalnych w pliku", "co to jest cel SMART?", "mam cel w życiu", "dojechałem do celu",
    ];
    public static readonly string[] OrdinaryEnglish =
    [
        "I want to buy a ticket", "I want to buy a ticket by Friday", "I want to learn Spanish by June", "what is the goal of this function", "what's the goal?", "what's my goal", "who scored the goal", "show me the goal of the match", "set a goal of 10000 steps in the Fitbit app", "add goal line to the slide", "add a goal keeper to the table",
        "my goal is clear", "my goal is simple", "my goal is to open this file", "my goal is to get this done today", "my goal is to fix the bug, can you help me", "my goal is to send the report, open Outlook", "my goal", "goal", "goals", "goals in life", "to that end open the browser", "for this purpose open Excel", "aim for the top",
        "open the project", "new project", "save the project", "project", "what's next", "what is next", "what's next with that", "what's next on the calendar", "what's next for the report", "what's the next step", "pause", "pause the music", "pause the download", "resume", "resume the video", "resume the task", "drop the file here", "drop the table",
        "delete the goal", "delete the last line", "remove the goal from the slide", "mark it as done", "mark the task as done", "I've reached the end", "I did the dishes", "I did it for my mother", "I need more time for my goal", "I have no time for my goal running", "I scored a goal in the game", "I have to do it for my goal", "write that my goal is to win",
        "type my goal is to win", "search for goal setting", "how is it going", "how are you doing", "review my document", "review the goals in the document", "list my files", "show my reminders", "what goals does the company have", "add a step", "add a step to the recipe", "add a step to the plan: buy milk", "add it to my list", "save it as a PDF",
        "keep it as a draft", "yes", "no", "not now", "later", "remind me", "do it", "turn on the light", "give up", "note: my car needs oil", "I think that goal was great", "I will work for the goal",
    ];
    [Fact] public void OrdinarySentencesGoOnToTheAssistant()
    {
        Assert.True(OrdinaryPolish.Length >= 60 && OrdinaryEnglish.Length >= 60);
        rig.Say("mój cel: przebiec maraton"); rig.Say("my goal: learn Spanish"); rig.Say("mój cel: zakup mieszkania"); rig.Host.Features!.TaskBegan("x");
        var before = System.Text.Json.JsonSerializer.Serialize(rig.It.Data);
        foreach (var said in OrdinaryPolish.Concat(OrdinaryEnglish)) Assert.False(rig.It.Take(said, InputSource.Voice), said);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(rig.It.Data));
    }

    [Theory, InlineData("do 5 marca", "2026-03-05"), InlineData("do 3 marca", "2027-03-03"), InlineData("do marca", "2027-03-01"), InlineData("do końca marca", "2026-03-31"), InlineData("do końca miesiąca", "2026-03-31"), InlineData("do końca tygodnia", "2026-03-08"), InlineData("do środy", "2026-03-11"),
        InlineData("do 15.05", "2026-05-15"), InlineData("by May 5th, 2027", "2027-05-05"), InlineData("by June 2027", "2027-06-01"), InlineData("by the end of 2027", "2027-12-31"), InlineData("do końca 2025", null), InlineData("do 31 czerwca", null), InlineData("do 80 kg", null), InlineData("do 29 lutego", "2028-02-29")]
    public void ADayIsTheNextOneOfThatName(string words, string? day) => Assert.Equal(day is null ? null : DateOnly.Parse(day), GoalDates.Split("Coś " + words, new(2026, 3, 4)).Day);

    [Fact] public void AGoalIsFoundWhateverTheEndingOfItsWords()
    {
        Goal[] goals = [new() { Name = "Nauczyć się hiszpańskiego" }, new() { Name = "Hiszpański film po polsku" }, new() { Name = "Maraton" }];
        Assert.Equal(goals[2], Assert.Single(GoalWords.Find("maratonem", goals)));
        Assert.Equal(2, GoalWords.Find("hiszpańskim", goals).Count);
        Assert.Equal(goals[0], Assert.Single(GoalWords.Find("nauczyć się hiszpańskiego", goals)));
        Assert.Empty(GoalWords.Find("tym", goals)); Assert.Empty(GoalWords.Find("", goals));
    }
}
