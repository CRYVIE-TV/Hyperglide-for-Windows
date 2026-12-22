using System.Text.Json;
using System.Text.RegularExpressions;
using Hyperglide.Settings.Testing;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Tests;

public partial class VoiceAndTextTests
{
    // ---- The microphone test

    private static MicrophoneTest Test(Bench b) => new(b.Microphone, b.Settings, b.VoiceModels, () => b.Permissions.Microphone, (_, c) => Task.Delay(Timeout.Infinite, c));

    [Fact] public void TheTestShowsTheLevelThenTheWords() => Ui.Run(async b =>
    {
        var gate = new Gate<string?>();
        Action<float> level = null!;
        b.Microphone.Run = (l, c) => { level = l; return gate.Wait(c); };
        var t = Test(b);
        var run = t.StartAsync();
        Assert.Equal(MicrophoneTestPhase.Recording, t.Phase);
        Assert.Contains("Jabra", t.Message);
        level(0.5f); await Ui.Settle();
        Assert.Equal(0.5f, t.Level);
        gate.Answer(" otwórz notatnik ");
        await run;
        Assert.Equal((MicrophoneTestPhase.Idle, 0f, Tone.Positive), (t.Phase, t.Level, t.Tone));
        Assert.Contains("otwórz notatnik", t.Message);
    });
    [Fact] public void SilenceAMissingModelAndAFailureAreToldApart() => Ui.Run(async b =>
    {
        var t = Test(b);
        b.Microphone.Run = (_, _) => Task.FromResult<string?>(null);
        await t.StartAsync();
        Assert.Equal(L10n.Tr("mic_check.no_signal"), t.Message);
        b.Microphone.Run = async (l, _) => { l(0.5f); await Ui.Settle(); return null; };
        await t.StartAsync();
        Assert.Equal(L10n.Tr("mic_check.works_no_model"), t.Message);
        b.VoiceModels.States[VoiceAccuracy.ParakeetV3] = new(VoiceModelPhase.Ready);
        await t.StartAsync();
        Assert.Equal(L10n.Tr("mic_check.unrecognized"), t.Message);
        b.Microphone.Run = (_, _) => Task.FromException<string?>(new InvalidOperationException("In use"));
        await t.StartAsync();
        Assert.Equal(Tone.Danger, t.Tone);
        Assert.Contains("In use", t.Message);
        b.Permissions.Microphone = PermissionState.Denied;
        await t.StartAsync();
        Assert.Equal(L10n.Tr("mic_check.denied"), t.Message);
    });
    [Fact] public void ACancelledTestIgnoresItsLateAnswer() => Ui.Run(async b =>
    {
        var gate = new Gate<string?>();
        b.Microphone.Run = (_, c) => gate.Wait(c);
        var t = Test(b);
        var run = t.StartAsync();
        t.Cancel();
        gate.Answer("late");
        await run;
        Assert.Equal((MicrophoneTestPhase.Idle, "", true), (t.Phase, t.Message, gate.Cancel.IsCancellationRequested));
    });
    [Fact] public void TheMicrophoneInUseIsNamed()
    {
        List<AudioInputDevice> all = [new("1", "Headset", true), new("2", "Array", false)];
        Assert.Contains("Headset", VoiceCopy.ActiveMicrophone("", "", all));
        Assert.Equal("Array", VoiceCopy.ActiveMicrophone("2", "", all));
        var gone = VoiceCopy.ActiveMicrophone("9", "Old mic", all);
        Assert.Contains("Old mic", gone); Assert.Contains("Headset", gone);
        Assert.Contains(L10n.Tr("settings.voice.mic_unknown"), VoiceCopy.ActiveMicrophone("9", " ", []));
    }
    [Fact] public void TheTextNamesThePauseThatReallyApplies()
    {
        Assert.Contains("1.3", VoiceCopy.CommitDescription(VoiceCommitMode.Fixed, 1.3));
        var auto = VoiceCopy.CommitDescription(VoiceCommitMode.Auto, 0.9);
        Assert.Contains("0.6", auto); Assert.Contains("1.2", auto); Assert.Contains("0.9", auto);
    }

    // ---- OBS

    [Theory]
    [InlineData("127.0.0.1:4455", "ws://127.0.0.1:4455/")] [InlineData(" wss://studio.example:4455 ", "wss://studio.example:4455/")]
    [InlineData("http://127.0.0.1", null)] [InlineData("ws://u:p@host", null)] [InlineData("ws://host/?password=x", null)] [InlineData("", null)]
    public void OnlyAPlainWebSocketAddressIsTaken(string typed, string? url) => Assert.Equal(url, ObsConnection.ParseAddress(typed)?.AbsoluteUri);
    /// <summary>Expected value computed with Python's hashlib: base64(sha256(base64(sha256(password + salt)) + challenge)).</summary>
    [Fact] public void TheObsAnswerFollowsItsProtocol() => Assert.Equal("1Ct943GAT+6YQUUX47Ia/ncufilbe6+oD6lY+5kaCu4=",
        ObsConnection.Authentication("supersecretpassword", "lM1GncleQOaCu9lT1yeUZhFYnqhsLLP1G5lAGo3ixaI=", "+IxH4CnCiqpX1rM9scsNynZzbOe4KhDeYcTNS3PDaeY="));
    [Fact] public void AnInvalidObsAddressIsRefusedWithoutConnecting() => Ui.Run(async _ =>
        Assert.Equal(L10n.Tr("settings.obs.error.address"), await ObsConnection.TestAsync("ftp://x", "", default)));

    // ---- Text

    private static Dictionary<string, string> Load(string lang)
    {
        using var s = typeof(SettingsWindow).Assembly.GetManifestResourceNames().Where(n => n.EndsWith($"settings.{lang}.json")).Select(typeof(SettingsWindow).Assembly.GetManifestResourceStream).Single()!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s)!;
    }
    [GeneratedRegex(@"\{\d\}")] private static partial Regex Placeholder();
    [Fact] public void BothLanguagesHaveTheSameKeysAndPlaceholders()
    {
        Dictionary<string, string> en = Load("en"), pl = Load("pl");
        Assert.Equal(en.Keys.Order(), pl.Keys.Order());
        foreach (var (key, text) in en)
        {
            Assert.False(string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(pl[key]), key);
            Assert.True(Placeholder().Matches(text).Select(m => m.Value).Distinct().Order().SequenceEqual(Placeholder().Matches(pl[key]).Select(m => m.Value).Distinct().Order()), key);
        }
    }
    [Fact] public void TheLanguageLeavesLevelsAndPhrasesAlone() => Ui.Run(b =>
    {
        var phrases = Commands.CommandCatalog.Targets.Select(e => e.Phrase).ToList();
        var detail = ReasoningEffortLevel.Detail("high");
        L10n.SetSelection(InterfaceLanguage.Polish);
        Assert.Equal("High", ReasoningEffortLevel.Label("high"));
        Assert.NotEqual(detail, ReasoningEffortLevel.Detail("high"));
        Assert.Equal(phrases, Commands.CommandCatalog.Targets.Select(e => e.Phrase));
    });
}
