using static Hyperglide.Core.KeyboardTarget;
namespace Hyperglide.Core.Tests;

public class KeyboardTargetTests
{
    private const int Own = 100;

    [Theory]
    [InlineData(null, 7, false, Verdict.Proceed), InlineData(null, null, true, Verdict.Proceed), InlineData(42, 42, false, Verdict.Proceed), InlineData(42, 42, true, Verdict.Proceed)]
    [InlineData(42, Own, false, Verdict.Wait), InlineData(42, Own, true, Verdict.Refuse), InlineData(Own, Own, false, Verdict.Wait)]
    [InlineData(42, 7, false, Verdict.Wait), InlineData(42, 7, true, Verdict.Refuse), InlineData(42, null, false, Verdict.Wait), InlineData(42, null, true, Verdict.Refuse)]
    public void Verdicts(int? pending, int? front, bool deadline, Verdict verdict) => Assert.Equal(verdict, Check(pending, front, Own, deadline));

    [Fact]
    public void Messages()
    {
        Assert.Equal("keys not sent: Terminal is in front, not Notes; look again", RefusalMessage("Terminal", "Notes"));
        Assert.Contains("another app is in front", RefusalMessage(null, "Notes"));
        Assert.EndsWith("look again", SystemPromptMessage("consent"));
        Assert.StartsWith("keys not sent", SystemPromptMessage(null));
    }

    [Fact]
    public void WhenAHoldEnds()
    {
        var seen = DateTimeOffset.UnixEpoch.AddSeconds(1000);
        var hold = new KeyboardHold(42, "Notes", seen, 3, 500);
        Assert.False(hold.IsStale(seen, 3, 501));
        Assert.True(hold.IsStale(seen.AddSeconds(2), 3, 501));
        Assert.True(hold.IsStale(null, 3, 501));
        Assert.True(hold.IsStale(seen, 4, 501)); // The queue was cancelled.
        Assert.False(hold.IsStale(seen, 3, 505));
        Assert.True(hold.IsStale(seen, 3, 500 + KeyboardHold.Lifetime));
        Assert.False(new KeyboardHold(42, "Notes", null, 0, 500).IsStale(null, 0, 501));
        Assert.False(hold.Refused);
    }

    [Theory]
    [InlineData("consent", "msedge", true), InlineData("smartscreen", "chrome", true), InlineData("SmartScreen", null, true), InlineData("smartscreen", "smartscreen", false), InlineData("smartscreen", "SMARTSCREEN", false)]
    [InlineData("windowsterminal", "msedge", false), InlineData(null, "msedge", false)]
    public void UnseenSystemPromptsAreRefused(string? front, string? observed, bool unseen) => Assert.Equal(unseen, IsUnseenSystemPrompt(front, observed));

    [Theory]
    [InlineData("Outlook", 42, "outlook", LiveAppMatch.Match), InlineData("outlook", 77, "outlook", LiveAppMatch.Changed), InlineData("outlook", 42, "windowsterminal", LiveAppMatch.Changed)]
    [InlineData("outlook", Own, "hyperglide", LiveAppMatch.Unverifiable), InlineData("outlook", null, null, LiveAppMatch.Unverifiable), InlineData("outlook", 42, null, LiveAppMatch.Unverifiable), InlineData(null, 42, null, LiveAppMatch.Match)]
    public void LiveAppMatches(string? expected, int? frontPid, string? frontId, LiveAppMatch match) => Assert.Equal(match, MatchLiveApp(42, expected, frontPid, frontId, Own));
}

public class SetFocusCheckTests
{
    [Theory]
    [InlineData("AXButton", "#1 is a button, not a text field; nothing was typed"), InlineData("AXLink", "#1 is a link, not a text field; nothing was typed")]
    [InlineData("AXStaticText", "#1 is a label, not a text field; nothing was typed"), InlineData("AXImage", "#1 is an image, not a text field; nothing was typed")]
    public void NonTextControlsAreRefusedBeforeAnythingMoves(string role, string message) => Assert.Equal(message, SetFocusCheck.Preflight(role, 1));

