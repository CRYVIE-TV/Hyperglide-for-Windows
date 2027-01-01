namespace Hyperglide.Voice;

public sealed record ModelFile(string Name, long Size, string Sha256);

/// <summary>One downloadable model: a single file at <see cref="Url"/>, several files in the folder <see cref="Url"/>,
/// or a .tar.bz2 <see cref="Archive"/> whose <see cref="Files"/> are kept.
/// <para>Pin a revision in the address. The files of a GitHub release can be replaced under the same address, and then no checksum here fits any more.</para></summary>
public sealed record VoiceModelSpec(VoiceAccuracy? Model, string DisplayName, string Folder, Uri Url, ModelFile? Archive,
    ValueList<ModelFile> Files, string License, string Source)
{
    /// <summary>What is fetched, in this order.</summary>
    public IReadOnlyList<(Uri Url, ModelFile File)> Downloads =>
        Archive is not null ? [(Url, Archive)] : Files.Count == 1 ? [(Url, Files[0])] : [.. Files.Select(f => (new Uri(Url, f.Name), f))];
    public long DownloadSize => Downloads.Sum(d => d.File.Size);

    /// <summary>NVIDIA Parakeet TDT 0.6b v3, int8 ONNX export by the sherpa-onnx project, at a pinned revision.</summary>
    public static readonly VoiceModelSpec Parakeet = new(VoiceAccuracy.ParakeetV3, "Parakeet TDT v3", "parakeet-tdt-0.6b-v3-int8",
        new("https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/resolve/47ae16ffe8296c615b38407145d645adf5f9e8c0/"), null,
        [
            new("encoder.int8.onnx", 653_312_901, "269c3819b33395c9a85b68afa6378d76cb52ccb2f38cb9e657285c23e0a1ebe8"),
            new("decoder.int8.onnx", 11_845_274, "0222a86147299d4dee90edf95b6d13827edb42ad8b7c9cf0b2582f030937c0b5"),
            new("joiner.int8.onnx", 6_355_277, "cbd02f3696e9944970111fb439d9c3fd365a80374565f13f2b9c7007d253fc98"),
            new("tokens.txt", 93_939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
        ], "CC-BY-4.0", "https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3");

    private static readonly ModelFile WhisperFile = new("ggml-large-v3-turbo-q5_0.bin", 574_041_195, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2");
    /// <summary>OpenAI Whisper large-v3-turbo, q5_0 GGML by the whisper.cpp project, at a pinned revision.</summary>
    public static readonly VoiceModelSpec Whisper = new(VoiceAccuracy.WhisperTurbo, "Whisper large-v3-turbo", "whisper-large-v3-turbo-q5_0",
        new("https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-large-v3-turbo-q5_0.bin"),
        null, [WhisperFile], "MIT", "https://huggingface.co/openai/whisper-large-v3-turbo");

    /// <summary>Kokoro 82M v1.0, which speaks instead of listening; ONNX export by the sherpa-onnx project, at a pinned revision.</summary>
    public static readonly VoiceModelSpec Kokoro = new(null, "Kokoro 82M", "kokoro-multi-lang-v1_0",
        new("https://huggingface.co/csukuangfj/kokoro-multi-lang-v1_0/resolve/f7b96bb6bef5c5da4d3aa4f4e0498fbbf62dc78b/"), null,
        [
            new("model.onnx", 325_560_556, "b40f62b166ac8164b0627ef48a0b358eda0985e272fb03ef5252e7206305da11"),
            new("voices.bin", 28_200_960, "1c5a5b983d3d50d8586d437a51f3faa2da7919ce76a013c081e65671a3447c29"),
            new("lexicon-gb-en.txt", 6_366_635, "c4cbb37316f62210dff52718a7afcaae24f50c032cc75ab47ae67b831d1049e7"),
            new("tokens.txt", 687, "6ebb6bb288f20f3ae8d004d3c2ca27697da27c037d75e81a60e2a6a663f95425"),
            new("LICENSE", 11_358, "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30"),
        ], "Apache-2.0", "https://huggingface.co/hexgrad/Kokoro-82M");

    private static readonly ModelFile VoicesFile = new("campplus_zh_en_16k_advanced.onnx", 28_281_165, "53cab20ba8f2eb2f6e2d89ecc18e88ef3222169b61b4419cbc13666744a4574b");
    /// <summary>CAM++ of 3D-Speaker, which tells voices apart; ONNX export by the sherpa-onnx project.</summary>
    public static readonly VoiceModelSpec Voices = new(null, "CAM++", "campplus-zh-en-advanced",
        new("https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/3dspeaker_speech_campplus_sv_zh_en_16k-common_advanced.onnx"),
        null, [VoicesFile], "Apache-2.0", "https://modelscope.cn/models/iic/speech_campplus_sv_zh_en_16k-common_advanced");

    public static VoiceModelSpec For(VoiceAccuracy model) => model == VoiceAccuracy.WhisperTurbo ? Whisper : Parakeet;
}
