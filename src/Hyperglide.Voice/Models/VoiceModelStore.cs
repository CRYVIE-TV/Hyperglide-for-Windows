using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>What the store takes from outside; tests replace it.</summary>
public sealed class VoiceModelStoreOptions
{
    /// <summary>Default: %LOCALAPPDATA%\Hyperglide\Models.</summary>
    public string? Root { get; init; }
    public HttpMessageHandler? Http { get; init; }
    public Func<VoiceAccuracy, string, Task<IVoiceEngine>>? Loader { get; init; }
    public Func<VoiceAccuracy, bool>? IsInstalled { get; init; }
    /// <summary>Waits out the time a transcript may take.</summary>
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }
}

/// <summary>The local speech models: installing them, and one loaded at a time. UI thread; the work runs off it.
/// <para><see cref="State"/>: Ready means installed and usable. The selected model loads in the background on
/// <see cref="Prepare"/> (Preparing) or at first use; another installed model stays Ready on disk.</para></summary>
public sealed class VoiceModelStore : IVoiceModelStore, IDisposable
{
    private static readonly VoiceAccuracy[] All = Enum.GetValues<VoiceAccuracy>();
    private readonly AppSettings settings;
    private readonly ModelInstaller installer;
    private readonly Func<VoiceAccuracy, string, Task<IVoiceEngine>> loader;
    private readonly Func<VoiceAccuracy, bool> isInstalled;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly Dictionary<VoiceAccuracy, VoiceModelState> states = [];
    private readonly Dictionary<VoiceAccuracy, CancellationTokenSource> downloads = [];
    /// <summary>Held by whoever uses or replaces the engine.</summary>
    private readonly TurnGate engineGate = new();
    private IVoiceEngine? engine;
    private VoiceAccuracy? loadedModel;
    private (VoiceAccuracy Model, Task<bool> Task)? loading;
    private bool disposed;

    public event Action? Changed;

    public VoiceModelStore(AppSettings settings, VoiceModelStoreOptions? options = null)
    {
        this.settings = settings;
        installer = new(options?.Root ?? Path.Combine(ProductName.DataFolder, "Models"), options?.Http);
        loader = options?.Loader ?? ((model, folder) => Task.Run(() => VoiceEngines.Load(model, folder)));
        isInstalled = options?.IsInstalled ?? (m => installer.IsInstalled(VoiceModelSpec.For(m)));
        delay = options?.Delay ?? Task.Delay;
        foreach (var model in All) states[model] = OnDisk(model);
        settings.PropertyChanged += SettingsChanged;
    }

