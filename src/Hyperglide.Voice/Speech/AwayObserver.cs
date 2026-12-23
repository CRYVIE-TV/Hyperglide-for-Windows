using System.Runtime.InteropServices;
using Microsoft.Win32;
namespace Hyperglide.Voice;

/// <summary>Tells that nobody can see the screen any more; may do so on any thread.</summary>
internal interface IAwaySource : IDisposable
{
    event Action? Left;
    /// <summary>Unlocked, awake and with the display on again.</summary>
    event Action? Returned;
}

/// <summary>Reports, on the UI thread, that the PC goes to sleep, the display turns off, the session locks or another user's
/// comes to the front, and when all of that is over.</summary>
public sealed class AwayObserver : IDisposable
{
    private readonly IAwaySource source;
    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    private bool stopped;
    public event Action? Away, Returned;

    public AwayObserver() : this(new WindowsAwaySource()) { }
    internal AwayObserver(IAwaySource source)
    {
        this.source = source;
        source.Left += Report;
        source.Returned += ReportReturn;
    }

    private void Report() => OnUi(() => Away?.Invoke());
    private void ReportReturn() => OnUi(() => Returned?.Invoke());
    private void OnUi(Action raise)
    {
        if (context is null || context == SynchronizationContext.Current) Raise();
        else context.Post(_ => Raise(), null);
        void Raise() { if (!stopped) raise(); }
    }

    public void Dispose()
    {
        stopped = true;
        source.Left -= Report;
        source.Returned -= ReportReturn;
        source.Dispose();
    }
}

[Flags] internal enum AwayReason { None = 0, Display = 1, Session = 2, Sleep = 4 }

/// <summary>Several reasons can hold at once: the display lights up on the lock screen, but nobody is back yet.</summary>
internal sealed class AwayState
{
    private readonly Lock gate = new();
    private AwayReason reasons;
    /// <summary>True when the last reason just ended.</summary>
    public bool Note(AwayReason reason, bool away)
    {
        lock (gate)
        {
            var before = reasons;
            reasons = away ? reasons | reason : reasons & ~reason;
            return before != AwayReason.None && reasons == AwayReason.None;
        }
    }
}

internal sealed class WindowsAwaySource : IAwaySource
{
    private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint PowerCallback(nint context, uint type, nint setting);

    private readonly PowerCallback callback; // Kept: Windows calls it.
    private readonly nint handle;
    private readonly AwayState state = new();
    public event Action? Left, Returned;

    public WindowsAwaySource()
    {
        SystemEvents.SessionSwitch += SessionSwitched;
        SystemEvents.PowerModeChanged += PowerModeChanged;
        callback = (_, _, setting) =>
        {
            // POWERBROADCAST_SETTING: a GUID, the length, then the state (0 off, 1 on, 2 dimmed).
            if (setting != 0 && Marshal.ReadInt32(setting, 16) >= 4) Note(AwayReason.Display, IsDisplayOff(Marshal.ReadInt32(setting, 16), Marshal.ReadInt32(setting, 20)));
            return 0;
        };
        const uint callbackFlag = 2;
        _ = Native.PowerSettingRegisterNotification(ConsoleDisplayState, callbackFlag, new Native.NotifyParameters { Callback = Marshal.GetFunctionPointerForDelegate(callback) }, out handle);
    }

    internal static bool IsDisplayOff(int length, int state) => length >= 4 && state == 0;
    internal static bool Leaves(SessionSwitchReason reason) =>
        reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.SessionLogoff;

    private void SessionSwitched(object? sender, SessionSwitchEventArgs e)
    {
        if (Leaves(e.Reason)) Note(AwayReason.Session, true);
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect or SessionSwitchReason.SessionLogon) Note(AwayReason.Session, false);
    }
    private void PowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) Note(AwayReason.Sleep, true);
        else if (e.Mode == PowerModes.Resume) Note(AwayReason.Sleep, false);
    }
    private void Note(AwayReason reason, bool away)
    {
        bool returned = state.Note(reason, away);
        if (away) Left?.Invoke(); else if (returned) Returned?.Invoke();
    }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= SessionSwitched;
        SystemEvents.PowerModeChanged -= PowerModeChanged;
        if (handle != 0) _ = Native.PowerSettingUnregisterNotification(handle);
        GC.KeepAlive(callback);
    }
}
