using System.Runtime.InteropServices;
using Windows.Win32.UI.Input.KeyboardAndMouse;
namespace Hyperglide.Platform;

/// <summary>Whether someone watches something, and a display that stays lit while Jarvis works for someone who isn't here.</summary>
public static partial class Presence
{
    /// <summary>A film, a game or a presentation fills the screen.</summary>
    public static bool IsFullScreen => SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4; // QUNS_BUSY, RUNNING_D3D_FULL_SCREEN, PRESENTATION_MODE

    /// <summary>Holds for the calling thread until taken back.</summary>
    public static void KeepDisplayOn(bool on) => _ = SetThreadExecutionState(0x80000000 | (on ? 3u : 0)); // CONTINUOUS, SYSTEM_REQUIRED, DISPLAY_REQUIRED

    /// <summary>Lights a display that has gone off, by moving the pointer nowhere. Marked as the agent's, so it doesn't pass for the user.</summary>
    public static unsafe void LightDisplay()
    {
        foreach (int by in new[] { 1, -1 })
        {
            INPUT i = default;
            i.type = INPUT_TYPE.INPUT_MOUSE;
            i.Anonymous.mi = new() { dx = by, dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE, dwExtraInfo = (nuint)SyntheticInput.EventTag };
            PInvoke.SendInput(new ReadOnlySpan<INPUT>(in i), sizeof(INPUT));
        }
    }

    [LibraryImport("shell32")] private static partial int SHQueryUserNotificationState(out int state);
    [LibraryImport("kernel32")] private static partial uint SetThreadExecutionState(uint flags);
}
