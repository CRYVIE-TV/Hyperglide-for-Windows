using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

/// <summary>Access from the phone: on or off, what is still missing, pairing by a code, and removing the phone.</summary>
internal sealed class PhoneSection : Section
{
    private readonly IPhoneCenter? phone;
    private readonly DispatcherTimer expiry = new();
    private readonly IPhoneCalls? calls;
    private readonly MailCard? mail;
    private PhoneInvite? invite;
    private string password = "", code = "", saveError = "";

    public PhoneSection(SettingsContext context) : base(context)
    {
        phone = Services.Phone;
        calls = Services.Calls;
        if (Services.Mail is { } m) mail = new(Settings, m, Refresh);
        if (calls is not null) calls.Changed += Refresh;
        expiry.Tick += (_, _) => { expiry.Stop(); invite = null; Refresh(); };
        if (phone is not null) phone.Changed += PhoneChanged;
    }
    public override void Dispose() { expiry.Stop(); if (phone is not null) phone.Changed -= PhoneChanged; if (calls is not null) calls.Changed -= Refresh; mail?.Dispose(); password = code = ""; }
    private void PhoneChanged()
    {
        if (phone!.Status is { Phase: not PhonePhase.Ready } or { IsPaired: true }) { invite = null; expiry.Stop(); }
        Refresh();
    }

    public override (string, Tone)? Badge => phone?.Status switch
    {
        null or { Phase: PhonePhase.Off } => null,
        { IsConnected: true } => (L10n.Tr("settings.phone.badge.connected"), Tone.Accent),
        { Phase: PhonePhase.Ready, IsPaired: true } => (L10n.Tr("settings.phone.badge.ready"), Tone.Positive),
        _ => (L10n.Tr("settings.phone.badge.unfinished"), Tone.Warning),
    };

    public override FrameworkElement Build(Live l)
    {
        if (phone is not { } p) return calls is { } only ? Ui.Stack(Calls(l, only), Alerts(l), mail?.Build(l)) : Ui.Stack(mail?.Build(l));
        bool Ready() => p.Status.Phase == PhonePhase.Ready;
        return Ui.Stack(
            l.Card(null, () => L10n.Tr("settings.phone.footer"),
                l.ToggleRow(() => L10n.Tr("settings.phone.toggle"), () => Settings.PhoneAccess, on => _ = p.SetOnAsync(on), "phone.on", () => L10n.Tr("settings.phone.detail")),
                l.Slot(() => (p.Status.Phase, L10n.Language), i => p.Status.Phase switch
                {
                    PhonePhase.Off or PhonePhase.Ready => null,
                    PhonePhase.Checking => Ui.RowBox(Ui.Line(9, Ui.Spinner(), Ui.Text(L10n.Tr("settings.phone.phase.checking"), 13, "Ink2"))),
                    var at => Ui.RowBox(Ui.Stack(i.Message(() => L10n.Tr("settings.phone.phase." + at.ToString().ToLowerInvariant()), () => Tone.Warning),
                        Ui.Actions(i.Button(() => L10n.Tr("settings.phone.check"), () => _ = p.CheckAsync(), id: "phone.check")))),
                })),
            l.Slot(() => (Ready(), p.Status.IsPaired, p.Status.IsConnected, invite, L10n.Language), i => !Ready() ? null : i.Card(() => L10n.Tr("settings.phone.pairing"), () => L10n.Tr("settings.phone.pairing_footer"),
                i.Row(() => L10n.Tr(p.Status.IsConnected ? "settings.phone.connected" : p.Status.IsPaired ? "settings.phone.paired" : "settings.phone.none"),
                    Ui.Line(8, p.Status.IsConnected ? i.Button(() => L10n.Tr("settings.phone.hangup"), p.HangUp, id: "phone.hangup") : null,
                        p.Status.IsPaired ? i.Button(() => L10n.Tr("settings.phone.unpair"), p.Unpair, id: "phone.unpair") : null,
                        i.Button(() => L10n.Tr(invite is null ? "settings.phone.show_code" : "settings.phone.new_code"), ShowCode, invite is null && !p.Status.IsPaired ? Look.Accent : Look.Normal, id: "phone.code"))),
                invite is { } shown ? Code(shown) : null)),
            calls is { } c ? Calls(l, c) : null, calls is null ? null : Alerts(l), mail?.Build(l));
    }

