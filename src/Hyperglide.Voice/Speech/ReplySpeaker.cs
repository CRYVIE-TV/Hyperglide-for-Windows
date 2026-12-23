using Hyperglide.Core;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.SpeechSynthesis;
namespace Hyperglide.Voice;

/// <summary>Reads the agent's replies aloud when "Speak replies" is on, in a voice for the reply's own language. As Jarvis it
/// reads sentence by sentence, so the first words come soon, and lets a reply finish before the next. UI thread.</summary>
public sealed class ReplySpeaker : IReplySpeaker, IDisposable
{
    /// <summary>The room and the sound buffers still carry the voice for a moment.</summary>
    private const double EchoSeconds = 0.3;
    private readonly AppSettings settings;
    private readonly RoutedOutput output;
    private readonly Func<string, string, Task<byte[]?>> synthesize;
    private readonly Func<double> now;
    private readonly Lock gate = new();
    private Reading? speaking;
    private string words = "";
    private double silentSince = double.NegativeInfinity, quietSince = double.NegativeInfinity;

    public ReplySpeaker(AppSettings settings, JarvisVoice? jarvis = null) : this(settings, new WasapiOutput(), async (text, language) =>
        (settings.JarvisMode && jarvis is not null ? await jarvis.SynthesizeAsync(text, language).ConfigureAwait(false) : null) ?? await SpeechVoices.SynthesizeAsync(text, language).ConfigureAwait(false), () => Environment.TickCount64 / 1000.0) { }
    internal ReplySpeaker(AppSettings settings, ISoundOutput output, Func<string, string, Task<byte[]?>> synthesize, Func<double> now)
    {
        (this.settings, this.output, this.synthesize, this.now) = (settings, new RoutedOutput(output), synthesize, now);
        settings.PropertyChanged += SettingsChanged;
    }

    private void SettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.SpeakReplies) && !settings.SpeakReplies) Stop();
    }

    /// <summary>Each piece of a reply just before it is heard. Any thread.</summary>
    internal event Action<byte[]>? Playing;

    /// <summary>For the sphere on the desktop: how the next piece swells, how far it has been heard, and that it was cut off. Not while he is
    /// heard on the phone. Any thread.</summary>
    public event Action<SoundShape>? Sounding;
    public event Action<double>? Heard;
    public event Action? Hushed;

    /// <summary>A reply is being read, or was a moment ago: what the microphone hears isn't the user. Any thread.</summary>
    public bool IsSpeaking { get { lock (gate) return speaking is not null || now() - silentSince < EchoSeconds; } }

    /// <summary>The voice is coming out of the speakers, or was a moment ago; not yet while the first words are being made. Any thread.</summary>
    public bool IsAudible { get { lock (gate) return speaking is { IsHeard: true } || now() - quietSince < EchoSeconds; } }

    /// <summary>What is being read or was read last, as far as it has been made. Any thread.</summary>
    public string Words { get { lock (gate) return words; } }

    /// <summary>Cuts off anything still being spoken; Jarvis finishes that first. Does nothing when replies are muted.</summary>
    public void Speak(string text) { if (settings.SpeakReplies || output.Call is not null) Say(output.Call?.Safe?.Invoke(text) ?? text, settings.JarvisMode || output.Call is not null); }

    /// <summary>From now on he is heard on the phone, also while replies are muted here; null brings him back.</summary>
    public CallAudio? Call { get => output.Call; set { if (output.Call == value) return; Stop(); output.Call = value; } }

    /// <summary>For the test in Settings: heard at once, also while replies are muted.</summary>
    public void Preview(string text) => Say(text, false);

    private void Say(string text, bool after)
    {
        var language = settings.JarvisMode ? JarvisVoice.CanRead(text) ? "en-GB" : "pl-PL" : ReplyLanguage.Of(text, VoiceLanguages.Locale(settings));
        IReadOnlyList<string> pieces = settings.JarvisMode ? SpokenText.Pieces(text, language) : string.IsNullOrWhiteSpace(text) ? [] : [text.Trim()];
        if (pieces.Count == 0) return;
        lock (gate)
            if (after && speaking is { } current)
            {
                foreach (var piece in pieces) current.Pending.Enqueue((piece, language));
                return;
            }
        Stop();
        var reading = new Reading();
        foreach (var piece in pieces) reading.Pending.Enqueue((piece, language));
        lock (gate) (speaking, words) = (reading, "");
        _ = Run(reading);
    }

    private sealed class Reading
    {
        public readonly CancellationTokenSource Cancel = new();
        /// <summary>Under the gate.</summary>
        public bool IsHeard;
        /// <summary>Under the gate.</summary>
        public readonly Queue<(string Text, string Language)> Pending = new();
    }

    private async Task Run(Reading reading)
    {
        Task<byte[]?>? ready = null;
        while (!reading.Cancel.IsCancellationRequested)
        {
            if ((ready ?? Next(reading, true)) is not { } current) return;
            ready = null;
            try
            {
                var wav = await current;
                if (reading.Cancel.IsCancellationRequested) return;
                ready = Next(reading, false); // Made while this one is heard.
                if (wav is null) continue;
                lock (gate) reading.IsHeard = true;
                Playing?.Invoke(wav);
                bool here = output.Call is null;
                if (here && Sounding is { } sounding) sounding(Loudness.Of(wav));
                await output.PlayAsync(wav, at => { if (here && !reading.Cancel.IsCancellationRequested) Heard?.Invoke(at); }, reading.Cancel.Token);
            }
            catch (Exception) { } // No voice, no sound: the reply is on screen anyway.
        }
    }

    /// <summary>The next piece being made. With none left, the reading ends in the same step, so nothing can be added to it unheard.</summary>
    private Task<byte[]?>? Next(Reading reading, bool endIfNone)
    {
        (string Text, string Language) piece;
        lock (gate)
            if (!reading.Pending.TryDequeue(out piece))
            {
                if (endIfNone) End(reading);
                return null;
            }
            else if (speaking == reading) words += " " + piece.Text;
        try { return synthesize(piece.Text, piece.Language); }
        catch (Exception e) { return Task.FromException<byte[]?>(e); }
    }

    private void End(Reading ended)
    {
        lock (gate)
        {
            if (speaking != ended) return;
            (speaking, silentSince) = (null, now());
            if (ended.IsHeard) quietSince = silentSince;
        }
    }

    public void Stop()
    {
        Reading? current;
        lock (gate) current = speaking;
        if (current is null) return;
        End(current);
        current.Cancel.Cancel();
        Hushed?.Invoke();
    }

    public void Dispose()
    {
        settings.PropertyChanged -= SettingsChanged;
        Stop();
    }
}

