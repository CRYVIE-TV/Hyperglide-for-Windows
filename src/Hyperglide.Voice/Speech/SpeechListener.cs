using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>Live dictation that commits on short pauses (a conversation) or on release (a held shortcut). All local.
/// <para>The microphone's audio is kept in memory for up to 35 s. While someone speaks, the model decodes the utterance
/// again and again for <see cref="OnPartial"/>. In a conversation, two things can end an utterance. With
/// VoiceCommitMode.Auto it is quiet at the microphone (<see cref="UtteranceEnd"/>): the model transcribes ahead as soon as
/// it gets quiet, and that text is sent if the quiet lasts; a voice that returns first makes it worthless. Otherwise, and as
/// the limit when it never gets quiet, it is VoiceCommitPause seconds without new words.</para>
/// <para>A held shortcut's microphone opens when the key goes down and closes at once if the press was a tap. Its final text
/// never comes from the live words: an instruction with a hole in it could mean something else.</para>
/// Utterances are delivered in the order they were spoken. UI thread only; callbacks too.</summary>
public sealed class SpeechListener : ISpeechListening, IDisposable
{
    private const int RestartAttempts = 4;
    private const double RestartDelay = 0.3;
    private const double MinimumCommitPause = 0.25;
    /// <summary>Speech energy this recent means the user is mid-word and the live words haven't caught up.</summary>
    private const double VoiceHoldWindow = 0.25;
    /// <summary>Quiet is a sum of 50 ms windows, a hair short of a round number.</summary>
    private const double Rounding = 0.001;
    /// <summary>A voice has to rise this far above the room (15 dB) for quiet to mean anything. The fixed pause decides otherwise.</summary>
    private const float ClearVoice = 0.3f;
    /// <summary>Longest a commit is held for audible speech, so steady noise can't block it.</summary>
    private const double MaxCommitHold = 1.2;
    /// <summary>A long hold is transcribed in parts: cut at the first quiet moment after this…</summary>
    private const double PartAfter = 25;
    /// <summary>…and here regardless, before the recorder drops its beginning.</summary>
    private const double PartLimit = 32;
    private const double PartCheckInterval = 0.25;
    /// <summary>A room is quieter than this (−40 dBFS): anything louder from the first buffer on is the user.</summary>
    private const float HeldNoiseFloor = 0.2f;
    /// <summary>Recorded on after a release in the middle of a sound: fingers are faster than last syllables.</summary>
    private const double ReleaseTail = 0.15;
    private const double ShortestAudio = 0.2;

    private readonly AppSettings settings;
    private readonly VoiceModelStore store;
    private readonly SpeechEnvironment environment;
    private readonly PerfTrace perf;
    private readonly ReplySpeaker? speaker;
    private readonly AwayObserver? away;
    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    /// <summary>The one ever made: its 2 MB buffer is erased and used again.</summary>
    private readonly UtteranceRecorder recorder = new();

    private SpeechListeningMode mode;
    private HeldMicrophone? held;
    private IOpenMicrophone? microphone;
    private SpeechAudioSink? sink;
    private ILiveWords? live;
    private string language = "";
    private bool heardSpeech;
    private List<Task<string?>> heldParts = [];
    /// <summary>Bumped by every start and stop: what an earlier session still awaits is given up.</summary>
    private int session;
    private int delivery;
    private Action? endTail;

    private string uncommitted = "", lastPartial = "", lastNormalized = "";
    private object? target;
    private bool hasTarget;
    private Task? deliveryTail;
    private CancellationTokenSource? commitTimer;

    /// <summary>The model's text of the utterance so far, worked out while it is quiet.</summary>
    private sealed class EarlyTranscript(int voicedWindows, double seconds) { public readonly int VoicedWindows = voicedWindows; public readonly double Seconds = seconds; public ModelTranscript? Outcome; public bool IsStranger, IsSureYes; }
    private EarlyTranscript? early;
    private bool decodingEarly;
    private double voicedBefore;

