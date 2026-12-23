namespace Hyperglide.Avatar.Tests;

public class FaceTests
{
    private static MouthShapes Shapes(byte open, double seconds) => new([.. Enumerable.Range(0, (int)(seconds * MouthShapes.Rate)).SelectMany(_ => new[] { open, (byte)0, (byte)0 })]);
    /// <summary>Sixty pictures a second up to that time.</summary>
    private static FaceValues Run(Face face, double from, double to)
    {
        FaceValues v = default;
        for (double t = from; t < to; t += 1 / 60.0) v = face.Step(t, 240, 300);
        return v;
    }

    [Fact]
    public void Nothing_is_drawn_at_rest()
    {
        var face = new Face();
        Assert.Equal(0, face.FramesPerSecond(0));
        face.SetMood(AvatarMood.Listening, 0);
        Assert.Equal(60, face.FramesPerSecond(0));
        Assert.Equal(1, Run(face, 0, 3).Presence);
        Assert.Equal(30, face.FramesPerSecond(3));
        face.SetMood(AvatarMood.Waiting, 3);
        Assert.Equal(0, Run(face, 3, 8).Presence);
        Assert.Equal(0, face.FramesPerSecond(8));
    }

    [Fact]
    public void Who_stays_becomes_the_sphere_after_a_minute()
    {
        var face = new Face { Stays = true };
        face.SetMood(AvatarMood.Listening, 0);
        Run(face, 0, 2);
        face.SetMood(AvatarMood.Waiting, 2);
        Assert.Equal(0, Run(face, 2, 50).Sphere);
        var later = Run(face, 50, 66);
        Assert.Equal((1f, 1f), (later.Sphere, later.Presence));
        Assert.Equal(15, face.FramesPerSecond(66));
    }

    [Fact]
    public void The_mouth_follows_the_sound_and_closes_with_it()
    {
        var face = new Face();
        face.SetMood(AvatarMood.Speaking, 0);
        Assert.True(Run(face, 0, 1).MouthOpen < 0.01);
        face.Say(Shapes(200, 1), 1);
        Assert.True(Run(face, 1, 1.6).MouthOpen > 0.7);
        Assert.True(Run(face, 1.6, 2.3).MouthOpen < 0.02);
    }

    [Fact]
    public void Cut_off_the_mouth_closes_at_once()
    {
        var face = new Face();
        face.SetMood(AvatarMood.Speaking, 0);
        face.Say(Shapes(255, 5), 0);
        Assert.True(Run(face, 0, 1).MouthOpen > 0.9);
        face.Hush();
        Assert.True(Run(face, 1, 1.1).MouthOpen < 0.05);
        Assert.False(face.IsMouthMoving(1.1));
    }

    [Fact]
    public void The_sound_is_the_clock()
    {
        var face = new Face();
        face.SetMood(AvatarMood.Speaking, 0);
        face.Say(Shapes(255, 2), 0);
        // The sound only began half a second later.
        Run(face, 0, 0.5);
        face.Heard(0, 0.5);
        Assert.True(face.IsMouthMoving(2.4));
        Assert.True(Run(face, 0.5, 2.4).MouthOpen > 0.9);
        Assert.False(face.IsMouthMoving(2.8));
    }

    [Fact]
    public void No_lips_on_the_phone()
    {
        var face = new Face();
        face.SetMood(AvatarMood.Phone, 0);
        face.Say(Shapes(255, 5), 0);
        Assert.True(Run(face, 0, 1).MouthOpen < 0.01);
    }

    [Fact]
    public void He_looks_where_something_is_clicked_and_back()
    {
        var face = new Face();
        face.SetMood(AvatarMood.Working, 0);
        Run(face, 0, 2);
        face.LookAt(-1, 0.5f, 2);
        var there = Run(face, 2, 3);
        Assert.True(there.GazeX < -0.9 && there.Yaw < -0.3);
        Assert.True(Math.Abs(Run(face, 3, 5).Yaw) < 0.15);
    }

    [Fact]
    public void Calm_means_no_swaying()
    {
        var face = new Face { Calm = true };
        face.SetMood(AvatarMood.Asking, 0);
        var first = Run(face, 0, 3);
        var second = Run(face, 3, 6);
        Assert.Equal((0f, 0f), (first.Breath, second.Breath));
        Assert.Equal(first.Yaw, second.Yaw, 3);
        Assert.Equal(first.Spin, second.Spin);
    }

    [Fact]
    public void Hidden_he_is_gone_whatever_he_does()
    {
        var face = new Face();
        face.SetMood(AvatarMood.Speaking, 0);
        Run(face, 0, 2);
        face.Visible = false;
        Assert.Equal(0, Run(face, 2, 3).Presence);
        Assert.Equal(0, face.FramesPerSecond(3));
    }
}

