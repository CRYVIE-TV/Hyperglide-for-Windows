using static Hyperglide.Bar.BarSurfaces;
namespace Hyperglide.Bar.Tests;

public class AnchorTests
{
    private static readonly RectD Visible = new(0, 0, 1920, 1032);

    [Fact]
    public void FramesSitBelowTheTopAndAwayFromTheSides()
    {
        var size = new SizeD(220, 36);
        foreach (var a in Enum.GetValues<BarAnchor>()) { Assert.Equal(8, a.Frame(size, Visible).MinY); Assert.Equal(size, a.Frame(size, Visible).Size); }
        Assert.Equal(12, BarAnchor.Leading.Frame(size, Visible).MinX);
        Assert.Equal(960, BarAnchor.Center.Frame(size, Visible).MidX);
        Assert.Equal(1908, BarAnchor.Trailing.Frame(size, Visible).MaxX);
    }

    [Fact]
    public void FramesOnASecondaryMonitorScaleTheirInsets()
    {
        var frame = BarAnchor.Trailing.Frame(new(780, 66), new(-2160, -300, 2160, 1300), 1.5);
        Assert.Equal(-18, frame.MaxX);
        Assert.Equal(-288, frame.MinY);
    }

    [Theory]
    [InlineData(10, BarAnchor.Leading), InlineData(639, BarAnchor.Leading), InlineData(640, BarAnchor.Center), InlineData(1279, BarAnchor.Center), InlineData(1280, BarAnchor.Trailing), InlineData(5000, BarAnchor.Trailing)]
    public void SnapPicksTheThirdHoldingTheCenter(double x, BarAnchor expected)
    {
        Assert.Equal(expected, BarAnchors.Nearest(x, Visible));
        Assert.Equal(expected, BarAnchors.Nearest(x - 3000, Visible with { X = -3000 }));
    }
}

public class SurfaceTests
{
    [Fact]
    public void RestingByDefault()
    {
        Assert.Equal(BarSurface.Resting, Resolve(new()));
        Assert.Equal(220, BarSurface.Resting.Width());
        Assert.Equal(520, BarSurface.Typing.Width());
    }

    [Fact]
    public void ConfirmationWinsOverEverything() => Assert.Equal(BarSurface.Confirming, Resolve(new(true, true, true, true, true, true, true, false, 5, true, true)));

    [Fact]
    public void BusySurfaces()
    {
        Assert.Equal(BarSurface.Listening, Resolve(new(Listening: true)));
        Assert.Equal(BarSurface.Steering, Resolve(new(Listening: true, Busy: true)));
        Assert.Equal(BarSurface.Transcribing, Resolve(new(Settling: true, PanelIsKey: true)));
        Assert.Equal(BarSurface.Working, Resolve(new(Busy: true)));
        Assert.Equal(BarSurface.Steering, Resolve(new(Busy: true, PanelIsKey: true)));
        Assert.Equal(BarSurface.Steering, Resolve(new(Busy: true, HasInput: true)));
        Assert.Equal(BarSurface.Working, Resolve(new(Busy: true, NewestIsError: true))); // An old error doesn't show under a new task.
    }

    [Fact]
    public void ErrorUntilDismissed()
    {
        Assert.Equal(BarSurface.Error, Resolve(new(PanelIsKey: true, NewestIsError: true, MessageCount: 3)));
        Assert.Equal(BarSurface.Conversation, Resolve(new(PanelIsKey: true, NewestIsError: true, ErrorDismissed: true, MessageCount: 3)));
        Assert.Equal(BarSurface.Resting, Resolve(new(NewestIsError: true, ErrorDismissed: true)));
    }

    [Fact]
    public void FocusedFinishedAndDraft()
    {
        Assert.Equal(BarSurface.Typing, Resolve(new(PanelIsKey: true, MessageCount: 1)));
        Assert.Equal(BarSurface.Conversation, Resolve(new(PanelIsKey: true, MessageCount: 2, HasOutcome: true)));
        Assert.Equal(BarSurface.Finished, Resolve(new(MessageCount: 2, HasOutcome: true)));
        Assert.Equal(BarSurface.Typing, Resolve(new(HasInput: true)));
        Assert.Equal(BarSurface.Finished, Resolve(new(HasInput: true, HasOutcome: true)));
    }

