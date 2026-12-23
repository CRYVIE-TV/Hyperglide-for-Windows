using Hyperglide.Commands;
using Hyperglide.Core;
using Hyperglide.Voice;
namespace Hyperglide.App;

// Hands-free: "Jarvis" begins an instruction, and a question about a step can be answered aloud.
internal sealed partial class Hyperglide
{
    private CommandTargetReading? wakeTarget;
    /// <summary>The name brought the bar up, so it hides again if nothing follows.</summary>
    private bool wakeOpenedPanel;
    private bool askedAgain;
    /// <summary>The question came while the user was already saying something else.</summary>
    private bool askedMeanwhile;

    private void WireWake()
    {
        // The conversation and a held shortcut listen themselves; a clip records.
        wake.IsMicrophoneTaken = () => speech.IsCapturing || clips.IsRecording;
        wake.IsAskingAloud = () => fanout.IsHolding;
        wake.OnCalled = () =>
        {
            speaker.Stop();
            askedMeanwhile = false;
            wakeTarget = commands.Targets.Target();
            wakeOpenedPanel = !panel.IsVisible;
            if (studio.ShouldPlayCues) cues.Play(VoiceCue.Start);
            if (panel.HasPendingConfirmation) return; // The card stays as it is: the words may answer it.
            hideIfEmpty = false;
            ShowWakeListening();
            WarmUp();
        };
        wake.OnWords = text => { if (!panel.HasPendingConfirmation) panel.SetLiveTranscript(text.Length == 0 ? null : text); };
        wake.OnLevel = panel.SetVoiceLevel;
        wake.OnNameAlone = () =>
        {
            if (!panel.HasPendingConfirmation) ShowWakeListening();
            if (settings.JarvisMode && !studio.IsActive) speaker.Speak(L10n.Tr("voice.jarvis.yes"));
        };
        wake.OnTranscribing = shown =>
        {
            if (panel.HasPendingConfirmation) return;
            panel.SetListening(false);
            panel.SetLiveTranscript(null);
            panel.BeginVoiceTranscribing(shown);
        };
        wake.OnGaveUp = () =>
        {
            ClearVoice();
            if (wakeOpenedPanel && MayHideBar) panel.Hide();
        };
        wake.OnCommand = text =>
        {
            if (panel.HasPendingConfirmation && !askedMeanwhile) { Answered(SpokenAnswer.Of(text, VoiceLanguages.For(settings) == "pl"), 0); return; }
            ClearVoice();
            if (SpokenAnswer.IsHush(text))
            {
                speaker.Stop();
                if (wakeOpenedPanel && MayHideBar) panel.Hide();
                return;
            }
            if (SpokenAnswer.IsStop(text))
            {
                speaker.Stop();
                StopTask();
                if (wakeOpenedPanel && MayHideBar) panel.Hide();
                return;
            }
            panel.BeginVoiceTranscribing(text);
            Submit(text, InputSource.Voice, wakeTarget);
        };
        wake.OnAwaitingAnswer = panel.SetHearsAnswer;
        wake.OnAnswer = answer => Answered(answer, 0);

        fanout.OnAsking = () =>
        {
            askedAgain = false;
            askedMeanwhile = wake.IsTakingCommand;
            if (!settings.ConfirmByVoice) return;
            if (speech.IsListening) panel.SetHearsAnswer(true); // The conversation hears the answer.
            else wake.AwaitAnswer();
        };
        fanout.OnAnswered = wake.EndAnswer;
        wake.Start();
    }

    private void ShowWakeListening()
    {
        panel.ClearVoiceTranscribing();
        panel.SetLiveTranscript(null);
        panel.SetListening(true);
        panel.Show();
    }

    /// <summary>What was said to the question on the card. Anything but a clear yes or no leaves it as it is.</summary>
    /// <param name="minimumAge">How long the card must have been up: a yes said before it came wasn't meant for it.</param>
    private void Answered(bool? answer, double minimumAge)
    {
        if (answer is { } yes) { panel.AnswerByVoice(yes, minimumAge); return; }
        if (askedAgain || !settings.JarvisMode || studio.IsActive) return;
        askedAgain = true;
        speaker.Speak(L10n.Tr("voice.jarvis.yes_or_no"));
    }
}