public class PlaceTests
{
    private static readonly Overlay.Screen Main = new("A", 0, 0, 2560, 1392, 1, true), Left = new("B", -1920, 0, 0, 1040, 1, false);

    [Fact]
    public void Lower_right_corner_unless_told_otherwise()
    {
        Assert.Equal((2560 - 240 - 12, 1392 - 300), Figure.Corner(Main, 240, 300, null, null, false));
        Assert.Equal((-1920 + 960 - 120, 520 - 150), Figure.Corner(Left, 240, 300, 0.5, 0.5, false));
    }

    [Fact]
    public void Never_outside_the_screen()
    {
        Assert.Equal((0, 0), Figure.Corner(Main, 240, 300, -3, 0, false));
        Assert.Equal((2560 - 240, 1392 - 300), Figure.Corner(Main, 240, 300, 1, 9, false));
        Assert.Equal((0, 0), Figure.Corner(Main, 3000, 2000, 0.5, 0.5, false));
    }

    [Theory]
    [InlineData(null)] [InlineData(0.5)] [InlineData(0.05)]
    public void Aside_he_is_out_of_the_way(double? x)
    {
        int here = Figure.Corner(Main, 240, 300, x, null, false).X, there = Figure.Corner(Main, 240, 300, x, null, true).X;
        Assert.True(Math.Abs(here - there) >= 240);
    }
}

public class ProtocolTests
{
    [Fact]
    public void A_message_survives_the_way()
    {
        var sent = new AvatarMessage { Kind = "mouth", Sound = 3, Shapes = [1, 2, 3], Mood = AvatarMood.Speaking, X = 0.5 };
        var line = sent.ToLine();
        Assert.DoesNotContain('\n', line);
        var got = AvatarMessage.Parse(line)!;
        Assert.Equal((3, AvatarMood.Speaking, 0.5), (got.Sound, got.Mood, got.X));
        Assert.Equal(sent.Shapes, got.Shapes);
    }

    [Theory]
    [InlineData("")] [InlineData("nonsense")] [InlineData("{}")] [InlineData("[1]")] [InlineData("{\"kind\":\"mood\",\"mood\":\"Dancing\"}")]
    public void Anything_else_is_not_a_message(string line) => Assert.Null(AvatarMessage.Parse(line));
}

public class MouthShapesTests
{
    [Fact]
    public void Between_steps_and_outside()
    {
        var m = new MouthShapes([0, 0, 0, 255, 0, 0]);
        Assert.Equal(0.5f, m.At(0.01).Open, 2);
        Assert.Equal(1f, m.At(0.02).Open, 2);
        Assert.Equal((0f, 0f, 0f), m.At(-1));
        Assert.Equal((0f, 0f, 0f), m.At(5));
    }
}

/// <summary>Real pictures, drawn by Windows without a graphics card.</summary>
public class PictureTests
{
    private const int Width = 160, Height = 200;
    private static FaceValues Shown(AvatarMood mood, bool visible = true, MouthShapes? sound = null)
    {
        var face = new Face { Visible = visible, Calm = true };
        face.SetMood(mood, 0);
        if (sound is not null) face.Say(sound, 0);
        FaceValues v = default;
        for (double t = 0; t < 2; t += 1 / 60.0) v = face.Step(t, Width, Height);
        return v;
    }
    private static int Alpha(byte[] picture, int x, int y) => picture[(y * Width + x) * 4 + 3];

    [Fact]
    public void The_figure_is_there_and_around_it_nothing()
    {
        using var renderer = new Renderer(software: true);
        var picture = renderer.Picture(Shown(AvatarMood.Listening));
        Assert.True(Alpha(picture, Width / 2, Height / 3) > 200);
        foreach (var (x, y) in new[] { (0, 0), (Width - 1, 0), (0, Height / 2), (Width - 1, Height / 2) }) Assert.True(Alpha(picture, x, y) < 16);
        // Premultiplied: no colour is brighter than its alpha.
        for (int i = 0; i < picture.Length; i += 4) Assert.True(Math.Max(picture[i], Math.Max(picture[i + 1], picture[i + 2])) <= picture[i + 3] + 80);

        Assert.All(renderer.Picture(Shown(AvatarMood.Listening, visible: false)), b => Assert.Equal(0, b));

        // The open mouth is another picture, and so are a few words underneath.
        var open = renderer.Picture(Shown(AvatarMood.Listening, sound: new([.. Enumerable.Repeat((byte)200, 600)])));
        Assert.True(open.Zip(picture).Count(p => Math.Abs(p.First - p.Second) > 40) > 100);
        renderer.Caption.Text = "Na telefonie";
        Assert.True(renderer.Picture(Shown(AvatarMood.Listening)).Zip(picture).Count(p => Math.Abs(p.First - p.Second) > 40) > 100);
    }
}
