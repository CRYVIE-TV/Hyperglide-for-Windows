using SherpaOnnx;
namespace Hyperglide.Voice;

/// <summary>The voice of Jarvis: a British one of Kokoro, made on this PC, with <see cref="JarvisSound"/>. It speaks only English and
/// isn't a copy of the films' actors. UI thread, except <see cref="SynthesizeAsync"/>.</summary>
public sealed class JarvisVoice : IJarvisVoice, IDisposable
{
    /// <summary>"bm_daniel" in the model's table.</summary>
    private const int Speaker = 24;
    private readonly AppSettings settings;
    private readonly ModelInstaller installer;
    /// <summary>Held by whoever uses or replaces the engine.</summary>
    private readonly SemaphoreSlim gate = new(1, 1);
    private (OfflineTts Tts, EnglishPhonemes Phonemes)? engine;
    private CancellationTokenSource? download;
    private volatile bool disposed, deleting;

    public event Action? Changed;
    public VoiceModelState State { get; private set; }
    public string SizeText => L10n.Format("voice.model.size", Math.Round(VoiceModelSpec.Kokoro.Download.Size / 1e6 / 10) * 10);

    public JarvisVoice(AppSettings settings, string? root = null, HttpMessageHandler? http = null)
    {
        this.settings = settings;
        installer = new(root ?? Path.Combine(ProductName.DataFolder, "Models"), http);
        State = OnDisk();
        settings.PropertyChanged += SettingsChanged;
    }

    private void SettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(AppSettings.JarvisMode) or nameof(AppSettings.SpeakReplies))) return;
        if (IsWanted) Prepare(); else _ = UnloadAsync();
    }

    /// <summary>He speaks only while replies are read aloud; otherwise the model would fill the memory unheard.</summary>
    private bool IsWanted => settings.JarvisMode && settings.SpeakReplies;

    private VoiceModelState OnDisk() => new(installer.IsInstalled(VoiceModelSpec.Kokoro) ? VoiceModelPhase.Ready : VoiceModelPhase.NotInstalled);
    private void Set(VoiceModelState state)
    {
        if (State == state) return;
        State = state;
        Changed?.Invoke();
    }

    public async Task DownloadAsync()
    {
        if (download is not null || State.Phase == VoiceModelPhase.Ready) return;
        using var cancel = download = new();
        Set(new(VoiceModelPhase.Downloading));
        var context = SynchronizationContext.Current;
        void Post(VoiceModelState state)
        {
            void Show() { if (download == cancel) Set(state); }
            if (context is null) Show(); else context.Post(_ => Show(), null);
        }
        int shown = 0;
        VoiceModelState end;
        try
        {
            await installer.InstallAsync(VoiceModelSpec.Kokoro, fraction =>
            {
                int percent = (int)(fraction * 100);
                if (Interlocked.Exchange(ref shown, percent) != percent) Post(new(VoiceModelPhase.Downloading, fraction));
            }, () => Post(new(VoiceModelPhase.Preparing)), cancel.Token);
            end = new(VoiceModelPhase.Ready);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { end = OnDisk(); }
        catch (Exception e) { end = new(VoiceModelPhase.Failed, 0, e is VoiceModelException ? e.Message : L10n.Tr("voice.model.failed.generic")); }
        download = null;
        if (disposed) return;
        Set(end);
        Prepare();
    }

    /// <summary>Whether he can read the text. English is taken for granted, for he is told to speak it: a few Polish names change nothing.</summary>
    public static bool CanRead(string text) => ReplyLanguage.PolishLead(text) <= 2;
    /// <summary>The same for the app's own messages, which come in the language of the interface: a short Polish one shows no sign of
    /// being Polish, so it has to look English.</summary>
    public static bool CanReadMessage(string text) => ReplyLanguage.PolishLead(text) < (L10n.Culture.TwoLetterISOLanguageName == "en" ? 1 : 0);

    /// <summary>What was downloaded so far is kept, and the next download goes on from there.</summary>
    public void CancelDownload() => download?.Cancel();

    public void Delete()
    {
        if (download is not null) CancelDownload(); else _ = DeleteAsync();
    }
    internal async Task DeleteAsync()
    {
        if (deleting) return;
        deleting = true; // Nothing may load the voice again meanwhile.
        await UnloadAsync(); // A file in use can't be deleted.
        try { await Task.Run(() => installer.Delete(VoiceModelSpec.Kokoro)); Set(OnDisk()); }
        catch (VoiceModelException e) { Set(new(VoiceModelPhase.Failed, 0, e.Message)); }
        finally { deleting = false; }
    }

    /// <summary>Loads an installed voice in the background and says a word unheard, so the first reply doesn't wait.</summary>
    public void Prepare() { if (IsWanted && State.Phase == VoiceModelPhase.Ready) _ = SynthesizeAsync("Very good, sir.", "en"); }

    /// <summary>A WAV, or null when the voice isn't installed, the text isn't English or something fails: another voice reads then. Any thread.</summary>
    public async Task<byte[]?> SynthesizeAsync(string text, string language)
    {
        if (disposed || State.Phase != VoiceModelPhase.Ready || !language.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return null;
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed || deleting) return null;
            return await Task.Run(() =>
            {
                var (tts, phonemes) = engine ??= Load(installer.FolderOf(VoiceModelSpec.Kokoro));
                int[] said = [.. phonemes.Of(text).EnumerateRunes().Select(r => r.Value)];
                if (said.Length == 0) return null;
                var audio = tts.GenerateWithConfig(text, new() { Sid = Speaker, Speed = 1.05f, SilenceScale = 0.2f, PhonemeCodepoints = [said] }, null);
                return audio.NumSamples > 0 ? WavFile.Encode(JarvisSound.Apply(audio.Samples, audio.SampleRate).AsSpan(), audio.SampleRate) : null;
            }).ConfigureAwait(false);
        }
        catch (Exception) { return null; }
        finally { gate.Release(); }
    }

    private static (OfflineTts, EnglishPhonemes) Load(string folder)
    {
        // The library reports a missing file by ending the process, so look first.
        foreach (var file in VoiceModelSpec.Kokoro.Files)
            if (!File.Exists(Path.Combine(folder, file.Name))) throw new FileNotFoundException(null, file.Name);
        string At(string name) => ParakeetEngine.Ansi(folder, name);
        var config = new OfflineTtsConfig();
        config.Model.Kokoro.Model = At("model.onnx");
        config.Model.Kokoro.Voices = At("voices.bin");
        config.Model.Kokoro.Tokens = At("tokens.txt");
        config.Model.Kokoro.Lexicon = At("lexicon-gb-en.txt");
        config.Model.Provider = VoiceEngines.Cpu(folder);
        config.Model.NumThreads = VoiceEngines.Threads;
        return (new(config), new(Path.Combine(folder, "lexicon-gb-en.txt")));
    }

    private async Task UnloadAsync()
    {
        await gate.WaitAsync();
        engine?.Tts.Dispose();
        engine = null;
        gate.Release();
    }

    /// <summary>Ends a download, and frees the voice once its last sentence is made.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        settings.PropertyChanged -= SettingsChanged;
        download?.Cancel();
        _ = UnloadAsync();
    }
}
