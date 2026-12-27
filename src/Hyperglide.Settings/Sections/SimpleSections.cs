using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Hyperglide.Backends;
using Hyperglide.Core;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Sections;

internal sealed class ShortcutsSection(SettingsContext context) : Section(context)
{
    public override FrameworkElement Build(Live l)
    {
        var s = Settings;
        FrameworkElement Fixed(string key, string keys) => l.Row(() => L10n.Tr(key), Ui.Keycap(keys));
        return Ui.Stack(
            l.Card(() => L10n.Tr("settings.shortcuts.global_header"), () => L10n.Tr("settings.shortcuts.global_footer"),
                ShortcutRow.Create(l, Services.Shortcuts, ShortcutRole.Glide, () => L10n.Tr(s.PushToTalk ? "settings.shortcuts.glide_ptt" : "settings.shortcuts.glide_bar")),
                ShortcutRow.Create(l, Services.Shortcuts, ShortcutRole.Conversation, () => L10n.Tr("settings.shortcuts.conversation")),
                ShortcutRow.Create(l, Services.Shortcuts, ShortcutRole.Mute, () => L10n.Tr("menu.mute")),
                ShortcutRow.Create(l, Services.Shortcuts, ShortcutRole.Halt, () => L10n.Tr("menu.halt")),
                ShortcutRow.Create(l, Services.Shortcuts, ShortcutRole.AstraClip, () => L10n.Tr("settings.shortcuts.astra_clip"))),
            l.Card(() => L10n.Tr("settings.shortcuts.in_bar_header"), null,
                Fixed("settings.shortcuts.in_bar.settings", "Ctrl+,"), Fixed("settings.shortcuts.in_bar.conversation", "Ctrl+D"), Fixed("settings.shortcuts.in_bar.cancel", "Esc")));
    }
    public override void Dispose() => Services.Shortcuts.EndRecording();
}

/// <summary>A button that records the next combination, quick picks and, where allowed, Off. A taken or duplicate combination
/// is refused, the old one keeps working, and the reason shows under the row.</summary>
internal static class ShortcutRow
{
    public static FrameworkElement Create(Live l, ShortcutCenter center, ShortcutRole role, Func<string> title)
    {
        bool Recording() => center.RecordingRole == role;
        string Current() => center.Combo(role)?.DisplayName ?? L10n.Tr("settings.shortcuts.recorder.off");
        var record = l.Button(() => !Recording() ? Current() : center.HeldModifiers == 0 ? L10n.Tr("settings.shortcuts.recorder.type") : center.HeldModifiers.DisplayName() + "+…",
            () => { if (Recording()) center.EndRecording(); else center.BeginRecording(role); }, id: $"shortcut.{role}", name: () => $"{title()}: {Current()}");
        record.MinWidth = 140;
        l.Do(() =>
        {
            record.Style = Ui.Style(Recording() ? "ButtonAccent" : "ButtonBase");
            record.ToolTip = L10n.Tr(Recording() ? "settings.shortcuts.recorder.help_recording" : "settings.shortcuts.recorder.help_idle");
            AutomationProperties.SetHelpText(record, (string)record.ToolTip);
        });
        record.PreviewKeyDown += (_, e) => { if (Recording()) { Handle(center, e); e.Handled = true; } };
        record.PreviewKeyUp += (_, e) => { if (Recording()) { center.SetHeldModifiers(Held()); e.Handled = true; } };
        record.LostKeyboardFocus += (_, _) => { if (Recording()) center.EndRecording(); };

        var menu = new ContextMenu { PlacementTarget = null };
        menu.Resources.MergedDictionaries.Add(Ui.Resources);
        var presets = l.Button(() => L10n.Tr("settings.shortcuts.recorder.presets"), () => { }, id: $"shortcut.{role}.presets", name: () => $"{L10n.Tr("settings.shortcuts.recorder.presets")}: {title()}");
        presets.Click += (_, _) =>
        {
            center.EndRecording();
            menu.Items.Clear();
            void Add(string text, HotKeyCombo? combo)
            {
                var item = new MenuItem { Header = text, IsEnabled = !Equals(combo, center.Combo(role)) };
                item.Click += (_, _) => center.Change(role, combo);
                menu.Items.Add(item);
            }
            foreach (var c in HotKeyCombo.Suggestions(role)) Add(c.DisplayName, c);
            if (HotKeyCombo.CanBeCleared(role)) { menu.Items.Add(new Separator()); Add(L10n.Tr("settings.shortcuts.recorder.off"), null); }
            menu.PlacementTarget = presets; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true;
        };
        var name = l.Text(title); name.VerticalAlignment = VerticalAlignment.Center;
        var problem = l.Message(() => center.Problems.GetValueOrDefault(role), () => Tone.Danger); problem.Margin = new(0, 6, 0, 0);
        return new StackPanel { Margin = Ui.RowMargin, Children = { new FitRow { Children = { name, Ui.Line(8, record, presets) } }, problem } };
    }

