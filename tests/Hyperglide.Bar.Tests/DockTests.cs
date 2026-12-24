namespace Hyperglide.Bar.Tests;

public class SphereDockTests
{
    private static readonly RectD Work = new(0, 0, 2560, 1392);
    private static RectD Sphere(double x, double y, double side = 300) => new(x - side / 2, y - side / 2, side, side);

    public static TheoryData<double, double, double, double, double> Places()
    {
        var all = new TheoryData<double, double, double, double, double>();
        foreach (var (w, h, scale) in new[] { (2560.0, 1392.0, 1.0), (1920, 1040, 1), (3840, 2088, 1.5), (1080, 1872, 1), (1440, 2560, 1), (2160, 3840, 1.5), (1366, 720, 1), (1920, 1032, 2) })
            foreach (double x in new[] { 0.0, 0.2, 0.5, 0.8, 1 })
                foreach (double y in new[] { 0.0, 0.3, 0.5, 0.7, 1 })
                    all.Add(w, h, scale, x, y);
        return all;
    }

    [Theory] [MemberData(nameof(Places))]
    public void Always_on_the_screen_and_never_over_the_sphere(double w, double h, double scale, double x, double y)
    {
        double side = 300 * scale;
        var work = new RectD(-w, 40, w, h); // A second screen on the left.
        var sphere = Sphere(Math.Clamp(work.X + x * w, work.MinX + side / 2, work.MaxX - side / 2), Math.Clamp(work.Y + y * h, work.MinY + side / 2, work.MaxY - side / 2), side);
        var dock = SphereDock.Next(sphere, work, scale);
        Assert.True(dock.MaxWidth >= BarSurfaces.RestingWidth * scale && dock.MaxHeight >= 200 * scale, dock.ToString());
        var full = dock.Frame(new(Math.Min(520 * scale, dock.MaxWidth), Math.Min(h * 0.6, dock.MaxHeight)));
        Assert.True(work.Contains(full.Inset(0.01, 0.01)), full.ToString());
        Assert.False(full.Intersects(sphere.Inset(side * 0.14, side * 0.14)), full.ToString()); // The sphere itself, without its glow.
        // Growing moves only the far edges.
        var small = dock.Frame(new(220 * scale, 44 * scale));
        Assert.Equal(dock.Side.Left ? full.MaxX : full.MinX, dock.Side.Left ? small.MaxX : small.MinX, 3);
        Assert.Equal(dock.Side.Up ? full.MaxY : full.MinY, dock.Side.Up ? small.MaxY : small.MinY, 3);
    }

    [Fact] public void It_opens_towards_the_free_side()
    {
        Assert.Equal(new DockSide(true, true), SphereDock.Next(Sphere(2398, 1230), Work, 1).Side);
        Assert.Equal(new DockSide(false, false), SphereDock.Next(Sphere(160, 160), Work, 1).Side);
    }
}

public class DockedPanelTests : PanelTest
{
    [Fact] public void Changing_the_place_keeps_everything()
    {
        Panel.FocusInput();
        Panel.Model.Input = "half a sentence";
        Panel.DockTo(new(2000, 900, 300, 300));
        Assert.True(Panel.IsVisible && Panel.IsFocused);
        Assert.Equal("half a sentence", Panel.Model.Input);
        Panel.DockTo(null);
        Assert.Equal("half a sentence", Panel.Model.Input);
        Assert.Null(Panel.Sphere);
    }

    [Fact] public async Task A_question_survives_the_change_and_is_never_covered_by_a_notice()
    {
        Panel.DockTo(new(2000, 900, 300, 300));
        var answer = Panel.AgentConfirmAsync("Delete it?");
        Panel.DockTo(null);
        Panel.ShowNotice("the sphere is gone");
        Assert.True(Panel.HasPendingConfirmation);
        Assert.DoesNotContain(Panel.Model.Messages, m => m.Text.Contains("sphere"));
        Clock.Advance(1);
        Press(InputKind.Click);
        Panel.AnswerConfirmation(Model.ConfirmationId!.Value, true);
        Assert.True(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact] public void A_notice_brings_the_hidden_bar_up_and_leaves_again()
    {
        Panel.ShowNotice("the sphere is gone");
        Assert.True(Panel.IsVisible);
        Clock.Advance(40);
        Assert.False(Panel.IsVisible);
    }
}
