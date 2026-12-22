using System.Runtime.InteropServices;
using Microsoft.Win32;
namespace Hyperglide.Voice;

/// <summary>Tells that nobody can see the screen any more; may do so on any thread.</summary>
internal interface IAwaySource : IDisposable { event Action? Left; }

/// <summary>Reports, on the UI thread, that the PC goes to sleep, the display turns off, the session locks or another user's
/// comes to the front. Coming back is not reported.</summary>
public sealed class AwayObserver : IDisposable
{
    private readonly IAwaySource source;
    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    private bool stopped;
    public event Action? Away;

    public AwayObserver() : this(new WindowsAwaySource()) { }
    internal AwayObserver(IAwaySource source)
    {
        this.source = source;
        source.Left += Report;
    }

    private void Report()
    {
        if (context is null || context == SynchronizationContext.Current) Raise();
        else context.Post(_ => Raise(), null);
        void Raise() { if (!stopped) Away?.Invoke(); }
    }

    public void Dispose()
    {
        stopped = true;
        source.Left -= Report;
        source.Dispose();
    }
}

internal sealed class WindowsAwaySource : IAwaySource
{
    private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint PowerCallback(nint context, uint type, nint setting);

    private readonly PowerCallback callback; // Kept: Windows calls it.
    private readonly nint handle;
    public event Action? Left;

    public WindowsAwaySource()
    {
        SystemEvents.SessionSwitch += SessionSwitched;
        SystemEvents.PowerModeChanged += PowerModeChanged;
        callback = (_, _, setting) =>
        {
            // POWERBROADCAST_SETTING: a GUID, the length, then the state (0 off, 1 on, 2 dimmed).
            if (setting != 0 && IsDisplayOff(Marshal.ReadInt32(setting, 16), Marshal.ReadInt32(setting, 20))) Left?.Invoke();
            return 0;
        };
        const uint callbackFlag = 2;
        _ = Native.PowerSettingRegisterNotification(ConsoleDisplayState, callbackFlag, new Native.NotifyParameters { Callback = Marshal.GetFunctionPointerForDelegate(callback) }, out handle);
    }

    internal static bool IsDisplayOff(int length, int state) => length >= 4 && state == 0;
    internal static bool Leaves(SessionSwitchReason reason) =>
        reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.SessionLogoff;

    private void SessionSwitched(object? sender, SessionSwitchEventArgs e) { if (Leaves(e.Reason)) Left?.Invoke(); }
    private void PowerModeChanged(object? sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Suspend) Left?.Invoke(); }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= SessionSwitched;
        SystemEvents.PowerModeChanged -= PowerModeChanged;
        if (handle != 0) _ = Native.PowerSettingUnregisterNotification(handle);
        GC.KeepAlive(callback);
    }
}