    private static KeyModifiers Held()
    {
        var m = Keyboard.Modifiers;
        KeyModifiers k = 0;
        if (m.HasFlag(ModifierKeys.Control)) k |= KeyModifiers.Control;
        if (m.HasFlag(ModifierKeys.Alt)) k |= KeyModifiers.Alt;
        if (m.HasFlag(ModifierKeys.Shift)) k |= KeyModifiers.Shift;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) k |= KeyModifiers.Win;
        return k;
    }
    private static void Handle(ShortcutCenter center, KeyEventArgs e)
    {
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, var k => k };
        Handle(center, key, Held());
    }
    /// <summary>Esc stops, Delete or Backspace alone switches the shortcut off, anything else is the new combination.</summary>
    internal static void Handle(ShortcutCenter center, Key key, KeyModifiers held)
    {
        if (center.RecordingRole is not { } role) return;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) { center.SetHeldModifiers(held); return; }
        if (held == 0 && key == Key.Escape) center.EndRecording();
        else if (held == 0 && key is Key.Back or Key.Delete && HotKeyCombo.CanBeCleared(role)) center.Change(role, null);
        else center.Change(role, new(KeyInterop.VirtualKeyFromKey(key), held));
    }
}

internal sealed class AstraClipsSection : Section
{
    private readonly ProviderCenter center;
    private string? problem;
    public AstraClipsSection(SettingsContext context, ProviderCenter center) : base(context)
    {
        this.center = center;
        Services.Models.ModelActivated += Clear;
    }
    public override void Dispose() => Services.Models.ModelActivated -= Clear;
    private void Clear() { problem = null; Refresh(); }

    private AstraClipSummary Summary() => AstraClipSummary.Evaluate(Settings, Services.Shortcuts);
    private static Tone ToneOf(ClipTone t) => t switch { ClipTone.Ready => Tone.Positive, ClipTone.NeedsSwitch => Tone.Accent, ClipTone.Blocked => Tone.Warning, _ => Tone.Neutral };
    public override (string, Tone)? Badge => Summary() is var s ? (s.Badge, ToneOf(s.Tone)) : null;

