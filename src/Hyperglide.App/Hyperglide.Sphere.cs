using System.Diagnostics;
using System.Windows.Threading;
using Hyperglide.Avatar;
using Hyperglide.Bar;
using Hyperglide.Phone;
using Hyperglide.Platform;
namespace Hyperglide.App;

// Jarvis on the desktop: a sphere of light in a program of its own, besides the bar or as the interface itself with the panel beside him. It is told a state, how the voice swells and where something is
// clicked; never what was said, typed or seen.
internal sealed partial class Hyperglide
{
    private static readonly TimeSpan SphereLook = TimeSpan.FromMilliseconds(100);
    /// <summary>In looks of a tenth of a second.</summary>
    private const int ScreenEvery = 10, ProgramsEvery = 40;
    private readonly SphereProcess sphere = new(SphereProcess.Installed);
    private readonly SphereAbsence sphereAbsence = new();
    private readonly FullScreenWatch fullScreen = new();
    private DispatcherTimer? sphereTimer;
    private (AvatarMood Mood, string? Caption, bool Busy)? sphereShown;
    /// <summary>Where he said he is; null while he is away or was just put elsewhere: then the settings tell.</summary>
    private RectD? sphereAt;
    private bool sphereHasPanel, sphereTold;
    private int sphereLooks, soundNumber;
    private bool gameRuns, looksForGames, sphereMoves;
    private DateTimeOffset? taskFailedAt, taskDoneAt;

    private void WireSphere()
    {
        sphere.Received += m => ui.BeginInvoke(() =>
        {
            if (disposed) return;
            switch (m.Kind)
            {
                case "moved": SphereMoved(m); break;
                case "at" when m is { X: { } x, Y: { } y, Side: { } side } && sphere.IsRunning: sphereAt = new(x, y, side, side); DockPanel(); break;
                case "clicked" when IsAvatar: TogglePanel(); break;
            }
        });
        sphere.FailingChanged += () => ui.BeginInvoke(SphereFailing);
        panel.OnSphereDragged = PanelDragged;
        sphere.Failed += why => AppLog.Write("sphere: " + why);
        speaker.Heard += at => sphere.Send(new() { Kind = "clock", Sound = Volatile.Read(ref soundNumber), At = Math.Round(at, 3) });
        speaker.Hushed += () => sphere.Send(new() { Kind = "hush" });
        AgentPointer.WillMove += SpherePoint;
        barPreferences.Changed += SphereLooks;
        sphereTimer = new(DispatcherPriority.Background, ui) { Interval = SphereLook };
        sphereTimer.Tick += (_, _) => SphereTick();
        SphereSwitched();
    }

    private void SphereSounds(SoundShape shape) => sphere.Send(new() { Kind = "sound", Sound = Interlocked.Increment(ref soundNumber), Shape = shape.Steps });

    private bool IsAvatar => settings.Interface == InterfaceMode.Avatar;
    private bool SphereIsOn => IsAvatar || settings.ShowSphere;

    /// <summary>The panel belongs beside him, also while he is away for a game; along the top only while he can't be shown.</summary>
    private void DockPanel() => panel.DockTo(IsAvatar && !sphere.IsFailing
        ? sphereAt ?? SpherePlace.Now(settings.SphereSide, settings.SphereX, settings.SphereY, settings.SphereScreen) : null);

    /// <summary>He ended, hangs or can't start: the bar stands in at once, and is told once. When he is back, so is the panel beside him.</summary>
    private void SphereFailing()
    {
        if (disposed) return;
        bool failing = sphere.IsFailing;
        if (failing) sphereAt = null;
        DockPanel();
        if (failing && IsAvatar && !sphereTold) panel.ShowNotice(L10n.Tr("app.sphere.bar_instead"));
        sphereTold = failing;
    }

    /// <summary>The panel was dragged and he goes with it; written down once it is let go.</summary>
    private void PanelDragged(PointD middle, bool isOver)
    {
        if (SpherePlace.Share(SpherePlace.Screens(), middle.X, middle.Y) is not { } at) return;
        if (!isOver) { sphere.Send(SphereSettings() with { X = at.X, Y = at.Y, Screen = at.Screen }); return; }
        SphereMoved(new() { Kind = "moved", X = at.X, Y = at.Y, Screen = at.Screen });
        sphereAt = null;
        DockPanel();
    }

    private void SpherePlaced()
    {
        sphereAt = null;
        SphereLooks();
        DockPanel();
    }

    /// <summary>He was dragged. Told once, when all three are known: half a place would make him jump.</summary>
    private void SphereMoved(AvatarMessage m)
    {
        sphereMoves = true;
        try { (settings.SphereX, settings.SphereY, settings.SphereScreen) = (m.X, m.Y, m.Screen ?? ""); }
        finally { sphereMoves = false; }
        SphereLooks();
    }

