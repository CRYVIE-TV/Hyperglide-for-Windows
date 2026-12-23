using System.Runtime.InteropServices;
namespace Hyperglide.Avatar;

/// <summary>What the shader is given; the layout is that of its constants.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct OrbValues
{
    public float Width, Height, Time, Level;
    public float Red, Green, Blue, Opacity;
    public float Low, High, Presence, Still;
    public float SpinA, SpinB, Open, Order;
    public float LookX, LookY, Wave, Dim;
    public float Work, SpinC, Hover, Flash;
    public float LeanX, LeanY, EyeX, EyeY;
}

/// <summary>Turns a state, a sound and a point on the screen into a sphere that moves. It is a sphere from the first moment and in every
/// state; only light, speed and order change, and everything glides. Time comes from outside, so the same course gives the same picture.</summary>
internal sealed class Orb
{
    /// <summary>Unfolding, and staying a moment after the last word.</summary>
    private const double Appear = 0.55, Vanish = 0.4, Linger = 2.5, WaveSeconds = 1.1, Glance = 3, LooksAtPoint = 1.8, ClickSeconds = 0.7;
    /// <summary>Longest step, for a program that stood still.</summary>
    private const double LongestStep = 0.1;
    private double last = double.NaN, moodSince, activeUntil = double.NegativeInfinity, pointSince = double.NegativeInfinity, clock;
    private float pointX, pointY, mouseX, mouseY, speedX, speedY, dragX, dragY, leanSpeedX, leanSpeedY, hoverSpeed;
    private double clickedAt = double.NegativeInfinity;
    private SoundShape? shape;
    private double soundBegan;
    private OrbValues v = new() { Red = 1, Green = 0.50f, Blue = 0.14f, Opacity = 1 };

    public AvatarMood Mood { get; private set; }
    /// <summary>Also there while nothing happens.</summary>
    public bool Stays { get; set; }
    public bool Calm { get; set; }
    public bool Visible { get; set; } = true;
    public float Opacity { get; set; } = 1;
    public bool IsSounding(double now) => shape is { } s && now - soundBegan < s.Seconds + 0.2;

    public void SetMood(AvatarMood mood, double now)
    {
        if (mood == Mood) return;
        if (mood == AvatarMood.Waiting) activeUntil = now + Linger;
        (Mood, moodSince) = (mood, now);
    }
    /// <summary>A sound is about to be heard.</summary>
    public void Say(SoundShape sound, double now) => (shape, soundBegan) = (sound, now);
    /// <summary>The sound itself is the clock: so far it has been heard.</summary>
    public void Heard(double seconds, double now)
    {
        double began = now - seconds;
        // Small differences are the message on its way: followed gently.
        soundBegan = Math.Abs(began - soundBegan) > 0.12 ? began : soundBegan + (began - soundBegan) * 0.35;
    }
    public void Hush() => shape = null;
    /// <summary>Where on the screen he does something himself, in pixels from his middle, y upwards.</summary>
    public void LookAt(double x, double y, int side, double now) => ((pointX, pointY), pointSince) = (Gaze(x, y, side), now);

