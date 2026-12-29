namespace Hyperglide.Core.Tests;

public class SendOrderTests
{
    private static bool Covers(string words, string recipient, params string[] labels) => SendOrder.In(words).Any(o => o.Covers(recipient, labels));

    [Theory]
    [InlineData("napisz do Ani na Discordzie, że będę później", "@Ania"), InlineData("Napisz Ani że będę później", "Ania Kowalska"), InlineData("napisz na discordzie do Bartka: już jadę", "Bartek")]
    [InlineData("wyślij wiadomość do Pawła że już", "Paweł"), InlineData("wyślij Markowi \"cześć\"", "Marek"), InlineData("odpisz Magdzie, że tak", "Magda"), InlineData("powiedz Kasi, że już", "Kasia")]
    [InlineData("otwórz Discorda i napisz do Oli cześć", "Ola"), InlineData("Jarvis, napisz do Anny Nowak że ok", "Anna Nowak"), InlineData("napisz do Jana Kowalskiego że ok", "Jan Kowalski")]
    [InlineData("czy możesz napisać do Ewy, że ok", "Ewa"), InlineData("wyślij \"napisz do Bartka\" do Ani", "Ania"), InlineData("napisz do Karola, że ok", "Karol"), InlineData("napisz do Marii ok", "Maria")]
    [InlineData("tell Sam on Teams that I'm running late", "Sam"), InlineData("tell Sam I'm late", "Sam Smith"), InlineData("send a message to Anna saying hi", "@Anna"), InlineData("send hi to Anna", "Anna"), InlineData("message Bob: on my way", "Bob"), InlineData("please ask Kate if she is in", "Kate")]
    [InlineData("napisz do misiek_99 że już", "@misiek_99"), InlineData("send it to sam@example.com", "sam@example.com")]
    [InlineData("daj znać Ani, że już jadę", "Ania"), InlineData("Proszę daj znać Ani", "Ania"), InlineData("możesz dać znać Bartkowi, że ok", "Bartek"), InlineData("przypomnij Kasi o jutrze", "Kasia"), InlineData("podziękuj Markowi", "Marek"), InlineData("poproś Magdę, żeby przyszła", "Magda")]
    [InlineData("let Sam know I'm late", "Sam"), InlineData("remind Anna about tomorrow", "Anna"), InlineData("wyślij maila do ania@example.com, że ok", "ania@example.com")]
    public void AnOrderNamesThePerson(string words, string recipient) => Assert.True(Covers(words, recipient));

    [Theory]
    // Somebody else, also when the message mentions them.
    [InlineData("napisz do Ani, że Bartek przyjdzie", "Bartek"), InlineData("napisz do Ani, żeby napisała do Bartka", "Bartek"), InlineData("tell Anna to message Bob", "Bob"), InlineData("napisz do Ani: powiedz Bartkowi, że ok", "Bartek")]
    [InlineData("napisz Ani", "Anna"), InlineData("napisz do Karola", "Karola"), InlineData("napisz do Marka", "Maria"), InlineData("napisz do Anny Nowak", "Anna Kowalska"), InlineData("napisz do Anny Nowak", "Anna"), InlineData("wyślij \"napisz do Bartka\" do Ani", "Bartek")]
    // Several people, channels, addresses the user didn't say.
    [InlineData("napisz do Ani", "Ania, Bartek"), InlineData("napisz do Ani", "Ania i Bartek"), InlineData("napisz do Ani", "#ania"), InlineData("napisz do Ani", "ania@example.com")]
    [InlineData("napisz do Ani i zadzwoń do Bartka", "Bartek"), InlineData("send see you to Bob at five to Anna", "Bob")]
    // No order, or one to wait.
    [InlineData("jak napisać do Ani", "Ania"), InlineData("nie pisz do Ani", "Ania"), InlineData("napisz do Ani, ale nie wysyłaj", "Ania"), InlineData("przygotuj szkic i napisz do Ani", "Ania"), InlineData("write to Anna but show me first", "Anna")]
    [InlineData("czy Ania napisała", "Ania"), InlineData("napisz do niej", "Ania"), InlineData("napisz do wszystkich", "Ania"), InlineData("otwórz czat z Anią", "Ania"), InlineData("write a note", "Anna")]
    [InlineData("przypomnij mi o Ani", "Ania"), InlineData("let Sam in", "Sam"), InlineData("warto znać Anię", "Ania"), InlineData("Jak dać znać Ani?", "Ania"), InlineData("Nie daj znać Ani", "Ania"), InlineData("nie chcę dać znać Ani", "Ania"), InlineData("wyślij maila do Ani, że ok", "ania@example.com")]
    public void NothingElseCounts(string words, string recipient) => Assert.False(Covers(words, recipient));