    [Fact]
    public void ClipRowSitsAfterListeningAndBeforeEverythingIdle()
    {
        Assert.Equal(BarSurface.Clip, Resolve(new(Settling: true, PanelIsKey: true, NewestIsError: true, HasOutcome: true, Clip: true)));
        Assert.Equal(BarSurface.Listening, Resolve(new(Listening: true, Clip: true)));
        Assert.Equal(BarSurface.Confirming, Resolve(new(Confirming: true, Clip: true)));
        Assert.Equal(BarSurface.Typing, Resolve(new(PanelIsKey: true, MessageCount: 1, HasOutcome: true)));
        Assert.Equal(BarSurface.Conversation, Resolve(new(PanelIsKey: true, MessageCount: 1, HasOutcome: true, HasStandaloneReply: true)));
    }

    [Fact]
    public void ToolbarOnlyWhileTypingIdle()
    {
        foreach (var s in Enum.GetValues<BarSurface>())
        {
            Assert.Equal(s is BarSurface.Typing or BarSurface.Conversation or BarSurface.Error, BarComposer.ShowsToolbar(s, true, false, false));
            Assert.False(BarComposer.ShowsToolbar(s, true, true, false));
            Assert.False(BarComposer.ShowsToolbar(s, true, false, true));
        }
        Assert.False(BarComposer.ShowsToolbar(BarSurface.Error, false, false, false));
        Assert.Equal("deepseek-v4.1-flash", BarComposer.ModelLabel("deepseek-v4.1-flash-free"));
    }
}

public class TimingTests
{
    private readonly EscapeArming arming = new();

    [Fact]
    public void DoubleEscapeWithinOneSecondStops()
    {
        Assert.False(arming.Press(10));
        Assert.True(arming.IsArmed(10.5));
        Assert.True(arming.Press(10.9));
        Assert.False(arming.IsArmed(10.95));
    }

    [Fact]
    public void SlowSecondPressRearms()
    {
        Assert.False(arming.Press(10));
        Assert.False(arming.IsArmed(11));
        Assert.False(arming.Press(11.2));
        Assert.True(arming.Press(11.7));
        Assert.False(arming.Press(11.8));
        arming.Reset();
        Assert.False(arming.IsArmed(11.9));
    }

    [Fact]
    public void EscapeDeclinesAConfirmationFirst()
    {
        Assert.Equal(new(DeclineConfirmation: true), arming.HandlePress(1, true, true, true, false));
        Assert.False(arming.IsArmed(1.1));
    }

    [Fact]
    public void EscapeWhileBusyArmsThenStopsWithoutHiding()
    {
        Assert.Equal(new(ArmStop: true, ClearInput: true), arming.HandlePress(1, false, true, true, false));
        Assert.Equal(new(StopTask: true), arming.HandlePress(1.5, false, true, false, false));
        Assert.Equal(new(ArmStop: true), arming.HandlePress(3, false, true, false, false));
    }

    [Fact]
    public void SecondPressAfterTheTaskWasStoppedIsConsumed()
    {
        arming.HandlePress(1, false, true, false, false);
        Assert.Equal(new(ConsumedByStop: true), arming.HandlePress(1.4, false, false, false, false));
        Assert.Equal(new(Hide: true), arming.HandlePress(1.6, false, false, false, false));
    }

    [Fact]
    public void EscapeOnAnIdleBarClearsThenDismissesThenHides()
    {
        Assert.Equal(new(ClearInput: true), arming.HandlePress(1, false, false, true, true));
        Assert.Equal(new(DismissError: true), arming.HandlePress(1.2, false, false, false, true));
        Assert.Equal(new(Hide: true), arming.HandlePress(1.4, false, false, false, false));
    }

    [Fact]
    public void CollapseDelayAndElapsedText()
    {
        Assert.Equal([8, 8, 20, 30], new[] { 0, 28, 70, 500 }.Select(BarTiming.CollapseDelay));
        Assert.Equal(5, BarTiming.WordCount("Sunny on  Saturday,\naround 24°C."));
        Assert.Equal(0, BarTiming.WordCount(null));
        Assert.Equal(["0:00", "0:09", "1:15", "0:00"], new[] { 0, 9.9, 75, -3 }.Select(BarTiming.ElapsedText));
    }

