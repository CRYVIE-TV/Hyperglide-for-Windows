using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
namespace Hyperglide.Phone;

/// <summary>Encrypts sound packets for one direction: SRTP with AES_CM_128_HMAC_SHA1_80 (RFC 3711).</summary>
internal sealed class SrtpKey : IDisposable
{
    public const string Suite = "AES_CM_128_HMAC_SHA1_80";
    public const int Length = 30;
    private const int Head = 12, Seal = 10;
    private readonly Aes cipher = Aes.Create();
    private readonly byte[] salt, authentication;
    private uint rollover;
    private ushort last;
    private bool started;

    /// <param name="master">16 bytes of key and 14 of salt.</param>
    public SrtpKey(ReadOnlySpan<byte> master)
    {
        using var root = Aes.Create();
        root.Key = master[..16].ToArray();
        var masterSalt = master.Slice(16, 14);
        cipher.Key = Derive(root, masterSalt, 0, 16);
        authentication = Derive(root, masterSalt, 1, 20);
        salt = Derive(root, masterSalt, 2, 14);
    }

    internal static byte[] Derive(Aes root, ReadOnlySpan<byte> masterSalt, byte label, int length)
    {
        Span<byte> counter = stackalloc byte[16];
        counter.Clear();
        masterSalt.CopyTo(counter);
        counter[7] ^= label;
        var key = new byte[length];
        Stream(root, counter, key);
        return key;
    }

    /// <summary>XORs the key stream from the counter on over the data.</summary>
    private static void Stream(Aes aes, Span<byte> counter, Span<byte> data)
    {
        Span<byte> block = stackalloc byte[16];
        for (int at = 0, n = 0; at < data.Length; at += 16, n++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(counter[14..], (ushort)n);
            aes.EncryptEcb(counter, block, PaddingMode.None);
            for (int i = 0; i < 16 && at + i < data.Length; i++) data[at + i] ^= block[i];
        }
    }

    private void Crypt(Span<byte> packet, uint turns, int from = Head)
    {
        Span<byte> counter = stackalloc byte[16];
        counter.Clear();
        salt.CopyTo(counter);
        for (int i = 0; i < 4; i++) counter[4 + i] ^= packet[8 + i];
        Span<byte> index = stackalloc byte[6];
        BinaryPrimitives.WriteUInt32BigEndian(index, turns);
        packet.Slice(2, 2).CopyTo(index[4..]);
        for (int i = 0; i < 6; i++) counter[8 + i] ^= index[i];
        Stream(cipher, counter, packet[from..]);
    }

    private byte[] SealOf(ReadOnlySpan<byte> packet, uint turns)
    {
        var all = new byte[packet.Length + 4];
        packet.CopyTo(all);
        BinaryPrimitives.WriteUInt32BigEndian(all.AsSpan(packet.Length), turns);
        return HMACSHA1.HashData(authentication, all)[..Seal];
    }

    /// <param name="packet">With a plain header of 12 bytes, in the order of its numbers.</param>
    public byte[] Protect(ReadOnlySpan<byte> packet)
    {
        ushort number = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        if (started && number == 0 && last == ushort.MaxValue) rollover++;
        (last, started) = (number, true);
        var sealedPacket = new byte[packet.Length + Seal];
        packet.CopyTo(sealedPacket);
        Crypt(sealedPacket.AsSpan(0, packet.Length), rollover);
        SealOf(sealedPacket.AsSpan(0, packet.Length), rollover).CopyTo(sealedPacket.AsSpan(packet.Length));
        return sealedPacket;
    }

    private readonly HashSet<uint> sources = [];
    private uint source;
    private ulong highest, window;

