using System.Runtime.InteropServices;
namespace Hyperglide.Voice;

internal static partial class Native
{
    [LibraryImport("kernel32", EntryPoint = "GetShortPathNameW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint GetShortPathName(string path, [Out] char[] buffer, uint size);

    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }
    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetCursorPos(out Point point);
    /// <summary>flags 1: the primary monitor, 2: the nearest one.</summary>
    [LibraryImport("user32")]
    public static partial nint MonitorFromPoint(Point point, uint flags);

    public const uint ExcludeFromCapture = 0x11;
    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowDisplayAffinity(nint window, uint affinity);
    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowDisplayAffinity(nint window, out uint affinity);
    [LibraryImport("user32")]
    public static partial uint GetWindowThreadProcessId(nint window, out uint process);
    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindowVisible(nint window);
    [LibraryImport("user32", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FindWindowEx(nint parent, nint after, string? className, string? title);

    [LibraryImport("d3d11")]
    public static partial int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, nint levels, uint levelCount, uint sdk, out nint device, nint level, nint context);
    [LibraryImport("d3d11")]
    public static partial int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    [StructLayout(LayoutKind.Sequential)]
    public struct NotifyParameters { public nint Callback, Context; }
    [LibraryImport("powrprof")]
    public static partial uint PowerSettingRegisterNotification(in Guid setting, uint flags, in NotifyParameters recipient, out nint handle);
    [LibraryImport("powrprof")]
    public static partial uint PowerSettingUnregisterNotification(nint handle);
}
