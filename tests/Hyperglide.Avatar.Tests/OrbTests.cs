namespace Hyperglide.Avatar.Tests;

public class OrbTests
{
    private static SoundShape Loud(byte level, double seconds) => new([.. Enumerable.Range(0, (int)(seconds * SoundShape.Rate)).SelectMany(_ => new[] { level, (byte)100, (byte)50 })]);
    /// <summary>Sixty pictures a second up to that time.</summary>
    private static OrbValues Run(Orb orb, double from, double to)
    {
        OrbValues v = default;
        for (double t = from; t < to; t += 1 / 60.0) v = orb.Step(t, 300, 300);
        return v;
    }

    [Fact]
    public void Nothing_is_drawn_at_rest()
    {
        var orb = new Orb();
        Assert.Equal(0, orb.FramesPerSecond(0));
        orb.SetMood(AvatarMood.Listening, 0);
        Assert.Equal(60, orb.FramesPerSecond(0));
        Assert.Equal(1, Run(orb, 0, 3).Presence);
        Assert.Equal(30, orb.FramesPerSecond(3));
        orb.SetMood(AvatarMood.Waiting, 3);
        Assert.Equal(1, Run(orb, 3, 5).Presence); // Stays a moment.
        Assert.Equal(0, Run(orb, 5, 8).Presence);
        Assert.Equal(0, orb.FramesPerSecond(8));
    }

    [Fact]
    public void Told_to_stay_he_is_there_at_once_and_draws_little()
    {
        var orb = new Orb { Stays = true };
        Assert.Equal(1, Run(orb, 0, 2).Presence);
        Assert.Equal(15, orb.FramesPerSecond(2));
        orb.Calm = true;
        Assert.Equal(1, orb.FramesPerSecond(2));
    }

    [Theory]
    [InlineData(AvatarMood.Listening)] [InlineData(AvatarMood.Thinking)] [InlineData(AvatarMood.Working)] [InlineData(AvatarMood.Speaking)]
    [InlineData(AvatarMood.Asking)] [InlineData(AvatarMood.Failed)] [InlineData(AvatarMood.Done)] [InlineData(AvatarMood.Phone)]
    public void In_every_state_he_is_there_within_a_second_and_goes_again(AvatarMood mood)
    {
        var orb = new Orb();
        orb.SetMood(mood, 0);
        Assert.Equal(1, Run(orb, 0, 1).Presence);
        orb.SetMood(AvatarMood.Waiting, 1);
        Assert.Equal(0, Run(orb, 1, 5).Presence);
    }

    [Fact]
    public void He_swells_with_the_voice_and_rests_with_it()
    {
        var orb = new Orb();
        orb.SetMood(AvatarMood.Speaking, 0);
        Assert.Equal(0, Run(orb, 0, 1).Level);
        orb.Say(Loud(200, 1), 1);
        Assert.True(Run(orb, 1, 1.6).Level > 0.7);
        Assert.True(Run(orb, 1.6, 2.5).Level < 0.02);
    }

    [Fact]
    public void Cut_off_he_is_still_at_once()
    {
        var orb = new Orb();
        orb.SetMood(AvatarMood.Speaking, 0);
        orb.Say(Loud(255, 5), 0);
        Assert.True(Run(orb, 0, 1).Level > 0.9);
        orb.Hush();
        Assert.True(Run(orb, 1, 1.12).Level < 0.05);
        Assert.False(orb.IsSounding(1.12));
    }

    [Fact]
    public void The_sound_is_the_clock()
    {
        var orb = new Orb();
        orb.SetMood(AvatarMood.Speaking, 0);
        orb.Say(Loud(255, 2), 0);
        Run(orb, 0, 0.5);
        orb.Heard(0, 0.5); // It only began half a second later.
        Assert.True(Run(orb, 0.5, 2.4).Level > 0.9);
        Assert.False(orb.IsSounding(2.8));
    }

