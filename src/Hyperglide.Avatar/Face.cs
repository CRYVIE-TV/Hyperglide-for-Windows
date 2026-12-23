using System.Runtime.InteropServices;
namespace Hyperglide.Avatar;

/// <summary>What the shader is given; the layout is that of its constants.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FaceValues
{
    public float Width, Height, Time, Sphere;
    public float Red, Green, Blue, Opacity;
    public float Yaw, Pitch, Roll, Breath;
    public float MouthOpen, MouthWide, MouthRound, Brow;
    public float Lids, GazeX, GazeY, Rings;
    public float Spin, Energy, Presence, Still;
}

/// <summary>Turns a state, a sound and a point on the screen into a face that moves: breathing, blinking and looking about are made here,
/// everything else glides to what the state asks for. Time comes from outside, so the same course gives the same face.</summary>
internal sealed class Face(int seed = 1)
{
    /// <summary>He puts himself together, stays a moment after the last word, and turns into the sphere after a minute at rest.</summary>
    private const double Appear = 0.7, Linger = 2.5, Rest = 60, Nod = 0.9, Glance = 1.6, LooksAtPoint = 1.5;
    /// <summary>Longest step, for a program that stood still.</summary>
    private const double LongestStep = 0.1;
    private readonly Random random = new(seed);
    private double last = double.NaN, moodSince, activeUntil = double.NegativeInfinity, blinkAt = 2, blinkSince = double.NegativeInfinity, wanderAt, pointSince = double.NegativeInfinity;
    private float wanderX, wanderY, pointX, pointY;
    private MouthShapes? shapes;
    /// <summary>The face's time at which the sound began.</summary>
    private double soundBegan;
    private FaceValues v = new() { Sphere = 1, Red = 1, Green = 0.42f, Blue = 0.12f, Opacity = 1 };

    public AvatarMood Mood { get; private set; }
    public bool Stays { get; set; }
    public bool Calm { get; set; }
    public bool Visible { get; set; } = true;
    public float Opacity { get; set; } = 1;
    public bool IsMouthMoving(double now) => shapes is { } s && now - soundBegan < s.Seconds + 0.2;

    public void SetMood(AvatarMood mood, double now)
    {
        if (mood == Mood) return;
        if (Mood != AvatarMood.Waiting && mood == AvatarMood.Waiting) activeUntil = now + Linger;
        (Mood, moodSince) = (mood, now);
    }
    /// <summary>A sound is about to be heard.</summary>
    public void Say(MouthShapes sound, double now) => (shapes, soundBegan) = (sound, now);
    /// <summary>The sound itself is the clock: so far it has been heard.</summary>
    public void Heard(double seconds, double now)
    {
        double began = now - seconds;
        // Small differences are the message on its way: followed gently.
        soundBegan = Math.Abs(began - soundBegan) > 0.12 ? began : soundBegan + (began - soundBegan) * 0.35;
    }
    public void Hush() => shapes = null;
    /// <summary>Where on the screen something happens, seen from him: −1…1.</summary>
    public void LookAt(float x, float y, double now) => (pointX, pointY, pointSince) = (Math.Clamp(x, -1, 1), Math.Clamp(y, -1, 1), now);

    private bool IsWanted(double now) => Visible && (Mood != AvatarMood.Waiting || now < activeUntil || Stays);
    private bool IsAtRest(double now) => Mood == AvatarMood.Waiting && now - moodSince > (Stays ? Rest : Linger - 0.4);

    /// <summary>Pictures a second that are worth drawing now; 0: nothing shows or nothing moves.</summary>
    public int FramesPerSecond(double now)
    {
        bool wanted = IsWanted(now);
        if (!wanted && v.Presence <= 0.001f) return 0;
        if (wanted != v.Presence > 0.999f || IsMouthMoving(now) || now - moodSince < 1) return 60;
        if (Calm) return Mood == AvatarMood.Waiting ? 1 : 15;
        return Mood == AvatarMood.Waiting ? 15 : 30;
    }

