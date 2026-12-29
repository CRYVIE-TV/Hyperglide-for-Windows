using ApiInformation = Windows.Foundation.Metadata.ApiInformation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Graphics.Gdi;
using WinRT;
namespace Hyperglide.Platform;

internal interface IScreenCapture
{
    /// <summary>The rectangle `crop` of the display canvas's picture (the whole when null), as JPEG. Null when nothing can be captured.</summary>
    Task<byte[]?> CaptureAsync(Display display, Canvas displayCanvas, RectD? crop);
    Task<byte[]?> StillAsync(Display display, RectD? area, bool png);
    /// <summary>The part of the screen as it is, uncompressed. Null when nothing can be captured.</summary>
    Task<Picture?> PictureAsync(Display display, RectD area) => Task.FromResult<Picture?>(null);
    void Warm(Display display);
    void Stop();
}

/// <summary>Frames of a monitor through Windows.Graphics.Capture. The session of the last used monitor stays open while a task
/// runs, so a picture needs no start-up; it closes by itself when unused. GDI is the fallback.</summary>
internal sealed class ScreenCapture : IScreenCapture, IDisposable
{
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(120), RestartBackoff = TimeSpan.FromSeconds(3);

    private readonly WorkerThread worker = new("Hyperglide capture");
    private readonly Timer idle;
    private Graphics? graphics;
    private Session? session;
    private DateTime failedAt;
    private int generation;
    public bool LastUsedFallback { get; private set; }
    internal bool OnlyFallback { get; init; }

    public ScreenCapture() => idle = new(_ => Stop());

    public void Warm(Display display)
    {
        int current = Volatile.Read(ref generation);
        _ = worker.Run(() => { if (current == Volatile.Read(ref generation)) Open(display); });
        KeepAlive();
    }

    public void Stop()
    {
        Interlocked.Increment(ref generation);
        idle.Change(Timeout.Infinite, Timeout.Infinite);
        _ = worker.Run(Close);
    }

    public Task<byte[]?> CaptureAsync(Display display, Canvas displayCanvas, RectD? crop)
    {
        KeepAlive();
        return worker.Run(() =>
        {
            var pixels = crop ?? new(0, 0, displayCanvas.Size.Width, displayCanvas.Size.Height);
            if (!new RectD(0, 0, displayCanvas.Size.Width, displayCanvas.Size.Height).Contains(pixels) || pixels.IsEmpty) return null;
            double scale = displayCanvas.Scale;
            var area = new RectD(pixels.X / scale, pixels.Y / scale, pixels.Width / scale, pixels.Height / scale);
            return Grab(display, area, (int)pixels.Width, (int)pixels.Height)?.Encode();
        });
    }

    public Task<byte[]?> StillAsync(Display display, RectD? area, bool png)
    {
        bool keep = session is not null;
        return worker.Run(() =>
        {
            var visible = (area ?? display.Frame).Intersection(display.Frame);
            if (visible.IsEmpty) return null;
            var local = new RectD(visible.X - display.Frame.X, visible.Y - display.Frame.Y, visible.Width, visible.Height);
            try { return Grab(display, local, (int)visible.Width, (int)visible.Height)?.Encode(png); }
            finally { if (!keep) Close(); }
        });
    }

    public Task<Picture?> PictureAsync(Display display, RectD area)
    {
        KeepAlive();
        return worker.Run(() => area.Width < 1 || area.Height < 1 || !display.Frame.Contains(area) ? null
            : Grab(display, new(area.X - display.Frame.X, area.Y - display.Frame.Y, area.Width, area.Height), (int)area.Width, (int)area.Height));
    }

    private void KeepAlive() => idle.Change(IdleTimeout, Timeout.InfiniteTimeSpan);