    [Fact]
    public void Quiet_while_the_voice_is_on_the_phone()
    {
        var orb = new Orb();
        orb.SetMood(AvatarMood.Phone, 0);
        orb.Say(Loud(255, 5), 0);
        Assert.Equal(0, Run(orb, 0, 1).Level);
    }

    [Fact]
    public void He_turns_to_where_something_is_clicked_and_back()
    {
        var orb = new Orb();
        orb.SetMood(AvatarMood.Working, 0);
        Run(orb, 0, 2);
        orb.LookAt(-1, 0.5f, 2);
        var there = Run(orb, 2, 3);
        Assert.True(there.LookX < -0.95 && there.LookY > 0.45);
        Assert.True(Math.Abs(Run(orb, 3, 6).LookX) < 0.05);
    }

    [Fact]
    public void His_eye_follows_the_mouse_across_the_whole_screen()
    {
        var near = Orb.Gaze(200, 0, 300); var far = Orb.Gaze(-2300, 0, 300); var corner = Orb.Gaze(-2300, 1200, 300);
        Assert.True(near.X is > 0.4f and < 0.7f && far.X is < -0.9f and > -1 && corner.Y > 0.4f);
        Assert.True(Orb.Gaze(-1200, 0, 300).X > far.X); // Also far away it still makes a difference.
        Assert.Equal((0, 0), Orb.Gaze(0, 0, 300));
        foreach (var mood in new[] { AvatarMood.Waiting, AvatarMood.Listening, AvatarMood.Speaking, AvatarMood.Working })
        {
            var orb = new Orb { Stays = true };
            orb.SetMood(mood, 0);
            Run(orb, 0, 2);
            orb.Follow(-2300, 1200, 300);
            var v = Run(orb, 2, 3);
            Assert.True(Math.Abs(v.LookX - corner.X) < 0.01 && Math.Abs(v.LookY - corner.Y) < 0.01, mood.ToString());
        }
    }

    [Fact]
    public void However_the_mouse_jumps_he_moves_softly_and_then_rests()
    {
        var orb = new Orb { Stays = true };
        Run(orb, 0, 2);
        Assert.Equal(15, orb.FramesPerSecond(2));
        orb.Follow(2000, 0, 300);
        Assert.Equal(60, orb.FramesPerSecond(2));
        float at = 0, step = 0, most = Orb.Gaze(2000, 0, 300).X;
        for (double t = 2; t < 2.8; t += 1 / 60.0)
        {
            float next = orb.Step(t, 300, 300).LookX, moved = next - at;
            Assert.True(moved >= -0.0001 && moved < 0.10 && Math.Abs(moved - step) < 0.045 && next <= most + 0.001, $"{t}: {at} {next}");
            (at, step) = (next, moved);
        }
        Assert.True(at > most - 0.01);
        Run(orb, 2.8, 3.5);
        Assert.Equal(15, orb.FramesPerSecond(3.5)); // The mouse stands still: nothing more is drawn than before.
    }

    [Fact]
    public void His_own_click_comes_before_the_mouse_and_calm_he_does_not_follow()
    {
        var orb = new Orb();
        orb.SetMood(AvatarMood.Working, 0);
        orb.Follow(5000, 0, 300);
        Run(orb, 0, 2);
        orb.LookAt(-1, 0, 2);
        Assert.True(Run(orb, 2, 3).LookX < -0.95);
        Assert.True(Run(orb, 3, 6).LookX > 0.9);
        var calm = new Orb { Stays = true, Calm = true };
        calm.Follow(5000, 0, 300);
        Assert.Equal(0, Run(calm, 0, 2).LookX);
        Assert.Equal(1, calm.FramesPerSecond(2));
    }