    public override FrameworkElement Build(Live l)
    {
        var s = Settings;
        bool Checking() => Services.Models.CheckingModelId is not null;
        string Key() => s.HotKey(ShortcutRole.AstraClip)?.DisplayName ?? L10n.Tr("settings.astra.key_fallback");
        var fix = l.Slot(() => (Summary().Fix, Checking(), L10n.Language), i => Summary().Fix is { } f && !(Checking() && f == ClipFix.SwitchToAstra)
            ? Ui.Actions(i.Button(() => L10n.Tr("settings.astra.action." + f switch { ClipFix.SwitchToAstra => "switch", ClipFix.EnableScreenshots => "screenshots", ClipFix.EnableCodexImages => "codex_images", _ => "shortcuts" }),
                () => Perform(f), f == ClipFix.SwitchToAstra ? Look.Accent : Look.Normal, id: "astra.fix")) : null);
        FrameworkElement Check(ClipCheckKind kind)
        {
            AstraClipCheck Now() => AstraClipCheck.Evaluate(s, Services.Shortcuts).First(c => c.Kind == kind);
            var value = l.Slot(() => Now(), i =>
            {
                var c = Now();
                if (kind == ClipCheckKind.Shortcut) return Ui.Line(8, Ui.Keycap(c.Value), i.Button(() => L10n.Tr("settings.astra.change_shortcut"), () => Context.Navigate(SettingsSection.Shortcuts, null), id: "astra.shortcut"));
                var t = Ui.Text(c.Value, 13, c.IsMet ? "Ink2" : "Warning");
                AutomationProperties.SetName(t, L10n.Format(c.IsMet ? "settings.astra.a11y_ok" : "settings.astra.a11y_blocked", c.Value));
                return t;
            });
            var label = l.Slot(() => (Now().IsMet, Now().Title), _ => Ui.Line(9, Now().IsMet ? Ui.Icon(Glyphs.CheckCircle, 14, "Positive") : Ui.Icon(Glyphs.Warning, 14, "Warning"), Ui.Text(Now().Title)));
            return new FitRow { Margin = Ui.RowMargin, Children = { label, value } };
        }
        return Ui.Stack(
            l.Card(null, null,
                l.Banner(() => Summary().Tone switch { ClipTone.Ready => Glyphs.Check, ClipTone.NeedsSwitch => Glyphs.Sync, ClipTone.Blocked => Glyphs.Warning, _ => Glyphs.Clip }, () => ToneOf(Summary().Tone), () => Summary().Headline, () => Summary().Detail, fix),
                SelectionStatus.Create(l, Checking, () => problem, Services.Models.CancelSelection, () => L10n.Tr("settings.astra.action.open_codex"),
                    () => { problem = null; Context.Navigate(SettingsSection.Ai, SettingsAITarget.Provider(ModelPreset.Codex.Id)); }),
                l.ToggleRow(() => L10n.Tr("settings.astra.toggle"), () => s.AstraClipConsent, v => s.AstraClipConsent = v, "astra.consent")),
            l.Card(() => L10n.Tr("settings.astra.needs_header"), null, Check(ClipCheckKind.Model), Check(ClipCheckKind.Screenshots), Check(ClipCheckKind.Images), Check(ClipCheckKind.Shortcut)),
            l.Card(() => L10n.Tr("settings.astra.how_header"), null,
                Ui.InfoRow(Glyphs.Hand, () => L10n.Tr("settings.astra.how.hold.title"), () => L10n.Format("settings.astra.how.hold.detail", Key(), AstraClipSummary.MaxSeconds), l),
                Ui.InfoRow(Glyphs.Screen, () => L10n.Tr("settings.astra.how.capture.title"), () => L10n.Tr("settings.astra.how.capture.detail"), l),
                Ui.InfoRow(Glyphs.Lock, () => L10n.Tr("settings.astra.how.privacy.title"), () => L10n.Tr("settings.astra.how.privacy.detail"), l),
                Ui.InfoRow(Glyphs.Chat, () => L10n.Tr("settings.astra.how.answer.title"), () => L10n.Tr("settings.astra.how.answer.detail"), l)));
    }
    private async void Perform(ClipFix fix)
    {
        switch (fix)
        {
            case ClipFix.EnableScreenshots: Settings.ScreenshotPolicy = ScreenshotPolicy.Auto; break;
            case ClipFix.EnableCodexImages: Settings.SetImageMode(ProviderImageMode.Automatic, ModelPreset.Codex); break;
            case ClipFix.OpenShortcuts: Context.Navigate(SettingsSection.Shortcuts, null); break;
            default:
                problem = null;
                problem = await center.SelectAsync(AppSettings.AstraClipModelId);
                if (problem is not null) Context.Announce(problem);
                Refresh();
                break;
        }
    }
}

internal static class LanguagePicker
{
    public static FrameworkElement Create(Live l, AppSettings s, string id) => l.Combo<InterfaceLanguage>(() => [new(InterfaceLanguage.System, L10n.Tr("settings.language.option.system")), new(InterfaceLanguage.Polish, "Polski"), new(InterfaceLanguage.English, "English")],
        () => s.InterfaceLanguage, v => { s.InterfaceLanguage = v; if (L10n.Selection != v) L10n.SetSelection(v); }, id);
}

/// <summary>A readiness check in progress with Cancel, or why it failed with a way to the provider.</summary>
internal static class SelectionStatus
{
    public static FrameworkElement Create(Live l, Func<bool> checking, Func<string?> problem, Action cancel, Func<string>? openTitle, Action? open) => l.Slot(() => (checking(), problem(), L10n.Language), i =>
    {
        if (checking()) return new FitRow { Margin = Ui.RowMargin, Children = { Ui.Line(9, Ui.Spinner(), Ui.Text(L10n.Tr("settings.claude.checking"), 13, "Ink2")), i.Button(() => L10n.Tr("provider.key.cancel"), cancel, id: "selection.cancel") } };
        if (problem() is not { } p) return null;
        return Ui.RowBox(Ui.Stack(i.Message(() => p, () => Tone.Warning), open is null || openTitle is null ? null : Ui.Actions(i.Button(openTitle, open, id: "selection.open"))));
    });
}