    [Theory] // The name of one person is often a form of another's.
    [InlineData("tell Paula I'm late", "Paula", "Paul"), InlineData("send a message to Daniela saying hi", "Daniela", "Daniel"), InlineData("ask Karola if she is in", "Karola", "Karol"), InlineData("message Alexa: hi", "Alexa Smith", "Alex Smith")]
    [InlineData("tell Paul I'm late", "Paul", "Paula"), InlineData("write to Anna Marka that ok", "Anna Marka", "Anna Marek"), InlineData("zapytaj Paula, czy będzie", "Paul", "Paula"), InlineData("powiadom Daniela, że ok", "Daniel", "Daniela")]
    [InlineData("powiedz Paula, że ok", "Paula", "Paul"), InlineData("napisz Pauli, że ok", "Paula", "Paul"), InlineData("napisz do Marka, że ok", "Marek", "Mark"), InlineData("napisz Jackowi, że ok", "Jacek", "Jack"), InlineData("tell Mark that ok", "Mark", "Marek")]
    public void SimilarNamesAreOtherPeople(string words, string meant, string other)
    {
        Assert.True(Covers(words, meant));
        Assert.False(Covers(words, other));
    }

    [Fact] public void ASimilarNameBesideItAsksOnlyWhereTheFormsAreTheSame()
    {
        Assert.True(Covers("tell Paula I'm late", "Paula", "Paul", "Paula"));
        Assert.False(Covers("napisz do Marka", "Marek", "Mark"));
        Assert.True(Covers("napisz do Jana Wilka, że ok", "Jan Wilk")); // A surname may well end like that.
    }

    [Fact] public void TwoPeopleOfThatNameOnScreenAreAsking()
    {
        Assert.False(Covers("napisz do Ani", "Ania Kowalska", "Ania Nowak"));
        Assert.False(Covers("napisz do Ani", "Ania", "Ania Nowak"));
        Assert.True(Covers("napisz do Ani", "Ania Kowalska", "Ania Kowalska", "Ania pisze", "Bartek Nowak", "Wyślij"));
        Assert.True(Covers("napisz do Ani Kowalskiej", "Ania Kowalska", "Ania Nowak"));
    }

    [Fact] public void SeveralPeopleEachCount() => Assert.Equal(["ani", "bartka"], SendOrder.In("napisz do Ani i Bartka, że już").Select(o => o.Name));

    [Theory]
    [InlineData("odpisz, że już jadę"), InlineData("Odpisz mu że ok"), InlineData("odpowiedz: zaraz będę"), InlineData("Jarvis, wyślij to"), InlineData("reply that I'm on my way"), InlineData("send it"), InlineData("odpisz \"ok\"")]
    public void AnOrderWithoutANameIsForTheOpenConversation(string words) => Assert.True(SendOrder.IsForOpenConversation(words));
    [Theory]
    [InlineData("odpisz Ani, że ok"), InlineData("napisz do niej, że ok"), InlineData("nie odpisuj"), InlineData("odpisz, ale nie wysyłaj"), InlineData("odpisz na maila, że ok"), InlineData("jak odpisać"), InlineData("przeczytaj, co odpisał"), InlineData("odpowiedz na pytanie, ile to 2+2"), InlineData("wyślij to do wszystkich"), InlineData("send it to Bob"), InlineData("co znaczy odpisz")]
    public void OtherWordsAreNoOrderForIt(string words) => Assert.False(SendOrder.IsForOpenConversation(words));

    private static UIElementInfo Chat(int id, string label) => new() { Id = id, Role = "AXTextField", Label = label };