    [Fact]
    public void Under_the_mouse_he_opens_and_closes_again()
    {
        var orb = new Orb { Stays = true };
        Run(orb, 0, 2);
        orb.Hovered = true;
        Assert.Equal(60, orb.FramesPerSecond(2));
        Assert.True(Run(orb, 2, 2.4).Hover > 0.98); // Soon enough to be seen before the click.
        Run(orb, 2.4, 3);
        Assert.Equal(15, orb.FramesPerSecond(3));
        orb.Hovered = false;
        Assert.True(Run(orb, 3, 3.6).Hover < 0.02);
    }

    [Fact]
    public void A_click_flashes_at_once_and_sends_one_wave_out()
    {
        var orb = new Orb { Stays = true };
        Run(orb, 0, 2);
        orb.Click(2);
        var first = orb.Step(2.001, 300, 300);
        Assert.True(first.Flash > 0.95 && first.Wave is >= 0 and < 0.05f);
        var half = Run(orb, 2.01, 2.35);
        Assert.True(half.Flash < first.Flash && half.Wave is > 0.4f and < 0.6f);
        var over = Run(orb, 2.35, 3);
        Assert.Equal((0, 0), (over.Flash, over.Wave));
        orb.Calm = true;
        orb.Click(3);
        Assert.Equal(0, Run(orb, 3, 3.3).Wave); // Calm: light only.
    }

    [Fact]
    public void Dragged_he_leans_that_way_and_rights_himself_softly()
    {
        var orb = new Orb { Stays = true };
        Run(orb, 0, 2);
        orb.Drag(6, -2);
        var v = Run(orb, 2, 2.6);
        Assert.True(v.LeanX is > 0.5f and < 1 && v.LeanY is < -0.1f and > -1);
        orb.Drag(1000, 0);
        Assert.True(Run(orb, 2.6, 4).LeanX <= 1);
        orb.Drag(0, 0);
        float at = orb.Step(4, 300, 300).LeanX;
        for (double t = 4 + 1 / 60.0; t < 5.2; t += 1 / 60.0)
        {
            float next = orb.Step(t, 300, 300).LeanX;
            Assert.True(next <= at && at - next < 0.08 && next > -0.001, $"{t}: {at} {next}");
            at = next;
        }
        Assert.True(at < 0.01);
        orb.Calm = true;
        orb.Drag(6, 0);
        Assert.True(Run(orb, 5.2, 6).LeanX < 0.01);
    }

    [Fact]
    public void Every_reaction_is_seen_and_nothing_touches_the_edge()
    {
        using var renderer = new Renderer(software: true);
        byte[] Picture(Action<Orb> does, double after)
        {
            var orb = new Orb { Stays = true };
            for (double t = 0; t < 2; t += 1 / 60.0) orb.Step(t, 200, 200);
            does(orb);
            for (double t = 2; t < 2 + after; t += 1 / 60.0) orb.Step(t, 200, 200);
            var picture = renderer.Picture(orb.Step(2 + after, 200, 200));
            for (int i = 0; i < 200; i++) Assert.True(picture[i * 4 + 3] <= 2 && picture[i * 800 + 3] <= 2);
            return picture;
        }
        double Light(byte[] p) => p.Sum(b => (double)b);
        double Differs(byte[] a, byte[] b) => a.Zip(b, (x, y) => Math.Abs(x - y)).Average();
        Assert.True(Light(Picture(o => o.Hovered = true, 0.5)) > 1.05 * Light(Picture(_ => { }, 0.5)));
        Assert.True(Light(Picture(o => o.Click(2), 0.05)) > 1.05 * Light(Picture(_ => { }, 0.05)));
        Assert.True(Differs(Picture(o => o.Drag(6, 0), 0.5), Picture(_ => { }, 0.5)) > 2);
    }

