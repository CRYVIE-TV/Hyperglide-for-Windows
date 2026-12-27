using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
namespace Hyperglide.Bar;

internal static class Startup
{
#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Register() => L10n.Register(typeof(Startup).Assembly);
#pragma warning restore CA2255
}

/// <summary>Where the bar sits along the top of the work area. It grows away from its anchor, always downward.
/// Everything is in physical pixels; <c>scale</c> is the monitor's DPI scale.</summary>
public static class BarAnchors
{
    public const double TopInset = 8, SideInset = 12;

    public static RectD Frame(this BarAnchor anchor, SizeD size, RectD visible, double scale = 1)
    {
        double x = anchor switch
        {
            BarAnchor.Leading => visible.MinX + SideInset * scale,
            BarAnchor.Trailing => visible.MaxX - SideInset * scale - size.Width,
            _ => Math.Round(visible.MidX - size.Width / 2),
        };
        return new(x, visible.MinY + TopInset * scale, size.Width, size.Height);
    }

    /// <summary>The anchor for a bar dropped with its center at midX: whichever third holds it.</summary>
    public static BarAnchor Nearest(double midX, RectD visible)
    {
        if (visible.Width <= 0) return BarAnchor.Center;
        double third = visible.Width / 3;
        return midX < visible.MinX + third ? BarAnchor.Leading : midX >= visible.MaxX - third ? BarAnchor.Trailing : BarAnchor.Center;
    }
}

public enum BarSurface { Resting, Typing, Listening, Transcribing, Working, Steering, Confirming, Error, Finished, Conversation, Clip }

public readonly record struct SurfaceInputs(bool Confirming = false, bool Listening = false, bool Settling = false, bool Busy = false,
    bool PanelIsKey = false, bool HasInput = false, bool NewestIsError = false, bool ErrorDismissed = false, int MessageCount = 0,
    bool HasOutcome = false, bool Clip = false, bool HasStandaloneReply = false);

public static class BarSurfaces
{
    public const double RestingWidth = 220, ExpandedWidth = 520, HybridWidth = 474, CompactTaskWidth = 288;
    public static double Width(this BarSurface s) => s == BarSurface.Resting ? RestingWidth : ExpandedWidth;

    /// <summary>What the bar shows, with a fixed precedence.</summary>
    public static BarSurface Resolve(SurfaceInputs s)
    {
        if (s.Confirming) return BarSurface.Confirming;
        if (s.Listening) return s.Busy ? BarSurface.Steering : BarSurface.Listening;
        if (s.Clip) return BarSurface.Clip;
        if (s.Settling) return BarSurface.Transcribing;
        if (s.Busy) return s.PanelIsKey || s.HasInput ? BarSurface.Steering : BarSurface.Working;
        if (s.NewestIsError && !s.ErrorDismissed) return BarSurface.Error;
        if (s.PanelIsKey) return s.MessageCount > 1 || s.HasStandaloneReply ? BarSurface.Conversation : BarSurface.Typing;
        if (s.HasOutcome) return BarSurface.Finished;
        return s.HasInput ? BarSurface.Typing : BarSurface.Resting;
    }
}

/// <summary>How a task that ended without an error ended. Described and Local are not tasks: an Astra clip's
/// description and a local command's answer.</summary>
public enum BarOutcome { Done, Stopped, Described, Local }

public enum ClipStage { Preparing, Recording, Analyzing }
/// <summary>The Astra clip row: what is happening and how it ends. StartedAt is on the bar's clock (seconds since boot).</summary>
public sealed record BarClipStatus(ClipStage Stage, string Title, string Detail, double? StartedAt = null)
{
    /// <summary>The screen and the sound are being taken (hiding the bar then cancels the clip).</summary>
    public bool IsCapturing => Stage != ClipStage.Analyzing;
}

/// <summary>The effects of one Escape press.</summary>
public readonly record struct EscapeResult(bool DeclineConfirmation = false, bool StopTask = false, bool ArmStop = false,
    bool ConsumedByStop = false, bool ClearInput = false, bool DismissError = false, bool Hide = false);

/// <summary>Two Escape presses within a second stop a busy task; the first one arms it.</summary>
public sealed class EscapeArming
{
    public const double Window = 1;
    private double? armedAt;

    /// <summary>True when this press completes a double press.</summary>
    public bool Press(double now)
    {
        if (IsArmed(now)) { armedAt = null; return true; }
        armedAt = now;
        return false;
    }
    public bool IsArmed(double now) => armedAt is { } at && now - at < Window && now >= at;
    public void Reset() => armedAt = null;

