using Hyperglide.Core;
using System.Diagnostics;
using NAudio.Wave;
namespace Hyperglide.Voice;

/// <summary>Debug mode: compares the speech models on recorded clips, never the microphone.</summary>
public static class TranscribeBench
{
    public sealed record ClipResult(string Name, double AudioSeconds, double DecodeSeconds, string Text, string? Reference, double? WordErrorRate);
    /// <param name="FirstCallSeconds">Building graphs and shaders.</param>
    public sealed record EngineResult(string Name, string Device, double LoadSeconds, double FirstCallSeconds, IReadOnlyList<ClipResult> Clips, string? Unavailable = null)
    {
        public double SpeedFactor => Clips.Sum(c => c.AudioSeconds) / Math.Max(1e-9, Clips.Sum(c => c.DecodeSeconds));
        public double? WordErrorRate => Clips.Where(c => c.Reference is not null).ToList() is { Count: > 0 } known
            && known.Select(c => Core.WordErrorRate.Counts(c.Reference!, c.Text)).ToList() is var counts ? (double)counts.Sum(c => c.Errors) / Math.Max(1, counts.Sum(c => c.Words)) : null;
    }

    /// <summary>16 kHz mono from a .wav, .aiff, .mp3, .m4a, .wma or .flac file.</summary>
    public static float[] ReadAudio(string path)
    {
        using WaveStream reader = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) ? new WaveFileReader(path) : new MediaFoundationReader(path);
        var resampler = new Resampler();
        var audio = new List<float>();
        var buffer = new byte[Math.Max(reader.WaveFormat.BlockAlign, reader.WaveFormat.AverageBytesPerSecond / reader.WaveFormat.BlockAlign * reader.WaveFormat.BlockAlign)];
        for (int n; (n = reader.Read(buffer, 0, buffer.Length)) > 0;)
            audio.AddRange(resampler.Convert(Pcm.ToFloat(buffer.AsSpan(0, n), reader.WaveFormat), reader.WaveFormat.Channels, reader.WaveFormat.SampleRate));
        audio.AddRange(resampler.Convert(new float[reader.WaveFormat.SampleRate / 100 * reader.WaveFormat.Channels], reader.WaveFormat.Channels, reader.WaveFormat.SampleRate));
        return [.. audio];
    }

    /// <summary>Transcribes the files with an installed model. A .txt next to a file is its reference transcript.</summary>
    public static async Task<EngineResult> RunAsync(VoiceAccuracy model, IEnumerable<string> files, string locale, string? modelsRoot = null)
    {
        var spec = VoiceModelSpec.For(model);
        var installer = new ModelInstaller(modelsRoot ?? Path.Combine(ProductName.DataFolder, "Models"));
        EngineResult Unavailable(string why) => new(spec.DisplayName, "", 0, 0, [], why);
        if (!installer.IsInstalled(spec)) return Unavailable("not installed");
        if (VoiceLanguages.For(locale, model) is not { } language) return Unavailable("no support for " + locale);
        try
        {
            var watch = Stopwatch.StartNew();
            using var engine = await Task.Run(() => VoiceEngines.Load(model, installer.FolderOf(spec))).ConfigureAwait(false);
            double load = watch.Elapsed.TotalSeconds;
            watch.Restart();
            await engine.DecodeAsync(new float[Resampler.SpeechRate], language, default).ConfigureAwait(false);
            double first = watch.Elapsed.TotalSeconds;
            var clips = new List<ClipResult>();
            foreach (var file in files)
            {
                var audio = ReadAudio(file);
                watch.Restart();
                var raw = await engine.DecodeAsync(audio, language, default).ConfigureAwait(false);
                double seconds = watch.Elapsed.TotalSeconds;
                var text = HallucinationGuard.Clean(ScriptGuard.Latinized(raw, language), VoiceMeter.VoicedSeconds(audio));
                var txt = Path.ChangeExtension(file, ".txt");
                var reference = File.Exists(txt) ? File.ReadAllText(txt).Trim() : null;
                clips.Add(new(Path.GetFileNameWithoutExtension(file), (double)audio.Length / Resampler.SpeechRate, seconds, text, reference, reference is null ? null : Core.WordErrorRate.Rate(reference, text)));
            }
            return new(spec.DisplayName, engine.Device, load, first, clips);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or DllNotFoundException or System.Runtime.InteropServices.COMException) { return Unavailable(e.Message); }
    }

    private static readonly string[] Extensions = [".wav", ".aiff", ".aif", ".mp3", ".m4a", ".wma", ".flac"];

    /// <summary>`--transcribe-bench &lt;file or folder&gt; [--locale pl-PL] [--verbose]`. Returns the exit code.</summary>
    public static async Task<int> MainAsync(IReadOnlyList<string> arguments, TextWriter output)
    {
        string? After(string name) => arguments.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        var path = After("--transcribe-bench");
        if (path is null || !File.Exists(path) && !Directory.Exists(path))
        {
            output.WriteLine("usage: --transcribe-bench <file or folder> [--locale pl-PL] [--verbose]");
            return 2;
        }
        string[] files = File.Exists(path) ? [path] : [.. Directory.GetFiles(path).Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())).Order()];
        if (files.Length == 0) { output.WriteLine("No audio files in " + path); return 2; }
        foreach (var model in Enum.GetValues<VoiceAccuracy>())
        {
            var r = await RunAsync(model, files, After("--locale") ?? "en-US").ConfigureAwait(false);
            if (r.Unavailable is not null) { output.WriteLine($"{r.Name}: {r.Unavailable}"); continue; }
            var times = r.Clips.Select(c => c.DecodeSeconds).Order().ToList();
            output.WriteLine(FormattableString.Invariant($"{r.Name} ({r.Device}): load {r.LoadSeconds:F2} s, first call {r.FirstCallSeconds:F2} s, median {times[times.Count / 2] * 1000:F0} ms, max {times[^1] * 1000:F0} ms, {r.SpeedFactor:F0}x real time, WER {r.WordErrorRate?.ToString("P1", System.Globalization.CultureInfo.InvariantCulture) ?? "n/a"}"));
            if (arguments.Contains("--verbose"))
                foreach (var c in r.Clips) output.WriteLine(FormattableString.Invariant($"  {c.Name} {c.AudioSeconds:F1} s, {c.DecodeSeconds * 1000:F0} ms, {c.WordErrorRate:P0}: {c.Text}"));
        }
        return 0;
    }
}