    [Fact]
    public void His_bright_middle_really_moves()
    {
        using var renderer = new Renderer(software: true);
        (double X, double Y) Middle(double x, double y)
        {
            var orb = new Orb { Stays = true };
            orb.Follow(x, y, 200);
            for (double t = 0; t < 2; t += 1 / 60.0) orb.Step(t, 200, 200);
            var picture = renderer.Picture(orb.Step(2, 200, 200));
            double sum = 0, sx = 0, sy = 0;
            for (int i = 0; i < picture.Length; i += 4)
            {
                double w = Math.Pow(picture[i] / 255.0, 3); // Blue is only in the hottest light.
                (sum, sx, sy) = (sum + w, sx + w * (i / 4 % 200 - 99.5), sy + w * (99.5 - i / 4 / 200));
            }
            return (sx / sum, sy / sum);
        }
        var left = Middle(-3000, 0); var right = Middle(3000, 0); var up = Middle(0, 3000); var down = Middle(0, -3000);
        Assert.True(left.X < -6 && right.X > 6 && up.Y > 6 && down.Y < -6, $"{left} {right} {up} {down}");
    }

    [Fact]
    public void Waiting_for_an_answer_or_calm_nothing_turns()
    {
        foreach (var orb in new[] { new Orb(), new Orb { Calm = true } })
        {
            orb.SetMood(orb.Calm ? AvatarMood.Working : AvatarMood.Asking, 0);
            var first = Run(orb, 0, 5);
            var second = Run(orb, 5, 7);
            Assert.Equal((first.SpinA, first.SpinB, first.SpinC), (second.SpinA, second.SpinB, second.SpinC));
            Assert.Equal(orb.Calm, first.Time == second.Time);
        }
    }

    [Fact]
    public void Hidden_he_is_gone_whatever_he_does()
    {
        var orb = new Orb();
        orb.SetMood(AvatarMood.Speaking, 0);
        Run(orb, 0, 2);
        orb.Visible = false;
        Assert.Equal(0, Run(orb, 2, 3).Presence);
        Assert.Equal(0, orb.FramesPerSecond(3));
    }
}

public class PlaceTests
{
    private static readonly SpherePlace.Screen Main = new("A", 0, 0, 2560, 1392, 1, true), Left = new("B", -1920, 0, 0, 1040, 1, false);

    [Fact]
    public void Lower_right_corner_unless_told_otherwise()
    {
        Assert.Equal((2560 - 300 - 12, 1392 - 300 - 12), SpherePlace.Corner(Main, 300, null, null, false));
        Assert.Equal((-1920 + 960 - 150, 520 - 150), SpherePlace.Corner(Left, 300, 0.5, 0.5, false));
    }

    [Fact]
    public void Never_outside_the_screen()
    {
        Assert.Equal((0, 0), SpherePlace.Corner(Main, 300, -3, 0, false));
        Assert.Equal((2560 - 300, 1392 - 300), SpherePlace.Corner(Main, 300, 1, 9, false));
        Assert.Equal((0, 0), SpherePlace.Corner(Main, 3000, 0.5, 0.5, false));
    }

    [Fact]
    public void A_point_belongs_to_the_screen_under_it_or_the_nearest()
    {
        Assert.Equal(("B", 0.5, 0.5), SpherePlace.Share([Main, Left], -960, 520));
        Assert.Equal(("A", 0.5, 1.0), SpherePlace.Share([Main, Left], 1280, 1500)); // Over the taskbar.
        Assert.Null(SpherePlace.Share([], 1, 1));
        Assert.Equal("A", SpherePlace.Find([Left, Main], "gone")!.Name);
    }

    [Fact]
    public void Only_his_middle_takes_a_click()
    {
        Assert.True(Overlay.InMiddle(60, -60, 300));
        Assert.False(Overlay.InMiddle(100, 100, 300)); // Glow only.
    }

    [Theory]
    [InlineData(null)] [InlineData(0.5)] [InlineData(0.05)]
    public void Aside_he_is_out_of_the_way(double? x)
    {
        int here = SpherePlace.Corner(Main, 300, x, null, false).X, there = SpherePlace.Corner(Main, 300, x, null, true).X;
        Assert.True(Math.Abs(here - there) >= 300);
    }
}

