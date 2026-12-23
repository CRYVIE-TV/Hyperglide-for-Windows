using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
namespace Hyperglide.Avatar;

/// <summary>Draws the face with Direct3D 11: one triangle over the whole picture, everything else is the shader's.</summary>
internal sealed class Renderer : IDisposable
{
    public ID3D11Device Device { get; }
    private readonly ID3D11DeviceContext context;
    private readonly ID3D11VertexShader vertices;
    private readonly ID3D11PixelShader pixels;
    private readonly ID3D11Buffer values;
    private readonly ID3D11RasterizerState raster;
    public Caption Caption { get; }

    /// <param name="software">Windows' own renderer, for a picture without a graphics card.</param>
    public Renderer(bool software = false)
    {
        D3D11.D3D11CreateDevice(null, software ? DriverType.Warp : DriverType.Hardware, DeviceCreationFlags.BgraSupport, [FeatureLevel.Level_11_0], out ID3D11Device? device, out ID3D11DeviceContext? made).CheckError();
        (Device, context) = (device!, made!);
        using var stream = typeof(Renderer).Assembly.GetManifestResourceStream("Hyperglide.Avatar.Jarvis.hlsl")!;
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        var vs = Compiler.Compile(source, "vs", "Jarvis.hlsl", "vs_5_0", ShaderFlags.OptimizationLevel3);
        var ps = Compiler.Compile(source, "ps", "Jarvis.hlsl", "ps_5_0", ShaderFlags.OptimizationLevel3);
        vertices = Device.CreateVertexShader(vs.Span);
        pixels = Device.CreatePixelShader(ps.Span);
        values = Device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<FaceValues>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
        raster = Device.CreateRasterizerState(RasterizerDescription.CullNone);
        Caption = new(Device);
    }

    public unsafe void Draw(ID3D11Texture2D target, in FaceValues face)
    {
        var map = context.Map(values, MapMode.WriteDiscard);
        *(FaceValues*)map.DataPointer = face;
        context.Unmap(values);
        using var view = Device.CreateRenderTargetView(target);
        context.ClearRenderTargetView(view, new Color4(0, 0, 0, 0));
        context.OMSetRenderTargets(view);
        context.RSSetViewport(0, 0, face.Width, face.Height);
        context.RSSetState(raster);
        context.IASetInputLayout(null);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(vertices);
        context.PSSetShader(pixels);
        context.PSSetConstantBuffer(0, values);
        context.Draw(3, 0);
        context.UnsetRenderTargets();
        Caption.Draw(target, face.Width, face.Height, face.Presence * face.Opacity, new(face.Red, face.Green, face.Blue));
    }

    /// <summary>The picture as BGRA with premultiplied alpha.</summary>
    public unsafe byte[] Picture(in FaceValues face)
    {
        uint width = (uint)face.Width, height = (uint)face.Height;
        using var target = Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, width, height, 1, 1, BindFlags.RenderTarget));
        Draw(target, face);
        using var copy = Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, width, height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        context.CopyResource(copy, target);
        var map = context.Map(copy, 0, MapMode.Read);
        var result = new byte[width * height * 4];
        for (uint y = 0; y < height; y++) new ReadOnlySpan<byte>((byte*)map.DataPointer + y * map.RowPitch, (int)width * 4).CopyTo(result.AsSpan((int)(y * width * 4)));
        context.Unmap(copy, 0);
        return result;
    }

    public void Dispose()
    {
        context.ClearState();
        Caption.Dispose();
        raster.Dispose(); values.Dispose(); pixels.Dispose(); vertices.Dispose(); context.Dispose(); Device.Dispose();
    }
}
