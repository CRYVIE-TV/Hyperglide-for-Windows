namespace Hyperglide.Phone;

/// <summary>Calls the user from Jarvis' own Linphone account, and takes the calls the user makes to it. One call at a time. UI thread; what happens elsewhere is brought to it.</summary>
public sealed class PhoneCalls(AppSettings settings, ISecretStore secrets, Func<string, Task<float[]?>> speak) : IPhoneCalls, IDisposable
{
    private const string SecretName = "linphone-jarvis", CodeName = "call-code";
    public const string TestWords = "Good day. This is Jarvis. This is only a test call, and everything works. Goodbye.";
    private readonly SynchronizationContext ui = SynchronizationContext.Current ?? new();
    private CancellationTokenSource? calling;
    private Task? running;
    private bool? hasPassword, hasCode;
    private bool disposed;

    public CallPhase Phase { get; private set; }
    public CallResult? Last { get; private set; }
    public string Detail { get; private set; } = "";
    public bool HeardPhone { get; private set; }
    public event Action? Changed;

    /// <summary>Whether the user can be talked with now, not only told something.</summary>
    public Func<bool> CanTalk { get; set; } = () => false;
    /// <summary>The call was answered: from here on it is a talk. With why he calls.</summary>
    public Action<CallLine, string>? OnTalk { get; set; }
    public Action? OnTalkEnded { get; set; }
    /// <summary>What became of calls, without names or words.</summary>
    public Action<string>? Log { get; set; }
    /// <summary>For tests. With what to call when it rings and when it is answered.</summary>
    internal Func<Action, Action, SipCall>? MakeCall { get; init; }

    /// <summary>What approves risky steps in a call; null when there is none.</summary>
    public string? Code { get { try { return secrets.Read(CodeName) is { } c && CallTalk.IsCode(c) ? c : null; } catch (InvalidOperationException) { return null; } } }
    public bool HasCode => hasCode ??= Code is not null;
    public void SaveCode(string code)
    {
        if (code.Length > 0 && !CallTalk.IsCode(code)) throw new ArgumentException(L10n.Tr("settings.calls.code_wrong"));
        hasCode = null;
        if (code.Length == 0) { secrets.Delete(CodeName); settings.CallCodeFirst = false; }
        else secrets.Write(CodeName, code);
        Changed?.Invoke();
    }

