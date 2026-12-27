using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>Takes captured buffers on the capture thread: works out the input level for the meter, keeps the voice
/// activity and records the audio. Handlers run through <c>post</c> (the UI thread).</summary>
internal sealed class SpeechAudioSink
{
    private readonly UtteranceRecorder? recorder;
    private readonly int? recording;
    private readonly Action<Action> post;
    private readonly Action<float>? onLevel;
    private readonly Action? onActivity;
    private readonly Func<double> now;
    private readonly Func<bool>? muted;
    /// <summary>Held while one buffer is handed on, so Close returns only once the last one is through.</summary>
    private readonly Lock delivery = new();
    private readonly Lock gate = new();
    private readonly VoiceMeter meter;
    private float smoothed;
    private double lastVoice = double.NegativeInfinity;
    private bool closed;
    private (List<float> Audio, Resampler Resampler)? tail;

    /// <param name="maxInitialNoiseFloor">The highest level the first window may set the noise floor to: someone already
    /// talking when the microphone opens would otherwise pass for the room's noise.</param>
    /// <param name="muted">Asked on the capture thread: while true (a reply is read aloud) the audio counts as silence.</param>
    public SpeechAudioSink(UtteranceRecorder? recorder, Action<Action> post, Func<double> now, Action<float>? onLevel = null,
        Action? onActivity = null, float maxInitialNoiseFloor = 1, Func<bool>? muted = null)
    {
        (this.recorder, this.post, this.now, this.onLevel, this.onActivity, this.muted) = (recorder, post, now, onLevel, onActivity, muted);
        recording = recorder?.Recording;
        meter = new(maxInitialNoiseFloor);
    }

    /// <summary>What the loudspeakers play is taken out of the sound before it comes here.</summary>
    public bool CancelsEcho { get; init; }
    /// <summary>In dBFS: softer than this is silence.</summary>
    public float Quietest { get; init; } = VoiceMeter.Quietest;
    public VoiceActivity Activity { get { lock (gate) return meter.Activity; } }
    /// <summary>More voice than a click or a cough.</summary>
    public bool HasMeaningfulSpeech => Activity.VoicedSeconds >= UtteranceEnd.ShortestSpeech.TotalSeconds - 0.001;
    /// <summary>Takes over from another microphone in the middle of something: what was heard there counts on.</summary>
    public void Continue(VoiceActivity heard) { lock (gate) meter.Activity = heard; }
    public void ForgetLoudest() { lock (gate) meter.Activity.Loudest = 0; }
    public bool HeardVoiceWithin(double seconds) { lock (gate) return now() - lastVoice < seconds; }

    /// <summary>Ignores every buffer from now on. Waits for one already being handed on.</summary>
    public void Close() { lock (delivery) lock (gate) closed = true; }

    /// <summary>The recording was taken; what still comes in is kept apart, for the end of the last word.</summary>
    public void BeginTail() { lock (delivery) tail = ([], new()); }
    public float[] TakeTail()
    {
        lock (delivery)
        {
            float[] audio = tail is { } t ? [.. t.Audio] : [];
            tail = null;
            return audio;
        }
    }

    public void Consume(ReadOnlySpan<float> interleaved, int channels, int rate)
    {
        if (channels < 1 || rate < 1 || interleaved.Length < channels) return;
        lock (delivery)
        {
            float[]? silence = muted?.Invoke() == true ? new float[interleaved.Length] : null;
            if (silence is not null) interleaved = silence;
            var windows = VoiceMeter.Levels(interleaved, channels, rate, Quietest);
            int? voicedFrame = null;
            float level;
            lock (gate)
            {
                if (closed) return;
                int offset = 0;
                foreach (var (raw, frames) in windows)
                {
                    // Muted windows would drag the noise floor to zero.
                    if (silence is not null) meter.Activity.Silence += (double)frames / rate;
                    else if (meter.Add(raw, (double)frames / rate))
                    {
                        lastVoice = now();
                        voicedFrame ??= offset;
                    }
                    // Fast attack, slower release: the meter jumps with speech and settles gently.
                    smoothed += (raw - smoothed) * (raw > smoothed ? 0.6f : 0.25f);
                    offset += frames;
                }
                level = Math.Max(0, smoothed + (Quietest - VoiceMeter.Quietest) / 50); // Shown on the usual scale.
            }
            if (tail is { } t)
            {
                t.Audio.AddRange(t.Resampler.Convert(interleaved, channels, rate));
                return;
            }
            recorder?.Record(interleaved, channels, rate, voicedFrame, recording);
            if (onLevel is not null) post(() => onLevel(level));
        }
        if (onActivity is not null) post(onActivity);
    }
}