    /// <summary>In order: decline a confirmation; while busy stop on the second press (the first arms it and still
    /// clears the field or dismisses an error); otherwise clear, dismiss, or hide. A press still armed after the task
    /// ended is the second half of the double press that stopped it: consumed, so stopping never also hides the bar.</summary>
    public EscapeResult HandlePress(double now, bool confirming, bool busy, bool hasInput, bool showsError)
    {
        if (confirming) return new(DeclineConfirmation: true);
        bool arm = false;
        if (busy)
        {
            if (Press(now)) return new(StopTask: true);
            arm = true;
        }
        else if (IsArmed(now)) { Reset(); return new(ConsumedByStop: true); }
        return hasInput ? new(ArmStop: arm, ClearInput: true)
            : showsError ? new(ArmStop: arm, DismissError: true)
            : new(ArmStop: arm, Hide: !busy);
    }
}

public static class BarTiming
{
    public const double HeadlineMinInterval = 0.25, HoverDwell = 0.15, HoverSuppression = 0.6, ShrinkDelay = 0.36,
        SettleTimeout = 3, NewThreadNotice = 2.5, MemoryNote = 12, CollapseTick = 0.25;

    /// <summary>How long Finished stays: at least 8 s, about 3.5 words a second, at most 30 s.</summary>
    public static double CollapseDelay(int words) => Math.Min(30, Math.Max(8, words / 3.5));
    public static int WordCount(string? text) => text?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length ?? 0;
    public static string ElapsedText(double seconds)
    {
        int total = Math.Max(0, (int)seconds);
        return $"{total / 60}:{total % 60:00}";
    }
}

public static class BarLayout
{
    /// <summary>Grow at once (the union when either side grows), shrink once the content animation has settled.</summary>
    public static (SizeD Immediate, bool NeedsDeferred) Plan(SizeD current, SizeD target)
    {
        bool grows = target.Width > current.Width + 0.5 || target.Height > current.Height + 0.5;
        var now = grows ? new SizeD(Math.Max(current.Width, target.Width), Math.Max(current.Height, target.Height)) : current;
        return (now, Math.Abs(now.Width - target.Width) > 0.5 || Math.Abs(now.Height - target.Height) > 0.5);
    }
}

/// <summary>13 bars mirrored around the center one.</summary>
public static class BarWaveform
{
    public const int BarCount = 13, Center = 6, HistoryLength = 7;
    public static double[] Heights(IReadOnlyList<double> history)
    {
        var h = new double[BarCount];
        for (int i = 0; i < BarCount; i++)
        {
            int distance = Math.Abs(i - Center);
            double sample = distance < history.Count ? history[distance] : 0, d = (double)distance / Center;
            h[i] = 4 + 16 * Math.Min(1, Math.Max(0, sample) * (1 - 0.5 * d * d));
        }
        return h;
    }
}

/// <summary>The compact push-to-talk waveform: 21 bars sampling the recent level outward from the peak.</summary>
public static class VoicePillShape
{
    public static readonly SizeD Size = new(148, 54);
    private static readonly double[] Intensity =
        [0.08, 0.17, 0.28, 0.42, 0.25, 0.34, 0.57, 0.36, 0.71, 1, 0.70, 0.39, 0.28, 0.44, 0.30, 0.52, 0.63, 0.36, 0.24, 0.13, 0.05];

    public static double[] Heights(IReadOnlyList<double> history) => [.. Intensity.Select((gain, i) =>
    {
        int sample = Math.Abs(i - 9) / 2;
        return sample < history.Count && double.IsFinite(history[sample]) ? 2.5 + 32 * gain * Math.Sqrt(Math.Clamp(history[sample], 0, 1)) : 2.5;
    })];
}

/// <summary>Microphone level for the waveforms, apart from the model so ~20 Hz updates only redraw them.</summary>
public sealed class VoiceMeter
{
    private double[] history = new double[BarWaveform.HistoryLength];
    public double Level { get; private set; }
    /// <summary>Smoothed levels, newest first.</summary>
    public IReadOnlyList<double> History => history;
    public event Action? Changed;

    public void Update(float raw)
    {
        double clamped = float.IsFinite(raw) ? Math.Clamp(raw, 0, 1) : 0;
        double next = clamped > Level ? clamped : Level * 0.55 + clamped * 0.45; // Rise fast, fall a little slower.
        if (Math.Abs(next - Level) > 0.01 || next == 0) Level = next;
        history = [next, .. history[..^1]];
        Changed?.Invoke();
    }
    public void Reset()
    {
        Level = 0;
        history = new double[BarWaveform.HistoryLength];
        Changed?.Invoke();
    }
}

