namespace Hyperglide;

public enum MailPhase { Off, Connecting, Ready, Expired }

/// <summary>What the user is told is wrong; never contains a token or a key.</summary>
public sealed class MailException(string message) : Exception(message)
{
    /// <summary>The user has to sign in again.</summary>
    public bool IsSignedOut { get; init; }
    /// <summary>No answer came: what was asked for may have happened all the same.</summary>
    public bool IsOffline { get; init; }
}

/// <summary>Jarvis's mailbox, for the settings. UI thread.</summary>
public interface IMailbox
{
    string Address { get; }
    MailPhase Phase { get; }
    /// <summary>Why the last attempt failed; empty when there is nothing to say.</summary>
    string Problem { get; }
    bool HasClient { get; }
    /// <summary>The ID and secret of the user's own client from Google Cloud. ArgumentException when they can't be right.</summary>
    void SaveClient(string id, string secret);
    /// <summary>Signs in with the browser. Never throws; Phase and Problem tell.</summary>
    Task ConnectAsync();
    void CancelConnecting();
    /// <param name="all">The client's ID and secret too.</param>
    Task DisconnectAsync(bool all);
    event Action? Changed;
}

/// <summary>A finished message that can't change any more. Question holds all of it: exactly this goes out.</summary>
/// <param name="Recipients">Everybody who gets it. Null: not known, so nobody can have ordered it.</param>
public sealed record PreparedMail(string Question, string? Thread, byte[] Mime, IReadOnlyList<string>? Recipients = null, bool HasFiles = false);

/// <summary>Jarvis's mailbox, for his commands. Everything throws MailException. UI thread.</summary>
public interface IMailing
{
    Task<PreparedMail> PrepareAsync(AgentAction.SendMail mail, CancellationToken cancel);
    /// <summary>Only after the user approved this Question, or ordered the mail to exactly these addresses.</summary>
    Task SendAsync(PreparedMail mail);
    /// <summary>The newest messages, or those Gmail's search finds. Foreign text, made harmless for the model's message.</summary>
    Task<string> ListAsync(string query, CancellationToken cancel);
    Task<string> ReadAsync(int number, CancellationToken cancel);
}