    private void SettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.VoiceAccuracy) && loadedModel is not null) Prepare(); // A model in use is swapped at once.
    }

    private VoiceModelState OnDisk(VoiceAccuracy model) => new(isInstalled(model) ? VoiceModelPhase.Ready : VoiceModelPhase.NotInstalled);
    private void Set(VoiceAccuracy model, VoiceModelState state)
    {
        if (states[model] == state) return;
        states[model] = state;
        Changed?.Invoke();
    }

    public VoiceModelState State(VoiceAccuracy model) => states[model];
    public string SizeText(VoiceAccuracy model) =>
        L10n.Format("voice.model.size", Math.Round(VoiceModelSpec.For(model).Download.Size / 1e6 / 10) * 10);
    /// <summary>In memory: the first transcript doesn't wait.</summary>
    public bool IsLoaded(VoiceAccuracy model) => loadedModel == model && engine is not null;
    public bool IsInstalled(VoiceAccuracy model) => states[model].Phase is VoiceModelPhase.Ready or VoiceModelPhase.Preparing || isInstalled(model);
    /// <summary>What the loaded model runs on, or null.</summary>
    public string? Device => engine?.Device;

    public async Task DownloadAsync(VoiceAccuracy model)
    {
        if (downloads.ContainsKey(model) || states[model].Phase == VoiceModelPhase.Preparing) return;
        if (!isInstalled(model))
        {
            using var cancel = new CancellationTokenSource();
            downloads[model] = cancel;
            Set(model, new(VoiceModelPhase.Downloading));
            var context = SynchronizationContext.Current;
            void Post(Action action) { if (context is null) action(); else context.Post(_ => action(), null); }
            int shown = 0;
            try
            {
                await installer.InstallAsync(VoiceModelSpec.For(model), fraction =>
                {
                    int percent = (int)(fraction * 100);
                    if (Interlocked.Exchange(ref shown, percent) == percent) return;
                    Post(() => { if (downloads.GetValueOrDefault(model) == cancel && states[model].Phase == VoiceModelPhase.Downloading) Set(model, new(VoiceModelPhase.Downloading, fraction)); });
                }, () => Post(() => { if (downloads.GetValueOrDefault(model) == cancel) Set(model, new(VoiceModelPhase.Preparing)); }), cancel.Token);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                downloads.Remove(model);
                Set(model, OnDisk(model));
                return;
            }
            catch (Exception e)
            {
                downloads.Remove(model);
                Set(model, new(VoiceModelPhase.Failed, 0, e is VoiceModelException ? e.Message : L10n.Tr("voice.model.failed.generic")));
                return;
            }
            downloads.Remove(model);
        }
        Set(model, new(VoiceModelPhase.Ready));
        if (settings.VoiceAccuracy == model) await LoadAsync(model);
    }

    /// <summary>What was downloaded so far is kept, and the next download goes on from there.</summary>
    public void CancelDownload(VoiceAccuracy model)
    {
        if (downloads.GetValueOrDefault(model) is { } cancel) cancel.Cancel();
    }

    public void Delete(VoiceAccuracy model)
    {
        CancelDownload(model);
        if (downloads.ContainsKey(model)) return; // It ends on its own; what it had can be continued or deleted then.
        _ = DeleteAsync(model);
    }

    internal async Task DeleteAsync(VoiceAccuracy model)
    {
        if (loading is { } l && l.Model == model) await l.Task;
        await engineGate.WaitAsync(); // A model file in use can't be deleted.
        try
        {
            if (loadedModel == model) Unload();
            await Task.Run(() => installer.Delete(VoiceModelSpec.For(model)));
            Set(model, OnDisk(model));
        }
        catch (VoiceModelException e) { Set(model, new(VoiceModelPhase.Failed, 0, e.Message)); }
        finally { engineGate.Release(); }
    }

    private void Unload()
    {
        engine?.Dispose();
        (engine, loadedModel) = (null, null);
    }

    public void Prepare() => _ = LoadAsync(settings.VoiceAccuracy);

    /// <summary>True once the model is in memory. Loads run one after another; a model that is no longer selected is dropped.</summary>
    internal Task<bool> LoadAsync(VoiceAccuracy model)
    {
        if (disposed) return Task.FromResult(false);
        if (loading is { } running && running.Model == model) return running.Task;
        if (IsLoaded(model)) return Task.FromResult(true);
        if (downloads.ContainsKey(model) || !isInstalled(model)) return Task.FromResult(false);
        var task = Load(model, loading?.Task);
        if (!task.IsCompleted) loading = (model, task);
        return task;
    }

    private async Task<bool> Load(VoiceAccuracy model, Task? previous)
    {
        Set(model, new(VoiceModelPhase.Preparing));
        await Task.Yield();
        if (previous is not null) await previous;
        await engineGate.WaitAsync();
        IVoiceEngine? fresh = null;
        try
        {
            if (disposed || settings.VoiceAccuracy != model && loadedModel == settings.VoiceAccuracy) { Set(model, OnDisk(model)); return false; }
            Unload(); // First: two models never share the memory.
            fresh = await loader(model, installer.FolderOf(VoiceModelSpec.For(model)));
            // The first decode builds graphs and shaders; nobody should wait for that while speaking.
            await fresh.DecodeAsync(new float[Resampler.SpeechRate], "en", CancellationToken.None);
            if (disposed) { fresh.Dispose(); return false; }
            (engine, loadedModel) = (fresh, model);
            Set(model, new(VoiceModelPhase.Ready));
            return true;
        }
        catch (Exception)
        {
            fresh?.Dispose();
            Set(model, new(VoiceModelPhase.Failed, 0, L10n.Tr("voice.model.failed.generic")));
            return false;
        }
        finally
        {
            engineGate.Release();
            if (loading?.Model == model) loading = null;
        }
    }

    /// <summary>The selected model's text for finished audio. The decoder can't be interrupted: after the timeout it runs on, unheard.</summary>
    internal async Task<ModelTranscript> TranscribeAsync(float[] samples, string language, TimeSpan timeout, TimeSpan? loadTimeout = null)
    {
        if (samples.Length == 0) return new ModelTranscript.AudioUnavailable();
        var model = settings.VoiceAccuracy;
        if (!IsLoaded(model))
        {
            // Speech recorded while the model still loads isn't lost.
            using var limit = new CancellationTokenSource();
            var load = LoadAsync(model);
            var first = await Task.WhenAny(load, delay(loadTimeout ?? TimeSpan.FromSeconds(40), limit.Token));
            limit.Cancel();
            if (first != load || !await load) return new ModelTranscript.NotReady();
        }
        if (VoiceLanguages.For(language, model) is not { } code) return new ModelTranscript.Failed("unsupported language");
        using var cancel = new CancellationTokenSource();
        var work = DecodeAsync(samples, code, false, cancel.Token);
        var done = await Task.WhenAny(work, delay(timeout, cancel.Token));
        cancel.Cancel();
        return done == work ? await work ?? new ModelTranscript.NotReady() : new ModelTranscript.TimedOut();
    }

    /// <summary>For live words: null at once when the engine is busy or not loaded.</summary>
    internal async Task<string?> TryDecodeLiveAsync(float[] samples, string language)
    {
        var model = settings.VoiceAccuracy;
        if (!IsLoaded(model) || VoiceLanguages.For(language, model) is not { } code) return null;
        return await DecodeAsync(samples, code, true, CancellationToken.None) is ModelTranscript.Text text ? text.Value : null;
    }

    private async Task<ModelTranscript?> DecodeAsync(float[] samples, string language, bool onlyIfFree, CancellationToken cancel)
    {
        try
        {
            if (!onlyIfFree) await engineGate.WaitAsync(cancel);
            else if (!engineGate.TryEnter()) return null;
        }
        catch (OperationCanceledException) { return new ModelTranscript.TimedOut(); }
        try
        {
            if (engine is not { } current) return new ModelTranscript.NotReady();
            var text = await current.DecodeAsync(samples, language, CancellationToken.None);
            if (ScriptGuard.IsForeign(text, language))
            {
                // More room around a short word often settles the language.
                var padded = new float[samples.Length + Resampler.SpeechRate];
                samples.CopyTo(padded, Resampler.SpeechRate / 2);
                var first = ScriptGuard.Latinized(text, language);
                text = ScriptGuard.Latinized(await current.DecodeAsync(padded, language, CancellationToken.None), language);
                // Or the second reading loses the word: "Джарвис" the first time, nothing the second.
                if (!text.Any(char.IsLetterOrDigit) || WakeWord.After(first, WakeSensitivity.Normal) is not null && WakeWord.After(text, WakeSensitivity.Normal) is null) text = first;
            }
            return new ModelTranscript.Text(HallucinationGuard.Clean(text, VoiceMeter.VoicedSeconds(samples)));
        }
        catch (Exception) { return new ModelTranscript.Failed("local decoding failed"); }
        finally { engineGate.Release(); }
    }

    /// <summary>Ends downloads and frees the model once its last decode is through.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        settings.PropertyChanged -= SettingsChanged;
        foreach (var cancel in downloads.Values) cancel.Cancel();
        if (engineGate.TryEnter()) { Unload(); engineGate.Release(); }
        else _ = UnloadLater();
        async Task UnloadLater() { await engineGate.WaitAsync(); Unload(); engineGate.Release(); }
    }

    /// <summary>First come, first served, all on the UI thread.</summary>
    private sealed class TurnGate
    {
        private readonly Queue<TaskCompletionSource> waiting = [];
        private bool taken;
        public bool TryEnter() => !taken && (taken = true);
        public Task WaitAsync(CancellationToken cancel = default)
        {
            if (cancel.IsCancellationRequested) return Task.FromCanceled(cancel);
            if (TryEnter()) return Task.CompletedTask;
            var turn = new TaskCompletionSource();
            waiting.Enqueue(turn);
            if (cancel.CanBeCanceled) cancel.Register(() => turn.TrySetCanceled(cancel));
            return turn.Task;
        }
        public void Release()
        {
            while (waiting.TryDequeue(out var next)) if (next.TrySetResult()) return;
            taken = false;
        }
    }
}