internal static class ReplyLanguage
{
    private static readonly HashSet<string> Polish = [.. "i w z na do nie się to jest że jak już ale po od za co są masz mam gotowe otwarto zrobione dla czy przez oraz albo".Split(' ')];
    private static readonly HashSet<string> English = [.. "the and is of a an you it in for with are was this that opened done your not have what".Split(' ')];

    /// <summary>"pl" or "en" when the text shows it, else the voice locale.</summary>
    public static string Of(string text, string locale)
    {
        int lead = PolishLead(text);
        return lead > 0 ? "pl-PL" : lead < 0 ? "en-US" : locale;
    }
    /// <summary>How much more the text looks Polish than English.</summary>
    public static int PolishLead(string text)
    {
        var words = TranscriptWords.Split(text);
        return words.Count(Polish.Contains) + words.Count(w => w.IndexOfAny([.. "ąćęłńśźż"]) >= 0) * 2 - words.Count(English.Contains);
    }
}

/// <summary>Windows' own voices, all offline: those of Settings › Speech first, then the older desktop ones, as a PC often has
/// a language in only one of the two.</summary>
internal static class SpeechVoices
{
    /// <summary>A WAV, or null when no voice speaks the language.</summary>
    public static Task<byte[]?> SynthesizeAsync(string text, string language) => Task.Run(async () =>
    {
        var modern = Best(SpeechSynthesizer.AllVoices, v => v.Language, language);
        if (modern is not null)
        {
            using var synthesizer = new SpeechSynthesizer { Voice = modern };
            synthesizer.Options.SpeakingRate = 1.1; // A touch quicker: replies are short status lines.
            using var stream = await synthesizer.SynthesizeTextToStreamAsync(text);
            var buffer = new byte[stream.Size];
            await stream.ReadAsync(buffer.AsBuffer(), (uint)buffer.Length, Windows.Storage.Streams.InputStreamOptions.None);
            return buffer;
        }
        using var desktop = new System.Speech.Synthesis.SpeechSynthesizer { Rate = 1 };
        var voice = Best(desktop.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo), v => v.Culture.Name, language);
        if (voice is null) return null;
        desktop.SelectVoice(voice.Name);
        using var wav = new MemoryStream();
        desktop.SetOutputToWaveStream(wav);
        desktop.Speak(text);
        desktop.SetOutputToNull();
        return wav.ToArray();
    });

    /// <summary>The exact locale first, then the same language.</summary>
    internal static T? Best<T>(IEnumerable<T> voices, Func<T, string> languageOf, string language) where T : class
    {
        var all = voices.ToList();
        string Base(string l) => l.Split('-', '_')[0].ToLowerInvariant();
        return all.FirstOrDefault(v => string.Equals(languageOf(v), language, StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault(v => Base(languageOf(v)) == Base(language));
    }
}
