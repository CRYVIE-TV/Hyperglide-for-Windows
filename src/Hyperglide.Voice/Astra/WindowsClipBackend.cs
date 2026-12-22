using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
namespace Hyperglide.Voice;

/// <summary>Windows.Graphics.Capture for the picture, WASAPI process loopback for the sound. Everything stays in memory.</summary>
internal sealed class WindowsClipBackend : IClipBackend
{
    public Task<IClipStream> CreateStreamAsync(AstraClipRecorder recorder, Action<Exception> onError)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new AstraCaptureException(CaptureProblem.Permission);
        Native.GetCursorPos(out var pointer);
        nint monitor = Native.MonitorFromPoint(pointer, 2);
        var item = (monitor == 0 ? null : GraphicsCaptureItem.TryCreateFromDisplayId(new DisplayId((ulong)monitor))) ?? throw new AstraCaptureException(CaptureProblem.NoDisplay);
        return Task.FromResult<IClipStream>(new Stream(item, recorder, onError));
    }

    private sealed class Stream(GraphicsCaptureItem item, AstraClipRecorder recorder, Action<Exception> onError) : IClipStream
    {
        private const float JpegQuality = 0.7f;
        private readonly CancellationTokenSource stop = new();
        private readonly HiddenWindows hidden = new();
        private readonly Lock gate = new();
        private IDirect3DDevice? device;
        private Direct3D11CaptureFramePool? pool;
        private GraphicsCaptureSession? session;
        private Direct3D11CaptureFrame? newest;
        private WasapiRecorder? sound;
        private Task loop = Task.CompletedTask;

        public async Task StartAsync()
        {
            try
            {
                hidden.Update();
                device = CreateDevice();
                pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, item.Size);
                pool.FrameArrived += (p, _) => Arrived(p);
                item.Closed += (_, _) => onError(new AstraCaptureException(CaptureProblem.NoDisplay));
                session = pool.CreateCaptureSession(item);
                session.IsCursorCaptureEnabled = true;
                try { session.IsBorderRequired = false; } catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidCastException) { } // The yellow frame stays, then.
                session.StartCapture();
                await StartSound();
                loop = Task.Run(Sample);
            }
            catch { await StopAsync(); throw; }
        }

        private void Arrived(Direct3D11CaptureFramePool from)
        {
            lock (gate)
            {
                if (stop.IsCancellationRequested || from.TryGetNextFrame() is not { } frame) return;
                newest?.Dispose();
                newest = frame;
            }
        }

        /// <summary>The screen only sends what changes: the newest frame is taken when its time comes, so a change right after
        /// the last one isn't missed.</summary>
        private async Task Sample()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    hidden.Update(); // The bar may have opened since.
                    double time = Stopwatch.GetElapsedTime(0).TotalSeconds;
                    Direct3D11CaptureFrame? frame = null;
                    if (recorder.WantsFrame(time))
                        lock (gate) (frame, newest) = (newest, null);
                    if (frame is not null)
                        using (frame) recorder.AddFrame(await Encode(frame, recorder.Limits.MaxDimension).ConfigureAwait(false), time);
                    await Task.Delay(40, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { onError(e); }
        }

        private static async Task<byte[]> Encode(Direct3D11CaptureFrame frame, int maxDimension)
        {
            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore);
            using var stream = new InMemoryRandomAccessStream();
            var options = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(JpegQuality, Windows.Foundation.PropertyType.Single) } };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, options);
            encoder.SetSoftwareBitmap(bitmap);
            var (width, height) = ClipLimits.Fit(bitmap.PixelWidth, bitmap.PixelHeight, maxDimension);
            if (width != bitmap.PixelWidth)
                (encoder.BitmapTransform.ScaledWidth, encoder.BitmapTransform.ScaledHeight, encoder.BitmapTransform.InterpolationMode) = ((uint)width, (uint)height, BitmapInterpolationMode.Fant);
            await encoder.FlushAsync();
            var jpeg = new byte[stream.Size];
            stream.Seek(0);
            await stream.AsStreamForRead().ReadExactlyAsync(jpeg).ConfigureAwait(false);
            return jpeg;
        }

        /// <summary>What the PC plays, without this process (its cues and spoken replies). A PC without an output has none.</summary>
        private async Task StartSound()
        {
            try
            {
                sound = await new WasapiRecorderBuilder().WithProcessLoopback((uint)Environment.ProcessId, ProcessLoopbackMode.ExcludeTargetProcessTree)
                    .WithFormat(WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2)).BuildAsync();
                var format = sound.WaveFormat;
                sound.DataAvailable += (data, flags, _, qpc) =>
                {
                    var samples = Pcm.ToFloat(data, format);
                    if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(samples);
                    recorder.AddAudio(samples, format.Channels, format.SampleRate, qpc / 1e7);
                };
                sound.StartRecording();
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or NotSupportedException or NAudio.MmException)
            {
                sound?.Dispose();
                sound = null;
            }
        }

        public async Task StopAsync()
        {
            stop.Cancel();
            await loop.ConfigureAwait(false);
            session?.Dispose();
            pool?.Dispose();
            lock (gate) { newest?.Dispose(); newest = null; }
            hidden.Restore();
            if (sound is { } s)
            {
                sound = null;
                await Task.Run(() => { try { s.StopRecording(); } catch (Exception e) when (e is COMException or InvalidOperationException) { } s.Dispose(); }).ConfigureAwait(false);
            }
            device?.Dispose();
            device = null;
        }

        private static IDirect3DDevice CreateDevice()
        {
            const uint bgraSupport = 0x20, sdkVersion = 7;
            const int hardware = 1, warp = 5;
            int result = Native.D3D11CreateDevice(0, hardware, 0, bgraSupport, 0, 0, sdkVersion, out nint d3d, 0, 0);
            if (result < 0) Marshal.ThrowExceptionForHR(Native.D3D11CreateDevice(0, warp, 0, bgraSupport, 0, 0, sdkVersion, out d3d, 0, 0));
            nint dxgi = 0, graphics = 0;
            try
            {
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"), out dxgi));
                Marshal.ThrowExceptionForHR(Native.CreateDirect3D11DeviceFromDXGIDevice(dxgi, out graphics));
                return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(graphics);
            }
            finally { foreach (var p in (ReadOnlySpan<nint>)[graphics, dxgi, d3d]) if (p != 0) Marshal.Release(p); }
        }
    }

    /// <summary>Leaves this process's visible windows out of the picture while a clip is recorded, then puts back what was set.</summary>
    private sealed class HiddenWindows
    {
        private readonly Lock gate = new();
        private readonly Dictionary<nint, uint> before = [];
        private bool ended;

        public void Update()
        {
            lock (gate)
            {
                if (ended) return;
                for (nint w = 0; (w = Native.FindWindowEx(0, w, null, null)) != 0;)
                {
                    if (before.ContainsKey(w)) continue;
                    _ = Native.GetWindowThreadProcessId(w, out uint process);
                    if (process != Environment.ProcessId || !Native.IsWindowVisible(w) || !Native.GetWindowDisplayAffinity(w, out uint affinity) || affinity == Native.ExcludeFromCapture) continue;
                    if (Native.SetWindowDisplayAffinity(w, Native.ExcludeFromCapture)) before[w] = affinity;
                }
            }
        }

        public void Restore()
        {
            lock (gate)
            {
                ended = true;
                foreach (var (w, affinity) in before) Native.SetWindowDisplayAffinity(w, affinity);
                before.Clear();
            }
        }
    }
}
