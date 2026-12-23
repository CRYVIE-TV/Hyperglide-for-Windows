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

internal sealed class FakeMicrophone : IMicrophoneCheck
{
    public List<AudioInputDevice> All = [new("1", "Headset (Jabra Evolve2 65)", true), new("2", "Microphone Array (Realtek Audio)", false)];
    public Func<Action<float>, CancellationToken, Task<string?>> Run = (level, _) => { level(0.4f); return Task.FromResult<string?>("nowa karta"); };
    public IReadOnlyList<AudioInputDevice> Devices() => All;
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
        Services = new(Settings, Vault, Models, Shortcuts, VoiceModels, Microphone, Permissions, Login) { TestObs = (_, _, _) => Task.FromResult<string?>(null), OpenLink = Links.Add, ShowOnboarding = () => { }, Jarvis = Jarvis, TestJarvis = () => Jarvis.Tests++ };
    }
    public void SetCodex(CodexAccountStatus? status, ulong revision = 1) { Codex = new(status, revision, CodexAccountContinuity.First); Access.NotifyAccountChanged(); }
    public void Use(string model) { Settings.Model = model; Settings.AiActivationState = AIActivationState.Activated; Settings.SavedProviders = [.. Settings.SavedProviders, Settings.ProviderId()]; }
}
