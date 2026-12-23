using Hyperglide.Core;
namespace Hyperglide.Platform.Tests;

/// <summary>Upstream's ActionExecutorStopTests and the consent tests with real typing: what a stop leaves undone.</summary>
public sealed class ActionExecutorStopTests
{
    private static AgentAction.Key Keys(string key, KeyModifiers m = 0) => new([new(m, key)]);
    private static FocusedField F(int id, FieldSecurity s = FieldSecurity.NotSecure) => new(new(null, id.ToString(), id), "AXTextField", s, []);

    [Theory, InlineData("v"), InlineData("c"), InlineData("s"), InlineData("a")]
    public void AnInstantKeyForAnAppThatIsNoLongerInFrontIsNotPressed(string key) => Pump.Run(async () =>
    {
        var rig = new Rig();
        FrontApp? front = new(1, "Editor", "editor");
        rig.Access.OnFront = () => front;
        int captures = 0;
        rig.Access.OnCapture = r => { captures++; return rig.Access.Form.Read(r); };
        rig.Executor.EnqueueInstant(Keys(key, KeyModifiers.Control));
        front = new(2, "Bank", "bank");
        await rig.Executor.DrainAsync();
        Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Changed)], rig.Delegate.Failures);
        Assert.Empty(rig.Delegate.Prompts);
        Assert.Equal(0, captures);
        Assert.True(rig.Input.IsUntouched);
    });

    [Fact] public void AnActionStoppedWhileItIsAnnouncedNeverHappens() => Pump.Run(async () =>
    {
        AgentAction[] actions = [new AgentAction.Annotate(new(AnnotationKind.Circle, new Target.Element(9))), new AgentAction.ClearAnnotations(), new AgentAction.Say("hello"), new AgentAction.Confirm("Send?")];
        var rig = new Rig();
        foreach (var action in actions)
        {
            rig.Delegate.OnAnnounce = rig.Executor.CancelAll;
            await rig.Run(action);
            await Task.Delay(10);
        }
        Assert.True(rig.Overlay.Drawn.Count == 0 && rig.Overlay.Cleared == 0 && rig.Delegate.Said.Count == 0 && rig.Delegate.Prompts.Count == 0);
        rig.Delegate.OnAnnounce = null;
        await rig.Run(actions);
        Assert.Single(rig.Overlay.Drawn);
        Assert.Equal(1, rig.Overlay.Cleared);
        Assert.Equal(["hello"], rig.Delegate.Said);
        Assert.Single(rig.Delegate.Prompts);
    });

    [Fact] public void ANoToAFileOpensNothing() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Opener.Prompt = @"open C:\a.pdf?";
        rig.Delegate.OnPrompt = _ => false;
        await rig.Run(new AgentAction.Open(@"C:\a.pdf"));
        Assert.Single(rig.Delegate.Prompts);
        Assert.Empty(rig.Opener.Opened);
        Assert.Contains("User declined", rig.Executor.TakeFeedback()[0]);
    });

    [Fact] public void AnElevatedAppIsRefusedWithAReason() => Pump.Run(async () =>
    {
        var rig = new Rig();
        rig.Access.Blocked = "Regedit";
        await rig.Run(new AgentAction.Type("x"));
        Assert.Contains("Regedit", Assert.Single(rig.Delegate.Failures));
        Assert.True(rig.Input.IsUntouched);
    });

    [Fact] public void ACoveredTargetIsNotClicked() => Pump.Run(async () =>
    {
        foreach (var kind in new[] { CoverageKind.App, CoverageKind.Window, CoverageKind.Dialog })
        {
            var rig = new Rig();
            rig.Resolver.Native[13] = new object();
            rig.Access.Identity = new("AXButton", "Dalej", true);
            rig.Access.Frame = new(FrameState.Known, new RectD(540, 240, 100, 32));
            rig.Access.Cover = new(kind, "Other");
            await rig.Run(new AgentAction.Click(new Target.Element(13)));
            Assert.Single(rig.Delegate.Failures);
            Assert.True(rig.Input.IsUntouched, kind.ToString());
        }
    });

    [Fact] public void ADisabledOrRelabeledTargetIsNotClicked() => Pump.Run(async () =>
    {
        foreach (var identity in new LiveIdentity[] { new("AXButton", "Dalej", false), new("AXButton", "Usuń konto", true) })
        {
            var rig = new Rig();
            rig.Resolver.Native[13] = new object();
            rig.Access.Identity = identity;
            await rig.Run(new AgentAction.Click(new Target.Element(13)));
            Assert.Single(rig.Delegate.Failures);
            Assert.True(rig.Input.IsUntouched, identity.ToString());
        }
    });

    // ---- With the real InputController, posting into a list

    private static Rig Real(out FakePost post, out FakeClipboard clipboard)
    {
        (post, clipboard) = (new(), new());
        return new Rig(input: new InputController(clipboard, () => Task.FromResult<IPasteProbe?>(null), post.Post, () => PointD.Zero, null));
    }

    private static readonly FocusedField[] Turned = [F(4242, FieldSecurity.Secure), new(new(null, "4242", 4242), "AXTextField", FieldSecurity.NotSecure, ["Password"])];

    [Fact] public void AFieldThatTurnsIntoAPasswordFieldBetweenChunksGetsNoMore() => Pump.Run(async () =>
    {
        foreach (var password in Turned)
        {
            var rig = Real(out var post, out _);
            rig.Access.OnFocus = () => Task.FromResult(post.Text.Length > 0 ? password : F(4242));
            await rig.Run(new AgentAction.Type(new string('x', 40)));
            Assert.Equal(16, post.Text.Length);
            Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Password) + "\n" + L10n.Tr("executor.partial_text")], rig.Delegate.Failures);
        }
        var plain = Real(out var all, out _);
        await plain.Run(new AgentAction.Type(new string('x', 40)));
        Assert.Equal(40, all.Text.Length);
        Assert.Empty(plain.Delegate.Failures);
    });

    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false)]
    public void TextIsBoundToTheAppAndApprovedTextToItsField(bool approved, bool appChanges) => Pump.Run(async () =>
    {
        var rig = Real(out var post, out _);
        rig.Settings.ConfirmEveryChange = approved;
        rig.Access.OnFocus = () => Task.FromResult(F(!appChanges && post.Text.Length > 0 ? 4243 : 4242));
        if (appChanges) rig.Access.OnFront = () => post.Text.Length > 0 ? new(2, "Bank", "bank") : new(4242, "Outlook", "outlook");
        await rig.Run(new AgentAction.Type(new string('x', 40)));
        bool stops = approved || appChanges;
        Assert.Equal(stops ? 16 : 40, post.Text.Length);
        Assert.Equal(stops ? [ConsentGuard.StopMessage(ConsentStopReason.Changed) + "\n" + L10n.Tr("executor.partial_text")] : [], rig.Delegate.Failures);
    });

    [Fact] public void APasteIntoAFieldThatTurnedIntoAPasswordFieldIsNotPosted() => Pump.Run(async () =>
    {
        foreach (var password in Turned)
        {
            var rig = Real(out var post, out var clipboard);
            rig.Access.OnFocus = () => Task.FromResult(clipboard.Writes > 0 ? password : F(4242));
            await rig.Run(new AgentAction.Type(new string('x', 401)));
            Assert.Equal([ConsentGuard.StopMessage(ConsentStopReason.Password)], rig.Delegate.Failures);
            Assert.Empty(post.Events);
            Assert.Equal((1, "user clipboard"), (clipboard.Writes, clipboard.Text));
        }
    });

    [Fact] public void AStopBetweenChunksReportsNothing() => Pump.Run(async () =>
    {
        var rig = Real(out var post, out _);
        post.OnPost = () => { if (post.Text.Length >= 16) rig.Executor.CancelAll(); };
        await rig.Run(new AgentAction.Type(new string('x', 40)));
        await Task.Delay(30);
        Assert.Equal(16, post.Text.Length);
        Assert.True(rig.Delegate.Failures.Count == 0 && rig.Executor.TakeFeedback().Count == 0);
    });
}
