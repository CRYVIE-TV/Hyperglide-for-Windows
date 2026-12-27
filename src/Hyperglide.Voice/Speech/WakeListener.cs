using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>Hands-free: waits for "Jarvis" and takes the instruction that follows, and hears a yes or no while a question waits.
/// <para>The microphone is open all the time while <see cref="AppSettings.WakeWord"/> is on, otherwise only for an answer. What it hears
/// stays in memory for seconds. The local speech model reads the opening of each phrase, also in the middle of a talk with others, for that is
/// where he is called; without the name it is forgotten. The first instruction opens a conversation, in which the name isn't needed until nobody has said anything for a while. While a reply is read aloud the name isn't needed: whoever talks over it is listened to. The microphone closes while the PC is locked, asleep or its display is off, or the user muted it.</para>
/// UI thread only; callbacks too.</summary>
public sealed class WakeListener : IDisposable
{
    private const double ShortestName = 0.25, OpeningQuiet = 0.3, OpeningSeconds = 1.3, PhraseEnd = 0.5, Retry = 0.2;
    /// <summary>Where the recording is cut decides whether the model gets a short name right. So a phrase is read up to three times: this long after it began, and when it is over.</summary>
    private static readonly double[] LookAfter = [0.9, 1.7];
    private const int MostLooks = 3, MostVoiceChecks = 2;
    private const double RecentSeconds = 5, LongestLook = 2.6, BetweenLooks = 0.35;
    /// <summary>The voice is noticed only after a buffer, and a "Dż" begins softly.</summary>
    private const double VoiceLead = 0.15;
    /// <summary>A lone name with nothing after it is shorter than this.</summary>
    private const double NameSeconds = 0.75;
    /// <summary>A microphone turned down low still has to be heard.</summary>
    private const float Quietest = -56;
    /// <summary>After the name alone a moment more: the instruction may still follow.</summary>
    private const double AfterName = 0.9, AfterCommand = 1.4, AfterAnswer = 0.6;
    /// <summary>Someone who explains something stops to think, above all in the middle of a sentence.</summary>
    private const double AfterExplanation = 3, AfterUnfinished = 3.5, ExplanationSeconds = 2;
    private const int ExplanationWords = 5;
    /// <summary>A long instruction is transcribed in parts, cut at the first quiet moment after this, and here regardless: the recorder holds 35 s.</summary>
    private const double PartAfter = 22, PartLimit = 31, PartQuiet = 0.25;
    /// <summary>A soft "tak" is hardly more than a click; the model tells them apart.</summary>
    private const double ShortestAnswer = 0.1;
    private const double ShortestCutIn = 0.1;
    /// <summary>Talking over a reply: first read after this, then again.</summary>
    private const double CutInFirst = 0.7, CutInAgain = 0.3;
    /// <summary>A yes that began sooner after the question wasn't meant for it.</summary>
    private const double SoonestYes = 0.7;
    /// <summary>A conversation stays open this long after the last word of either side, and while a task runs, up to this long after the user's.</summary>
    private const double ConversationWait = 60, ConversationInTask = 120;
    /// <summary>The reply comes this soon after its task.</summary>
    private const double ReplyWait = 3;
    private const double CommandWait = 8, LongestCommand = 300, AnswerWait = 12, LongestAnswer = 5;
    /// <summary>Someone else talks on without a pause: after this it is listened to again, for the user may have joined in.</summary>
    private const double StrangerSeconds = 5;
    private const int MostFailedSwitches = 3;
    private const double ReopenFirst = 0.5, ReopenMost = 30;

    private readonly AppSettings settings;
    private readonly VoiceModelStore store;
    private readonly SpeechEnvironment environment;
    private readonly ReplySpeaker? speaker;
    private readonly AwayObserver? away;
    private readonly SynchronizationContext? context = SynchronizationContext.Current;
    private readonly UtteranceRecorder recorder = new();

