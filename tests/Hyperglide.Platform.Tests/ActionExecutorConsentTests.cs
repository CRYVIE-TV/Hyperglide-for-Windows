using Hyperglide.Core;
using static Hyperglide.AgentAction;
namespace Hyperglide.Platform.Tests;

/// <summary>Upstream's ActionExecutorConsentTests: approvals, password fields, and the focus after Tab and Return. Nothing real is read or clicked.</summary>
public sealed class ActionExecutorConsentTests
{
    private static readonly string Changed = Stop(ConsentStopReason.Changed), Unverifiable = Stop(ConsentStopReason.Unverifiable), Password = Stop(ConsentStopReason.Password);
    private static string Stop(ConsentStopReason r) => ConsentGuard.StopMessage(r);
    private static readonly string LongText = new('x', 401);
    private static readonly ActionExecutor.FocusRules Asking = new(true, true);

    private static Click ClickOn(int id) => new(new Target.Element(id));
    private static Set SetOn(int id, string text) => new(new Target.Element(id), text);
    private static Set SetAt(string text) => new(new Target.Point(new(50, 50)), text);
    private static KeyCombo K(string key, KeyModifiers m = 0, int times = 1) => new(m, key, times);
    private static Key Keys(params KeyCombo[] combos) => new([.. combos]);
    private static readonly KeyCombo CtrlV = K("v", KeyModifiers.Control), Tab = K("tab");
    private static UIElementInfo Info(string role, string label = "", string? subrole = null) => new() { Id = 0, Role = role, Label = label, Subrole = subrole };

    private static FocusedField F(int id, FieldSecurity security = FieldSecurity.NotSecure, string role = "AXTextField", params string[] labels) => new(new(null, id.ToString(), id), role, security, labels);
    private static FocusedField Secure(int id) => F(id, FieldSecurity.Secure);
    private static FocusedField[] PasswordFields => [Secure(5001), F(5001, FieldSecurity.Secure, labels: "PIN"), F(5001, labels: "Hasło"), F(5001, labels: ["", "Confirm password"])];
    private static HitElement Hit(UIElementInfo info, FocusedField? field = null) => new(new(null, "5001", 4242), info, field);
    private static LiveKeyTarget PlainField(string key) => new(Info("AXTextField", "Login"), null);

    private static async Task<Rig> RunActions(AgentAction[] actions, Func<FakeInput, FocusedField> focus, bool everyChange = false, bool approve = true, UIElementInfo? hit = null,
        Func<string, LiveKeyTarget?>? keyTarget = null, ActionExecutor.FocusRules? rules = null)
    {
        var rig = new Rig(everyChange);
        rig.Access.OnKeyTarget = keyTarget;
        rig.Access.OnHit = _ => hit is null ? null : Hit(hit);
        rig.Access.OnFocus = () => Task.FromResult(focus(rig.Input));
        rig.Executor.Rules = rules ?? new();
        rig.Delegate.OnPrompt = _ => approve;
        await rig.Run(actions);
        return rig;
    }

    private static void AssertPasswordRefused(Rig rig, string note = "")
    {
        Assert.True(rig.Delegate.Failures.Select(f => f.Split('\n')[0]).SequenceEqual([Password]), $"{note}: {string.Join(" / ", rig.Delegate.Failures)}");
        Assert.Empty(rig.Delegate.Prompts); // A password is refused, never asked about.
    }

    // ---- One approval, one effect

    [Fact] public void AnUnchangedFormRunsAfterOneApproval() => Pump.Run(async () =>
    {
        var rig = new Rig();
        await rig.Run(ClickOn(9));
        var prompt = Assert.Single(rig.Delegate.Prompts);
        Assert.Contains("alice@example.com", prompt);
        Assert.Contains("10,00 zł", prompt);
        Assert.Contains("Dzień dobry", prompt);
        Assert.Single(rig.Input.Clicks);
        Assert.Empty(rig.Delegate.Failures);
        Assert.Equal(new PointD(350, 256), rig.Input.Clicks[0]);
    });

    [Fact] public void TheFocusMayComeBackALittleAfterTheAnswer() => Pump.Run(async () =>
    {
        foreach (bool returns in new[] { true, false })
        {
            var rig = new Rig();
            double answered = double.MaxValue;
            rig.Access.OnCapture = r => rig.Access.Clock < answered + (returns ? 0.5 : 100) && answered < double.MaxValue ? ConsentRead.Unverifiable(ConsentStopReason.Unverifiable) : rig.Access.Form.Read(r);
            rig.Delegate.OnPrompt = _ => { answered = rig.Access.Clock; return true; };
            await rig.Run(Keys(K("return", KeyModifiers.Control)));
            Assert.Single(rig.Delegate.Prompts);
            Assert.Equal(returns ? 1 : 0, rig.Input.Keys.Count);
            Assert.Equal(returns ? [] : [Unverifiable], rig.Delegate.Failures);
        }
    });

