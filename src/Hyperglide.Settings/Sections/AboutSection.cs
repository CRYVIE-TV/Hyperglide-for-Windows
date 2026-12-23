using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

/// <summary>The texts that ship inside the program; the same files lie next to it.</summary>
internal static class Licenses
{
    public static readonly (string File, string TitleKey)[] Documents = [("LICENSE", "licenses.doc.license"), ("THIRD_PARTY_NOTICES.md", "licenses.doc.third_party")];
    public static string? Read(string file)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Licenses." + file);
        if (s is null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
    public static string? PathOf(string file) => Path.Combine(AppContext.BaseDirectory, file) is var p && File.Exists(p) ? p : null;
}

internal sealed class AboutSection(SettingsContext context) : Section(context)
{
    internal const string Upstream = "https://github.com/Szewowsky/Hyperglide";

    public override FrameworkElement Build(Live l)
    {
        var mark = new Border { Width = 52, Height = 52, CornerRadius = new(15), Background = Ui.Brush("Accent"), Margin = new(0, 0, 16, 0), Child = Ui.Icon(Glyphs.Bar, 25, "OnAccent"), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(mark, Dock.Left);
        var name = Ui.Stack(Ui.Text(Brand.Name, 18, "Ink", FontWeights.SemiBold), l.Detail(() => L10n.Format("settings.about.version", Brand.Version)).With(t => t.Margin = new(0, 2, 0, 0)),
            l.Text(() => L10n.Tr("settings.about.description"), 13, "Ink2").With(t => t.Margin = new(0, 9, 0, 0)));
        FrameworkElement Link(string label, string detail, string action, Action open, string id) => l.Row(() => L10n.Tr(label), l.Button(() => L10n.Tr(action), open, id: id, name: () => $"{L10n.Tr(action)}: {L10n.Tr(label)}"), () => L10n.Tr(detail));
        return Ui.Stack(
            l.Card(null, null, new DockPanel { Margin = new(18), Children = { mark, name } }),
            l.Card(() => L10n.Tr("settings.about.more_header"), null,
                Services.ShowOnboarding is { } setup ? Link("settings.about.setup", "settings.about.setup.detail", "settings.about.setup.open", setup, "about.setup") : null,
                Link("settings.about.licenses", "settings.about.licenses.detail", "settings.about.licenses.open", ShowLicenses, "about.licenses"),
                Link("settings.about.project", "settings.about.project.detail", "settings.about.project.open", () => Services.OpenLink(Upstream), "about.project"),
                Link("settings.about.data", "settings.about.data.detail", "settings.about.data.open", () => { Directory.CreateDirectory(ProductName.DataFolder); Services.OpenLink(ProductName.DataFolder); }, "about.data")),
            l.Card(() => L10n.Tr("settings.about.privacy_header"), null,
                Ui.InfoRow(Glyphs.Shield, () => L10n.Tr("settings.about.privacy.direct.title"), () => L10n.Tr("settings.about.privacy.direct.detail"), l),
                Ui.InfoRow(Glyphs.Key, () => L10n.Tr("settings.about.privacy.keys.title"), () => L10n.Tr("settings.about.privacy.keys.detail"), l),
                Ui.InfoRow(Glyphs.Voice, () => L10n.Tr("settings.about.privacy.voice.title"), () => L10n.Tr("settings.about.privacy.voice.detail"), l)));
    }

    internal void ShowLicenses()
    {
        var l = new Live();
        var file = Licenses.Documents[0].File;
        Action close = null!;
        void Close() => close();
        var text = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = (System.Windows.Media.FontFamily)Ui.Resources["MonoFont"], FontSize = 11.5, Height = 380,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, Margin = new(0, 14, 0, 16), Padding = new(12, 10, 8, 10) };
        AutomationProperties.SetAutomationId(text, "licenses.text");
        l.Do(() => { text.Text = Licenses.Read(file) ?? L10n.Format("licenses.missing_title", file); AutomationProperties.SetName(text, file); text.ScrollToHome(); });
        var pick = l.Segmented([.. Licenses.Documents.Select(d => d.File)], f => L10n.Tr(Licenses.Documents.First(d => d.File == f).TitleKey), () => file, v => { file = v; l.Refresh(); }, "licenses.pick");
        var reveal = l.Button(() => L10n.Tr("licenses.reveal_finder"), () => { if (Licenses.PathOf(file) is { } p) ProgramStart.Start(new("explorer.exe", $"/select,\"{p}\"") { UseShellExecute = true })?.Dispose(); }, enabled: () => Licenses.PathOf(file) is not null, id: "licenses.reveal"); reveal.HorizontalAlignment = HorizontalAlignment.Left;
        var done = l.Button(() => L10n.Tr("licenses.close"), Close, Look.Accent, id: "licenses.close"); done.IsDefault = true;
        close = Context.ShowCard(Ui.Stack(new FitRow { Children = { l.Text(() => L10n.Tr("licenses.window_title"), 16, "Ink", FontWeights.SemiBold), pick } }, text, new FitRow { Children = { reveal, done } }), L10n.Tr("licenses.window_title"), Close, 660);
    }
}