    [Fact]
    public void WindowGrowsAtOnceAndShrinksLater()
    {
        SizeD resting = new(220, 36), typing = new(520, 44);
        Assert.Equal((typing, false), BarLayout.Plan(resting, typing));
        Assert.Equal((typing, true), BarLayout.Plan(typing, resting));
        Assert.Equal((new SizeD(520, 120), true), BarLayout.Plan(new(220, 120), typing));
        Assert.Equal((typing, false), BarLayout.Plan(typing, typing));
    }

    [Fact] public void LevelsGlideTowardsTheMeterAndArrive()
    {
        var glide = new LevelGlide();
        Assert.Equal(1, glide.At([1, double.NaN], 5)[0], 3); // The first frame has nothing to glide from.
        double a = glide.At([0], 5.01)[0], b = glide.At([0], 5.02)[0];
        Assert.True(a is > 0 and < 1 && b < a);
        Assert.Equal(0, glide.At([0], 6)[0], 3);
    }

    [Fact]
    public void WaveformIsMirroredAndBounded()
    {
        var h = BarWaveform.Heights([1, 0.8, 0.6, 0.4, 0.3, 0.2, 0.1]);
        Assert.Equal(13, h.Length);
        Assert.Equal(h, h.Reverse());
        Assert.Equal(20, h[6], 4);
        Assert.All(h, v => Assert.InRange(v, 4, 20));
        Assert.All(BarWaveform.Heights(new double[7]), v => Assert.Equal(4, v));
        Assert.Equal(12, BarWaveform.Heights([1, 1, 1, 1, 1, 1, 1])[0], 4);
    }
}

public class VoiceLevelTests
{
    [Fact]
    public void MeterHistoryKeepsSevenNewestFirst()
    {
        var meter = new VoiceMeter();
        for (int i = 1; i <= 8; i++) meter.Update(i / 10f);
        Assert.Equal(7, meter.History.Count);
        Assert.Equal(0.8, meter.History[0], 3);
        Assert.True(meter.History[0] > meter.History[6]);
        meter.Update(float.NaN);
        Assert.True(double.IsFinite(meter.Level));
        meter.Reset();
        Assert.All(meter.History, v => Assert.Equal(0, v));
        Assert.Equal(0, meter.Level);
    }

    [Fact]
    public void QuietAndInvalidInputStayAtRest()
    {
        Assert.Equal(Enumerable.Repeat(2.5, 21), VoicePillShape.Heights([]));
        Assert.Equal(VoicePillShape.Heights([]), VoicePillShape.Heights([0, -1, double.PositiveInfinity, double.NaN]));
    }

    [Fact]
    public void PillBarsFollowRecentSpeechAndAlwaysFit()
    {
        var meter = new VoiceMeter();
        meter.Update(1);
        var first = VoicePillShape.Heights(meter.History);
        Assert.Equal(first.Max(), first[9]);
        meter.Update(0);
        var second = VoicePillShape.Heights(meter.History);
        Assert.True(second[7] > first[7] && second[9] < first[9]);
        Assert.True(VoicePillShape.Heights([2, 2, 2, 2, 2, 2, 2]).Max() < VoicePillShape.Size.Height);
    }
}

public class ConfirmationInputTests
{
    private static bool Button(InputStamp? i, double now = 101, bool reader = false) => ConfirmationInput.AdmitsButton(i, 100, now, reader, 0.4, 60);
    private static bool Enter(InputStamp? i, double now = 101) => ConfirmationInput.AdmitsReturn(i, 100, now, 0.4, 60);