    private Picture? Grab(Display display, RectD area, int width, int height)
    {
        LastUsedFallback = false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var open = Open(display);
            if (open is null) break;
            try
            {
                // A finished action may be one composition away from the screen, and its frame one more from us.
                if (!open.IsNew) { PInvoke.DwmFlush(); PInvoke.DwmFlush(); }
                open.IsNew = false;
                if (open.Read(area, width, height, FirstFrameTimeout) is { } picture) return picture;
            }
            catch (Exception e) when (IsGraphicsFailure(e)) { graphics?.Dispose(); graphics = null; }
            Close();
        }
        failedAt = DateTime.UtcNow;
        LastUsedFallback = true;
        return Gdi(display, area, width, height);
    }

    private Session? Open(Display display)
    {
        if (session is { } s && s.Display.Handle == display.Handle && s.Display.Frame == display.Frame && !s.Closed && s.Color == DisplayColor.Of(display.DeviceName)) return s;
        Close();
        if (DateTime.UtcNow - failedAt < RestartBackoff || OnlyFallback || !GraphicsCaptureSession.IsSupported()) return null;
        try { return session = new(graphics ??= new(), display); }
        catch (Exception e) when (IsGraphicsFailure(e))
        {
            graphics?.Dispose();
            graphics = null;
            failedAt = DateTime.UtcNow;
            return null;
        }
    }
    private void Close() { session?.Dispose(); session = null; }
    private static bool IsGraphicsFailure(Exception e) => e is COMException or InvalidCastException or UnauthorizedAccessException or ObjectDisposedException or ArgumentException or InvalidOperationException;

    public void Dispose()
    {
        idle.Dispose();
        worker.Run(() => { Close(); graphics?.Dispose(); graphics = null; });
        worker.Dispose();
    }

    private static unsafe Picture? Gdi(Display display, RectD area, int width, int height)
    {
        int w = (int)display.Frame.Width, h = (int)display.Frame.Height;
        var screen = PInvoke.GetDC(default);
        if (screen.IsNull) return null;
        var memory = PInvoke.CreateCompatibleDC(screen);
        BITMAPINFO info = default;
        info.bmiHeader = new() { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        void* bits;
        var bitmap = PInvoke.CreateDIBSection(screen, &info, DIB_USAGE.DIB_RGB_COLORS, &bits, default, 0);
        try
        {
            if (bitmap.IsNull) return null;
            var previous = PInvoke.SelectObject(memory, (HGDIOBJ)bitmap.Value);
            bool copied = PInvoke.BitBlt(memory, 0, 0, w, h, screen, (int)display.Frame.X, (int)display.Frame.Y, ROP_CODE.SRCCOPY | ROP_CODE.CAPTUREBLT);
            PInvoke.SelectObject(memory, previous);
            return copied ? Picture.Scale((byte*)bits, w * 4, w, h, area, width, height) : null;
        }
        finally
        {
            if (!bitmap.IsNull) PInvoke.DeleteObject((HGDIOBJ)bitmap.Value);
            PInvoke.DeleteDC(memory);
            _ = PInvoke.ReleaseDC(default, screen);
        }
    }

    private sealed class Graphics : IDisposable
    {
        public ID3D11Device Device { get; }
        public ID3D11DeviceContext Context { get; }
        public IDirect3DDevice WinRt { get; }

        public unsafe Graphics()
        {
            HRESULT Create(D3D_DRIVER_TYPE type, out ID3D11Device device, out ID3D11DeviceContext context) =>
                PInvoke.D3D11CreateDevice(null, type, default, D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0, PInvoke.D3D11_SDK_VERSION, out device, null, out context);
            if (Create(D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, out var d, out var c).Failed) Create(D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP, out d, out c).ThrowOnFailure();
            (Device, Context) = (d, c);
            ((ID3D11Multithread)c).SetMultithreadProtected(true); // The frame pool uses the device from its own threads.
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice((IDXGIDevice)d, out nint abi));
            try { WinRt = MarshalInterface<IDirect3DDevice>.FromAbi(abi); }
            finally { Marshal.Release(abi); }
        }
        public void Dispose()
        {
            WinRt.Dispose();
            Marshal.FinalReleaseComObject(Context);
            Marshal.FinalReleaseComObject(Device);
        }
    }

    private sealed class Session : IDisposable
    {
        private readonly Graphics graphics;
        private readonly Direct3D11CaptureFramePool pool;
        private readonly GraphicsCaptureSession session;
        private readonly GraphicsCaptureItem item;
        private readonly byte[]? tones;
        private readonly Lock gate = new();
        private readonly ManualResetEventSlim arrived = new();
        private Direct3D11CaptureFrame? latest;
        private ID3D11Texture2D? staging;
        private bool disposed;

        public Display Display { get; }
        public DisplayColor Color { get; }
        public bool IsNew { get; set; } = true;
        public bool Closed { get; private set; }

        public Session(Graphics graphics, Display display)
        {
            (this.graphics, Display, Color) = (graphics, display, DisplayColor.Of(display.DeviceName));
            if (Color.Hdr) tones = DisplayColor.ToneTable(Color.SdrWhite);
            item = ItemFor(display.Handle);
            item.Closed += (_, _) => Closed = true;
            var format = Color.Hdr ? DirectXPixelFormat.R16G16B16A16Float : DirectXPixelFormat.B8G8R8A8UIntNormalized;
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(graphics.WinRt, format, 3, item.Size);
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
                try { session.IsBorderRequired = false; } catch (Exception e) when (e is UnauthorizedAccessException or COMException) { } // The border is only cosmetic.
            pool.FrameArrived += OnFrame;
            session.StartCapture();
        }

        private void OnFrame(Direct3D11CaptureFramePool sender, object args)
        {
            lock (gate)
            {
                if (disposed || sender.TryGetNextFrame() is not { } frame) return;
                latest?.Dispose();
                latest = frame;
                arrived.Set();
            }
        }

        public unsafe Picture? Read(RectD area, int width, int height, TimeSpan timeout)
        {
            if (!arrived.Wait(timeout)) return null;
            lock (gate)
            {
                if (latest is null) return null;
                // A resolution change in between: the next Open sees the new monitor frame.
                if (latest.ContentSize.Width != (int)Display.Frame.Width || latest.ContentSize.Height != (int)Display.Frame.Height) return null;
                var texture = TextureOf(latest.Surface);
                try
                {
                    D3D11_TEXTURE2D_DESC desc;
                    texture.GetDesc(&desc);
                    if (staging is null)
                    {
                        var copy = desc with { BindFlags = 0, MiscFlags = 0, CPUAccessFlags = D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ, Usage = D3D11_USAGE.D3D11_USAGE_STAGING };
                        ID3D11Texture2D_unmanaged* created;
                        graphics.Device.CreateTexture2D(&copy, null, &created);
                        staging = (ID3D11Texture2D)Marshal.GetUniqueObjectForIUnknown((nint)created);
                        Marshal.Release((nint)created);
                    }
                    graphics.Context.CopyResource((ID3D11Resource)staging, (ID3D11Resource)texture);
                    D3D11_MAPPED_SUBRESOURCE map;
                    graphics.Context.Map((ID3D11Resource)staging, 0, D3D11_MAP.D3D11_MAP_READ, 0, &map);
                    try { return Picture.Scale((byte*)map.pData, (int)map.RowPitch, (int)desc.Width, (int)desc.Height, area, width, height, tones); }
                    finally { graphics.Context.Unmap((ID3D11Resource)staging, 0); }
                }
                finally { Marshal.FinalReleaseComObject(texture); }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                pool.FrameArrived -= OnFrame;
                latest?.Dispose();
                latest = null;
                if (staging is not null) Marshal.FinalReleaseComObject(staging);
            }
            try { session.Dispose(); pool.Dispose(); } catch (COMException) { } // The device may be gone.
        }

        private static GraphicsCaptureItem ItemFor(HMONITOR monitor)
        {
            var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"); // IGraphicsCaptureItem
            var abi = GraphicsCaptureItem.As<ICaptureItemInterop>().CreateForMonitor(monitor, iid);
            try { return GraphicsCaptureItem.FromAbi(abi); }
            finally { Marshal.Release(abi); }
        }
        private static ID3D11Texture2D TextureOf(IDirect3DSurface surface)
        {
            var abi = surface.As<IDxgiAccess>().GetInterface(typeof(ID3D11Texture2D).GUID);
            try { return (ID3D11Texture2D)Marshal.GetUniqueObjectForIUnknown(abi); }
            finally { Marshal.Release(abi); }
        }
    }

    // CsWin32's versions return classic COM wrappers; the WinRT projection needs the raw pointers.
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureItemInterop
    {
        nint CreateForWindow(nint window, in Guid iid);
        nint CreateForMonitor(nint monitor, in Guid iid);
    }
    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDxgiAccess { nint GetInterface(in Guid iid); }
    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice([MarshalAs(UnmanagedType.Interface)] IDXGIDevice device, out nint result);
}