internal sealed class BehaviorSection : Section
{
    private string? loginProblem, obsMessage;
    private Tone obsTone;
    private string obsPassword = "", obsAddress;
    private bool obsHasPassword, obsUnreadable, forgotten;
    private CancellationTokenSource? obsTest;

    public BehaviorSection(SettingsContext context) : base(context)
    {
        obsAddress = Settings.ObsAddress;
        ReadObs();
        if (Services.Notices is { } n) notices = new(Settings, n, Services.OpenLink, Refresh);
    }
    private readonly NoticeCard? notices;
    public override void Dispose() { obsTest?.Cancel(); obsPassword = ""; notices?.Dispose(); }

    private int learnedRevision;
    private bool showsLearned;

    /// <summary>What was learned, by app and site, with a way to forget each.</summary>
    private StackPanel Learned(Live l, InterfaceMemory memory)
    {
        var places = memory.Places;
        void Forget(string? place) { memory.Forget(place); learnedRevision++; Refresh(); }
        var rows = Ui.Stack(l.Row(() => places.Count == 0 ? L10n.Tr("settings.learning.empty") : L10n.Format("settings.learning.stored", places.Count, places.Sum(p => p.Count)), Ui.Stack(
            places.Count == 0 ? null : l.Button(() => L10n.Tr(showsLearned ? "settings.learning.hide" : "settings.learning.show"), () => { showsLearned = !showsLearned; learnedRevision++; Refresh(); }, id: "learning.show"),
            places.Count == 0 ? null : l.Button(() => L10n.Tr("settings.learning.forget_all"), () => Forget(null), id: "learning.forget"))));
        if (showsLearned)
            foreach (var place in places)
                rows.Children.Add(l.Row(() => $"{place.Name} ({place.Count})", l.Button(() => L10n.Tr("settings.learning.forget"), () => Forget(place.Name), id: "learning.forget." + place.Name, name: () => L10n.Tr("settings.learning.forget") + " " + place.Name),
                    () => string.Join("; ", place.Examples.Select(e => (e.Name ?? L10n.Tr("settings.learning.unnamed")) + (e.Opened.Count == 0 ? "" : " → " + string.Join(", ", e.Opened))))));
        return rows;
    }

