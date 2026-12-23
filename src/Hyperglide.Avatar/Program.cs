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
        if (args is not ["--figure"]) return 87;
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
            using var figure = new Figure(renderer, m => { try { output.WriteLine(m.ToLine()); } catch (IOException) { } });
            figure.Tell(new() { Kind = "ready" });
            while (true)
            {
                while (lines.TryDequeue(out var m))
                {
                    if (m is null) return 0;
                    figure.Take(m);
                }
                if (!Overlay.Pump(figure.Step())) return 0;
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

/// <summary>Face, window and messages together.</summary>
internal sealed class Figure : IDisposable
{
    public const int DefaultHeight = 300;
    public const double Aspect = 0.8;
    private const double Margin = 12, CtrlEvery = 0.08, ScreensEvery = 2, DodgeSeconds = 6;
    private readonly Overlay overlay;
    private readonly Caption caption;
    private readonly Face face = new(Environment.TickCount);
    private readonly Action<AvatarMessage> tell;
    private AvatarMessage look = new() { Kind = "look" };
    private Overlay.Screen? screen;
    private double nextFrame, nextCtrl, nextScreens, dodgeUntil;
    private int sound = -1;

    public Figure(Renderer renderer, Action<AvatarMessage> tell)
    {
        (this.tell, caption) = (tell, renderer.Caption);
        overlay = new(renderer) { OnMoved = Moved };
        Place();
    }
    public void Tell(AvatarMessage m) => tell(m);
    public void Dispose() => overlay.Dispose();

    public void Take(AvatarMessage m)
    {
        double now = Program.Now;
        switch (m.Kind)
        {
            case "look":
                look = m;
                (face.Visible, face.Stays, face.Calm, face.Opacity) = (m.Visible ?? true, m.Stays ?? false, m.Calm ?? false, (float)Math.Clamp(m.Opacity ?? 1, 0.2, 1));
                Place();
                break;
            case "mood": face.SetMood(m.Mood ?? AvatarMood.Waiting, now); caption.Text = m.Caption; break;
            case "mouth" when m.Shapes is { } shapes && shapes.Length % MouthShapes.Values == 0: sound = m.Sound ?? 0; face.Say(new(shapes), now + 0.06); break;
            case "clock" when m.Sound == sound && m.At is { } at: face.Heard(at, now); break;
            case "hush": sound = -1; face.Hush(); break;
            case "point" when m.X is { } x && m.Y is { } y: Point((int)x, (int)y, now); break;
        }
        nextFrame = Math.Min(nextFrame, now);
    }

    /// <summary>Something is clicked there: he looks at it, and when he stands in the way he goes to the other side for a moment.</summary>
    private void Point(int x, int y, double now)
    {
        if (screen is not { } s) return;
        var (left, top) = Corner(false);
        var (width, height) = overlay.Size;
        const int near = 40;
        if (x > left - near && x < left + width + near && y > top - near && y < top + height + near) { dodgeUntil = now + DodgeSeconds; Place(); }
        var (atX, atY) = Corner(now < dodgeUntil);
        double reach = Math.Max(1, (s.Right - s.Left) * 0.5);
        face.LookAt((float)((x - atX - width / 2.0) / reach), (float)((atY + height * 0.3 - y) / reach), now);
    }

    private void Place()
    {
        var all = Overlay.Screens();
        screen = all.FirstOrDefault(s => s.Name == look.Screen) ?? all.FirstOrDefault(s => s.IsMain) ?? all.FirstOrDefault();
        if (screen is null) return;
        int height = (int)Math.Round(Math.Clamp(look.Height ?? DefaultHeight, 120, 900) * screen.Scale);
        height = Math.Min(height, screen.Bottom - screen.Top);
        int width = (int)Math.Round(height * Aspect);
        placed = (width, height);
        var (x, y) = Corner(Program.Now < dodgeUntil);
        overlay.Place(x, y, width, height);
    }
    private (int Width, int Height) placed;

    /// <summary>The upper left corner of the window; aside: mirrored to the other half of the screen.</summary>
    private (int X, int Y) Corner(bool aside) => Corner(screen!, placed.Width, placed.Height, look.X, look.Y, aside);
    internal static (int X, int Y) Corner(Overlay.Screen s, int width, int height, double? x, double? y, bool aside)
    {
        double margin = Margin * s.Scale;
        double middleX = x is { } px ? s.Left + px * (s.Right - s.Left) : s.Right - margin - width / 2.0;
        double middleY = y is { } py ? s.Top + py * (s.Bottom - s.Top) : s.Bottom - height / 2.0;
        if (aside)
        {
            double mirrored = s.Left + s.Right - middleX;
            // In the middle of the screen the other half is the same place.
            middleX = Math.Abs(mirrored - middleX) > width ? mirrored : s.Left + margin + width / 2.0;
        }
        return ((int)Math.Round(Math.Clamp(middleX - width / 2.0, s.Left, Math.Max(s.Left, s.Right - width))), (int)Math.Round(Math.Clamp(middleY - height / 2.0, s.Top, Math.Max(s.Top, s.Bottom - height))));
    }

    private void Moved(int x, int y)
    {
        dodgeUntil = 0;
        var s = Overlay.Screens().FirstOrDefault(s => x >= s.Left && x < s.Right && y >= s.Top && y < s.Bottom) ?? screen;
        if (s is null) return;
        look = look with { Screen = s.Name, X = Math.Round((double)(x - s.Left) / (s.Right - s.Left), 4), Y = Math.Round((double)(y - s.Top) / (s.Bottom - s.Top), 4) };
        Place();
        Tell(new() { Kind = "moved", Screen = look.Screen, X = look.X, Y = look.Y });
    }

    /// <summary>Draws what is due. Returns how many milliseconds nothing has to be done; −1: until the next message.</summary>
    public int Step()
    {
        double now = Program.Now;
        int rate = face.FramesPerSecond(now);
        if (rate == 0) { overlay.Show(false); nextFrame = 0; return -1; }
        if (now >= nextCtrl) { overlay.WatchCtrl(); nextCtrl = now + CtrlEvery; }
        if (now >= nextScreens) { if (dodgeUntil != 0 && now >= dodgeUntil) dodgeUntil = 0; Place(); nextScreens = now + ScreensEvery; } // The taskbar or the screens may have changed.
        if (now >= nextFrame)
        {
            var (width, height) = overlay.Size;
            overlay.Draw(face.Step(now, width, height));
            overlay.Show(true);
            nextFrame = Math.Max(nextFrame + 1.0 / rate, now); // Without catching up.
        }
        return (int)Math.Ceiling(Math.Clamp(Math.Min(nextFrame, nextCtrl) - Program.Now, 0, 1) * 1000);
    }
}
