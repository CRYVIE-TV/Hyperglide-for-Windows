using System.Windows;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

/// <summary>Which apps' notifications Jarvis tells of, how, and how much of them.</summary>
internal sealed class NoticeCard : IDisposable
{
    private const string Privacy = "ms-settings:privacy-notifications";
    private readonly AppSettings settings;
    private readonly INoticeApps apps;
    private readonly Action refresh;
    private readonly Action<string> open;

    public NoticeCard(AppSettings settings, INoticeApps apps, Action<string> open, Action refresh)
    {
        (this.settings, this.apps, this.open, this.refresh) = (settings, apps, open, refresh);
        apps.Changed += refresh;
        if (settings.ReadNotifications) _ = apps.RefreshAsync();
    }
    public void Dispose() => apps.Changed -= refresh;

    private async Task TurnAsync(bool on)
    {
        settings.ReadNotifications = on;
        refresh();
        if (!on) return;
        await apps.RefreshAsync();
        // What it is for in the first place; the rest the user picks.
        if (settings.ReadNotifications && settings.WatchedApps.Count == 0 && apps.Known.FirstOrDefault(a => a.HasChannels) is { } discord) settings.WatchedApps = [discord];
        refresh();
    }

    private WatchedApp? Mine(string id) => settings.WatchedApps.FirstOrDefault(a => a.Id == id);
    private void Set(WatchedApp app, Func<WatchedApp, WatchedApp> change) { settings.WatchedApps = [.. settings.WatchedApps.Select(a => a.Id == app.Id ? change(a) : a)]; refresh(); }
    private void Watch(WatchedApp app, bool on) { settings.WatchedApps = [.. settings.WatchedApps.Where(a => a.Id != app.Id), .. on ? new[] { app } : []]; refresh(); }

    public FrameworkElement Build(Live l) => l.Card(() => L10n.Tr("settings.notices.header"), () => L10n.Tr("settings.notices.footer"),
        l.ToggleRow(() => L10n.Tr("settings.notices.toggle"), () => settings.ReadNotifications, on => _ = TurnAsync(on), "notices.on", () => L10n.Tr("settings.notices.detail")),
        l.Slot(() => (settings.ReadNotifications, apps.Access, L10n.Language), i => !settings.ReadNotifications || apps.Access is NoticeAccess.Allowed or NoticeAccess.Unknown ? null : Ui.RowBox(Ui.Stack(
            i.Message(() => L10n.Tr(apps.Access == NoticeAccess.Denied ? "settings.notices.denied" : "settings.notices.unavailable"), () => Tone.Warning),
            apps.Access != NoticeAccess.Denied ? null : Ui.Actions(i.Button(() => L10n.Tr("settings.notices.windows"), () => open(Privacy), id: "notices.windows"))))),
        l.Slot(() => (settings.ReadNotifications, string.Join("|", Listed.Select(a => a.Id)), string.Join("|", settings.WatchedApps.Select(a => a.Id)), L10n.Language), i => !settings.ReadNotifications ? null : Chosen(i)));

    private IEnumerable<WatchedApp> Listed => settings.WatchedApps.Concat(apps.Known).DistinctBy(a => a.Id).OrderByDescending(a => a.HasChannels).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);

    private FrameworkElement Chosen(Live l)
    {
        var rows = Ui.Stack(
            l.Row(() => L10n.Tr("settings.notices.show"), l.Segmented([NoticeDetail.Count, NoticeDetail.Sender, NoticeDetail.Text], d => L10n.Tr("settings.notices.show." + d.ToString().ToLowerInvariant()), () => settings.NoticeDetail, d => { settings.NoticeDetail = d; refresh(); }, "notices.show"),
                () => L10n.Tr("settings.notices.show_detail")),
            l.ToggleRow(() => L10n.Tr("settings.notices.sender"), () => settings.SayNoticeSender, on => settings.SayNoticeSender = on, "notices.sender", () => L10n.Tr("settings.notices.sender_detail")));
        foreach (var app in Listed)
        {
            var id = "notices." + app.Id;
            rows.Children.Add(l.ToggleRow(() => app.Name, () => Mine(app.Id) is not null, on => Watch(app, on), id));
            if (Mine(app.Id) is null) continue;
            if (app.HasChannels) rows.Children.Add(l.ToggleRow(() => L10n.Format("settings.notices.channels", app.Name), () => Mine(app.Id)?.All == true, on => Set(app, a => a with { All = on }), id + ".all", () => L10n.Tr("settings.notices.channels_detail")));
            rows.Children.Add(l.ToggleRow(() => L10n.Format("settings.notices.aloud", app.Name), () => Mine(app.Id)?.Aloud == true, on => Set(app, a => a with { Aloud = on }), id + ".aloud", () => L10n.Tr("settings.notices.aloud_detail")));
            rows.Children.Add(l.ToggleRow(() => L10n.Format("settings.notices.phone", app.Name), () => Mine(app.Id)?.Phone == true, on => Set(app, a => a with { Phone = on }), id + ".phone", () => L10n.Tr("settings.notices.phone_detail")));
        }
        return rows;
    }
}
