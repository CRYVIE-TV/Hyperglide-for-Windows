using System.Windows;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

/// <summary>Jarvis's own mailbox: the client from Google Cloud, signing in with the browser, disconnecting.</summary>
internal sealed class MailCard : IDisposable
{
    private const string Clients = "https://console.cloud.google.com/auth/clients";
    private readonly AppSettings settings;
    private readonly IMailbox mail;
    private readonly Action refresh;
    private string id = "", secret = "", saveError = "";

    public MailCard(AppSettings settings, IMailbox mail, Action refresh)
    {
        (this.settings, this.mail, this.refresh) = (settings, mail, refresh);
        mail.Changed += refresh;
    }
    public void Dispose() { mail.Changed -= refresh; id = secret = ""; }

    public FrameworkElement Build(Live l)
    {
        var key = l.Secret(() => secret, v => { secret = v; saveError = ""; refresh(); }, "mail.secret", () => L10n.Tr(mail.HasClient ? "settings.calls.password_saved" : "settings.mail.secret_hint"), () => L10n.Tr("settings.mail.secret"));
        key.Width = 250;
        return l.Card(() => L10n.Tr("settings.mail.title"), () => L10n.Tr("settings.mail.footer"),
            l.Row(() => L10n.Tr("settings.mail.address"), Ui.Text(mail.Address, 13), () => L10n.Tr("settings.mail.address_detail")),
            l.Row(() => L10n.Tr("settings.mail.user"), l.Field(() => settings.UserMailAddress, v => { settings.UserMailAddress = v.Trim(); refresh(); }, "mail.user", () => L10n.Tr("settings.mail.user_hint"), width: 250), () => L10n.Tr("settings.mail.user_detail")),
            l.Row(() => L10n.Tr("settings.mail.id"), l.Field(() => id, v => { id = v; saveError = ""; refresh(); }, "mail.id", () => mail.HasClient ? L10n.Tr("settings.calls.password_saved") : "….apps.googleusercontent.com", width: 250), () => L10n.Tr("settings.mail.id_detail")),
            l.Row(() => L10n.Tr("settings.mail.secret"), key),
            l.Slot(() => (Typed: id.Length > 0 || secret.Length > 0, mail.HasClient, L10n.Language), i => id.Length > 0 || secret.Length > 0 ? Ui.RowBox(Ui.Actions(i.Button(() => L10n.Tr("settings.mail.save"), Save, UI.Look.Accent, id: "mail.save")))
                : mail.HasClient ? null : Ui.RowBox(Ui.Actions(i.Button(() => L10n.Tr("settings.mail.console"), () => Ui.Open(Clients), id: "mail.console")))),
            l.Slot(() => (mail.Phase, mail.HasClient, L10n.Language), i => !mail.HasClient && mail.Phase != MailPhase.Ready ? null : Ui.RowBox(mail.Phase switch
            {
                MailPhase.Connecting => Ui.Actions(i.Button(() => L10n.Tr("settings.mail.cancel"), mail.CancelConnecting, id: "mail.cancel")),
                MailPhase.Ready => Ui.Actions(i.Button(() => L10n.Tr("settings.mail.disconnect"), () => _ = mail.DisconnectAsync(false), id: "mail.disconnect")),
                _ => Ui.Actions(i.Button(() => L10n.Tr("settings.mail.connect"), () => _ = mail.ConnectAsync(), UI.Look.Accent, id: "mail.connect"),
                    i.Button(() => L10n.Tr("settings.mail.forget"), () => _ = mail.DisconnectAsync(true), id: "mail.forget")),
            })),
            l.Slot(() => (mail.Phase, mail.Problem, saveError, L10n.Language), i => Outcome().Text.Length == 0 ? null : Ui.RowBox(i.Message(() => Outcome().Text, () => Outcome().Tone))));
    }

    private (string Text, Tone Tone) Outcome() => saveError.Length > 0 ? (saveError, Tone.Danger) : mail.Phase switch
    {
        MailPhase.Connecting => (L10n.Tr("settings.mail.connecting"), Tone.Accent),
        _ when mail.Problem.Length > 0 => (mail.Problem, Tone.Warning),
        MailPhase.Ready => (L10n.Tr("settings.mail.ready"), Tone.Positive),
        _ => ("", Tone.Neutral),
    };

    private void Save()
    {
        try { mail.SaveClient(id, secret); id = secret = saveError = ""; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { saveError = e.Message; }
        refresh();
    }
}
