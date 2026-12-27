using Hyperglide.Backends;
using Hyperglide.Core;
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
    /// <summary>The voice of Jarvis, and saying a sentence with it. Null: his card isn't shown.</summary>
    public IJarvisVoice? Jarvis { get; init; }
    public Action? TestJarvis { get; init; }
    /// <summary>Knowing the user by voice. Null: its card isn't shown.</summary>
    public IOwnerVoice? Owner { get; init; }
    /// <summary>Access from the phone.</summary>
    public IPhoneCenter? Phone { get; init; }
    /// <summary>Calling the user's phone. Null: its card isn't shown.</summary>
    public IPhoneCalls? Calls { get; init; }
    /// <summary>Jarvis's own mailbox. Null: its card isn't shown.</summary>
    public IMailbox? Mail { get; init; }
    /// <summary>Erases what was remembered of conversations. Null: the card isn't shown.</summary>
    public Action? ForgetConversations { get; init; }
    /// <summary>What was learned about apps and sites. Null: the card isn't shown.</summary>
    public InterfaceMemory? Interfaces { get; init; }
    /// <summary>Notifications of other apps. Null: the card isn't shown.</summary>
    public INoticeApps? Notices { get; init; }
    /// <summary>The full stop, the log, the memory and the copies. Null: their page is empty.</summary>
    public ControlOptions? Control { get; init; }
    /// <summary>The parts of the assistant. Null: their page is empty.</summary>
    public IFeatureCards? Features { get; init; }
    /// <summary>What the app's own parts keep outside AppSettings. Null: those rows aren't shown.</summary>
    public BarOptions? Bar { get; init; }
}

/// <param name="Restart">False when the app couldn't start itself again.</param>
public sealed record ControlOptions(Func<bool> IsHalted, Action<bool> SetHalted, LastingMemory Facts, ActionLog Log, DataCopies Copies, Func<bool> Restart);

/// <summary>The bar's look and animations, and the consents to show the bar and the Shelf in recordings, which end with the app.</summary>
public sealed record BarOptions(Func<bool> IsHybrid, Action<bool> SetHybrid, Func<bool> ShowsBarInCapture, Action<bool> SetBarInCapture,
    Func<bool> ShowsShelfInCapture, Action<bool> SetShelfInCapture, Func<bool> Animates, Action<bool> SetAnimates);