    /// <summary>Checks who sent a packet and that it is new, and decrypts it in place (RFC 3711, 3.3). Null: it isn't to be used.</summary>
    /// <returns>Where the sound is in it.</returns>
    public Range? Open(Span<byte> packet)
    {
        int end = packet.Length - Seal;
        if (end < Head || packet[0] >> 6 != 2) return null;
        int start = Head + 4 * (packet[0] & 15);
        if ((packet[0] & 0x10) != 0)
        {
            if (start + 4 > end) return null;
            start += 4 + 4 * BinaryPrimitives.ReadUInt16BigEndian(packet[(start + 2)..]);
        }
        if (start > end) return null;
        ushort number = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        uint from = BinaryPrimitives.ReadUInt32BigEndian(packet[8..]);
        bool isNew = sources.Count == 0 || from != source;
        if (isNew && sources.Contains(from)) return null;
        long turns = 0;
        if (!isNew)
        {
            int ahead = number - (ushort)highest;
            turns = (long)(highest >> 16) + (ahead > 0x8000 ? -1 : ahead < -0x8000 ? 1 : 0);
            if (turns < 0) return null;
            ulong at = (ulong)turns << 16 | number;
            if (at <= highest && (highest - at >= 64 || (window >> (int)(highest - at) & 1) != 0)) return null; // Seen, or too old to tell.
        }
        if (!CryptographicOperations.FixedTimeEquals(SealOf(packet[..end], (uint)turns), packet[end..])) return null;
        ulong index = (ulong)turns << 16 | number;
        if (isNew) { sources.Add(from); (source, highest, window) = (from, index, 1); }
        else if (index > highest) { window = index - highest >= 64 ? 1 : window << (int)(index - highest) | 1; highest = index; }
        else window |= 1UL << (int)(highest - index);
        Crypt(packet[..end], (uint)turns, start);
        if ((packet[0] & 0x20) != 0 && end > start) end = Math.Max(start, end - packet[end - 1]); // Padding.
        return start..end;
    }

    public void Dispose() { cipher.Dispose(); CryptographicOperations.ZeroMemory(authentication); }
}

/// <summary>The sound of one call: telephone quality (µ-law, 8 kHz), encrypted, sent to where the phone says and, once it is heard from,
/// to where it really is.</summary>
internal sealed class CallSound : IDisposable
{
    public const int Rate = CallLine.Rate;
    private const int Samples = CallLine.Frame;
    private readonly Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly byte[] master = RandomNumberGenerator.GetBytes(SrtpKey.Length);
    private readonly SrtpKey mine;
    private readonly long id = Random.Shared.NextInt64(1, int.MaxValue);
    private int heard, version;
    private Phone? phone;

    /// <summary>Where the sound can be sent to from outside, as far as is known.</summary>
    public IPEndPoint Address { get; private set; }
    public int Heard => Volatile.Read(ref heard);

    public CallSound(IPAddress local)
    {
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        Address = new(local, ((IPEndPoint)socket.LocalEndPoint!).Port);
        mine = new(master);
    }

