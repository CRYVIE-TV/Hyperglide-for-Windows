using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Hyperglide.Backends;
using Hyperglide.Settings.Sections;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings;

internal enum OnboardingPage { Welcome, Ai, Microphone, Shortcut, Done }

/// <summary>The steps of the first run. Every choice is saved as it is made, so closing the window loses nothing.</summary>
internal sealed class OnboardingView : UserControl
{
    private readonly SettingsContext context;
    private readonly Overlay overlay;
    private readonly Refresher refresher;
    private readonly ProviderCenter center;
    private readonly MicrophoneTest test;
    private readonly Live shell = new();
    private readonly ScrollViewer scroll;
    private readonly ContentControl body = new() { Focusable = false, IsTabStop = false };
    private Live page = new();
    private IReadOnlyList<AudioInputDevice> devices = [];
    private bool asking, shortcutPressed;
    private string? problem, inspected;

    private AppSettings S => context.Settings;
    private SettingsServices Services => context.Services;

    public OnboardingView(SettingsServices services, OnboardingPage? start = null)
    {
        Resources.MergedDictionaries.Add(Ui.Resources);
        Focusable = false;
        FontFamily = (System.Windows.Media.FontFamily)Ui.Resources["TextFont"];
        Foreground = Ui.Brush("Ink");
        center = new(services.Models);
        refresher = new(Dispatcher, Refresh);
        scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body, Focusable = false };
        var root = new Grid { Background = Ui.Brush("Canvas") };
        overlay = new(root);
        context = new(services)
        {
            RequestRefresh = refresher.Request, Navigate = (_, _) => { }, Announce = t => Ui.Announce(this, t),
            Ask = (title, message, confirm, destructive) => overlay.Ask(title, message, confirm, destructive), ShowCard = (b, title, cancel, width) => overlay.Show(b, title, cancel, width),
        };
        test = new(services.Microphone, S, services.VoiceModels, () => services.Permissions.State(PermissionKind.Microphone));
        Page = start ?? Resume(S);
        BuildShell(root);
        Content = overlay;
        Enter();