    private FrameworkElement Calls(Live l, IPhoneCalls c)
    {
        var secret = l.Secret(() => password, v => { password = v; saveError = ""; Refresh(); }, "phone.sip.password", () => L10n.Tr(c.HasPassword ? "settings.calls.password_saved" : "settings.calls.password_hint"), () => L10n.Tr("settings.calls.password"));
        secret.Width = 250;
        return l.Card(() => L10n.Tr("settings.calls.title"), () => L10n.Tr("settings.calls.footer"),
            l.Row(() => L10n.Tr("settings.calls.user"), l.Field(() => Settings.UserSipName, v => { Settings.UserSipName = v.Trim(); Refresh(); }, "phone.sip.user", () => L10n.Tr("settings.calls.name_hint"), width: 250), () => L10n.Tr("settings.calls.user_detail")),
            l.Row(() => L10n.Tr("settings.calls.jarvis"), l.Field(() => Settings.JarvisSipName, v => { Settings.JarvisSipName = v.Trim(); Refresh(); }, "phone.sip.jarvis", () => L10n.Tr("settings.calls.name_hint"), width: 250), () => L10n.Tr("settings.calls.jarvis_detail")),
            l.Row(() => L10n.Tr("settings.calls.password"), secret),
            l.Slot(() => (password.Length > 0, c.HasPassword, L10n.Language), i => password.Length > 0 ? Ui.RowBox(Ui.Actions(i.Button(() => L10n.Tr("settings.calls.save"), () => Save(c, password), Look.Accent, id: "phone.sip.save")))
                : c.HasPassword ? Ui.RowBox(Ui.Actions(i.Button(() => L10n.Tr("settings.calls.forget"), () => Save(c, ""), id: "phone.sip.forget"))) : null),
            l.ToggleRow(() => L10n.Tr("settings.calls.talk"), () => Settings.TalkInCalls, on => { Settings.TalkInCalls = on; Refresh(); }, "phone.call.talk", () => L10n.Tr("settings.calls.talk_detail")),
            l.Slot(() => (Settings.TalkInCalls, L10n.Language), i => !Settings.TalkInCalls ? null : Code(i, c)),
            l.Slot(() => (Settings.TalkInCalls, L10n.Language), i => !Settings.TalkInCalls ? null : Ui.Stack(
                i.ToggleRow(() => L10n.Tr("settings.calls.receive"), () => Settings.ReceiveCalls, on => { Settings.ReceiveCalls = on; Refresh(); }, "phone.call.receive", () => L10n.Tr("settings.calls.receive_detail")),
                i.Slot(() => (Settings.ReceiveCalls, c.IsReady, c.Reception, L10n.Language), r => !Settings.ReceiveCalls || !c.IsReady || c.Reception == CallReception.Off ? null
                    : Ui.RowBox(r.Message(() => L10n.Tr("settings.calls.reception." + c.Reception.ToString().ToLowerInvariant()), () => c.Reception switch { CallReception.Ready => Tone.Positive, CallReception.Connecting => Tone.Neutral, _ => Tone.Warning }))),
                i.Row(() => L10n.Tr("settings.calls.now"), i.Button(() => L10n.Tr("settings.calls.call"), () => _ = c.TalkAsync(), Look.Accent, () => c.IsReady && c.Phase == CallPhase.Idle, "phone.call.now"), () => L10n.Tr("settings.calls.now_detail")))),
            l.Row(() => L10n.Tr("settings.calls.test"),
                l.Slot(() => (c.Phase == CallPhase.Idle, L10n.Language), i => c.Phase == CallPhase.Idle
                    ? i.Button(() => L10n.Tr("settings.calls.try"), () => _ = c.TryAsync(), Look.Normal, () => c.IsReady, "phone.call") : i.Button(() => L10n.Tr("settings.phone.hangup"), c.HangUp, id: "phone.call.stop")),
                () => L10n.Tr("settings.calls.test_detail")),
            l.Slot(() => (c.Phase, c.Last, c.Detail, saveError, L10n.Language), i => Outcome(c).Text.Length == 0 ? null : Ui.RowBox(i.Message(() => Outcome(c).Text, () => Outcome(c).Tone))));
    }

