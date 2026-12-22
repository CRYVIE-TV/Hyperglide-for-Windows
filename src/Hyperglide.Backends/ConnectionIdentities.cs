using System.Text.Json;
using System.Text.Json.Serialization;
namespace Hyperglide.Backends;

/// <summary>The one server a saved API key may be sent to. Stored next to the key in the same credential, and never
/// contains a path, a query or credentials.</summary>
public sealed record KeyBinding
{
    [JsonPropertyName("host")] public string Host { get; }
    [JsonPropertyName("port")] public int Port { get; }
    [JsonPropertyName("provider")] public string Provider { get; }
    [JsonPropertyName("scheme")] public string Scheme { get; }

    [JsonConstructor]
    private KeyBinding(string host, int port, string provider, string scheme) => (Host, Port, Provider, Scheme) = (host, port, provider, scheme);

    /// <summary>Null when url isn't an http(s) address with a host. Host is lower case, without a trailing dot or IPv6
    /// brackets; a default port spelled out and one left out are the same.</summary>
    public static KeyBinding? Create(string provider, Uri url)
    {
        if (provider.Length == 0 || !url.IsAbsoluteUri || url.Scheme is not ("http" or "https")) return null;
        var host = HTTPModelConfig.NormalizedHost(url).Trim('[', ']');
        return host.Length == 0 ? null : new(host, url.Port, provider, url.Scheme);
    }

    /// <summary>Reads what Encoded wrote; null for anything else.</summary>
    public static KeyBinding? Decode(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<KeyBinding>(text) is { Provider.Length: > 0, Host.Length: > 0, Scheme: "http" or "https", Port: > 0 and < 65536 } b ? b : null;
        }
        catch (JsonException) { return null; }
    }
    [JsonIgnore] public string Encoded => JsonSerializer.Serialize(this);

    /// <summary>As shown to the user: "https://api.example.com", "http://192.168.1.4:8000".</summary>
    [JsonIgnore] public string Address => $"{Scheme}://{(Host.Contains(':') ? $"[{Host}]" : Host)}{(Port == (Scheme == "https" ? 443 : 80) ? "" : $":{Port}")}";
}

public static class ConnectionIdentities
{
    /// <summary>What a conversation is held with; the destination is redacted here.</summary>
    public static ConnectionIdentity Create(string provider, Uri? destination = null, ulong credentialRevision = 0, ulong accountRevision = 0) =>
        new(provider, destination is null ? "" : HTTPModelConfig.RedactedURLString(destination), credentialRevision, accountRevision);

    /// <summary>What the user is told when a task ends because its connection changed.</summary>
    public static string ChangedMessage => L10n.Tr("agent.error.connection_changed");
}

/// <summary>The Codex account one conversation belongs to, as a CodexAccountTracker revision. Fixed when the
/// conversation is launched, so what the user sends next goes to the account known at that moment or nowhere.</summary>
internal sealed class CodexConversationAccount
{
    private enum OwnerKind
    {
        /// <summary>No account had been read when the conversation was launched, and no answer came since.</summary>
        Undetermined,
        Revision,
        /// <summary>Codex doesn't say enough to tell accounts apart: one request, then nothing may be added to it.</summary>
        Unidentified,
        Refused,
    }

    /// <summary>Changed, or send it if Codex still has Expected (null: nothing to compare with).</summary>
    public readonly record struct Continuation(bool Changed, ulong? Expected);

    private readonly Lock gate = new();
    private OwnerKind owner;
    private ulong revision;

    public CodexConversationAccount(CodexAccountSnapshot? launchedWith = null)
    {
        revision = launchedWith?.AccountRevision ?? 0;
        owner = revision == 0 ? OwnerKind.Undetermined : OwnerKind.Revision;
    }

    /// <summary>Refuses everything: the account changed, and the user hasn't started anything new since.</summary>
    public static CodexConversationAccount Refusing() => new() { owner = OwnerKind.Refused };

    /// <summary>What the next request has to find, given the last account read.</summary>
    public Continuation Continue(CodexAccountSnapshot current)
    {
        lock (gate)
        {
            if (owner == OwnerKind.Undetermined && current.AccountRevision == 0) return new(false, null);
            bool known = owner == OwnerKind.Undetermined ? current.AccountRevision == 1 // The only account there has been.
                : owner == OwnerKind.Revision && revision == current.AccountRevision;
            if (!known) return new(true, null);
            // The next read counts as another account even if it isn't: there is nothing to insist on.
            if (current.Continuity == CodexAccountContinuity.Uncertain) { owner = OwnerKind.Unidentified; return new(false, null); }
            (owner, revision) = (OwnerKind.Revision, current.AccountRevision);
            return new(false, revision);
        }
    }

    /// <summary>Whether an account read since the last request shows that the conversation was held with another one.
    /// Not for an unidentified account: every read of it looks like a change.</summary>
    public bool HasChanged(CodexAccountSnapshot current)
    {
        lock (gate) return owner switch
        {
            OwnerKind.Undetermined => current.AccountRevision > 1,
            OwnerKind.Revision => revision != current.AccountRevision,
            _ => false,
        };
    }

    /// <summary>What a conversation launched without a known account goes on with once a turn ended without any answer.</summary>
    public static CodexConversationAccount AfterUnansweredTurn(CodexAccountSnapshot current) =>
        current.Continuity == CodexAccountContinuity.Uncertain ? new() { owner = OwnerKind.Unidentified } : new();

    public bool MayHaveChanged(CodexAccountSnapshot current) => IsUnidentified || HasChanged(current);

    /// <summary>Codex answered, so it had read the account. current was taken after that: the first revision ever is the
    /// one that answered; anything later can't be told apart.</summary>
    public void NoteAnswer(CodexAccountSnapshot current)
    {
        lock (gate)
        {
            if (owner != OwnerKind.Undetermined) return;
            bool first = current.AccountRevision == 1 && current.Continuity != CodexAccountContinuity.Uncertain;
            (owner, revision) = (first ? OwnerKind.Revision : OwnerKind.Unidentified, 1);
        }
    }

    public bool IsUndetermined { get { lock (gate) return owner == OwnerKind.Undetermined; } }
    public bool IsUnidentified { get { lock (gate) return owner == OwnerKind.Unidentified; } }
}
