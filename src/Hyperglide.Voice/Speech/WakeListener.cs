using Hyperglide.Core;
namespace Hyperglide.Voice;

/// <summary>Hands-free: waits for "Jarvis" and takes the instruction that follows, and hears a yes or no while a question waits.
/// <para>The microphone is open all the time while <see cref="AppSettings.WakeWord"/> is on, otherwise only for an answer. What it hears
/// stays in memory for seconds. After a silence the local speech model reads just the opening of what is said; without the name the
/// rest isn't read at all. While a reply is read aloud the name isn't needed: whoever talks over it is listened to. The microphone closes while the PC is locked, asleep or its display is off.</para>
/// UI thread only; callbacks too.</summary>
public sealed class WakeListener : IDisposable
{
    private const double ShortestName = 0.25, OpeningQuiet = 0.3, OpeningSeconds = 1.3, PhraseEnd = 0.5, Retry = 0.2;
    /// <summary>After the name alone a moment more: the instruction may still follow.</summary>
    private const double AfterName = 0.9, AfterCommand = 1.4, AfterAnswer = 0.6;
    /// <summary>Someone who explains something stops to think, above all in the middle of a sentence.</summary>
    private const double AfterExplanation = 3, AfterUnfinished = 3.5, ExplanationSeconds = 2;
    private const int ExplanationWords = 5;
    /// <summary>A long instruction is transcribed in parts, cut at the first quiet moment after this, and here regardless: the recorder holds 35 s.</summary>
    private const double PartAfter = 22, PartLimit = 31, PartQuiet = 0.25;
    /// <summary>A soft "tak" is hardly more than a click; the model tells them apart.</summary>
    private const double ShortestAnswer = 0.1;
    /// <summary>Talking over a reply: first read after this, then again.</summary>
    private const double CutInFirst = 0.7, CutInAgain = 0.3;
    /// <summary>A yes that began sooner after the question wasn't meant for it.</summary>
    private const double SoonestYes = 0.7;
    private const double CommandWait = 8, LongestCommand = 300, AnswerWait = 12, LongestAnswer = 5;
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
    /// <summary>What is being heard began while a reply was read aloud, so it may be that voice; and whether that voice is known to reach the microphone.</summary>
    private bool overReply, hearsReplies;
    /// <summary>A question came while an instruction was being spoken: its answer is listened for afterwards.</summary>
    private bool answerNext;
    private double askedAt;
    private string words = "";
    private readonly List<Task<string?>> parts = [];
    private double partBegan, voicedAtPart;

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
        var newSink = new SpeechAudioSink(recorder, Post, environment.Now, Level, Heard, muted: () => IsMicrophoneTaken() || speaker?.IsAudible == true && !settings.WakeWord);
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
        parts.Clear();
        turn++;
        (decoding, voicedBefore, began, openingRead, failedWindows) = (false, 0, null, false, 0);
        overReply = hearsReplies = false;
    }

    private void Post(Action action) { if (context is null) action(); else context.Post(_ => action(), null); }

    private void Level(float level) { if (phase == Phase.Command) OnLevel?.Invoke(level); }

    // ---- Listening

    /// <summary>What was heard so far is over; the next voice begins something new.</summary>
    private void Forget()
    {
        turn++;
        parts.Clear();
        recorder.Restart();
        (decoding, voicedBefore, began, openingRead, failedWindows, retryAt) = (false, sink?.Activity.VoicedSeconds ?? 0, null, false, -1, 0);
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
            if (activity.Silence >= QuietNeeded(now - began!.Value - activity.Silence) - 0.001 || now - began > LongestCommand) { _ = FinishCommand(); return; }
            double part = now - (parts.Count == 0 ? began!.Value : partBegan);
            if (part < PartLimit && (part < PartAfter || activity.Silence < PartQuiet)) return;
            parts.Add(TranscribePart(recorder.TakeUtterance()));
            (partBegan, voicedAtPart) = (now, activity.VoicedSeconds);
            live?.KeepWords();
        }
        else if (now - began > LongestAnswer) Forget(); // A conversation in the room, not an answer.
        else if (activity.Silence >= AfterAnswer - 0.001) _ = FinishAnswer();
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
        if (overReply)
        {
            bool heardOut = now - began >= OpeningSeconds || activity.Silence >= OpeningQuiet - 0.001;
            if (voiced < ShortestName - 0.001 || activity.VoicedWindows == failedWindows) { if (over) Forget(); }
            else if (now >= retryAt && (heardOut || now - began >= CutInFirst)) _ = ReadCutIn(activity.VoicedWindows, heardOut);
            return;
        }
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
        Take(rest, true, language);
    }

    /// <summary>Someone talks while a reply is read: the reply itself, a "mhm", or the user who has something to say.</summary>
    private async Task ReadCutIn(int windows, bool complete)
    {
        if (recorder.Snapshot(null) is not { } snapshot || VoiceLanguages.For(settings) is not { } language) { Forget(); return; }
        int mine = turn;
        decoding = true;
        string? text;
        try { text = await store.TryDecodeLiveAsync(snapshot.Audio, language); }
        finally { Array.Clear(snapshot.Audio); }
        if (mine != turn) return;
        decoding = false;
        if (text is null) { retryAt = environment.Now() + Retry; return; }
        var read = speaker?.Words ?? "";
        if (text.Any(char.IsLetterOrDigit) && OwnVoice.Is(text, read)) { hearsReplies = true; Forget(); return; }
        text = OwnVoice.Without(text, read, hearsReplies);
        if (WakeWord.After(text, settings.WakeSensitivity) is { } rest) Take(rest, true, language);
        else if (OwnVoice.CutsIn(text, complete, hearsReplies ? read : null)) Take(text.Trim(), false, language);
        else if (complete) Forget();
        else (failedWindows, retryAt) = (windows, environment.Now() + CutInAgain);
    }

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
        return WakeWord.After(text, named ? settings.WakeSensitivity : WakeSensitivity.Low) ?? text.Trim();
    }

    private async Task FinishCommand()
    {
        int mine = turn;
        decoding = true;
        EndWords();
        var shown = words;
        OnTranscribing?.Invoke(shown);
        var text = await TranscribeAll(shown);
        if (mine != turn) return;
        text = WithoutName(text);
        bool alone = named, onlyReply = !named && overReply;
        Forget();
        words = "";
        if (text.Any(char.IsLetterOrDigit)) { phase = Phase.Waiting; OnCommand?.Invoke(text); AnswerNext(); return; }
        if (onlyReply && phase == Phase.Command && VoiceLanguages.For(settings) is { } same)
        {
            // Only his own "Yes, sir?" was heard.
            giveUpAt = environment.Now() + CommandWait;
            ShowWords(same);
            return;
        }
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
        var (over, start, read) = (overReply, began ?? 0, speaker?.Words ?? "");
        Forget();
        if (!text.Any(char.IsLetterOrDigit)) return;
        if (over && OwnVoice.Is(text, read)) { hearsReplies = true; return; }
        var answer = SpokenAnswer.Of(text, VoiceLanguages.For(settings) == "pl");
        // The question itself may say "yes": his own voice must never approve anything.
        if (over && answer == true && (OwnVoice.Shares(text, read) || start - askedAt < SoonestYes)) return;
        if (over) speaker?.Stop();
        OnAnswer?.Invoke(answer);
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
        if (isAway || disposed) return;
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
