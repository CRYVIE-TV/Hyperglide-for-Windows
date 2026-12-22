namespace Hyperglide.Backends.Tests;

public sealed class APIKeyStoreTests
{
    private sealed class Vault : IKeyVault
    {
        public readonly Dictionary<string, string> Items = [];
        public int Reads, Writes;
        public bool FailsWrites, DeniesReads;
        public string? Read(string name) { Reads++; return DeniesReads ? throw new InvalidOperationException("denied") : Items.GetValueOrDefault(name); }
        public void Write(string name, string value) { Writes++; if (FailsWrites) throw new InvalidOperationException(); Items[name] = value; }
        public void Delete(string name) { if (FailsWrites) throw new InvalidOperationException(); Items.Remove(name); }
    }

    private const string Id = "custom-openai", KeyA = "sk-synthetic-AAAA", KeyB = "sk-synthetic-BBBB";
    private static readonly Uri A = new("https://a.example/v1"), B = new("https://b.example/v1");
    private readonly Vault vault = new();
    private TimeSpan now = TimeSpan.FromHours(1);
    private readonly APIKeyStore keys;
    public APIKeyStoreTests() => keys = Make();

    private APIKeyStore Make(bool allowsEnvironment = false, params string[] variables) => new(vault, allowsEnvironment, v => variables.Contains(v) ? KeyB : null, () => now);
    private static KeyBinding On(Uri u) => KeyBinding.Create(Id, u)!;
    private static string Key(APIKeyStore s, Uri address) => s.RequestKey(Id, address, "Test");
    private static void Refused(APIKeyStore s, Uri address, APIKeyStatusKind why = APIKeyStatusKind.OtherAddress) => Assert.Equal(why, Assert.Throws<APIKeyAccessException>(() => Key(s, address)).Kind);

    [Fact]
    public void AKeyAndItsAddressAreOneCredentialAndOnlyHandedOutForIt()
    {
        Assert.Equal(APIKeyChange.Done, keys.Save($"  {KeyA}\n", Id, A));
        Assert.Equal(1, vault.Writes);
        Assert.Single(vault.Items);
        foreach (var s in new[] { keys, Make() })
        {
            Assert.Equal(KeyA, Key(s, A));
            Assert.Equal(KeyA, Key(s, new("https://A.example:443/other")));
            foreach (var other in new[] { B, new("http://a.example/v1"), new("https://a.example:8443/v1") }) Refused(s, other);
            Assert.Equal(KeyStates.OtherAddress(On(A)), s.Status(Id, B));
            Assert.True(s.Status(Id, B).BlocksRequests());
            Assert.False(s.HasKey(Id, B));
            Assert.True(s.HasKey(Id, A));
            Assert.DoesNotContain(KeyA, s.Status(Id, A).ToString());
        }
    }

    [Fact]
    public void AFailedChangeLeavesTheOldPair()
    {
        keys.Save(KeyA, Id, A);
        vault.FailsWrites = true;
        Assert.Equal(APIKeyChange.KeychainRefused, keys.Save(KeyB, Id, B));
        Assert.Equal(APIKeyChange.KeychainRefused, keys.Allow(B, Id, On(A)));
        Assert.Equal(APIKeyChange.KeychainRefused, keys.Remove(Id));
        foreach (var s in new[] { keys, Make() }) { Assert.Equal(KeyA, Key(s, A)); Refused(s, B); }
    }

    [Fact]
    public void ConsentCoversExactlyOnePair()
    {
        keys.Save(KeyA, Id, A);
        var revision = keys.CredentialRevision(Id);
        Assert.Equal(APIKeyChange.ChangedMeanwhile, keys.Allow(B, Id, On(new("https://c.example"))));
        Assert.Equal(revision + 1, keys.CredentialRevision(Id)); // Another connection than conversations were held with.
        Refused(keys, B);
        Assert.Equal(KeyA, keys.RequestKey(Id, B, On(A), "Test")); // A draft's consent, nothing written.
        Assert.Throws<APIKeyAccessException>(() => keys.RequestKey(Id, B, On(B), "Test"));
        Refused(keys, B);
        Assert.Equal(APIKeyChange.Done, keys.Allow(B, Id, On(A)));
        Assert.Equal(KeyA, Key(keys, B));
        Refused(keys, A);
    }

