using Hyperglide.Assistant.Research;
namespace Hyperglide.Assistant.Tests;

public sealed class ResearchRequestTests
{
    [Theory]
    [InlineData("Sprawdź w internecie, ile kosztuje bilet do kina", "ile kosztuje bilet do kina")]
    [InlineData("hej Jarvis, sprawdz w necie kiedy jest przesilenie zimowe", "kiedy jest przesilenie zimowe")]
    [InlineData("Czy możesz sprawdzić w internecie, kto wygrał Wimbledon?", "kto wygrał Wimbledon")]
    [InlineData("Poszukaj informacji o historii Gdańska.", "historii Gdańska")]
    [InlineData("znajdź mi informacje na temat pomp ciepła", "pomp ciepła")]
    [InlineData("Poszukaj w internecie informacji o pompach ciepła", "informacji o pompach ciepła")]
    [InlineData("wyszukaj przepis na sernik w internecie", "przepis na sernik")]
    [InlineData("Dowiedz się, kiedy powstał Uniwersytet Jagielloński", "kiedy powstał Uniwersytet Jagielloński")]
    [InlineData("zrób research na temat paneli słonecznych, proszę", "paneli słonecznych")]
    [InlineData("sprawdź w internecie, jak odzyskać usunięte pliki", "jak odzyskać usunięte pliki")]
    [InlineData("Look up the height of Rysy", "the height of Rysy")]
    [InlineData("Jarvis, please find out when the next solar eclipse is", "when the next solar eclipse is")]
    [InlineData("look online for the best sourdough recipe", "the best sourdough recipe")]
    [InlineData("Search the web for electric car range tests", "electric car range tests")]
    [InlineData("can you find information about heat pumps?", "heat pumps")]
    [InlineData("check on the internet whether Pluto is a planet", "whether Pluto is a planet")]
    [InlineData("look the capital of Peru up", "the capital of Peru")]
    [InlineData("research solid state batteries", "solid state batteries")]
    public void AClearRequestIsTaken(string input, string question) => Assert.Equal(new(ResearchWish.Ask, question), ResearchRequest.Of(input));

    [Theory]
    [InlineData("sprawdź pogodę w aplikacji")] [InlineData("sprawdź pogodę")] [InlineData("poszukaj pliku z umową")] [InlineData("znajdź mi na dysku zdjęcia z wakacji")] [InlineData("poszukaj informacji o fakturze w mailach")]
    [InlineData("znajdź informacje o systemie")] [InlineData("poszukaj informacji o Kowalskim w moich notatkach")] [InlineData("poszukaj wiadomości o urodzinach")] [InlineData("sprawdź to w internecie")] [InlineData("sprawdź w internecie")]
    [InlineData("sprawdź w internecie tekst, który mam na ekranie")] [InlineData("sprawdź w internecie ten błąd")] [InlineData("poszukaj w internecie butów i kup najtańsze")] [InlineData("wyszukaj w internecie przepis i zapisz go w notatniku")]
    [InlineData("poszukaj w internecie w przeglądarce hoteli")] [InlineData("sprawdź w sieci firmowej, czy działa drukarka")] [InlineData("dowiedz się, co on napisał w mailu")] [InlineData("dowiedz się, dlaczego mój komputer jest wolny")] [InlineData("czy internet działa?")]
    [InlineData("włącz internet")] [InlineData("napisz do Ani, żeby sprawdziła w internecie godziny otwarcia")] [InlineData("jak się masz?")] [InlineData("wygoogluj koty")]
    [InlineData("look up")] [InlineData("look it up")] [InlineData("look up at the top of the screen")] [InlineData("look up John in my contacts")] [InlineData("find out why my PC is slow")] [InlineData("find out what it says here")] [InlineData("find the file about heat pumps")]
    [InlineData("find information about the budget in the document")] [InlineData("research papers folder, open it")] [InlineData("search the web for shoes and buy the cheapest")] [InlineData("look online for this error")] [InlineData("check this online")] [InlineData("open the internet settings")]
    [InlineData("show me the file")] [InlineData("look out the window")] [InlineData("find Anna's number")] [InlineData("tell Anna to look up the train times")] [InlineData("search the web for cats in the browser")] [InlineData("stop")]
    public void OrdinaryWordsGoOnToTheAssistant(string input) => Assert.Null(ResearchRequest.Of(input));

