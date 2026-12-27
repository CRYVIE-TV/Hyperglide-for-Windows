using System.Windows.Threading;
using Hyperglide.Core;
using Hyperglide.Phone;
using Hyperglide.Platform;
using Hyperglide.Voice;
namespace Hyperglide.App;

// Notifications of apps the user chose. Their words go to the bar at most: not to the AI model, the log, the memory of conversations or the phone.
internal sealed partial class Hyperglide
{
    private readonly NoticeReader noticeReader = new();
    private NoticeCenter notices = null!;
    private DispatcherTimer? noticeTimer;
    private bool readsNotices;

    private void WireNotices()
    {
        notices = new(settings, new()
        {
            IsAway = () => alerts.IsAway || isDark,
            MustBeQuiet = () => settings.Halted || agent.Phase.IsBusy || commands.IsBusy || panel.HasPendingConfirmation || clips.IsRecording || studio.IsActive || studio.IsRecording || IsOnPhone || calls.Phase != CallPhase.Idle || IsVoiceActive
                || Presence.IsFullScreen || FullScreenWatch.IsFrontFull,
            IsInFront = app => ForegroundTracker.FrontApp is { } front && (front.AppId == app.Id || string.Equals(front.Name, app.Name, StringComparison.OrdinalIgnoreCase)),
            Announce = groups =>
            {
                actions.Write(LogKind.Notice, NoticeText.Written(groups, NoticeDetail.Count)); // Only how many.
                panel.ShowNotice(NoticeText.Written(groups, settings.NoticeDetail));
                if (groups.Where(g => g.App.Aloud).ToList() is { Count: > 0 } aloud) fanout.Say(Aloud(aloud));
            },
            Raise = alerts.Raise,
        });
        noticeTimer = new(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(3) };
        noticeTimer.Tick += (_, _) => _ = LookForNoticesAsync();
        noticeTimer.Start();
    }

    private async Task LookForNoticesAsync()
    {
        if (!settings.ReadNotifications) { notices.Clear(); return; }
        if (readsNotices) return;
        readsNotices = true;
        try
        {
            var shown = settings.WatchedApps.Count == 0 ? null : await noticeReader.ReadAsync(notices.Apps);
            if (disposed || !settings.ReadNotifications) return;
            if (shown is not null) notices.Take(shown);
            notices.Tick();
        }
        finally { readsNotices = false; }
    }

    /// <summary>A name his voice can't read is left out.</summary>
    private string Aloud(IReadOnlyList<NoticeGroup> groups)
    {
        var text = NoticeText.Spoken(groups, settings.SayNoticeSender);
        return JarvisVoice.CanRead(text) ? text : NoticeText.Spoken(groups, false);
    }

    /// <summary>Answered here: the AI model never learns what was written. True: it was about notifications.</summary>
    private bool TakeNoticeRequest(string input)
    {
        if (NoticeRequest.Of(input) is not { } request || !notices.Understands(request)) return false;
        switch (request.Wish)
        {
            case NoticeWish.Mute:
                var (quiet, until) = notices.Mute(request);
                Tell(L10n.Format("phone.notice.muted", Names(quiet), alerts.Written(until)), $"Very well, sir. I shall stay silent about {string.Join(" and ", quiet.Select(a => a.Name))} until {alerts.Said(until).Replace("at ", "")}.");
                return true;
            case NoticeWish.Unmute:
                Tell(L10n.Format("phone.notice.unmuted", Names(notices.Unmute(request))), "Very well, sir.");
                return true;
        }
        var groups = notices.Give(request);
        bool far = IsOnPhone || desk.IsOpen;
        // Asked to read, he shows the words, whatever the setting; they never leave this PC.
        var detail = request.Wish == NoticeWish.Read ? NoticeDetail.Text : settings.NoticeDetail;
        var general = groups.Count == 0 ? L10n.Tr("phone.notice.none") : NoticeText.Written(groups, settings.SayNoticeSender ? NoticeDetail.Sender : NoticeDetail.Count);
        var spoken = Aloud(groups);
        if (groups.Count > 0 && request.Wish == NoticeWish.Read) spoken += far ? " The words stay on your computer." : " They are on the screen.";
        Tell(far || groups.Count == 0 ? general : NoticeText.Written(groups, detail), spoken, general);
        return true;

        static string Names(IReadOnlyList<WatchedApp> apps) => string.Join(", ", apps.Select(a => a.Name));
        void Tell(string text, string aloud, string? onPhone = null)
        {
            panel.ClearVoiceTranscribing();
            if (!agent.Phase.IsBusy && !panel.HasPendingConfirmation) panel.Show();
            panel.ShowLocalMessage(text);
            desk.Say("jarvis", onPhone ?? text);
            if (settings.JarvisMode || callTalk.IsOn) fanout.Say(aloud);
        }
    }
}