        center.Changed += refresher.Request;
        center.CloseWindow += () => CloseRequested?.Invoke();
        test.Changed += refresher.Request;
        S.PropertyChanged += OnSettings;
        services.Models.Changed += refresher.Request;
        services.Models.ModelActivated += OnActivated;
        services.VoiceModels.Changed += refresher.Request;
        services.Shortcuts.Changed += refresher.Request;
        services.Shortcuts.Pressed += OnPressed;
        L10n.Changed += OnLanguage;
        PreviewKeyDown += OnKey;
    }
    /// <summary>Where a first run that was interrupted goes on: after the AI choice once there is one.</summary>
    internal static OnboardingPage Resume(AppSettings s) => !s.HasCompletedOnboarding && s.CanCompleteOnboarding() ? OnboardingPage.Microphone : OnboardingPage.Welcome;

    public OnboardingPage Page { get; private set; }
    public ProviderCenter Center => center;
    public event Action? CloseRequested;
    /// <summary>Setup is complete; the window closes next.</summary>
    public event Action? Finished;

    public void Detach()
    {
        refresher.IsStopped = true;
        test.Cancel();
        Services.Shortcuts.EndRecording();
        test.Changed -= refresher.Request;
        S.PropertyChanged -= OnSettings;
        Services.Models.Changed -= refresher.Request;
        Services.Models.ModelActivated -= OnActivated;
        Services.VoiceModels.Changed -= refresher.Request;
        Services.Shortcuts.Changed -= refresher.Request;
        Services.Shortcuts.Pressed -= OnPressed;
        L10n.Changed -= OnLanguage;
        center.Detach();
    }
    private void OnSettings(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => refresher.Request();
    private void OnActivated() { problem = null; if (center.InspectedId is not null) Dispatcher.BeginInvoke(() => { if (center.InspectedId is not null && !center.HasUnsavedChanges) center.BackToHub(); }); }
    private void OnPressed(ShortcutRole role)
    {
        if (role != ShortcutRole.Glide || Page != OnboardingPage.Shortcut || shortcutPressed) return;
        shortcutPressed = true;
        Ui.Announce(this, L10n.Tr("onboarding.shortcut.worked"));
        refresher.Request();
    }
    private void OnLanguage() { BuildPage(); shell.Refresh(); }

    // ---- Shell

    private static string Id(OnboardingPage p) => p.ToString().ToLowerInvariant();
    private void BuildShell(Grid root)
    {
        root.RowDefinitions.Add(new() { Height = GridLength.Auto }); root.RowDefinitions.Add(new()); root.RowDefinitions.Add(new() { Height = GridLength.Auto });

        var steps = new UniformGridRow();
        foreach (var p in Enum.GetValues<OnboardingPage>()) steps.Children.Add(Step(p));
        root.Children.Add(new Border { Background = Ui.Brush("Sidebar"), BorderBrush = Ui.Brush("Hairline"), BorderThickness = new(0, 0, 0, 1), Padding = new(24, 14, 24, 13), Child = steps });

        Grid.SetRow(scroll, 1); root.Children.Add(scroll);

        var back = shell.Button(() => L10n.Tr("onboarding.back"), () => Go(-1), enabled: () => Page > OnboardingPage.Welcome, id: "onboarding.back");
        shell.Do(() => back.Visibility = Page == OnboardingPage.Welcome ? Visibility.Hidden : Visibility.Visible);
        var next = shell.Button(NextTitle, Next, Look.Accent, id: "onboarding.next"); next.MinWidth = 120;
        var skip = shell.Slot(() => (Page == OnboardingPage.Ai && !S.IsAIActivated && !S.IsAISkipped(), L10n.Language), i => Page == OnboardingPage.Ai && !S.IsAIActivated && !S.IsAISkipped()
            ? i.Button(() => L10n.Tr("onboarding.ai.skip"), Skip, id: "onboarding.skip") : null);
        shell.Do(() => { next.IsEnabled = Page != OnboardingPage.Ai || S.CanCompleteOnboarding(); next.IsDefault = Page != OnboardingPage.Ai || center.InspectedId is null; });
        DockPanel.SetDock(back, Dock.Left);
        var right = Ui.Line(8, skip, next); DockPanel.SetDock(right, Dock.Right);
        var message = shell.Message(() => problem, () => Tone.Danger); message.Margin = new(16, 0, 16, 0); message.VerticalAlignment = VerticalAlignment.Center;
        var foot = new Border { Background = Ui.Brush("Sidebar"), BorderBrush = Ui.Brush("Hairline"), BorderThickness = new(0, 1, 0, 0), Padding = new(24, 14, 24, 14), Child = new DockPanel { Children = { back, right, message } } };
        Grid.SetRow(foot, 2); root.Children.Add(foot);
    }
    private sealed class UniformGridRow : System.Windows.Controls.Primitives.UniformGrid { public UniformGridRow() => Rows = 1; }

    /// <summary>A step's bar and name: a picture of the progress. The page's heading says the same to a screen reader.</summary>
    private FrameworkElement Step(OnboardingPage p)
    {
        var bar = new Border { Height = 3, CornerRadius = new(1.5), Margin = new(3, 0, 3, 7) };
        var text = shell.Text(() => L10n.Tr($"onboarding.page.{Id(p)}.step"), 11.5); text.HorizontalAlignment = HorizontalAlignment.Center; text.TextAlignment = TextAlignment.Center;
        shell.Do(() =>
        {
            bar.Background = Ui.Brush(p <= Page ? "Accent" : "Well");
            text.Foreground = Ui.Brush(p == Page ? "Ink" : "Ink3"); text.FontWeight = p == Page ? FontWeights.SemiBold : FontWeights.Normal;
        });
        return Ui.Stack(bar, text);
    }
    private string NextTitle() => L10n.Tr(Page switch { OnboardingPage.Welcome => "onboarding.begin", OnboardingPage.Done => "onboarding.footer.start", _ => "onboarding.next" });

    // ---- Moving

    private void Next()
    {
        if (Page == OnboardingPage.Done) { Finish(); return; }
        Go(1);
    }
    private void Go(int by)
    {
        if (Page == OnboardingPage.Ai && center.HasUnsavedChanges) { center.BackToHub(); return; } // Asks; the step stays.
        if (center.InspectedId is not null) center.BackToHub();
        test.Cancel();
        Services.Shortcuts.EndRecording();
        problem = null;
        Page = (OnboardingPage)Math.Clamp((int)Page + by, 0, (int)OnboardingPage.Done);
        Enter();
        shell.Refresh();
        scroll.ScrollToTop();
        Ui.Announce(this, L10n.Tr($"onboarding.page.{Id(Page)}.title"));
    }
    private void Enter()
    {
        if (Page == OnboardingPage.Ai && Services.Models.Access.CliInstalled(ProviderSettings.Claude) && !center.ClaudeStatus.IsChecking && center.ClaudeStatus.Current is null) center.ClaudeStatus.Recheck();
        if (Page == OnboardingPage.Microphone) devices = test.Devices();
        BuildPage();
    }
    private void Skip()
    {
        if (center.HasUnsavedChanges) { center.BackToHub(); return; }
        if (!Services.Models.Skip()) { problem = Services.Models.ActivationBusyProblem(); shell.Refresh(); return; }
        Go(1);
    }
    private void Finish()
    {
        // Refused while a task runs: setup isn't complete and the window stays with the reason.
        if (S.AiActivationState == AIActivationState.Unconfigured && !Services.Models.Skip()) { problem = Services.Models.ActivationBusyProblem(); shell.Refresh(); return; }
        S.HasCompletedOnboarding = true;
        Finished?.Invoke();
        CloseRequested?.Invoke();
    }
    public bool MayClose()
    {
        if (center.MayClose()) return true;
        AskAboutDiscard();
        return false;
    }
    /// <summary>Back from a browser or a terminal: the session is checked again.</summary>
    public void Revalidate()
    {
        center.Revalidate();
        if (Page == OnboardingPage.Ai && center.InspectedId is null or ProviderSettings.Claude && Services.Models.Access.CliInstalled(ProviderSettings.Claude)
            && !center.ClaudeStatus.IsChecking && center.ClaudeStatus.Current is not { LoggedIn: true }) center.ClaudeStatus.Recheck();
        refresher.Request();
    }
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Keyboard.Modifiers != 0 || overlay.IsOpen || Services.Shortcuts.IsRecording || center.InspectedId is null) return;
        center.BackToHub();
        e.Handled = true;
    }
    public void Refresh()
    {
        if (center.InspectedId != inspected) { inspected = center.InspectedId; scroll.ScrollToTop(); }
        page.Refresh();
        shell.Refresh();
        AskAboutDiscard();
    }
    private async void AskAboutDiscard()
    {
        if (asking || center.PendingDiscard is null) return;
        asking = true;
        bool discard = await overlay.Ask(L10n.Tr("provider.discard.title"), L10n.Tr("provider.discard.message"), L10n.Tr("provider.discard.confirm"), true, L10n.Tr("provider.discard.keep_editing"));
        asking = false;
        if (discard) center.ConfirmDiscard(); else center.KeepEditing();
        refresher.Request();
    }

    // ---- Pages

    private void BuildPage()
    {
        page = new();
        var content = Page switch
        {
            OnboardingPage.Welcome => Welcome(page), OnboardingPage.Ai => Ai(page), OnboardingPage.Microphone => Microphone(page), OnboardingPage.Shortcut => Shortcut(page), _ => Done(page),
        };
        content.Margin = new(28, 26, 28, 24);
        content.MaxWidth = 720;
        body.Content = content;
    }
    private FrameworkElement Heading(Live l)
    {
        var title = l.Text(() => L10n.Tr($"onboarding.page.{Id(Page)}.title"), 22, "Ink", FontWeights.SemiBold);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        return Ui.Stack(title, l.Text(() => L10n.Tr($"onboarding.page.{Id(Page)}.detail"), 13.5, "Ink2").With(t => { t.Margin = new(0, 6, 0, 0); t.LineHeight = 20; })).With(s => s.Margin = new(2, 0, 2, 20));
    }

    private FrameworkElement Welcome(Live l)
    {
        var mark = new Border { Width = 64, Height = 64, CornerRadius = new(18), Background = Ui.Brush("Accent"), Child = Ui.Icon(Glyphs.Bar, 31, "OnAccent"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(2, 4, 0, 20) };
        return Ui.Stack(mark, Heading(l),
            l.Card(null, null,
                Ui.InfoRow(Glyphs.Chat, () => L10n.Tr("onboarding.welcome.ask.title"), () => L10n.Tr("onboarding.welcome.ask.detail"), l),
                Ui.InfoRow(Glyphs.Voice, () => L10n.Tr("onboarding.welcome.talk.title"), () => L10n.Tr("onboarding.welcome.talk.detail"), l),
                Ui.InfoRow(Glyphs.Hand, () => L10n.Tr("onboarding.welcome.watch.title"), () => L10n.Tr("onboarding.welcome.watch.detail"), l),
                Ui.InfoRow(Glyphs.Shield, () => L10n.Tr("onboarding.welcome.control.title"), () => L10n.Tr("onboarding.welcome.control.detail"), l)),
            l.Card(null, null, l.Row(() => L10n.Tr("settings.language.picker"), LanguagePicker.Create(l, S, "onboarding.language"))));
    }

    private bool showsAll;
    private FrameworkElement Ai(Live l) => l.Slot(() => center.InspectedId, i =>
    {
        if (center.InspectedEntry is { } inspectedEntry) return new ProviderDetail(context, center, inspectedEntry, compact: true).Build(i);
        FrameworkElement Provider(string id)
        {
            var e = ProviderCatalog.Entry(id)!;
            return i.Slot(() => S.IsActiveProvider(id), n => ProviderRow.Create(n, center, e, () => center.Inspect(id), selected: S.IsActiveProvider(id)));
        }
        string? other = S.IsAIActivated && S.ProviderId() is var a && a is not ProviderSettings.Claude && a != ModelPreset.Codex.Id ? a : null;
        var state = i.Card(null, null, i.Banner(() => S.IsAIActivated ? Glyphs.Check : Glyphs.AI, () => S.IsAIActivated ? Tone.Positive : Tone.Accent,
            () => S.IsAIActivated ? L10n.Format("onboarding.step1.title", ModelChoice.DisplayNameOf(S.Model)) : L10n.Tr(S.IsAISkipped() ? "onboarding.step1.skipped_title" : "onboarding.step1.unselected_title"),
            () => S.IsAIActivated ? S.PrivacyNote(S.ApiPreset()) : L10n.Tr(S.IsAISkipped() ? "onboarding.ai.skipped_detail" : "onboarding.ai.choose_prompt")));
        var more = i.Button(() => L10n.Tr(showsAll ? "onboarding.ai.show_less" : "onboarding.ai.show_all"), () => { showsAll = !showsAll; refresher.Request(); }, Look.Link, id: "onboarding.ai.all"); more.HorizontalAlignment = HorizontalAlignment.Left; more.Margin = new(4, 8, 0, 12);
        return Ui.Stack(Heading(i), state, AiSection.Header(i, "onboarding.ai.recommended"), other is null ? null : Provider(other), Provider(ProviderSettings.Claude), Provider(ModelPreset.Codex.Id), more,
            i.Slot(() => showsAll, n => showsAll ? CatalogList.Create(n, center, center.Inspect, context.Announce, id => S.IsActiveProvider(id)) : null));
    });

    private FrameworkElement Microphone(Live l)
    {
        PermissionState Access() => Services.Permissions.State(PermissionKind.Microphone);
        IReadOnlyList<Option<string>> Options() => [new("", VoiceCopy.SystemMicrophone(devices.FirstOrDefault(d => d.IsDefault)?.Name)), .. devices.Select(d => new Option<string>(d.Id, d.Name))];
        void Pick(string id) { test.Cancel(); S.VoiceInputDeviceName = devices.FirstOrDefault(d => d.Id == id)?.Name ?? ""; S.VoiceInputDeviceId = id; }
        return Ui.Stack(Heading(l),
            l.Card(() => L10n.Tr("settings.voice.model_header"), () => L10n.Tr("onboarding.microphone.model_footer"), VoiceModelRow.Create(l, context, VoiceAccuracy.ParakeetV3), VoiceModelRow.Create(l, context, VoiceAccuracy.WhisperTurbo)),
            l.Card(() => L10n.Tr("permission.microphone.name"), () => L10n.Tr("settings.voice.input_footer"),
                l.Slot(() => (Access() == PermissionState.Denied, L10n.Language), i => Access() != PermissionState.Denied ? null
                    : i.Banner(() => Glyphs.Warning, () => Tone.Warning, () => L10n.Tr("onboarding.microphone.denied"), () => L10n.Tr("mic_check.denied"), Ui.Actions(i.Button(() => L10n.Tr("permission.action.open_settings"), () => Services.Permissions.OpenSystemSettings(PermissionKind.Microphone), Look.Accent, id: "onboarding.microphone.settings")))),
                l.Row(() => L10n.Tr("settings.voice.microphone_label"), l.Combo(Options, () => S.VoiceInputDeviceId, Pick, "onboarding.microphone", 300)),
                MicrophoneTestRow.Create(l, test, () => { devices = test.Devices(); refresher.Request(); })));
    }

    private FrameworkElement Shortcut(Live l)
    {
        var center = Services.Shortcuts;
        bool Works() => center.Registered.ContainsKey(ShortcutRole.Glide);
        var keys = l.Slot(() => (S.HotKeyText, shortcutPressed), _ =>
        {
            var line = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var k in (S.HotKey(ShortcutRole.Glide)?.DisplayName ?? "").Split('+'))
            {
                if (line.Children.Count > 0) line.Children.Add(Ui.Text("+", 18, "Ink3").With(t => { t.Margin = new(9, 0, 9, 0); t.VerticalAlignment = VerticalAlignment.Center; }));
                line.Children.Add(new Border { MinWidth = 62, Padding = new(16, 12, 16, 14), CornerRadius = new(10), Background = Ui.Brush("Well"), BorderBrush = Ui.Brush(shortcutPressed ? "Positive" : "Border"), BorderThickness = new(1, 1, 1, 3),
                    Child = Ui.Text(k, 17, "Ink", FontWeights.SemiBold, false).With(t => t.HorizontalAlignment = HorizontalAlignment.Center) });
            }
            return line;
        });
        var said = l.Slot(() => (shortcutPressed, Works(), L10n.Language), _ => Ui.Line(8, shortcutPressed ? Ui.Icon(Glyphs.CheckCircle, 15, "Positive") : null,
            Ui.Text(L10n.Tr(shortcutPressed ? "onboarding.shortcut.worked" : Works() ? "onboarding.shortcut.press" : "onboarding.shortcut.unavailable"), 13.5, shortcutPressed ? "Positive" : Works() ? "Ink2" : "Warning", FontWeights.Medium).With(t => { t.MaxWidth = 440; t.TextAlignment = TextAlignment.Center; AutomationProperties.SetLiveSetting(t, AutomationLiveSetting.Polite); })));
        said.HorizontalAlignment = HorizontalAlignment.Center; said.Margin = new(0, 18, 0, 0);
        string Key() => S.HotKey(ShortcutRole.Glide)?.DisplayName ?? "";
        return Ui.Stack(Heading(l),
            l.Card(null, null, Ui.Stack(keys, said).With(s => s.Margin = new(16, 30, 16, 26))),
            l.Card(null, () => L10n.Tr("settings.shortcuts.global_footer"), ShortcutRow.Create(l, center, ShortcutRole.Glide, () => L10n.Tr(S.PushToTalk ? "settings.shortcuts.glide_ptt" : "settings.shortcuts.glide_bar"))),
            l.Card(null, null,
                Ui.InfoRow(Glyphs.Bar, () => L10n.Tr("onboarding.shortcut.tap.title"), () => L10n.Format("onboarding.shortcut.tap.detail", Key()), l),
                l.Slot(() => S.PushToTalk, i => S.PushToTalk ? Ui.InfoRow(Glyphs.Voice, () => L10n.Tr("onboarding.shortcut.hold.title"), () => L10n.Format("onboarding.shortcut.hold.detail", Key()), i) : null),
                Ui.InfoRow(Glyphs.Hand, () => L10n.Tr("onboarding.shortcut.esc.title"), () => L10n.Tr("onboarding.shortcut.esc.detail"), l)));
    }

    private FrameworkElement Done(Live l)
    {
        FrameworkElement Item(Func<bool> done, Func<string> title, Func<string> detail)
        {
            var icon = l.Slot(() => done(), _ => done() ? Ui.IconBadge(Glyphs.Check, Tone.Positive) : Ui.IconBadge(Glyphs.Info, Tone.Neutral)); icon.Margin = new(0, 0, 12, 0); icon.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(icon, Dock.Left);
            return new DockPanel { Margin = Ui.RowMargin, Children = { icon, Ui.Stack(l.Text(title, 13, "Ink", FontWeights.Medium), l.Detail(detail).With(d => d.Margin = new(0, 2, 0, 0))) } };
        }
        bool Voice() => Services.VoiceModels.State(S.VoiceAccuracy).Phase == VoiceModelPhase.Ready;
        bool Loading() => Services.VoiceModels.State(S.VoiceAccuracy).Phase is VoiceModelPhase.Downloading or VoiceModelPhase.Preparing;
        bool Key() => Services.Shortcuts.Registered.ContainsKey(ShortcutRole.Glide);
        string Combo() => S.HotKey(ShortcutRole.Glide)?.DisplayName ?? "";
        return Ui.Stack(Heading(l),
            l.Card(null, null,
                Item(() => S.IsAIActivated, () => S.IsAIActivated ? L10n.Format("onboarding.step1.title", ModelChoice.DisplayNameOf(S.Model)) : L10n.Tr("onboarding.done.ai_skipped"), () => L10n.Tr(S.IsAIActivated ? "onboarding.done.ai_detail" : "onboarding.done.ai_skipped.detail")),
                Item(Voice, () => L10n.Tr(Voice() ? "onboarding.done.voice" : Loading() ? "onboarding.done.voice_loading" : "onboarding.done.voice_off"), () => L10n.Tr(Voice() ? "onboarding.done.voice.detail" : Loading() ? "onboarding.done.voice_loading.detail" : "onboarding.done.voice_off.detail")),
                Item(Key, () => Key() ? L10n.Format("onboarding.done.shortcut", Combo()) : L10n.Tr("onboarding.done.shortcut_off"), () => L10n.Tr(Key() ? "onboarding.done.shortcut.detail" : "onboarding.done.shortcut_off.detail"))),
            l.Card(() => L10n.Tr("onboarding.done.try_header"), null,
                Ui.InfoRow(Glyphs.Chat, () => L10n.Tr("onboarding.done.try.ask"), () => L10n.Tr("onboarding.done.try.ask.detail"), l),
                Ui.InfoRow(Glyphs.Bookmark, () => L10n.Tr("onboarding.done.try.shelf"), () => L10n.Tr("onboarding.done.try.shelf.detail"), l)));
    }
}

