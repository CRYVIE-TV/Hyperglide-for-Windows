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
        orb.LookAt(-2000, 1000, 300, 2);
        var there = Run(orb, 2, 3);
        Assert.True(there.LookX < -0.85 && there.LookY > 0.40);
        Assert.True(Math.Abs(Run(orb, 3, 6).LookX) < 0.05);
    }

    [Fact]
    public void His_eye_is_under_a_near_mouse_and_points_exactly_to_a_far_one()
    {
        foreach (int side in new[] { 220, 300, 450, 600 }) // Also at 150 and 200 %.
            for (int angle = 0; angle < 360; angle += 15)
                foreach (double away in new[] { 0.02, 0.1, 0.15, 0.3, 0.5, 1, 4, 12.0 }) // In his own widths.
                {
                    double x = Math.Cos(angle * Math.PI / 180) * away * side, y = Math.Sin(angle * Math.PI / 180) * away * side;
                    var (lookX, lookY) = Orb.Gaze(x, y, side);
                    double eyeX = lookX * Orb.Reach * side / 2, eyeY = lookY * Orb.Reach * side / 2, goes = Math.Sqrt(eyeX * eyeX + eyeY * eyeY);
                    if (away * 2 <= Orb.Exact) Assert.True(Math.Abs(eyeX - x) + Math.Abs(eyeY - y) < 0.01, $"{side} {angle} {away}");
                    Assert.True(Math.Abs(eyeX * y - eyeY * x) / (goes * away * side) < 0.0001 && eyeX * x + eyeY * y > 0, "direction"); // Every screen, every corner.
                    Assert.True(goes <= Orb.Reach * side / 2);
                }
        Assert.Equal((0, 0), Orb.Gaze(0, 0, 300));
        double before = 0;
        for (double d = 1; d < 4000; d++) // Farther is never less far, and nowhere a jump.
        {
            double now = Orb.Gaze(d, 0, 300).X;
            Assert.True(now >= before && now - before < 1.01 / (Orb.Reach * 150));
            before = now;
        }
    }

    [Theory]
    [InlineData(AvatarMood.Waiting)] [InlineData(AvatarMood.Listening)] [InlineData(AvatarMood.Speaking)] [InlineData(AvatarMood.Working)] [InlineData(AvatarMood.Asking)]
    public void In_every_state_he_follows(AvatarMood mood)
    {
        var orb = new Orb { Stays = true };
        orb.SetMood(mood, 0);
        Run(orb, 0, 2);
        orb.Follow(-2300, 1200, 300);
        var wanted = Orb.Gaze(-2300, 1200, 300);
        var v = Run(orb, 2, 2.5);
        Assert.True(Math.Abs(v.LookX - wanted.X) < 0.005 && Math.Abs(v.LookY - wanted.Y) < 0.005);
    }

    [Fact]
    public void He_is_hardly_behind_a_mouse_that_moves()
    {
        var orb = new Orb { Stays = true };
        Run(orb, 0, 2);
        orb.Follow(3000, 0, 300);
        Assert.True(Run(orb, 2, 2.1 + 1 / 120.0).LookX > 0.88 * Orb.Gaze(3000, 0, 300).X); // A jump: there in a tenth of a second.
        orb = new Orb { Stays = true };
        Run(orb, 0, 2);
        const double speed = 120; // Pixels a second across him, slowly enough to compare.
        OrbValues v = default;
        for (double t = 2; t < 2.6; t += 1 / 60.0) { orb.Follow(-36 + speed * (t - 2), 0, 300); v = orb.Step(t, 300, 300); }
        double eye = v.LookX * Orb.Reach * 150, mouse = -36 + speed * (2.5833 - 2);
        Assert.True(Math.Abs(mouse - eye) < speed * 0.055, $"{mouse} {eye}");
    }

    [Theory]
    [InlineData(2398, 1278, 0, 0)]        // On him.
    [InlineData(0, 0, -2398, 1278)]             // The other corner of the main screen.
    [InlineData(3999, -667, 1601, 1945)]  // An upright second screen on the right that begins above the first.
    [InlineData(-1920, 1500, -4318, -222)]
    public void The_mouse_is_reckoned_from_his_middle_on_every_screen(int x, int y, double right, double up)
    {
        var (toRight, upwards) = Overlay.FromMiddle(x, y, new(2248, 1128, 300, 300));
        Assert.True(Math.Abs(toRight - right) <= 0.5 && Math.Abs(upwards - up) <= 0.5);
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
            Assert.True(moved >= -0.0001 && moved < 0.30 && Math.Abs(moved - step) < 0.22 && next <= most + 0.001, $"{t}: {at} {next}");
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
        orb.LookAt(-2000, 0, 300, 2);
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
    public void The_eyeball_faces_the_mouse_so_that_its_pupil_is_seen_at_the_right_place()
    {
        foreach (var (lookX, lookY) in new[] { (0.0, 0.0), (0.5, 0), (-1, 0), (0, 1), (0.7, -0.7), (-0.3, 0.6) })
        {
            var (x, y) = Orb.Turned(lookX, lookY);
            double z = Math.Sqrt(1 - x * x - y * y), depth = 3.4 - 0.5 * z; // Seen through the shader's perspective.
            Assert.True(Math.Abs(0.5 * x / depth * 3.4 / 1.04 - lookX * Orb.Reach) < 0.001 && Math.Abs(0.5 * y / depth * 3.4 / 1.04 - lookY * Orb.Reach) < 0.001);
        }
        var side = Orb.Turned(1, 0);
        Assert.True(side.X is > 0.6f and < 0.8f); // Clearly turned, 37 to 53 degrees, and the iris still seen.
    }

    [Theory]
    [InlineData(300)] [InlineData(450)] [InlineData(220)]
    public void In_the_picture_his_pupil_is_where_it_should_be(int side)
    {
        using var renderer = new Renderer(software: true);
        double scale = side / 300.0;
        foreach (var (x, y) in new (double, double)[] { (0, 0), (20, 0), (-45, 0), (0, 45), (0, -30), (30, 30), (-30, -30), (200, 0), (-200, 150), (2300, -600), (-1500, 1200), (0, -900) })
        {
            var orb = new Orb { Stays = true };
            orb.Follow(x * scale, y * scale, side);
            for (double t = 0; t < 1.5; t += 1 / 60.0) orb.Step(t, side, side);
            var picture = renderer.Picture(orb.Step(1.5, side, side));
            // The brightest spot anywhere in the picture, a few pixels wide: rings are thinner than that.
            int r = side / 60;
            double brightest = -1, seenX = 0, seenY = 0;
            for (int row = r; row < side - r; row++)
                for (int column = r; column < side - r; column++)
                {
                    double spot = 0;
                    for (int dy = -r; dy <= r; dy++) for (int dx = -r; dx <= r; dx++) spot += picture[((row + dy) * side + column + dx) * 4];
                    if (spot > brightest) (brightest, seenX, seenY) = (spot, column + 0.5 - side / 2.0, side / 2.0 - row - 0.5);
                }
            var look = Orb.Gaze(x * scale, y * scale, side);
            double offX = seenX - look.X * Orb.Reach * side / 2, offY = seenY - look.Y * Orb.Reach * side / 2;
            Assert.True(Math.Sqrt(offX * offX + offY * offY) < 3 * scale, $"mouse {x},{y}: off by {offX:0.0},{offY:0.0}");
        }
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

/// <summary>A wide main screen and an upright one on its right that begins higher and ends lower.</summary>
public class TwoScreensTests
{
    private static readonly SpherePlace.Screen Wide = new("A", 0, 0, 2560, 1440, 1, true), Upright = new("B", 2560, -667, 4000, 1893, 1, false), Dense = Upright with { Scale = 1.5 };

    public static TheoryData<string, double, double> Places()
    {
        var all = new TheoryData<string, double, double>();
        foreach (var name in new[] { "A", "B", "dense" }) foreach (double x in new[] { 0, 0.3, 1 }) foreach (double y in new[] { 0, 0.5, 1 }) all.Add(name, x, y);
        return all;
    }
    private static SpherePlace.Screen Named(string name) => name == "A" ? Wide : name == "B" ? Upright : Dense;

    [Theory] [MemberData(nameof(Places))]
    public void His_eye_meets_the_mouse_on_either_screen_wherever_he_is(string name, double x, double y)
    {
        var screen = Named(name);
        int side = SpherePlace.Side(screen, 300);
        var (left, top) = SpherePlace.Corner(screen, side, x, y, false);
        var window = new RectD(left, top, side, side);
        var orb = new Orb { Stays = true };
        double now = 0;
        // From one screen to the other and over the edge between them, where the mouse jumps from one height to another.
        foreach (var (mx, my) in new[] { (5, 5), (2559, 700), (2560, 700), (3999, -667), (2560, 1892), (3280, 600), (0, 1439) })
        {
            var (right, up) = Overlay.FromMiddle(mx, my, window);
            orb.Follow(right, up, side);
            OrbValues v = default;
            float before = float.NaN;
            for (int i = 0; i < 40; i++, now += 1 / 60.0)
            {
                v = orb.Step(now, side, side);
                Assert.True(float.IsFinite(v.LookX + v.LookY + v.EyeX + v.EyeY) && v.EyeX * v.EyeX + v.EyeY * v.EyeY < 0.95);
                if (!float.IsNaN(before)) Assert.True(Math.Abs(v.LookX - before) < 0.6); // Quick, but never a jump.
                before = v.LookX;
            }
            Assert.Equal(0, Math.Atan2(v.LookY, v.LookX) - Math.Atan2(up, right), 2);
        }
    }

    [Theory] [MemberData(nameof(Places))]
    public void He_stays_whole_on_his_screen_also_when_he_steps_aside(string name, double x, double y)
    {
        var screen = Named(name);
        int side = SpherePlace.Side(screen, 300);
        foreach (bool aside in new[] { false, true })
        {
            var (left, top) = SpherePlace.Corner(screen, side, x, y, aside);
            Assert.True(left >= screen.Left && top >= screen.Top && left + side <= screen.Right && top + side <= screen.Bottom);
        }
        Assert.NotEqual(SpherePlace.Corner(screen, side, x, y, false), SpherePlace.Corner(screen, side, x, y, true));
    }

    [Fact]
    public void Let_go_on_either_side_of_the_edge_he_belongs_to_that_screen()
    {
        Assert.Equal("A", SpherePlace.Share([Wide, Upright], 2559, 700)!.Value.Screen);
        Assert.Equal("B", SpherePlace.Share([Wide, Upright], 2560, 700)!.Value.Screen);
        Assert.Equal("B", SpherePlace.Share([Wide, Upright], 3000, -600)!.Value.Screen); // Above the top of the main screen.
        foreach (var (px, py) in new[] { (3000.0, -300.0), (3600, 1500), (400, 900) })
        {
            var at = SpherePlace.Share([Wide, Upright], px, py)!.Value;
            var (left, top) = SpherePlace.Corner(at.Screen == "A" ? Wide : Upright, 300, at.X, at.Y, false);
            Assert.True(Math.Abs(left + 150 - px) <= 1 && Math.Abs(top + 150 - py) <= 1);
        }
    }

    [Fact]
    public void A_click_of_his_own_on_the_other_screen_turns_him_there()
    {
        var (left, top) = SpherePlace.Corner(Wide, 300, null, null, false);
        var (right, up) = Overlay.FromMiddle(3300, -400, new(left, top, 300, 300));
        var orb = new Orb { Stays = true };
        orb.SetMood(AvatarMood.Working, 0);
        orb.Follow(-1000, -100, 300);
        orb.LookAt(right, up, 300, 0);
        OrbValues v = default;
        for (double t = 0; t < 1; t += 1 / 60.0) v = orb.Step(t, 300, 300);
        Assert.True(v.LookX > 0.4 && v.LookY > 0.4);
    }
}
