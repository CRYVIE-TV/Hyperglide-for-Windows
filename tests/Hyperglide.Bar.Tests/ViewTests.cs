using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Hyperglide.Core;
namespace Hyperglide.Bar.Tests;

/// <summary>The real view, laid out without a window.</summary>
public class ViewTests
{
    private sealed class Rig : PanelTest { }

    private static void Walk(DependencyObject o, Action<DependencyObject> visit)
    {
        visit(o);
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Walk(VisualTreeHelper.GetChild(o, i), visit);
    }

    private static void ForEachState(Action<string, Rig, BarView> check) => Ui.Run(() =>
    {
        Look.FrozenAt = 500;
        Look.HighContrastOverride = false;
        try
        {
            foreach (bool hybrid in new[] { false, true })
                foreach (var (name, drive) in States)
                {
                    using var rig = new Rig();
                    L10n.SetSelection(InterfaceLanguage.Polish);
                    rig.Preferences.HybridBar = hybrid;
                    rig.Model.MaxWidth = 1200;
                    rig.Model.MaxCardHeight = 420;
                    var view = new BarView(rig.Panel);
                    drive(rig);
                    view.Refresh(false);
                    view.Measure(new(620, 600));
                    view.Arrange(new(0, 0, 620, 600));
                    view.UpdateLayout();
                    check($"{name} hybrid={hybrid}", rig, view);
                    view.Close();
                }
        }
        finally { Look.FrozenAt = null; Look.HighContrastOverride = null; }
    });

    private static readonly (string, Action<Rig>)[] States =
    [
        ("resting", r => r.Panel.Show()),
        ("muted", r => { r.Panel.Show(); r.Panel.ToggleMute(); }),
        ("muted typing", r => { r.Panel.FocusInput(); r.Panel.ToggleMute(); }),
        ("muted working", r => { r.Panel.Show(); r.Start("x"); r.Panel.ToggleMute(); }),
        ("muted finished", r => { r.Panel.Show(); r.Start("x"); r.Finish("Gotowe."); r.Panel.ToggleMute(); }),
        ("typing", r => r.Panel.FocusInput()),
        ("dial", r => { r.Panel.FocusInput(); r.Model.ShowsEffortDial = true; }),
        ("hint", r => { r.Panel.SetSetupHint("Wybierz AI, żeby zacząć.", "Wybierz AI", () => { }); r.Panel.FocusInput(); }),
        ("listening", r => { r.Panel.Show(); r.Panel.SetListening(true); r.Panel.SetLiveTranscript(string.Join(' ', Enumerable.Repeat("bardzo długie dyktowanie", 40))); }),
        ("push-to-talk", r => { r.Panel.Show(); r.Panel.SetListening(true, true); }),
        ("transcribing", r => { r.Panel.Show(); r.Panel.VoiceCommitted("Otwórz Notatnik"); }),
        ("working", r => { r.Panel.Show(); r.Start("x"); r.Panel.AgentActivity("Klikam #3 „Zapisz jako kopię w innym folderze na dysku”"); }),
        ("steering", r => { r.Start("x"); r.Panel.FocusInput(); }),
        ("confirming", r => { r.Panel.Show(); r.Start("x"); r.Panel.FocusInput(); _ = r.Panel.AgentConfirmAsync(string.Join(' ', Enumerable.Repeat("Usunąć plik?", 60))); r.Model.ConfirmationAttemptRefused = true; }),
        ("error", r => { r.Panel.Show(); r.Start("x"); r.Fail("Brak połączenia."); }),
        ("finished", r => { r.Panel.Show(); r.Start("Jak?"); r.Finish(string.Join('\n', Enumerable.Range(1, 60).Select(i => $"Wiersz {i}"))); }),
        ("history", r => { r.Panel.Show(); r.Start("Jak?"); r.Finish("1. A\n2. B"); r.Panel.FocusInput(); r.Model.HistoryExpanded = true; }),
        ("clip", r => { r.Panel.Show(); r.Panel.SetClipStatus(new(ClipStage.Recording, "Nagrywam", "Puść, żeby wysłać", r.Clock.Now)); }),
        ("checking", r => { r.Catalog.Check("codex/astra"); r.Panel.FocusInput(); }),
    ];

