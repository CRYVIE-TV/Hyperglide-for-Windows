using Hyperglide.Core;
namespace Hyperglide.Platform.Tests;

/// <summary>The model's `confirm`, the agent loop's and the action's own question, with the real loop and the real executor, line by line as a model writes: one step is one question.</summary>
public sealed class ConfirmMergeTests
{
    private sealed class Session : IModelSession
    {
        public Action<ModelEvent>? EventHandler { get; set; }
        public Action<string?>? TerminationHandler { get; set; }
        public bool IsRunning { get; private set; }
        public int Sent;
        public void Start() => IsRunning = true;
        public void Send(string text, byte[]? imageJpeg, MessagePriority? priority) => Sent++;
        public void Interrupt() { }
        public void Restart(ModelLaunchConfig? config) => IsRunning = true;
        public void Shutdown() => IsRunning = false;
    }
    private sealed class Eyes(Rig rig) : IPerceiving
    {
        public Task<ScreenObservation> ObserveAsync(bool includeScreenshot, bool wholeDisplay = false) => Task.FromResult(rig.Resolver.LastObservation! with { Elements = [.. rig.Resolver.LastObservation!.Elements, new() { Id = 1, Role = "AXTextField", Label = "Do", Value = "alice@example.com" }] });
        public Task<ScreenObservation> ObserveAsync(Func<ScreenObservation, bool> needsScreenshot, bool wholeDisplay = false) => ObserveAsync(false, wholeDisplay);
    }
    private sealed class Ui(bool yes) : IAgentUI
    {
        public readonly List<string> Questions = [];
        public void AgentPhaseChanged(AgentPhase phase) { }
        public void AgentActivity(string? text) { }
        public void AgentSaid(string text) { }
        public void AgentError(string text) => Assert.Fail(text);
        public Task<bool> AgentConfirmAsync(string question) { Questions.Add(question); return Task.FromResult(yes); }
        public void AgentMetrics(TurnMetrics metrics) { }
        public void AgentTaskStarted(string instruction) { }
    }
    private static async Task<(Rig Rig, List<string> Questions)> Go(string reply, bool yes = true, Action<Rig>? prepare = null)
    {
        var rig = new Rig();
        prepare?.Invoke(rig);
        var (session, ui) = (new Session(), new Ui(yes));
        var agent = new AgentController(session, new Eyes(rig), rig.Executor, ui, () => new() { InstantCommands = false, SettleDelayMs = 0, ScreenshotPolicy = ScreenshotPolicy.Never });
        agent.Submit("wypełnij to", InputSource.Typed);
        for (int i = 0; i < 1000 && session.Sent == 0; i++) await Task.Delay(1);
        session.EventHandler!(new ModelEvent.MessageStart());
        foreach (var line in reply.Split('\n')) { session.EventHandler!(new ModelEvent.TextDelta(line + "\n")); await Task.Delay(20); }
        session.EventHandler!(new ModelEvent.MessageStop());
        session.EventHandler!(new ModelEvent.Result(new() { IsError = false, Subtype = "success", Text = "" }));
        await rig.Executor.DrainAsync();
        agent.Stop();
        return (rig, ui.Questions);
    }

