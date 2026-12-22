using System.Buffers.Binary;
namespace Hyperglide.Voice;

internal static class WavFile
{
    /// <summary>A mono 16-bit WAV in memory.</summary>
    public static byte[] Encode(ReadOnlySpan<short> samples, int rate)
    {
        var data = new byte[44 + samples.Length * 2];
        var s = data.AsSpan();
        "RIFF"u8.CopyTo(s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], 36 + samples.Length * 2);
        "WAVEfmt "u8.CopyTo(s[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);
        "data"u8.CopyTo(s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], samples.Length * 2);
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(s[(44 + i * 2)..], samples[i]);
        return data;
    }

    public static byte[] Encode(ReadOnlySpan<float> samples, int rate)
    {
        var pcm = new short[samples.Length];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = ToPcm(samples[i]);
        return Encode(pcm, rate);
    }
    public static short ToPcm(float s) => float.IsFinite(s) ? (short)MathF.Round(Math.Clamp(s, -1, 1) * short.MaxValue) : (short)0;
}
