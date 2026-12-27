using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Hyperglide.Backends;
using Hyperglide.Core;
using Hyperglide.Settings.Sections;
using Hyperglide.Settings.Testing;
namespace Hyperglide.Settings.Tests;

/// <summary>The settings and setup windows' content, laid out without a window (upstream SettingsWindow, SettingsNavigation,
/// LocalizationUI, onboarding).</summary>
public partial class ViewTests
{
    private static void Lay(FrameworkElement v, double width = 900, double height = 2400)
    {
        v.Measure(new(width, height)); v.Arrange(new(0, 0, width, height)); v.UpdateLayout();
    }
    private static IEnumerable<DependencyObject> All(DependencyObject o)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if (c is UIElement { Visibility: not Visibility.Visible }) continue;
            yield return c;
            foreach (var d in All(c)) yield return d;
        }
    }
    private static T? Find<T>(FrameworkElement v, string id) where T : FrameworkElement => All(v).OfType<T>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);
    private static T Get<T>(FrameworkElement v, string id) where T : FrameworkElement => Find<T>(v, id) ?? throw new KeyNotFoundException(id);
    private static async Task Click(FrameworkElement v, string id)
    {
        Lay(v);
        ((IInvokeProvider)new ButtonAutomationPeer(Get<Button>(v, id)).GetPattern(PatternInterface.Invoke)).Invoke();
        await Ui.Settle(); Lay(v);
    }
    private static async Task Turn(FrameworkElement v, string id)
    {
        Lay(v);
        ((IToggleProvider)new CheckBoxAutomationPeer(Get<CheckBox>(v, id)).GetPattern(PatternInterface.Toggle)).Toggle();
        await Ui.Settle();
    }
    private static string Texts(FrameworkElement v) => string.Join("\n", All(v).OfType<TextBlock>().Select(t => t.Text));

    [GeneratedRegex(@"^[a-z][a-z_0-9]*(\.[a-z_0-9]+)+$")] private static partial Regex RawKey();
    [GeneratedRegex(@"\bMacu?\b|macOS (System|Notes)|[⌘⌥⌃⇧]|Keychain|[Pp]ęk[iu] kluczy|menu bar|Finder")] private static partial Regex MacWording();
    /// <summary>What must hold for everything shown: no missing or mac text, a name for every control, nothing cut at the side.</summary>
    private static void CheckShown(FrameworkElement v, double width, string where)
    {
        foreach (var t in All(v).OfType<TextBlock>())
        {
            if (t.Text.Length == 0) continue;
            Assert.False(RawKey().IsMatch(t.Text) && L10n.Tr(t.Text) == t.Text && !t.Text.Contains("astra"), $"{where}: {t.Text}");
            Assert.False(MacWording().IsMatch(t.Text), $"{where}: {t.Text}");
        }
        foreach (var c in All(v).OfType<Control>().Where(c => c is ButtonBase or ComboBox or TextBox or PasswordBox or Slider && c.TemplatedParent is null && c.Focusable))
        {
            var name = UIElementAutomationPeer.CreatePeerForElement(c)?.GetName();
            Assert.False(string.IsNullOrWhiteSpace(name), $"{where}: {c.GetType().Name} {AutomationProperties.GetAutomationId(c)} has no name");
            var right = c.TransformToAncestor(v).Transform(new(c.ActualWidth, 0)).X;
            Assert.True(right <= width + 0.5, $"{where}: {AutomationProperties.GetAutomationId(c)} ends at {right}");
        }
    }

    [Fact] public void AnotherMicrophoneThanWindowsUsesIsPointedOut() => Ui.Run(async b =>
    {
        (b.Settings.VoiceInputDeviceId, b.Settings.VoiceInputDeviceName) = ("2", "Microphone Array (Realtek Audio)");
        var v = new SettingsView(b.Services); v.Select(SettingsSection.Voice); await Ui.Settle(); Lay(v, 640);
        Assert.Contains("“Microphone Array (Realtek Audio)”, but Windows now uses “Headset (Jabra Evolve2 65)”", Texts(v)); CheckShown(v, 640, "microphone");
        await Click(v, "voice.microphone.follow");
        Assert.Equal(("", ""), (b.Settings.VoiceInputDeviceId, b.Settings.VoiceInputDeviceName));
        Assert.Null(Find<Button>(v, "voice.microphone.follow"));
        b.Microphone.All = [new("1", "Headset (Jabra Evolve2 65)", false), new("2", "Microphone Array (Realtek Audio)", true)];
        b.Settings.VoiceInputDeviceId = "1"; b.Microphone.Changed?.Invoke(); await Ui.Settle(); Lay(v, 640);
        Assert.NotNull(Find<Button>(v, "voice.microphone.follow")); // Switched while Settings is open.
        v.Detach();
        Assert.Null(b.Microphone.Changed);
    });

    [Fact] public void TheStandInIsTurnedOnAndChosen() => Ui.Run(async b =>
    {
        b.Use("sonnet");
        var v = new SettingsView(b.Services); v.Select(SettingsSection.Ai); await Ui.Settle(); Lay(v, 640);
        Assert.False(Get<ComboBox>(v, "ai.fallback.provider").IsEnabled);
        await Turn(v, "ai.fallback"); Lay(v, 640);
        Assert.True(b.Settings.SwitchOnLimit && Get<ComboBox>(v, "ai.fallback.provider").IsEnabled);
        Assert.DoesNotContain("settings.fallback.", Texts(v)); CheckShown(v, 640, "stand-in");
    });

    [Theory]
    [InlineData(InterfaceLanguage.English, 900)] [InlineData(InterfaceLanguage.English, 640)] [InlineData(InterfaceLanguage.Polish, 900)] [InlineData(InterfaceLanguage.Polish, 640)]
    public void EverySectionIsNamedTranslatedAndFits(InterfaceLanguage language, double width) => Ui.Run(async b =>
    {
        L10n.SetSelection(language);
        b.Use("sonnet");
        b.VoiceModels.States[VoiceAccuracy.ParakeetV3] = new(VoiceModelPhase.Downloading, 0.3);
        b.Settings.CommandAliases = [new() { Phrase = "raport", TargetId = "agent", Instruction = "x" }];
        var v = new SettingsView(b.Services);
        foreach (var s in SettingsSections.All)
        {
            v.Select(s);
            Lay(v, width); await Ui.Settle(); Lay(v, width);
            Assert.Contains(s.Title(), Texts(v));
            CheckShown(v, width, $"{s} {language} {width}");
        }
        foreach (var e in ProviderCatalog.Entries)
        {
            v.Navigate(null, SettingsAITarget.Provider(e.Id));
            await Ui.Settle(); Lay(v, width);
            Assert.Contains(e.LocalizedTitle, Texts(v));
            CheckShown(v, width, $"{e.Id} {language} {width}");
        }
        v.Detach();
    });
    [Fact] public void TheUserStaysInControl() => Ui.Run(async b =>
    {
        var folder = Directory.CreateTempSubdirectory("hyperglide-control-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "settings.json"), "{}");
            LastingMemory facts = new(Path.Combine(folder.FullName, "Memory", "facts.bin"), x => x, x => x, () => true);
            ActionLog log = new(Path.Combine(folder.FullName, "Actions"), x => x, x => x);
            DataCopies copies = new(folder.FullName, "1.0+abcdef0123");
            bool halted = false; int restarts = 0;
            var v = new SettingsView(b.Services with { Control = new(() => halted, on => halted = on, facts, log, copies, () => { restarts++; return true; }) });
            v.Select(SettingsSection.Control); await Ui.Settle(); Lay(v);
            await Click(v, "control.halt"); Assert.True(halted); Lay(v); await Click(v, "control.halt"); Assert.False(halted);
            Get<TextBox>(v, "facts.new").Text = "I like short answers"; await Click(v, "facts.add");
            var fact = Assert.Single(facts.All); Assert.Equal("", Get<TextBox>(v, "facts.new").Text);
            Get<TextBox>(v, "facts.new").Text = "my password is abc"; await Click(v, "facts.add");
            Assert.Single(facts.All); Assert.Contains(L10n.Tr("app.memory.secret"), Texts(v)); Assert.DoesNotContain("abc", string.Join(" ", log.Read(log.Days[0]).Select(e => e.Text)));
            log.Write(LogKind.Step, "Click Save"); await Ui.Settle(); Lay(v); Assert.Contains("Click Save", Texts(v));
            await Click(v, "copies.make"); var copy = Assert.Single(copies.All); Lay(v);
            await Click(v, "copies.restore." + copy.Name); Assert.Equal(0, restarts); Lay(v);
            foreach (var language in new[] { InterfaceLanguage.Polish, InterfaceLanguage.English }) { L10n.SetSelection(language); await Ui.Settle(); Lay(v, 640); CheckShown(v, 640, $"control {language}"); }
            await Click(v, "copies.yes"); Assert.Equal(1, restarts); Assert.True(File.Exists(Path.Combine(folder.FullName, "Backups", "restore.txt")));
            await Click(v, "facts.forget." + fact.Id); Assert.Empty(facts.All); Lay(v);
            await Click(v, "log.clear"); Assert.NotEmpty(log.Days); Lay(v); await Click(v, "log.clear.yes"); Assert.Empty(log.Days);
            v.Detach();
        }
        finally { folder.Delete(true); }
    });

    [Fact] public void AppsAreChosenForNotifications() => Ui.Run(async b =>
    {
        const string discord = "notices.com.squirrel.Discord.Discord";
        var v = new SettingsView(b.Services);
        v.Select(SettingsSection.Behavior);
        await Ui.Settle(); Lay(v);
        Assert.False(b.Settings.ReadNotifications); Assert.DoesNotContain("WhatsApp", Texts(v));
        await Turn(v, "notices.on");
        Assert.Equal([new("com.squirrel.Discord.Discord", "Discord")], b.Settings.WatchedApps); // Only private messages, only in the bar.
        await Turn(v, discord + ".aloud"); await Turn(v, "notices.wa"); await Turn(v, "notices.wa.phone");
        Assert.Equal([new("com.squirrel.Discord.Discord", "Discord", Aloud: true), new("wa", "WhatsApp", Phone: true)], b.Settings.WatchedApps);
        foreach (var language in new[] { InterfaceLanguage.Polish, InterfaceLanguage.English }) { L10n.SetSelection(language); await Ui.Settle(); Lay(v, 640); CheckShown(v, 640, $"notices {language}"); }
        await Turn(v, discord); Assert.Equal(["wa"], b.Settings.WatchedApps.Select(a => a.Id));
        b.Notices.Access = NoticeAccess.Denied; await b.Notices.RefreshAsync(); await Ui.Settle();
        await Click(v, "notices.windows"); Assert.Equal(["ms-settings:privacy-notifications"], b.Links);
        v.Detach();
    });

    [Fact] public void WhatWasLearnedCanBeSeenAndForgotten() => Ui.Run(async b =>
    {
        var folder = Directory.CreateTempSubdirectory("hyperglide-learned-");
        try
        {
            var m = new InterfaceMemory(Path.Combine(folder.FullName, "i.bin"), x => x, x => x, () => b.Services.Settings.LearnInterfaces);
            foreach (var app in new[] { "editor", "player" })
            {
                UIElementInfo more = new() { Id = 1, Role = "AXButton", Label = "More" }, export = new() { Id = 2, Role = "AXMenuItem", Label = "Export", Layer = ElementLayer.Menu };
                var before = new ScreenObservation { AppName = app, AppId = app, Elements = [more] };
                for (int i = 0; i < 2; i++) m.Learn([new AgentAction.Click(new Target.Element(1))], before, before with { Elements = [more, export] });
            }
            var v = new SettingsView(b.Services with { Interfaces = m });
            v.Select(SettingsSection.Behavior);
            await Ui.Settle(); Lay(v);
            Assert.Contains(L10n.Format("settings.learning.stored", 2, 2), Texts(v));
            await Click(v, "learning.show");
            Assert.Contains("More → Export", Texts(v));
            foreach (var language in new[] { InterfaceLanguage.Polish, InterfaceLanguage.English })
            {
                L10n.SetSelection(language);
                await Ui.Settle(); Lay(v, 640);
                CheckShown(v, 640, $"learned {language}");
            }
            await Click(v, "learning.forget.editor");
            Assert.Equal(["player"], m.Places.Select(p => p.Name));
            await Click(v, "learning.forget");
            Assert.Empty(m.Places);
            Assert.Contains(L10n.Tr("settings.learning.empty"), Texts(v));
            Assert.True(b.Services.Settings.LearnInterfaces);
            await Turn(v, "behavior.learning");
            Assert.False(b.Services.Settings.LearnInterfaces);
            v.Detach();
        }
        finally { folder.Delete(true); }
    });

    [Fact] public void RecordingConsentsAndTheBarsLookCanBeChanged() => Ui.Run(async b =>
    {
        bool hybrid = true, bar = false, shelf = false, animates = false;
        var v = new SettingsView(b.Services with { Bar = new(() => hybrid, x => hybrid = x, () => bar, x => bar = x, () => shelf, x => shelf = x, () => animates, x => animates = x) });
        v.Select(SettingsSection.Behavior);
        await Ui.Settle(); Lay(v);
        Assert.Contains(L10n.Tr("settings.behavior.recording_show_bar_footer_off"), Texts(v));
        await Turn(v, "behavior.capture_bar"); await Turn(v, "behavior.capture_shelf"); await Turn(v, "behavior.animations"); Lay(v);
        Assert.True(bar && shelf && hybrid && animates);
        Assert.Contains(L10n.Tr("settings.behavior.recording_show_bar_footer_on"), Texts(v));
        Assert.Contains(L10n.Tr("settings.behavior.recording_notes_footer_on"), Texts(v));
        foreach (var language in new[] { InterfaceLanguage.Polish, InterfaceLanguage.English })
            foreach (bool on in new[] { false, true })
            {
                (bar, shelf) = (on, on);
                L10n.SetSelection(language);
                await Ui.Settle(); Lay(v, 640);
                CheckShown(v, 640, $"recording {language} {on}");
            }
        v.Detach();
    });
    [Fact] public void TheSphereIsSwitchedOnAndSetUp() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services);
        v.Select(SettingsSection.Behavior);
        await Ui.Settle(); Lay(v);
        Assert.False(b.Settings.ShowSphere); // Off until the user wants it.
        Assert.DoesNotContain(L10n.Tr("settings.sphere.side"), Texts(v));
        await Turn(v, "sphere.on"); await Ui.Settle(); Lay(v);
        Assert.True(b.Settings.ShowSphere);
        await Turn(v, "sphere.stays");
        Assert.True(b.Settings.SphereStays);
        foreach (var language in new[] { InterfaceLanguage.Polish, InterfaceLanguage.English })
        {
            L10n.SetSelection(language);
            await Ui.Settle(); Lay(v, 640);
            Assert.Contains(L10n.Tr("settings.sphere.side"), Texts(v));
            CheckShown(v, 640, $"sphere {language}");
        }
        v.Detach();
    });
    [Fact] public void TheInterfaceIsChosen() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services);
        v.Select(SettingsSection.Behavior);
        await Ui.Settle(); Lay(v);
        Assert.Equal(InterfaceMode.Bar, b.Settings.Interface); // As before, until the user picks the other.
        Assert.Contains(L10n.Tr("settings.behavior.bar_position"), Texts(v));
        Find<RadioButton>(v, "interface.mode.Avatar")!.IsChecked = true;
        await Ui.Settle(); Lay(v);
        Assert.Equal(InterfaceMode.Avatar, b.Settings.Interface);
        Assert.Contains(L10n.Tr("settings.sphere.side"), Texts(v));
        Assert.Null(Find<System.Windows.Controls.Primitives.ToggleButton>(v, "sphere.on"));
        Assert.DoesNotContain(L10n.Tr("settings.behavior.bar_position"), Texts(v));
        await Turn(v, "sphere.stays");
        Assert.False(b.Settings.AvatarStays); // On at first; the other mode keeps its own.
        Assert.False(b.Settings.SphereStays);
        foreach (var language in new[] { InterfaceLanguage.Polish, InterfaceLanguage.English })
        {
            L10n.SetSelection(language);
            await Ui.Settle(); Lay(v, 640);
            CheckShown(v, 640, $"interface {language}");
        }
        Find<RadioButton>(v, "interface.mode.Bar")!.IsChecked = true;
        await Ui.Settle(); Lay(v);
        Assert.Equal((InterfaceMode.Bar, false), (b.Settings.Interface, b.Settings.ShowSphere));
        v.Detach();
    });
    [Fact] public void ATestCallIsMadeAndItsOutcomeShown() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services);
        v.Select(SettingsSection.Phone);
        await Ui.Settle(); Lay(v);
        Assert.False(Find<Button>(v, "phone.call")!.IsEnabled);
        b.Calls.SavePassword("x"); await Ui.Settle(); Lay(v);
        await Click(v, "phone.call"); Lay(v);
        Assert.Equal(1, b.Calls.Calls);
        await Click(v, "phone.call.stop"); Lay(v);
        Assert.Contains(L10n.Tr("settings.calls.result.cancelled"), Texts(v));
        foreach (var result in Enum.GetValues<CallResult>())
        {
            b.Calls.Put(CallPhase.Idle, result); await Ui.Settle(); Lay(v, 640);
            Assert.DoesNotContain("settings.calls.", Texts(v));
            CheckShown(v, 640, "call " + result);
        }
        await Turn(v, "phone.call.talk"); Lay(v, 640);
        Assert.True(b.Settings.TalkInCalls); Assert.Contains(L10n.Tr("settings.calls.talk_model"), Texts(v)); Assert.Null(Find<CheckBox>(v, "phone.call.code.first"));
        await Click(v, "phone.call.now"); Assert.Equal((1, 1), (b.Calls.Talks, b.Calls.Calls)); b.Calls.HangUp(); await Ui.Settle(); Lay(v);
        await Turn(v, "phone.call.receive"); Assert.True(b.Settings.ReceiveCalls);
        foreach (var state in Enum.GetValues<CallReception>())
        {
            b.Calls.Reception = state; b.Calls.HangUp(); await Ui.Settle(); Lay(v, 640);
            Assert.DoesNotContain("settings.calls.", Texts(v)); CheckShown(v, 640, "reception " + state);
            if (state != CallReception.Off) Assert.Contains(L10n.Tr("settings.calls.reception." + state.ToString().ToLowerInvariant()), Texts(v));
        }
        var digits = Get<PasswordBox>(v, "phone.call.code");
        digits.Password = "12"; await Ui.Settle(); await Click(v, "phone.call.code.save"); Assert.Contains("digits", Texts(v));
        Assert.Same(digits, Get<PasswordBox>(v, "phone.call.code")); // Typing goes on in the same field.
        digits.Password = "2580"; await Ui.Settle(); await Click(v, "phone.call.code.save"); Lay(v, 640);
        Assert.Equal(("2580", ""), (b.Calls.Code, digits.Password)); await Turn(v, "phone.call.code.first"); Assert.True(b.Settings.CallCodeFirst); Lay(v, 640);
        Assert.DoesNotContain("settings.calls.", Texts(v)); CheckShown(v, 640, "talk");
        await Turn(v, "alerts.on"); Assert.True(b.Settings.PhoneAlerts); Lay(v, 640);
        Assert.True(b.Settings.CallOnlyWhenAsked); await Turn(v, "alerts.asked"); Assert.False(b.Settings.CallOnlyWhenAsked); Lay(v, 640); CheckShown(v, 640, "asked");
        b.Phone.CanNotify = true; b.Phone.Put(new(PhonePhase.Ready, "dom", true)); await Ui.Settle(); Lay(v, 640);
        Assert.NotNull(Find<Button>(v, "alerts.test")); Assert.DoesNotContain("settings.alerts.", Texts(v)); CheckShown(v, 640, "alerts");
        async Task Issue(string link, string state, string key) // Never a request from here: only what is shown.
        {
            (b.Settings.WatchedIssue, b.Settings.WatchedIssueState) = (link, state);
            b.Phone.Put(new(PhonePhase.Ready, "dom", true)); await Ui.Settle(); Lay(v, 640);
            Assert.Contains(L10n.Tr(key).Split('{')[0], Texts(v)); CheckShown(v, 640, key);
        }
        const string Link = "https://github.com/owner/repo/issues/7";
        await Issue("https://example.com/7", "", "settings.alerts.issue_wrong");
        await Issue(Link, "", "settings.alerts.issue_waiting");
        await Issue(Link, Link + "  2026-12-24T00:00:00.0000000+00:00", "settings.alerts.issue_missing");
        await Issue(Link, Link + " owner 2026-12-24T00:00:00.0000000+00:00", "settings.alerts.issue_on");
        await Click(v, "phone.sip.forget"); Assert.Equal("", b.Calls.Password);
    });

    [Fact] public void TheMailboxIsSetUpConnectedAndDisconnected() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services);
        v.Select(SettingsSection.Phone); await Ui.Settle(); Lay(v, 640);
        Assert.Contains(MailAccount.Address, Texts(v)); Assert.Null(Find<Button>(v, "mail.connect")); CheckShown(v, 640, "mail off");
        Get<TextBox>(v, "mail.id").Text = "1"; await Ui.Settle(); await Click(v, "mail.save"); Assert.Contains("client id", Texts(v));
        var secret = Get<PasswordBox>(v, "mail.secret");
        Get<TextBox>(v, "mail.id").Text = "12345"; secret.Password = "hidden"; await Ui.Settle(); await Click(v, "mail.save"); Lay(v, 640);
        Assert.Equal(("12345", "hidden"), b.Mail.Client); Assert.Equal("", secret.Password); // Neither is shown again.
        await Click(v, "mail.connect"); Assert.Equal(1, b.Mail.Connects); Lay(v, 640); CheckShown(v, 640, "mail connecting");
        await Click(v, "mail.cancel"); Lay(v, 640);
        b.Mail.Put(MailPhase.Expired, "expired"); await Ui.Settle(); Lay(v, 640); Assert.Contains("expired", Texts(v));
        b.Mail.Put(MailPhase.Ready); await Ui.Settle(); Lay(v, 640); Assert.Contains(L10n.Tr("settings.mail.ready"), Texts(v)); CheckShown(v, 640, "mail ready");
        await Click(v, "mail.disconnect"); Lay(v, 640); await Click(v, "mail.forget"); Lay(v, 640);
        Assert.False(b.Mail.HasClient); Assert.DoesNotContain("settings.mail.", Texts(v));
        v.Detach();
    });

    [Fact] public void ThePhoneIsTurnedOnPairedAndRemoved() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services);
        v.Select(SettingsSection.Phone);
        await Ui.Settle(); Lay(v);
        Assert.Null(Find<Button>(v, "phone.code"));
        await Turn(v, "phone.on"); Lay(v);
        Assert.Contains(L10n.Tr("settings.phone.phase.signedout"), Texts(v));
        await Click(v, "phone.check"); Assert.Equal(1, b.Phone.Checks);
        foreach (var phase in Enum.GetValues<PhonePhase>())
        {
            b.Phone.Put(new(phase)); await Ui.Settle(); Lay(v, 640);
            Assert.DoesNotContain("settings.phone.", Texts(v));
            CheckShown(v, 640, "phone " + phase);
        }
        b.Phone.Put(new(PhonePhase.Ready, "dom")); await Ui.Settle(); Lay(v);
        await Click(v, "phone.code"); Lay(v);
        Assert.Contains("ABCD-2345", Texts(v));
        b.Phone.Put(new(PhonePhase.Ready, "dom", true, true)); await Ui.Settle(); Lay(v);
        Assert.DoesNotContain("ABCD-2345", Texts(v)); // Used up.
        await Click(v, "phone.hangup"); Assert.False(b.Phone.Status.IsConnected); Lay(v);
        await Click(v, "phone.unpair"); Assert.False(b.Phone.Status.IsPaired);
        v.Detach();
    });
    [Fact] public void SectionsStepAndHaveTheirNumbers()
    {
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 0, null, null], SettingsSections.All.Select(s => s.ShortcutNumber()));
        Assert.Equal((SettingsSection?)SettingsSection.Voice, SettingsSections.ForNumber(2));
        Assert.Equal((SettingsSection?)SettingsSection.Permissions, SettingsSections.ForNumber(0)); Assert.Null(SettingsSections.ForNumber(-1)); Assert.Null(SettingsSections.ForNumber(10));
        Assert.Equal(SettingsSection.Ai, SettingsSection.Ai.Stepped(-1));
        Assert.Equal(SettingsSection.About, SettingsSection.About.Stepped(1));
        Assert.All(SettingsSections.All, s => { Assert.NotEqual("", s.Glyph()); Assert.DoesNotContain("settings.", s.Title() + s.Subtitle()); });
    }
    [Fact] public void AScreenReaderCanSwitchSections() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services);
        Lay(v);
        ((ISelectionItemProvider)new RadioButtonAutomationPeer(Get<RadioButton>(v, "section.Voice")).GetPattern(PatternInterface.SelectionItem)).Select();
        await Ui.Settle();
        Assert.Equal(SettingsSection.Voice, v.Selected);
        v.Detach();
    });
    [Fact] public void LeavingAsksFirstAndTheAnswerCounts() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services);
        v.Center.Inspect("openai");
        v.Center.Draft.KeyText = "k";
        v.Select(SettingsSection.Voice);
        await Ui.Settle();
        Assert.Equal((true, SettingsSection.Ai), (v.Dialogs.IsOpen, v.Selected));
        await Click(v, "dialog.cancel");
        Assert.Equal((false, "k"), (v.Dialogs.IsOpen, v.Center.Draft.KeyText));
        v.Select(SettingsSection.Voice);
        await Ui.Settle();
        await Click(v, "dialog.confirm");
        Assert.Equal((SettingsSection.Voice, ""), (v.Selected, v.Center.Draft.KeyText));
        v.Detach();
    });
    [Fact] public void ChangingTheSectionOrClosingEndsRecording() => Ui.Run(b =>
    {
        b.Shortcuts.Start();
        var v = new SettingsView(b.Services, SettingsSection.Shortcuts);
        b.Shortcuts.BeginRecording(ShortcutRole.Glide);
        v.Select(SettingsSection.Voice);
        Assert.False(b.HotKeys.Suspended);
        b.Shortcuts.BeginRecording(ShortcutRole.Glide);
        v.Detach();
        Assert.False(b.HotKeys.Suspended);
    });
    [Fact] public void TheLanguageChangesInPlace() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services, SettingsSection.Behavior);
        Lay(v);
        Assert.Contains("Mouse speed", Texts(v));
        L10n.SetSelection(InterfaceLanguage.Polish);
        await Ui.Settle(); Lay(v);
        Assert.Contains("Szybkość kursora", Texts(v));
        Assert.DoesNotContain("Mouse speed", Texts(v));
        Assert.Equal(SettingsSection.Behavior, v.Selected);
        v.Detach();
    });
    [Fact] public void SwitchesWriteTheSettingsAtOnceAndFollowThem() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services, SettingsSection.Behavior);
        Lay(v);
        List<(string Id, Func<bool> Value)> all =
        [
            .. All(v).OfType<CheckBox>().Select(c => (AutomationProperties.GetAutomationId(c), (Func<bool>)(() => c.IsChecked == true))),
        ];
        Assert.True(all.Count >= 8);
        var draft = b.Settings.MakeDraft();
        foreach (var (id, value) in all) { bool was = value(); await Turn(v, id); Assert.Equal(!was, value()); }
        Assert.NotEqual((draft.ConfirmEveryChange, draft.PauseOnUserInput, draft.InstantCommands, draft.PresentationMode, draft.DismissOnMouseMove, draft.CropScreenshotsToWindow),
            (b.Settings.ConfirmEveryChange, b.Settings.PauseOnUserInput, b.Settings.InstantCommands, b.Settings.PresentationMode, b.Settings.DismissOnMouseMove, b.Settings.CropScreenshotsToWindow));
        Assert.True(b.Login.IsEnabled);
        Assert.Equal((true, false, true), (b.Settings.ConfirmEveryChange, b.Settings.PauseOnUserInput, b.Settings.PresentationMode));
        v.Detach();
    });
    [Fact] public void ASavedKeyIsNowhereInTheWindow() => Ui.Run(async b =>
    {
        b.Keys.Save("sk-very-secret", "openai", ModelPreset.Openai.BaseURL);
        var v = new SettingsView(b.Services);
        v.Center.Inspect("openai");
        Lay(v); await Ui.Settle(); Lay(v);
        Assert.DoesNotContain("very-secret", Texts(v));
        Assert.All(All(v).OfType<PasswordBox>(), p => Assert.Equal("", p.Password));
        Assert.All(All(v).OfType<TextBox>(), t => Assert.DoesNotContain("very-secret", t.Text));
        Assert.All(All(v).OfType<FrameworkElement>(), e => Assert.DoesNotContain("very-secret", AutomationProperties.GetName(e) + AutomationProperties.GetHelpText(e) + e.ToolTip));
        v.Detach();
    });
    [Fact] public void TheObsPasswordGoesOnlyToTheSecretStore() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services, SettingsSection.Behavior);
        Lay(v);
        var field = All(v).OfType<PasswordBox>().Single();
        field.Password = "obs-pass"; await Ui.Settle();
        await Click(v, "obs.save");
        Assert.Equal("obs-pass", b.Vault.Values[ObsConnection.SecretName]);
        Assert.DoesNotContain("obs-pass", b.Settings.ObsAddress + Texts(v));
        v.Detach();
        var again = new SettingsView(b.Services, SettingsSection.Behavior);
        Lay(again);
        Assert.Equal("", All(again).OfType<PasswordBox>().Single().Password);
        again.Detach();
    });
    [Fact] public void ACommandIsTurnedOffOnAndConflictsAreAskedAbout() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services, SettingsSection.Commands);
        var hide = Commands.CommandCatalog.Groups.SelectMany(g => g.Variants).First(x => x.Entries.Any(e => e.Id == "hideBar"));
        var on = "command.on." + hide.Family;
        await Turn(v, on);
        Assert.Contains(hide.Family, b.Settings.DisabledCommands);
        var phrase = hide.Entries[0].Phrase;
        b.Settings.CommandAliases = [new() { Phrase = phrase, TargetId = "agent", Instruction = "x" }];
        await Turn(v, on);
        Assert.True(v.Dialogs.IsOpen);
        Assert.Contains(hide.Family, b.Settings.DisabledCommands);
        await Click(v, "dialog.confirm");
        Assert.DoesNotContain(hide.Family, b.Settings.DisabledCommands);
        Assert.Empty(b.Settings.CommandAliases);
        v.Detach();
    });
    [Fact] public void AnOwnPhraseIsAddedOnlyWhenItIsAllowed() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services, SettingsSection.Commands);
        await Click(v, "commands.add");
        Assert.False(Get<Button>(v, "editor.save").IsEnabled);
        Get<TextBox>(v, "alias.phrase").Text = "stop";
        Assert.False(Get<Button>(v, "editor.save").IsEnabled); // What stops a task can't be taken.
        Get<TextBox>(v, "alias.phrase").Text = "myśl mocniej";
        await Click(v, "editor.save");
        Assert.Equal("myśl mocniej", Assert.Single(b.Settings.CommandAliases).Phrase);
        Assert.False(v.Dialogs.IsOpen);
        v.Detach();
    });
    [Fact] public void VoiceModelsAreDownloadedCancelledAndChosen() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services, SettingsSection.Transcription);
        Lay(v);
        var get = All(v).OfType<Button>().Select(AutomationProperties.GetAutomationId).First(i => i.Contains("WhisperTurbo"));
        await Click(v, get);
        Assert.Equal((VoiceModelPhase.Downloading, VoiceAccuracy.WhisperTurbo), (b.VoiceModels.State(VoiceAccuracy.WhisperTurbo).Phase, b.Settings.VoiceAccuracy));
        Assert.Contains("42", Texts(v));
        v.Detach();
    });
    [Fact] public void JarvisIsTurnedOnDownloadedAndHeard() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services, SettingsSection.Voice);
        Lay(v);
        b.Jarvis.Waits = true;
        await Turn(v, "voice.jarvis");
        Assert.True(b.Settings.JarvisMode && b.Settings.SpeakReplies);
        Lay(v);
        Assert.Contains("42", Texts(v));
        Assert.Equal(0, b.Jarvis.Tests);
        b.Jarvis.CancelDownload();
        b.Jarvis.Waits = false;
        await Ui.Settle(); Lay(v);
        await Click(v, "voice.jarvis.download");
        Assert.Equal(1, b.Jarvis.Tests); // He introduces himself.
        await Ui.Settle(); Lay(v);
        await Click(v, "voice.jarvis.test");
        Assert.Equal(2, b.Jarvis.Tests);
        v.Detach();
    });
    [Fact] public void ReadingRepliesAloudFetchesTheVoiceOfJarvis() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services, SettingsSection.Voice);
        Lay(v);
        await Turn(v, "voice.speak");
        Assert.True(b.Settings is { SpeakReplies: true, JarvisMode: false, AnswersAsJarvis: true });
        Assert.True(b.Settings.AgentSettings().JarvisMode); // The model has to write for an English voice.
        Assert.Equal((VoiceModelPhase.Ready, 1), (b.Jarvis.State.Phase, b.Jarvis.Tests));
        v.Detach();
    });
    [Fact] public void HandsFreeIsSwitchedOnInVoice() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services, SettingsSection.Voice);
        Lay(v);
        Assert.DoesNotContain(L10n.Tr("settings.wake.sensitivity"), Texts(v));
        await Turn(v, "voice.wake");
        await Turn(v, "voice.wake.confirm");
        Assert.True(b.Settings.WakeWord && b.Settings.ConfirmByVoice);
        Assert.Equal(WakeSensitivity.Normal, b.Settings.WakeSensitivity);
        Lay(v);
        Assert.Contains(L10n.Tr("settings.wake.sensitivity"), Texts(v));
        v.Detach();
    });
    [Fact] public void SwitchingOnOnlyMyVoiceRecordsASampleFirst() => Ui.Run(async b =>
    {
        var v = new SettingsView(b.Services, SettingsSection.Voice);
        Lay(v);
        await Turn(v, "voice.owner");
        Lay(v);
        Assert.False(b.Settings.OnlyMyVoice); // Not before there is a voice to know.
        Assert.Contains(L10n.Tr("settings.owner.text"), Texts(v));
        await Click(v, "voice.owner.cancel");
        Lay(v);
        Assert.DoesNotContain(L10n.Tr("settings.owner.text"), Texts(v));
        v.Detach();

        var sample = new VoiceSample(b.Owner, b.Settings, () => PermissionState.Granted, (_, _) => Task.CompletedTask);
        b.Owner.Recording.SetResult(VoiceSampleResult.SeveralVoices);
        await sample.StartAsync();
        Assert.False(b.Settings.OnlyMyVoice);
        Assert.Equal(L10n.Tr("settings.owner.result.several"), sample.Message);
        b.Owner.Recording = new();
        b.Owner.Recording.SetResult(VoiceSampleResult.Saved);
        await sample.StartAsync();
        Assert.True(b.Settings.OnlyMyVoice);
        sample.Turn(false);
        sample.Turn(true); // The sample is there already.
        Assert.True(b.Settings.OnlyMyVoice && sample.Phase == VoiceSamplePhase.Idle);
    });
    [Fact] public void LicensesAreInsideTheProgram() => Ui.Run(async b =>
    {
        foreach (var (file, _) in Licenses.Documents) { Assert.False(string.IsNullOrWhiteSpace(Licenses.Read(file))); Assert.NotNull(Licenses.PathOf(file)); }
        Assert.Null(Licenses.Read("nothing"));
        Assert.Contains("Glide contributors", Licenses.Read("LICENSE"));
        var v = new SettingsView(b.Services, SettingsSection.About);
        Lay(v, 640); Assert.Contains("unofficial Windows port", Texts(v)); CheckShown(v, 640, "about");
        await Click(v, "about.licenses");
        Assert.Contains("MIT License", Get<TextBox>(v, "licenses.text").Text);
        await Click(v, "licenses.close");
        Assert.False(v.Dialogs.IsOpen);
        v.Detach();
    });

    [GeneratedRegex("<PackageReference Include=\"([^\"]+)\" Version=\"([^\"]+)\"")] private static partial Regex Package();
    [Fact] public void EveryPackageOfTheProgramIsInTheNoticesWithItsVersion()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Hyperglide.slnx"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        var notices = Licenses.Read("THIRD_PARTY_NOTICES.md")!.Split('\n');
        var packages = Directory.GetDirectories(Path.Combine(root, "src")).SelectMany(d => Directory.GetFiles(d, "*.csproj")).SelectMany(f => Package().Matches(File.ReadAllText(f)).Select(m => (m.Groups[1].Value, m.Groups[2].Value))).Distinct().ToList();
        Assert.NotEmpty(packages);
        Assert.All(packages, p => Assert.Contains(notices, l => l.Contains(p.Item1) && l.Contains(p.Item2)));
    }

    // ---- Setup

    [Theory]
    [InlineData(InterfaceLanguage.English)] [InlineData(InterfaceLanguage.Polish)]
    public void EverySetupStepIsNamedTranslatedAndFits(InterfaceLanguage language) => Ui.Run(async b =>
    {
        L10n.SetSelection(language);
        b.Shortcuts.Start();
        foreach (var p in Enum.GetValues<OnboardingPage>())
        {
            var v = new OnboardingView(b.Services, p);
            Lay(v, 560); await Ui.Settle(); Lay(v, 560);
            CheckShown(v, 560, $"{p} {language}");
            v.Detach();
        }
    });
    [Fact] public void SetupWithoutAiGoesThroughAndIsRememberedAsSkipped() => Ui.Run(async b =>
    {
        b.Shortcuts.Start();
        var v = new OnboardingView(b.Services);
        bool finished = false; v.Finished += () => finished = true;
        await Click(v, "onboarding.next");
        Assert.Equal(OnboardingPage.Ai, v.Page);
        Assert.False(Get<Button>(v, "onboarding.next").IsEnabled);
        await Click(v, "onboarding.skip");
        Assert.Equal((OnboardingPage.Microphone, AIActivationState.Skipped), (v.Page, b.Settings.AiActivationState));
        Assert.Equal(OnboardingPage.Microphone, OnboardingView.Resume(b.Settings)); // Closed here, it goes on here.
        await Click(v, "onboarding.next");
        b.HotKeys.Down[ShortcutRole.Glide]();
        await Ui.Settle(); Lay(v);
        Assert.Contains(L10n.Tr("onboarding.shortcut.worked"), Texts(v));
        await Click(v, "onboarding.next");
        Assert.False(b.Settings.HasCompletedOnboarding);
        await Click(v, "onboarding.next");
        Assert.True(finished && b.Settings.HasCompletedOnboarding);
        Assert.Equal(OnboardingPage.Welcome, OnboardingView.Resume(b.Settings));
        v.Detach();
    });
    [Fact] public void SetupChecksOnlyAnInstalledClaudeAndNeverActivatesByItself() => Ui.Run(async b =>
    {
        var v = new OnboardingView(b.Services, OnboardingPage.Ai);
        await Ui.Settle();
        Assert.Equal(0, b.ClaudeChecks);
        v.Detach();
        b.Installed = ["claude"];
        v = new(b.Services, OnboardingPage.Ai);
        await Ui.Settle();
        Assert.Equal((1, AIActivationState.Unconfigured), (b.ClaudeChecks, b.Settings.AiActivationState));
        v.Detach();
    });
    [Fact] public void AnEditedProviderInSetupIsAskedAboutBeforeSkipping() => Ui.Run(async b =>
    {
        var v = new OnboardingView(b.Services, OnboardingPage.Ai);
        v.Center.Inspect("openai");
        v.Center.Draft.KeyText = "k";
        await Click(v, "onboarding.skip");
        Assert.Equal((OnboardingPage.Ai, AIActivationState.Unconfigured), (v.Page, b.Settings.AiActivationState));
        await Click(v, "dialog.cancel");
        Assert.Equal("k", v.Center.Draft.KeyText);
        Assert.True(v.Center.SaveAndUse(), v.Center.SaveError);
        await Ui.Settle(); Lay(v);
        Assert.True(Get<Button>(v, "onboarding.next").IsEnabled);
        v.Detach();
    });
    [Fact] public void SetupStaysWhileATaskRuns() => Ui.Run(async b =>
    {
        b.Models.IsActivationBusy = () => true;
        var v = new OnboardingView(b.Services, OnboardingPage.Ai);
        await Click(v, "onboarding.skip");
        Assert.Equal(OnboardingPage.Ai, v.Page);
        Assert.Contains(L10n.Tr("local_cmd.busy_task"), Texts(v));
        v.Detach();
    });

    private sealed class DemoCards(FeatureCard card) : IFeatureCards { public IReadOnlyList<FeatureCard> Cards => [card]; public event Action? Changed; public void Raise() => Changed?.Invoke(); }
    [Fact] public void ThePartsOfTheAssistantAreDrawnFromTheirCards() => Ui.Run(async b =>
    {
        string text = "x"; int deleted = 0;
        var card = new FeatureCard("demo", "Demo", "What it does", [new FeatureRow.Info("i", "State", "fine"), new FeatureRow.Toggle("t", "Switch", null, () => true, _ => { }),
            new FeatureRow.Choice("c", "Pick", null, ["a", "b"], () => 1, _ => { }), new FeatureRow.Edit("e", "Text", null, () => text, t => text = t, true), new FeatureRow.Entry("n", "Entry", "of today", [new("del", "Delete", () => deleted++, true)])]);
        var v = new SettingsView(b.Services with { Features = new DemoCards(card) }); v.Select(SettingsSection.Assistant); await Ui.Settle(); Lay(v);
        Assert.Contains("What it does", Texts(v)); Assert.Contains("fine", Texts(v)); Assert.Contains("of today", Texts(v));
        Get<TextBox>(v, "demo.e").Text = "new"; await Ui.Settle(); Assert.Equal("x", text);
        await Click(v, "demo.e.save"); Assert.Equal("new", text);
        await Click(v, "demo.n.del"); Assert.Equal(1, deleted);
        v.Detach();
    });
}