    [Fact]
    public void EveryControlHasANameAndEveryTextIsTranslated() => ForEachState((name, _, view) => Walk(view, o =>
    {
        if (o is BarButton or TextBox or EffortDial) Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(o)) && o is not EffortDial, $"{name}: {o.GetType().Name} without a name");
        if (o is BarButton b) Assert.DoesNotMatch(@"^(bar|menu|provider|agent)\.", AutomationProperties.GetName(b));
        if (o is TextBlock t) Assert.DoesNotMatch(@"^(bar|menu|provider|agent)\.", t.Text);
    }));

    [Fact]
    public void ButtonsLieInsideTheCardAndTheCardFitsItsLimits()
    {
        int seen = 0;
        ForEachState((name, rig, view) =>
    {
        var size = view.ContentSize;
        Assert.InRange(size.Height, 30, rig.Model.MaxCardHeight + 1);
        Assert.Equal(rig.Model.Width, size.Width, 1);
        var card = new Rect(view.Card.TranslatePoint(new(0, 0), view), view.Card.RenderSize);
        card.Inflate(0.6, 0.6);
        Walk(view, o =>
        {
            if (o is not BarButton { IsVisible: false, Visibility: Visibility.Visible } b || b.ActualWidth == 0 || InScroll(b)) return;
            seen++;
            var at = b.TranslatePoint(new(0, 0), view);
            Assert.True(at.X >= card.Left && at.X + b.ActualWidth <= card.Right, $"{name}: {AutomationProperties.GetName(b)} at {at.X}+{b.ActualWidth}, card {card}");
        });
        static bool InScroll(DependencyObject o) { for (var p = VisualTreeHelper.GetParent(o); p is not null; p = VisualTreeHelper.GetParent(p)) if (p is ScrollViewer) return true; return false; }
    });
        Assert.True(seen > 40, $"only {seen} buttons were checked");
    }

    [Fact]
    public void TheModelMenuListsProvidersAndMarksTheCurrentModel() => Ui.Run(() =>
    {
        using var rig = new Rig();
        rig.Catalog.MenuSections = [.. rig.Catalog.MenuSections, new("openrouter", "OpenRouter", [])];
        rig.Catalog.Raise();
        var view = new BarView(rig.Panel);
        var menu = view.ModelMenu();
        menu.Measure(new(500, 900));
        menu.Arrange(new(menu.DesiredSize));
        menu.UpdateLayout();
        var items = menu.Items.OfType<MenuItem>().ToArray();
        Assert.Equal("Sonnet 5.5", AutomationProperties.GetName(items.Single(i => i.IsChecked)));
        items.Single(i => AutomationProperties.GetName(i) == "GPT-6.3 Astra").RaiseEvent(new(MenuItem.ClickEvent));
        Assert.Equal("codex/astra", rig.Settings.Model);
        view.Close();
    });
}

/// <summary>A reply streaming through the real agent loop into the real panel.</summary>
public class SayStreamingTests
{
    private sealed class Session : IModelSession
    {
        public Action<ModelEvent>? EventHandler { get; set; }
        public Action<string?>? TerminationHandler { get; set; }
        public bool IsRunning { get; private set; }
        public int Sent;
        public void Start() => IsRunning = true;
        public void Send(string text, byte[]? image, MessagePriority? priority) => Sent++;
        public void Interrupt() { }
        public void Restart(ModelLaunchConfig? config) => IsRunning = true;
        public void Shutdown() => IsRunning = false;
        public void Push(params ModelEvent[] events) { foreach (var e in events) EventHandler?.Invoke(e); }
        public void Text(string s) => Push(new ModelEvent.TextDelta(s));
    }
    private sealed class Screen : IPerceiving
    {
        private int looks;
        private ScreenObservation Look() => new()
        {
            AppName = "TestApp",
            WindowTitle = looks++ == 0 ? "Before" : "After",
            Elements = [.. Enumerable.Range(1, 20).Select(i => new UIElementInfo { Id = i, Role = "button", Label = $"Button {i}", Frame = new(20, 30 * i, 40, 20) })],
        };
        public Task<ScreenObservation> ObserveAsync(bool includeScreenshot, bool wholeDisplay = false) => Task.FromResult(Look());
        public Task<ScreenObservation> ObserveAsync(Func<ScreenObservation, bool> needsScreenshot, bool wholeDisplay = false) => Task.FromResult(Look());
    }
    private sealed class Executor : IActionExecuting
    {
        private readonly Queue<AgentAction> queue = [];
        private Task worker = Task.CompletedTask;
        public bool HoldsUi;
        public IActionExecutorDelegate? Delegate { get; set; }
        public bool IsPaused { get; set; }
        public bool IsIdle => queue.Count == 0 && worker.IsCompleted;
        public void Enqueue(AgentAction a) { queue.Enqueue(a); if (worker.IsCompleted) worker = Work(); }
        private async Task Work()
        {
            await Task.Yield();
            while (queue.TryPeek(out var a))
            {
                if (a.TouchesUI && HoldsUi) { await Task.Delay(2); continue; }
                queue.Dequeue();
                Delegate?.ExecutorWillPerform(a, a.ToString());
                if (a is AgentAction.Say s) Delegate?.ExecutorDidSay(s.Text);
            }
        }
        public async Task DrainAsync() { while (!IsIdle) await Task.Delay(1); }
        public void CancelAll() => queue.Clear();
        public IReadOnlyList<string> TakeFeedback() => [];
    }
    private sealed class Rig : PanelTest
    {
        public readonly Session Session = new();
        public readonly Executor Executor = new();
        public readonly AgentController Agent;
        public Rig(bool hybrid = true)
        {
            Preferences.HybridBar = hybrid;
            Agent = new(Session, new Screen(), Executor, Panel, () => new() { SettleDelayMs = 0, SparseElementThreshold = 5, InstantCommands = false });
        }
        public async Task Begin()
        {
            Panel.Show();
            Agent.Submit("Pytanie", InputSource.Typed);
            await Until(() => Session.Sent == 1);
            Session.Push(new ModelEvent.MessageStart());
        }
        public static async Task Until(Func<bool> done)
        {
            for (int i = 0; !done(); i++) { Assert.True(i < 1000, "timed out"); await Task.Delay(5); }
        }
        public IEnumerable<string> History => Model.Messages.Select(m => $"{m.Role}: {m.Text}");
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public void TheConversationIsWhatWholeLinesGive(bool hybrid) => Ui.Run(async () =>
    {
        foreach (var (chunks, expected) in new (string[], string)[]
        {
            (["say \"Pew", "nie! Otwórz ", "Ustaw", "ienia.", "\"\n", "done"], "Pewnie! Otwórz Ustawienia."),
            (["say \"Raz.\"\nsay \"Dw", "a.\"\nGotowe, wszystko", " działa.\n", "done"], "Raz.\n\nDwa.\n\nGotowe, wszystko działa."),
            (["say \"Bez zamknię", "cia cudzysłowu  "], "Bez zamknięcia cudzysłowu"),
        })
        {
            using var rig = new Rig(hybrid);
            await rig.Begin();
            foreach (var c in chunks) { rig.Session.Text(c); await Task.Delay(1); }
            rig.Session.Push(new ModelEvent.MessageStop(), new ModelEvent.Assistant(string.Concat(chunks), false), new ModelEvent.Result(new() { IsError = false, Subtype = "success", Text = "", DurationMs = 10 }));
            await Rig.Until(() => !rig.Agent.Phase.IsBusy);
            Assert.Equal(["User: Pytanie", "Agent: " + expected], rig.History);
        }
    });