    [Fact]
    public void TextAndUncertainTargetsPassThePreflight()
    {
        foreach (var role in new[] { "AXTextField", "AXTextArea", "AXComboBox", "AXSearchField", "AXSecureTextField", "AXDateField", "AXTimeField", "AXCell", "AXGroup", "AXSomethingNew", "", null })
            Assert.Null(SetFocusCheck.Preflight(role, 1));
        foreach (var role in new[] { "AXCheckBox", "AXMenuItem" }) Assert.NotNull(SetFocusCheck.Preflight(role, 1));
    }

    [Theory]
    [InlineData(FocusRelation.Same, "AXTextField", true), InlineData(FocusRelation.Inside, "AXTextField", true), InlineData(FocusRelation.Inside, null, true), InlineData(FocusRelation.Unknown, null, true)]
    [InlineData(FocusRelation.Around, "AXComboBox", true), InlineData(FocusRelation.Around, "AXTextField", true), InlineData(FocusRelation.Around, "AXTextArea", true)]
    [InlineData(FocusRelation.Around, "AXGroup", false), InlineData(FocusRelation.Around, null, false), InlineData(FocusRelation.Around, "AXWebArea", false), InlineData(FocusRelation.Around, "AXScrollArea", false)]
    [InlineData(FocusRelation.Inside, "AXButton", false), InlineData(FocusRelation.Inside, "AXLink", false), InlineData(FocusRelation.Inside, "AXWebArea", false), InlineData(FocusRelation.Different, "AXTextArea", false)]
    public void ElementTargets(FocusRelation relation, string? role, bool proceeds)
    {
        Assert.Equal(proceeds ? FocusDecision.Proceed : FocusDecision.Wait, SetFocusCheck.Decide(true, role, relation, false, "#12"));
        var last = SetFocusCheck.Decide(true, role, relation, true, "#12");
        Assert.Equal(proceeds ? FocusDecisionKind.Proceed : FocusDecisionKind.Refuse, last.Kind);
        if (!proceeds) Assert.Contains("nothing was typed", last.Message);
    }

    [Fact]
    public void RefusalsSayWhereTheFocusIs()
    {
        string? Message(string? role) => SetFocusCheck.Decide(true, role, FocusRelation.Different, true, "#12").Message;
        Assert.Equal("#12 did not take keyboard focus (focus is in a textarea); nothing was typed. Look again, or click it and use type", Message("AXTextArea"));
        Assert.Contains("focus is in a webpage", Message("AXWebArea"));
        Assert.Contains("focus is in another element", Message(null));
    }

    [Fact]
    public void PointTargets()
    {
        foreach (var role in new[] { "AXTextArea", "AXTextField", "AXComboBox", "AXGroup", "AXCell", null })
            Assert.Equal(FocusDecision.Proceed, SetFocusCheck.Decide(false, role, FocusRelation.Unknown, false, "640,412"));
        foreach (var role in new[] { "AXWebArea", "AXList", "AXOutline", "AXTable", "AXBrowser", "AXScrollArea", "AXButton" })
        {
            Assert.Equal(FocusDecision.Wait, SetFocusCheck.Decide(false, role, FocusRelation.Unknown, false, "640,412"));
            Assert.StartsWith("640,412 did not take keyboard focus", SetFocusCheck.Decide(false, role, FocusRelation.Unknown, true, "640,412").Message);
        }
    }

    [Theory]
    [InlineData("AXTextField", FocusRelation.Same, true), InlineData("AXTextField", FocusRelation.Inside, true), InlineData("AXComboBox", FocusRelation.Around, true), InlineData("AXWebArea", FocusRelation.Inside, false)]
    [InlineData("AXGroup", FocusRelation.Around, false), InlineData("AXButton", FocusRelation.Inside, false), InlineData(null, FocusRelation.Unknown, false), InlineData("AXTextArea", FocusRelation.Different, false)]
    public void TheFastPathNeedsAPositiveReading(string? role, FocusRelation relation, bool landed) => Assert.Equal(landed, SetFocusCheck.FocusLanded(role, relation));

