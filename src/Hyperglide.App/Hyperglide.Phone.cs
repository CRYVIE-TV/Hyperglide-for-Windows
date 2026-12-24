using System.Windows.Threading;
using Hyperglide.Core;
using Hyperglide.Phone;
using Hyperglide.Platform;
using Hyperglide.Voice;
namespace Hyperglide.App;

// The user's phone: Jarvis rings when something matters and nobody is here, and is talked to over the private page.
internal sealed partial class Hyperglide
{
    private static readonly TimeSpan LongTask = TimeSpan.FromMinutes(5);
    private static string Notices => Path.Combine(ProductName.DataFolder, "Alerts");
    private readonly PcWatch pc = new();
    private AlertCenter alerts = null!;
    private IssueWatch issue = null!;
    private PhoneDesk desk = null!;
    private DispatcherTimer? alertTimer;
    private int alertTicks;
    private bool isDark, displayHeld;
    private DateTimeOffset? taskBegan;
    private DateTimeOffset lastTaskEnd;
    private string taskText = "";
    /// <summary>"…and call me when you're done"; and the user ended the task themselves.</summary>
    private bool callWhenDone, taskStopped;

    private void WirePhone()
    {
        alerts = new(settings, new()
        {
            Idle = () => activity.Idle, IsDark = () => isDark, IsFullScreen = () => Presence.IsFullScreen, IsPhoneOpen = () => desk.IsOpen,
            MayCall = () => calls.IsReady && calls.Phase == CallPhase.Idle, Call = alert => calls.CallAsync(alert.Words, alert.Spoken), HasTalked = () => callTalk.HasSpoken && !panel.HasPendingConfirmation, Notify = phone.NotifyAsync,
        })
        {
            OnReturned = Returned,
            OnUnheard = alert => { if (!agent.Phase.IsBusy && !panel.HasPendingConfirmation) panel.Show(); panel.ShowLocalMessage(alert.Story); },
            OnCallFailed = result => panel.AgentError(L10n.Format("phone.call.failed", L10n.Tr("settings.calls.result." + result.ToString().ToLowerInvariant()))),
        };
        issue = new(settings);
        desk = new(phone)
        {
            OnText = text => Submit(text, InputSource.Typed, commands.Targets.Target()),
            OnTalk = line =>
            {
                if (!callTalk.IsOn) Talk(line);
                else if (line is not null) desk.StopTalking(); // One phone at a time.
            },
            OnAnswer = yes => panel.AnswerByVoice(yes),
            OnStop = StopTask,
            OnOpened = () => { if (isDark) Presence.LightDisplay(); HoldDisplay(); },
        };
        phone.Connected += desk.Take;
        callTalk = new(() => calls.Code)
        {
            Say = key => speaker.Speak(L10n.Tr("voice.jarvis.call." + key)), Read = speaker.Speak, Safe = SafeOnCall, Answer = yes => panel.AnswerByVoice(yes),
            IsSomeoneSpeaking = () => speaker.IsSpeaking || wake.IsTakingCommand || fanout.IsHolding, IsBusy = () => agent.Phase.IsBusy || commands.IsBusy, CodeFirst = () => settings.CallCodeFirst,
        };
        calls.CanTalk = () => settings.TalkInCalls && VoiceLanguages.For(settings) is not null && voiceModels.IsInstalled(settings.VoiceAccuracy);
        calls.OnTalk = TalkInCall;
        calls.OnTalkEnded = CallEnded;
        calls.Log = AppLog.Write;
        calls.Listen();
        agent.OnInstruction = () => callTalk.IsOn ? TurnMessage.OnThePhone : null;
        fanout.IsOnCall = () => callTalk.IsOn;
        away.Away += () => { isDark = true; SphereLooks(); };
        away.Returned += () => { isDark = false; SphereLooks(); };
        panel.QuestionMayWait = () => callTalk.IsOn || settings.PhoneAlerts && (alerts.IsAway || desk.IsOpen || activity.Idle > TimeSpan.FromSeconds(CommandPanelQuiet));
        fanout.IsReadOnPhone = () => callTalk.IsOn ? callTalk.IsLocked : desk.IsOpen && !desk.IsTalking;
        fanout.OnQuestion = question =>
        {
            desk.Ask(question);
            callTalk.Ask(question);
            bool answered = false;
            questionOver?.Invoke(); // A newer question took its place.
            questionOver = () => answered = true;
            alerts.Raise(new("question" + DateTime.Now.Ticks, AlertWay.Call, "I need your decision before I can go on.", L10n.Tr("phone.alert.question.title"), L10n.Tr("phone.alert.open"), L10n.Tr("phone.alert.question.story")) { StillMatters = () => !answered });
        };
        fanout.OnDeclined = () => taskStopped = true; // That ends the task, and isn't its success.
        fanout.OnFailed = text => desk.Say("jarvis", text);
        foreach (var kind in new[] { "asks", "idle" }) TakeNotice(kind); // From before this start.
        alertTimer = new(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(5) };
        alertTimer.Tick += (_, _) => AlertTick();
        alertTimer.Start();
    }
    private const double CommandPanelQuiet = Bar.CommandPanel.ConfirmTimeout - 5;
    private Action? questionOver;
    private void QuestionAnswered() { questionOver?.Invoke(); questionOver = null; desk.Answered(); callTalk.Answered(); }

