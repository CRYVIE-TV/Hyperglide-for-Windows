using System.Text.Json.Nodes;
namespace Hyperglide.Backends;

/// <summary>Where secrets are kept. The app's ISecretStore has the same three methods (see DelegateKeyVault). Null: there is no
/// such secret; an exception: Windows refused, which says nothing about whether there is one.</summary>
public interface IKeyVault
{
    string? Read(string name);
    void Write(string name, string value);
    void Delete(string name);
}

/// <summary>new DelegateKeyVault(store.Read, store.Write, store.Delete)</summary>
public sealed class DelegateKeyVault(Func<string, string?> read, Action<string, string> write, Action<string> delete) : IKeyVault
{
    public string? Read(string name) => read(name);
    public void Write(string name, string value) => write(name, value);
    public void Delete(string name) => delete(name);
}

public enum APIKeyStatusKind
{
    Absent,
    /// <summary>Saved, and allowed for the address asked about.</summary>
    Present,
    /// <summary>From GLIDE_&lt;PRESET&gt;_API_KEY (debug builds only).</summary>
    Environment,
    /// <summary>Windows Credential Manager refused. Says nothing about whether there is a key.</summary>
    Unreadable,
    /// <summary>Saved for another address, or for one that isn't known. It isn't sent until the user enters a new key, removes
    /// it or allows the new address.</summary>
    OtherAddress,
}

/// <summary>What is known about a provider's key for one address, without the key itself. Safe to show and to log.</summary>
public sealed record APIKeyStatus
{
    public APIKeyStatusKind Kind { get; }
    private readonly KeyBinding? savedFor;
    internal APIKeyStatus(APIKeyStatusKind kind, KeyBinding? savedFor = null) => (Kind, this.savedFor) = (kind, savedFor);

    public bool IsAbsent() => Kind == APIKeyStatusKind.Absent;
    public bool IsPresent() => Kind == APIKeyStatusKind.Present;
    public bool IsEnvironment() => Kind == APIKeyStatusKind.Environment;
    public bool IsUnreadable() => Kind == APIKeyStatusKind.Unreadable;
    public bool IsOtherAddress() => Kind == APIKeyStatusKind.OtherAddress;
    /// <summary>A request to the address asked about can have the key.</summary>
    public bool IsUsable() => IsPresent() || IsEnvironment();
    /// <summary>A key is there but must not be used, so nothing may be sent: not even without it, to a server that takes requests
    /// without a key.</summary>
    public bool BlocksRequests() => IsUnreadable() || IsOtherAddress();
    /// <summary>For OtherAddress: the address it was saved for; null when that isn't known.</summary>
    public KeyBinding? SavedFor() => savedFor;
    /// <summary>Why a request can't have the key, or null.</summary>
    public string? AccessProblem(string provider) => BlocksRequests() ? new APIKeyAccessException(this, provider).Message : null;
}

public static class KeyStates
{
    public static readonly APIKeyStatus Absent = new(APIKeyStatusKind.Absent), Present = new(APIKeyStatusKind.Present),
        Environment = new(APIKeyStatusKind.Environment), Unreadable = new(APIKeyStatusKind.Unreadable);
    public static APIKeyStatus OtherAddress(KeyBinding? savedFor) => new(APIKeyStatusKind.OtherAddress, savedFor);
    public static APIKeyAccessException OtherAddressError(string provider) => new(OtherAddress(null), provider);

    /// <summary>The variable that overrides a provider's key: GLIDE_&lt;PRESET ID&gt;_API_KEY, "-" turned into "_".</summary>
    public static string EnvironmentVariable(string presetId) => $"GLIDE_{presetId.ToUpperInvariant().Replace('-', '_')}_API_KEY";
}

/// <summary>Why a request can't have its key.</summary>
public sealed class APIKeyAccessException(APIKeyStatus status, string provider) : UserFacingException
{
    public APIKeyStatusKind Kind => status.Kind;
    public override string Message => L10n.Format(status.IsUnreadable() ? "provider.key.error.unreadable" : "provider.key.error.other_address", provider);
}

/// <summary>The outcome of saving, removing or re-addressing a key.</summary>
public enum APIKeyChange
{
    Done,
    /// <summary>A running task uses this connection.</summary>
    InUse,
    /// <summary>There is no valid address to save the key for.</summary>
    NoAddress,
    /// <summary>The saved key isn't the one the user was asked about any more.</summary>
    ChangedMeanwhile,
    /// <summary>Windows Credential Manager refused.</summary>
    KeychainRefused,
}

/// <summary>API keys, one per ModelPreset id, kept in Windows Credential Manager and in memory after the first read so turns never
/// wait. Values are never logged. Every key belongs to one address (KeyBinding), stored in the same credential: every read
/// names the address the key is for, and a key saved for another one is never handed out. UI thread only.</summary>
public sealed class APIKeyStore
{
    /// <summary>Whether GLIDE_&lt;PRESET&gt;_API_KEY replaces the saved key: a release build ignores it, so an inherited value can never
    /// quietly send real tasks to someone else's account.</summary>
#if DEBUG
    public const bool AllowsEnvironmentOverride = true;
#else
    public const bool AllowsEnvironmentOverride = false;
#endif
    private static readonly TimeSpan ReadRetryInterval = TimeSpan.FromSeconds(5);

