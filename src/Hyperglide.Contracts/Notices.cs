namespace Hyperglide;

/// <summary>How much of a notification of another app the bar shows.</summary>
public enum NoticeDetail { Count, Sender, Text }
public enum NoticeAccess { Unknown, Allowed, Denied, Unavailable }

/// <summary>An app whose notifications the user wants to hear of. The bar always tells.</summary>
/// <param name="Id">What Windows calls it (AppUserModelID).</param>
/// <param name="All">Also messages in channels, where the app tells them apart (Discord).</param>
/// <param name="Phone">A notification on the phone while nobody is at the PC.</param>
public sealed record WatchedApp(string Id, string Name, bool All = false, bool Aloud = false, bool Phone = false)
{
    public bool HasChannels => Name.StartsWith("Discord", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A notification that Windows shows. Its words are a stranger's: they stay in memory, are never logged, and no AI model gets them.</summary>
/// <param name="Title">Empty, like Body, for an app that isn't watched: its words aren't even read.</param>
public sealed record Notice(uint Id, string App, string Title, string Body, DateTimeOffset At)
{
    public override string ToString() => $"Notice {App}"; // Never its words.
}

/// <summary>For the settings. UI thread.</summary>
public interface INoticeApps
{
    NoticeAccess Access { get; }
    /// <summary>Apps that can be chosen.</summary>
    IReadOnlyList<WatchedApp> Known { get; }
    /// <summary>Looks again, and asks Windows for access where it wants to be asked.</summary>
    Task RefreshAsync();
    event Action? Changed;
}