    [Fact]
    public void AKeyForAnUnknownAddressNeedsConsent()
    {
        foreach (var raw in new[] { KeyA, $$$"""{"key":"{{{KeyA}}}"}""", $$$"""{"key":"{{{KeyA}}}","address":{"host":"x"}}""", $$$"""{"key":"{{{KeyA}}}","address":{"host":"a.example","port":443,"provider":"openai","scheme":"https"}}""" })
        {
            vault.Items[APIKeyStore.SecretName(Id)] = raw;
            var s = Make();
            Assert.Equal(KeyStates.OtherAddress(null), s.Status(Id, A));
            Refused(s, A);
            Assert.Equal(APIKeyChange.Done, s.Allow(A, Id, null));
            Assert.Equal(KeyA, Key(s, A));
        }
    }

    [Fact]
    public void NoAddressNoKeyAndARunningTaskLocksItsOwn()
    {
        Assert.Equal(APIKeyChange.NoAddress, keys.Save(KeyA, Id, null));
        Assert.Equal(APIKeyChange.NoAddress, keys.Save(" ", Id, A));
        Assert.Equal(0, vault.Writes);
        keys.Save(KeyA, Id, A);
        keys.IsInUse = id => id == Id;
        Assert.Equal(APIKeyChange.InUse, keys.Save(KeyB, Id, A));
        Assert.Equal(APIKeyChange.InUse, keys.Remove(Id));
        Assert.Equal(APIKeyChange.InUse, keys.Allow(B, Id, On(A)));
        Assert.Equal(KeyA, Key(Make(), A));
        Assert.Equal(APIKeyChange.Done, keys.Save(KeyB, "openai", ModelPreset.Openai.BaseURL));
    }

    [Fact]
    public void ADeniedReadIsNotAMissingKeyAndTryAgainWorksAtOnce() => Pump.Run(async () =>
    {
        keys.Save(KeyA, Id, A);
        var s = Make();
        int told = 0;
        s.Changed += () => told++;
        vault.DeniesReads = true;
        Refused(s, A, APIKeyStatusKind.Unreadable);
        Assert.Equal(0, told); // Never from inside the query.
        Assert.Equal(KeyStates.Unreadable, s.Status(Id, A));
        await Wait.Until("the news", () => told == 1);
        int reads = vault.Reads;
        Refused(s, A, APIKeyStatusKind.Unreadable);
        Assert.Equal(reads, vault.Reads); // Automatic attempts wait.
        now += TimeSpan.FromSeconds(6);
        Refused(s, A, APIKeyStatusKind.Unreadable);
        Assert.Equal(reads + 1, vault.Reads);
        vault.DeniesReads = false;
        Assert.Equal(KeyStates.Present, s.Retry(Id, A));
        Assert.Equal(KeyA, Key(s, A));
        await Wait.Until("more news", () => told > 1);
    });

    [Fact]
    public void AKeyReplacedOutsideTheAppIsAnotherConnection()
    {
        keys.Save(KeyA, Id, A);
        Assert.Equal(KeyA, Key(keys, A));
        var revision = keys.CredentialRevision(Id);
        keys.Retry(Id, A);
        Assert.Equal(revision, keys.CredentialRevision(Id));
        Make().Save(KeyB, Id, A);
        keys.Retry(Id, A);
        Assert.Equal(revision + 1, keys.CredentialRevision(Id));
        vault.DeniesReads = true;
        Assert.Equal(KeyStates.Unreadable, keys.Retry(Id, A));
        Assert.Equal(revision + 2, keys.CredentialRevision(Id));
    }

