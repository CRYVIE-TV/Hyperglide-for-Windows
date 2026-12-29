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
    /// <summary>The user ended the task themselves.</summary>
    private bool taskStopped;
    private readonly CallPromise promise = new(SafeOnCall);

    private void WirePhone()
    {
        alerts = new(settings, new()
        {
            Idle = () => activity.Idle, IsDark = () => isDark, IsFullScreen = () => Presence.IsFullScreen, IsPhoneOpen = () => desk.IsOpen,
            MayCall = () => calls.IsReady && calls.Phase == CallPhase.Idle, Call = CallAsync, IsLineBusy = () => settings.Halted || calls.Phase != CallPhase.Idle, HasTalked = () => callTalk.HasSpoken && !panel.HasPendingConfirmation, Notify = (title, body) => { actions.Write(LogKind.Notice, title); return phone.NotifyAsync(title, body); },
        })
        {
            OnReturned = Returned,
            OnUnheard = alert => { if (!agent.Phase.IsBusy && !panel.HasPendingConfirmation) panel.Show(); panel.ShowLocalMessage(alert.Story); },
            OnMissed = missed =>
            {
                if (!agent.Phase.IsBusy && !panel.HasPendingConfirmation) panel.Show();
                panel.ShowLocalMessage(L10n.Format("phone.call.missed", string.Join("; ", missed.Select(m => alerts.Written(m)))), true);
            },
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
            Say = key => speaker.Speak(L10n.Tr("voice.jarvis.call." + key)), Read = speaker.Speak, Safe = SafeOnCall, CanRead = JarvisVoice.CanReadMessage, Answer = yes => panel.AnswerByVoice(yes),
            IsSomeoneSpeaking = () => speaker.IsSpeaking || wake.IsTakingCommand || fanout.IsHolding, IsBusy = () => agent.Phase.IsBusy || commands.IsBusy, CodeFirst = () => settings.CallCodeFirst,
        };
        calls.CanTalk = () => settings.TalkInCalls && VoiceLanguages.For(settings) is not null && voiceModels.IsInstalled(settings.VoiceAccuracy);
        calls.OnTalk = TalkInCall;
        calls.OnTalkEnded = CallEnded;
        calls.Log = AppLog.Write;
        calls.Listen();
        agent.OnInstruction = () => callTalk.IsOn ? TurnMessage.OnThePhone : desk.IsTalking ? TurnMessage.ReadAloud : null;
        agent.TakesOrders = () => !callTalk.IsOn && featureTask is null; // There a risky step needs the call code.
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
        // That ends the task, and isn't its success. Whoever was away and asked for a call still gets it.
        fanout.OnDeclined = after => { if (promise.IsGiven && HasExpired(after)) unanswered = true; else taskStopped = true; };
        fanout.OnFailed = text => { promise.Said(text); desk.Say("jarvis", text); };
        foreach (var kind in new[] { "asks", "idle" }) TakeNotice(kind); // From before this start.
        alertTimer = new(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(5) };
        alertTimer.Tick += (_, _) => AlertTick();
        alertTimer.Start();
    }
    private const double CommandPanelQuiet = Bar.CommandPanel.ConfirmTimeout - 5;
    private static bool HasExpired(TimeSpan after) => after.TotalSeconds is >= Bar.CommandPanel.ConfirmTimeout - 0.5 and < Bar.CommandPanel.ConfirmTimeout + 2 or >= Bar.CommandPanel.LongConfirmTimeout - 0.5;
    /// <summary>The task ended at a question nobody answered.</summary>
    private bool unanswered;
    private Action? questionOver;
    private void QuestionAnswered() { questionOver?.Invoke(); questionOver = null; desk.Answered(); callTalk.Answered(); }

    private void AlertTick()
    {
        alerts.Tick();
        desk.Tick(alerts.IsAway);
        features?.Tick();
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

    /// <summary>To the user's own saved account, the only one PhoneCalls knows. The result isn't told to whoever hasn't entered a code asked for.</summary>
    private async Task<CallResult> CallAsync(Alert alert)
    {
        actions.Write(LogKind.Phone, alert.Title);
        callTalk.Result = alert.Result;
        try { return await calls.CallAsync(alert.WordsWith(settings.CallCodeFirst || !JarvisVoice.CanReadMessage(alert.Result) ? "" : alert.Result), alert.Spoken); }
        finally { callTalk.Result = ""; }
    }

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

    private void NoteTask(string instruction)
    {
        (taskBegan, taskText, taskStopped, unanswered) = (DateTimeOffset.Now, instruction, false, false);
        interrupted = false;
        promise.Began();
    }

    /// <summary>After every end of a task.</summary>
    private void TaskOver(bool failed)
    {
        lastTaskEnd = DateTimeOffset.Now;
        var outcome = agent.TakeOutcome(); // Null after a local command.
        if (outcome?.Kind == OutcomeKind.Stopped && !unanswered) taskStopped = true;
        bool unsure = outcome?.Kind == OutcomeKind.Unsure;
        if (outcome?.Kind is OutcomeKind.Failed or OutcomeKind.Unsure && !failed) { failed = true; NoteSphereEnd(true); } // It didn't end with an error, but it isn't done either.
        if (taskStopped) notes.DropOwed(); else KeepOwed();
        if (taskBegan is not null) actions.Write(taskStopped ? LogKind.Stopped : failed || unanswered ? LogKind.TaskFailed : LogKind.Done, unsure ? L10n.Tr("checks.kind.unsure") : "");
        if (taskBegan is null && !promise.IsGiven) return;
        bool isLong = taskBegan is { } b && DateTimeOffset.Now - b >= LongTask, stopped = taskStopped, noAnswer = unanswered;
        failed |= noAnswer;
        if (taskBegan is not null && outcome is not null) features?.TaskChecked(outcome);
        if (taskBegan is not null) features?.TaskEnded(stopped ? Assistant.TaskEnd.Stopped : failed ? Assistant.TaskEnd.Failed : Assistant.TaskEnd.Done);
        (taskBegan, taskStopped, unanswered) = (null, false, false);
        var what = ShortTask;
        var (title, story) = unsure ? (L10n.Tr("checks.phone.title"), L10n.Format("checks.phone.story", what)) : failed ? (L10n.Tr("phone.alert.failed.title"), L10n.Format("phone.alert.failed.story", what)) : (L10n.Tr("phone.alert.done.title"), L10n.Format("phone.alert.done.story", what));
        // Later: what ended the task may still say so itself, and that is its result.
        ui.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (disposed) return;
            if (noAnswer) promise.Said(CallPromise.Unanswered);
            var call = promise.End(failed, stopped, title, L10n.Tr("phone.alert.open"), story);
            if (callTalk.IsOn) return; // In a call it is told at once.
            if (call is not null) alerts.Raise(call);
            else if (!stopped && isLong) alerts.Raise(new("task" + DateTime.Now.Ticks, failed ? AlertWay.Call : AlertWay.Notify, unsure ? "Your task has ended, but I could not make sure that it worked." : failed ? "Your task did not work out." : "Your task is finished.", title, L10n.Tr("phone.alert.open"), story));
        });
    }
    private string ShortTask => taskText.Length > 80 ? taskText[..77] + "…" : taskText;

    /// <summary>"Call me…" is never the assistant's to do. Gives what is left to do, or null when that was all.</summary>
    private string? TakeCallRequest(string input)
    {
        if (CallRequest.Of(input) is not { } request) return input;
        if (request.When == CallWhen.List) { TellPlanned("phone.call.planned", "voice.jarvis.planned"); return null; }
        if (request.When == CallWhen.Unclear) { Tell("phone.call.unclear", "voice.jarvis.time_unclear", true); return null; }
        if (request.When == CallWhen.Never && (request.At is not null || request.Number > 0))
        {
            var named = alerts.Named(request);
            if (named.Count > 1) { TellPlanned("phone.call.which", "voice.jarvis.which_call"); return null; }
            if (named.Count == 0) { TellPlanned("phone.call.no_such", "voice.jarvis.no_such_call"); return null; }
            alerts.Unplan(named[0]);
            Tell(L10n.Format("phone.call.unplanned", alerts.Written(named[0])), L10n.Format("voice.jarvis.unplanned", alerts.Said(named[0])));
            return null;
        }
        // "Cancel the call", and there are several.
        if (request is { When: CallWhen.Never, Number: < 0 } && alerts.Planned.Count + (promise.IsGiven ? 1 : 0) > 1) { TellPlanned("phone.call.which", "voice.jarvis.which_call"); return null; }
        if (request.When == CallWhen.Never)
        {
            bool rings = !callTalk.IsOn && alerts.IsCalling && calls.Phase is CallPhase.Dialing or CallPhase.Ringing;
            bool promised = promise.Drop(), waiting = alerts.CancelAsked();
            if (rings) calls.HangUp();
            Tell(promised || waiting || rings ? "phone.call.cancelled" : "phone.call.none", "voice.jarvis.wont_call");
            return null;
        }
        if (calls.Missing is { } missing) { Tell(missing, "voice.jarvis.calls_not_ready", true); return request.Rest.Length > 0 ? request.Rest : null; }
        switch (request.When)
        {
            case CallWhen.Now:
                Tell("phone.call.now", "voice.jarvis.calling");
                if (calls.Phase == CallPhase.Idle) alerts.Raise(promise.Now(agent.Phase.IsBusy)); // Else he is ringing already, or they are talking.
                return null;
            case CallWhen.Later:
                if ((request.At is { } time ? alerts.PlanCall(time) : alerts.PlanCall(request.After)) is not { } at) { Tell("phone.call.time_over", "voice.jarvis.time_over", true); return null; }
                Tell(L10n.Format("phone.call.later", alerts.Written(at)), L10n.Format("voice.jarvis.will_call_at", alerts.Said(at)));
                return null;
            default:
                if (request.Rest.Length == 0 && !agent.Phase.IsBusy) { Tell("phone.call.no_task", null, true); return null; }
                promise.Give();
                if (!agent.Phase.IsBusy) taskStopped = unanswered = false; // Left by a question of an earlier command.
                if (request.Rest.Length > 0) { taskText = request.Rest; return request.Rest; }
                // With the task that is meant: it need not be the one the user named.
                Tell(L10n.Format("phone.call.when_done", ShortTask), "voice.jarvis.will_call");
                return null;
        }
        void TellPlanned(string text, string aloud)
        {
            var planned = alerts.Planned;
            var lines = planned.Select((p, i) => $"{i + 1}. {alerts.Written(p)}").ToList();
            var said = planned.Select(alerts.Said).ToList();
            if (promise.IsGiven) { lines.Add("• " + L10n.Format("phone.call.after_task", ShortTask)); said.Add("when your task is done"); }
            if (lines.Count == 0) Tell("phone.call.none", "voice.jarvis.none_planned");
            else Tell(L10n.Tr(text) + "\n" + string.Join("\n", lines), L10n.Format(aloud, string.Join(", ", said)));
        }
        void Tell(string text, string? aloud, bool failed = false)
        {
            if (text.StartsWith("phone.", StringComparison.Ordinal)) text = L10n.Tr(text);
            panel.ClearVoiceTranscribing();
            panel.ShowLocalMessage(text, failed);
            desk.Say("jarvis", text);
            if (settings.JarvisMode || callTalk.IsOn) fanout.Say(aloud is null || aloud.StartsWith("voice.", StringComparison.Ordinal) ? L10n.Tr(aloud ?? "voice.jarvis.failed") : aloud);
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