    /// <summary>The name alone, from whatever was typed or pasted: "sip:name@sip.linphone.org" or "name". Null when it can't be one.</summary>
    public static string? Name(string typed)
    {
        var name = typed.Trim().ToLowerInvariant();
        if (name.StartsWith("sip:", StringComparison.Ordinal)) name = name[4..];
        if (name.EndsWith("@" + SipCall.Domain, StringComparison.Ordinal)) name = name[..^(SipCall.Domain.Length + 1)];
        return name.Length is > 0 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '+') ? name : null;
    }

    private string? Password { get { try { return secrets.Read(SecretName); } catch (InvalidOperationException) { return null; } } }
    public bool HasPassword => hasPassword ??= Password is { Length: > 0 };
    public void SavePassword(string password)
    {
        hasPassword = null;
        if (password.Length == 0) secrets.Delete(SecretName);
        else secrets.Write(SecretName, password);
        Last = null;
        listensFor = null;
        Listen();
        Changed?.Invoke();
    }
    public bool IsReady => Name(settings.JarvisSipName) is { } from && Name(settings.UserSipName) is { } to && from != to && HasPassword;

    /// <summary>What the user still has to set up before he can call, and where. Null: nothing.</summary>
    public string? Missing
    {
        get
        {
            if (IsReady) return null;
            var (jarvis, user) = (Name(settings.JarvisSipName), Name(settings.UserSipName));
            var parts = new List<string>();
            if (user is null) parts.Add("user");
            if (jarvis is null) parts.Add("jarvis");
            if (!HasPassword) parts.Add("password");
            if (user is not null && user == jarvis) parts.Add("same");
            return L10n.Format("phone.call.not_ready", string.Join(", ", parts.Select(p => L10n.Tr("phone.call.missing." + p))));
        }
    }

    /// <summary>A real call, to talk; when that is off he only says that he was asked to.</summary>
    public Task<CallResult> TalkAsync() => CallAsync(AlertCenter.Asked(AskedNow).Words, AskedNow);
    private static readonly TimeSpan VoiceWait = TimeSpan.FromSeconds(30);
    private const string AskedNow = "You asked me to call you.";
    public Task<CallResult> TryAsync() => CallAsync(TestWords);

    /// <param name="words">General ones only: they pass through a service that promises nothing.</param>
    /// <param name="reason">For a talk: why he calls, without the greeting. Null: it is only said.</param>
    public async Task<CallResult> CallAsync(string words, string? reason = null)
    {
        if (calling is not null) return CallResult.Cancelled;
        if (!IsReady || Password is not { Length: > 0 } password) return CallResult.WrongAccount;
        var mine = calling = new();
        var result = CallResult.Unreachable;
        (Last, Detail, HeardPhone) = (null, "", false);
        void Reached(CallPhase phase) => ui.Post(_ => { if (calling == mine) Set(phase); }, null);
        Set(CallPhase.Dialing);
        bool talks = reason is not null && CanTalk() && OnTalk is not null, talking = false;
        CallLine? line = null;
        void Answered()
        {
            Reached(CallPhase.Answered);
            if (talks) ui.Post(_ => { if (calling != mine) return; talking = true; OnTalk!(line!, reason!); }, null);
        }
        void Ringing() => Reached(CallPhase.Ringing);
        var call = MakeCall?.Invoke(Ringing, Answered) ?? new SipCall(Name(settings.JarvisSipName)!, password, Name(settings.UserSipName)!) { OnRinging = Ringing, OnAnswered = Answered };
        try
        {
            // Made before it rings, so nobody listens to silence; for a talk it wakes the voice up.
            float[]? speech = null;
            string? failure = null;
            try { speech = await speak(talks ? reason! : words).WaitAsync(VoiceWait, mine.Token); }
            catch (OperationCanceledException) when (mine.IsCancellationRequested) { return result = CallResult.Cancelled; }
            catch (Exception e) { failure = e.GetType().Name; } // Whoever wanted to call can still send a notification.
            if (failure is not null) (Detail, result) = ("voice " + failure, CallResult.Silent);
            else if (speech is null) { Detail = "no voice"; result = CallResult.Silent; }
            else
            {
                line = talks ? new() : CallLine.Saying(speech);
                var run = Task.Run(() => call.RunAsync(line, mine.Token));
                running = run;
                result = await run;
                (Detail, HeardPhone) = (call.Detail, call.HeardPhone);
            }
        }
        finally
        {
            (calling, running, Last) = (null, null, result);
            Log?.Invoke($"call out: {result}, {Detail}");
            if (talking) OnTalkEnded?.Invoke();
            mine.Dispose();
            Set(CallPhase.Idle);
        }
        return result;
    }

    // ---- The user rings him

    /// <summary>For tests.</summary>
    internal Func<SipListener, SipListener>? MakeListener { get; init; }
    internal TimeSpan ListenAfter { get; init; } = TimeSpan.FromSeconds(2);
    internal TimeSpan RingBackAfter { get; init; } = TimeSpan.FromSeconds(2);
    private CancellationTokenSource? listening;
    private Task listener = Task.CompletedTask;
    private (string From, string To)? listensFor;

    public CallReception Reception { get; private set; }

    /// <summary>Signs his account in or out, as the settings now say. After every change of them.</summary>
    public void Listen()
    {
        (string, string)? wanted = !disposed && settings.ReceiveCalls && settings.TalkInCalls && IsReady ? (Name(settings.JarvisSipName)!, Name(settings.UserSipName)!) : null;
        // Without a password nothing is wanted any more, but the old one may still be signed in.
        if (wanted == listensFor && (wanted is not null || listening is null)) return;
        listensFor = wanted;
        listening?.Cancel();
        listening = null;
        if (wanted is not var (jarvis, user) || Password is not { Length: > 0 } password) { Receive(CallReception.Off); return; }
        var mine = listening = new();
        CancellationTokenSource? talk = null;
        CallLine? onLine = null;
        void OnUi(Action what) => ui.Post(_ => what(), null);
        void Over() { if (talk is not null && calling == talk) { calling = null; talk = null; onLine = null; Set(CallPhase.Idle); } }
        var made = new SipListener(jarvis, password, user)
        {
            Log = text => Log?.Invoke(text),
            OnState = (state, detail) => OnUi(() => { if (listening != mine) return; Log?.Invoke($"calls in: {state} {detail}".TrimEnd()); Receive(state); }),
            OnCall = gone =>
            {
                var answer = new TaskCompletionSource<(CallLine?, CancellationToken, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
                OnUi(async () =>
                {
                    if (calling is not null) { answer.SetResult((null, default, "486 Busy Here")); return; }
                    if (listening != mine || !CanTalk() || OnTalk is null) { Log?.Invoke("call in: refused, can't talk now"); answer.SetResult((null, default, "480 Temporarily Unavailable")); return; }
                    var now = calling = talk = new();
                    (Last, Detail, HeardPhone) = (null, "", false);
                    Set(CallPhase.Dialing);
                    // While it rings the voice wakes up, so nobody listens to silence.
                    bool speaks;
                    try { speaks = await speak("Good day, sir.").WaitAsync(TimeSpan.FromSeconds(15), gone) is not null; }
                    catch (Exception e) { Log?.Invoke("call in: voice " + e.GetType().Name); speaks = false; }
                    if (!speaks || gone.IsCancellationRequested) { Over(); answer.SetResult((null, default, "480 Temporarily Unavailable")); return; }
                    answer.SetResult((onLine = new(), now.Token, ""));
                });
                return answer.Task;
            },
            OnAnswered = line => OnUi(() => { if (talk is null || calling != talk || onLine != line) return; Set(CallPhase.Answered); OnTalk!(line, ""); }),
            OnEnded = (answered, heard) => OnUi(() =>
            {
                if (talk is null || calling != talk) return;
                (Last, Detail, HeardPhone) = (answered ? CallResult.Answered : CallResult.Cancelled, $"sound from the phone: {heard}", heard > 0);
                Log?.Invoke($"call in: {Last}, {Detail}");
                if (Phase == CallPhase.Answered) OnTalkEnded?.Invoke();
                Over();
            }),
            OnRingBack = () => OnUi(async () =>
            {
                Log?.Invoke("call in: no encryption both know, ringing back");
                try { await Task.Delay(RingBackAfter, mine.Token); } catch (OperationCanceledException) { return; }
                await CallAsync(AlertCenter.Asked("You rang me.").Words, "You rang me.");
            }),
        };
        if (MakeListener is not null) made = MakeListener(made);
        // A name still being typed isn't tried, and the one before has gone first.
        var before = listener;
        listener = Task.Run(async () =>
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await Task.Delay(ListenAfter, mine.Token).ConfigureAwait(false);
            await made.RunAsync(mine.Token).ConfigureAwait(false);
        });
        Receive(CallReception.Connecting);
    }
    private void Receive(CallReception state) { if (Reception == state) return; Reception = state; Changed?.Invoke(); }

    public void HangUp() => calling?.Cancel();
    private void Set(CallPhase phase) { Phase = phase; Changed?.Invoke(); }

    /// <summary>The phone mustn't go on ringing after the program has gone.</summary>
    public void Dispose()
    {
        disposed = true;
        calling?.Cancel();
        listening?.Cancel();
        try { Task.WaitAll([running ?? Task.CompletedTask, listener], TimeSpan.FromSeconds(3)); } catch (AggregateException) { }
    }
}