    [Theory] [InlineData("Wysłać zgłoszenie?")] [InlineData("Wyślij formularz?")]
    public void OneStepIsOneQuestionWithTheLiveDetails(string words) => Pump.Run(async () =>
    {
        var (rig, asked) = await Go($"confirm \"{words}\"\nclick #9");
        var question = Assert.Single(asked);
        foreach (var live in new[] { "alice@example.com", "10,00 zł", "Dzień dobry" }) Assert.Contains(live, question);
        Assert.Single(rig.Input.Clicks);
    });
    [Fact] public void TwoRiskyStepsAreTwoQuestions() => Pump.Run(async () =>
    {
        var (_, asked) = await Go("confirm \"Usunąć stary plik?\"\nclick #9");
        Assert.Equal(2, asked.Count); Assert.Equal("Usunąć stary plik?", asked[0]); Assert.Contains("alice@example.com", asked[1]);
        (var rig, asked) = await Go("confirm \"Wysłać zgłoszenie?\"\nclick #9\nconfirm \"Zapłacić 10 zł?\"\nclick #10");
        Assert.Equal(2, asked.Count); Assert.Equal(2, rig.Input.Clicks.Count);
    });
    [Theory, InlineData(true), InlineData(false)] public void WhenTheStepHasNoQuestionOfItsOwnAfterAllTheModelsIsAsked(bool yes) => Pump.Run(async () =>
    {
        // The model saw Discord, where Return sends; by now a browser is in front.
        var (rig, asked) = await Go("confirm \"Wysłać?\"\nkey enter", yes, r => { r.Resolver.SeenApp = "Discord"; r.Access.Form = new() { AppName = "msedge", AppId = "msedge" }; r.Access.OnKeyTarget = _ => new(new() { Id = 0, Role = "AXTextField", Label = "x" }, null); });
        Assert.StartsWith("Wysłać?", Assert.Single(asked)); Assert.Equal(yes ? 1 : 0, rig.Input.Keys.Count);
    });
    [Fact] public void AfterANoNothingHappens() => Pump.Run(async () =>
    {
        var (rig, asked) = await Go("confirm \"Wysłać zgłoszenie?\"\nclick #9\nclick #13", false);
        Assert.Single(asked); Assert.True(rig.Input.IsUntouched);
    });

    // ---- Closing without saving: the clicks that close the tab lie between the question and the button

    private static void Unsaved(Rig rig, string document)
    {
        rig.Resolver.SeenApp = "Notatnik";
        rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Label = "Nie zapisuj" }; rig.Resolver.Native[9] = new object();
        rig.Access.Identity = new("AXButton", "Nie zapisuj", true);
        rig.Access.Form = new() { AppName = "Notatnik", AppId = "notepad", ElementLabel = "Nie zapisuj", Amount = null, Warning = $"Notatnik Czy chcesz zapisać zmiany w pliku {document}?" };
    }
    private const string Close = "confirm \"Zamknąć kartę „Góry” bez zapisywania?\"\nclick #13\nclick #9";
    [Fact] public void ClosingANamedDocumentWithoutSavingIsOneQuestion() => Pump.Run(async () =>
    {
        var (rig, asked) = await Go(Close, prepare: r => Unsaved(r, "Góry"));
        Assert.Contains("„Góry”", Assert.Single(asked)); Assert.Equal(2, rig.Input.Clicks.Count);
    });
    [Fact] public void AnotherDocumentInTheDialogIsAskedAbout() => Pump.Run(async () =>
    {
        var (_, asked) = await Go(Close, prepare: r => Unsaved(r, "Praca magisterska"));
        Assert.Equal(2, asked.Count);
    });
    [Fact] public void WhoeverWantsEveryChangeConfirmedIsAskedEachTime() => Pump.Run(async () =>
    {
        var (_, asked) = await Go(Close, prepare: r => { Unsaved(r, "Góry"); r.Settings.ConfirmEveryChange = true; });
        Assert.Contains(asked, q => q.Contains("Nie zapisuj"));
    });
    [Fact] public void ANewQuestionOfTheModelIsNeverDroppedWithoutAWord() => Pump.Run(async () =>
    {
        var (_, asked) = await Go("confirm \"Zamknąć kartę „Góry” bez zapisywania?\"\nclick #13\nconfirm \"Usunąć też plik z dysku?\"\nclick #9", prepare: r => Unsaved(r, "Góry"));
        Assert.True(asked.Count >= 2);
    });
    [Fact] public void ANoClosesNothing() => Pump.Run(async () =>
    {
        var (rig, asked) = await Go(Close, false, r => Unsaved(r, "Góry"));
        Assert.Single(asked); Assert.True(rig.Input.IsUntouched);
    });
}
