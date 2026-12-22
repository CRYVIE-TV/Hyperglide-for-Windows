using Hyperglide.Core;
using Microsoft.Win32;
namespace Hyperglide.Voice;

/// <summary>What SpeechListener needs from Windows. Tests substitute it, so they never touch a microphone.</summary>
internal sealed class SpeechEnvironment
{
    private static readonly long Origin = Environment.TickCount64;
    public OpenMicrophone OpenMicrophone { get; init; } = (id, sink, wanted) => new WasapiMicrophone(id, sink, wanted);
    public Func<bool> MicrophoneAllowed { get; init; } = MicrophonePrivacy.Allowed;
    public PerfTrace Perf { get; init; } = PerfTrace.Shared;
    public IWorkQueue MicrophoneQueue { get; init; } = WorkQueue.Microphone;
    public Func<UtteranceRecorder, Func<float[], Task<string?>>, ILiveWords>? MakeLiveWords { get; init; }
    /// <summary>Seconds, and waiting by the same clock.</summary>
    public Func<double> Now { get; init; } = () => (Environment.TickCount64 - Origin) / 1000.0;
    public Func<double, Task> Sleep { get; init; } = s => Task.Delay(TimeSpan.FromSeconds(s));
}

internal static class MicrophonePrivacy
{
    /// <summary>Settings › Privacy › Microphone, for desktop apps. Only read. Windows itself refuses or mutes the input otherwise.</summary>
    public static bool Allowed()
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        return Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + key, "Value", null) as string != "Deny"
            && Registry.GetValue(@"HKEY_CURRENT_USER\" + key, "Value", null) as string != "Deny"
            && Registry.GetValue(@"HKEY_CURRENT_USER\" + key + @"\NonPackaged", "Value", null) as string != "Deny";
    }
}