    /// <summary>Where the mouse is, in pixels from his middle, y upwards. He keeps his eye on it.</summary>
    public void Follow(double x, double y, int side) => (mouseX, mouseY) = Gaze(x, y, side);
    /// <summary>His eye's way from the middle in halves of his side: up to Exact his pupil is right under the mouse, and it never goes
    /// beyond Reach, where the eyeball is turned as far as an iris can be and still be seen.</summary>
    internal const double Exact = 0.30, Reach = 0.38;
    /// <summary>How the shader sees him: from Far, a little wide; the pupil lies PupilAt from the eyeball's middle.</summary>
    private const double Far = 3.4, Wide = 1.04, PupilAt = 0.50;
    /// <summary>The way the eyeball has to face for its pupil to be seen there, perspective included.</summary>
    internal static (float X, float Y) Turned(double lookX, double lookY)
    {
        double x = 0, y = 0, z = PupilAt;
        for (int i = 0; i < 6; i++) (x, y, z) = (lookX * Reach * Wide * (Far - z) / Far, lookY * Reach * Wide * (Far - z) / Far, Math.Sqrt(Math.Max(0.01, PupilAt * PupilAt - x * x - y * y)));
        return ((float)(x / PupilAt), (float)(y / PupilAt));
    }
    /// <summary>Where his eye goes, in shares of Reach: under the mouse while that is near, else towards it, in exactly its direction.</summary>
    internal static (float X, float Y) Gaze(double x, double y, int side)
    {
        double away = Math.Sqrt(x * x + y * y) / (side / 2.0);
        if (away < 1e-6) return (0, 0);
        const double rest = Reach - Exact;
        double goes = away <= Exact ? away : Exact + rest * (away - Exact) / (away - Exact + rest); // Without a kink where it slows down.
        double share = goes / Reach / (away * side / 2.0);
        return ((float)(x * share), (float)(y * share));
    }
    private bool LooksAtOwnClick(double now) => Mood is AvatarMood.Thinking or AvatarMood.Working && now - pointSince < LooksAtPoint;
    /// <summary>The mouse is where a click would be taken.</summary>
    public bool Hovered { get; set; }
    public void Click(double now) => clickedAt = now;
    /// <summary>How fast he is being dragged, in his own widths a second, y upwards; 0, 0 once he is let go.</summary>
    public void Drag(double x, double y)
    {
        double speed = Math.Sqrt(x * x + y * y);
        (dragX, dragY) = ((float)(x / (speed + 3)), (float)(y / (speed + 3)));
    }
    /// <summary>What he does for the user comes before the mouse.</summary>
    private (float X, float Y) LooksTo(double now) => LooksAtOwnClick(now) ? (pointX, pointY) : Calm ? (0, 0) : (mouseX, mouseY);
    /// <summary>His eye is still on its way, or he answers the mouse in another way.</summary>
    private bool IsMoving(double now)
    {
        if (now - clickedAt < ClickSeconds || Math.Abs((Hovered ? 1 : 0) - v.Hover) > 0.01) return true;
        if (!Calm && Math.Abs(dragX - v.LeanX) + Math.Abs(dragY - v.LeanY) > 0.004) return true;
        var (x, y) = LooksTo(now);
        return Math.Abs(x - v.LookX) + Math.Abs(y - v.LookY) > 0.004 || Math.Abs(speedX) + Math.Abs(speedY) > 0.02;
    }

    private bool IsWanted(double now) => Visible && (Mood != AvatarMood.Waiting || now < activeUntil || Stays);

    /// <summary>Pictures a second that are worth drawing now; 0: nothing shows.</summary>
    public int FramesPerSecond(double now)
    {
        bool wanted = IsWanted(now);
        if (!wanted && v.Presence <= 0) return 0;
        if (v.Presence != (wanted ? 1 : 0) || IsSounding(now) || now - moodSince < 1.2 || IsMoving(now)) return 60;
        if (Calm) return Mood == AvatarMood.Waiting ? 1 : 10;
        return Mood == AvatarMood.Waiting ? 15 : 30;
    }