    /// <summary>Whether it is the user's voice, asked in a conversation. Null, or true, also when nobody can tell. Takes what it needs of the sound before it returns.</summary>
    public Func<float[], VoiceCheck, Task<bool>>? IsOwner { get; set; }
    public bool IsListening { get; private set; }
    public Action<string>? OnPartial { get; set; }
    public Action<string>? OnUtterance { get; set; }
    public Action? OnCommitEmpty { get; set; }
    public Action<float>? OnLevel { get; set; }
    public Action<string>? OnError { get; set; }
    /// <summary>What was said earlier couldn't be written down. Something newer may already be listened to, and goes on.</summary>
    public Action<string>? OnDeliveryError { get; set; }
    /// <summary>Where the user works now, asked once for each utterance: when a hold starts listening, and in a conversation
    /// when its first words come. Transcripts arrive later, when the user may be elsewhere.</summary>
    public Func<SpeechListeningMode, object?>? TargetForUtterance { get; set; }
    /// <summary>The target of the utterance being handed to OnUtterance; null outside that call.</summary>
    public object? DeliveredTarget { get; private set; }
    /// <summary>What is being handed to OnUtterance is a yes that passed the strict check of the user's voice, or came from a held shortcut. False outside that call.</summary>
    public bool DeliveredSureYes { get; private set; }
    /// <summary>True from the key press to the end of a session: the microphone test must wait.</summary>
    public bool IsCapturing => IsListening || held is not null;

    /// <param name="speaker">Replies read aloud: a conversation doesn't hear them, a press stops them.</param>
    /// <param name="away">Listening ends when the session locks, sleeps or the display turns off.</param>
    public SpeechListener(AppSettings settings, VoiceModelStore store, ReplySpeaker? speaker = null, AwayObserver? away = null)
        : this(settings, store, new SpeechEnvironment(), speaker, away) { }

    internal SpeechListener(AppSettings settings, VoiceModelStore store, SpeechEnvironment environment, ReplySpeaker? speaker = null, AwayObserver? away = null)
    {
        (this.settings, this.store, this.environment, this.speaker, this.away) = (settings, store, environment, speaker, away);
        perf = environment.Perf;
        settings.PropertyChanged += SettingsChanged;
        if (away is not null) away.Away += UserLeft;
    }

    public void Dispose()
    {
        settings.PropertyChanged -= SettingsChanged;
        if (away is not null) away.Away -= UserLeft;
        CancelPendingDeliveries();
        Stop();
    }

    private void Post(Action action)
    {
        if (context is null) action(); else context.Post(_ => action(), null);
    }