    /// <summary>Saved: the key with its address (null: unknown). Null as a whole: there is none.</summary>
    private sealed record Stored(string Key, KeyBinding? Binding)
    {
        public override string ToString() => "Stored key";
    }

    private readonly IKeyVault vault;
    private readonly Func<string, string?> environment;
    private readonly bool allowsEnvironment;
    private readonly Func<TimeSpan> clock;
    private readonly UiContext ui = new();
    /// <summary>What was read successfully. A failed read is never cached.</summary>
    private readonly Dictionary<string, Stored?> cache = [];
    private readonly Dictionary<string, TimeSpan> failures = [];
    private readonly Dictionary<string, ulong> credentialRevisions = [];
    private readonly Dictionary<string, KeyBinding?> startupBindings = [];

    public APIKeyStore(IKeyVault vault) : this(vault, AllowsEnvironmentOverride, Environment.GetEnvironmentVariable, () => Clock.Now) { }
    internal APIKeyStore(IKeyVault vault, bool allowsEnvironment, Func<string, string?> environment, Func<TimeSpan> clock) =>
        (this.vault, this.allowsEnvironment, this.environment, this.clock) = (vault, allowsEnvironment, environment, clock);

    /// <summary>After every change, and when Windows starts or stops refusing (then later, never from inside a query).</summary>
    public event Action? Changed;
    public int Revision { get; private set; }
    /// <summary>Whether a running task uses the provider's connection: its key can't change until the task ends.</summary>
    public Func<string, bool> IsInUse { get; set; } = _ => false;
    /// <summary>False only in debug modes that must not touch saved credentials.</summary>
    public bool UsesVault { get; set; } = true;

    internal static string SecretName(string presetId) => "api-key/" + presetId;
    private void Announce() { Revision++; Changed?.Invoke(); }

    // ---- Environment

    /// <summary>The environment override; null in a release build. Never written anywhere.</summary>
    public string? EnvironmentKey(string presetId) =>
        allowsEnvironment && environment(KeyStates.EnvironmentVariable(presetId))?.Trim() is { Length: > 0 } key ? key : null;

    /// <summary>Only for where requests went when the app started: an address entered since then gets no key from the environment.</summary>
    private string? EnvironmentKey(string presetId, Uri? address)
    {
        if (address is null || EnvironmentKey(presetId) is not { } key) return null;
        var allowed = startupBindings.GetValueOrDefault(presetId) ?? (ModelPreset.Preset(presetId) is { } p ? KeyBinding.Create(presetId, p.BaseURL) : null);
        return allowed is not null && KeyBinding.Create(presetId, address) == allowed ? key : null;
    }

    /// <summary>Call at launch, before anything can be edited. Providers left out have their preset's own address.</summary>
    public void RecordStartupAddresses(IEnumerable<KeyValuePair<string, Uri>> addresses)
    {
        if (!allowsEnvironment || startupBindings.Count > 0) return;
        foreach (var (id, url) in addresses) startupBindings[id] = KeyBinding.Create(id, url);
    }

    // ---- Reading

    /// <summary>The key for a request to address, "" when there is none. Throws APIKeyAccessException when there is one that can't be
    /// used: the request must not go out at all.</summary>
    public string RequestKey(string presetId, Uri address, string provider) => RequestKey(presetId, address, provider, null);

    /// <summary>For a test or a list from a draft in which the user allowed the key saved for consentedFrom (null: an unknown address)
    /// at address, before anything is written. Only that pair: a key saved for any other address by now throws.</summary>
    public string RequestKey(string presetId, Uri address, KeyBinding? consentedFrom, string provider) =>
        RequestKey(presetId, address, provider, s => s.Binding == consentedFrom && KeyBinding.Create(presetId, address) is not null);

    private string RequestKey(string presetId, Uri address, string provider, Func<Stored, bool>? consents)
    {
        if (EnvironmentKey(presetId, address) is { } fromEnvironment) return fromEnvironment;
        if (!UsesVault) return "";
        if (!TryRead(presetId, out var stored)) throw new APIKeyAccessException(KeyStates.Unreadable, provider);
        if (stored is null) return "";
        return Allows(stored, presetId, address) || consents?.Invoke(stored) == true ? stored.Key : throw KeyStates.OtherAddressError(provider);
    }

    public APIKeyStatus Status(string presetId, Uri? address)
    {
        if (EnvironmentKey(presetId, address) is not null) return KeyStates.Environment;
        if (!UsesVault) return KeyStates.Absent;
        if (!TryRead(presetId, out var stored)) return KeyStates.Unreadable;
        return stored is null ? KeyStates.Absent : address is not null && Allows(stored, presetId, address) ? KeyStates.Present : KeyStates.OtherAddress(stored.Binding);
    }
    public bool HasKey(string presetId, Uri? address) => Status(presetId, address).IsUsable();

