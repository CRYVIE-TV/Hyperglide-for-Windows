namespace Hyperglide.Voice;

/// <summary>A recording that ends at once when the user mutes the microphone. UI thread.</summary>
internal sealed class WhileUnmuted : IDisposable
{
    private readonly AppSettings settings;
    private readonly CancellationToken cancel;
    private readonly CancellationTokenSource source;

    public WhileUnmuted(AppSettings settings, CancellationToken cancel)
    {
        if (settings.MicrophoneMuted) throw new SpeechException(SpeechProblem.MicrophoneMuted);
        (this.settings, this.cancel, source) = (settings, cancel, CancellationTokenSource.CreateLinkedTokenSource(cancel));
        settings.PropertyChanged += Changed;
    }
    public CancellationToken Token => source.Token;
    /// <summary>It ended because of that, not because the caller gave up.</summary>
    public bool WasMuted { get; private set; }

    private void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppSettings.MicrophoneMuted) || !settings.MicrophoneMuted || cancel.IsCancellationRequested) return;
        WasMuted = true;
        source.Cancel();
    }
    public void Dispose() { settings.PropertyChanged -= Changed; source.Dispose(); }
}