    private enum Phase { Waiting, Command, Answer }
    private Phase phase;
    private HeldMicrophone? held;
    private IOpenMicrophone? microphone;
    private SpeechAudioSink? sink;
    private ILiveWords? live;
    private bool isAway, disposed;
    /// <summary>The user is on the phone: that is the microphone now, and everything said there is meant for him.</summary>
    private CallAudio? call;
    /// <summary>Bumped whenever what is being heard no longer counts: a decode still under way is then ignored.</summary>
    private int turn;
    private bool decoding;
    private double voicedBefore, retryAt, giveUpAt, reopenAfter = ReopenFirst;
    private double? began;
    private readonly List<Phrase> phrases = [];
    private double lookedAt;
    /// <summary>Where someone began to speak after a pause, or rose above what else is heard.</summary>
    private sealed class Phrase(long start) { public readonly long Start = start; public int Looks, VoiceChecks; public long ReadTo; }
    /// <summary>An instruction or an answer goes on with another microphone: what the last one had heard, and how often the next couldn't be opened.</summary>
    private VoiceActivity? carried;
    private int failedSwitches;
    private bool named;
    /// <summary>What is being heard began while a reply was read aloud, so it may be that voice; and whether that voice is known to reach the microphone.</summary>
    private bool overReply, hearsReplies;
    /// <summary>A question came while an instruction was being spoken: its answer is listened for afterwards.</summary>
    private bool answerNext;
    private double askedAt;
    /// <summary>What is said needs no name; and whether a long task outlasted that, so the reply opens it again.</summary>
    private bool conversing, resumes;
    private double openUntil, lastCommand;
    private double? idleSince;
    private string words = "";
    private readonly List<Task<string?>> parts = [];
    private double partBegan, voicedAtPart;
    /// <summary>What is being heard is someone else's voice; and whose the first part of a long instruction was.</summary>
    private bool stranger;
    private Task<bool>? firstPartIsOwner;

    /// <summary>Another part has the microphone: nothing is heard meanwhile. Asked on any thread.</summary>
    public Func<bool> IsMicrophoneTaken { get; set; } = () => false;
    /// <summary>A question is still being read out: the time to answer hasn't begun.</summary>
    public Func<bool> IsAskingAloud { get; set; } = () => false;
    /// <summary>The name was heard; an instruction may follow or already has begun.</summary>
    public Action? OnCalled { get; set; }
    public Action<string>? OnWords { get; set; }
    public Action<float>? OnLevel { get; set; }
    /// <summary>Only the name was said: he answers, and what is said next is the instruction.</summary>
    public Action? OnNameAlone { get; set; }
    /// <summary>The instruction has ended and its final text is being worked out.</summary>
    public Action<string>? OnTranscribing { get; set; }
    public Action<string>? OnCommand { get; set; }
    /// <summary>Called, but no instruction came.</summary>
    public Action? OnGaveUp { get; set; }
    /// <summary>Yes, no, or null for something else.</summary>
    public Action<bool?>? OnAnswer { get; set; }
    /// <summary>The full stop, said instead of an answer.</summary>
    public Action? OnHalt { get; set; }
    /// <summary>Whether an answer is being listened for.</summary>
    public Action<bool>? OnAwaitingAnswer { get; set; }

    /// <summary>A task is running.</summary>
    public Func<bool> IsBusy { get; set; } = () => false;
    /// <summary>Whether it is the user's voice. Null, or true, also when nobody can tell. Takes what it needs of the sound before it returns.</summary>
    public Func<float[], VoiceCheck, Task<bool>>? IsOwner { get; set; }
    /// <summary>An instruction wasn't followed, for someone else spoke it. OnGaveUp comes next.</summary>
    public Action? OnStranger { get; set; }
    /// <summary>A conversation began or ended.</summary>
    public Action<bool>? OnConversing { get; set; }

    public bool IsConversing => conversing;
    public bool WasCalledByName => named;
    /// <summary>The instruction being handed over is a yes that passed the strict check of the user's voice, as an answer does.</summary>
    public bool IsSureYes { get; private set; }
    public bool IsTakingCommand => phase == Phase.Command;
    public bool IsAwaitingAnswer => phase == Phase.Answer;
    internal bool IsOpen => microphone is not null;

    public WakeListener(AppSettings settings, VoiceModelStore store, ReplySpeaker? speaker = null, AwayObserver? away = null) : this(settings, store, new SpeechEnvironment(), speaker, away) { }
    internal WakeListener(AppSettings settings, VoiceModelStore store, SpeechEnvironment environment, ReplySpeaker? speaker = null, AwayObserver? away = null)
    {
        (this.settings, this.store, this.environment, this.speaker, this.away) = (settings, store, environment, speaker, away);
        settings.PropertyChanged += SettingsChanged;
        store.Changed += Sync;
        if (away is not null) { away.Away += Left; away.Returned += Returned; }
    }

    public void Start() => Sync();

