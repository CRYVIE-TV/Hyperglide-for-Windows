using System.Runtime.InteropServices;
using NAudio.Wave;
namespace Hyperglide.Voice;

/// <summary>A telephone in place of this PC's microphone and loudspeakers.</summary>
/// <param name="send">Sound for the phone: 16 bit, one channel, <see cref="VoiceRate"/>. False when the line is gone.</param>
/// <param name="hush">What was sent but not yet heard is dropped.</param>
/// <param name="voice">Of the sound for the phone.</param>
/// <param name="microphone">Of the sound from the phone.</param>
public sealed class CallAudio(Func<ReadOnlyMemory<byte>, Task<bool>> send, Action hush, int voice = CallAudio.VoiceRate, int microphone = CallAudio.MicrophoneRate)
{
    public const int VoiceRate = 24000, MicrophoneRate = 16000;
    private const double Ahead = 0.6, Piece = 0.2, Delay = 0.3;
    internal event Action<float[]>? Heard;
    internal int Microphone => microphone;
    /// <summary>What of a text may be said there.</summary>
    public Func<string, string>? Safe { get; init; }

    /// <summary>What the phone's microphone hears: 16 bit, one channel, <see cref="MicrophoneRate"/>. Any thread, one after another.</summary>
    public void Hear(ReadOnlyMemory<byte> sound)
    {
        var pcm = MemoryMarshal.Cast<byte, short>(sound.Span[..(sound.Length & ~1)]);
        if (pcm.Length == 0) return;
        var x = new float[pcm.Length];
        for (int i = 0; i < x.Length; i++) x[i] = pcm[i] / 32768f;
        Heard?.Invoke(x);
    }

    /// <summary>Ends when it has been heard on the phone, as far as can be told from here.</summary>
    internal async Task PlayAsync(byte[] wav, CancellationToken cancel)
    {
        int size = (int)(voice * Piece);
        try
        {
            var x = await Task.Run(() => TelephoneSpeech.FromWav(wav, voice), cancel).ConfigureAwait(false); // Up to half a second for a long reply.
            long start = Environment.TickCount64;
            for (int at = 0; at < x.Length; at += size)
            {
                double early = (double)at / voice - Ahead - (Environment.TickCount64 - start) / 1000.0;
                if (early > 0) await Task.Delay(TimeSpan.FromSeconds(early), cancel).ConfigureAwait(false);
                var bytes = new byte[Math.Min(size, x.Length - at) * 2];
                var pcm = MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
                for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(Math.Clamp(x[at + i], -1, 1) * 32767);
                cancel.ThrowIfCancellationRequested();
                if (!await send(bytes).ConfigureAwait(false)) return;
            }
            double left = (double)x.Length / voice + Delay - (Environment.TickCount64 - start) / 1000.0;
            if (left > 0) await Task.Delay(TimeSpan.FromSeconds(left), cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { hush(); }
    }
}

/// <summary>The phone's microphone, as the listeners know one.</summary>
internal sealed class CallMicrophone : IOpenMicrophone
{
    private readonly CallAudio call;
    private readonly SpeechAudioSink sink;
    public CallMicrophone(CallAudio call, SpeechAudioSink sink) { (this.call, this.sink) = (call, sink); call.Heard += Feed; }
    private void Feed(float[] x) => sink.Consume(x, 1, call.Microphone);
    public bool IsRunning => true;
    public event Action? Interrupted { add { } remove { } }
    public string DeviceName => "";
    public void Flush() { }
    public void Close() => call.Heard -= Feed;
}

/// <summary>This PC's loudspeakers, or the phone while someone talks over it.</summary>
internal sealed class RoutedOutput(ISoundOutput speakers) : ISoundOutput
{
    private volatile CallAudio? call;
    public CallAudio? Call { get => call; set => call = value; }
    public Task PlayAsync(byte[] wav, CancellationToken cancel) => PlayAsync(wav, null, cancel);
    public Task PlayAsync(byte[] wav, Action<double>? heard, CancellationToken cancel) => call is { } phone ? phone.PlayAsync(wav, cancel) : speakers.PlayAsync(wav, heard, cancel);
}
