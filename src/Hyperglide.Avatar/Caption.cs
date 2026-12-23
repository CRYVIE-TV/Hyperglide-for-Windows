using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
namespace Hyperglide.Avatar;

/// <summary>A few words on a dark strip under the figure: "Waiting for your yes", "On the phone".</summary>
internal sealed class Caption : IDisposable
{
    private readonly ID2D1Device device;
    private readonly ID2D1DeviceContext context;
    private readonly IDWriteFactory letters;
    private IDWriteTextFormat? format;
    private float size;

    public string? Text { get; set; }

    public Caption(ID3D11Device graphics)
    {
        using var dxgi = graphics.QueryInterface<IDXGIDevice>();
        device = D2D1.D2D1CreateDevice(dxgi, new CreationProperties { ThreadingMode = Vortice.Direct2D1.ThreadingMode.SingleThreaded });
        context = device.CreateDeviceContext(DeviceContextOptions.None);
        letters = DWrite.DWriteCreateFactory<IDWriteFactory>();
    }

    public void Draw(ID3D11Texture2D target, float width, float height, float opacity, Color4 color)
    {
        if (Text is not { Length: > 0 } text || opacity < 0.02f) return;
        float wanted = MathF.Round(Math.Clamp(height * 0.040f, 10, 26), 1);
        if (format is null || wanted != size)
        {
            format?.Dispose();
            format = letters.CreateTextFormat("Segoe UI", FontWeight.SemiBold, FontStyle.Normal, size = wanted);
            (format.TextAlignment, format.ParagraphAlignment) = (TextAlignment.Center, ParagraphAlignment.Center);
        }
        using var layout = letters.CreateTextLayout(text, format, width * 0.86f, height * 0.18f);
        var m = layout.Metrics;
        float w = m.Width + size * 1.5f, h = m.Height + size * 0.7f;
        var strip = new Rect((width - w) / 2, height - h - size * 0.6f, w, h);
        using var surface = target.QueryInterface<IDXGISurface>();
        using var bitmap = context.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw));
        context.Target = bitmap;
        context.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        context.BeginDraw();
        using (var back = context.CreateSolidColorBrush(new Color4(0.06f, 0.055f, 0.06f, 0.88f * opacity)))
            context.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(strip.X, strip.Y, strip.Width, strip.Height), h / 2, h / 2), back);
        using (var line = context.CreateSolidColorBrush(new Color4(color.R, color.G, color.B, 0.8f * opacity)))
            context.DrawRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(strip.X, strip.Y, strip.Width, strip.Height), h / 2, h / 2), line, 1);
        using (var ink = context.CreateSolidColorBrush(new Color4(1, 0.96f, 0.92f, opacity)))
            context.DrawTextLayout(new((width - width * 0.86f) / 2, strip.Top + h / 2 - height * 0.09f), layout, ink);
        context.EndDraw();
        context.Target = null;
    }

    public void Dispose() { format?.Dispose(); letters.Dispose(); context.Dispose(); device.Dispose(); }
}