    public override FrameworkElement Build(Live l)
    {
        var s = Settings;
        FrameworkElement Toggle(string key, Func<bool> get, Action<bool> set, string id) => l.ToggleRow(() => L10n.Tr(key), get, set, id);
        return Ui.Stack(
            l.Card(() => L10n.Tr("settings.language.section_title"), () => L10n.Format("settings.language.footer", L10n.Tr(L10n.Language == "pl" ? "settings.language.name.pl" : "settings.language.name.en")),
                l.Row(() => L10n.Tr("settings.language.picker"), LanguagePicker.Create(l, s, "behavior.language"))),
            l.Card(() => L10n.Tr("settings.behavior.confirm_every_change.header"), () => L10n.Tr(s.ConfirmEveryChange ? "settings.behavior.confirm_every_change.footer_on" : "settings.behavior.confirm_every_change.footer_off"),
                Toggle("settings.behavior.confirm_every_change.toggle", () => s.ConfirmEveryChange, v => s.ConfirmEveryChange = v, "behavior.confirm")),
            notices?.Build(l),
            Services.ForgetConversations is not { } forget ? null : l.Card(() => L10n.Tr("settings.memory.header"), () => L10n.Tr("settings.memory.footer"),
                l.ToggleRow(() => L10n.Tr("settings.memory.toggle"), () => s.RememberConversations, v => s.RememberConversations = v, "behavior.memory", () => L10n.Tr("settings.memory.detail")),
                l.Row(() => L10n.Tr(forgotten ? "settings.memory.forgotten" : "settings.memory.stored"), l.Button(() => L10n.Tr("settings.memory.forget"), () => { forget(); forgotten = true; Refresh(); }, id: "behavior.forget"))),
            Services.Interfaces is not { } learned ? null : l.Card(() => L10n.Tr("settings.learning.header"), () => L10n.Tr("settings.learning.footer"),
                l.ToggleRow(() => L10n.Tr("settings.learning.toggle"), () => s.LearnInterfaces, v => s.LearnInterfaces = v, "behavior.learning", () => L10n.Tr("settings.learning.detail")),
                l.Slot(() => (learnedRevision, showsLearned, L10n.Language), i => Learned(i, learned))),
            l.Card(() => L10n.Tr("settings.interface.header"), () => L10n.Tr("settings.interface.footer"),
                l.Row(() => L10n.Tr("settings.interface.mode"), l.Segmented([InterfaceMode.Bar, InterfaceMode.Avatar], m => L10n.Tr("settings.interface." + m.ToString().ToLowerInvariant()), () => s.Interface, v => { s.Interface = v; Refresh(); }, "interface.mode"),
                    () => L10n.Tr(IsAvatar ? "settings.interface.avatar.detail" : "settings.interface.bar.detail"))),
            l.Card(() => L10n.Tr("settings.sphere.header"), () => L10n.Tr(IsAvatar ? "settings.sphere.footer_avatar" : "settings.sphere.footer"),
                l.Slot(() => (IsAvatar, L10n.Language), i => IsAvatar ? null : i.ToggleRow(() => L10n.Tr("settings.sphere.toggle"), () => s.ShowSphere, v => { s.ShowSphere = v; Refresh(); }, "sphere.on", () => L10n.Tr("settings.sphere.detail"))),
                l.Slot(() => (IsAvatar, s.ShowSphere, L10n.Language), i => IsAvatar || s.ShowSphere ? Sphere(i) : null)),
            l.Card(() => L10n.Tr("settings.behavior.startup_header"), () => L10n.Tr("settings.behavior.login_footer"),
                Toggle("settings.behavior.launch_at_login", () => { try { return Services.LoginItem.IsEnabled; } catch (Exception e) when (IsAccess(e)) { return false; } }, SetLogin, "behavior.login"),
                l.Slot(() => loginProblem, i => loginProblem is null ? null : Ui.RowBox(i.Message(() => loginProblem, () => Tone.Danger))),
                l.Slot(() => (IsAvatar, L10n.Language), i => IsAvatar ? null : i.Row(() => L10n.Tr("settings.behavior.bar_position"), i.Segmented([BarAnchor.Leading, BarAnchor.Center, BarAnchor.Trailing], a => L10n.Tr("settings.behavior.bar_position." + a.ToString().ToLowerInvariant()), () => s.BarAnchor, v => s.BarAnchor = v, "behavior.anchor")))),
            Services.Bar is not { } look ? null : l.Card(null, () => L10n.Tr("settings.behavior.bar_footer"),
                l.Row(() => L10n.Tr("settings.behavior.bar_appearance"), l.Segmented([false, true], h => L10n.Tr(h ? "settings.behavior.bar.hybrid" : "settings.behavior.bar.classic"), look.IsHybrid, v => { look.SetHybrid(v); Refresh(); }, "behavior.look")),
                l.ToggleRow(() => L10n.Tr("settings.behavior.bar_animations"), look.Animates, look.SetAnimates, "behavior.animations", () => L10n.Tr("settings.behavior.bar_animations.detail"))),
            Services.Bar is not { } capture ? null : l.Card(() => L10n.Tr("settings.behavior.recording_header"), null,
                l.ToggleRow(() => L10n.Tr("settings.behavior.recording_show_bar_toggle"), capture.ShowsBarInCapture, v => { capture.SetBarInCapture(v); Refresh(); }, "behavior.capture_bar",
                    () => L10n.Tr(capture.ShowsBarInCapture() ? "settings.behavior.recording_show_bar_footer_on" : "settings.behavior.recording_show_bar_footer_off")),
                l.ToggleRow(() => L10n.Tr("settings.behavior.recording_notes_toggle"), capture.ShowsShelfInCapture, v => { capture.SetShelfInCapture(v); Refresh(); }, "behavior.capture_shelf",
                    () => L10n.Tr(capture.ShowsShelfInCapture() ? "settings.behavior.recording_notes_footer_on" : "settings.behavior.recording_notes_footer_off"))),
            l.Card(() => L10n.Tr("settings.behavior.pointer_header"), () => L10n.Tr("settings.behavior.screenshots_footer"),
                l.Row(() => L10n.Tr("settings.behavior.mouse_speed"), l.Combo<MouseSpeed>(() => [.. Enum.GetValues<MouseSpeed>().Select(m => new Option<MouseSpeed>(m, L10n.Tr("mouse_speed." + m.ToString().ToLowerInvariant())))], () => s.MouseSpeed, v => s.MouseSpeed = v, "behavior.mouse")),
                l.Row(() => L10n.Tr("settings.behavior.screenshots"), l.Segmented([ScreenshotPolicy.Auto, ScreenshotPolicy.Always, ScreenshotPolicy.Never], p => L10n.Tr("settings.astra.value." + p.ToString().ToLowerInvariant()), () => s.ScreenshotPolicy, v => s.ScreenshotPolicy = v, "behavior.screenshots")),
                l.Row(() => L10n.Tr("settings.behavior.screenshot_width"), l.Segmented([1024, 1280, 1568], w => L10n.Format("settings.behavior.px_format", w), () => s.ScreenshotWidth, v => s.ScreenshotWidth = v, "behavior.width")),
                Toggle("settings.behavior.crop_screenshots", () => s.CropScreenshotsToWindow, v => s.CropScreenshotsToWindow = v, "behavior.crop")),
            l.Card(() => L10n.Tr("settings.behavior.task_header"), null,
                l.Row(() => L10n.Tr("settings.behavior.max_steps"), Steps(l)),
                Toggle("settings.behavior.pause_on_input", () => s.PauseOnUserInput, v => s.PauseOnUserInput = v, "behavior.pause"),
                Toggle("settings.behavior.instant_commands", () => s.InstantCommands, v => s.InstantCommands = v, "behavior.instant")),
            l.Card(() => L10n.Tr("settings.behavior.drawings_header"), () => L10n.Tr("settings.behavior.drawings_footer"),
                Toggle("settings.behavior.presentation_toggle", () => s.PresentationMode, v => s.PresentationMode = v, "behavior.presentation"),
                Toggle("settings.behavior.dismiss_on_mouse_move", () => s.DismissOnMouseMove, v => s.DismissOnMouseMove = v, "behavior.dismiss"),
                Toggle("settings.behavior.fade_drawings", () => !s.KeepAnnotations, v => s.KeepAnnotations = !v, "behavior.fade")),
            l.Card(() => L10n.Tr("settings.obs.header"), () => L10n.Tr("settings.obs.footer"), Obs(l)));
    }
    private bool IsAvatar => Settings.Interface == InterfaceMode.Avatar;
    private FrameworkElement Sphere(Live l)
    {
        var s = Settings;
        string Size(int side) => L10n.Tr("settings.sphere.side." + (side <= 220 ? "small" : side <= 300 ? "medium" : "large"));
        return Ui.Stack(
            l.Row(() => L10n.Tr("settings.sphere.side"), l.Segmented([220, 300, 420], Size, () => s.SphereSide, v => s.SphereSide = v, "sphere.side")),
            l.Row(() => L10n.Tr("settings.sphere.opacity"), l.Segmented([0.4, 0.7, 1.0], o => o.ToString("P0", L10n.Culture), () => s.SphereOpacity, v => s.SphereOpacity = v, "sphere.opacity")),
            l.ToggleRow(() => L10n.Tr("settings.sphere.stays"), () => IsAvatar ? s.AvatarStays : s.SphereStays, v => { if (IsAvatar) s.AvatarStays = v; else s.SphereStays = v; }, "sphere.stays", () => L10n.Tr("settings.sphere.stays.detail")),
            l.Row(() => L10n.Tr("settings.sphere.away"), l.Field(() => s.SphereAwayFrom, v => s.SphereAwayFrom = v, "sphere.away", () => L10n.Tr("settings.sphere.away.hint"), width: 250), () => L10n.Tr("settings.sphere.away.detail")),
            l.Row(() => L10n.Tr("settings.sphere.place"), l.Button(() => L10n.Tr("settings.sphere.place.reset"), () => { (s.SphereX, s.SphereY, s.SphereScreen) = (null, null, ""); Refresh(); },
                enabled: () => s.SphereX is not null || s.SphereScreen.Length > 0, id: "sphere.place")));
    }
    private static bool IsAccess(Exception e) => e is UnauthorizedAccessException or System.Security.SecurityException or IOException;
    private void SetLogin(bool on)
    {
        try { Services.LoginItem.IsEnabled = on; loginProblem = null; }
        catch (Exception e) when (IsAccess(e) || e is InvalidOperationException) { loginProblem = L10n.Tr("settings.behavior.login_failed"); }
        Refresh();
    }

