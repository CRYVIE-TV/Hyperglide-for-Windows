using System.Diagnostics;
using System.Windows.Threading;
using Hyperglide.Avatar;
using Hyperglide.Bar;
using Hyperglide.Phone;
using Hyperglide.Platform;
namespace Hyperglide.App;

// Jarvis on the desktop: a sphere of light in a program of its own. It is told a state, how the voice swells and where something is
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
    private (AvatarMood Mood, string? Caption)? sphereShown;
    private int sphereLooks, soundNumber;
    private bool gameRuns, looksForGames, sphereMoves;
    private DateTimeOffset? taskFailedAt, taskDoneAt;

    private void WireSphere()
    {
        sphere.Received += m => { if (m.Kind == "moved") ui.BeginInvoke(() => SphereMoved(m)); };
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
        if (settings.ShowSphere) { speaker.Sounding += SphereSounds; sphere.TryAnew(); }
        SphereLooks();
        sphereTimer!.IsEnabled = settings.ShowSphere;
        sphereLooks = 0;
        sphereShown = null;
        if (settings.ShowSphere) SphereTick(); else sphere.Want(false);
    }

    private void SphereLooks() => sphere.Send(new()
    {
        Kind = "look", Side = settings.SphereSide, Opacity = settings.SphereOpacity, Stays = settings.SphereStays, Calm = !barPreferences.Animations, Visible = !isDark,
        X = settings.SphereX, Y = settings.SphereY, Screen = settings.SphereScreen.Length > 0 ? settings.SphereScreen : null,
    });

    private void SpherePoint(PointD point, double seconds) { if (settings.ShowSphere) sphere.Send(new() { Kind = "point", X = Math.Round(point.X), Y = Math.Round(point.Y) }); }

    private void SphereTick()
    {
        if (disposed) return;
        if (sphereLooks % ProgramsEvery == 0) LookForGames();
        if (sphereLooks++ % ScreenEvery == 0) sphere.Want(!sphereAbsence.Look(gameRuns || fullScreen.Look(), Environment.TickCount64 / 1000.0));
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
        var caption = mood switch
        {
            AvatarMood.Asking => L10n.Tr("app.sphere.asking"), AvatarMood.Phone => L10n.Tr("app.sphere.phone"), AvatarMood.Failed => L10n.Tr("app.sphere.failed"), _ => null,
        };
        if (sphereShown == (mood, caption)) return;
        sphereShown = (mood, caption);
        sphere.Send(new() { Kind = "mood", Mood = mood, Caption = caption });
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