    private void SphereSwitched()
    {
        speaker.Sounding -= SphereSounds; // The voice is measured only for a sphere.
        if (SphereIsOn) { speaker.Sounding += SphereSounds; sphere.TryAnew(); }
        SphereLooks();
        sphereTimer!.IsEnabled = SphereIsOn;
        sphereLooks = 0;
        sphereShown = null;
        if (SphereIsOn) SphereTick(); else { sphere.Want(false); sphereAt = null; }
        DockPanel();
    }

    private void SphereLooks() => sphere.Send(SphereSettings());
    private AvatarMessage SphereSettings() => new()
    {
        Kind = "look", Side = settings.SphereSide, Opacity = settings.SphereOpacity, Stays = settings.MicrophoneMuted || (IsAvatar ? settings.AvatarStays || sphereHasPanel : settings.SphereStays), Click = IsAvatar, Calm = !barPreferences.Animations, Visible = !isDark,
        X = settings.SphereX, Y = settings.SphereY, Screen = settings.SphereScreen.Length > 0 ? settings.SphereScreen : null,
    };

    private void SpherePoint(PointD point, double seconds) { if (SphereIsOn) sphere.Send(new() { Kind = "point", X = Math.Round(point.X), Y = Math.Round(point.Y) }); }

    private void SphereTick()
    {
        if (disposed) return;
        if (sphereLooks % ProgramsEvery == 0) LookForGames();
        if (sphereLooks++ % ScreenEvery == 0)
        {
            bool here = !sphereAbsence.Look(gameRuns || fullScreen.Look(), Environment.TickCount64 / 1000.0);
            sphere.Want(here);
            if (!here) sphereAt = null;
            DockPanel(); // The taskbar or the screens may have changed while he is away.
        }
        if (sphereHasPanel != panel.IsVisible) { sphereHasPanel = panel.IsVisible; SphereLooks(); }
        var phase = agent.Phase;
        double? Since(DateTimeOffset? at) => at is { } t ? (DateTimeOffset.Now - t).TotalSeconds : null;
        var mood = new SphereState
        {
            OnPhone = IsOnPhone || calls.Phase != CallPhase.Idle,
            Asking = panel.HasPendingConfirmation || phase.Kind == AgentPhaseKind.Confirming,
            Audible = speaker.IsAudible,
            Hearing = wake.IsTakingCommand || speech.IsMidUtterance,
            Listening = wake.IsConversing || speech.IsListening || manualVoiceStarting || ptt.IsListeningOrStarting,
            Working = phase.Kind == AgentPhaseKind.Acting || commands.IsBusy,
            Thinking = phase.Kind is AgentPhaseKind.Starting or AgentPhaseKind.Thinking,
            SinceFailed = Since(taskFailedAt), SinceDone = Since(taskDoneAt),
        }.Mood;
        bool busy = agent.Phase.IsBusy || commands.IsBusy;
        var caption = IsAvatar && sphereHasPanel && !sphere.IsFailing && mood != AvatarMood.Phone ? null : mood switch // The panel beside him says it.
        {
            AvatarMood.Asking => L10n.Tr("app.sphere.asking"), AvatarMood.Phone => L10n.Tr("app.sphere.phone"), AvatarMood.Failed => L10n.Tr("app.sphere.failed"), _ => null,
        };
        // He stays in sight with it: whoever talks to him has to see why he doesn't answer.
        if (settings.MicrophoneMuted && mood != AvatarMood.Phone) caption ??= L10n.Tr("app.sphere.muted");
        if (sphereShown == (mood, caption, busy)) return;
        sphereShown = (mood, caption, busy);
        sphere.Send(new() { Kind = "mood", Mood = mood, Caption = caption, Busy = busy });
    }

    /// <summary>The programs the user named. In the background, for the list of processes takes a while.</summary>
    private void LookForGames()
    {
        var names = SphereAbsence.Programs(settings.SphereAwayFrom);
        if (names.Count == 0) { gameRuns = false; return; }
        if (looksForGames) return;
        looksForGames = true;
        Task.Run(() => names.Any(name =>
        {
            var found = Process.GetProcessesByName(name);
            foreach (var p in found) p.Dispose();
            return found.Length > 0;
        })).ContinueWith(t => ui.BeginInvoke(() => { looksForGames = false; if (t.IsCompletedSuccessfully) gameRuns = t.Result; }), TaskScheduler.Default);
    }

    /// <summary>Before TaskOver, which forgets how the task ended.</summary>
    private void NoteSphereEnd(bool failed)
    {
        if (failed) (taskFailedAt, taskDoneAt) = (DateTimeOffset.Now, null);
        else if (taskBegan is not null && !taskStopped) (taskFailedAt, taskDoneAt) = (null, DateTimeOffset.Now);
    }

    private void CloseSphere()
    {
        sphereTimer?.Stop();
        AgentPointer.WillMove -= SpherePoint;
        barPreferences.Changed -= SphereLooks;
        sphere.Dispose();
    }
}