    /// <summary>Asks Windows again at once: the user pressed Try again. Anything but the same key for the same address, a refusal
    /// included, is another connection than conversations were held with.</summary>
    public APIKeyStatus Retry(string presetId, Uri? address = null)
    {
        if (!UsesVault) return Status(presetId, address);
        bool known = cache.TryGetValue(presetId, out var before);
        cache.Remove(presetId);
        bool failedBefore = failures.Remove(presetId);
        bool read = TryRead(presetId, out var after);
        bool replaced = known && (!read || before != after);
        if (replaced) Replaced(presetId);
        if (replaced || failedBefore) Announce();
        return Status(presetId, address);
    }

    /// <summary>Goes up whenever the provider's key changes. Says nothing about the key.</summary>
    public ulong CredentialRevision(string presetId) => credentialRevisions.GetValueOrDefault(presetId);
    private void Replaced(string presetId) => credentialRevisions[presetId] = CredentialRevision(presetId) + 1;

    private bool TryRead(string presetId, out Stored? stored)
    {
        if (cache.TryGetValue(presetId, out stored)) return true;
        if (failures.TryGetValue(presetId, out var failed) && clock() - failed < ReadRetryInterval) return false;
        try { cache[presetId] = stored = Parse(presetId, vault.Read(SecretName(presetId))); }
        catch (Exception e)
        {
            BackendLog.Info("Reading a saved key failed: " + e.GetType().Name);
            NoteFailure(presetId, true);
            return false;
        }
        NoteFailure(presetId, false);
        return true;
    }

    private void NoteFailure(string presetId, bool failed)
    {
        bool changed = failures.ContainsKey(presetId) != failed;
        if (failed) failures[presetId] = clock(); else failures.Remove(presetId);
        if (changed) ui.Post(Announce);
    }

    private static bool Allows(Stored stored, string presetId, Uri address) => stored.Binding is { } owner && owner == KeyBinding.Create(presetId, address);

    // ---- Changing

    /// <summary>Saves the key with its address in one credential.</summary>
    public APIKeyChange Save(string value, string presetId, Uri? address)
    {
        if (value.Trim() is not { Length: > 0 } key || address is null || KeyBinding.Create(presetId, address) is not { } binding) return APIKeyChange.NoAddress;
        return Change(presetId, () => vault.Write(SecretName(presetId), Serialize(new(key, binding))));
    }

    /// <summary>Removes the key together with its address.</summary>
    public APIKeyChange Remove(string presetId) => Change(presetId, () => vault.Delete(SecretName(presetId)));

    /// <summary>The user agreed that the key saved for insteadOf (null: an unknown address) is sent to address from now on. Covers
    /// exactly that pair: anything else saved by now refuses.</summary>
    public APIKeyChange Allow(Uri address, string presetId, KeyBinding? insteadOf)
    {
        if (KeyBinding.Create(presetId, address) is not { } binding) return APIKeyChange.NoAddress;
        if (!UsesVault) return APIKeyChange.KeychainRefused;
        if (IsInUse(presetId)) return APIKeyChange.InUse;
        Stored? now;
        try { now = Parse(presetId, vault.Read(SecretName(presetId))); } // Afresh: it may have been replaced outside the app.
        catch (Exception) { return APIKeyChange.KeychainRefused; }
        if (now is null || now.Binding != insteadOf)
        {
            cache.Remove(presetId);
            failures.Remove(presetId);
            Replaced(presetId);
            Announce();
            return APIKeyChange.ChangedMeanwhile;
        }
        return Change(presetId, () => vault.Write(SecretName(presetId), Serialize(now with { Binding = binding })));
    }

    private APIKeyChange Change(string presetId, Action write)
    {
        if (!UsesVault) return APIKeyChange.KeychainRefused;
        if (IsInUse(presetId)) return APIKeyChange.InUse;
        bool ok = true;
        try { write(); }
        catch (Exception e) { ok = false; BackendLog.Info("Changing a saved key failed: " + e.GetType().Name); }
        // Whatever happened, Windows knows: the next use reads the pair it holds.
        cache.Remove(presetId);
        failures.Remove(presetId);
        if (ok) Replaced(presetId);
        Announce();
        return ok ? APIKeyChange.Done : APIKeyChange.KeychainRefused;
    }

    // ---- The credential: {"key": …, "address": KeyBinding}

    private static string Serialize(Stored s) => new JsonObject { ["key"] = s.Key, ["address"] = JsonNode.Parse(s.Binding!.Encoded) }.ToJsonString();

    /// <summary>Anything else than Serialize wrote is a key for an unknown address.</summary>
    private static Stored? Parse(string presetId, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (Json.ParseObject(text) is not { } o || o.Get("key").Text() is not { } key) return new(text.Trim(), null);
        if (key.Length == 0) return null;
        return new(key, o.Get("address") is { } a && KeyBinding.Decode(a.GetRawText()) is { } b && b.Provider == presetId ? b : null);
    }
}