    [Theory]
    [InlineData("AXTextField", false, true, true), InlineData("AXComboBox", false, true, true), InlineData("AXTextField", true, true, false), InlineData("AXTextField", false, false, false)]
    [InlineData("AXWebArea", false, true, false), InlineData(null, false, true, false), InlineData("AXTextField", null, true, false)]
    public void AddressBars(string? role, bool? inWebArea, bool pidMatches, bool accepted) => Assert.Equal(accepted, AddressBarCheck.Accepts(role, inWebArea, pidMatches));
}

public class SettleTrackerTests
{
    private static readonly SettlePlan Plan = new([Ms(150), Ms(250), Ms(500)], Ms(100), Ms(1000));
    private static SettleStep Wait(double ms) => SettleStep.After(Ms(ms));
    private static readonly SettleStep Changed = SettleStep.Finish(SettleOutcome.Changed), Unchanged = SettleStep.Finish(SettleOutcome.Unchanged), Unknown = SettleStep.Finish(SettleOutcome.Unknown);

    /// <summary>Records looks (fingerprint, elapsed ms) against baseline 1.</summary>
    private static List<SettleStep> Steps(SettlePlan plan, params (int? Print, double At)[] looks)
    {
        var tracker = new SettleTracker(1, plan);
        var steps = looks.Select(l => tracker.Record(l.Print, Ms(l.At))).ToList();
        Assert.Equal(looks.Length, tracker.Reads);
        return steps;
    }

    [Fact]
    public void Schedules()
    {
        Assert.Equal([Changed], Steps(Plan, (2, 150)));
        Assert.Equal([Unknown], Steps(Plan, (null, 150)));
        Assert.Equal(Unknown, new SettleTracker(null, Plan).Record(1, Ms(150)));
        Assert.Equal([Wait(150), Wait(250), Wait(380), Unchanged], Steps(Plan, (1, 200), (1, 360), (1, 620), (1, 1010))); // Clipped to the cap.
        Assert.Equal([Wait(10), Wait(20), Wait(20)], Steps(new([Ms(10), Ms(20)], null, Ms(1000)), (1, 0), (1, 10), (1, 30)));
        Assert.Equal([Wait(150), Wait(100), Wait(100), Changed], Steps(Plan, (1, 200), (2, 360), (3, 470), (3, 580))); // A late change waits for two matching looks.
        Assert.Equal([Wait(150), Wait(50), Changed], Steps(Plan, (1, 200), (2, 950), (3, 1005)));
        Assert.Equal([Wait(150), Changed], Steps(new([Ms(150)], null, Ms(1500)), (1, 150), (2, 320)));
        Assert.Equal([Unchanged], Steps(new([], Ms(100), Ms(1000)), (1, 150)));
        Assert.Equal([Unchanged], Steps(Plan, (1, 1200)));
    }

    [Fact]
    public void AGoalReplacesTheComparison()
    {
        var tracker = new SettleTracker(1, new([Ms(150)], null, Ms(1500)));
        Assert.Equal(Wait(150), tracker.Record(null, Ms(150), false));
        Assert.Equal(Changed, tracker.Record(1, Ms(320), true));
    }

    [Fact]
    public void WhichBatchesTheTreeCanJudge()
    {
        Assert.True(SettleTracker.TreeCanShowEffect([Click(3)], false));
        Assert.True(SettleTracker.TreeCanShowEffect([Click(At(4, 3)), Press("return")], false));
        Assert.False(SettleTracker.TreeCanShowEffect([Click(3), Click(At(4, 3))], false)); // A canvas click.
        Assert.False(SettleTracker.TreeCanShowEffect([new Drag(El(1), El(2))], false));
        Assert.False(SettleTracker.TreeCanShowEffect([Click(3)], true)); // Pixels matter on a sparse screen.
        foreach (var batch in new AgentAction[][] { [Click(3)], [TypeText("hi")], [new Open("Edge")], [Press("return")], [Press("c", Ctrl), Click(3)] }) Assert.True(SettleTracker.ExpectsVisibleChange(batch));
        foreach (var batch in new AgentAction[][] { [], [new Move(El(3))], [Press("c", Ctrl)], [new Wait(100), new Say("hi")] }) Assert.False(SettleTracker.ExpectsVisibleChange(batch));
    }
}