/// <summary>The first-run window. Closing it early keeps every choice; it goes on where it stopped.</summary>
public sealed class OnboardingWindow(SettingsServices services) : IOnboardingWindow
{
    private Window? window;
    private OnboardingPage? last;
    /// <summary>The user pressed Start; the window is closing.</summary>
    public event Action? Finished;
    public bool IsOpen => window is not null;
    private bool failed;
    /// <summary>It can't be drawn: closed without asking. False when it wasn't open or is fine.</summary>
    public bool Drop()
    {
        if (window is not { } w || !LayoutFailure.In(w)) return false;
        failed = true;
        w.Content = null;
        w.Close();
        failed = false;
        return true;
    }

    public void Show()
    {
        if (window is not null) { window.Bring(); return; }
        var v = new OnboardingView(services, services.Settings.HasCompletedOnboarding ? null : last);
        var w = window = new() { Content = v, Width = 680, Height = 740, MinWidth = 560, MinHeight = 520, WindowStartupLocation = WindowStartupLocation.CenterScreen, UseLayoutRounding = true };
        AutomationProperties.SetAutomationId(w, "Hyperglide.Onboarding");
        w.MakeDark();
        w.FitToScreen();
        void Retitle() => w.Title = L10n.Tr("onboarding.window_title");
        Retitle();
        bool leaving = false, finished = false;
        L10n.Changed += Retitle;
        v.Finished += () => finished = true;
        v.CloseRequested += () => { leaving = true; w.Close(); };
        w.Closing += (_, e) => { if (!failed && !leaving && !v.MayClose()) e.Cancel = true; };
        w.Activated += (_, _) => v.Revalidate();
        w.Deactivated += (_, _) => services.Shortcuts.EndRecording();
        w.Loaded += (_, _) => v.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        w.Closed += (_, _) =>
        {
            last = finished ? null : v.Page;
            L10n.Changed -= Retitle;
            v.Detach();
            window = null;
            if (finished) Finished?.Invoke();
        };
        w.Bring();
    }
}