    private void AlertTick()
    {
        alerts.Tick();
        desk.Tick(alerts.IsAway);
        // Not in the middle of a conversation: the other model would not know what was said.
        if (!agent.Phase.IsBusy && DateTimeOffset.Now - lastTaskEnd > TimeSpan.FromMinutes(2)) fallback.Return();
        HoldDisplay();
        if (TakeNotice("asks")) alerts.Raise(new("claude asks", AlertWay.Call, "Claude Code is waiting for your approval.", L10n.Tr("phone.alert.claude.asks.title"), L10n.Tr("phone.alert.claude.asks.body"), L10n.Tr("phone.alert.claude.asks.title") + "."));
        if (TakeNotice("idle")) alerts.Raise(new("claude idle", AlertWay.Notify, "Claude Code has finished and is waiting for you.", L10n.Tr("phone.alert.claude.idle.title"), "", L10n.Tr("phone.alert.claude.idle.title") + "."));
        if (settings.PhoneAlerts && alertTicks++ % 12 == 0) _ = LookAsync();
        _ = LookForReplyAsync();
    }
    private async Task LookForReplyAsync()
    {
        if (await issue.LookAsync() is { } reply && !disposed) alerts.Raise(reply);
    }
    private async Task LookAsync()
    {
        var found = await Task.Run(pc.Look);
        if (!disposed) foreach (var alert in found) alerts.Raise(alert);
    }
    /// <summary>What a hook of Claude Code left (Hyperglide.Start --claude-notice).</summary>
    private static bool TakeNotice(string kind)
    {
        var file = Path.Combine(Notices, "claude-" + kind);
        try { if (!File.Exists(file)) return false; File.Delete(file); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
    /// <summary>Without a lit display Windows draws nothing that could be seen or clicked.</summary>
    private void HoldDisplay()
    {
        bool wanted = desk.IsOpen || callTalk.IsOn || agent.Phase.IsBusy && settings.PhoneAlerts;
        if (wanted == displayHeld) return;
        Presence.KeepDisplayOn(displayHeld = wanted);
    }

    // ---- Talking over the page

    private void Talk(PhoneLine? line)
    {
        if (line is null) { speaker.Call = null; wake.Call = null; return; }
        if (VoiceLanguages.For(settings) is null || !voiceModels.IsInstalled(settings.VoiceAccuracy))
        {
            desk.Say("jarvis", L10n.Tr("settings.wake.needs_model"));
            desk.StopTalking();
            return;
        }
        CancelVoice(); // This PC's microphone is no longer listened to.
        var call = new CallAudio(line.SendSoundAsync, () => _ = line.SendAsync(new { type = "hush" }));
        line.Sound += call.Hear;
        speaker.Call = call;
        wake.Call = call;
        speaker.Speak(L10n.Tr(panel.HasPendingConfirmation ? "voice.jarvis.phone_confirm" : "voice.jarvis.yes"));
    }

    private CallTalk callTalk = null!;
    private DispatcherTimer? callTimer;
    /// <summary>The user talks from elsewhere: this PC's microphone and loudspeakers have nothing to do with it.</summary>
    private bool IsOnPhone => desk.IsTalking || callTalk.IsOn;
    private static string SafeOnCall(string text) => ConversationMemory.ForOpenLine(text, L10n.Tr("voice.jarvis.call.left_out"));

    private void TalkInCall(CallLine line, string reason)
    {
        desk.StopTalking();
        CancelVoice();
        var call = new CallAudio(line.SendAsync, line.Hush, CallLine.Rate, CallLine.Rate) { Safe = SafeOnCall };
        line.Sound += call.Hear;
        line.Key += key => ui.BeginInvoke(() => { if (callTalk.IsOn) callTalk.Press(key); });
        speaker.Call = call;
        callTalk.Begin(line, reason);
        wake.Call = call;
        if (isDark) Presence.LightDisplay();
        HoldDisplay();
        callTimer = new(DispatcherPriority.Normal, ui) { Interval = TimeSpan.FromMilliseconds(500) };
        callTimer.Tick += (_, _) => callTalk.Tick();
        callTimer.Start();
    }
    private void CallEnded()
    {
        callTimer?.Stop();
        callTimer = null;
        callTalk.End();
        speaker.Call = null;
        wake.Call = null;
        HoldDisplay();
    }

    /// <summary>What was said on the phone while a question waits. Only the page's button approves. True: it was about the question.</summary>
    private bool AnsweredOnPhone(string text)
    {
        var answer = SpokenAnswer.Of(text, VoiceLanguages.For(settings) == "pl");
        if (callTalk.IsOn) return callTalk.Heard(answer);
        if (!desk.IsTalking || !panel.HasPendingConfirmation) return false;
        if (answer == false) panel.AnswerByVoice(false);
        else speaker.Speak(L10n.Tr("voice.jarvis.phone_confirm"));
        return true;
    }

    // ---- Tasks

    private void NoteTask(string instruction) => (taskBegan, taskText, taskStopped) = (DateTimeOffset.Now, instruction, false);

    /// <summary>After every end of a task.</summary>
    private void TaskOver(bool failed)
    {
        lastTaskEnd = DateTimeOffset.Now;
        if (taskBegan is not { } began && !callWhenDone) return;
        bool isLong = taskBegan is { } b && DateTimeOffset.Now - b >= LongTask, asked = callWhenDone, stopped = taskStopped;
        (taskBegan, callWhenDone, taskStopped) = (null, false, false);
        if (stopped || !asked && !isLong || callTalk.IsOn) return; // In a call it is told at once.
        var what = taskText.Length > 80 ? taskText[..77] + "…" : taskText;
        alerts.Raise(failed
            ? new("task", AlertWay.Call, "Your task did not work out.", L10n.Tr("phone.alert.failed.title"), L10n.Tr("phone.alert.open"), L10n.Format("phone.alert.failed.story", what)) { IsAsked = asked }
            : new("task", asked ? AlertWay.Call : AlertWay.Notify, "Your task is finished.", L10n.Tr("phone.alert.done.title"), L10n.Tr("phone.alert.open"), L10n.Format("phone.alert.done.story", what)) { IsAsked = asked });
    }

    /// <summary>"Call me…" is never the assistant's to do. Gives what is left to do, or null when that was all.</summary>
    private string? TakeCallRequest(string input)
    {
        if (CallRequest.Of(input) is not { } request) return input;
        if (!calls.IsReady) { Tell("phone.call.not_ready", null, true); return request.Rest.Length > 0 ? request.Rest : null; }
        switch (request.When)
        {
            case CallWhen.Now:
                Tell("phone.call.now", "voice.jarvis.calling");
                alerts.Raise(AlertCenter.Asked("You asked me to call you."));
                return null;
            case CallWhen.Later:
                alerts.PlanCall(request.After);
                Tell(L10n.Format("phone.call.later", (DateTime.Now + request.After).ToString("t", L10n.Culture)), "voice.jarvis.will_call");
                return null;
            default:
                if (request.Rest.Length == 0 && !agent.Phase.IsBusy) { Tell("phone.call.no_task", null, true); return null; }
                callWhenDone = true;
                if (request.Rest.Length > 0) { taskText = request.Rest; return request.Rest; }
                Tell("phone.call.when_done", "voice.jarvis.will_call");
                return null;
        }
        void Tell(string text, string? aloud, bool failed = false)
        {
            if (text.StartsWith("phone.", StringComparison.Ordinal)) text = L10n.Tr(text);
            panel.ClearVoiceTranscribing();
            panel.ShowLocalMessage(text, failed);
            desk.Say("jarvis", text);
            if (settings.JarvisMode) fanout.Say(L10n.Tr(aloud ?? "voice.jarvis.failed"));
        }
    }

    // ---- Back again

    private void Returned(IReadOnlyList<Alert> seen, int rang)
    {
        if (seen.Count == 0 || IsOnPhone) return;
        if (!agent.Phase.IsBusy && !panel.HasPendingConfirmation)
        {
            panel.Show();
            panel.ShowLocalMessage(L10n.Tr("phone.back") + "\n" + string.Join("\n", seen.TakeLast(6).Select(a => "• " + a.Story)));
        }
        if (settings.SpeakSummary && settings.JarvisMode)
            fanout.Say(string.Join(' ', ["Welcome back, sir. While you were away:", .. seen.Select(a => a.Spoken).Distinct().TakeLast(3)]));
    }
}