    private FrameworkElement Alerts(Live l)
    {
        IReadOnlyList<Option<int>> Hours() => [.. Enumerable.Range(0, 24).Select(h => new Option<int>(h, $"{h}:00"))];
        return l.Card(() => L10n.Tr("settings.alerts.title"), () => L10n.Tr("settings.alerts.footer"),
            l.ToggleRow(() => L10n.Tr("settings.alerts.toggle"), () => Settings.PhoneAlerts, on => { Settings.PhoneAlerts = on; Refresh(); }, "alerts.on", () => L10n.Tr("settings.alerts.detail")),
            l.Row(() => L10n.Tr("settings.alerts.quiet"), Ui.Line(8, l.Combo(Hours, () => Settings.QuietFrom, h => Settings.QuietFrom = h, "alerts.from", 95), Ui.Text("–"), l.Combo(Hours, () => Settings.QuietTo, h => Settings.QuietTo = h, "alerts.to", 95)), () => L10n.Tr("settings.alerts.quiet_detail")),
            l.ToggleRow(() => L10n.Tr("settings.alerts.summary"), () => Settings.SpeakSummary, on => Settings.SpeakSummary = on, "alerts.summary", () => L10n.Tr("settings.alerts.summary_detail")),
            l.Slot(() => (Settings.PhoneAlerts, L10n.Language), i => !Settings.PhoneAlerts ? null : Ui.Stack(
                i.ToggleRow(() => L10n.Tr("settings.alerts.asked"), () => Settings.CallOnlyWhenAsked, on => Settings.CallOnlyWhenAsked = on, "alerts.asked", () => L10n.Tr("settings.alerts.asked_detail")),
                i.Row(() => L10n.Tr("settings.alerts.issue"), i.Field(() => Settings.WatchedIssue, v => { Settings.WatchedIssue = v.Trim(); Refresh(); }, "alerts.issue", () => "github.com/…/issues/1", width: 250), () => L10n.Tr("settings.alerts.issue_detail")),
                i.Slot(() => (Settings.WatchedIssue, Settings.WatchedIssueState), m => Watched() is not { } w ? null : Ui.RowBox(m.Message(() => w.Text, () => w.Tone))))),
            phone is not { } p ? null : l.Row(() => L10n.Tr("settings.alerts.push"),
                l.Slot(() => (p.CanNotify, L10n.Language), i => p.CanNotify ? i.Button(() => L10n.Tr("settings.alerts.push_test"), () => _ = p.TestNotificationAsync(), id: "alerts.test") : null),
                () => L10n.Tr(p.CanNotify ? "settings.alerts.push_on" : "settings.alerts.push_off")));
    }

    private (string Text, Tone Tone)? Watched()
    {
        if (Settings.WatchedIssue.Length == 0) return null;
        if (IssueLink.Of(Settings.WatchedIssue) is not { } link) return (L10n.Tr("settings.alerts.issue_wrong"), Tone.Warning);
        return IssueSeen.Of(Settings.WatchedIssueState) is { } seen && seen.Link == link
            ? seen.Opener.Length == 0 ? (L10n.Tr("settings.alerts.issue_missing"), Tone.Warning) : (L10n.Format("settings.alerts.issue_on", seen.Opener), Tone.Positive)
            : (L10n.Tr("settings.alerts.issue_waiting"), Tone.Neutral);
    }