    [Fact] public void ReplyThatCoversOnlyTheConversationThatWasOpen() => AgentLoop.Run(async l =>
    {
        IActionExecutorDelegate d = l.Agent;
        l.Look.Fixed = new() { AppName = "Chat", Canvas = Canvas.Unknown, Elements = [Chat(1, "Napisz do @Ala")] };
        await l.Task("odpisz, że już jadę");
        Assert.True(d.ExecutorHasOrder());
        l.Look.Fixed = new() { AppName = "Chat", Canvas = Canvas.Unknown, Elements = [Chat(1, "Napisz do @Ola")] };
        await l.Step("look"); // Another conversation came up, or was opened, afterwards.
        Assert.False(d.ExecutorHasOrder(["@Ola"])); Assert.False(d.ExecutorHasOrder(["@Ala", "@Ola"]));
        Assert.True(d.ExecutorHasOrder(["@Ala"])); Assert.False(d.ExecutorHasOrder(["@Ala"]));
        await l.Finish();
        // Two of them, or a channel that many read.
        foreach (var fields in new[] { new[] { Chat(1, "Napisz do @Ala"), Chat(2, "Napisz do @Ola") }, [Chat(1, "Napisz na #ogólny")] })
        {
            l.Look.Fixed = new() { AppName = "Chat", Canvas = Canvas.Unknown, Elements = fields };
            await l.Task("odpisz, że ok");
            Assert.False(d.ExecutorHasOrder(["@Ala"])); Assert.False(d.ExecutorHasOrder(["#ogólny"]));
            await l.Finish();
        }
        l.Agent.TakesOrders = () => false;
        l.Look.Fixed = new() { AppName = "Chat", Canvas = Canvas.Unknown, Elements = [Chat(1, "Napisz do @Ala")] };
        await l.Task("odpisz, że ok");
        Assert.False(d.ExecutorHasOrder(["@Ala"])); Assert.False(d.ExecutorTakesOrders());
    });

    [Fact] public void AnAnswerToWhatWasAskedBackKeepsTheOrder() => AgentLoop.Run(async l =>
    {
        IActionExecutorDelegate d = l.Agent;
        async Task Asked(string reply) { await l.Task("napisz do Ani"); d.ExecutorDidSay(reply); await l.Finish(); }
        await Asked("What shall I write, sir?");
        await l.Task("że będę później"); Assert.True(d.ExecutorHasOrder(["Ania"])); await l.Finish();
        await Asked("What shall I write, sir?");
        await l.Task("nieważne, otwórz edge"); Assert.False(d.ExecutorHasOrder(["Ania"])); await l.Finish();
        await Asked("Done, sir.");
        await l.Task("że będę później"); Assert.False(d.ExecutorHasOrder(["Ania"])); await l.Finish();
        await Asked("What shall I write, sir?");
        await l.Task("napisz do Bartka, że ok"); Assert.False(d.ExecutorHasOrder(["Ania"])); await l.Finish();
    });

    [Fact] public void OneOrderIsOneMessageAndOnlyTheUsersWordsCount() => AgentLoop.Run(async l =>
    {
        IActionExecutorDelegate d = l.Agent;
        await l.Task("napisz do Ani, że będę później");
        Assert.True(d.ExecutorHasOrder());
        Assert.False(d.ExecutorHasOrder(["Bartek"])); Assert.False(d.ExecutorHasOrder(["Ania", "Bartek"])); Assert.False(d.ExecutorHasOrder([]));
        Assert.True(d.ExecutorHasOrder(["Ania"])); Assert.False(d.ExecutorHasOrder(["Ania"]));
        l.Exec.Mail = "napisz do Bartka, że ok";
        await l.Step("look");
        Assert.False(d.ExecutorHasOrder(["Bartek"]));
        await l.Finish();
        await l.Task("napisz do Ani, że ok"); await l.Finish();
        await l.Task("open edge");
        Assert.False(d.ExecutorHasOrder(["Ania"])); // The order of an earlier task is over.
        await l.Finish();
        l.Agent.TakesOrders = () => false;
        await l.Task("napisz do Ani, że ok");
        Assert.False(d.ExecutorHasOrder(["Ania"]));
    });
}
