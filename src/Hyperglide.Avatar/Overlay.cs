using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
namespace Hyperglide.Avatar;

/// <summary>His window: only its own light, over everything, without a place in the taskbar. Clicks go through it, it never takes the
/// keyboard, and pictures of the screen leave it out. With Ctrl held it can be dragged; where he has a panel beside him, his middle takes
/// clicks and can be dragged without it.</summary>
internal sealed unsafe partial class Overlay : IDisposable
{
    private const uint Popup = 0x80000000;
    private const int Topmost = 0x8, Transparent = 0x20, Tool = 0x80, Layered = 0x80000, NoActivate = 0x8000000, NoRedirection = 0x200000;
    private const uint ExcludedFromCapture = 0x11;
    public const string ClassName = "Hyperglide.Avatar";
    private static WindowProcedure? procedure; // Windows calls it for as long as the class lives.
    private readonly Renderer renderer;
    private readonly IDXGISwapChain1 chain;
    private readonly IDCompositionDevice composition;
    private readonly IDCompositionTarget target;
    private readonly IDCompositionVisual visual;
    private readonly nint window;
    private int width = 8, height = 8;
    private (int X, int Y)? grabbed;
    private Point pressedAt;
    private bool shown, isDragged, withCtrl;

    /// <summary>He was put somewhere else: the middle of the window on the screen.</summary>
    public Action<int, int>? OnMoved { get; set; }
    /// <summary>While he is being dragged.</summary>
    public Action? OnDragged { get; set; }
    public Action? OnClicked { get; set; }
    public Action? OnClosed { get; set; }
    public nint Handle => window;
    public bool IsDragged => isDragged;