    private (string Text, Tone Tone) Outcome(IPhoneCalls c) => saveError.Length > 0 ? (saveError, Tone.Danger)
        : c.Phase != CallPhase.Idle ? (L10n.Tr("settings.calls.phase." + c.Phase.ToString().ToLowerInvariant()), Tone.Accent)
        : c.Last switch
        {
            null => ("", Tone.Neutral),
            CallResult.Answered when !c.HeardPhone => (L10n.Tr("settings.calls.result.unheard"), Tone.Warning),
            CallResult.Answered => (L10n.Tr("settings.calls.result.answered"), Tone.Positive),
            CallResult.Refused => (L10n.Format("settings.calls.result.refused", c.Detail), Tone.Warning),
            var r => (L10n.Tr("settings.calls.result." + r.Value.ToString().ToLowerInvariant()), Tone.Warning),
        };

    private FrameworkElement Code(Live l, IPhoneCalls c)
    {
        var digits = l.Secret(() => code, v => { code = v; saveError = ""; Refresh(); }, "phone.call.code", () => L10n.Tr(c.HasCode ? "settings.calls.password_saved" : "settings.calls.code_hint"), () => L10n.Tr("settings.calls.code"));
        digits.Width = 250;
        return Ui.Stack(
            l.Slot(() => (Services.VoiceModels.State(Settings.VoiceAccuracy).Phase is VoiceModelPhase.Ready or VoiceModelPhase.Preparing, L10n.Language), i =>
                Services.VoiceModels.State(Settings.VoiceAccuracy).Phase is VoiceModelPhase.Ready or VoiceModelPhase.Preparing ? null : Ui.RowBox(i.Message(() => L10n.Tr("settings.calls.talk_model"), () => Tone.Warning))),
            l.Row(() => L10n.Tr("settings.calls.code"), digits, () => L10n.Tr("settings.calls.code_detail")),
            l.Slot(() => (code.Length > 0, c.HasCode, L10n.Language), i => code.Length > 0 ? Ui.RowBox(Ui.Actions(i.Button(() => L10n.Tr("settings.calls.code_save"), () => SaveCode(c, code), Look.Accent, id: "phone.call.code.save")))
                : c.HasCode ? Ui.RowBox(Ui.Actions(i.Button(() => L10n.Tr("settings.calls.code_forget"), () => SaveCode(c, ""), id: "phone.call.code.forget"))) : null),
            l.Slot(() => (c.HasCode, L10n.Language), i => !c.HasCode ? null
                : i.ToggleRow(() => L10n.Tr("settings.calls.code_first"), () => Settings.CallCodeFirst, on => Settings.CallCodeFirst = on, "phone.call.code.first", () => L10n.Tr("settings.calls.code_first_detail"))));
    }
    private void SaveCode(IPhoneCalls c, string text)
    {
        try { c.SaveCode(text); (code, saveError) = ("", ""); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { saveError = e.Message; }
        Refresh();
    }
    private void Save(IPhoneCalls c, string text)
    {
        try { c.SavePassword(text); (password, saveError) = ("", ""); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { saveError = e.Message; }
        Refresh();
    }

    private void ShowCode()
    {
        invite = phone!.Invite();
        if (invite is not null)
        {
            expiry.Interval = TimeSpan.FromSeconds(Math.Max(1, (invite.Until - DateTimeOffset.UtcNow).TotalSeconds));
            expiry.Start();
        }
        Refresh();
    }

    private static FrameworkElement Code(PhoneInvite invite)
    {
        var picture = new BitmapImage();
        picture.BeginInit(); picture.CacheOption = BitmapCacheOption.OnLoad; picture.StreamSource = new MemoryStream(invite.Picture); picture.EndInit(); picture.Freeze();
        var image = new Image { Source = picture, Width = 190, Height = 190, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 10) };
        AutomationProperties.SetName(image, L10n.Tr("settings.phone.qr"));
        var code = Ui.Text(invite.Code, 24, "Ink", FontWeights.SemiBold);
        AutomationProperties.SetAutomationId(code, "phone.code.text");
        return Ui.RowBox(Ui.Stack(image, code, Ui.Text(invite.Address, 13, "Ink2"), Ui.Text(L10n.Tr("settings.phone.steps"), 13, "Ink2")));
    }
}