    /// <summary>Asks a STUN server how this socket looks from outside the home network. Stays as it was without an answer.</summary>
    public async Task FindAddressAsync(string server, int port, CancellationToken cancel)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            var address = (await Dns.GetHostAddressesAsync(server, AddressFamily.InterNetwork, limit.Token).ConfigureAwait(false))[0];
            var ask = new byte[20];
            ask[1] = 1; // Binding request.
            BinaryPrimitives.WriteUInt32BigEndian(ask.AsSpan(4), 0x2112A442);
            RandomNumberGenerator.Fill(ask.AsSpan(8));
            await socket.SendToAsync(ask, new IPEndPoint(address, port), limit.Token).ConfigureAwait(false);
            var buffer = new byte[600];
            while (true)
            {
                var got = await socket.ReceiveFromAsync(buffer, new IPEndPoint(IPAddress.Any, 0), limit.Token).ConfigureAwait(false);
                if (Mapped(buffer.AsSpan(0, got.ReceivedBytes), ask) is { } seen) { Address = seen; return; }
            }
        }
        catch (Exception e) when (e is SocketException or IndexOutOfRangeException || e is OperationCanceledException && !cancel.IsCancellationRequested) { }
    }

    internal static IPEndPoint? Mapped(ReadOnlySpan<byte> answer, ReadOnlySpan<byte> ask)
    {
        if (answer.Length < 20 || answer[0] != 1 || answer[1] != 1 || !answer.Slice(4, 16).SequenceEqual(ask.Slice(4, 16))) return null;
        for (int at = 20; at + 4 <= answer.Length;)
        {
            int type = BinaryPrimitives.ReadUInt16BigEndian(answer[at..]), length = BinaryPrimitives.ReadUInt16BigEndian(answer[(at + 2)..]);
            if (at + 4 + length > answer.Length) return null;
            var value = answer.Slice(at + 4, length);
            if (type == 0x0020 && length == 8 && value[1] == 1)
            {
                Span<byte> ip = stackalloc byte[4];
                for (int i = 0; i < 4; i++) ip[i] = (byte)(value[4 + i] ^ ask[4 + i]);
                return new(new IPAddress(ip), BinaryPrimitives.ReadUInt16BigEndian(value[2..]) ^ 0x2112);
            }
            at += 4 + (length + 3) / 4 * 4;
        }
        return null;
    }

    /// <summary>How the phone wants its sound, the key of what it sends, and the number under which it sends pressed keys.</summary>
    internal sealed record Phone(IPEndPoint To, byte[] Key, byte Keys, string Direction, string KeyTag = "1");

    /// <param name="direction">In answer to a change the phone asks for: it may put the call on hold.</param>
    public string Offer(string direction = "sendrecv")
    {
        return string.Join("\r\n", "v=0", $"o=- {id} {++version} IN IP4 {Address.Address}", "s=-", $"c=IN IP4 {Address.Address}", "t=0 0", $"m=audio {Address.Port} RTP/SAVP 0 101",
            "a=rtpmap:0 PCMU/8000", "a=rtpmap:101 telephone-event/8000", "a=fmtp:101 0-15", "a=ptime:20", $"a={direction}",
            $"a=crypto:1 {SrtpKey.Suite} inline:{Convert.ToBase64String(master)}", "");
    }

    /// <summary>To what the phone offers when it is the one who rings: its own numbers, and whatever isn't sound turned down (RFC 3264).</summary>
    public string Answer(string offer, Phone phone)
    {
        var lines = new List<string> { "v=0", $"o=- {id} {++version} IN IP4 {Address.Address}", "s=-", $"c=IN IP4 {Address.Address}", "t=0 0" };
        bool taken = false, keys = offer.Contains(" telephone-event/8000", StringComparison.OrdinalIgnoreCase);
        foreach (var media in offer.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("m=", StringComparison.Ordinal)).Select(l => l.Split(' ')).Where(m => m.Length >= 4))
        {
            if (taken || media[0] != "m=audio") { lines.Add($"{media[0]} 0 {media[2]} {media[3]}"); continue; }
            taken = true;
            lines.Add($"m=audio {Address.Port} {media[2]} 0{(keys ? " " + phone.Keys : "")}");
            lines.Add("a=rtpmap:0 PCMU/8000");
            if (keys) lines.AddRange([$"a=rtpmap:{phone.Keys} telephone-event/8000", $"a=fmtp:{phone.Keys} 0-15"]);
            lines.AddRange(["a=ptime:20", "a=" + phone.Direction switch { "sendonly" => "recvonly", "recvonly" => "sendonly", var same => same },
                $"a=crypto:{phone.KeyTag} {SrtpKey.Suite} inline:{Convert.ToBase64String(master)}"]);
        }
        return string.Join("\r\n", [.. lines, ""]);
    }

    /// <summary>Where the phone wants its sound and the key of what it sends; null when it can't take what was offered.</summary>
    internal static Phone? Read(string answer)
    {
        var lines = answer.Split('\n').Select(l => l.Trim()).ToList();
        int audio = lines.FindIndex(l => l.StartsWith("m=audio ", StringComparison.Ordinal));
        if (audio < 0) return null;
        var mine = lines.Skip(audio + 1).TakeWhile(l => !l.StartsWith("m=", StringComparison.Ordinal)).ToList();
        var media = lines[audio].Split(' ');
        var connection = mine.Concat(lines.Take(audio)).FirstOrDefault(l => l.StartsWith("c=IN IP4 ", StringComparison.Ordinal));
        var crypto = mine.FirstOrDefault(l => l.StartsWith("a=crypto:", StringComparison.Ordinal) && l.Contains($" {SrtpKey.Suite} inline:", StringComparison.Ordinal) && !l.Contains("UNENCRYPTED", StringComparison.Ordinal));
        var key = crypto?[(crypto.IndexOf("inline:", StringComparison.Ordinal) + 7)..].Split('|', ' ')[0];
        var bytes = new byte[64];
        if (media.Length < 4 || !media[2].StartsWith("RTP/SAVP", StringComparison.Ordinal) || !media.Skip(3).Contains("0") || !ushort.TryParse(media[1], out var port) || port == 0
            || connection is null || !IPAddress.TryParse(connection[9..].Split('/')[0], out var ip) || key is null
            || !Convert.TryFromBase64String(key, bytes, out int length) || length != SrtpKey.Length) return null;
        var keys = mine.FirstOrDefault(l => l.StartsWith("a=rtpmap:", StringComparison.Ordinal) && l.Contains(" telephone-event/8000", StringComparison.OrdinalIgnoreCase))?[9..].Split(' ')[0];
        var direction = mine.Concat(lines.Take(audio)).FirstOrDefault(l => l is "a=sendonly" or "a=recvonly" or "a=inactive" or "a=sendrecv")?[2..] ?? "sendrecv";
        return new(new(ip, port), bytes[..length], byte.TryParse(keys, out var k) && k < 128 ? k : (byte)101, direction, crypto![9..].Split(' ')[0]);
    }

    /// <summary>The phone asked for a change in the middle of the call.</summary>
    public void Change(Phone next) => Volatile.Write(ref phone, next);

    /// <summary>Carries both directions, until the line has nothing more to say.</summary>
    public async Task RunAsync(Phone answered, CallLine line, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        Change(answered);
        var to = answered.To;
        var order = new SoundOrder();
        var listening = Task.Run(async () =>
        {
            var current = answered;
            var theirs = new SrtpKey(current.Key);
            uint? pressed = null;
            var buffer = new byte[2000];
            try
            {
                while (!stop.IsCancellationRequested)
                    try
                    {
                        var got = await socket.ReceiveFromAsync(buffer, new IPEndPoint(IPAddress.Any, 0), stop.Token).ConfigureAwait(false);
                        if (Volatile.Read(ref phone) is { } now && now != current)
                        {
                            if (!now.Key.AsSpan().SequenceEqual(current.Key)) { theirs.Dispose(); theirs = new(now.Key); }
                            current = now;
                        }
                        var packet = buffer.AsMemory(0, got.ReceivedBytes);
                        if (theirs.Open(packet.Span) is not { } where) continue;
                        Interlocked.Increment(ref heard);
                        Volatile.Write(ref to, (IPEndPoint)got.RemoteEndPoint);
                        int kind = packet.Span[1] & 0x7F;
                        uint time = BinaryPrimitives.ReadUInt32BigEndian(packet.Span[4..]);
                        var sound = packet[where];
                        if (kind == 0) lock (order) order.Put(time, [.. MemoryMarshal.ToEnumerable<byte>(sound).Select(FromMuLaw)]);
                        else if (kind == current.Keys && sound.Length >= 4 && pressed != time && sound.Span[0] < 12)
                        {
                            pressed = time; // One press is told many times.
                            KeysAsSound = true;
                            line.Press("0123456789*#"[sound.Span[0]]);
                        }
                    }
                    catch (OperationCanceledException) { return; }
                    catch (SocketException) { } // Nobody there yet.
            }
            finally { theirs.Dispose(); }
        }, CancellationToken.None);
        try
        {
            var packet = new byte[12 + Samples];
            var frame = new float[Samples];
            packet[0] = 0x80;
            uint source = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)), time = 0;
            ushort number = 0;
            using var clock = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            long start = Environment.TickCount64;
            var there = answered;
            for (long at = 0; line.Next(frame); at += Samples)
            {
                // The PC slept: what was missed isn't sent all at once.
                if (Environment.TickCount64 - start - at / (Rate / 1000) is > 1000 and var late) start += late;
                while (Environment.TickCount64 - start < at / (Rate / 1000)) await clock.WaitForNextTickAsync(cancel).ConfigureAwait(false);
                if (Volatile.Read(ref phone) is { } now && now != there) { there = now; Volatile.Write(ref to, now.To); }
                packet[1] = (byte)(at == 0 ? 0x80 : 0);
                BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), number++);
                BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), time);
                BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), source);
                for (int i = 0; i < Samples; i++) packet[12 + i] = MuLaw(frame[i]);
                time += Samples;
                try { await socket.SendToAsync(mine.Protect(packet), Volatile.Read(ref to), cancel).ConfigureAwait(false); }
                catch (SocketException) { }
                float[] said;
                lock (order) said = order.Take();
                line.Hear(said);
            }
        }
        finally
        {
            stop.Cancel();
            await listening.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>The phone sends pressed keys beside its sound, so it need not be asked any other way.</summary>
    public bool KeysAsSound { get; private set; }

    internal static float FromMuLaw(byte code)
    {
        int bits = ~code & 0xFF, value = ((bits & 0x0F) << 3) + 132 << (bits >> 4 & 7);
        return (bits & 0x80) != 0 ? (132 - value) / 32768f : (value - 132) / 32768f;
    }
    internal static byte MuLaw(float sample)
    {
        int value = (int)(Math.Clamp(sample, -1, 1) * 32767), sign = value < 0 ? 0x80 : 0;
        value = Math.Min(Math.Abs(value), 32635) + 132;
        int exponent = 7;
        for (int mask = 0x4000; (value & mask) == 0 && exponent > 0; mask >>= 1) exponent--;
        return (byte)~(sign | exponent << 4 | value >> exponent + 3 & 0x0F);
    }

    public void Dispose()
    {
        socket.Dispose();
        mine.Dispose();
        CryptographicOperations.ZeroMemory(master);
    }
}
