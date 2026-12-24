using System.Runtime.InteropServices;
namespace Hyperglide.Phone;

/// <summary>The sound of an answered call, both ways: 16 bit, one channel, <see cref="Rate"/>, and the keys pressed on the phone. Any thread.</summary>
public sealed class CallLine
{
    public const int Rate = 8000;
    internal const int Frame = Rate / 50;
    private readonly Lock gate = new();
    private readonly Queue<float> waiting = new();
    private bool closing, ended;

    /// <summary>What the phone's microphone hears, silence included, without a gap.</summary>
    public event Action<ReadOnlyMemory<byte>>? Sound;
    public event Action<char>? Key;

    /// <summary>Says it once the way is open, twice, for the beginning is easily missed while the phone goes to the ear, and hangs up.</summary>
    internal static CallLine Saying(float[] speech)
    {
        var line = new CallLine { closing = true };
        var pause = new float[Rate];
        foreach (var x in (float[])[.. pause, .. speech, .. pause, .. pause, .. speech, .. pause]) line.waiting.Enqueue(x);
        return line;
    }

    /// <summary>False when the call is over.</summary>
    public Task<bool> SendAsync(ReadOnlyMemory<byte> sound)
    {
        lock (gate)
        {
            if (ended || closing) return Task.FromResult(false);
            foreach (var x in MemoryMarshal.Cast<byte, short>(sound.Span[..(sound.Length & ~1)])) waiting.Enqueue(x / 32768f);
            return Task.FromResult(true);
        }
    }
    /// <summary>What was sent but not yet heard is dropped.</summary>
    public void Hush() { lock (gate) if (!closing) waiting.Clear(); }
    /// <summary>Once what was sent has been heard.</summary>
    public void HangUp() { lock (gate) closing = true; }

    internal bool Next(float[] frame)
    {
        lock (gate)
        {
            if (closing && waiting.Count == 0) return false;
            for (int i = 0; i < frame.Length; i++) frame[i] = waiting.TryDequeue(out var x) ? x : 0;
            return true;
        }
    }
    /// <summary>Handed on in tenths of a second: how loud a shorter piece is says little.</summary>
    internal void Hear(float[] x)
    {
        foreach (var v in x) heard.Add((short)(Math.Clamp(v, -1, 1) * 32767));
        if (heard.Count < Rate / 10) return;
        var pcm = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(heard)).ToArray();
        heard.Clear();
        Sound?.Invoke(pcm);
    }
    private readonly List<short> heard = [];
    internal void Press(char key) => Key?.Invoke(key);
    internal void End() { lock (gate) { ended = true; waiting.Clear(); } }
}

/// <summary>Puts what arrives early, late, twice or not at all back into an even flow. A gap sounds like the room behind the voice: perfect
/// silence would make the room itself seem loud, and then nobody ever seems to have finished speaking.</summary>
internal sealed class SoundOrder
{
    private const int Ahead = 3, Most = 12, Jump = 100;
    private readonly SortedList<long, float[]> waiting = [];
    private readonly List<float> rest = [];
    private long next, lastAt, restAt;
    private uint lastTime;
    private bool any, flows;
    private double room = 1;

    public void Put(uint time, float[] x)
    {
        lastAt = any ? lastAt + (int)(time - lastTime) : 0;
        (lastTime, any) = (time, true);
        // Some phones send 10 or 30 ms at a time.
        if (rest.Count == 0 || restAt + rest.Count != lastAt) { rest.Clear(); restAt = lastAt; }
        rest.AddRange(x);
        for (; rest.Count >= CallLine.Frame; restAt += CallLine.Frame, rest.RemoveRange(0, CallLine.Frame))
        {
            long at = restAt / CallLine.Frame;
            if (flows && Math.Abs(at - next) > Jump) { waiting.Clear(); flows = false; } // The phone began to count anew.
            if (!flows || at >= next) waiting[at] = [.. rest.Take(CallLine.Frame)];
        }
    }
    /// <summary>Every 20 ms.</summary>
    public float[] Take()
    {
        if (waiting.Count == 0) flows = false;
        else if (!flows && waiting.Count >= Ahead) (flows, next) = (true, waiting.Keys[0]);
        if (flows && waiting.Count > Most) { next = waiting.Keys[^Ahead]; while (waiting.Keys[0] < next) waiting.RemoveAt(0); }
        if (!flows || !waiting.Remove(next++, out var x)) return Room();
        // Down to a quiet moment at once, up again slowly.
        room = Math.Min(Math.Sqrt(x.Average(v => v * v)), room * 1.01);
        return x;
    }
    private float[] Room()
    {
        var x = new float[CallLine.Frame];
        if (room < 1) for (int i = 0; i < x.Length; i++) x[i] = (float)((Random.Shared.NextDouble() * 2 - 1) * room * Math.Sqrt(3));
        return x;
    }
}