    public CallAudio? Call
    {
        get => call;
        set
        {
            if (call == value) return;
            CancelCommand();
            EndAnswer();
            Close();
            call = value;
            Sync();
            if (call is not null) Converse(environment.Now());
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        settings.PropertyChanged -= SettingsChanged;
        store.Changed -= Sync;
        if (away is not null) { away.Away -= Left; away.Returned -= Returned; }
        Close();
    }

    private void SettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSettings.VoiceInputDeviceId): case nameof(AppSettings.CancelEcho): if (call is null) { Switch(); Sync(); } break;
            case nameof(AppSettings.VoiceAccuracy): case nameof(AppSettings.VoiceLocale): CancelCommand(); Close(); Sync(); break;
            case nameof(AppSettings.MicrophoneMuted):
                if (call is not null) break; // The phone's microphone is another one.
                VoiceLog.Note(settings.MicrophoneMuted ? "wake: closes the microphone" : "wake: opens the microphone again");
                if (settings.MicrophoneMuted) { CancelCommand(); EndAnswer(); }
                Sync();
                break;
            case nameof(AppSettings.WakeWord): if (!settings.WakeWord) CancelCommand(); Sync(); break;
        }
    }

    private void Left() { isAway = true; if (call is not null) return; CancelCommand(); EndAnswer(); Sync(); }
    private void Returned() { isAway = false; Sync(); }

    // ---- The microphone

    private bool ShouldListen => !disposed && (call is not null || !isAway && !settings.MicrophoneMuted && (settings.WakeWord || phase == Phase.Answer) && environment.MicrophoneAllowed())
        && VoiceLanguages.For(settings) is not null && store.IsInstalled(settings.VoiceAccuracy);

    private void Sync()
    {
        if (!ShouldListen)
        {
            Close();
            CancelCommand();
            // Nothing tells when Windows allows the microphone again.
            if (!disposed && settings.WakeWord && !isAway && !environment.MicrophoneAllowed()) _ = LookAgain(PermissionWait);
            return;
        }
        if (store.State(settings.VoiceAccuracy).Phase == VoiceModelPhase.Failed) _ = LoadAgain(); else loadAfter = LoadFirst;
        if (held is not null || microphone is not null) return;
        if (!store.IsLoaded(settings.VoiceAccuracy) && store.State(settings.VoiceAccuracy).Phase == VoiceModelPhase.Ready) store.Prepare();
        if (held is null && microphone is null) _ = Open(); // The store may have reported its loading, which came back here.
    }

    private const double PermissionWait = 10, LoadFirst = 30, LoadMost = 300;
    private bool looksAgain, loadsAgain;
    private double loadAfter = LoadFirst;
    private async Task LookAgain(double after)
    {
        if (looksAgain) return;
        looksAgain = true;
        await environment.Sleep(after);
        looksAgain = false;
        Sync();
    }
    /// <summary>The model couldn't be loaded, maybe only because so much else was starting.</summary>
    private async Task LoadAgain()
    {
        if (loadsAgain) return;
        loadsAgain = true;
        await environment.Sleep(loadAfter);
        loadsAgain = false;
        loadAfter = Math.Min(LoadMost, loadAfter * 2);
        if (ShouldListen && store.State(settings.VoiceAccuracy).Phase == VoiceModelPhase.Failed) store.Prepare();
    }
    private bool HasNoModel => store.State(settings.VoiceAccuracy).Phase == VoiceModelPhase.Failed;

    private async Task Open()
    {
        var phone = call;
        var newSink = new SpeechAudioSink(recorder, Post, environment.Now, Level, Heard, muted: () => phone is null && (IsMicrophoneTaken() || speaker?.IsAudible == true && !settings.WakeWord), maxInitialNoiseFloor: 0.2f) { CancelsEcho = settings.CancelEcho, Quietest = Quietest };
        bool goesOn = carried is not null;
        if (carried is { } before) newSink.Continue(before);
        var h = held = new HeldMicrophone(settings.VoiceInputDeviceId, newSink, environment.MicrophoneQueue, phone is null ? environment.OpenMicrophone : (_, sink, _) => new CallMicrophone(phone, sink));
        try
        {
            var opened = await h.Opened;
            if (held != h) return;
            (held, microphone, sink, reopenAfter) = (null, opened, newSink, ReopenFirst);
            opened.Interrupted += () => Post(() => { if (microphone == opened) { Switch(); _ = Reopen(); } });
            (carried, failedSwitches) = (null, 0);
            if (!goesOn) Forget();
            live?.Attach(newSink);
            if (!opened.IsRunning) { Switch(); _ = Reopen(); }
        }
        catch (Exception)
        {
            if (held != h) return;
            h.Close();
            // Right after a change the new device can be briefly unusable; then nothing is heard any more, and nothing would end it.
            if (!goesOn || ++failedSwitches > MostFailedSwitches) { carried = null; CancelCommand(); recorder.Erase(); }
            // Unplugged, or another program holds it: quietly tried again, less and less often.
            await environment.Sleep(reopenAfter);
            reopenAfter = Math.Min(ReopenMost, reopenAfter * 2);
            if (held != h) return;
            held = null;
            Sync();
        }
    }

    /// <summary>Another microphone, or this one is gone: a conversation stays open, and what is being said goes on with the next.</summary>
    private void Switch()
    {
        if (phase == Phase.Waiting && began is null || carried is null && sink is null) { Close(); return; }
        carried ??= sink!.Activity;
        held?.Close();
        held = null;
        sink?.Close();
        sink = null;
        if (microphone is not { } running) return;
        microphone = null;
        environment.MicrophoneQueue.Run(running.Close);
    }

    private async Task Reopen() { await environment.Sleep(ReopenFirst); Sync(); }

    private void Close()
    {
        held?.Close();
        held = null;
        sink?.Close();
        sink = null;
        if (microphone is { } running)
        {
            microphone = null;
            environment.MicrophoneQueue.Run(running.Close);
        }
        recorder.Erase();
        (carried, failedSwitches) = (null, 0);
        parts.Clear();
        turn++;
        (stranger, firstPartIsOwner) = (false, null);
        (decoding, voicedBefore, began) = (false, 0, null);
        phrases.Clear();
        overReply = hearsReplies = false;
    }

    private void Post(Action action) { if (context is null) action(); else context.Post(_ => action(), null); }

    private void Level(float level) { if (phase == Phase.Command || conversing) OnLevel?.Invoke(level); }

    // ---- Listening

    /// <summary>What was heard so far is over; the next voice begins something new.</summary>
    private void Forget()
    {
        turn++;
        parts.Clear();
        (stranger, firstPartIsOwner) = (false, null);
        recorder.Restart();
        (decoding, voicedBefore, began, retryAt) = (false, sink?.Activity.VoicedSeconds ?? 0, null, 0);
        phrases.Clear();
        overReply = false;
        sink?.ForgetLoudest();
    }

    /// <summary>After every buffer.</summary>
    private void Heard()
    {
        if (sink is null || decoding || disposed) return;
        var activity = sink.Activity;
        double now = environment.Now(), voiced = activity.VoicedSeconds - voicedBefore;
        if (voiced > 0.001 && began is null) (began, overReply) = (now, speaker?.IsAudible == true);
        // A cough just before the reply: from here on the recording holds his voice as well. Outside a conversation only the name counts then.
        else if (began is not null && !overReply && (conversing || phase != Phase.Waiting) && speaker?.IsAudible == true) overReply = true;
        KeepConversing(now);
        if (phase == Phase.Waiting) { Watch(activity, voiced, now); return; }

        if (IsAskingAloud() || speaker?.IsSpeaking == true) giveUpAt = now + (phase == Phase.Command ? CommandWait : AnswerWait);
        // What was already recognized is no click, however soft.
        if (voiced < (phase == Phase.Answer || !named && words.Length > 0 ? ShortestAnswer : UtteranceEnd.ShortestSpeech.TotalSeconds) - 0.001)
        {
            if (voiced > 0.001 && activity.Silence >= PhraseEnd) Forget(); // A click.
            if (now < giveUpAt) return;
            if (phase == Phase.Command) GiveUp(); else EndAnswer();
            return;
        }
        if (phase == Phase.Command)
        {
            // The user goes on before the "Yes, sir?" came out: it is no longer needed.
            if (speaker is { IsSpeaking: true, IsAudible: false }) speaker.Stop();
            if (activity.Silence >= QuietNeeded(now - began!.Value - activity.Silence) - 0.001 || now - began > LongestCommand) { _ = FinishCommand(); return; }
            double part = now - (parts.Count == 0 ? began!.Value : partBegan);
            if (part < PartLimit && (part < PartAfter || activity.Silence < PartQuiet)) return;
            var audio = recorder.TakeUtterance();
            if (parts.Count == 0 && audio is not null) firstPartIsOwner = IsOwners(audio, overReply ? VoiceCheck.Overlapping : VoiceCheck.Command);
            parts.Add(TranscribePart(audio));
            (partBegan, voicedAtPart) = (now, activity.VoicedSeconds);
            live?.KeepWords();
        }
        else if (now - began > LongestAnswer) Forget(); // A conversation in the room, not an answer.
        else if (activity.Silence >= AfterAnswer - 0.001) _ = FinishAnswer();
    }

    private void KeepConversing(double now)
    {
        if (call is not null) { Converse(now); return; } // Until they hang up.
        bool talks = speaker?.IsSpeaking == true;
        if (!conversing)
        {
            if (!resumes) return;
            // Only what is said about that task opens it again, not something read aloud much later.
            if (talks) { resumes = false; Converse(now); }
            else if (IsBusy()) idleSince = null;
            else if (now - (idleSince ??= now) > ReplyWait) resumes = false;
            return;
        }
        if (phase != Phase.Waiting || talks || now - lastCommand < ConversationInTask && IsBusy()) openUntil = now + ConversationWait;
        else if (now >= openUntil + (began is null ? 0 : CommandWait / 2)) // Someone may just be beginning.
        {
            bool busy = IsBusy();
            EndConversation();
            (resumes, idleSince) = (busy, null);
        }
    }
    private void Converse(double now)
    {
        openUntil = now + ConversationWait;
        if (conversing) return;
        conversing = true;
        OnConversing?.Invoke(true);
    }

    /// <summary>From now on only the name counts.</summary>
    public void EndConversation()
    {
        resumes = false;
        if (!conversing) return;
        conversing = false;
        OnConversing?.Invoke(false);
    }

    private double QuietNeeded(double spoken)
    {
        if (named && words.Length == 0 && spoken < ExplanationSeconds) return AfterName;
        if (UtteranceEnd.LooksUnfinished(words)) return AfterUnfinished;
        return spoken >= ExplanationSeconds || TranscriptWords.Split(words).Count >= ExplanationWords ? AfterExplanation : AfterCommand;
    }

    private void Watch(VoiceActivity activity, double voiced, double now)
    {
        if (began is null) return;
        bool over = activity.Silence >= PhraseEnd;
        if (stranger)
        {
            if (over || now - began > StrangerSeconds) Forget();
            return;
        }
        if (overReply || conversing)
        {
            bool heardOut = now - began >= OpeningSeconds || activity.Silence >= OpeningQuiet - 0.001;
            // In a conversation a soft "tak" counts, as in an answer.
            // So does a "stop" over a reply, of which the echo canceller leaves only a part.
            if (voiced < (conversing && !overReply ? ShortestAnswer : settings.CancelEcho && !hearsReplies ? ShortestCutIn : ShortestName) - 0.001) { if (over) Forget(); }
            else if (now >= retryAt && (heardOut || now - began >= CutInFirst)) _ = ReadCutIn(heardOut);
            return;
        }
        Spot(activity, voiced, over, now);
    }

    /// <summary>Whether he is called at the beginning of one of the latest phrases.</summary>
    private void Spot(VoiceActivity activity, double voiced, bool over, double now)
    {
        if (voiced < ShortestName - 0.001) { if (over) Forget(); return; }
        if (now < retryAt) return;
        var (audio, start) = recorder.Recent(RecentSeconds, PhraseStarts.Window);
        long end = start + audio.Length, voiceEnd = end - (long)(activity.Silence * UtteranceRecorder.SampleRate);
        foreach (int at in PhraseStarts.In(audio))
            if (phrases.Count == 0 || start + at > phrases[^1].Start + 2 * PhraseStarts.Window) phrases.Add(new(start + at));
        // A quiet voice hardly rises above the noise of the room: then the phrase begins where the voice did.
        double since = now - began!.Value + VoiceLead;
        if (since < RecentSeconds && Math.Max(start, end - (long)(since * UtteranceRecorder.SampleRate)) is var voice && !phrases.Any(p => p.Start >= voice - 2 * PhraseStarts.Window)) phrases.Add(new(voice));
        phrases.RemoveAll(p => p.Start < start);
        bool quiet = activity.Silence >= OpeningQuiet - 0.001;
        foreach (var p in phrases)
        {
            double age = (double)(end - p.Start) / UtteranceRecorder.SampleRate;
            // A long phrase is read twice while it lasts; a short one again when it is over.
            bool due = p.Looks < LookAfter.Length && age >= LookAfter[p.Looks] && end - p.ReadTo > 0 && voiceEnd > p.ReadTo || p.Looks < MostLooks && age <= LongestLook + 1 && (quiet && voiceEnd > p.ReadTo || over && p.Looks < MostLooks - 1);
            if (!due || !over && now - lookedAt < BetweenLooks) continue;
            var said = audio[(int)(p.Start - start)..Math.Min(audio.Length, (int)(p.Start - start + LongestLook * UtteranceRecorder.SampleRate))];
            Array.Clear(audio);
            _ = Look(p, said, end, now - age);
            return;
        }
        Array.Clear(audio);
        if (over) Forget();
    }

    private async Task Look(Phrase phrase, float[] said, long end, double beganAt)
    {
        if (VoiceLanguages.For(settings) is not { } language) { Forget(); return; }
        int mine = turn;
        decoding = true;
        lookedAt = environment.Now();
        // The model wants a moment of quiet first, and every look is cut a little differently.
        int lead = UtteranceRecorder.SampleRate * (phrase.Looks == 1 ? 3 : 5) / 10, tail = phrase.Looks == 0 ? 0 : UtteranceRecorder.SampleRate * 3 / 10;
        var audio = new float[lead + said.Length + tail];
        said.CopyTo(audio, lead);
        string? text, rest = null;
        bool owner = true;
        try
        {
            text = await store.TryDecodeLiveAsync(audio, language);
            if (mine == turn && text is not null && (rest = WakeWord.Called(text, settings.WakeSensitivity)) is not null) owner = await IsOwners(said, VoiceCheck.Opening);
        }
        finally { Array.Clear(audio); Array.Clear(said); }
        if (mine != turn) return;
        decoding = false;
        if (text is null)
        {
            // The model is busy or still loading.
            if (HasNoModel) Forget(); else retryAt = environment.Now() + Retry;
            return;
        }
        phrase.Looks++;
        phrase.ReadTo = end;
        if (rest is null) return;
        if (!owner)
        {
            VoiceLog.Note("wake: the name was heard, in another voice");
            if (++phrase.VoiceChecks >= MostVoiceChecks) phrase.Looks = MostLooks;
            return;
        }
        VoiceLog.Note("wake: the name was heard");
        recorder.BeginAt(phrase.Start); // What was said to others before isn't part of the instruction.
        began = beganAt;
        voicedBefore = Math.Max(voicedBefore, (sink?.Activity.VoicedSeconds ?? 0) - (environment.Now() - beganAt));
        phrases.Clear();
        Take(rest, true, language);
    }
    /// <summary>Someone talks while a reply is read: the reply itself, a "mhm", or the user who has something to say.</summary>
    private async Task ReadCutIn(bool complete)
    {
        if (recorder.Snapshot(null) is not { } snapshot || VoiceLanguages.For(settings) is not { } language) { Forget(); return; }
        int mine = turn;
        decoding = true;
        string? text;
        bool owner = true;
        try
        {
            text = await store.TryDecodeLiveAsync(snapshot.Audio, language);
            if (mine == turn && text?.Any(char.IsLetterOrDigit) == true) owner = SilencesHim(text) || await IsOwners(snapshot.Audio, overReply ? VoiceCheck.Overlapping : VoiceCheck.Opening);
        }
        finally { Array.Clear(snapshot.Audio); }
        if (mine != turn) return;
        decoding = false;
        if (text is null && complete && HasNoModel) { Forget(); return; }
        if (text is null) { retryAt = environment.Now() + Retry; return; }
        if (!owner)
        {
            if (complete) stranger = true; else retryAt = environment.Now() + CutInAgain; // More of the voice tells more.
            return;
        }
        var read = speaker?.Words ?? "";
        if (overReply)
        {
            if (text.Any(char.IsLetterOrDigit) && OwnVoice.Is(text, read)) { hearsReplies = true; Forget(); return; }
            text = OwnVoice.Without(text, read, hearsReplies);
        }
        if (WakeWord.After(text, settings.WakeSensitivity) is { } rest) Take(rest, true, language);
        else if ((overReply ? OwnVoice.CutsIn(text, complete, hearsReplies ? read : null) : OwnVoice.SaysSomething(text, complete))) Take(text.Trim(), false, language);
        else if (complete) Forget();
        else retryAt = environment.Now() + (sink?.Activity.Silence is > 0 and var quiet ? Math.Max(0, OpeningQuiet - quiet) : CutInAgain); // Once more when it is over, also without another sound.
    }

    /// <summary>Whoever says it: a wrong "stop" does little harm, an ignored one does.</summary>
    private static bool SilencesHim(string text) => SpokenAnswer.IsHush(text) || SpokenAnswer.IsStop(text);
    private Task<bool> IsOwners(float[] audio, VoiceCheck check) => call is null && IsOwner is { } knows ? knows(audio, check) : Task.FromResult(true); // The page asked for the PIN. In a call the voice print of another microphone says nothing.

    /// <summary>From here on it is an instruction.</summary>
    private void Take(string rest, bool byName, string language)
    {
        (phase, named, words, giveUpAt) = (Phase.Command, byName, rest, environment.Now() + CommandWait);
        OnCalled?.Invoke();
        if (phase != Phase.Command) return;
        if (rest.Length > 0) OnWords?.Invoke(rest);
        ShowWords(language);
    }

    private void ShowWords(string language)
    {
        EndWords();
        Func<float[], Task<string?>> decode = audio => store.TryDecodeLiveAsync(audio, language);
        var mine = live = environment.MakeLiveWords?.Invoke(recorder, decode) ?? new DecodedLiveWords(recorder, decode, environment.Now, environment.Sleep);
        mine.OnText = text =>
        {
            if (live != mine || phase != Phase.Command) return;
            words = WithoutName(text);
            OnWords?.Invoke(words);
        };
        if (sink is not null) mine.Attach(sink);
    }
    private void EndWords()
    {
        if (live is null) return;
        live.OnText = null;
        live.End();
        live = null;
    }
    private string WithoutName(string text)
    {
        if (overReply && speaker is not null) text = OwnVoice.Is(text, speaker.Words) ? "" : OwnVoice.Without(text, speaker.Words, hearsReplies);
        return (named ? WakeWord.Called(text, settings.WakeSensitivity) : WakeWord.After(text, WakeSensitivity.Low)) ?? text.Trim();
    }

    private async Task FinishCommand()
    {
        int mine = turn;
        decoding = true;
        EndWords();
        var shown = words;
        double voicedInAll = (sink?.Activity.VoicedSeconds ?? 0) - voicedBefore;
        OnTranscribing?.Invoke(shown);
        var owner = firstPartIsOwner;
        float[]? whole = null;
        if (owner is null && recorder.Snapshot(null) is { } said)
        {
            owner = IsOwners(said.Audio, overReply ? VoiceCheck.Overlapping : VoiceCheck.Command);
            whole = said.Audio;
        }
        var text = await TranscribeAll(shown);
        bool isOwner = owner is null || await owner;
        bool sureYes = whole is not null && mine == turn && isOwner && SpokenAnswer.Of(WithoutName(text), VoiceLanguages.For(settings) == "pl") == true && await IsOwners(whole, VoiceCheck.Approval);
        if (whole is not null) Array.Clear(whole);
        if (mine != turn) return;
        if (!isOwner && text.Any(char.IsLetterOrDigit) && !SilencesHim(text))
        {
            OnStranger?.Invoke();
            GiveUp();
            return;
        }
        // In an open conversation too the name alone only calls him.
        // In a name that was already heard, but comes back as something else, there is no instruction.
        bool justName = !(overReply && speaker is not null) && (WakeWord.After(text, settings.WakeSensitivity) is { } after ? after == ""
            : named && shown.Length == 0 && voicedInAll < NameSeconds && !SilencesHim(text));
        text = justName ? "" : WithoutName(text);
        if (VoiceLanguages.For(settings) == "pl") text = SpokenAnswer.WithoutMisheardNo(text);
        bool alone = named || justName, onlyReply = !named && overReply;
        Forget();
        words = "";
        if (text.Any(char.IsLetterOrDigit)) 
        {
            phase = Phase.Waiting;
            resumes = false;
            lastCommand = environment.Now();
            Converse(lastCommand); // First, so that the instruction may end it.
            IsSureYes = sureYes;
            try { OnCommand?.Invoke(text); }
            finally { IsSureYes = false; }
            AnswerNext();
            return;
        }
        if (onlyReply && phase == Phase.Command && VoiceLanguages.For(settings) is { } same)
        {
            // Only his own "Yes, sir?" was heard.
            giveUpAt = environment.Now() + CommandWait;
            ShowWords(same);
            return;
        }
        if (!alone) { GiveUp(); return; }
        (named, giveUpAt) = (false, environment.Now() + CommandWait);
        OnNameAlone?.Invoke();
        if (phase == Phase.Command && VoiceLanguages.For(settings) is { } language) ShowWords(language);
    }

    private async Task FinishAnswer()
    {
        int mine = turn;
        decoding = true;
        var said = recorder.Snapshot(null)?.Audio;
        var text = await Transcribe("");
        bool halt = SpokenAnswer.IsHalt(text);
        bool? answer = halt ? false : SpokenAnswer.Of(text, VoiceLanguages.For(settings) == "pl");
        // Anyone may say no. A yes has to be the user's, and what others talk about is no answer at all.
        bool owner = answer == false || said is null || !text.Any(char.IsLetterOrDigit) || await IsOwners(said, answer == true ? VoiceCheck.Approval : VoiceCheck.Command);
        if (said is not null) Array.Clear(said);
        if (mine != turn) return;
        var (over, start, read) = (overReply, began ?? 0, speaker?.Words ?? "");
        Forget();
        if (!text.Any(char.IsLetterOrDigit)) return;
        if (over && OwnVoice.Is(text, read)) { hearsReplies = true; return; }
        if (!owner)
        {
            if (answer == true) OnAnswer?.Invoke(null); // Asked once more, for a short "yes" is hard to tell.
            return;
        }
        // The question itself may say "yes": his own voice must never approve anything.
        if (over && answer == true && OwnVoice.Shares(text, read)) return;
        // Said to someone else just as the question came up. Asked once more instead.
        if (answer == true && start - askedAt < SoonestYes) { if (!over) OnAnswer?.Invoke(null); return; }
        if (over) speaker?.Stop();
        if (halt && OnHalt is { } stop) stop(); else OnAnswer?.Invoke(answer);
    }

    private async Task<string> TranscribeAll(string shown)
    {
        if (parts.Count == 0) return await Transcribe(shown);
        Task<string?>[] all = sink is null || sink.Activity.VoicedSeconds - voicedAtPart >= UtteranceEnd.ShortestSpeech.TotalSeconds - 0.001
            ? [.. parts, TranscribePart(recorder.TakeUtterance())] : [.. parts];
        var texts = await Task.WhenAll(all);
        // With a hole in it an instruction could mean something else: then the words that were shown count.
        return texts.Contains(null) ? shown : string.Join(' ', texts.Where(t => t!.Length > 0));
    }

    /// <summary>Null when it couldn't be transcribed.</summary>
    private async Task<string?> TranscribePart(float[]? audio)
    {
        if (audio is null || VoiceLanguages.For(settings) is not { } language) return null;
        double seconds = (double)audio.Length / UtteranceRecorder.SampleRate;
        var outcome = await store.TranscribeAsync(audio, language, TimeSpan.FromSeconds(15));
        if (outcome is not ModelTranscript.TimedOut) Array.Clear(audio);
        return outcome is ModelTranscript.Text { Value: var value } && (value.Trim().Length == 0 || FinalTranscriptDecision.Implausibility(value.Trim(), "", seconds) is null) ? value.Trim() : null;
    }

    private async Task<string> Transcribe(string shown)
    {
        if (recorder.TakeUtterance() is not { } audio || VoiceLanguages.For(settings) is not { } language) return shown;
        double seconds = (double)audio.Length / UtteranceRecorder.SampleRate;
        var outcome = await store.TranscribeAsync(audio, language, TimeSpan.FromSeconds(15));
        if (outcome is not ModelTranscript.TimedOut) Array.Clear(audio);
        return FinalTranscriptDecision.Choose(shown, outcome, seconds).Text;
    }

    /// <summary>Escape, a held shortcut, the locked PC: the instruction isn't sent.</summary>
    public void CancelCommand()
    {
        GiveUp();
        EndConversation();
    }

    private void GiveUp()
    {
        if (phase != Phase.Command) return;
        phase = Phase.Waiting;
        words = "";
        EndWords();
        Forget();
        OnGaveUp?.Invoke();
        AnswerNext();
    }
    private void AnswerNext()
    {
        if (!answerNext) return;
        answerNext = false;
        AwaitAnswer();
    }

    // ---- Answers

    /// <summary>A question waits: what is said from now on, once it has been read out, may answer it.</summary>
    public void AwaitAnswer()
    {
        if (isAway && call is null || disposed) return;
        if (phase == Phase.Command) { answerNext = true; return; } // The user is speaking, and is heard out first.
        phase = Phase.Answer;
        askedAt = environment.Now();
        giveUpAt = askedAt + AnswerWait;
        Forget();
        Sync();
        if (ShouldListen) OnAwaitingAnswer?.Invoke(true); else EndAnswer();
    }

    /// <summary>The question was answered or withdrawn, or nobody spoke in time.</summary>
    public void EndAnswer()
    {
        answerNext = false;
        if (phase != Phase.Answer) return;
        phase = Phase.Waiting;
        Forget();
        OnAwaitingAnswer?.Invoke(false);
        Sync();
    }
}