    private FrameworkElement Steps(Live l)
    {
        var s = Settings;
        var number = l.Text(() => s.MaxStepsPerTask.ToString(L10n.Culture)); number.Width = 40; number.TextAlignment = TextAlignment.Center; number.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(number, AutomationLiveSetting.Polite);
        void Step(int by) => s.MaxStepsPerTask = Math.Clamp((s.MaxStepsPerTask + by) / 5 * 5, 5, 500);
        return Ui.Line(4, l.IconButton("\uE738", () => L10n.Tr("settings.behavior.max_steps.fewer"), () => Step(s.MaxStepsPerTask % 5 == 0 ? -5 : 0), () => s.MaxStepsPerTask > 5, "behavior.steps.fewer"), number,
            l.IconButton(Glyphs.Add, () => L10n.Tr("settings.behavior.max_steps.more"), () => Step(5), () => s.MaxStepsPerTask < 500, "behavior.steps.more"));
    }

    // ---- OBS Studio

    private void ReadObs()
    {
        try { obsHasPassword = Services.Secrets.Read(ObsConnection.SecretName) is { Length: > 0 }; obsUnreadable = false; }
        catch (Exception e) when (e is not OutOfMemoryException) { obsUnreadable = true; }
    }
    private FrameworkElement Obs(Live l)
    {
        var address = l.Field(() => obsAddress, v => { obsAddress = v; ObsEdited(); if (ObsConnection.ParseAddress(v) is not null) Settings.ObsAddress = v.Trim(); Refresh(); }, "obs.address", () => "ws://127.0.0.1:4455", mono: true, width: 250);
        var password = l.Secret(() => obsPassword, v => { obsPassword = v; ObsEdited(); Refresh(); }, "obs.password", () => L10n.Tr(obsHasPassword ? "settings.obs.password_saved" : "settings.obs.password_hint"), () => L10n.Tr("settings.obs.password"));
        password.Width = 250;
        var message = l.Message(() => obsUnreadable ? L10n.Tr("settings.obs.error.unreadable") : ObsConnection.ParseAddress(obsAddress) is null ? L10n.Tr("settings.obs.error.address") : obsMessage,
            () => obsUnreadable ? Tone.Warning : ObsConnection.ParseAddress(obsAddress) is null ? Tone.Danger : obsTone);
        message.Margin = new(0, 8, 0, 0);
        return new RowStack { Children = {
            l.Row(() => L10n.Tr("settings.obs.address"), address),
            l.Row(() => L10n.Tr("settings.obs.password"), password),
            Ui.RowBox(Ui.Stack(
                Ui.Line(8,
                    l.Button(() => L10n.Tr(obsTest is null ? "settings.obs.test" : "provider.key.cancel"), () => { if (obsTest is null) _ = TestObsAsync(); else { obsTest.Cancel(); obsTest = null; Refresh(); } }, id: "obs.test", enabled: () => ObsConnection.ParseAddress(obsAddress) is not null),
                    l.Slot(() => obsPassword.Length > 0, i => obsPassword.Length == 0 ? null : i.Button(() => L10n.Tr("settings.obs.save_password"), SaveObsPassword, Look.Accent, id: "obs.save")),
                    l.Slot(() => obsHasPassword && obsPassword.Length == 0, i => !obsHasPassword || obsPassword.Length > 0 ? null : i.Button(() => L10n.Tr("settings.obs.remove_password"), RemoveObsPassword, id: "obs.remove")),
                    l.Slot(() => obsTest is not null, _ => obsTest is null ? null : Ui.Spinner())),
                message)) } };
    }
    private void ObsEdited() { obsTest?.Cancel(); obsTest = null; obsMessage = null; }
    private void SaveObsPassword() => ChangeObs(() => Services.Secrets.Write(ObsConnection.SecretName, obsPassword), "settings.obs.password_stored");
    private async void RemoveObsPassword()
    {
        if (await Context.Ask(L10n.Tr("settings.obs.remove.title"), L10n.Tr("settings.obs.remove.message"), L10n.Tr("settings.obs.remove_password"), true))
            ChangeObs(() => Services.Secrets.Delete(ObsConnection.SecretName), "settings.obs.password_removed");
    }
    private void ChangeObs(Action change, string done)
    {
        ObsEdited();
        try { change(); obsPassword = ""; (obsMessage, obsTone) = (L10n.Tr(done), Tone.Positive); ReadObs(); }
        catch (Exception e) when (e is not OutOfMemoryException) { (obsMessage, obsTone) = (L10n.Tr("provider.ui.keychain_save_failed"), Tone.Danger); }
        Context.Announce(obsMessage!);
        Refresh();
    }
    private async Task TestObsAsync()
    {
        var mine = obsTest = new();
        obsMessage = null;
        Refresh();
        string? problem;
        try
        {
            var password = obsPassword.Length > 0 ? obsPassword : Services.Secrets.Read(ObsConnection.SecretName) ?? "";
            problem = await Services.TestObs(obsAddress, password, mine.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { problem = L10n.Tr("settings.obs.error.unreadable"); }
        if (obsTest != mine) return;
        obsTest = null;
        (obsMessage, obsTone) = (problem ?? L10n.Tr("settings.obs.connected"), problem is null ? Tone.Positive : Tone.Danger);
        Context.Announce(obsMessage);
        Refresh();
    }
}

internal sealed class PermissionsSection : Section
{
    private readonly System.Windows.Threading.DispatcherTimer timer;
    private string? restartProblem;
    public PermissionsSection(SettingsContext context) : base(context)
    {
        // Windows doesn't tell when the user changes these in its own Settings.
        timer = new(TimeSpan.FromSeconds(1), System.Windows.Threading.DispatcherPriority.Background, (_, _) => { if (Now() != seen) { seen = Now(); Refresh(); } }, System.Windows.Threading.Dispatcher.CurrentDispatcher);
        seen = Now();
    }
    private (PermissionState, PermissionState) seen;
    private (PermissionState, PermissionState) Now() => (Services.Permissions.State(PermissionKind.Microphone), Services.Permissions.State(PermissionKind.ElevatedApps));
    public override void Dispose() => timer.Stop();
    public override (string, Tone)? Badge
    {
        get
        {
            // Administrator mode is an extra, so only the microphone decides.
            var microphone = Now().Item1;
            return (L10n.Tr("permissions.header." + (microphone switch { PermissionState.Granted => "ready", PermissionState.Denied => "microphone_off", _ => "microphone_unasked" })), microphone switch { PermissionState.Granted => Tone.Positive, PermissionState.Denied => Tone.Warning, _ => Tone.Neutral });
        }
    }

    public override FrameworkElement Build(Live l) => Ui.Stack(
        l.Card(null, () => L10n.Tr("permissions.windows_footer"),
            l.Banner(() => Glyphs.Shield, () => Tone.Positive, () => L10n.Tr("permissions.windows.title"), () => L10n.Tr("permissions.windows.detail"))),
        l.Card(() => L10n.Tr("permissions.section.optional"), () => L10n.Tr("permissions.section.optional.footer"),
            Row(l, PermissionKind.Microphone, Glyphs.Voice, "permission.microphone", i => i.Button(() => L10n.Tr("permission.action.open_settings"), () => Services.Permissions.OpenSystemSettings(PermissionKind.Microphone), id: "permission.microphone"))),
        l.Card(() => L10n.Tr("permissions.section.elevated"), () => Now().Item2 == PermissionState.Granted ? null : L10n.Tr("permissions.section.elevated.footer"),
            Row(l, PermissionKind.ElevatedApps, Glyphs.Admin, "permission.elevated", i => i.Button(() => L10n.Tr("permission.elevated.restart"), Restart, id: "permission.elevated")),
            l.Slot(() => restartProblem, i => restartProblem is null ? null : Ui.RowBox(i.Message(() => restartProblem, () => Tone.Warning)))));

    private FrameworkElement Row(Live l, PermissionKind kind, string glyph, string key, Func<Live, Button> action)
    {
        PermissionState State() => Services.Permissions.State(kind);
        var words = Ui.Stack(Ui.Line(9, l.Text(() => L10n.Tr(key + ".name"), 13, "Ink", FontWeights.Medium),
            l.Pill(() => L10n.Tr(State() switch { PermissionState.Granted => "permission.status.granted", PermissionState.Denied => kind == PermissionKind.Microphone ? "permission.status.denied" : "permission.status.inactive", _ => "permission.status.not_determined" }),
                () => State() switch { PermissionState.Granted => Tone.Positive, PermissionState.Denied when kind == PermissionKind.Microphone => Tone.Warning, _ => Tone.Neutral })),
            l.Detail(() => L10n.Tr(key + ".purpose")).With(t => t.Margin = new(0, 3, 0, 0)));
        return new FitRow { Margin = Ui.RowMargin, MinFirst = 260, Children = { Ui.IconText(glyph, words, "Ink2", 16), l.Slot(() => State() == PermissionState.Granted, i => State() == PermissionState.Granted ? null : action(i)) } };
    }
    private async void Restart()
    {
        if (!await Context.Ask(L10n.Tr("permission.elevated.confirm.title"), L10n.Tr("permission.elevated.confirm.message"), L10n.Tr("permission.elevated.restart"), false)) return;
        restartProblem = Services.Permissions.RestartElevated() ? null : L10n.Tr("permission.elevated.failed");
        Refresh();
    }
}