    public FaceValues Step(double now, int width, int height)
    {
        double passed = double.IsNaN(last) ? 1.0 / 60 : Math.Clamp(now - last, 0, LongestStep);
        last = now;
        // The first picture after nothing: nobody saw him, so nothing glides from there.
        if (v.Presence <= 0 && IsWanted(now)) v.Sphere = 1;
        float Glide(float from, float to, double seconds) => from + (to - from) * (float)(1 - Math.Exp(-passed / seconds));
        double since = now - moodSince;
        bool rest = IsAtRest(now);

        v.Presence = IsWanted(now) ? Math.Min(1, v.Presence + (float)(passed / (Calm ? 0.25 : Appear))) : Math.Max(0, v.Presence - (float)(passed / (Calm ? 0.2 : 0.5)));
        float sphere = rest ? 1 : 0, step = (float)(passed / (Calm ? 0.01 : 0.65));
        sphereAt = sphere >= sphereAt ? Math.Min(sphere, sphereAt + step) : Math.Max(sphere, sphereAt - step);
        v.Sphere = sphereAt * sphereAt * (3 - 2 * sphereAt);
        v.Opacity = Glide(v.Opacity, Opacity, 0.2);

        var (red, green, blue) = Mood switch
        {
            AvatarMood.Asking => (1f, 0.80f, 0.30f),
            AvatarMood.Failed when since < Glance * 2 => (1f, 0.20f, 0.13f),
            AvatarMood.Phone => (0.86f, 0.58f, 0.42f),
            AvatarMood.Listening => (1f, 0.52f, 0.20f),
            _ => (1f, 0.42f, 0.12f), // Hyperglide's orange.
        };
        (v.Red, v.Green, v.Blue) = (Glide(v.Red, red, 0.18), Glide(v.Green, green, 0.18), Glide(v.Blue, blue, 0.18));

        // ---- The mouth
        var (open, wide, round) = shapes is { } s && Mood != AvatarMood.Phone ? s.At(now - soundBegan) : default;
        // Opening is quicker than closing, except when he is cut off.
        v.MouthOpen = Glide(v.MouthOpen, open, open > v.MouthOpen ? 0.022 : shapes is null ? 0.03 : 0.045);
        float smile = Mood is AvatarMood.Done ? 0.45f : Mood == AvatarMood.Listening ? 0.12f : Mood == AvatarMood.Failed ? -0.25f : 0;
        v.MouthWide = Glide(v.MouthWide, wide + smile, 0.05);
        v.MouthRound = Glide(v.MouthRound, round, 0.05);

        // ---- Eyes
        if (now >= blinkAt)
        {
            blinkSince = now;
            blinkAt = now + 2.2 + random.NextDouble() * 4.2; // Now and then twice.
            if (random.NextDouble() < 0.15) blinkAt = now + 0.32;
        }
        double blink = now - blinkSince;
        float closed = blink < 0.07 ? (float)(blink / 0.07) : blink < 0.20 ? (float)(1 - (blink - 0.07) / 0.13) : 0;
        float lids = Mood switch { AvatarMood.Listening or AvatarMood.Asking => 0, AvatarMood.Failed => 0.35f, AvatarMood.Thinking => 0.22f, _ => 0.10f };
        lidsAt = Glide(lidsAt, lids, 0.12);
        v.Lids = Math.Max(lidsAt, closed);
        if (now >= wanderAt)
        {
            wanderAt = now + 1.1 + random.NextDouble() * 2.6;
            float reach = Mood switch { AvatarMood.Waiting => 0.8f, AvatarMood.Thinking => 0.7f, _ => 0.18f };
            (wanderX, wanderY) = ((float)(random.NextDouble() * 2 - 1) * reach, (float)(random.NextDouble() * 2 - 1) * reach * 0.6f);
        }
        bool looksThere = Mood is AvatarMood.Working or AvatarMood.Thinking && now - pointSince < LooksAtPoint;
        var (gazeX, gazeY) = looksThere ? (pointX, pointY) : Mood switch
        {
            AvatarMood.Asking => (0f, 0f), AvatarMood.Failed when since < Glance => (0f, -1f), AvatarMood.Thinking => (0.35f + wanderX * 0.5f, 0.55f), _ => (wanderX, wanderY),
        };
        (v.GazeX, v.GazeY) = (Glide(v.GazeX, gazeX, 0.06), Glide(v.GazeY, gazeY, 0.06));
        v.Brow = Glide(v.Brow, Mood switch { AvatarMood.Listening => 0.5f, AvatarMood.Asking => 1, AvatarMood.Failed => -0.6f, AvatarMood.Speaking => Math.Clamp(v.MouthOpen * 1.1f - 0.2f, 0, 0.7f), _ => 0 }, 0.12);

        // ---- The head
        double life = Calm ? 0 : 1;
        phase += passed;
        float yaw = (float)(life * (0.05 * Math.Sin(phase * 0.43) + 0.03 * Math.Sin(phase * 0.91 + 1))) + (looksThere ? pointX * 0.42f : gazeX * 0.10f);
        float pitch = (float)(life * 0.022 * Math.Sin(phase * 0.57 + 2)) - gazeY * (looksThere ? 0.22f : 0.07f);
        float roll = (float)(life * 0.016 * Math.Sin(phase * 0.37));
        switch (Mood)
        {
            case AvatarMood.Listening: pitch += 0.09f; roll += 0.05f; break;
            case AvatarMood.Asking: (yaw, roll) = (0, 0); pitch = 0.02f; break; // Waits without a move.
            case AvatarMood.Failed when since < Glance: pitch += 0.20f; break;
            case AvatarMood.Speaking when !Calm:
                talk = Glide(talk, v.MouthOpen, 0.11);
                pitch += talk * 0.10f - 0.02f;
                yaw += (float)(0.045 * Math.Sin(phase * 1.7)) * Math.Min(1, talk * 3);
                break;
            case AvatarMood.Done when since < Nod: pitch += 0.24f * (float)Math.Sin(since / Nod * Math.PI); break;
        }
        (v.Yaw, v.Pitch, v.Roll) = (Glide(v.Yaw, yaw, 0.16), Glide(v.Pitch, pitch, 0.12), Glide(v.Roll, roll, 0.2));
        v.Breath = (float)(life * Math.Sin(phase * 1.35));

        bool turning = Mood is AvatarMood.Thinking or AvatarMood.Working;
        v.Rings = Glide(v.Rings, turning ? 1 : v.Sphere * 0.8f, 0.3);
        v.Spin += (float)(passed * (Calm ? 0 : Mood == AvatarMood.Working ? 1.5 : Mood == AvatarMood.Thinking ? 0.8 : 0.25));
        if (v.Spin > 628.3185f) v.Spin -= 628.3185f;
        v.Energy = Glide(v.Energy, Mood == AvatarMood.Speaking ? 0.25f + 0.75f * v.MouthOpen : Mood is AvatarMood.Listening or AvatarMood.Asking ? 0.35f : 0.08f, 0.08);
        v.Still = Calm ? 1 : 0;
        v.Time = (float)(phase % 3600);
        (v.Width, v.Height) = (width, height);
        return v;
    }
    private double phase;
    private float sphereAt = 1, lidsAt, talk;
}