    /// <summary>As one speaks: without signs, about the PC, about somebody, or in the middle of other things.</summary>
    [Theory]
    [InlineData("check the internet connection")] [InlineData("check the internet speed")] [InlineData("check the web server")] [InlineData("search the web history")] [InlineData("check online status")] [InlineData("check online banking")]
    [InlineData("check if anna is online")] [InlineData("find out who is online")] [InlineData("check whether the server is online")] [InlineData("sprawdź kto jest online")] [InlineData("sprawdź czy ania jest teraz online")] [InlineData("sprawdź status online")]
    [InlineData("check my bank account online")] [InlineData("sprawdź w internecie moje konto w banku")] [InlineData("sprawdź online czy mam zapłacone za prąd")] [InlineData("find my order online")] [InlineData("zobacz w internecie co z moją paczką")]
    [InlineData("find out more")] [InlineData("find out some more")] [InlineData("dowiedz się więcej")] [InlineData("find out why")] [InlineData("dowiedz się dlaczego")] [InlineData("find out what happened")] [InlineData("dowiedz się co się stało")] [InlineData("find out what's wrong")] [InlineData("dowiedz się co jest nie tak")]
    [InlineData("find out what time the meeting is")] [InlineData("dowiedz się o której jest spotkanie")] [InlineData("dowiedz się o której mam wizytę")] [InlineData("find out who called")] [InlineData("find out who is at the door")] [InlineData("find out what song is playing")] [InlineData("dowiedz się jaka piosenka leci")]
    [InlineData("dowiedz się dlaczego nie działa drukarka")] [InlineData("find out why the sound is gone")] [InlineData("dowiedz się czemu wifi nie działa")] [InlineData("poszukaj informacji o zamówieniu")] [InlineData("znajdź informacje o spotkaniu w piątek")] [InlineData("find information about the parcel")]
    [InlineData("research shows that sleep is important")] [InlineData("research is hard")] [InlineData("research team meets on monday")] [InlineData("research has shown nothing")] [InlineData("look what came up")] [InlineData("look who showed up")] [InlineData("look you messed up")] [InlineData("look here and stand up")]
    [InlineData("sprawdź w internecie godziny otwarcia i zadzwoń tam")] [InlineData("look up the recipe and print it")] [InlineData("sprawdź w necie cenę i skopiuj ją")] [InlineData("look up the date and remind me")] [InlineData("nie szukaj w internecie kotów")] [InlineData("don't look up anything")]
    [InlineData("przerwij")] [InlineData("stop please")] [InlineData("stop the music")] [InlineData("przestań mówić")] [InlineData("zatrzymaj nagrywanie")] [InlineData("co znalazłeś w plikach")] [InlineData("co nowego w internecie")] [InlineData("internet nie działa")] [InlineData("he will look up the train times")] [InlineData("I found it online yesterday")]
    [InlineData("pokaż źródła dźwięku")] [InlineData("poszukaj")] [InlineData("znajdź okno z pocztą")] [InlineData("szukaj na ekranie przycisku zapisz")] [InlineData("find the settings for sound")] [InlineData("look for the save button")]
    public void WhatIsSaidInPassingIsNotTaken(string input) => Assert.Null(ResearchRequest.Of(input));

    [Theory]
    [InlineData("sprawdź w internecie kiedy i gdzie jest mecz polska niemcy", "kiedy i gdzie jest mecz polska niemcy")] [InlineData("check on the internet when the next eclipse is", "when the next eclipse is")] [InlineData("search the internet about moisture in walls", "moisture in walls")]
    [InlineData("poszukaj w necie przepis na mojito", "przepis na mojito")] [InlineData("find out how tall the eiffel tower is", "how tall the eiffel tower is")]
    public void SpokenRequestsAreStillTaken(string input, string question) => Assert.Equal(new(ResearchWish.Ask, question), ResearchRequest.Of(input));

    [Theory]
    [InlineData("pokaż źródła", 1, "")] [InlineData("Jakie masz źródła?", 1, "")] [InlineData("show me the sources", 1, "")] [InlineData("what are your sources?", 1, "")]
    [InlineData("co znalazłeś?", 2, "")] [InlineData("co znalazłeś o pompach ciepła?", 2, "pompach ciepła")] [InlineData("What did you find about heat pumps?", 2, "heat pumps")] [InlineData("what have you found", 2, "")]
    [InlineData("przerwij szukanie", 3, "")] [InlineData("przestań szukać w internecie", 3, "")] [InlineData("stop the research", 3, "")] [InlineData("Stop searching.", 3, "")]
    public void QuestionsAboutAResearchAreKnown(string input, int wish, string text) => Assert.Equal(new((ResearchWish)wish, text), ResearchRequest.Of(input));

    [Fact] public void ALongTextTakesNoTime()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var part in new[] { "sprawdź w internecie ", "look up ", "a online ", "proszę ", "   " }) ResearchRequest.Of(string.Concat(Enumerable.Repeat(part, 500 / part.Length)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), clock.Elapsed.ToString());
    }
}
