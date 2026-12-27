using Hyperglide.Backends;
namespace Hyperglide.Settings.Testing;

/// <summary>Services in memory: nothing here reads the user's settings, credentials, devices or programs.</summary>
internal sealed class FakeVault : IKeyVault, ISecretStore
{
    public readonly Dictionary<string, string> Values = [];
    public bool Refuses;
    public int Reads, Writes;
    private void Check() { if (Refuses) throw new InvalidOperationException("refused"); }
    public string? Read(string name) { Reads++; Check(); return Values.GetValueOrDefault(name); }
    public void Write(string name, string value) { Writes++; Check(); Values[name] = value; }
    public void Delete(string name) { Writes++; Check(); Values.Remove(name); }
}

internal sealed class FakeHotKeys : IGlobalHotKeys
{
    public readonly Dictionary<ShortcutRole, HotKeyCombo> Held = [];
    public readonly Dictionary<ShortcutRole, Action> Down = [];
    public readonly HashSet<HotKeyCombo> Taken = [];
    public readonly List<string> Calls = [];
    public bool Suspended { get; set; }
    public string? Set(ShortcutRole role, HotKeyCombo? combo, Action onDown, Action onUp)
    {
        Calls.Add($"{role}={combo?.StorageString}");
        if (combo is null) { Held.Remove(role); return null; }
        if (Taken.Contains(combo)) return "taken";
        (Held[role], Down[role]) = (combo, onDown);
        return null;
    }
    public void Dispose() { }
}

internal sealed class FakeVoiceModels : IVoiceModelStore
{
    public readonly Dictionary<VoiceAccuracy, VoiceModelState> States = [];
    public int Prepared;
    public event Action? Changed;
    public void Put(VoiceAccuracy m, VoiceModelState s) { States[m] = s; Changed?.Invoke(); }
    public VoiceModelState State(VoiceAccuracy m) => States.GetValueOrDefault(m) ?? new(VoiceModelPhase.NotInstalled);
    public string SizeText(VoiceAccuracy m) => m == VoiceAccuracy.ParakeetV3 ? "490 MB" : "570 MB";
    public Task DownloadAsync(VoiceAccuracy m) { Put(m, new(VoiceModelPhase.Downloading, 0.42)); return Task.CompletedTask; }
    public void CancelDownload(VoiceAccuracy m) => Put(m, new(VoiceModelPhase.NotInstalled));
    public void Delete(VoiceAccuracy m) => Put(m, new(VoiceModelPhase.NotInstalled));
    public void Prepare() => Prepared++;
}

internal sealed class FakeJarvis : IJarvisVoice
{
    public int Tests;
    public bool Waits;
    public event Action? Changed;
    public VoiceModelState State { get; private set; } = new(VoiceModelPhase.NotInstalled);
    public string SizeText => "350 MB";
    public void Put(VoiceModelState s) { State = s; Changed?.Invoke(); }
    public Task DownloadAsync() { Put(Waits ? new(VoiceModelPhase.Downloading, 0.42) : new(VoiceModelPhase.Ready)); return Task.CompletedTask; }
    public void CancelDownload() => Put(new(VoiceModelPhase.NotInstalled));
    public void Delete() => Put(new(VoiceModelPhase.NotInstalled));
}

internal sealed class FakeOwner : IOwnerVoice
{
    public event Action? Changed;
    public VoiceModelState State { get; private set; } = new(VoiceModelPhase.NotInstalled);
    public string SizeText => "28 MB";
    public bool HasSample { get; set; }
    public TaskCompletionSource<VoiceSampleResult> Recording = new();
    public void Put(VoiceModelState s) { State = s; Changed?.Invoke(); }
    public Task DownloadAsync() { Put(new(VoiceModelPhase.Ready)); return Task.CompletedTask; }
    public void CancelDownload() { }
    public async Task<VoiceSampleResult> RecordAsync(TimeSpan duration, Action<float> onLevel, CancellationToken cancel)
    {
        onLevel(0.4f);
        var result = await Recording.Task.WaitAsync(cancel);
        if (result == VoiceSampleResult.Saved) HasSample = true;
        return result;
    }
    public void Forget() { HasSample = false; Put(new(VoiceModelPhase.NotInstalled)); }
}