public class ProtocolTests
{
    [Fact]
    public void A_message_survives_the_way()
    {
        var sent = new AvatarMessage { Kind = "sound", Sound = 3, Shape = [1, 2, 3], Mood = AvatarMood.Speaking, X = 0.5 };
        var line = sent.ToLine();
        Assert.DoesNotContain('\n', line);
        var got = AvatarMessage.Parse(line)!;
        Assert.Equal((3, AvatarMood.Speaking, 0.5), (got.Sound, got.Mood, got.X));
        Assert.Equal(sent.Shape, got.Shape);
    }

    [Theory]
    [InlineData("")] [InlineData("nonsense")] [InlineData("{}")] [InlineData("[1]")] [InlineData("{\"kind\":\"mood\",\"mood\":\"Dancing\"}")]
    public void Anything_else_is_not_a_message(string line) => Assert.Null(AvatarMessage.Parse(line));

    [Fact]
    public void Between_steps_and_outside()
    {
        var m = new SoundShape([0, 0, 0, 255, 0, 0]);
        Assert.Equal(0.5f, m.At(0.01).Level, 2);
        Assert.Equal(1f, m.At(0.02).Level, 2);
        Assert.Equal((0f, 0f, 0f), m.At(-1));
        Assert.Equal((0f, 0f, 0f), m.At(5));
    }
}

/// <summary>Real pictures, drawn by Windows without a graphics card.</summary>
public class PictureTests
{
    private const int Side = 160;
    private static OrbValues Shown(AvatarMood mood, bool visible = true, SoundShape? sound = null)
    {
        var orb = new Orb { Visible = visible, Calm = true };
        orb.SetMood(mood, 0);
        if (sound is not null) orb.Say(sound, 0);
        OrbValues v = default;
        for (double t = 0; t < 2; t += 1 / 60.0) v = orb.Step(t, Side, Side);
        return v;
    }
    private static int Alpha(byte[] picture, int x, int y) => picture[(y * Side + x) * 4 + 3];
    private static int Different(byte[] a, byte[] b) => a.Zip(b).Count(p => Math.Abs(p.First - p.Second) > 30);

    [Fact]
    public void A_sphere_and_around_it_nothing()
    {
        using var renderer = new Renderer(software: true);
        var pictures = new Dictionary<AvatarMood, byte[]>();
        foreach (var mood in Enum.GetValues<AvatarMood>().Where(m => m != AvatarMood.Waiting))
        {
            var p = pictures[mood] = renderer.Picture(Shown(mood));
            Assert.True(Alpha(p, Side / 2, Side / 2) > 140);
            // Round: as solid to every side, and gone in every corner.
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4;
                Assert.True(Alpha(p, (int)(Side / 2 * (1 + 0.5 * Math.Cos(a))), (int)(Side / 2 * (1 + 0.5 * Math.Sin(a)))) > 120);
            }
            foreach (var (x, y) in new[] { (0, 0), (Side - 1, 0), (0, Side - 1), (Side - 1, Side - 1), (Side / 2, 0), (0, Side / 2) }) Assert.True(Alpha(p, x, y) < 8);
            for (int i = 0; i < p.Length; i += 4) Assert.True(Math.Max(p[i], Math.Max(p[i + 1], p[i + 2])) <= p[i + 3]); // Premultiplied.
        }
        // Told apart by more than the colour: listening, working and asking are other pictures.
        Assert.True(Different(pictures[AvatarMood.Asking], pictures[AvatarMood.Listening]) > 1000);

        Assert.All(renderer.Picture(Shown(AvatarMood.Listening, visible: false)), b => Assert.Equal(0, b));
        Assert.True(Different(pictures[AvatarMood.Speaking], renderer.Picture(Shown(AvatarMood.Speaking, sound: new([.. Enumerable.Repeat((byte)200, 600)])))) > 1000);
        renderer.Caption.Text = "Na telefonie";
        Assert.True(Different(pictures[AvatarMood.Phone], renderer.Picture(Shown(AvatarMood.Phone))) > 100);
    }
}