/// <summary>The meter reports about 20 levels a second; this glides between them so the drawing moves with every frame.</summary>
public sealed class LevelGlide
{
    private readonly double[] shown = new double[BarWaveform.HistoryLength];
    private double last = double.NegativeInfinity;
    public IReadOnlyList<double> At(IReadOnlyList<double> levels, double now)
    {
        double part = 1 - Math.Exp(-Math.Max(0, now - last) / 0.04);
        last = now;
        for (int i = 0; i < shown.Length; i++) shown[i] += ((i < levels.Count && double.IsFinite(levels[i]) ? levels[i] : 0) - shown[i]) * part;
        return shown;
    }
}

public enum InputKind { Click, Space, ReaderSpace, ReturnKey, OtherKey, Other }

/// <summary>The key or click that pressed something. Timestamp is on the bar's clock.</summary>
public readonly record struct InputStamp(InputKind Kind, double Timestamp, bool IsRepeat = false, bool IsSynthetic = false);

/// <summary>What may answer an action confirmation: only the person's own fresh input on the current card, after it has been
/// up long enough to read and before it expires. Buttons: a click, Space, or a screen reader's press (which has no input
/// of its own). Enter only through AdmitsReturn. Never a repeat, Hyperglide's own input or a stale event. In doubt: no.</summary>
public static class ConfirmationInput
{
    public static bool IsExpired(double shownAt, double now, double timeout) => now - shownAt >= timeout;

    public static bool AdmitsButton(InputStamp? input, double shownAt, double now, bool screenReader, double minimumAge, double timeout)
    {
        if (now < shownAt || now - shownAt < minimumAge || IsExpired(shownAt, now, timeout)) return false;
        if (input is not { } i) return screenReader;
        if (i.IsSynthetic || i.IsRepeat) return false;
        double age = now - i.Timestamp;
        if (age < 0) return false;
        bool pressedNow = age <= minimumAge && i.Timestamp >= shownAt + minimumAge;
        return i.Kind switch
        {
            InputKind.ReaderSpace => screenReader && pressedNow,
            InputKind.Other => screenReader,
            // With a screen reader an older click is only the last thing seen, unless it came in around the card's arrival.
            InputKind.Click or InputKind.Space => pressedNow || (screenReader && age > minimumAge && i.Timestamp < shownAt - minimumAge),
            _ => false,
        };
    }

    public static bool AdmitsReturn(InputStamp? input, double shownAt, double now, double minimumAge, double timeout) =>
        now >= shownAt && now - shownAt >= minimumAge && !IsExpired(shownAt, now, timeout)
        && input is { Kind: InputKind.ReturnKey, IsSynthetic: false, IsRepeat: false } i
        && now - i.Timestamp is var age && age >= 0 && age <= minimumAge && i.Timestamp >= shownAt + minimumAge;
}

/// <summary>The composer's toolbar and the model pill's text.</summary>
public static class BarComposer
{
    public static bool ShowsToolbar(BarSurface surface, bool panelIsKey, bool listening, bool busy) => !listening && !busy && surface switch
    {
        BarSurface.Typing or BarSurface.Conversation => true,
        BarSurface.Error => panelIsKey,
        _ => false,
    };

    /// <summary>The model's own name without a trailing "-free" / ":free".</summary>
    public static string ModelLabel(string name)
    {
        foreach (var suffix in (string[])["-free", ":free"])
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return name[..^suffix.Length];
        return name;
    }
}

/// <summary>Plain and command-like runs: anything in backticks plus a few known Claude Code commands.</summary>
public static partial class CommandText
{
    [GeneratedRegex(@"\bclaude (?:auth (?:login|logout|status)|login|logout|update|doctor|setup-token)\b|\bnpm (?:install|i) -g @anthropic-ai/claude-code\b")]
    private static partial Regex Known();

    public static IReadOnlyList<(string Text, bool Code)> Runs(string text)
    {
        var runs = new List<(string, bool)>();
        var parts = text.Split('`');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            if (i % 2 == 1) { runs.Add((parts[i], true)); continue; }
            int cursor = 0;
            foreach (Match m in Known().Matches(parts[i]))
            {
                if (m.Index > cursor) runs.Add((parts[i][cursor..m.Index], false));
                runs.Add((m.Value, true));
                cursor = m.Index + m.Length;
            }
            if (cursor < parts[i].Length) runs.Add((parts[i][cursor..], false));
        }
        return runs;
    }
}

public interface IBarClock
{
    /// <summary>Seconds since boot, the clock of Windows input messages.</summary>
    double Now { get; }
    IDisposable After(double seconds, Action action);
}

public sealed class SystemBarClock : IBarClock
{
    public static readonly SystemBarClock Shared = new();
    public double Now => Environment.TickCount64 / 1000.0;
    public IDisposable After(double seconds, Action action)
    {
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
        return new Stopper(timer);
    }
    private sealed class Stopper(System.Windows.Threading.DispatcherTimer timer) : IDisposable { public void Dispose() => timer.Stop(); }
}