    [Fact]
    public void ButtonRules()
    {
        Assert.True(Button(new(InputKind.Click, 100.4), 100.4));
        Assert.False(Button(new(InputKind.Click, 100.39), 100.39));
        Assert.True(Button(new(InputKind.Click, 159.99), 159.99));
        Assert.False(Button(new(InputKind.Click, 160), 160));
        Assert.True(Button(new(InputKind.Space, 101)));
        Assert.False(Button(new(InputKind.Space, 101, IsRepeat: true)));
        Assert.False(Button(new(InputKind.ReturnKey, 101)));
        Assert.False(Button(new(InputKind.OtherKey, 101)));
        Assert.False(Button(new(InputKind.Click, 101, IsSynthetic: true), reader: true));
        Assert.False(Button(null));
        Assert.False(Button(new(InputKind.Click, 100.2)), "already on its way when the card came up");
        Assert.False(Button(new(InputKind.Click, 100.5), 120), "an older click");
        Assert.False(Button(new(InputKind.Click, 102)), "from the future");
        Assert.False(ConfirmationInput.IsExpired(100, 159.99, 60));
        Assert.True(ConfirmationInput.IsExpired(100, 160, 60));
    }

    [Fact]
    public void ScreenReaderRules()
    {
        Assert.True(Button(null, reader: true));
        Assert.False(Button(null, 160, true));
        Assert.False(Button(null, 100.1, true));
        Assert.True(Button(new(InputKind.Other, 101), reader: true));
        Assert.True(Button(new(InputKind.Click, 50), reader: true), "an older click is only the last thing seen");
        Assert.False(Button(new(InputKind.Click, 99.8), reader: true), "a click around the card");
        Assert.False(Button(new(InputKind.ReturnKey, 50), reader: true));
        Assert.True(Button(new(InputKind.ReaderSpace, 101), reader: true));
        Assert.False(Button(new(InputKind.ReaderSpace, 101)));
        Assert.False(Button(new(InputKind.Click, 99), 99, true));
    }

    [Fact]
    public void EnterRules()
    {
        Assert.True(Enter(new(InputKind.ReturnKey, 100.4), 100.4));
        Assert.True(Enter(new(InputKind.ReturnKey, 159.99), 159.99));
        Assert.False(Enter(new(InputKind.ReturnKey, 160), 160));
        Assert.False(Enter(new(InputKind.ReturnKey, 100.39), 100.5));
        Assert.False(Enter(new(InputKind.ReturnKey, 99.9), 100.5));
        Assert.False(Enter(new(InputKind.ReturnKey, 101, IsRepeat: true)));
        Assert.False(Enter(new(InputKind.ReturnKey, 101, IsSynthetic: true)));
        Assert.False(Enter(new(InputKind.ReturnKey, 100.5), 102));
        Assert.False(Enter(new(InputKind.ReturnKey, 102)));
        Assert.False(Enter(new(InputKind.OtherKey, 101)));
        Assert.False(Enter(null));
    }
}

public class EffortTests
{
    private static readonly string[] Seven = ["low", "medium", "high", "xhigh", "max", "ultra", "persistent"];

    [Fact]
    public void ClampAndResolve()
    {
        Assert.Equal([0, 0, 0, 4, 6], new[] { EffortScale.Clamp(3, 0), EffortScale.Clamp(4, 1), EffortScale.Clamp(-1, 7), EffortScale.Clamp(4, 7), EffortScale.Clamp(99, 7) });
        Assert.Equal([3, 5, 0, 0], new[] { EffortScale.ResolvedIndex("xhigh", Seven), EffortScale.ResolvedIndex("  ULTRA ", Seven), EffortScale.ResolvedIndex("unknown", Seven), EffortScale.ResolvedIndex("medium", []) });
    }

    [Fact]
    public void TicksSpanTheTrackEvenly()
    {
        Assert.Equal(136, EffortScale.TickPositions(1, 272)[0], 3);
        for (int n = 2; n <= 7; n++)
        {
            var t = EffortScale.TickPositions(n, 272);
            Assert.Equal(17, t[0], 3);
            Assert.Equal(255, t[^1], 3);
            for (int i = 1; i < n; i++) Assert.Equal(238.0 / (n - 1), t[i] - t[i - 1], 3);
        }
    }