    public OrbValues Step(double now, int width, int height)
    {
        double passed = double.IsNaN(last) ? 1.0 / 60 : Math.Clamp(now - last, 0, LongestStep);
        last = now;
        float Glide(float from, float to, double seconds) => from + (to - from) * (float)(1 - Math.Exp(-passed / seconds));
        double since = now - moodSince;
        bool wanted = IsWanted(now);

        v.Presence = wanted ? Math.Min(1, v.Presence + (float)(passed / (Calm ? 0.2 : Appear))) : Math.Max(0, v.Presence - (float)(passed / (Calm ? 0.15 : Vanish)));
        v.Opacity = Glide(v.Opacity, Opacity, 0.2);
        var (red, green, blue) = Mood switch
        {
            AvatarMood.Asking => (1f, 0.76f, 0.24f),
            AvatarMood.Failed when since < Glance => (1f, 0.22f, 0.13f),
            AvatarMood.Listening => (1f, 0.60f, 0.22f),
            AvatarMood.Phone => (0.80f, 0.55f, 0.38f),
            _ => (1f, 0.50f, 0.14f), // Hyperglide's orange, a little golden.
        };
        (v.Red, v.Green, v.Blue) = (Glide(v.Red, red, 0.18), Glide(v.Green, green, 0.18), Glide(v.Blue, blue, 0.18));

        // ---- The voice
        var (level, low, high) = shape is { } s && Mood != AvatarMood.Phone ? s.At(now - soundBegan) : default;
        // It swells quicker than it fades, except when he is cut off.
        v.Level = Glide(v.Level, level, level > v.Level ? 0.025 : shape is null ? 0.03 : 0.07);
        (v.Low, v.High) = (Glide(v.Low, low, 0.05), Glide(v.High, high, 0.05));

        // ---- What he does
        // Like a spring that never swings over: it sets off and arrives softly, however the mouse jumps.
        void Spring(ref float at, ref float speed, float to, double stiff = 13)
        {
            double off = at - to, rest = Math.Exp(-stiff * passed), push = (speed + stiff * off) * passed;
            (at, speed) = ((float)(to + (off + push) * rest), (float)((speed - stiff * push) * rest));
        }
        var (toX, toY) = LooksTo(now);
        // The mouse he follows closely: a twentieth of a second behind it. To his own clicks he turns at leisure.
        double closely = LooksAtOwnClick(now) ? 14 : 45;
        Spring(ref v.LookX, ref speedX, toX, closely);
        Spring(ref v.LookY, ref speedY, toY, closely);
        (v.EyeX, v.EyeY) = Turned(v.LookX, v.LookY);
        Spring(ref v.Hover, ref hoverSpeed, Hovered ? 1 : 0, 18);
        Spring(ref v.LeanX, ref leanSpeedX, Calm ? 0 : dragX, 9);
        Spring(ref v.LeanY, ref leanSpeedY, Calm ? 0 : dragY, 9);
        double sinceClick = now - clickedAt;
        v.Flash = sinceClick < ClickSeconds ? (float)Math.Pow(1 - sinceClick / ClickSeconds, 2) : 0;
        v.Open = Glide(v.Open, Mood == AvatarMood.Listening ? 1 : 0, 0.16);
        v.Order = Glide(v.Order, Mood == AvatarMood.Asking ? 1 : 0, 0.18);
        v.Work = Glide(v.Work, Mood == AvatarMood.Working ? 1 : Mood == AvatarMood.Thinking ? 0.55f : 0, 0.2);
        v.Dim = Glide(v.Dim, Mood == AvatarMood.Phone ? 0.7f : Mood == AvatarMood.Failed ? 0.45f : Mood == AvatarMood.Waiting ? 0.25f : 0, 0.25);
        v.Wave = sinceClick < ClickSeconds && !Calm ? (float)(sinceClick / ClickSeconds) : Mood == AvatarMood.Done && since < WaveSeconds ? (float)(since / WaveSeconds) : 0;

        // ---- Turning: the speed glides, so a new state never makes him jump.
        double wantedSpeed = Calm || Mood == AvatarMood.Asking ? 0 : Mood switch { AvatarMood.Working => 2.4, AvatarMood.Thinking => 1.7, AvatarMood.Speaking => 0.9 + v.Level, AvatarMood.Listening => 0.55, _ => 0.4 };
        speed = Glide(speed, (float)wantedSpeed, 0.3);
        if (speed < 0.001) speed = 0;
        (v.SpinA, v.SpinB, v.SpinC) = (v.SpinA + (float)(passed * speed * 0.35), v.SpinB + (float)(passed * speed * 0.5), v.SpinC + (float)(passed * speed * 0.8));
        if (!Calm) clock += passed;
        v.Still = Calm ? 1 : 0;
        v.Time = (float)clock;
        (v.Width, v.Height) = (width, height);
        if (v.Presence <= 0) (clock, v.SpinA, v.SpinB, v.SpinC) = (0, 0, 0, 0); // Unseen, he starts anew: over days the numbers would grow too coarse.
        return v;
    }
    private float speed;
}