internal sealed class FakeMicrophone : IMicrophoneCheck
{
    public List<AudioInputDevice> All = [new("1", "Headset (Jabra Evolve2 65)", true), new("2", "Microphone Array (Realtek Audio)", false)];
    public Func<Action<float>, CancellationToken, Task<string?>> Run = (level, _) => { level(0.4f); return Task.FromResult<string?>("nowa karta"); };
    public IReadOnlyList<AudioInputDevice> Devices() => All;
    public Action? Changed;
    public IDisposable? Watch(Action changed) { Changed = changed; return new Ending(() => Changed = null); }
    private sealed class Ending(Action end) : IDisposable { public void Dispose() => end(); }
    public Task<string?> RunAsync(TimeSpan duration, Action<float> onLevel, CancellationToken cancel) => Run(onLevel, cancel);
}

internal sealed class FakePermissions : IPermissionsProviding
{
    public PermissionState Microphone = PermissionState.Granted, Elevated = PermissionState.Denied;
    public int Opened;
    public PermissionState State(PermissionKind kind) => kind == PermissionKind.Microphone ? Microphone : Elevated;
    public void OpenSystemSettings(PermissionKind kind) => Opened++;
    public bool RestartElevated() => false;
}
internal sealed class FakeLogin : ILoginItem { public bool IsEnabled { get; set; } }

/// <summary>One set of everything, with the programs and servers answering as told.</summary>
internal sealed class Bench
{
    public readonly AppSettings Settings = new();
    public readonly FakeVault Vault = new();
    public readonly FakeHotKeys HotKeys = new();
    public readonly FakeVoiceModels VoiceModels = new();
    public readonly FakeJarvis Jarvis = new();
    public readonly FakeOwner Owner = new();
    public readonly FakePhone Phone = new();
    public readonly FakeCalls Calls = new();
    public readonly FakeMail Mail = new();
    public readonly FakeNotices Notices = new();
    public readonly FakeMicrophone Microphone = new();
    public readonly FakePermissions Permissions = new();
    public readonly FakeLogin Login = new();
    public readonly List<string> Links = [];

    public CodexAccountSnapshot Codex = new();
    public OpenCodeMark OpenCode = new("a");
    public HashSet<string> Installed = [];
    public Func<string, CancellationToken, Task<ClaudeStatus>> Claude = (_, _) => Task.FromResult(new ClaudeStatus { CliPath = @"C:\Users\anna\.local\bin\claude.exe", Version = "2.1.40", LoggedIn = true, AuthMethod = "claude.ai" });
    public Func<bool, CancellationToken, Task<CodexAccountStatus>>? CodexCheck;
    public Func<CodexAccountStatus?, Func<bool>, Action, CancellationToken, Task<CodexLoginOutcome>> SignIn = (_, _, _, _) => Task.FromResult(new CodexLoginOutcome(CodexAccountStatus.ChatGPT, null));
    public Func<HTTPModelConfig, CancellationToken, Task<IReadOnlyList<string>>> List = (_, _) => Task.FromResult<IReadOnlyList<string>>(["qwen3-vl:8b", "gemma3:12b"]);
    public Func<HTTPModelConfig, CancellationToken, Task<ModelConnectionTest>> Test = (_, _) => Task.FromResult(new ModelConnectionTest(true, 310, 640, "OK"));
    public readonly List<HTTPModelConfig> Listed = [], Tested = [];
    public int ClaudeChecks, CodexChecks;

    public readonly BackendAccess Access;
    public readonly APIKeyStore Keys;
    public readonly AiModels Models;
    public readonly ShortcutCenter Shortcuts;
    public readonly SettingsServices Services;

    public Bench()
    {
        Access = new()
        {
            ClaudeStatus = (p, c) => { ClaudeChecks++; return Claude(p, c); },
            CodexCheck = (renew, c) => { CodexChecks++; return CodexCheck?.Invoke(renew, c) ?? Task.FromResult(Codex.Status ?? CodexAccountStatus.Unavailable); },
            CodexSignIn = (r, u, o, c) => SignIn(r, u, o, c), CodexAccount = () => Codex, OpenCodeSignIn = () => OpenCode,
            ListModels = (config, _, c) => { Listed.Add(config); return List(config, c); }, Test = (config, c) => { Tested.Add(config); return Test(config, c); }, CliInstalled = id => Installed.Contains(id),
        };
        Keys = new(Vault);
        Models = new(Settings, Keys, Access);
        Shortcuts = new(Settings, HotKeys);
        Services = new(Settings, Vault, Models, Shortcuts, VoiceModels, Microphone, Permissions, Login) { TestObs = (_, _, _) => Task.FromResult<string?>(null), OpenLink = Links.Add, ShowOnboarding = () => { }, Phone = Phone, Calls = Calls, Mail = Mail, Notices = Notices, Owner = Owner, Jarvis = Jarvis, TestJarvis = () => Jarvis.Tests++ };
    }
    public void SetCodex(CodexAccountStatus? status, ulong revision = 1) { Codex = new(status, revision, CodexAccountContinuity.First); Access.NotifyAccountChanged(); }
    public void Use(string model) { Settings.Model = model; Settings.AiActivationState = AIActivationState.Activated; Settings.SavedProviders = [.. Settings.SavedProviders, Settings.ProviderId()]; }
}