    [Theory]
    [InlineData(false), InlineData(true)]
    public void AnInterruptedReplyLeavesOnlyCompleteOnes(bool hybrid) => Ui.Run(async () =>
    {
        string[] cut = ["say \"Pierwsza.\"\n", "say \"Druga, ale uci"];
        static Action<Rig> Ends(TurnResult r) => rig => rig.Session.Push(new ModelEvent.Result(r));
        foreach (var (chunks, end, expected) in new (string[], Action<Rig>, string[])[]
        {
            (cut, Ends(new() { IsError = true, Subtype = "error", Text = "Brak połączenia" }), ["User: Pytanie", "Agent: Pierwsza.", "Error: Brak połączenia"]),
            (cut, Ends(new() { IsError = false, Subtype = "success", TerminalReason = TurnResult.OutputLimitReason }), ["User: Pytanie", "Agent: Pierwsza."]),
            (cut, rig => rig.Agent.Stop(), ["User: Pytanie", "Agent: Pierwsza."]),
            (["say \"Tylko uci"], rig => rig.Agent.Stop(), ["User: Pytanie"]),
        })
        {
            using var rig = new Rig(hybrid);
            await rig.Begin();
            foreach (var c in chunks)
            {
                rig.Session.Text(c);
                await Rig.Until(() => rig.Executor.IsIdle); // The finished line is said before the interruption.
            }
            Assert.Contains(rig.Model.ShownMessages, m => m.Text.Contains("uci"));
            end(rig);
            await Rig.Until(() => !rig.Agent.Phase.IsBusy);
            Assert.Equal(expected, rig.History);
            Assert.Equal(expected, rig.Model.ShownMessages.Select(m => $"{m.Role}: {m.Text}"));
        }
    });

    [Fact]
    public void TheFirstWordsShowBeforeTheLineEndsAndKeepTheirIdentity() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        await rig.Begin();
        rig.Session.Text("say \"");
        Assert.Null(rig.Model.LatestReply);
        Assert.True(rig.Model.CompactTask);
        rig.Session.Text("A");
        Assert.Equal("A", rig.Model.LatestReply?.Text);
        Assert.False(rig.Model.CompactTask);
        var id = rig.Model.LatestReply!.Id;
        rig.Session.Text("la\"\n");
        await Rig.Until(() => rig.Model.Messages.Count == 2);
        Assert.Equal((id, "Ala"), (rig.Model.Messages[^1].Id, rig.Model.Messages[^1].Text));
        rig.Session.Text("say \"Dw");
        Assert.Equal("Ala\n\nDw", rig.Model.LatestReply?.Text);
        Assert.Equal(2, rig.Model.Messages.Count);
        rig.Agent.Stop();
        Assert.Equal("Ala", rig.Model.LatestReply?.Text);
    });

    [Fact]
    public void AReplyAfterAClickWaitsForTheClick() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        await rig.Begin();
        rig.Executor.HoldsUi = true;
        rig.Session.Text("click #3\nsay \"Klik");
        await Task.Delay(20);
        rig.Session.Text("nąłem");
        Assert.Null(rig.Model.LatestReply);
        rig.Executor.HoldsUi = false;
        await Rig.Until(() => rig.Executor.IsIdle);
        rig.Session.Text(" Wyślij");
        Assert.Equal("Kliknąłem Wyślij", rig.Model.LatestReply?.Text);
        rig.Agent.Stop();
    });
}
