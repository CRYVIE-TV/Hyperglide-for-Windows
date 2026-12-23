using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>Hands-free: waits for "Jarvis" and takes the instruction that follows, and hears a yes or no while a question waits.
/// <para>The microphone is open all the time while <see cref="AppSettings.WakeWord"/> is on, otherwise only for an answer. What it hears
/// stays in memory for seconds. After a silence the local speech model reads just the opening of what is said; without the name the
/// rest isn't read at all. The microphone closes while the PC is locked, asleep or its display is off.</para>
/// UI thread only; callbacks too.</summary>
public sealed class WakeListener : IDisposable
{
    private const double ShortestName = 0.25, OpeningQuiet = 0.3, OpeningSeconds = 1.3, PhraseEnd = 0.5, Retry = 0.2;
    /// <summary>After the name alone a moment more: the instruction may still follow.</summary>
    private const double AfterName = 0.9, AfterCommand = 0.8, AfterAnswer = 0.6;
    /// <summary>A soft "tak" is hardly more than a click; the model tells them apart.</summary>
    private const double ShortestAnswer = 0.1;
    private const double CommandWait = 8, LongestCommand = 30, AnswerWait = 12, LongestAnswer = 5;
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
    /// <summary>Bumped whenever what is being heard no longer counts: a decode still under way is then ignored.</summary>
    private int turn;
    private bool decoding;
    private double voicedBefore, retryAt, giveUpAt, reopenAfter = ReopenFirst;
    private double? began;
    private int failedWindows;
    private bool openingRead, named;
    private string words = "";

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
    /// <summary>Whether an answer is being listened for.</summary>
    public Action<bool>? OnAwaitingAnswer { get; set; }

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
            case nameof(AppSettings.VoiceInputDeviceId): case nameof(AppSettings.VoiceAccuracy): case nameof(AppSettings.VoiceLocale): CancelCommand(); Close(); Sync(); break;
            case nameof(AppSettings.WakeWord): if (!settings.WakeWord) CancelCommand(); Sync(); break;
        }
    }

    private void Left() { isAway = true; CancelCommand(); EndAnswer(); Sync(); }
    private void Returned() { isAway = false; Sync(); }

    // ---- The microphone

    private bool ShouldListen => !disposed && !isAway && (settings.WakeWord || phase == Phase.Answer)
        && VoiceLanguages.For(settings) is not null && store.IsInstalled(settings.VoiceAccuracy) && environment.MicrophoneAllowed();

    private void Sync()
    {
        if (!ShouldListen) { Close(); return; }
        if (held is not null || microphone is not null) return;
        if (!store.IsLoaded(settings.VoiceAccuracy) && store.State(settings.VoiceAccuracy).Phase == VoiceModelPhase.Ready) store.Prepare();
        if (held is null && microphone is null) _ = Open(); // The store may have reported its loading, which came back here.
    }

    private async Task Open()
    {
        var newSink = new SpeechAudioSink(recorder, Post, environment.Now, Level, Heard, muted: () => IsMicrophoneTaken() || speaker?.IsAudible == true);
        var h = held = new HeldMicrophone(settings.VoiceInputDeviceId, newSink, environment.MicrophoneQueue, environment.OpenMicrophone);
        try
        {
            var opened = await h.Opened;
            if (held != h) return;
            (held, microphone, sink, reopenAfter) = (null, opened, newSink, ReopenFirst);
            opened.Interrupted += () => Post(() => { if (microphone == opened) { Close(); _ = Reopen(); } });
            Forget();
            live?.Attach(newSink);
            if (!opened.IsRunning) { Close(); _ = Reopen(); }
        }
        catch (Exception)
        {
            if (held != h) return;
            h.Close();
            // Unplugged, or another program holds it: quietly tried again, less and less often.
            await environment.Sleep(reopenAfter);
            reopenAfter = Math.Min(ReopenMost, reopenAfter * 2);
            if (held != h) return;
            held = null;
            Sync();
        }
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
        turn++;
        (decoding, voicedBefore, began, openingRead, failedWindows) = (false, 0, null, false, 0);
    }

    private void Post(Action action) { if (context is null) action(); else context.Post(_ => action(), null); }

    private void Level(float level) { if (phase == Phase.Command) OnLevel?.Invoke(level); }

    // ---- Listening

    /// <summary>What was heard so far is over; the next voice begins something new.</summary>
    private void Forget()
    {
        turn++;
        recorder.Restart();
        (decoding, voicedBefore, began, openingRead, failedWindows, retryAt) = (false, sink?.Activity.VoicedSeconds ?? 0, null, false, -1, 0);
        sink?.ForgetLoudest();
    }

    /// <summary>After every buffer.</summary>
    private void Heard()
    {
        if (sink is null || decoding || disposed) return;
        var activity = sink.Activity;
        double now = environment.Now(), voiced = activity.VoicedSeconds - voicedBefore;
        if (voiced > 0.001) began ??= now;
        if (phase == Phase.Waiting) { Watch(activity, voiced, now); return; }

        if (IsAskingAloud() || speaker?.IsSpeaking == true) giveUpAt = now + (phase == Phase.Command ? CommandWait : AnswerWait);
        if (voiced < (phase == Phase.Answer ? ShortestAnswer : UtteranceEnd.ShortestSpeech.TotalSeconds) - 0.001)
        {
            if (voiced > 0.001 && activity.Silence >= PhraseEnd) Forget(); // A click.
            if (now < giveUpAt) return;
            if (phase == Phase.Command) CancelCommand(); else EndAnswer();
            return;
        }
        if (phase == Phase.Command)
        {
            // The user goes on before the "Yes, sir?" came out: it is no longer needed.
            if (speaker is { IsSpeaking: true, IsAudible: false }) speaker.Stop();
            double quiet = named && words.Length == 0 ? AfterName : Math.Max(AfterCommand, UtteranceEnd.Required(words).Silence.TotalSeconds);
            if (activity.Silence >= quiet - 0.001 || now - began > LongestCommand) _ = FinishCommand();
        }
        else if (now - began > LongestAnswer) Forget(); // A conversation in the room, not an answer.
        else if (activity.Silence >= AfterAnswer - 0.001) _ = FinishAnswer();
    }

    private void Watch(VoiceActivity activity, double voiced, double now)
    {
        if (began is null) return;
        bool over = activity.Silence >= PhraseEnd;
        if (openingRead || voiced < ShortestName - 0.001 || activity.VoicedWindows == failedWindows)
        {
            if (over) Forget();
            // In noise without a pause, high sensitivity reads on.
            else if (openingRead && settings.WakeSensitivity == WakeSensitivity.High) Forget();
            return;
        }
        bool complete = now - began >= OpeningSeconds;
        if (complete || activity.Silence >= OpeningQuiet - 0.001)
            if (now >= retryAt) _ = ReadOpening(activity.VoicedWindows, complete || over);
    }

    private async Task ReadOpening(int windows, bool complete)
    {
        if (recorder.Snapshot(null) is not { } snapshot || VoiceLanguages.For(settings) is not { } language) { Forget(); return; }
        int mine = turn;
        decoding = true;
        string? text;
        try { text = await store.TryDecodeLiveAsync(snapshot.Audio, language); }
        finally { Array.Clear(snapshot.Audio); }
        if (mine != turn) return;
        decoding = false;
        if (text is null) { retryAt = environment.Now() + Retry; return; } // The model is busy or still loading.
        if (WakeWord.After(text, settings.WakeSensitivity) is not { } rest)
        {
            if (complete) openingRead = true; else failedWindows = windows;
            return;
        }
        (phase, named, words, giveUpAt) = (Phase.Command, true, rest, environment.Now() + CommandWait);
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
    private string WithoutName(string text) => WakeWord.After(text, named ? settings.WakeSensitivity : WakeSensitivity.Low) ?? text.Trim();

    private async Task FinishCommand()
    {
        int mine = turn;
        decoding = true;
        EndWords();
        var shown = words;
        OnTranscribing?.Invoke(shown);
        var text = await Transcribe(shown);
        if (mine != turn) return;
        text = WithoutName(text);
        bool alone = named;
        Forget();
        words = "";
        if (text.Any(char.IsLetterOrDigit)) { phase = Phase.Waiting; OnCommand?.Invoke(text); return; }
        if (!alone) { CancelCommand(); return; }
        (named, giveUpAt) = (false, environment.Now() + CommandWait);
        OnNameAlone?.Invoke();
        if (phase == Phase.Command && VoiceLanguages.For(settings) is { } language) ShowWords(language);
    }

    private async Task FinishAnswer()
    {
        int mine = turn;
        decoding = true;
        var text = await Transcribe("");
        if (mine != turn) return;
        Forget();
        if (text.Any(char.IsLetterOrDigit)) OnAnswer?.Invoke(SpokenAnswer.Of(text, VoiceLanguages.For(settings) == "pl"));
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
        if (phase != Phase.Command) return;
        phase = Phase.Waiting;
        words = "";
        EndWords();
        Forget();
        OnGaveUp?.Invoke();
    }

    // ---- Answers

    /// <summary>A question waits: what is said from now on, once it has been read out, may answer it.</summary>
    public void AwaitAnswer()
    {
        CancelCommand();
        if (isAway || disposed) return;
        phase = Phase.Answer;
        giveUpAt = environment.Now() + AnswerWait;
        Forget();
        Sync();
        if (ShouldListen) OnAwaitingAnswer?.Invoke(true); else EndAnswer();
    }

    /// <summary>The question was answered or withdrawn, or nobody spoke in time.</summary>
    public void EndAnswer()
    {
        if (phase != Phase.Answer) return;
        phase = Phase.Waiting;
        Forget();
        OnAwaitingAnswer?.Invoke(false);
        Sync();
    }
}
