using System.Buffers.Binary;
using ICSharpCode.SharpZipLib.BZip2;
namespace Hyperglide.Voice;

/// <summary>Decompresses one bzip2 stream on all cores: its blocks are independent, only not byte-aligned. Each is cut
/// out by its 48-bit marker and wrapped as a stream of its own. (On one core Parakeet's archive takes over a minute.)
/// Checksums are the block's own, and callers verify the files as well.</summary>
internal static class ParallelBZip2
{
    private const ulong BlockMagic = 0x314159265359, EndMagic = 0x177245385090, Mask48 = 0xFFFFFFFFFFFF;

    public static void Decompress(string source, Stream output, Action<double>? progress, CancellationToken cancel)
    {
        using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(source, FileMode.Open, null, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read);
        long length = new FileInfo(source).Length;
        using var view = map.CreateViewAccessor(0, length, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read);
        unsafe
        {
            byte* data = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
            try { Decompress(new Source(data + view.PointerOffset, length), output, progress, cancel); }
            finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
        }
    }

    private readonly unsafe struct Source(byte* data, long length)
    {
        public long Length => length;
        public byte this[long i] => i < length ? data[i] : (byte)0;
        /// <summary>Copies bits [from, to) into a writer.</summary>
        public void CopyBits(long from, long to, BitWriter writer)
        {
            for (; from < to && from % 8 != 0; from++) writer.Bits((ulong)(this[from / 8] >> (7 - (int)(from % 8))) & 1, 1);
            for (; from + 8 <= to; from += 8) writer.Bits(data[from / 8], 8);
            for (; from < to; from++) writer.Bits((ulong)(this[from / 8] >> (7 - (int)(from % 8))) & 1, 1);
        }
        public ulong Read(long bit, int count)
        {
            ulong v = 0;
            for (int i = 0; i < count; i++, bit++) v = v << 1 | (ulong)(this[bit / 8] >> (7 - (int)(bit % 8))) & 1;
            return v;
        }
    }

    private sealed class BitWriter(int capacity)
    {
        private readonly byte[] bytes = new byte[capacity];
        private int count, pending;
        private ulong buffer;
        public void Bits(ulong value, int n)
        {
            while (n > 0)
            {
                int take = Math.Min(n, 8 - pending);
                buffer = buffer << take | (value >> (n - take)) & ((1ul << take) - 1);
                n -= take;
                if ((pending += take) == 8) { bytes[count++] = (byte)buffer; buffer = 0; pending = 0; }
            }
        }
        public MemoryStream Finish()
        {
            if (pending > 0) Bits(0, 8 - pending);
            return new(bytes, 0, count);
        }
    }

    private static void Decompress(Source source, Stream output, Action<double>? progress, CancellationToken cancel)
    {
        if (source.Length < 14 || source[0] != 'B' || source[1] != 'Z' || source[2] != 'h' || source[3] is < (byte)'1' or > (byte)'9')
            throw new InvalidDataException("not a bzip2 file");
        byte level = source[3];
        var markers = new List<long>();
        long end = -1;
        ulong window = 0;
        for (long i = 4; i < source.Length && end < 0; i++)
        {
            if ((i & 0xFFFFF) == 0) cancel.ThrowIfCancellationRequested();
            window = window << 8 | source[i];
            if (i < 4 + 5) continue;
            for (int shift = 7; shift >= 0; shift--)
            {
                ulong candidate = window >> shift & Mask48;
                long start = (i + 1) * 8 - shift - 48;
                if (start < 32) continue;
                if (candidate == BlockMagic) markers.Add(start);
                else if (candidate == EndMagic && (source.Length * 8 - start) is >= 80 and < 88) { end = start; break; }
            }
        }
        if (end < 0 || markers.Count == 0) throw new InvalidDataException("truncated bzip2 file");
        markers.Add(end);

        int batch = Math.Max(2, Environment.ProcessorCount);
        for (int first = 0; first < markers.Count - 1; first += batch)
        {
            var blocks = new byte[Math.Min(batch, markers.Count - 1 - first)][];
            Parallel.For(0, blocks.Length, new ParallelOptions { CancellationToken = cancel }, i =>
            {
                long from = markers[first + i], to = markers[first + i + 1];
                var writer = new BitWriter((int)((to - from) / 8) + 32);
                foreach (byte b in (ReadOnlySpan<byte>)[(byte)'B', (byte)'Z', (byte)'h', level]) writer.Bits(b, 8);
                source.CopyBits(from, to, writer);
                writer.Bits(EndMagic, 48);
                writer.Bits(source.Read(from + 48, 32), 32); // One block: its CRC is the stream's.
                using var input = new BZip2InputStream(writer.Finish());
                using var plain = new MemoryStream(1_000_000);
                input.CopyTo(plain);
                blocks[i] = plain.ToArray();
            });
            foreach (var block in blocks) output.Write(block);
            progress?.Invoke((double)(first + blocks.Length) / (markers.Count - 1));
        }
    }
}