public sealed class FakeNotices : INoticeApps
{
    public NoticeAccess Access { get; set; } = NoticeAccess.Allowed;
    public IReadOnlyList<WatchedApp> Known { get; private set; } = [];
    public Task RefreshAsync() { Known = [new("com.squirrel.Discord.Discord", "Discord"), new("wa", "WhatsApp")]; Changed?.Invoke(); return Task.CompletedTask; }
    public event Action? Changed;
}

public sealed class FakePhone : IPhoneCenter
{
    private const string Dot = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
    public byte[] Picture = Convert.FromBase64String(Dot);
    public PhoneStatus Status { get; private set; } = new(PhonePhase.Off);
    public event Action? Changed;
    public int Checks;
    public void Put(PhoneStatus next) { Status = next; Changed?.Invoke(); }
    public Task SetOnAsync(bool on) { Put(new(on ? PhonePhase.SignedOut : PhonePhase.Off)); return Task.CompletedTask; }
    public Task CheckAsync() { Checks++; return Task.CompletedTask; }
    public PhoneInvite? Invite() => new("ABCD-2345", "https://dom.tail1.ts.net", DateTimeOffset.UtcNow.AddMinutes(10), Picture);
    public void Unpair() => Put(Status with { IsPaired = false });
    public void HangUp() => Put(Status with { IsConnected = false });
    public bool CanNotify { get; set; }
    public Task<bool> TestNotificationAsync() => Task.FromResult(true);
}

public sealed class FakeMail : IMailbox
{
    public string Address => MailAccount.Address;
    public MailPhase Phase { get; private set; }
    public string Problem { get; private set; } = "";
    public bool HasClient { get; private set; }
    public (string, string) Client;
    public int Connects;
    public void Put(MailPhase phase, string problem = "") { (Phase, Problem) = (phase, problem); Changed?.Invoke(); }
    public void SaveClient(string id, string secret) { if (id.Length < 4) throw new ArgumentException("client id"); (Client, HasClient) = ((id, secret), true); Changed?.Invoke(); }
    public Task ConnectAsync() { Connects++; Put(MailPhase.Connecting); return Task.CompletedTask; }
    public void CancelConnecting() => Put(MailPhase.Off);
    public Task DisconnectAsync(bool all) { HasClient &= !all; Put(MailPhase.Off); return Task.CompletedTask; }
    public event Action? Changed;
}

public sealed class FakeCalls : IPhoneCalls
{
    public CallPhase Phase { get; private set; }
    public CallResult? Last { get; private set; }
    public string Detail => "488 Not Acceptable Here";
    public bool HeardPhone { get; set; } = true;
    public string Password = "";
    public int Calls;
    public bool HasPassword => Password.Length > 0;
    public bool IsReady => HasPassword;
    public void SavePassword(string password) { Password = password; Changed?.Invoke(); }
    public string Code = "";
    public bool HasCode => Code.Length > 0;
    public void SaveCode(string code) { if (code.Length is > 0 and < 4) throw new ArgumentException("digits"); Code = code; Changed?.Invoke(); }
    public CallReception Reception { get; set; }
    public int Talks;
    public Task<CallResult> TalkAsync() { Talks++; Put(CallPhase.Dialing, null); return Task.FromResult(CallResult.Answered); }
    public Task<CallResult> TryAsync() { Calls++; Put(CallPhase.Dialing, null); return Task.FromResult(CallResult.Answered); }
    public void HangUp() => Put(CallPhase.Idle, CallResult.Cancelled);
    public void Put(CallPhase phase, CallResult? last) { (Phase, Last) = (phase, last); Changed?.Invoke(); }
    public event Action? Changed;
}