    public Overlay(Renderer renderer)
    {
        this.renderer = renderer;
        procedure ??= (h, message, w, l) => current?.Handles(message, w, l) is { } result ? result : DefWindowProcW(h, message, w, l);
        current = this;
        fixed (char* name = ClassName)
        {
            var c = new WindowClass { Size = sizeof(WindowClass), Procedure = Marshal.GetFunctionPointerForDelegate(procedure), Instance = GetModuleHandleW(0), Name = name, Cursor = LoadCursorW(0, 32646) };
            RegisterClassExW(&c);
        }
        window = CreateWindowExW(Topmost | Transparent | Tool | Layered | NoActivate | NoRedirection, ClassName, "", Popup, 0, 0, width, height, 0, 0, GetModuleHandleW(0), 0);
        if (window == 0) throw new System.ComponentModel.Win32Exception();
        SetLayeredWindowAttributes(window, 0, 255, 2);
#if DEBUG
        if (Environment.GetEnvironmentVariable("HYPERGLIDE_AVATAR_IN_PICTURES") != "1") // To look at it while working on it.
#endif
        SetWindowDisplayAffinity(window, ExcludedFromCapture);

        using var dxgi = renderer.Device.QueryInterface<IDXGIDevice1>();
        dxgi.SetMaximumFrameLatency(1);
        using var adapter = dxgi.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();
        chain = factory.CreateSwapChainForComposition(renderer.Device, new SwapChainDescription1
        {
            Width = (uint)width, Height = (uint)height, Format = Format.B8G8R8A8_UNorm, SampleDescription = new(1, 0), BufferUsage = Usage.RenderTargetOutput, BufferCount = 2,
            Scaling = Scaling.Stretch, SwapEffect = SwapEffect.FlipSequential, AlphaMode = AlphaMode.Premultiplied,
        });
        composition = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgi);
        composition.CreateTargetForHwnd(window, true, out var made).CheckError();
        target = made!;
        visual = composition.CreateVisual();
        visual.SetContent(chain);
        target.SetRoot(visual);
        composition.Commit();
    }
    private static Overlay? current;

    public (int Width, int Height) Size => (width, height);

    /// <summary>In pixels of the screen.</summary>
    public void Place(int x, int y, int newWidth, int newHeight)
    {
        if (grabbed is not null) return;
        if ((newWidth, newHeight) != (width, height))
        {
            (width, height) = (newWidth, newHeight);
            chain.ResizeBuffers(0, (uint)width, (uint)height, Format.Unknown, SwapChainFlags.None).CheckError();
        }
        SetWindowPos(window, -1, x, y, width, height, 0x10 | 0x200);
    }

    public void Show(bool on)
    {
        if (on == shown) return;
        shown = on;
        ShowWindow(window, on ? 8 : 0); // Without taking the focus.
        if (on) SetWindowPos(window, -1, 0, 0, 0, 0, 0x10 | 0x1 | 0x2 | 0x200);
        else if (grabbed is not null) Release();
    }

    public void Draw(in OrbValues orb)
    {
        using (var picture = chain.GetBuffer<ID3D11Texture2D>(0)) renderer.Draw(picture, orb);
        chain.Present(0, PresentFlags.None).CheckError();
    }

    /// <summary>With Ctrl held and the pointer over him he can be taken hold of.</summary>
    /// <param name="mayGrab">Not while something is being clicked for the user: Ctrl may be part of it.</param>
    /// <param name="takesClicks">His middle can be clicked and dragged without Ctrl.</param>
    /// <returns>Whether a click there would be taken now.</returns>
    public bool WatchPointer(bool mayGrab, bool takesClicks)
    {
        if (!shown) return false;
        if (grabbed is not null) return takesClicks;
        GetCursorPos(out var at);
        GetWindowRect(window, out var r);
        bool inside = at.X >= r.Left && at.X < r.Right && at.Y >= r.Top && at.Y < r.Bottom;
        bool click = mayGrab && takesClicks && InMiddle(at.X - (r.Left + r.Right) / 2.0, at.Y - (r.Top + r.Bottom) / 2.0, width);
        bool free = click || mayGrab && inside && GetAsyncKeyState(0x11) < 0;
        int style = GetWindowLongW(window, -20), next = free ? style & ~Transparent : style | Transparent;
        if (next != style) SetWindowLongW(window, -20, next);
        return click;
    }

    internal static bool InMiddle(double x, double y, int side) => x * x + y * y <= Math.Pow(SpherePlace.Clickable * side, 2);

    private nint? Handles(uint message, nint w, nint l)
    {
        switch (message)
        {
            case 0x21: return 3; // WM_MOUSEACTIVATE: MA_NOACTIVATE.
            case 0x201: // Pressed.
                GetCursorPos(out var at);
                GetWindowRect(window, out var r);
                (grabbed, pressedAt, isDragged, withCtrl) = ((at.X - r.Left, at.Y - r.Top), at, false, GetAsyncKeyState(0x11) < 0);
                SetCapture(window);
                return 0;
            case 0x200 when grabbed is { } g: // Moved.
                GetCursorPos(out var to);
                if (!isDragged && Math.Abs(to.X - pressedAt.X) + Math.Abs(to.Y - pressedAt.Y) < 6) return 0;
                isDragged = true;
                SetWindowPos(window, 0, to.X - g.X, to.Y - g.Y, 0, 0, 0x10 | 0x1 | 0x4 | 0x200);
                OnDragged?.Invoke();
                return 0;
            case 0x202 or 0x215 when grabbed is not null: // Let go, or taken away.
                bool clicked = message == 0x202 && !isDragged && !withCtrl;
                Release();
                if (!clicked) return 0;
                AllowSetForegroundWindow(uint.MaxValue); // The click came here, but the keyboard is for Hyperglide's panel.
                OnClicked?.Invoke();
                return 0;
            case 0x10: OnClosed?.Invoke(); return 0;
        }
        return null;
    }
    private void Release()
    {
        grabbed = null;
        ReleaseCapture();
        if (!isDragged) return;
        isDragged = false;
        var r = Frame;
        OnMoved?.Invoke((int)r.MidX, (int)r.MidY);
    }
    /// <summary>The mouse, in pixels from his middle, y upwards.</summary>
    public (double X, double Y) Pointer { get { GetCursorPos(out var at); return FromMiddle(at.X, at.Y, Frame); } }
    /// <summary>From the middle of the pixel the mouse is on; any screen, any scale: all of it is in pixels of the desktop.</summary>
    internal static (double X, double Y) FromMiddle(int x, int y, RectD window) => (x + 0.5 - window.MidX, window.MidY - y - 0.5);
    /// <summary>Where the window is now.</summary>
    public RectD Frame { get { GetWindowRect(window, out var r); return new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top); } }

    public void Dispose()
    {
        current = null;
        visual.Dispose(); target.Dispose(); composition.Dispose(); chain.Dispose();
        DestroyWindow(window);
    }

    /// <summary>Handles what has come in and waits for more, or until the time is up. False when the program is to end.</summary>
    public static bool Pump(int milliseconds)
    {
        MsgWaitForMultipleObjectsEx(0, 0, milliseconds < 0 ? uint.MaxValue : (uint)milliseconds, 0x1CFF, 4);
        while (PeekMessageW(out var m, 0, 0, 0, 1) != 0)
        {
            if (m.Id == 0x12) return false;
            DispatchMessageW(in m);
        }
        return true;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint WindowProcedure(nint window, uint message, nint w, nint l);
    [StructLayout(LayoutKind.Sequential)] private struct WindowClass { public int Size, Style; public nint Procedure; public int ClassExtra, WindowExtra; public nint Instance, Icon, Cursor, Background; public char* Menu, Name; public nint SmallIcon; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public Point At; public uint Private; }
    [LibraryImport("kernel32")] private static partial nint GetModuleHandleW(nint name);
    [LibraryImport("user32")] private static partial ushort RegisterClassExW(WindowClass* c);
    [LibraryImport("user32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateWindowExW(int ex, string name, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint data);
    [LibraryImport("user32")] private static partial nint DefWindowProcW(nint h, uint m, nint w, nint l);
    [LibraryImport("user32")] private static partial int DestroyWindow(nint h);
    [LibraryImport("user32")] private static partial nint LoadCursorW(nint instance, nint name);
    [LibraryImport("user32")] private static partial int SetLayeredWindowAttributes(nint h, uint key, byte alpha, uint flags);
    [LibraryImport("user32")] private static partial int SetWindowDisplayAffinity(nint h, uint affinity);
    [LibraryImport("user32")] private static partial int SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);
    [LibraryImport("user32")] private static partial int ShowWindow(nint h, int how);
    [LibraryImport("user32")] private static partial int GetWindowLongW(nint h, int index);
    [LibraryImport("user32")] private static partial int SetWindowLongW(nint h, int index, int value);
    [LibraryImport("user32")] private static partial int GetCursorPos(out Point p);
    [LibraryImport("user32")] private static partial int GetWindowRect(nint h, out Rect r);
    [LibraryImport("user32")] private static partial short GetAsyncKeyState(int key);
    [LibraryImport("user32")] private static partial nint SetCapture(nint h);
    [LibraryImport("user32")] private static partial int ReleaseCapture();
    [LibraryImport("user32")] private static partial int AllowSetForegroundWindow(uint process);
    [LibraryImport("user32")] private static partial uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint milliseconds, uint wake, uint flags);
    [LibraryImport("user32")] private static partial int PeekMessageW(out Message m, nint h, uint min, uint max, uint remove);
    [LibraryImport("user32")] private static partial nint DispatchMessageW(in Message m);
}