    private void SettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.VoiceInputDeviceId) && IsListening) _ = RestartMicrophone();
        // An instruction that was already finished still goes out; what is being said now doesn't.
        if (e.PropertyName == nameof(AppSettings.MicrophoneMuted) && settings.MicrophoneMuted) Stop();
    }

    private void UserLeft()
    {
        CancelPendingDeliveries();
        Stop();
    }

    // ---- Held shortcut

    public void BeginPreRoll()
    {
        DiscardHeld();
        if (IsListening || settings.MicrophoneMuted || speaker?.IsSpeaking == true || !store.IsInstalled(settings.VoiceAccuracy)
            || VoiceLanguages.For(settings) is null || !environment.MicrophoneAllowed()) return;
        store.Prepare();
        held = OpenHeld(SpeechListeningMode.PushToTalk);
    }

    public void CancelPreRoll()
    {
        if (!IsListening) DiscardHeld();
    }

    private HeldMicrophone OpenHeld(SpeechListeningMode forMode)
    {
        recorder.Erase();
        return MakeHeld(forMode, forMode == SpeechListeningMode.PushToTalk ? HeldNoiseFloor : 1);
    }

    private HeldMicrophone MakeHeld(SpeechListeningMode forMode, float maxInitialNoiseFloor)
    {
        bool conversation = forMode == SpeechListeningMode.Continuous;
        SpeechAudioSink? made = null;
        made = new(recorder, Post, environment.Now, level => { if (IsListening && sink == made) OnLevel?.Invoke(level); },
            conversation ? () => { if (sink == made) CommitIfQuiet(); } : null, maxInitialNoiseFloor,
            conversation && speaker is not null ? () => speaker.IsSpeaking : null) { CancelsEcho = conversation && settings.CancelEcho };
        return new(settings.VoiceInputDeviceId, made, environment.MicrophoneQueue, environment.OpenMicrophone);
    }

    private void DiscardHeld()
    {
        if (held is not { } h) return;
        held = null;
        h.Close();
        recorder.Erase();
    }

    // ---- Start and stop

    /// <summary>Throws <see cref="SpeechException"/> when there is no model, microphone or access. Returns without listening
    /// if Stop or another StartAsync was called meanwhile.</summary>
    public async Task StartAsync(SpeechListeningMode mode)
    {
        if (IsListening) Stop();
        var span = perf.Begin(PerfStage.MicStart);
        int token = ++session;
        this.mode = mode;
        speaker?.Stop();
        try
        {
            if (settings.MicrophoneMuted) throw new SpeechException(SpeechProblem.MicrophoneMuted);
            var model = settings.VoiceAccuracy;
            language = VoiceLanguages.For(settings) ?? throw new SpeechException(SpeechProblem.LanguageUnsupported);
            if (!store.IsInstalled(model))
                throw new SpeechException(store.State(model).Phase is VoiceModelPhase.Downloading or VoiceModelPhase.Preparing ? SpeechProblem.ModelNotReady : SpeechProblem.ModelMissing);
            bool failed = store.State(model).Phase == VoiceModelPhase.Failed;
            store.Prepare(); // A model that failed is tried again, for the next time.
            if (failed) throw new SpeechException(SpeechProblem.ModelNotReady);
            if (!environment.MicrophoneAllowed()) throw new SpeechException(SpeechProblem.MicrophoneDenied);

            if (held is { } old && (old.DeviceId != settings.VoiceInputDeviceId || mode == SpeechListeningMode.Continuous)) DiscardHeld();
            var h = held ??= OpenHeld(mode);
            IOpenMicrophone opened;
            try { opened = await h.Opened; }
            catch (Exception) when (token != session || held != h) { return; }
            if (token != session || held != h) return;
            held = null;
            Adopt(h, opened);
            heardSpeech = false;
            IsListening = true;
            if (mode == SpeechListeningMode.PushToTalk) NoteTarget();
            Func<float[], Task<string?>> decode = audio => store.TryDecodeLiveAsync(audio, language);
            live = environment.MakeLiveWords?.Invoke(recorder, decode) ?? new DecodedLiveWords(recorder, decode, environment.Now, environment.Sleep);
            live.OnText = text => { if (token == session) Recognized(text); };
            live.Attach(sink!);
            if (mode == SpeechListeningMode.PushToTalk) _ = SplitLongHold(token);
            if (!opened.IsRunning) _ = RestartMicrophone(); // The input changed before anyone was told.
        }
        finally
        {
            perf.End(span);
            if (token == session && !IsListening) DiscardHeld(); // A microphone nobody listens to doesn't stay open.
        }
    }

    private void Adopt(HeldMicrophone h, IOpenMicrophone opened)
    {
        (microphone, sink, early, voicedBefore) = (opened, h.Sink, null, 0);
        opened.Interrupted += () => Post(() => { if (IsListening && microphone == opened) _ = RestartMicrophone(); });
    }

    /// <summary>Nothing is captured once this returns; the device stops off this thread.</summary>
    private void CloseMicrophone()
    {
        sink?.Close();
        sink = null;
        if (microphone is not { } running) return;
        microphone = null;
        environment.MicrophoneQueue.Run(running.Close);
    }

    /// <summary>The input device or its format changed, or it was unplugged: the recording goes on with what is there now.</summary>
    private async Task RestartMicrophone()
    {
        int token = session;
        heardSpeech |= sink?.HasMeaningfulSpeech ?? false;
        CloseMicrophone();
        held?.Close();
        for (int attempt = 1; ; attempt++)
        {
            var h = held = MakeHeld(mode, 1);
            try
            {
                var opened = await h.Opened;
                if (token != session || held != h) return;
                held = null;
                Adopt(h, opened);
                live?.Attach(sink!);
                return;
            }
            catch (Exception e)
            {
                if (token != session || held != h) return;
                held = null;
                if (attempt >= RestartAttempts) { Fail(e.Message); return; }
            }
            // Right after a change the new device can be briefly unusable.
            await environment.Sleep(RestartDelay);
            if (token != session || held is not null) return;
        }
    }

    public void Stop()
    {
        session++;
        bool was = IsListening;
        IsListening = false;
        endTail?.Invoke();
        DiscardHeld();
        CloseMicrophone();
        if (live is not null) { live.OnText = null; live.End(); live = null; }
        heardSpeech = false;
        heldParts = [];
        recorder.Erase();
        bool hadPartial = lastPartial.Length > 0;
        ResetTranscript();
        if (hadPartial) OnPartial?.Invoke("");
        if (was || hadPartial) OnLevel?.Invoke(0);
    }

    public SpeechCommitResult StopAndCommit()
    {
        if (!IsListening) { Stop(); return new SpeechCommitResult.Empty(); }
        microphone?.Flush();
        var preview = uncommitted;
        bool spoke = heardSpeech || (sink?.HasMeaningfulSpeech ?? false);
        NoteTarget(); // No live words came, but the model still may hear some.
        var (parts, whom, hold) = (heldParts, target, mode == SpeechListeningMode.PushToTalk);
        var audio = spoke || preview.Length > 0 || parts.Count > 0 ? recorder.TakeUtterance() : null;
        double seconds = Seconds(audio);

        Task<float[]>? tail = null;
        if (hold && audio is not null && sink?.HeardVoiceWithin(VoiceHoldWindow) == true && microphone is not null) tail = RecordTail();
        Stop0();
        if (parts.Count == 0 && preview.Length == 0 && (audio is null || seconds < ShortestAudio)) return new SpeechCommitResult.Empty();
        var trace = perf.UtteranceEnded(hold ? PerfMode.Ptt : PerfMode.Conversation);
        if (parts.Count > 0)
        {
            DeliverHold(parts, audio, tail, whom, trace);
            return new SpeechCommitResult.Transcribing(preview);
        }
        Deliver(hold ? "" : preview, audio, tail, whom, trace);
        return new SpeechCommitResult.Transcribing(preview);

        void Stop0()
        {
            var end = endTail; // The tail just begun outlives this stop.
            endTail = null;
            Stop();
            endTail = end;
        }
    }

    /// <summary>Lets the microphone run a moment longer into a buffer of its own. A new stop or press cuts it short.</summary>
    private Task<float[]> RecordTail()
    {
        endTail?.Invoke();
        var (tailSink, tailMicrophone) = (sink!, microphone!);
        (sink, microphone) = (null, null);
        tailSink.BeginTail();
        var done = new TaskCompletionSource<float[]>();
        Action end = null!;
        end = () =>
        {
            if (endTail == end) endTail = null;
            if (done.Task.IsCompleted) return;
            tailMicrophone.Flush();
            tailSink.Close();
            environment.MicrophoneQueue.Run(tailMicrophone.Close);
            done.TrySetResult(tailSink.TakeTail());
        };
        endTail = end;
        _ = EndLater();
        return done.Task;
        async Task EndLater() { await environment.Sleep(ReleaseTail); end(); }
    }

    public void CancelPendingDeliveries()
    {
        delivery++;
        deliveryTail = null;
        endTail?.Invoke();
    }

    // ---- Live words

    private void Recognized(string text)
    {
        if (!IsListening) return;
        uncommitted = text.Trim();
        if (uncommitted != lastPartial) OnPartial?.Invoke(lastPartial = uncommitted);
        // Punctuation and capitals added after the fact are not new speech and must not push the commit back.
        var normalized = VoiceLanguages.Normalized(uncommitted);
        if (normalized == lastNormalized) return;
        lastNormalized = normalized;
        if (mode != SpeechListeningMode.Continuous) return;
        if (normalized.Length == 0) { commitTimer?.Cancel(); commitTimer = null; return; }
        NoteTarget();
        _ = ScheduleCommit();
        CommitIfQuiet();
    }

    private void NoteTarget()
    {
        if (hasTarget) return;
        hasTarget = true;
        target = TargetForUtterance?.Invoke(mode);
    }

    // ---- Commit

    /// <summary>A transcript is being worked out.</summary>
    internal bool IsWaitingForModel => deliveryTail is not null || decodingEarly;

    private async Task ScheduleCommit()
    {
        commitTimer?.Cancel();
        var mine = commitTimer = new();
        await environment.Sleep(Math.Max(MinimumCommitPause, settings.VoiceCommitPause));
        // Live words lag the audio. While the microphone still hears speech the next words are coming, and committing
        // now would cut them.
        double holdUntil = environment.Now() + MaxCommitHold;
        while (!mine.IsCancellationRequested && environment.Now() < holdUntil && MayStillBeSpeaking) await environment.Sleep(0.08);
        if (mine.IsCancellationRequested || !IsListening || uncommitted.Length == 0) return;

        commitTimer = null;
        var (text, whom) = (uncommitted, target);
        double voiced = sink?.Activity.VoicedSeconds ?? 0;
        var audio = recorder.TakeUtterance();
        var trace = perf.UtteranceEnded(PerfMode.Conversation, sink is null ? null : TimeSpan.FromSeconds(Math.Min(sink.Activity.Silence, 3600)), UtteranceEndReason.FixedPause);
        StartNextUtterance(voiced);
        Deliver(text, audio, null, whom, trace, true);
    }

    /// <summary>With automatic silence the quiet has the first say; the fixed pause is for when there is none.</summary>
    private bool MayStillBeSpeaking => EndsOnQuiet && sink is not null
        ? decodingEarly || sink.Activity.Silence < UtteranceEnd.Required(uncommitted).Silence.TotalSeconds
        : IsHearingSpeech;
    /// <summary>The user is talking, or was a moment ago.</summary>
    public bool IsHearingSpeech => sink?.HeardVoiceWithin(VoiceHoldWindow) ?? false;
    /// <summary>The user is in the middle of an utterance, a pause for thought included: a reply read now would cut it in two.</summary>
    public bool IsMidUtterance => IsListening && (IsHearingSpeech || uncommitted.Length > 0 || IsWaitingForModel
        || sink is { Activity: var a } && a.VoicedSeconds - voicedBefore >= UtteranceEnd.ShortestSpeech.TotalSeconds && a.Silence < MaxCommitHold);
    private bool EndsOnQuiet => mode == SpeechListeningMode.Continuous && settings.VoiceCommitMode == VoiceCommitMode.Auto && store.IsLoaded(settings.VoiceAccuracy);

    private void StartNextUtterance(double voiced)
    {
        ResetTranscript();
        voicedBefore = voiced;
        sink?.ForgetLoudest();
        live?.StartNextUtterance();
    }

    /// <summary>After every buffer, and when words arrive: decode ahead once it gets quiet, and send the utterance once it has
    /// been quiet long enough. If the model has no usable text, the fixed pause sends the live words.</summary>
    private void CommitIfQuiet()
    {
        if (!IsListening || !EndsOnQuiet || sink is null) return;
        var activity = sink.Activity;
        if (early is not null && early.VoicedWindows != activity.VoicedWindows) early = null;
        if (activity.VoicedSeconds - voicedBefore < UtteranceEnd.ShortestSpeech.TotalSeconds - Rounding || activity.Loudest < ClearVoice
            || activity.Silence < UtteranceEnd.DecodeAfter.TotalSeconds - Rounding) return;
        if (early is null)
        {
            if (!decodingEarly) _ = DecodeEarly(activity.VoicedWindows);
            return;
        }
        if (early.Outcome is not { } outcome) return;
        if (outcome is ModelTranscript.Text { Value.Length: 0 } && (uncommitted.Length == 0 || early.IsStranger))
        {
            // A thud, a cough or someone else: forgotten, so it isn't decoded again with the next words.
            if (activity.Silence < UtteranceEnd.Silence.TotalSeconds - Rounding) return;
            recorder.EndUtteranceAtPeek();
            StartNextUtterance(activity.VoicedSeconds);
            return;
        }
        var choice = FinalTranscriptDecision.Choose(uncommitted, outcome, early.Seconds);
        if (choice.Source != FinalTranscriptSource.Model) return;
        var end = UtteranceEnd.Required(uncommitted, choice.Text);
        if (activity.Silence < end.Silence.TotalSeconds - Rounding) return;
        var trace = perf.UtteranceEnded(PerfMode.Conversation, TimeSpan.FromSeconds(activity.Silence), end.Reason);
        perf.Transcript(ModelName, trace);
        NoteTarget();
        var (whom, sure) = (target, early.IsSureYes);
        recorder.EndUtteranceAtPeek();
        StartNextUtterance(activity.VoicedSeconds);
        if (deliveryTail is null) Emit(choice.Text, delivery, whom, trace, sure);
        else Enqueue(whom, trace, () => Task.FromResult((choice.Text, sure)));
    }

    private async Task DecodeEarly(int voicedWindows)
    {
        var audio = recorder.PeekUtterance();
        var mine = early = new(voicedWindows, Seconds(audio));
        if (audio is null) { mine.Outcome = new ModelTranscript.AudioUnavailable(); return; }
        int token = session;
        decodingEarly = true;
        try
        {
            var owner = IsOwner?.Invoke(audio, VoiceCheck.Command);
            var outcome = await store.TranscribeAsync(audio, language, TimeSpan.FromSeconds(15));
            mine.IsStranger = owner is not null && !await owner;
            mine.IsSureYes = !mine.IsStranger && outcome is ModelTranscript.Text { Value: var said } && await IsSureYes(audio, said);
            mine.Outcome = mine.IsStranger ? new ModelTranscript.Text("") : outcome;
        }
        finally { decodingEarly = false; Array.Clear(audio); }
        if (token == session) CommitIfQuiet();
    }

    private Task<bool> IsSureYes(float[] audio, string text) => SpokenAnswer.Of(text, VoiceLanguages.For(settings) == "pl") != true ? Task.FromResult(false)
        : IsOwner?.Invoke(audio, VoiceCheck.Approval) ?? Task.FromResult(true);

    private static double Seconds(float[]? audio) => (double)(audio?.Length ?? 0) / UtteranceRecorder.SampleRate;

    /// <summary>With live words to fall back on, the final text may only take a moment; without, waiting is all there is.</summary>
    private static TimeSpan Deadline(string live, double seconds) => TimeSpan.FromSeconds(live.Length > 0 ? 0.8 + 0.1 * seconds : 15);

    private string ModelName => settings.VoiceAccuracy.ToString();
    private async Task<T> Timed<T>(Task<T> decode, PerfId? trace)
    {
        var span = perf.Begin(PerfStage.AsrDecode, id: trace);
        try { return await decode; }
        finally { perf.End(span); }
    }

    private void Deliver(string liveText, float[]? audio, Task<float[]>? tail, object? whom, PerfId? trace, bool onlyOwner = false)
    {
        int generation = delivery;
        bool conversation = mode == SpeechListeningMode.Continuous;
        Enqueue(whom, trace, async () =>
        {
            audio = await WithTail(audio, tail);
            if (generation != delivery) return ("", false);
            double seconds = Seconds(audio);
            var owner = onlyOwner && audio is not null ? IsOwner?.Invoke(audio, VoiceCheck.Command) : null;
            var outcome = audio is null ? new ModelTranscript.AudioUnavailable() : await Timed(store.TranscribeAsync(audio, language, Deadline(liveText, seconds), liveText.Length > 0 ? Deadline(liveText, seconds) : null), trace);
            // Holding the shortcut is the user's own doing; in a conversation anyone may speak.
            bool sure = !conversation || audio is not null && outcome is ModelTranscript.Text { Value: var said } && await IsSureYes(audio, said);
            if (audio is not null && outcome is not ModelTranscript.TimedOut) Array.Clear(audio);
            if (owner is not null && !await owner) return ("", false);
            // Nothing to fall back on: say so instead of closing the bar silently.
            if (liveText.Length == 0 && outcome is not ModelTranscript.Text) ReportFailure(generation, outcome);
            var choice = FinalTranscriptDecision.Choose(liveText, outcome, seconds);
            perf.Transcript(choice.Source == FinalTranscriptSource.Model ? ModelName : "live", trace);
            return (choice.Text, sure);
        });
    }

    private static async Task<float[]?> WithTail(float[]? audio, Task<float[]>? tail)
    {
        if (tail is null) return audio;
        var end = await tail;
        return audio is null || end.Length == 0 ? audio : [.. audio, .. end];
    }

    // ---- Long holds

    private async Task SplitLongHold(int token)
    {
        while (true)
        {
            await environment.Sleep(PartCheckInterval);
            if (token != session) return;
            TakePartIfLong();
        }
    }

    internal void TakePartIfLong()
    {
        double seconds = recorder.UtteranceSeconds;
        if (!IsListening || seconds < PartLimit && (seconds < PartAfter || IsHearingSpeech)) return;
        heldParts.Add(Transcribe(recorder.TakeUtterance()));
        live?.KeepWords();
    }

    /// <summary>The text of one part; "" when nothing was said in it, null when it couldn't be transcribed.</summary>
    private async Task<string?> Transcribe(float[]? audio)
    {
        if (audio is null || await store.TranscribeAsync(audio, language, TimeSpan.FromSeconds(15)) is not ModelTranscript.Text outcome) return null;
        var text = outcome.Value.Trim();
        return text.Length == 0 || FinalTranscriptDecision.Implausibility(text, "", Seconds(audio)) is null ? text : null;
    }

    /// <summary>All parts as one utterance, or nothing if one is missing.</summary>
    private void DeliverHold(List<Task<string?>> parts, float[]? last, Task<float[]>? tail, object? whom, PerfId? trace)
    {
        int generation = delivery;
        Enqueue(whom, trace, async () =>
        {
            var texts = new List<string?>();
            foreach (var part in parts)
            {
                texts.Add(await part);
                if (generation != delivery) return ("", false);
            }
            last = await WithTail(last, tail);
            if (generation != delivery) return ("", false);
            if (last is not null && Seconds(last) >= ShortestAudio) texts.Add(await Timed(Transcribe(last), trace));
            perf.Transcript(ModelName, trace);
            if (texts.Contains(null)) { ReportFailure(generation, null); return ("", false); }
            return (string.Join(' ', texts.Where(t => t!.Length > 0)), true);
        });
    }

    private void ReportFailure(int generation, ModelTranscript? outcome)
    {
        if (generation == delivery) (OnDeliveryError ?? OnError)?.Invoke(L10n.Tr(outcome is ModelTranscript.NotReady ? "speech.error.local_not_ready" : "speech.error.local_failure"));
    }

    // ---- Delivery

    /// <summary>Works out an utterance's text and sends it after every earlier one.</summary>
    private void Enqueue(object? whom, PerfId? trace, Func<Task<(string Text, bool IsSureYes)>> text)
    {
        int generation = delivery;
        var previous = deliveryTail;
        Task task = null!;
        task = Run();
        deliveryTail = task.IsCompleted ? null : task;
        async Task Run()
        {
            await Task.Yield();
            try
            {
                var final = generation == delivery ? await text() : ("", false);
                if (previous is not null) await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
                Emit(final.Item1, generation, whom, trace, final.Item2);
            }
            finally { if (deliveryTail == task) deliveryTail = null; }
        }
    }

    private void Emit(string text, int generation, object? whom, PerfId? trace, bool sureYes)
    {
        if (generation != delivery) { perf.Discard(trace); return; }
        text = text.Trim();
        if (text.Length == 0) { perf.Discard(trace); OnCommitEmpty?.Invoke(); return; }
        perf.Mark(PerfMark.TranscriptReady, trace);
        (DeliveredTarget, DeliveredSureYes) = (whom, sureYes);
        try { perf.Deliver(trace, () => OnUtterance?.Invoke(text)); }
        finally { (DeliveredTarget, DeliveredSureYes) = (null, false); }
        // The bar clears the live words when an utterance arrives: show what's been said since.
        OnPartial?.Invoke(IsListening ? lastPartial : "");
    }

    private void ResetTranscript()
    {
        commitTimer?.Cancel();
        commitTimer = null;
        uncommitted = lastPartial = lastNormalized = "";
        (target, hasTarget, early) = (null, false, null);
    }

    private void Fail(string message)
    {
        Stop();
        OnError?.Invoke(message);
    }
}
