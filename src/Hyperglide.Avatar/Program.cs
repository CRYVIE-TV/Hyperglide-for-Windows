using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
namespace Hyperglide.Avatar;

/// <summary>Reads what Jarvis is doing from its input, line by line, and shows it. Ends with its input, so it never outlives Hyperglide.
/// Any failure ends it too; Hyperglide goes on and may start it again.</summary>
internal static partial class Program
{
    private const int BadGraphics = 3;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not ["--sphere"]) return 87;
        var lines = new ConcurrentQueue<AvatarMessage?>();
        uint ui = GetCurrentThreadId();
        new Thread(() =>
        {
            using var input = Console.OpenStandardInput();
            using var reader = new StreamReader(input);
            while (true)
            {
                string? line;
                try { line = reader.ReadLine(); } catch (IOException) { line = null; }
                if (line is null) lines.Enqueue(null); else if (AvatarMessage.Parse(line) is { } m) lines.Enqueue(m);
                PostThreadMessageW(ui, 0x400, 0, 0);
                if (line is null) return;
            }
        }) { IsBackground = true }.Start();
        using var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        try
        {
            timeBeginPeriod(1); // Otherwise a wait of 16 ms is one of 16 or 31.
            using var renderer = new Renderer();
            using var sphere = new Sphere(renderer, m => { try { output.WriteLine(m.ToLine()); } catch (IOException) { } });
            sphere.Tell(new() { Kind = "ready" });
            while (true)
            {
                while (lines.TryDequeue(out var m))
                {
                    if (m is null) return 0;
                    sphere.Take(m);
                }
                if (!Overlay.Pump(sphere.Step())) return 0;
            }
        }
        catch (SharpGen.Runtime.SharpGenException) { return BadGraphics; } // No such graphics, or the driver was changed underneath.
        finally { timeEndPeriod(1); }
    }

    internal static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
    [LibraryImport("kernel32")] private static partial uint GetCurrentThreadId();
    [LibraryImport("user32")] private static partial int PostThreadMessageW(uint thread, uint message, nint w, nint l);
    [LibraryImport("winmm")] private static partial uint timeBeginPeriod(uint ms);
    [LibraryImport("winmm")] private static partial uint timeEndPeriod(uint ms);
}

/// <summary>Sphere, window and messages together.</summary>
internal sealed class Sphere : IDisposable
{
    private const double PointerEvery = 1 / 60.0, ScreensEvery = 2, DodgeSeconds = 6, HandsOff = 2;
    private readonly Overlay overlay;
    private readonly Caption caption;
    private readonly Orb orb = new();
    private readonly Action<AvatarMessage> tell;
    private AvatarMessage look = new() { Kind = "look" };
    private SpherePlace.Screen? screen;
    private double nextFrame, nextCtrl, nextScreens, dodgeUntil, handsOffUntil;
    private bool busy;
    private int sound = -1;

    public Sphere(Renderer renderer, Action<AvatarMessage> tell)
    {
        (this.tell, caption) = (tell, renderer.Caption);
        overlay = new(renderer) { OnMoved = Moved, OnDragged = TellWhere, OnClicked = () => { orb.Click(Program.Now); nextFrame = 0; Tell(new() { Kind = "clicked" }); } };
        Place();
        overlay.Draw(orb.Step(Program.Now, overlay.Size.Width, overlay.Size.Height)); // Unseen: graphics that can't do it fail before he is said to be ready.
    }
    public void Tell(AvatarMessage m) => tell(m);
    public void Dispose() => overlay.Dispose();

    public void Take(AvatarMessage m)
    {
        double now = Program.Now;
        switch (m.Kind)
        {
            case "look":
                if ((look.X, look.Y, look.Screen) != (m.X, m.Y, m.Screen)) dodgeUntil = 0; // Put somewhere.
                look = m;
                (orb.Visible, orb.Stays, orb.Calm, orb.Opacity) = (m.Visible ?? true, m.Stays ?? false, m.Calm ?? false, (float)Math.Clamp(m.Opacity ?? 1, 0.2, 1));
                Place();
                break;
            case "mood": orb.SetMood(m.Mood ?? AvatarMood.Waiting, now); caption.Text = m.Caption; busy = m.Busy ?? false; break;
            case "sound" when m.Shape is { } shape && shape.Length % SoundShape.Values == 0: sound = m.Sound ?? 0; orb.Say(new(shape), now + 0.06); break;
            case "clock" when m.Sound == sound && m.At is { } at: orb.Heard(at, now); break;
            case "hush": sound = -1; orb.Hush(); break;
            case "point" when m.X is { } x && m.Y is { } y: Point((int)x, (int)y, now); break;
        }
        nextFrame = Math.Min(nextFrame, now);
    }

