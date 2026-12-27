using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
namespace Hyperglide.Platform;

/// <summary>Reads the notifications Windows shows. Without a package identity Windows doesn't tell when a new one comes, so it is looked at every few seconds.</summary>
public sealed class NoticeReader : INoticeApps
{
    /// <summary>Messengers offered before their first notification, by a part of their AppUserModelID.</summary>
    private static readonly (string Part, string Name)[] Messengers =
    [
        ("com.squirrel.DiscordCanary", "Discord Canary"), ("com.squirrel.DiscordPTB", "Discord PTB"), ("com.squirrel.Discord.", "Discord"), ("WhatsApp", "WhatsApp"), ("TelegramDesktop", "Telegram"), ("Telegram.Telegram", "Telegram"),
        ("MSTeams", "Microsoft Teams"), ("com.squirrel.slack", "Slack"), ("signal-desktop", "Signal"), ("FACEBOOK", "Messenger"), ("OutlookForWindows", "Outlook"),
    ];
    private volatile IReadOnlyDictionary<string, string> met = new Dictionary<string, string>();

    public NoticeAccess Access { get; private set; }
    public IReadOnlyList<WatchedApp> Known { get; private set; } = [];
    public event Action? Changed;

    public async Task RefreshAsync()
    {
        try
        {
            var listener = UserNotificationListener.Current;
            var status = listener.GetAccessStatus();
            if (status == UserNotificationListenerAccessStatus.Unspecified) status = await listener.RequestAccessAsync();
            Access = status switch { UserNotificationListenerAccessStatus.Allowed => NoticeAccess.Allowed, UserNotificationListenerAccessStatus.Denied => NoticeAccess.Denied, _ => NoticeAccess.Unknown };
        }
        catch (Exception e) when (IsWindows(e)) { Access = NoticeAccess.Unavailable; }
        if (Access == NoticeAccess.Allowed) await ReadAsync(new HashSet<string>());
        Known = await Task.Run(Apps);
        Changed?.Invoke();
    }

    /// <summary>All that are there now; null when Windows gave nothing.</summary>
    /// <param name="watched">Only of these apps are the words read.</param>
    public Task<IReadOnlyList<Notice>?> ReadAsync(IReadOnlySet<string> watched) => Task.Run(async () =>
    {
        try
        {
            var found = new List<Notice>();
            var names = new Dictionary<string, string>();
            foreach (var n in await UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast))
                try
                {
                    var id = n.AppInfo.AppUserModelId;
                    if (string.IsNullOrEmpty(id)) continue;
                    if (n.AppInfo.DisplayInfo.DisplayName is { Length: > 0 } name) names[id] = name;
                    string[] texts = watched.Contains(id) ? [.. n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements().Select(t => t.Text) ?? []] : [];
                    found.Add(new(n.Id, id, texts.FirstOrDefault() ?? "", string.Join("\n", texts.Skip(1)), n.CreationTime));
                }
                catch (Exception e) when (IsWindows(e)) { } // Its app is gone.
            met = names;
            return (IReadOnlyList<Notice>?)found;
        }
        catch (Exception e) when (IsWindows(e)) { return null; }
    });

    private IReadOnlyList<WatchedApp> Apps()
    {
        var all = new Dictionary<string, string>();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings");
            foreach (var id in key?.GetSubKeyNames() ?? [])
                if (Messengers.FirstOrDefault(m => id.Contains(m.Part, StringComparison.OrdinalIgnoreCase)).Name is { } name) all[id] = name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        foreach (var (id, name) in met) all.TryAdd(id, name);
        return [.. all.Select(a => new WatchedApp(a.Key, a.Value)).OrderByDescending(a => a.HasChannels).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
    private static bool IsWindows(Exception e) => e is COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or TypeLoadException or NullReferenceException or FileNotFoundException;
}