    [Fact] public void SetWithOnlyAnObservedFrameStops() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Role = "AXTextField", Label = "Treść" };
        await rig.Run(SetOn(9, "Nowa treść"));
        Assert.Empty(rig.Delegate.Prompts);
        Assert.True(rig.Input.IsUntouched);
        Assert.Equal([Unverifiable], rig.Delegate.Failures);
    });

    [Fact] public void AnUnreadableDefaultButtonStopsBothReturnPaths() => Pump.Run(async () =>
    {
        foreach (var action in new AgentAction[] { Keys(K("return")), new AgentAction.Type("\n") })
        {
            var rig = new Rig();
            rig.Access.Form = new() { AppName = "Store", AppId = "store" };
            rig.Access.OnKeyTarget = _ => null;
            await rig.Run(action);
            Assert.True(rig.Input.IsUntouched);
            Assert.Empty(rig.Delegate.Prompts);
            Assert.Equal([Unverifiable], rig.Delegate.Failures);
        }
    });

    [Theory, InlineData(true), InlineData(false)] public void AMovedElementIsNotClickedAtItsOldPosition(bool set) => Pump.Run(async () =>
    {
        var rig = new Rig(set);
        if (set) rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Role = "AXTextField", Label = "Treść" };
        rig.Input.OnMove = () => rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Frame = new(360, 240, 100, 32) };
        await rig.Run(set ? SetOn(9, "Nowa treść") : ClickOn(9));
        Assert.Single(rig.Delegate.Prompts);
        Assert.True(rig.Input.IsUntouched);
        Assert.Equal([Changed], rig.Delegate.Failures);
    });

    [Fact] public void ALongApprovedPasteStopsWhenFocusChanges() => Pump.Run(async () =>
    {
        var rig = new Rig(true);
        int field = 4242;
        rig.Access.OnFocus = () => Task.FromResult(F(field, role: "AXTextArea"));
        rig.Delegate.OnPrompt = _ => { field = 4243; return true; };
        await rig.Run(new AgentAction.Type(LongText));
        Assert.Single(rig.Delegate.Prompts);
        Assert.True(rig.Input.IsUntouched);
        Assert.Equal([Changed], rig.Delegate.Failures);
    });

    [Fact] public void ADefaultPayButtonWithoutAmountStopsReturn() => Pump.Run(async () =>
    {
        foreach (var action in new AgentAction[] { Keys(K("return")), new AgentAction.Type("\n") })
        {
            var rig = new Rig();
            rig.Access.Form = new() { AppName = "Store", AppId = "store", Amount = null };
            rig.Access.OnKeyTarget = _ => new(Info("AXTextField", "Name"), Info("AXButton", "Zapłać"));
            await rig.Run(action);
            Assert.True(rig.Input.IsUntouched);
            Assert.Empty(rig.Delegate.Prompts);
            Assert.Equal([Unverifiable], rig.Delegate.Failures);
        }
    });

    [Theory, InlineData("rd C:\\x\t /s /q\n"), InlineData("rm C:\\x\t -r -fo\n")] public void ATabHidesNoDangerousCommand(string text) => Pump.Run(async () =>
    {
        var no = await RunActions([new AgentAction.Type(text)], _ => F(4242), approve: false);
        Assert.Contains("C:\\x", Assert.Single(no.Delegate.Prompts));
        Assert.Empty(no.Input.Typed);
        var yes = await RunActions([new AgentAction.Type(text)], _ => F(4242), keyTarget: _ => new(null, null, null));
        Assert.Single(yes.Delegate.Prompts);
        Assert.Equal(text, string.Concat(yes.Input.Typed));
    });

    [Fact] public void ACommandTypedInStepsIsJudgedWhole() => Pump.Run(async () =>
    {
        var no = await RunActions([new AgentAction.Type("shut"), new AgentAction.Type("down /s")], _ => F(4242), approve: false);
        Assert.Contains("shutdown /s", Assert.Single(no.Delegate.Prompts));
        Assert.Equal(["shut"], no.Input.Typed);
        var apart = await RunActions([new AgentAction.Type("shut\n"), new AgentAction.Type("down /s")], _ => F(4242), approve: false, keyTarget: _ => new(null, null, null));
        Assert.Empty(apart.Delegate.Prompts);
    });

    [Fact] public void ProgramsInFileExplorerStartOnlyWithAYes() => Pump.Run(async () =>
    {
        foreach (var (app, label, asks) in new[] { ("explorer", "setup.exe", true), ("explorer", "faktura.pdf.js", true), ("explorer", "raport.docx", false), ("outlook", "setup.exe", false) })
            foreach (bool yes in new[] { true, false })
            {
                var rig = new Rig();
                rig.Access.Form = rig.Access.Form with { AppId = app, ElementLabel = label };
                rig.Resolver.Elements[11] = rig.Resolver.Elements[11] with { Role = "AXRow", Label = label };
                rig.Delegate.OnPrompt = _ => yes;
                await rig.Run(new Click(new Target.Element(11), MouseButton.Left, 2));
                Assert.Equal(asks ? 1 : 0, rig.Delegate.Prompts.Count);
                Assert.Equal(!asks || yes ? 1 : 0, rig.Input.Clicks.Count);
            }
    });

    [Theory, InlineData(true, true), InlineData(null, true), InlineData(false, false)]
    public void AProgramWhoseEndingIsHiddenAsksToo(bool? starts, bool asks) => Pump.Run(async () =>
    {
        foreach (bool byKey in new[] { false, true })
            foreach (bool yes in new[] { true, false })
            {
                var rig = new Rig();
                rig.Access.StartsProgram = starts;
                rig.Access.Form = rig.Access.Form with { AppId = "explorer", ElementLabel = "faktura" };
                rig.Access.OnKeyTarget = _ => new(new() { Id = 0, Role = "AXRow", Label = "faktura", Focused = true }, null);
                rig.Resolver.Elements[11] = rig.Resolver.Elements[11] with { Role = "AXRow", Label = "faktura" };
                rig.Delegate.OnPrompt = _ => yes;
                await rig.Run(byKey ? new AgentAction.Key([new KeyCombo(0, "return")]) : new Click(new Target.Element(11), MouseButton.Left, 2));
                Assert.Equal(asks ? 1 : 0, rig.Delegate.Prompts.Count);
                Assert.Equal(!asks || yes ? 1 : 0, rig.Input.Clicks.Count + rig.Input.Keys.Count);
            }
        // One click only selects it.
        var once = new Rig();
        once.Access.StartsProgram = true;
        once.Resolver.Elements[11] = once.Resolver.Elements[11] with { Role = "AXRow", Label = "faktura" };
        await once.Run(new Click(new Target.Element(11)));
        Assert.Empty(once.Delegate.Prompts);
    });

    [Theory, InlineData("AXStaticText", "Kup teraz", true), InlineData("AXGroup", "Delete", true), InlineData("AXStaticText", "Delete old files from the disk to free space", false), InlineData("AXStaticText", "Ustawienia", false)]
    public void AButtonThatSaysItIsTextStillAsks(string role, string label, bool asks) => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Role = role, Label = label };
        rig.Delegate.OnPrompt = _ => false;
        await rig.Run(new Click(new Target.Element(9)));
        Assert.Equal(asks ? 1 : 0, rig.Delegate.Prompts.Count);
        Assert.Equal(asks ? 0 : 1, rig.Input.Clicks.Count);
    });

    [Fact] public void SeveralClicksCannotReuseOneApproval() => Pump.Run(async () =>
    {
        var rig = new Rig();
        await rig.Run(new Click(new Target.Element(9), MouseButton.Left, 2));
        Assert.Empty(rig.Input.Clicks);
        Assert.Equal([Unverifiable], rig.Delegate.Failures);
    });

    [Fact] public void AChangeAfterTheApprovalStopsTheActionAndTheQueue() => Pump.Run(async () =>
    {
        (Func<FakeForm, FakeForm> Change, string Reason, string? Secret)[] cases =
        [
            (f => f with { Recipient = "mallory@example.com" }, Changed, "mallory"), (f => f with { ElementKey = "el-send-REPLACED" }, Changed, null),
            (f => f with { IsComplete = false }, Unverifiable, null),
        ];
        foreach (var (change, reason, secret) in cases)
        {
            var rig = new Rig();
            rig.Delegate.OnPrompt = _ => { rig.Access.Form = change(rig.Access.Form); return true; };
            await rig.Run(ClickOn(9), ClickOn(13));
            Assert.Empty(rig.Input.Clicks);
            Assert.Equal([reason], rig.Delegate.Failures);
            if (secret is not null) Assert.DoesNotContain(secret, rig.Delegate.Failures[0]);
            Assert.Contains(rig.Executor.TakeFeedback(), f => f.StartsWith("skipped 1 later command"));
        }
    });

    [Fact] public void AChangedAmountDuringTheGlideStopsWithoutRetry() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Access.Form = new() { ElementLabel = "Zapłać" };
        rig.Input.OnMove = () => rig.Access.Form = rig.Access.Form with { Amount = "1000,00 zł" };
        await rig.Run(ClickOn(10), ClickOn(13));
        Assert.Single(rig.Input.Moves);
        Assert.Empty(rig.Input.Clicks);
        Assert.Equal([Changed], rig.Delegate.Failures);
    });

    [Fact] public void AnUnreadableFieldStopsBeforeTheQuestion() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Access.Form = new() { Readable = false };
        await rig.Run(ClickOn(9));
        Assert.Empty(rig.Delegate.Prompts);
        Assert.Empty(rig.Input.Clicks);
        Assert.Equal([Unverifiable], rig.Delegate.Failures);
    });

    /// <summary>A page that is still loading: read again before giving up, before the question and after it.</summary>
    [Fact] public void ATargetThatCanBeReadAMomentLaterIsAskedAboutAndClicked() => Pump.Run(async () =>
    {
        var rig = new Rig();
        double clearAt = 0.5;
        rig.Access.OnCapture = r => rig.Access.Clock >= clearAt ? rig.Access.Form.Read(r) : (rig.Access.Form with { Readable = false }).Read(r);
        clearAt += rig.Access.Clock;
        rig.Delegate.OnPrompt = _ => { clearAt = rig.Access.Clock + 0.5; return true; };
        await rig.Run(ClickOn(9));
        Assert.Single(rig.Delegate.Prompts);
        Assert.Single(rig.Input.Clicks);
        Assert.Empty(rig.Delegate.Failures);
    });

    /// <summary>A window that is still opening slides its buttons about: nobody was asked, so the click goes where the button ends up.</summary>
    [Theory, InlineData(3, "Wygląd", true), InlineData(99, "Wygląd", false), InlineData(3, "Usuń konto", false)]
    public void AHarmlessButtonIsFollowedUntilItStandsStill(int hops, string endsAs, bool clicks) => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Label = "Wygląd" };
        rig.Resolver.Native[9] = new object();
        rig.Access.Identity = new("AXButton", "Wygląd", true);
        int hop = 0;
        rig.Input.OnMove = () =>
        {
            if (hop++ >= hops) return;
            rig.Access.Frame = new(FrameState.Known, new RectD(300 + hop * 5, 240, 100, 32));
            rig.Access.Identity = new("AXButton", endsAs, true);
        };
        await rig.Run(ClickOn(9));
        Assert.Equal(clicks, rig.Input.Clicks.Count == 1);
        if (clicks) Assert.Equal(new RectD(315, 240, 100, 32).Center, rig.Input.Clicks[0]);
        else Assert.EndsWith("look again", rig.Delegate.Failures[^1]);
        Assert.Empty(rig.Delegate.Prompts);
    });

    /// <summary>File Explorer swallows a second click on a button that the pointer never left.</summary>
    [Theory, InlineData(true, null, 2), InlineData(false, null, 1), InlineData(true, ElementLayer.Menu, 1)]
    public void ThePointerLeavesAButtonBeforeItClicksItAgain(bool isThere, ElementLayer? layer, int moves) => Pump.Run(async () =>
    {
        var rig = new Rig();
        var button = rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Role = "AXPopUpButton", Label = "Widok", Layer = layer };
        if (isThere) rig.Input.MouseLocation = button.Frame.Center;
        await rig.Run(ClickOn(9));
        Assert.Equal(moves, rig.Input.Moves.Count);
        if (moves == 2) Assert.False(button.Frame.Contains(rig.Input.Moves[0]));
        Assert.Equal(button.Frame.Center, rig.Input.Moves[^1]);
        Assert.Single(rig.Input.Clicks);
    });

    /// <summary>The list names an entry of a menu bar after its place; the control itself says only that it is a menu's entry.</summary>
    [Theory, InlineData("AXMenuBarItem", "AXMenuItem", true), InlineData("AXMenuItem", "AXRow", true), InlineData("AXMenuBarItem", "AXButton", false), InlineData("AXButton", "AXMenuItem", false)]
    public void AnEntryOfAMenuBarIsStillItself(string listed, string live, bool same) => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Role = listed, Label = "Plik" };
        rig.Resolver.Native[9] = new object();
        rig.Access.Identity = new(live, "Plik", true);
        await rig.Run(ClickOn(9));
        Assert.Equal(!same, rig.Delegate.Failures.Any(f => f.Contains("different kind")));
    });

    /// <summary>The target went away: the model looks again and finds it anew. Nothing is clicked, and it doesn't go on forever.</summary>
    [Fact] public void ATargetThatIsGoneIsLookedForAgainAndThenItStops() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.Native[9] = new object();
        rig.Access.Identity = new("AXButton", "Wyślij", true);
        rig.Access.OnCapture = _ => ConsentRead.Unverifiable(ConsentStopReason.Unverifiable);
        for (int i = 0; i < ActionExecutor.LooksAgain; i++)
        {
            await rig.Run(ClickOn(9));
            Assert.EndsWith("look again", rig.Delegate.Failures[^1]);
            Assert.False(ConsentGuard.IsConsentStop(rig.Delegate.Failures[^1]));
            rig.Executor.TakeFeedback();
        }
        await rig.Run(ClickOn(9));
        Assert.Equal(Unverifiable, rig.Delegate.Failures[^1]);
        Assert.Empty(rig.Delegate.Prompts);
        Assert.Empty(rig.Input.Clicks);
    });

    [Fact] public void AnExpiredApprovalStops() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Input.OnMove = () => rig.Access.Clock += ActionExecutor.ApprovalWindow + 1;
        await rig.Run(ClickOn(9));
        Assert.Empty(rig.Input.Clicks);
        Assert.Equal([Stop(ConsentStopReason.Expired)], rig.Delegate.Failures);
    });

    // ---- A click at a point

    private static Click ClickAt(double x, double y, MouseButton button = MouseButton.Left) => new(new Target.Point(new(x, y)), button);
    private static readonly UIElementInfo Drawn = Info("AXWindow", "D");

    [Fact] public void AClickWhereNothingSaysWhatItIsAsksFirst() => Pump.Run(async () =>
    {
        foreach (var under in new[] { Drawn, Info("AXGroup"), Info("AXImage"), Info("AXButton"), Info("AXWebArea", "Page"), Info("AXGroup", "Messages") with { Frame = new(0, 0, 900, 700) }, null })
            foreach (bool yes in new[] { true, false })
            {
                var rig = new Rig();
                rig.Access.OnHit = _ => under is null ? null : Hit(under);
                rig.Delegate.OnPrompt = _ => yes;
                await rig.Run(ClickAt(640, 500));
                Assert.Contains("640,500", Assert.Single(rig.Delegate.Prompts));
                Assert.Equal(yes ? 1 : 0, rig.Input.Clicks.Count);
            }
    });

    [Fact] public void AClickAtAPointThatSaysWhatItIsNeedsNoMoreThanItsRiskAsks() => Pump.Run(async () =>
    {
        foreach (var (under, asks) in new[] { (Info("AXButton", "Dalej"), 0), (Info("AXStaticText", "Rozdział 2"), 0), (Info("AXTextField"), 0), (Info("AXSlider"), 0), (Info("AXButton", "Usuń konto"), 1), (Info("AXStaticText", "Delete"), 1) })
        {
            var rig = new Rig();
            rig.Access.OnHit = _ => Hit(under);
            await rig.Run(ClickAt(640, 500));
            Assert.Equal((asks, 1), (rig.Delegate.Prompts.Count, rig.Input.Clicks.Count));
        }
        var listed = new Rig(); // The list the model saw names the button, though its icon doesn't.
        listed.Access.OnHit = _ => Hit(Info("AXImage"));
        await listed.Run(ClickAt(590, 256));
        Assert.Empty(listed.Delegate.Prompts);
        var right = new Rig(); // Only opens a menu.
        await right.Run(ClickAt(640, 500, MouseButton.Right));
        Assert.Empty(right.Delegate.Prompts);
    });

    [Fact] public void OneYesCoversTheUnreadablePlacesOfAPlainWindowForOneTask() => Pump.Run(async () =>
    {
        Rig Window(int? mark)
        {
            var rig = new Rig();
            rig.Access.OnHit = _ => Hit(Drawn);
            (rig.Resolver.Elements, rig.Resolver.PictureMark) = (new() { [13] = rig.Resolver.Elements[13] }, mark);
            return rig;
        }
        var plain = Window(7);
        await plain.Run(ClickAt(640, 500), ClickAt(700, 500));
        Assert.Single(plain.Delegate.Prompts);
        Assert.Equal(2, plain.Input.Clicks.Count);
        // Something that pays has turned up.
        plain.Resolver.Elements[14] = Text(14, "Zapłać 50 zł");
        await plain.Run(ClickAt(640, 500));
        Assert.Equal(2, plain.Delegate.Prompts.Count);
        plain.Resolver.Elements.Remove(14);
        plain.Executor.TaskEnded();
        await plain.Run(ClickAt(640, 500));
        Assert.Equal(3, plain.Delegate.Prompts.Count);
        var unread = Window(null); // Nobody has read what the window says.
        await unread.Run(ClickAt(640, 500), ClickAt(700, 500));
        Assert.Equal(2, unread.Delegate.Prompts.Count);
    });

    private static UIElementInfo Text(int id, string text) => new() { Id = id, Role = "AXButton", Subrole = UIElementInfo.PictureText, Label = text, Frame = new(600, 300, 100, 20) };

    [Fact] public void ATextInAPictureIsJudgedLikeAButtonAndMustStillBeThere() => Pump.Run(async () =>
    {
        foreach (var (text, asks) in new[] { ("Settings", 0), ("Usuń konto", 1), ("Buy now", 1), ("8uy now", 1) })
        {
            var rig = new Rig();
            rig.Resolver.Elements[20] = Text(20, text);
            await rig.Run(new Click(new Target.Element(20)));
            Assert.Equal((asks, 1), (rig.Delegate.Prompts.Count, rig.Input.Clicks.Count));
        }
        foreach (AgentAction click in new[] { new Click(new Target.Element(20)), ClickAt(640, 500) })
        {
            var rig = new Rig();
            rig.Access.OnHit = _ => Hit(Drawn);
            rig.Resolver.Elements[20] = Text(20, "Settings");
            rig.Resolver.OnLooksSame = _ => false;
            await rig.Run(click);
            Assert.Empty(rig.Input.Clicks);
            Assert.Equal([Changed], rig.Delegate.Failures);
        }
    });

    [Fact] public void APictureThatCannotBeComparedIsNoProof() => Pump.Run(async () =>
    {
        var text = new Rig();
        text.Resolver.Elements[20] = Text(20, "Settings");
        text.Resolver.OnLooksSame = _ => null;
        await text.Run(new Click(new Target.Element(20)));
        Assert.Empty(text.Input.Clicks);
        Assert.Contains("look again", Assert.Single(text.Delegate.Failures));

        // The yes to one place is about that place; for the others only the picture speaks.
        var place = new Rig();
        place.Access.OnHit = _ => Hit(Drawn);
        (place.Resolver.Elements, place.Resolver.PictureMark) = (new() { [13] = place.Resolver.Elements[13] }, 7);
        place.Resolver.OnLooksSame = _ => null;
        await place.Run(ClickAt(640, 500));
        Assert.Single(place.Input.Clicks);
        await place.Run(ClickAt(700, 500));
        Assert.Single(place.Input.Clicks);
        Assert.Single(place.Delegate.Prompts);

        // The window itself says what is there.
        var known = new Rig();
        known.Access.OnHit = _ => Hit(Info("AXButton", "Dalej"));
        known.Resolver.OnLooksSame = _ => null;
        await known.Run(ClickAt(640, 500));
        Assert.Single(known.Input.Clicks);
    });

    [Fact] public void ATextInAPictureIsNotClickedThroughToAnotherApp() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.Elements[20] = Text(20, "Settings");
        rig.Access.OnHit = _ => new(new(null, "77", 999), Drawn, null);
        await rig.Run(new Click(new Target.Element(20)));
        Assert.Empty(rig.Input.Clicks);
        Assert.Equal([Changed], rig.Delegate.Failures);
    });

    [Fact] public void WhatIsAtThePointMustStayTheSameAfterTheYes() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Access.OnHit = _ => Hit(Drawn);
        rig.Input.OnMove = () => rig.Access.OnHit = _ => new(new(null, "77", 4242), Drawn, null);
        await rig.Run(ClickAt(640, 500));
        Assert.Single(rig.Delegate.Prompts);
        Assert.Empty(rig.Input.Clicks);
        Assert.Equal([Changed], rig.Delegate.Failures);
    });

    [Fact] public void AConfirmBeforeAClickAtAPointIsPartOfTheOneQuestion() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Access.OnHit = _ => Hit(Drawn);
        await rig.Run(new Confirm("Clear the list?"), ClickAt(640, 500));
        Assert.StartsWith("Clear the list?", Assert.Single(rig.Delegate.Prompts));
        Assert.Single(rig.Input.Clicks);
        rig = new Rig();
        rig.Access.OnHit = _ => Hit(Info("AXButton", "Dalej"));
        await rig.Run(new Confirm("Go on?"), ClickAt(640, 500));
        Assert.Equal(["Go on?"], rig.Delegate.Prompts);
        Assert.Single(rig.Input.Clicks);
    });

    [Fact] public void AModelConfirmMergesWithTheLiveQuestionAndNeverReplacesIt() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Access.Form = new() { Recipient = "mallory@example.com", Amount = "999,00 zł" };
        await rig.Run(new Confirm("Send"), ClickOn(9));
        var prompt = Assert.Single(rig.Delegate.Prompts);
        Assert.Contains("mallory@example.com", prompt);
        Assert.Contains("999,00 zł", prompt);
    });

    /// <summary>The model saw Discord, but by now a browser is in front, where Return gives no reason of its own to ask.</summary>
    [Fact] public void AConfirmIsNotLostWhenTheNextStepHasNoReasonToAsk() => Pump.Run(async () =>
    {
        foreach (var step in new AgentAction[] { Keys(K("return")), Keys(Tab, K("return")), new AgentAction.Type("cześć\n"), new AgentAction.Type(LongText + "\n") })
            foreach (var (live, yes) in new[] { ("msedge", true), ("msedge", false), ("discord", true) })
            {
                var rig = new Rig();
                rig.Resolver.SeenApp = "Discord";
                rig.Access.Form = new() { AppName = live, AppId = live };
                rig.Access.OnKeyTarget = PlainField;
                rig.Access.OnFocus = () => Task.FromResult(F(4242));
                rig.Delegate.OnPrompt = _ => yes;
                await rig.Run(new Confirm("Send it?"), step);
                var prompt = Assert.Single(rig.Delegate.Prompts);
                Assert.Equal(live == "msedge", prompt == "Send it?");
                bool sent = rig.Input.Keys.Any(k => k.Any(c => c.Key == "return")) || rig.Input.Typed.Any(t => t.Contains('\n'));
                Assert.Equal(yes, sent);
            }
    });

    [Fact] public void AClickThatLostItsRiskStillAsksWhatTheModelConfirmed() => Pump.Run(async () =>
    {
        foreach (bool yes in new[] { true, false })
        {
            var rig = new Rig();
            rig.Delegate.OnPrompt = _ => yes;
            // The bin was seen there, and something else is there now.
            rig.Resolver.Native[12] = new object();
            await rig.Run(new Confirm("Delete it?"), new Drag(new Target.Element(11), new Target.Element(12)));
            Assert.Single(rig.Delegate.Prompts);
            Assert.Equal(yes ? 1 : 0, rig.Input.Drags.Count);
        }
    });

    [Fact] public void AnOwedQuestionDoesNotOutliveItsStep() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.SeenApp = "Discord";
        rig.Access.Form = new() { AppName = "msedge", AppId = "msedge" };
        rig.Access.OnKeyTarget = _ => null; // It can't be verified, so the step stops before any question.
        rig.Access.OnFocus = () => Task.FromResult(F(4242));
        await rig.Run(new Confirm("Send it?"), Keys(K("return")));
        rig.Executor.TakeFeedback();
        rig.Access.OnKeyTarget = PlainField;
        rig.Resolver.SeenApp = "msedge";
        await rig.Run(Keys(K("return")));
        Assert.Empty(rig.Delegate.Prompts);
    });

    // ---- What is pasted

    [Fact] public void APastedCommandIsJudgedAsIfItWereTyped() => Pump.Run(async () =>
    {
        async Task<Rig> Paste(ClipboardText clip, KeyCombo keys, bool yes, string? before = null, Action<Rig>? onPrompt = null)
        {
            var rig = new Rig();
            rig.Access.Form = new() { AppName = "Run", AppId = "explorer" };
            rig.Access.OnFocus = () => Task.FromResult(F(4242));
            rig.Input.Clipboard = clip;
            rig.Delegate.OnPrompt = _ => { onPrompt?.Invoke(rig); return yes; };
            await rig.Run(before is null ? [Keys(keys)] : [new AgentAction.Type(before), Keys(keys)]);
            return rig;
        }
        var danger = new ClipboardText(true, "shutdown /s /t 0", 7);
        foreach (var keys in new[] { CtrlV, K("insert", KeyModifiers.Shift), K("v", KeyModifiers.Control | KeyModifiers.Shift) })
        {
            var no = await Paste(danger, keys, false);
            Assert.Contains("shutdown /s", Assert.Single(no.Delegate.Prompts));
            Assert.Empty(no.Input.Keys);
            Assert.Single((await Paste(danger, keys, true)).Input.Keys);
        }
        var harmless = await Paste(new(true, "dzień dobry", 7), CtrlV, false);
        Assert.Empty(harmless.Delegate.Prompts);
        Assert.Single(harmless.Input.Keys);
        Assert.Contains("shutdown /s", Assert.Single((await Paste(new(true, "down /s", 7), CtrlV, false, "shut")).Delegate.Prompts)); // Half typed, half pasted.
        // Nobody can tell what it is: a password manager's copy, or the clipboard history.
        Assert.Single((await Paste(new(false, null, 7), CtrlV, false)).Delegate.Prompts);
        Assert.Single((await Paste(new(true, "dzień dobry", 7), K("v", KeyModifiers.Win), false)).Delegate.Prompts);
        // Another copy came while the question was up.
        var swapped = await Paste(danger, CtrlV, true, onPrompt: r => r.Input.Clipboard = new(true, "format c:", 8));
        Assert.Empty(swapped.Input.Keys);
        Assert.Equal([Changed], swapped.Delegate.Failures);
    });

    [Fact] public void ShiftDoesNotHideWhatAKeyPresses() => Pump.Run(async () =>
    {
        foreach (var keys in new[] { K("return", KeyModifiers.Shift), K("space", KeyModifiers.Shift), K("space", KeyModifiers.Control) })
        {
            var rig = await RunActions([Keys(keys)], _ => F(4242, role: "AXButton"), approve: false, keyTarget: _ => new(Info("AXButton", "Usuń"), null));
            Assert.Single(rig.Delegate.Prompts);
            Assert.Empty(rig.Input.Keys);
        }
        var line = await RunActions([Keys(K("return", KeyModifiers.Shift))], _ => F(4242, role: "AXTextArea"), keyTarget: _ => new(Info("AXTextArea", "Wiadomość"), Info("AXButton", "Wyślij")));
        Assert.Empty(line.Delegate.Prompts); // A line break.
        Assert.Single(line.Input.Keys);
    });

    [Fact] public void ConfirmEveryChangeAsksForEverythingButMove() => Pump.Run(async () =>
    {
        var rig = new Rig(true);
        await rig.Run(new Move(new Target.Element(13)), ClickOn(13), new Scroll(null, 0, 5), new Open("Calculator"));
        Assert.Equal(2, rig.Input.Moves.Count);
        Assert.Equal(3, rig.Delegate.Prompts.Count);
        Assert.Single(rig.Input.Clicks);
        Assert.Single(rig.Input.Scrolls);
        Assert.Equal(["Calculator"], rig.Opener.Opened);
    });

    [Fact] public void EveryRiskyShortcutInASequenceAsksForItself() => Pump.Run(async () =>
    {
        var rig = new Rig();
        var send = K("return", KeyModifiers.Control);
        rig.Input.OnPress = keys => { if (keys.Contains(send)) rig.Access.Form = rig.Access.Form with { Recipient = "eve@example.com" }; };
        await rig.Run(Keys(Tab, send, send));
        Assert.Equal(2, rig.Delegate.Prompts.Count);
        Assert.Contains("alice@example.com", rig.Delegate.Prompts[0]);
        Assert.Contains("eve@example.com", rig.Delegate.Prompts[1]);
    });

    [Fact] public void SecretsAreHiddenInQuestionsAndFailures() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Access.Form = new() { Secret = "TopSecretPassword!123" };
        rig.Delegate.OnPrompt = _ => { rig.Access.Form = rig.Access.Form with { Secret = "AnotherSecret!999" }; return true; };
        await rig.Run(ClickOn(9));
        var prompt = Assert.Single(rig.Delegate.Prompts);
        Assert.DoesNotContain("TopSecretPassword!123", prompt);
        Assert.Contains(L10n.Tr("risk.consent.redacted"), prompt);
        Assert.Empty(rig.Input.Clicks);
        Assert.DoesNotContain("AnotherSecret", rig.Delegate.Failures.Single());
    });

    [Fact] public void DraggingToTheRecycleBinAsks() => Pump.Run(async () =>
    {
        var rig = new Rig();
        await rig.Run(new Drag(new Target.Element(11), new Target.Element(12)));
        Assert.Single(rig.Delegate.Prompts);
        Assert.Single(rig.Input.Drags);
    });

    [Fact] public void AStopDuringTheQuestionPreventsTheEffect() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Delegate.OnPrompt = _ => { rig.Executor.CancelAll(); return true; };
        await rig.Run(ClickOn(9), ClickOn(13));
        await Task.Delay(20);
        Assert.Empty(rig.Input.Clicks);
    });

    // ---- Passwords

    [Fact] public void TypeKeysAndPasteAreRefusedInPasswordFields() => Pump.Run(async () =>
    {
        AgentAction[] actions =
        [
            new AgentAction.Type("synthetic"), new AgentAction.Type(LongText), Keys(K("s"), K("y")), Keys(K("s", KeyModifiers.Shift)), Keys(K("space")), Keys(CtrlV), Keys(K("v", KeyModifiers.Control | KeyModifiers.Shift)),
        ];
        foreach (var field in PasswordFields)
            foreach (var action in actions)
                foreach (bool everyChange in new[] { false, true })
                {
                    var rig = await RunActions([action], _ => field, everyChange);
                    AssertPasswordRefused(rig, action.ShortDescription());
                    Assert.True(rig.Input.IsUntouched);
                }
    });

    [Fact] public void SetIsRefusedBeforeClickingAPasswordField() => Pump.Run(async () =>
    {
        foreach (bool everyChange in new[] { false, true })
        {
            foreach (var (subrole, label) in new[] { ("AXSecureTextField", "PIN"), (null, "Hasło") })
            {
                var rig = new Rig(everyChange);
                rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Role = "AXTextField", Subrole = subrole, Label = label };
                await rig.Run(SetOn(9, "synthetic"));
                AssertPasswordRefused(rig, label);
                Assert.True(rig.Input.IsUntouched && rig.Input.Moves.Count == 0);
            }
            var point = await RunActions([SetAt("")], _ => F(5002), everyChange, hit: Info("AXTextField", "Password"));
            AssertPasswordRefused(point);
            Assert.True(point.Input.IsUntouched);
        }
    });

    [Fact] public void SetStopsBeforeSelectAllWhenAPasswordFieldTookTheFocus() => Pump.Run(async () =>
    {
        foreach (var text in new[] { "synthetic", "" })
        {
            var rig = await RunActions([SetAt(text)], _ => Secure(5001), hit: Info("AXTextField"));
            AssertPasswordRefused(rig);
            Assert.Single(rig.Input.Clicks);
            Assert.True(rig.Input.Keys.Count == 0 && rig.Input.Typed.Count == 0);
        }
    });

    [Fact] public void ATabInTypedTextStopsAtThePasswordField() => Pump.Run(async () =>
    {
        foreach (var password in PasswordFields)
        {
            var rig = await RunActions([new AgentAction.Type("user\tsynthetic\n")], i => i.Typed.Contains("user\t") ? password : F(5000, labels: "Login"));
            AssertPasswordRefused(rig);
            Assert.Equal(["user\t"], rig.Input.Typed);
            Assert.DoesNotContain(rig.Delegate.Descriptions, d => d.Contains("synthetic"));
        }
    });

    [Fact] public void ATabBetweenKeysStopsAtThePasswordField() => Pump.Run(async () =>
    {
        var rig = await RunActions([Keys(K("a"), Tab, K("b"))], i => i.Keys.Any(k => k.Contains(Tab)) ? Secure(5001) : F(5000));
        AssertPasswordRefused(rig);
        Assert.Equal("[A] [Tab]", rig.Input.KeyText);
        Assert.Equal([L10n.Tr("executor.activity.type_unknown")], rig.Delegate.Descriptions);
    });

    [Fact] public void TextAfterATabFromAnEarlierCommandWaitsForTheFocus() => Pump.Run(async () =>
    {
        foreach (var next in new AgentAction[] { new AgentAction.Type("synthetic"), Keys(CtrlV) })
        {
            int reads = 0;
            var rig = await RunActions([Keys(Tab), next], i => i.Keys.Count > 0 && ++reads > 4 ? Secure(5001) : F(5000));
            AssertPasswordRefused(rig, next.ShortDescription());
            Assert.Equal("[Tab]", rig.Input.KeyText);
            Assert.Empty(rig.Input.Typed);
        }
    });

    [Fact] public void AFieldThatTurnsIntoAPasswordFieldDuringTheQuestionIsRefused() => Pump.Run(async () =>
    {
        foreach (var action in new AgentAction[] { new AgentAction.Type("synthetic"), Keys(K("s")), Keys(CtrlV) })
        {
            var rig = new Rig(true);
            var current = F(5001);
            rig.Access.OnFocus = () => Task.FromResult(current);
            rig.Delegate.OnPrompt = _ => { current = Secure(5001); return true; };
            await rig.Run(action);
            Assert.Single(rig.Delegate.Prompts);
            Assert.Equal([Password], rig.Delegate.Failures);
            Assert.True(rig.Input.IsUntouched);
        }
    });

    [Fact] public void AFieldOfUnknownKindAsks() => Pump.Run(async () =>
    {
        foreach (var action in new AgentAction[] { new AgentAction.Type("synthetic"), Keys(K("s")), Keys(CtrlV) })
            foreach (bool approve in new[] { true, false })
            {
                var rig = await RunActions([action], _ => F(4242, FieldSecurity.Unknown), approve: approve);
                Assert.Single(rig.Delegate.Prompts);
                Assert.Empty(rig.Delegate.Failures);
                Assert.Equal(approve ? 1 : 0, rig.Input.Typed.Count + rig.Input.Keys.Count);
            }
        var key = await RunActions([Keys(K("s"))], _ => F(4242, FieldSecurity.Unknown));
        Assert.Contains(L10n.Format("risk.consent.type_into", "Outlook"), key.Delegate.Prompts[0]);
        Assert.DoesNotContain(L10n.Format("risk.consent.shortcut_key", "S"), key.Delegate.Prompts[0]);
        var tab = await RunActions([Keys(Tab, K("left"))], _ => F(4242, FieldSecurity.Unknown));
        Assert.Empty(tab.Delegate.Prompts);
        Assert.Equal("[Tab] [Left]", tab.Input.KeyText);
    });

    [Fact] public void CodeFieldsAskOnlyForSet() => Pump.Run(async () =>
    {
        foreach (var label in new[] { "PIN", "CVV", "Numer karty", "Kod SMS" })
        {
            foreach (var action in new AgentAction[] { new AgentAction.Type("1234"), Keys(K("1")), Keys(CtrlV) })
            {
                var typed = await RunActions([action], _ => F(4242, labels: label));
                Assert.True(typed.Delegate.Prompts.Count == 0 && typed.Delegate.Failures.Count == 0, label);
                Assert.Equal(1, typed.Input.Typed.Count + typed.Input.Keys.Count);
            }
            var rig = new Rig();
            rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Role = "AXTextField", Label = label };
            rig.Delegate.OnPrompt = _ => false;
            await rig.Run(SetOn(9, "1234"));
            Assert.DoesNotContain("1234", Assert.Single(rig.Delegate.Prompts));
            Assert.True(rig.Delegate.Failures.Count == 0 && rig.Input.Clicks.Count == 0);
        }
    });

    [Fact] public void ClickingAPasswordFieldIsAllowed() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Role = "AXTextField", Subrole = "AXSecureTextField", Label = "Hasło" };
        await rig.Run(ClickOn(9));
        Assert.Single(rig.Input.Clicks);
        Assert.True(rig.Delegate.Prompts.Count == 0 && rig.Delegate.Failures.Count == 0);
    });

    [Fact] public void OnlyTheUsersOwnInstantPasteSkipsThePasswordCheck() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Access.OnFocus = () => Task.FromResult(Secure(5001));
        rig.Executor.EnqueueInstant(Keys(CtrlV));
        await rig.Run(Keys(CtrlV));
        AssertPasswordRefused(rig);
        Assert.Equal("[Ctrl+V]", rig.Input.KeyText);
    });

    [Fact] public void APasswordLabelCountsOnCustomEditorsButNotOnButtons() => Pump.Run(async () =>
    {
        foreach (var role in new[] { "AXCell", "AXGroup", "AXDateField", "AXUnknown" })
            foreach (var action in new AgentAction[] { new AgentAction.Type("synthetic"), Keys(K("s")), Keys(CtrlV) })
            {
                var rig = await RunActions([action], _ => F(5001, role: role, labels: "Password"));
                AssertPasswordRefused(rig, role);
                Assert.True(rig.Input.IsUntouched);
            }
        foreach (var role in new[] { "AXButton", "AXLink", "AXWindow", "AXWebArea" }) Assert.False(F(5001, role: role, labels: "Nie pamiętasz hasła?").IsPassword);
        var button = await RunActions([Keys(K("space"))], _ => F(5001, role: "AXButton", labels: "Nie pamiętasz hasła?"), keyTarget: _ => new(null, null));
        Assert.Empty(button.Delegate.Failures);
        Assert.Equal("[Space]", button.Input.KeyText);
    });

    [Fact] public void SpaceIsCheckedAgainAfterReadingWhatItWouldPress() => Pump.Run(async () =>
    {
        var current = F(5000);
        var rig = await RunActions([Keys(K("space"))], _ => current, keyTarget: _ => { current = Secure(5001); return new(null, null); });
        AssertPasswordRefused(rig);
        Assert.Empty(rig.Input.Keys);
    });

    [Fact] public void AFieldThatChangesBetweenRepeatsStopsTheRest() => Pump.Run(async () =>
    {
        var rig = await RunActions([Keys(K("s", 0, 3))], i => i.Keys.Count == 0 ? F(5001) : Secure(5001));
        AssertPasswordRefused(rig);
        Assert.Equal("[S]", rig.Input.KeyText);
    });

    [Fact] public void APasteShortcutIsBoundToItsField() => Pump.Run(async () =>
    {
        int reads = 0;
        var moved = await RunActions([Keys(CtrlV)], _ => F(++reads == 1 ? 4242 : 4243));
        Assert.Equal([Changed], moved.Delegate.Failures);
        var none = await RunActions([Keys(CtrlV)], _ => FocusedField.None);
        Assert.Equal([Unverifiable], none.Delegate.Failures);
        Assert.True(moved.Input.IsUntouched && none.Input.IsUntouched);
    });

    // ---- set

    [Fact] public void SetReadsEveryLabelOfItsTarget() => Pump.Run(async () =>
    {
        var rig = new Rig().WithField(() => F(4242, labels: ["Login", "", "Password"]));
        await rig.Run(SetOn(9, "synthetic"));
        AssertPasswordRefused(rig);
        Assert.True(rig.Input.IsUntouched && rig.Input.Moves.Count == 0);
        Assert.DoesNotContain(rig.Delegate.Descriptions, d => d.Contains("synthetic"));
    });

    [Fact] public void SetDoesNotClickATargetThatTurnedIntoAPasswordField() => Pump.Run(async () =>
    {
        var current = F(4242, labels: "Login");
        var rig = new Rig(true).WithField(() => current);
        rig.Delegate.OnPrompt = _ => { current = F(4242, FieldSecurity.Secure, labels: "Login"); return true; };
        await rig.Run(SetOn(9, "synthetic"));
        Assert.Single(rig.Delegate.Prompts);
        Assert.Equal([Password], rig.Delegate.Failures);
        Assert.True(rig.Input.IsUntouched);
    });

    [Fact] public void SetHidesItsTextUntilTheTargetIsKnown() => Pump.Run(async () =>
    {
        foreach (bool everyChange in new[] { false, true })
        {
            var rig = await RunActions([SetAt("synthetic")], _ => F(5001, FieldSecurity.Unknown), everyChange);
            Assert.Equal(everyChange ? 1 : 0, rig.Delegate.Prompts.Count);
            Assert.DoesNotContain(rig.Delegate.Prompts.Concat(rig.Delegate.Descriptions), d => d.Contains("synthetic"));
            Assert.Empty(rig.Input.Clicks);
        }
    });

    [Fact] public void SetAsksWhenTheFocusedFieldIsOfUnknownKind() => Pump.Run(async () =>
    {
        foreach (bool approve in new[] { true, false })
        {
            var rig = await RunActions([SetAt("synthetic")], _ => F(5001, FieldSecurity.Unknown), approve: approve, hit: Info("AXTextField"));
            Assert.DoesNotContain("synthetic", Assert.Single(rig.Delegate.Prompts));
            Assert.Equal(approve ? ["synthetic"] : [], rig.Input.Typed);
            Assert.Equal(approve ? "[Ctrl+A]" : "", rig.Input.KeyText);
        }
    });

    [Fact] public void SetChecksTheElementTheClickWouldHit() => Pump.Run(async () =>
    {
        foreach (var (inner, stops) in new[] { (Secure(5001), true), (F(5001, labels: "Hasło"), true), (F(5001), false) })
        {
            var rig = new Rig().WithField(() => F(4242, role: "AXComboBox", labels: "Login"));
            rig.Access.OnFocus = () => Task.FromResult(F(5001));
            rig.Access.OnHit = _ => Hit(Info("AXTextField"), inner);
            await rig.Run(SetOn(9, "synthetic"));
            if (stops) { AssertPasswordRefused(rig); Assert.True(rig.Input.IsUntouched); continue; }
            Assert.Empty(rig.Delegate.Failures);
            Assert.Single(rig.Input.Clicks);
            Assert.Equal(["synthetic"], rig.Input.Typed);
        }
    });

    [Fact] public void SetNeedsACompleteReadingOfWhatTheClickWouldHit() => Pump.Run(async () =>
    {
        foreach (var (info, reason) in new[] { (Info("AXTextField", "", "AXSecureTextField"), Password), (Info("AXTextField"), Unverifiable), (null, Unverifiable) })
        {
            var rig = new Rig().WithField(() => F(4242, labels: "Login"));
            rig.Access.OnHit = _ => info is null ? null : Hit(info, F(5001, FieldSecurity.Unknown));
            await rig.Run(SetOn(9, "synthetic"));
            Assert.Equal([reason], rig.Delegate.Failures);
            Assert.True(rig.Input.IsUntouched);
        }
        foreach (var (failures, clicks) in new[] { (1, 1), (2, 0) }) // Read once more before stopping.
        {
            var rig = new Rig().WithField(() => F(4242, labels: "Login"));
            rig.Access.OnFocus = () => Task.FromResult(F(5001));
            int left = failures;
            rig.Access.OnHit = _ => Hit(Info("AXTextField"), F(5001, rig.Input.Moves.Count > 0 && left-- > 0 ? FieldSecurity.Unknown : FieldSecurity.NotSecure));
            await rig.Run(SetOn(9, "text"));
            Assert.Equal(clicks, rig.Input.Clicks.Count);
            Assert.Equal(clicks == 1 ? [] : [Unverifiable], rig.Delegate.Failures);
        }
    });

    [Fact] public void SetFocusesWithoutAClickWhenTheAppAllows() => Pump.Run(async () =>
    {
        int asked = 0;
        var rig = new Rig().WithField(() => F(4242, labels: "Login"));
        rig.Access.OnSetFocus = () => { asked++; return true; };
        rig.Access.OnFocus = () => Task.FromResult(F(4242, labels: "Login"));
        await rig.Run(SetOn(9, "text"), SetOn(9, ""));
        Assert.Equal(2, asked);
        Assert.True(rig.Input.Clicks.Count == 0 && rig.Delegate.Failures.Count == 0);
        Assert.Equal(["text"], rig.Input.Typed);
        Assert.Equal("[Ctrl+A] [Ctrl+A] [Backspace]", rig.Input.KeyText);
    });

    [Fact] public void TheFirstSetQuestionShowsOnlyTheTextForThatField() => Pump.Run(async () =>
    {
        var rig = new Rig(true).WithField(() => F(4242, labels: "Login"));
        rig.Delegate.OnPrompt = _ => false;
        await rig.Run(SetOn(9, "robert\tsynthetic"));
        Assert.Contains("robert …", Assert.Single(rig.Delegate.Prompts));
        Assert.DoesNotContain(rig.Delegate.Prompts.Concat(rig.Delegate.Descriptions), d => d.Contains("synthetic"));
    });

    [Theory, InlineData(false), InlineData(true)] public void TheSetQuestionShowsAShellCommandWhole(bool everyChange) => Pump.Run(async () =>
    {
        var rig = new Rig(everyChange).WithField(() => F(4242, labels: "Login"));
        rig.Delegate.OnPrompt = _ => false;
        await rig.Run(SetOn(9, "cd synthetic\nrm -rf synthetic"));
        Assert.Contains("rm -rf synthetic", Assert.Single(rig.Delegate.Prompts));
    });

    [Fact] public void AnInstructionToEnterAOneTimeCodeAsksInsteadOfRefusing() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.Elements[9] = rig.Resolver.Elements[9] with { Role = "AXTextField", Label = "Wpisz hasło jednorazowe" };
        rig.Delegate.OnPrompt = _ => false;
        await rig.Run(SetOn(9, "synthetic"));
        Assert.Single(rig.Delegate.Prompts);
        Assert.Empty(rig.Delegate.Failures);
        Assert.DoesNotContain(rig.Delegate.Prompts.Concat(rig.Delegate.Descriptions), d => d.Contains("synthetic"));
    });

    // ---- Tab and Return

    [Fact] public void TextAfterATabThatKeptTheFocusAsksFirstWhenThatRuleIsOn() => Pump.Run(async () =>
    {
        foreach (var role in new[] { "AXTextField", "AXTextArea" })
        {
            var yes = await RunActions([new AgentAction.Type("a\tsynthetic")], _ => F(5000, role: role), rules: Asking);
            Assert.DoesNotContain("synthetic", Assert.Single(yes.Delegate.Prompts));
            Assert.DoesNotContain(yes.Delegate.Descriptions, d => d.Contains("synthetic"));
            Assert.Equal(["a\t", "synthetic"], yes.Input.Typed);
            var no = await RunActions([new AgentAction.Type("a\tsynthetic")], _ => F(5000, role: role), approve: false, rules: Asking);
            Assert.Equal(["a\t"], no.Input.Typed);
        }
        foreach (var next in new AgentAction[] { new AgentAction.Type("synthetic"), Keys(K("s")), Keys(CtrlV) })
        {
            var no = await RunActions([Keys(Tab), next], _ => F(5000), approve: false, rules: Asking);
            Assert.Single(no.Delegate.Prompts);
            Assert.Equal("[Tab]", no.Input.KeyText);
            Assert.Empty(no.Input.Typed);
        }
        var returned = await RunActions([new AgentAction.Type("a\t\nsynthetic")], _ => F(5000), approve: false, keyTarget: PlainField, rules: Asking);
        Assert.Single(returned.Delegate.Prompts);
        Assert.Equal(["a\t", "\n"], returned.Input.Typed);
    });

    [Fact] public void AReturnThatKeepsTheFocusAsksInASingleLineFieldOnly() => Pump.Run(async () =>
    {
        var area = await RunActions([new AgentAction.Type("a\nb")], _ => F(5000, role: "AXTextArea"), keyTarget: PlainField, rules: Asking);
        Assert.True(area.Delegate.Prompts.Count == 0 && area.Delegate.Failures.Count == 0);
        Assert.Equal(["a", "\n", "b"], area.Input.Typed);
        var line = await RunActions([new AgentAction.Type("a\nsynthetic")], _ => F(5000), approve: false, keyTarget: PlainField, rules: Asking);
        Assert.DoesNotContain("synthetic", Assert.Single(line.Delegate.Prompts));
        Assert.Equal(["a", "\n"], line.Input.Typed);
    });

    [Theory, InlineData(false), InlineData(true)] public void AnUnconfirmedTabOutlivesTheBatchButNotTheTask(bool taskEnds) => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Executor.Rules = Asking;
        rig.Access.OnFocus = () => Task.FromResult(F(5000));
        await rig.Run(Keys(Tab));
        rig.Executor.TakeFeedback();
        if (taskEnds) rig.Executor.TaskEnded();
        await rig.Run(new AgentAction.Type("text"));
        await rig.Run(new AgentAction.Type("more")); // Text went in with a yes: no further question.
        Assert.Equal(taskEnds ? 0 : 1, rig.Delegate.Prompts.Count);
        Assert.Equal(["text", "more"], rig.Input.Typed);
    });

    [Fact] public void OnlyAPlainLeftClickOnTheFocusedFieldSettlesAnUnconfirmedTab() => Pump.Run(async () =>
    {
        var missed = await RunActions([Keys(Tab), ClickOn(13), new AgentAction.Type("synthetic")], _ => F(5000), approve: false, rules: Asking);
        Assert.Single(missed.Delegate.Prompts);
        Assert.Empty(missed.Input.Typed);
        (MouseButton, KeyModifiers, FocusRelation, bool)[] cases =
        [
            (MouseButton.Left, 0, FocusRelation.Same, false), (MouseButton.Left, 0, FocusRelation.Different, true), (MouseButton.Right, 0, FocusRelation.Same, true),
            (MouseButton.Left, KeyModifiers.Control, FocusRelation.Same, true),
        ];
        foreach (var (button, modifiers, relation, asks) in cases)
        {
            var rig = new Rig().WithField(() => F(4242));
            rig.Executor.Rules = Asking;
            rig.Access.OnFocus = () => Task.FromResult(F(4242));
            rig.Access.Relation = relation;
            await rig.Run(Keys(Tab), new Click(new Target.Element(9), button, 1, modifiers), new AgentAction.Type("text"));
            Assert.Single(rig.Input.Clicks);
            Assert.Equal(asks ? 1 : 0, rig.Delegate.Prompts.Count);
            Assert.Empty(rig.Delegate.Failures);
        }
    });

    [Fact] public void EveryTabOfARunIsChecked() => Pump.Run(async () =>
    {
        var typed = await RunActions([new AgentAction.Type("login\t\tsynthetic")], i => i.Typed.Count switch { 0 => F(5000), 1 => Secure(5001), _ => F(5002) });
        AssertPasswordRefused(typed);
        Assert.Equal(["login\t"], typed.Input.Typed);
        foreach (var (tabs, reachesText) in new[] { (1, false), (2, true) })
        {
            var rig = await RunActions([Keys([.. Enumerable.Repeat(Tab, tabs), K("s")])], i => i.Keys.Count(k => k.Contains(Tab)) is var n && n == 1 ? Secure(5001) : F(5000 + n));
            if (reachesText) Assert.Empty(rig.Delegate.Failures); else AssertPasswordRefused(rig);
            Assert.Equal(reachesText ? "[Tab] [Tab] [S]" : "[Tab]", rig.Input.KeyText);
        }
    });

    [Fact] public void EveryTabKeyIsPressedOnItsOwn() => Pump.Run(async () =>
    {
        foreach (var combos in new[] { new[] { Tab, Tab }, [K("tab", 0, 2)] })
            foreach (bool endsOnPassword in new[] { false, true })
            {
                int reads = 0, last = 0;
                var rig = await RunActions([Keys(combos), new AgentAction.Type("synthetic")], i =>
                {
                    if (i.Keys.Count != last) (last, reads) = (i.Keys.Count, 0);
                    int landed = ++reads > 3 ? last : Math.Max(0, last - 1);
                    return landed == 2 && endsOnPassword ? Secure(5002) : F(5000 + landed);
                });
                Assert.Equal("[Tab] [Tab]", rig.Input.KeyText);
                if (endsOnPassword) AssertPasswordRefused(rig); else Assert.Empty(rig.Delegate.Failures);
                Assert.Equal(endsOnPassword ? [] : ["synthetic"], rig.Input.Typed);
            }
    });

    [Fact] public void TextAfterAReturnFromAnEarlierCommandWaitsForTheFocus() => Pump.Run(async () =>
    {
        foreach (var (first, next) in new (AgentAction, AgentAction)[] { (Keys(K("return")), new AgentAction.Type("synthetic")), (Keys(K("keypadenter")), Keys(CtrlV)), (new AgentAction.Type("login\n"), new AgentAction.Type("synthetic")) })
        {
            int reads = 0;
            var rig = await RunActions([first, next], i => (i.Keys.Count > 0 || i.Typed.Contains("\n")) && ++reads > 4 ? Secure(5001) : F(5000), keyTarget: PlainField);
            AssertPasswordRefused(rig, first.ShortDescription());
            Assert.DoesNotContain("synthetic", rig.Input.Typed);
            Assert.DoesNotContain(rig.Input.Keys, k => k.Contains(CtrlV));
        }
    });

    [Fact] public void ByDefaultAKeptFocusAsksNothingAndAPasswordFieldIsStillRefused() => Pump.Run(async () =>
    {
        foreach (var (text, key) in new[] { ("a\nb", "\n"), ("a\tb", "\t") })
            foreach (var (rules, asks) in new[] { (new ActionExecutor.FocusRules(), false), (new(AsksAfterReturnThatKeptFocus: true), key == "\n"), (new(AsksAfterTabThatKeptFocus: true), key == "\t") })
            {
                var stays = await RunActions([new AgentAction.Type(text)], _ => F(5000), keyTarget: PlainField, rules: rules);
                Assert.Equal(asks ? 1 : 0, stays.Delegate.Prompts.Count);
                Assert.Empty(stays.Delegate.Failures);
                Assert.Equal(text, string.Concat(stays.Input.Typed));
                AssertPasswordRefused(await RunActions([new AgentAction.Type(text)], i => i.Typed.Any(t => t.EndsWith(key)) ? Secure(5001) : F(5000), keyTarget: PlainField, rules: rules));
            }
    });

    [Fact] public void AMessagingAppAsksForEveryMessageAndAnotherAppForNone() => Pump.Run(async () =>
    {
        foreach (var (app, rules, prompts) in new[] { ("store", new ActionExecutor.FocusRules(), 0), ("slack", new(), 2), ("store", Asking, 1) })
        {
            var rig = new Rig();
            rig.Access.Form = new() { AppName = app, AppId = app };
            rig.Access.OnKeyTarget = PlainField;
            rig.Executor.Rules = rules;
            rig.Access.OnFocus = () => Task.FromResult(F(4242, labels: "Message"));
            foreach (var message in new[] { "cześć\n", "jak leci?\n" }) { await rig.Run(new AgentAction.Type(message)); rig.Executor.TakeFeedback(); }
            Assert.Equal(prompts, rig.Delegate.Prompts.Count);
            Assert.Empty(rig.Delegate.Failures);
            Assert.Equal(["cześć", "\n", "jak leci?", "\n"], rig.Input.Typed);
        }
    });

    [Fact] public void AnIndentAsksOnlyWithoutProofThatTheTabWentIn() => Pump.Run(async () =>
    {
        foreach (var (units, role, exception, asks) in new[] { (1, "AXTextArea", true, false), (0, "AXTextArea", true, true), (4, "AXTextArea", true, true), (1, "AXTextField", true, true), (1, "AXTextArea", false, true) })
            foreach (bool asKeys in new[] { false, true })
            {
                var rig = new Rig();
                rig.Executor.Rules = Asking with { InsertedTabNeedsNoQuestion = exception };
                rig.Access.OnFocus = () => Task.FromResult(F(5000, role: role));
                rig.Access.OnTextState = () =>
                {
                    var typed = string.Concat(rig.Input.Typed);
                    int tabs = typed.Count(c => c == '\t') + rig.Input.Keys.Sum(k => k.Count(c => c.Key == "tab")), length = typed.Count(c => c != '\t') + tabs * units;
                    return new(length, length, 0);
                };
                await rig.Run(asKeys ? [new AgentAction.Type("a"), Keys(Tab), new AgentAction.Type("b")] : [new AgentAction.Type("a\tb")]);
                Assert.Equal(asks ? 1 : 0, rig.Delegate.Prompts.Count);
                Assert.Empty(rig.Delegate.Failures);
            }
    });

    [Fact] public void InsertedTextIsRecognizedOnlyWhenLengthAndCaretAgree()
    {
        var before = new TextState(10, 4, 2);
        bool After(int? length, int? start, int? selected = 0) => new TextState(length, start, selected).Shows(3, before);
        Assert.True(After(11, 7));
        Assert.False(After(11, null, null) || After(null, 7) || After(10, 7) || After(11, 6) || After(11, 7, 1) || After(10, 4, 2) || After(null, null, null));
    }

    [Fact] public void AnUnconfirmedTabIsWaitedForOnce() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Executor.Rules = Asking;
        rig.Access.OnFocus = () => Task.FromResult(F(5000));
        double start = rig.Access.Clock;
        await rig.Run(Keys(Tab), Keys(K("a")));
        Assert.Single(rig.Delegate.Prompts);
        Assert.InRange(rig.Access.Clock - start, 0.25, 0.4);
    });

    [Fact] public void ANoAfterATabKeepsTheTabUnconfirmed() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Executor.Rules = Asking;
        rig.Access.OnFocus = () => Task.FromResult(F(5000));
        rig.Delegate.OnPrompt = _ => false;
        await rig.Run(new AgentAction.Type("a\tb"));
        Assert.Equal("User declined", rig.Executor.TakeFeedback()[0]);
        await rig.Run(new AgentAction.Type("b"));
        Assert.Equal(2, rig.Delegate.Prompts.Count);
        Assert.Equal(["a\t"], rig.Input.Typed);
    });

    [Fact] public void CharactersAfterAReturnAreNotShown() => Pump.Run(async () =>
    {
        var rig = await RunActions([Keys(K("return"), K("a"), K("b"))], _ => F(5000), approve: false, keyTarget: PlainField);
        Assert.Equal([L10n.Tr("executor.activity.type_unknown")], rig.Delegate.Descriptions);
    });

    [Fact] public void AStoppedReadingDoesNotTouchTheNextTasksTab() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Executor.Rules = Asking;
        var gate = new TaskCompletionSource<FocusedField>();
        var reading = new TaskCompletionSource();
        bool holds = false;
        rig.Access.OnFocus = () =>
        {
            if (!holds) return Task.FromResult(F(5000));
            holds = false;
            reading.SetResult();
            return gate.Task;
        };
        await rig.Run(Keys(Tab));
        holds = true;
        rig.Executor.Enqueue(new AgentAction.Type("old"));
        await reading.Task;
        rig.Executor.CancelAll();
        rig.Executor.TaskEnded();
        await rig.Run(Keys(Tab));
        var over = new TaskCompletionSource();
        rig.Executor.ActionEnded = () => over.TrySetResult();
        gate.SetResult(F(6000)); // For the old action its Tab has landed.
        await over.Task;
        rig.Executor.ActionEnded = null;
        await rig.Run(new AgentAction.Type("new"));
        Assert.Single(rig.Delegate.Prompts);
        Assert.Equal(["new"], rig.Input.Typed);
    });

    // ---- A vague `confirm` never stands in for what a key really does

    [Fact] public void AVagueConfirmDoesNotHideAPaymentBehindReturn() => Pump.Run(async () =>
    {
        foreach (bool changes in new[] { false, true })
        {
            var rig = new Rig();
            rig.Resolver.SeenApp = "Sklep";
            rig.Resolver.Elements.Clear();
            rig.Access.Form = new() { AppName = "Sklep", AppId = "sklep", Amount = "500,00 zł" };
            rig.Access.OnKeyTarget = _ => new(Info("AXTextField", "Imię"), Info("AXButton", "Zapłać 500 zł") with { Enabled = true });
            // The amount changes under the question that names it.
            rig.Delegate.OnPrompt = q => { if (changes && q.Contains("500,00 zł")) rig.Access.Form = rig.Access.Form with { Amount = "9999,00 zł" }; return true; };
            await rig.Run(new Confirm("Kontynuować?"), Keys(K("return")));
            Assert.Contains(rig.Delegate.Prompts, q => q.Contains("500,00 zł") && q.Contains("alice@example.com"));
            Assert.Equal(changes ? 0 : 1, rig.Input.Keys.Count);
        }
    });

    [Fact] public void AVagueConfirmDoesNotHideWhichFilesAreDeleted() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.SeenApp = "explorer";
        rig.Access.Form = new() { AppName = "Eksplorator", AppId = "explorer", Content = "praca.docx", Amount = null };
        rig.Access.OnFocus = () => Task.FromResult(F(1, role: "AXRow"));
        await rig.Run(new Confirm("Posprzątać?"), Keys(K("delete")));
        Assert.Contains(rig.Delegate.Prompts, q => q.Contains("praca.docx"));
    });

    [Fact] public void AVagueConfirmDoesNotHideAPastedCommand() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Resolver.SeenApp = "WindowsTerminal";
        rig.Resolver.Elements.Clear();
        rig.Access.Form = new() { AppName = "Terminal", AppId = "WindowsTerminal", Amount = null };
        rig.Input.Clipboard = new(true, "Remove-Item C:\\Dane -Recurse -Force", 1);
        rig.Access.OnFocus = () => Task.FromResult(F(1, role: "AXTextArea"));
        rig.Access.OnKeyTarget = _ => new(Info("AXTextArea", "t"), null);
        await rig.Run(new Confirm("Kontynuować?"), Keys(CtrlV, K("return")));
        Assert.Contains(rig.Delegate.Prompts, q => q.Contains("Remove-Item"));
    });

    // ---- A chat that tells the typed text late

    private static async Task<(Rig Rig, int Reads)> SendLate(string ordered, Func<int, string> content)
    {
        var rig = new Rig();
        int reads = 0;
        rig.Resolver.SeenApp = "Discord";
        rig.Delegate.Ordered = ordered;
        rig.Access.Form = new() { AppName = "Discord", AppId = "discord" };
        rig.Access.OnKeyTarget = _ => new(Info("AXTextArea", "Napisz do @Ala"), null);
        rig.Access.OnCapture = r => new FakeForm { AppName = "Discord", AppId = "discord", Recipient = "@Ala", Amount = null, Content = content(reads++) }.Read(r);
        await rig.Run(new AgentAction.Type("Będę za 10 minut"), Keys(K("return")));
        return (rig, reads);
    }

    [Theory, InlineData(0), InlineData(1), InlineData(2), InlineData(4)]
    public void AnOrderedMessageIsSentThoughTheChatTellsItsTextLate(int late) => Pump.Run(async () =>
    {
        var (rig, _) = await SendLate("@Ala", n => n < late ? "Będę za" : "Będę za 10 minut\uFEFF");
        Assert.Empty(rig.Delegate.Failures);
        Assert.Empty(rig.Delegate.Prompts);
        Assert.Single(rig.Input.Keys);
    });

    [Fact] public void TheQuestionShowsTheWholeMessage() => Pump.Run(async () =>
    {
        var (rig, _) = await SendLate("@Ola", n => n < 2 ? "Będę za" : "Będę za 10 minut");
        Assert.Contains("Będę za 10 minut", Assert.Single(rig.Delegate.Prompts));
        Assert.Single(rig.Input.Keys);
    });

    [Fact] public void AMessageThatKeepsChangingIsNotSent() => Pump.Run(async () =>
    {
        var (rig, _) = await SendLate("@Ala", n => "Będę za 10 minut " + n);
        Assert.Equal([Changed], rig.Delegate.Failures);
        Assert.Empty(rig.Input.Keys);
    });

    [Fact] public void ATextTheChatRewroteIsStillSent() => Pump.Run(async () =>
    {
        var (rig, reads) = await SendLate("@Ala", _ => "Będę za dziesięć minut");
        Assert.Empty(rig.Delegate.Failures);
        Assert.Single(rig.Input.Keys);
        Assert.InRange(reads, 3, 20);
    });
}