    /// <summary>Something is clicked there: he looks at it, and when he stands in the way he goes to the other side for a moment.</summary>
    private void Point(int x, int y, double now)
    {
        handsOffUntil = now + HandsOff;
        overlay.WatchPointer(false, false); // The click is meant for what is under him.
        if (screen is not { } s) return;
        var (left, top) = Corner(false);
        var (width, height) = overlay.Size;
        const int near = 40;
        if (x > left - near && x < left + width + near && y > top - near && y < top + height + near) { dodgeUntil = now + DodgeSeconds; Place(); }
        var (atX, atY) = Corner(now < dodgeUntil);
        var (awayX, awayY) = Overlay.FromMiddle(x, y, new(atX, atY, width, height));
        orb.LookAt(awayX, awayY, width, now);
    }

    private void Place()
    {
        screen = SpherePlace.Find(SpherePlace.Screens(), look.Screen);
        if (screen is null) return;
        int side = placed = SpherePlace.Side(screen, look.Side);
        var (x, y) = Corner(Program.Now < dodgeUntil);
        overlay.Place(x, y, side, side);
        TellWhere();
    }
    private int placed;

    /// <summary>The upper left corner of the window; aside: mirrored to the other half of the screen.</summary>
    private (int X, int Y) Corner(bool aside) => SpherePlace.Corner(screen!, placed, look.X, look.Y, aside);

    /// <summary>For the panel beside him.</summary>
    private void TellWhere()
    {
        var at = overlay.Frame;
        if (at == told) return;
        told = at;
        Tell(new() { Kind = "at", X = at.X, Y = at.Y, Side = (int)at.Width });
    }
    private RectD told;
    private double drawnAt;
    private void FollowPointer()
    {
        var (x, y) = overlay.Pointer;
        orb.Follow(x, y, overlay.Size.Width);
    }
    private PointD drawnWhere;

    private void Moved(int x, int y)
    {
        dodgeUntil = 0;
        if (SpherePlace.Share(SpherePlace.Screens(), x, y) is not { } at) return;
        look = look with { Screen = at.Screen, X = at.X, Y = at.Y };
        Place();
        Tell(new() { Kind = "moved", Screen = look.Screen, X = look.X, Y = look.Y });
    }

    /// <summary>Draws what is due. Returns how many milliseconds nothing has to be done; −1: until the next message.</summary>
    public int Step()
    {
        double now = Program.Now;
        int rate = orb.FramesPerSecond(now);
        if (rate == 0) { overlay.Show(false); nextFrame = 0; return -1; }
        if (now >= nextCtrl)
        {
            bool click = look.Click ?? false;
            // Also when he speaks or listens meanwhile, what is clicked may be clicked for the user.
            orb.Hovered = overlay.WatchPointer(!busy && now >= handsOffUntil && orb.Mood is not (AvatarMood.Working or AvatarMood.Thinking), click);
            nextCtrl = now + PointerEvery;
            FollowPointer();
            if (orb.FramesPerSecond(now) > rate) (rate, nextFrame) = (60, now); // The mouse set off: not only with the next slow picture.
        }
        if (now >= nextScreens) { if (dodgeUntil != 0 && now >= dodgeUntil) dodgeUntil = 0; Place(); nextScreens = now + ScreensEvery; } // The taskbar or the screens may have changed.
        if (now >= nextFrame)
        {
            FollowPointer(); // Where it is now, not where it was when last looked.
            var (width, height) = overlay.Size;
            var at = overlay.Frame.Center;
            double passed = Math.Max(now - drawnAt, 0.001);
            // Only the user's hand makes him lean, not a change of place by himself.
            if (overlay.IsDragged && passed < 0.2) orb.Drag((at.X - drawnWhere.X) / width / passed, (drawnWhere.Y - at.Y) / width / passed); else orb.Drag(0, 0);
            (drawnAt, drawnWhere) = (now, at);
            overlay.Draw(orb.Step(now, width, height));
            overlay.Show(true);
            nextFrame = Math.Max(nextFrame + 1.0 / rate, now); // Without catching up.
        }
        return (int)Math.Ceiling(Math.Clamp(Math.Min(nextFrame, nextCtrl) - Program.Now, 0, 1) * 1000);
    }
}
