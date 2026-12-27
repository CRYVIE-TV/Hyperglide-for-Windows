namespace Hyperglide.Voice;

/// <summary>What went wrong with a microphone or an output, for the app's log file. Never what was said.</summary>
public static class VoiceLog
{
    public static event Action<string>? Written;
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, string> Last = [];

    internal static void Note(string text) => Written?.Invoke(text);

    /// <summary>Written only when it differs from the last time: a microphone is tried again and again.</summary>
    internal static void State(string what, string text)
    {
        lock (Gate)
        {
            if (Last.TryGetValue(what, out var last) && last == text) return;
            Last[what] = text;
        }
        Written?.Invoke($"{what}: {text}");
    }
}

/// <summary>Tells when the inputs or Windows' default change. Any thread.</summary>
internal sealed class InputsWatcher : IDisposable
{
    private readonly NAudio.CoreAudioApi.MMDeviceEnumerator devices = new();
    private readonly NAudio.CoreAudioApi.MMDeviceNotificationClient client;
    public InputsWatcher(Action changed)
    {
        client = devices.CreateNotificationClient(false);
        client.DefaultDeviceChanged += (_, e) => { if (e.Flow == NAudio.CoreAudioApi.DataFlow.Capture && e.Role == NAudio.CoreAudioApi.Role.Communications) changed(); };
        client.DeviceStateChanged += (_, _) => changed();
    }
    public void Dispose() { client.Dispose(); devices.Dispose(); }
}
