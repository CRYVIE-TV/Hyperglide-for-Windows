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
    /// <summary>Something was asked of the model since, so the bar has something to show.</summary>
    private bool wakeSubmitted;
    private bool askedAgain;
    /// <summary>The question came while the user was already saying something else.</summary>
    private bool askedMeanwhile;

    private void WireWake()
    {
        // The conversation and a held shortcut listen themselves; a clip records.
        wake.IsMicrophoneTaken = () => speech.IsCapturing || clips.IsRecording || owner.IsRecording || microphone.IsRunning;
        wake.IsAskingAloud = () => fanout.IsHolding;
        wake.IsBusy = () => agent.Phase.IsBusy;
        wake.OnConversing = on =>
        {
            if (speech.IsListening || manualVoiceStarting || ptt.IsListeningOrStarting) return; // They show their own.
            panel.SetListening(on);
            if (on) return;
            panel.SetLiveTranscript(null);
            if (wakeOpenedPanel && !wakeSubmitted && MayHideBar) panel.Hide();
        };
        wake.OnCalled = () =>
        {
            speaker.Stop();
            askedMeanwhile = false;
            wakeTarget = commands.Targets.Target();
            if (!panel.IsVisible) (wakeOpenedPanel, wakeSubmitted) = (true, false);
            else if (!wake.IsConversing) wakeOpenedPanel = false;
            if (wake.WasCalledByName && studio.ShouldPlayCues) cues.Play(VoiceCue.Start);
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
            panel.SetListening(wake.IsConversing);
            panel.SetLiveTranscript(null);
            panel.BeginVoiceTranscribing(shown);
        };
        bool stranger = false;
        wake.OnStranger = () => stranger = true;
        wake.OnGaveUp = () =>
        {
            ClearVoice();
            if (stranger)
            {
                stranger = false;
                // Said plainly, for it may have been the user after all.
                if (!panel.HasPendingConfirmation) panel.ShowLocalMessage(L10n.Tr("voice.owner.other"));
                panel.SetListening(wake.IsConversing);
                return;
            }
            if (wake.IsConversing) panel.SetListening(true); // It was nothing; the conversation goes on.
            else if (wakeOpenedPanel && MayHideBar) panel.Hide();
        };
        wake.OnCommand = text =>
        {
            if (SpokenAnswer.IsHalt(text) && !callTalk.IsLocked) { ClearVoice(); Halt(); return; }
            if (AnsweredOnPhone(text)) { ClearVoice(); return; }
            if (panel.HasPendingConfirmation && !askedMeanwhile)
            {
                var answer = SpokenAnswer.Of(text, VoiceLanguages.For(settings) == "pl");
                // In an open conversation anyone's "yes" would do: it approves only when it was said to him in the user's voice, and never while spoken answers are off.
                if (answer != true || settings.ConfirmByVoice && wake.WasCalledByName && wake.IsSureYes)
                {
                    if (answer is not null || settings.ConfirmByVoice) { Answered(answer, 0); return; }
                }
                else
                {
                    if (!settings.ConfirmByVoice) return; // The card's buttons decide.
                    askedAgain = false;
                    wake.AwaitAnswer();
                    Answered(null, 0); // "Yes or no, sir?", and now an answer is listened for.
                    return;
                }
            }
            ClearVoice();
            if (SpokenAnswer.IsFarewell(text))
            {
                speaker.Stop();
                if (callTalk.IsOn) { callTalk.Close(); return; }
                desk.StopTalking();
                wake.EndConversation();
                if (MayHideBar) panel.Hide();
                return;
            }
            panel.SetListening(true);
            if (SpokenAnswer.IsHush(text)) { speaker.Stop(); return; }
            if (SpokenAnswer.IsStop(text))
            {
                speaker.Stop();
                StopTask();
                return;
            }
            panel.BeginVoiceTranscribing(text);
            wakeSubmitted = true;
            Submit(text, InputSource.Voice, wakeTarget);
        };
        wake.OnAwaitingAnswer = panel.SetHearsAnswer;
        wake.OnHalt = Halt;
        wake.OnAnswer = answer => Answered(answer, 0);

        fanout.OnAsking = () =>
        {
            askedAgain = false;
            askedMeanwhile = wake.IsTakingCommand;
            if (!settings.ConfirmByVoice || IsOnPhone) return; // On the phone only a button or the code approves.
            if (speech.IsListening) panel.SetHearsAnswer(true); // The conversation hears the answer.
            else wake.AwaitAnswer();
        };
        fanout.OnAnswered = () => { wake.EndAnswer(); QuestionAnswered(); };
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
