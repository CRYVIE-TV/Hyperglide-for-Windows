using Hyperglide.Backends;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings;

/// <summary>Everything the settings and the setup window use. The app makes one and gives it to both.</summary>
public sealed record SettingsServices(AppSettings Settings, ISecretStore Secrets, AiModels Models, ShortcutCenter Shortcuts, IVoiceModelStore VoiceModels,
    IMicrophoneCheck Microphone, IPermissionsProviding Permissions, ILoginItem LoginItem)
{
    public APIKeyStore Keys => Models.Keys;
    /// <summary>Address, password; null = connected, else what is wrong.</summary>
    public Func<string, string, CancellationToken, Task<string?>> TestObs { get; init; } = ObsConnection.TestAsync;
    public Action<string> OpenLink { get; init; } = Ui.Open;
    /// <summary>Opens the setup window from About.</summary>
    public Action? ShowOnboarding { get; init; }
}