    [Fact]
    public void DragMappingHandlesOutOfRangeAndNonFiniteInput()
    {
        Assert.Equal([0, 0, 1, 1, 0], new[] { -100, 0, 272, 999, double.NaN }.Select(x => EffortScale.DragPosition(x, 272)));
        Assert.Equal(0, EffortScale.DragPosition(100, 20));
        Assert.Equal([0, 3, 6, 0], new[] { -0.5, 0.5, 1.5, double.PositiveInfinity }.Select(p => EffortScale.NearestIndex(p, 7)));
        Assert.Equal(0, EffortScale.NearestIndex(0.8, 1));
    }

    [Fact]
    public void DragPreviewsAndCommitsOnceOnRelease()
    {
        var t = EffortScale.TickPositions(7, 272);
        var s = new EffortSession(Seven, "low");
        foreach (int i in new[] { 2, 4, 6 })
        {
            s.UpdateDrag(t[i], 272, Seven);
            Assert.Equal((i, 0, true), (s.PreviewIndex, s.CommittedIndex, s.IsDragging));
        }
        Assert.Equal("persistent", s.EndDrag(t[6], 272, Seven, "low"));
        Assert.False(s.IsDragging);
        Assert.Null(s.DragPosition);
        s.UpdateDrag(t[3], 272, Seven);
        Assert.Null(s.EndDrag(t[6], 272, Seven, "persistent"));
        s.UpdateDrag(t[1], 272, Seven);
        s.CancelDrag();
        Assert.Equal(6, s.PreviewIndex);
    }

    [Fact]
    public void KeyboardStepsRespectTheEnds()
    {
        string[] three = ["low", "medium", "high"];
        var s = new EffortSession(three, "high");
        Assert.Null(s.Step(1, three, "high"));
        Assert.Equal("medium", s.Step(-1, three, "high"));
        Assert.Equal("low", s.Jump(0, three, "medium"));
        Assert.Null(s.Jump(0, [], ""));
        Assert.True(EffortScale.IsIntense("ultra", 5, 6));
        Assert.True(EffortScale.IsIntense("max", 4, 5));
        Assert.False(EffortScale.IsIntense("high", 2, 3));
    }
}

public class TextTests
{
    [Fact]
    public void ElementIdsAreStrippedBeforeQuotedNames()
    {
        Assert.Equal("Click “Send”", BarModel.StripElementIds("Click #12 “Send”"));
        Assert.Equal("Klikam „Wyślij”", BarModel.StripElementIds("Klikam #12 „Wyślij”"));
        Assert.Equal("Press #3", BarModel.StripElementIds("Press #3"));
    }

    [Fact]
    public void OnlyRealStepListsGetBadges()
    {
        Assert.Equal(["Jeden", "Dwa"], HybridTurn.Steps("1. Jeden\n2. Dwa"));
        Assert.Equal(["Raz", "Dwa"], HybridTurn.Steps("1) Raz\n\n2) Dwa"));
        foreach (var t in new[] { "1. Tylko jeden", "3. Nie\n4. Od początku", "1. A\n3. B", "1. A\n2. ", "1.2.3\n2.3.4", "A\nB" }) Assert.Null(HybridTurn.Steps(t));
    }

    [Fact]
    public void CommandsAreFoundInText()
    {
        Assert.Equal([("Uruchom ", false), ("claude doctor", true), (" albo ", false), ("dir", true)], CommandText.Runs("Uruchom claude doctor albo `dir`"));
        Assert.Equal([("Zwykły tekst.", false)], CommandText.Runs("Zwykły tekst."));
    }

    [Fact]
    public void BothLanguagesHaveTheSameKeysAndPlaceholdersAndNoMacShortcuts()
    {
        var a = Table("en"); var b = Table("pl");
        Assert.Equal(a.Keys.Order(), b.Keys.Order());
        foreach (var (k, v) in a)
        {
            Assert.Equal(Holes(v), Holes(b[k]));
            Assert.DoesNotContain(v + b[k], c => "⌘⌥⌃⇧".Contains(c));
        }
        static string[] Holes(string s) => [.. System.Text.RegularExpressions.Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Order()];
        static Dictionary<string, string> Table(string lang)
        {
            var name = typeof(BarModel).Assembly.GetManifestResourceNames().Single(n => n.EndsWith($"bar.{lang}.json"));
            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(typeof(BarModel).Assembly.GetManifestResourceStream(name)!)!;
        }
    }
}
