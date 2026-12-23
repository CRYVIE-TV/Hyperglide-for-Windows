using SherpaOnnx;
using Whisper.net;
using Whisper.net.LibraryLoader;
namespace Hyperglide.Voice;

/// <summary>A loaded speech model. The store calls it one decode at a time and never disposes it during one.</summary>
public interface IVoiceEngine : IDisposable
{
    /// <summary>What it runs on, for the bench: "CPU, 8 threads", "Vulkan".</summary>
    string Device { get; }
    /// <summary>16 kHz mono in, raw text out. The work runs off the calling thread.</summary>
    Task<string> DecodeAsync(float[] samples, string language, CancellationToken cancel);
}

public static class VoiceEngines
{
    /// <summary>Loads a model from its folder; takes seconds, call it off the UI thread.</summary>
    public static IVoiceEngine Load(VoiceAccuracy model, string folder) =>
        model == VoiceAccuracy.WhisperTurbo ? new WhisperEngine(folder) : new ParakeetEngine(folder);

    /// <summary>Physical-core-sized: hyper-threads and efficiency cores slow int8 inference down.</summary>
    internal static int Threads => Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    /// <summary>The CPU, without the runtime's habit of keeping every thread spinning for most of a second after each run: that cost
    /// 5 s of processor time for 50 ms of work. sherpa-onnx takes the options only from a file, and ends the process if it is missing.</summary>
    internal static string Cpu(string folder)
    {
        const string name = "runtime.cfg";
        try { File.WriteAllText(Path.Combine(folder, name), "SessionConfig.session.intra_op.allow_spinning=0\nSessionConfig.session.inter_op.allow_spinning=0\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "cpu"; }
        return "cpu:" + ParakeetEngine.Ansi(folder, name);
    }
}

/// <summary>Parakeet through sherpa-onnx, on the CPU. It finds the language itself.</summary>
internal sealed class ParakeetEngine : IVoiceEngine
{
    private readonly OfflineRecognizer recognizer;
    public string Device => $"CPU, {VoiceEngines.Threads} threads";

    public ParakeetEngine(string folder)
    {
        // The library reports a missing file by ending the process, so look first.
        foreach (var file in VoiceModelSpec.Parakeet.Files)
            if (!File.Exists(Path.Combine(folder, file.Name))) throw new FileNotFoundException(null, file.Name);
        var config = new OfflineRecognizerConfig();
        config.ModelConfig.Transducer.Encoder = Ansi(folder, "encoder.int8.onnx");
        config.ModelConfig.Transducer.Decoder = Ansi(folder, "decoder.int8.onnx");
        config.ModelConfig.Transducer.Joiner = Ansi(folder, "joiner.int8.onnx");
        config.ModelConfig.Tokens = Ansi(folder, "tokens.txt");
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.Provider = VoiceEngines.Cpu(folder);
        config.ModelConfig.NumThreads = VoiceEngines.Threads;
        recognizer = new(config);
        using var probe = recognizer.CreateStream();
        if (probe.Handle == 0) throw new InvalidDataException("the model couldn't be loaded");
    }

    /// <summary>The binding marshals paths as ANSI: a user name outside the code page needs the short path.</summary>
    internal static string Ansi(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        if (path.All(c => c < 128)) return path;
        var buffer = new char[1024];
        uint n = Native.GetShortPathName(path, buffer, (uint)buffer.Length);
        return n > 0 && n < buffer.Length ? new(buffer, 0, (int)n) : path;
    }

    /// <summary>Parakeet often returns nothing for a lone word after two quiet seconds, so a short utterance keeps half a second before
    /// its first voice. Longer speech is decoded whole: a soft beginning is worth more there.</summary>
    internal static float[] WithoutLongLead(float[] samples)
    {
        var meter = new VoiceMeter(0.2f);
        int at = 0, first = -1;
        foreach (var (level, frames) in VoiceMeter.Levels(samples, 1, Resampler.SpeechRate))
        {
            if (meter.Add(level, (double)frames / Resampler.SpeechRate) && first < 0) first = at;
            at += frames;
        }
        int start = first - Resampler.SpeechRate / 2;
        return start > 0 && meter.Activity.VoicedSeconds < 1.5 ? samples[start..] : samples;
    }

    public Task<string> DecodeAsync(float[] samples, string language, CancellationToken cancel) => Task.Run(() =>
    {
        samples = WithoutLongLead(samples);
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(Resampler.SpeechRate, samples);
        recognizer.Decode(stream);
        return stream.Result.Text;
    }, cancel);

    public void Dispose() => recognizer.Dispose();
}

/// <summary>Whisper through whisper.cpp: Vulkan on the graphics card, else the CPU.</summary>
internal sealed class WhisperEngine : IVoiceEngine
{
    private readonly WhisperFactory factory;
    private WhisperProcessor? processor;
    private string? language;
    public string Device { get; private set; } = "";

    static WhisperEngine() => RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];

    public WhisperEngine(string folder)
    {
        factory = WhisperFactory.FromPath(Path.Combine(folder, VoiceModelSpec.Whisper.Files[0].Name), new WhisperFactoryOptions { UseGpu = true, UseFlashAttention = true });
        Device = RuntimeOptions.LoadedLibrary?.ToString() ?? "?";
    }

    private WhisperProcessor Processor(string wanted)
    {
        if (processor is not null && language == wanted) return processor;
        processor?.Dispose();
        language = wanted;
        return processor = factory.CreateBuilder().WithLanguage(wanted).WithThreads(VoiceEngines.Threads).WithNoContext().WithNoSpeechThreshold(0.6f).WithProbabilities().Build();
    }

    public Task<string> DecodeAsync(float[] samples, string wanted, CancellationToken cancel) => Task.Run(async () =>
    {
        // Whisper wants at least a second; it pads the rest of its 30 s window itself.
        if (samples.Length < Resampler.SpeechRate * 11 / 10) Array.Resize(ref samples, Resampler.SpeechRate * 11 / 10);
        var text = new System.Text.StringBuilder();
        await foreach (var segment in Processor(wanted).ProcessAsync(samples, cancel).ConfigureAwait(false))
            if (segment.NoSpeechProbability < 0.8f || segment.Probability > 0.6f) text.Append(segment.Text);
        return text.ToString();
    }, cancel);

    public void Dispose()
    {
        processor?.Dispose();
        factory.Dispose();
    }
}
