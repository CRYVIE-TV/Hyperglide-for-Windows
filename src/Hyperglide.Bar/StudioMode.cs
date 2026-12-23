using System.ComponentModel;
using System.Text.Json;
namespace Hyperglide.Bar;

/// <summary>Preferences the shared settings file has no field for: %LOCALAPPDATA%\Hyperglide\bar.json. A null path never writes.</summary>
public sealed class BarPreferences
{
    private sealed record Data(bool HybridBar = true, bool PushToTalkSounds = true, bool? Animations = null);
    private readonly string? path;
    private Data data = new();
    public event Action? Changed;

    public BarPreferences(string? path = null)
    {
        this.path = path;
        try { if (path is not null && File.Exists(path)) data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) ?? data; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
    }
    public static string DefaultPath => Path.Combine(ProductName.DataFolder, "bar.json");

    /// <summary>Hybrid (upstream's default): the reply stays above the field, history on demand. Classic: history while focused.</summary>
    public bool HybridBar { get => data.HybridBar; set => Put(data with { HybridBar = value }); }
    public bool PushToTalkSounds { get => data.PushToTalkSounds; set => Put(data with { PushToTalkSounds = value }); }

    /// <summary>The bar's animations. Until the user picks, they follow Windows' own "Animation effects".</summary>
    public bool Animations { get => data.Animations ?? System.Windows.SystemParameters.ClientAreaAnimation; set => Put(data with { Animations = value }); }
    internal bool? AnimationsChoice => data.Animations;

    private void Put(Data next)
    {
        if (next == data) return;
        data = next;
        if (path is not null)
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(data));
                FileRetry.Replace(path + ".tmp", path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Still applies until exit.
        Changed?.Invoke();
    }
}

/// <summary>Presentation mode, capture consent and push-to-talk cues, shared by the bar, the overlay and the tray.</summary>
public sealed class StudioMode
{
    private readonly AppSettings settings;
    private readonly BarPreferences preferences;
    private bool isRecording, showBarInCapture;

    public StudioMode(AppSettings settings, BarPreferences? preferences = null)
    {
        this.settings = settings;
        this.preferences = preferences ?? new();
        settings.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppSettings.PresentationMode)) Changed?.Invoke(); };
    }
    /// <summary>Raised on the UI thread after any of the values changed.</summary>
    public event Action? Changed;

    public bool IsManual { get => settings.PresentationMode; set => settings.PresentationMode = value; }
    /// <summary>Set by the app while OBS records.</summary>
    public bool IsRecording { get => isRecording; set { if (isRecording != value) { isRecording = value; Changed?.Invoke(); } } }
    public bool IsActive => IsManual || IsRecording;
    /// <summary>Session-only consent to show the command bar in recordings. Never saved.</summary>
    public bool ShowBarInCapture { get => showBarInCapture; set { if (showBarInCapture != value) { showBarInCapture = value; Changed?.Invoke(); } } }
    public bool SoundsEnabled { get => preferences.PushToTalkSounds; set => preferences.PushToTalkSounds = value; }
    /// <summary>Cues never leak into recordings.</summary>
    public bool ShouldPlayCues => SoundsEnabled && !IsActive;
}

/// <summary>The overlay announces every point the agent's pointer heads for, before the click, so the bar lets those
/// clicks through to the app below it.</summary>
public static class AgentPointer
{
    public static event Action<PointD, double>? WillMove;
    internal static void Announce(PointD point, double seconds) => WillMove?.Invoke(point, seconds);
}
