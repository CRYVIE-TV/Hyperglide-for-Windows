using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Hyperglide.Bar;

/// <summary>A bare Win32 window on the UI thread, for what WPF windows are too heavy for.</summary>
internal class NativeWindow : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WndClass { public uint Size, Style; public nint Proc; public int ClassExtra, WindowExtra; public nint Instance, Icon, Cursor, Background, Menu, Name, SmallIcon; }
    private delegate nint Proc(nint h, uint msg, nint w, nint l);
    [DllImport("user32.dll")] private static extern ushort RegisterClassExW(in WndClass c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(int ex, string cls, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint h, uint msg, nint w, nint l);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);

    private const string ClassName = "Hyperglide.Native";
    private static readonly Dictionary<nint, NativeWindow> All = [];
    private static readonly Proc Shared = Dispatch; // Kept alive: Windows holds the pointer.
    private static readonly bool Registered = Register();
    private static bool Register()
    {
        var c = new WndClass { Size = (uint)Marshal.SizeOf<WndClass>(), Proc = Marshal.GetFunctionPointerForDelegate(Shared), Instance = GetModuleHandleW(null), Name = Marshal.StringToHGlobalUni(ClassName) };
        return RegisterClassExW(c) != 0;
    }
    private static nint Dispatch(nint h, uint msg, nint w, nint l) =>
        All.TryGetValue(h, out var window) && window.Handler?.Invoke(msg, w, l) is { } result ? result : DefWindowProcW(h, msg, w, l);

    public nint Handle { get; private set; }
    /// <summary>Null = the default handling.</summary>
    public Func<uint, nint, nint, nint?>? Handler;

    public NativeWindow(string title, int exStyle)
    {
        if (!Registered) throw new InvalidOperationException("The window class could not be registered.");
        Handle = CreateWindowExW(exStyle, ClassName, title, 0x80000000, 0, 0, 0, 0, 0, 0, GetModuleHandleW(null), 0); // WS_POPUP
        if (Handle == 0) throw new System.ComponentModel.Win32Exception();
        All[Handle] = this;
    }
    public virtual void Dispose()
    {
        if (Handle == 0) return;
        All.Remove(Handle);
        DestroyWindow(Handle);
        Handle = 0;
    }
}

/// <summary>A small click-through picture above every app. Moving and fading it costs no redraw, which matters for the
/// badge that follows the pointer and the glow that breathes for minutes.</summary>
internal sealed class Sprite : NativeWindow
{
    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, XRes, YRes, Used, Important; }
    [StructLayout(LayoutKind.Sequential)] private struct Extent { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct Blend { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(nint h, nint screen, in Native.Pt at, in Extent size, nint source, in Native.Pt from, uint key, in Blend blend, uint flags);
    [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow")] private static extern bool UpdateAlpha(nint h, nint screen, nint at, nint size, nint source, nint from, uint key, in Blend blend, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint h, int how);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, in BitmapHeader header, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint o);

    public const int Styles = Native.WsExLayered | Native.WsExTransparent | Native.WsExToolWindow | Native.WsExNoActivate;
    private byte alpha = 255;
    public bool Shown { get; private set; }
    public Sprite(string title) : base(title, Styles | 8) { } // WS_EX_TOPMOST

    /// <summary>The picture, in device-independent units, at this scale; its corner lands on the physical point.</summary>
    public void Paint(Visual visual, Size size, double scale, PointD at)
    {
        int w = Math.Max(1, (int)Math.Ceiling(size.Width * scale)), h = Math.Max(1, (int)Math.Ceiling(size.Height * scale));
        var picture = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(visual);
        nint dc = CreateCompatibleDC(0);
        var header = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = w, Height = -h, Planes = 1, Bits = 32 };
        nint bitmap = CreateDIBSection(dc, header, 0, out nint bits, 0, 0);
        if (bitmap != 0)
        {
            picture.CopyPixels(new(0, 0, w, h), bits, w * h * 4, w * 4);
            nint old = SelectObject(dc, bitmap);
            UpdateLayeredWindow(Handle, 0, Pixel(at), new() { Width = w, Height = h }, dc, default, 0, With(alpha), 2);
            SelectObject(dc, old);
            DeleteObject(bitmap);
        }
        DeleteDC(dc);
    }
    public void MoveTo(PointD at) => Native.MoveTo(Handle, at.X, at.Y);
    public void SetOpacity(double o)
    {
        byte a = (byte)Math.Round(Math.Clamp(o, 0, 1) * 255);
        if (a == alpha) return;
        alpha = a;
        UpdateAlpha(Handle, 0, 0, 0, 0, 0, 0, With(a), 2);
    }
    private static Blend With(byte a) => new() { Alpha = a, Format = 1 };
    private static Native.Pt Pixel(PointD p) => new() { X = (int)Math.Round(p.X), Y = (int)Math.Round(p.Y) };

    public void Show() { if (!Shown) { Shown = true; ShowWindow(Handle, 8); } Native.Raise(Handle); } // SW_SHOWNA
    public void Hide() { if (Shown) { Shown = false; ShowWindow(Handle, 0); } }
}