    [Fact]
    public void AnEnvironmentKeyOnlyCountsInDebugAndForTheAddressAtLaunch()
    {
        string[] names = ["GLIDE_CUSTOM_OPENAI_API_KEY", "GLIDE_OPENAI_API_KEY"];
        var debug = Make(true, names);
        debug.RecordStartupAddresses([new(Id, A)]);
        debug.RecordStartupAddresses([new(Id, B)]); // Too late to change it.
        Assert.Equal(KeyStates.Environment, debug.Status(Id, A));
        Assert.Equal(KeyB, Key(debug, A));
        Assert.Equal(KeyStates.Absent, debug.Status(Id, B));
        Assert.Equal("", Key(debug, B));
        Assert.Equal(KeyStates.Environment, debug.Status("openai", ModelPreset.Openai.BaseURL));
        var release = Make(false, names);
        release.RecordStartupAddresses([new(Id, A)]);
        Assert.Null(release.EnvironmentKey(Id));
        Assert.Equal(KeyStates.Absent, release.Status(Id, A));
        debug.UsesVault = false;
        keys.Save(KeyA, Id, B);
        Assert.Equal("", Key(debug, B));
    }

    // ---- A running task

    private static readonly ModelPreset Custom = ModelPreset.CustomOpenAI;
    private (string? Id, Uri Url, string Model) selected = (Id, A, "m");
    private HTTPModelConfig? Selection(bool withKey) => ModelPreset.Preset(selected.Id ?? "") is not { } p ? null
        : p.MakeConfig(selected.Model, withKey && p.UsesSavedKey ? keys.RequestKey(p.Id, selected.Url, p.LocalizedTitle) : "", baseURL: selected.Url);
    private HTTPModelConfig? Pinned(APIConnectionPin pin, bool launching, bool busy) => pin.Config(selected.Id, () => Selection(false), () => Selection(true), keys, launching, busy);

    [Fact]
    public void ATaskKeepsItsServerAndKeyWhateverIsPickedMeanwhile()
    {
        keys.Save(KeyA, Id, A);
        var pin = new APIConnectionPin();
        Assert.Equal(A, Pinned(pin, true, true)!.BaseURL);
        selected = (Id, B, "m");
        Assert.Equal((A, KeyA), (Pinned(pin, false, true)!.BaseURL, Pinned(pin, false, true)!.ApiKey));
        selected = ("openai", ModelPreset.Openai.BaseURL, "gpt-x");
        Assert.Equal(A, Pinned(pin, false, true)!.BaseURL);
        selected = (null, A, "");
        Assert.Equal(A, Pinned(pin, false, true)!.BaseURL);
        Assert.Null(Pinned(pin, false, false));
        selected = ("ollama", ModelPreset.Ollama.BaseURL, "qwen"); // Only warmed up: no task falls back to it.
        Pinned(pin, false, false);
        selected = (Id, A, "m");
        Assert.Equal(A, Pinned(pin, false, true)!.BaseURL);
    }

    [Fact]
    public void AReplacedOrRefusedKeyStopsTheTask()
    {
        keys.Save(KeyA, Id, A);
        var pin = new APIConnectionPin();
        Pinned(pin, true, false);
        Make().Save(KeyB, Id, A);
        keys.Retry(Id, A);
        foreach (var pick in new[] { (Id, A, "m"), ("openai", ModelPreset.Openai.BaseURL, "gpt-x") })
        {
            selected = pick;
            Assert.Equal(HTTPModelSessionErrorKind.ConnectionChanged, Assert.Throws<HTTPModelSessionException>(() => Pinned(pin, false, true)).Error.Kind);
        }
        selected = (Id, A, "m");
        Assert.Equal(KeyB, Pinned(pin, true, true)!.ApiKey);
        vault.DeniesReads = true;
        keys.Retry(Id, A);
        Assert.Throws<APIKeyAccessException>(() => Pinned(pin, false, true));
    }
}
