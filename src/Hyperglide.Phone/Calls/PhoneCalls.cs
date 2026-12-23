namespace Hyperglide.Phone;

/// <summary>Calls the user from Jarvis' own Linphone account. One call at a time. UI thread; what happens elsewhere is brought to it.</summary>
public sealed class PhoneCalls(AppSettings settings, ISecretStore secrets, Func<string, Task<float[]?>> speak) : IPhoneCalls, IDisposable
{
    private const string SecretName = "linphone-jarvis", CodeName = "call-code";
    public const string TestWords = "Good day. This is Jarvis. This is only a test call, and everything works. Goodbye.";
    private readonly SynchronizationContext ui = SynchronizationContext.Current ?? new();
    private CancellationTokenSource? calling;
    private Task? running;
    private bool? hasPassword, hasCode;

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
        Changed?.Invoke();
    }
    public bool IsReady => Name(settings.JarvisSipName) is { } from && Name(settings.UserSipName) is { } to && from != to && HasPassword;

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
            if (await speak(talks ? reason! : words) is not { } speech) { Detail = "no voice"; result = CallResult.Silent; }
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
            if (talking) OnTalkEnded?.Invoke();
            mine.Dispose();
            Set(CallPhase.Idle);
        }
        return result;
    }

    public void HangUp() => calling?.Cancel();
    private void Set(CallPhase phase) { Phase = phase; Changed?.Invoke(); }

    /// <summary>The phone mustn't go on ringing after the program has gone.</summary>
    public void Dispose()
    {
        calling?.Cancel();
        try { running?.Wait(TimeSpan.FromSeconds(3)); } catch (AggregateException) { }
    }
}
