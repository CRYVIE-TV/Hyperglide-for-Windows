using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Hyperglide.Settings.Sections;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings;

/// <summary>The settings window's content: the sidebar, the chosen section, and questions over both.</summary>
internal sealed class SettingsView : UserControl
{
    private const double CompactBelow = 760;
    private readonly SettingsContext context;
    private readonly Overlay overlay;
    private readonly Refresher refresher;
    private readonly Live shell = new();
    private readonly ContentControl body = new() { Focusable = false, IsTabStop = false };
    private readonly ScrollViewer scroll;
    private readonly Border sidebar = new();
    private readonly Dictionary<SettingsSection, RadioButton> tabs = [];
    private Live page = new();
    private Section current;
    private bool asking;

    public SettingsView(SettingsServices services, SettingsSection start = SettingsSection.Ai)
    {
        Resources.MergedDictionaries.Add(Ui.Resources);
        Focusable = false;
        FontFamily = (System.Windows.Media.FontFamily)Ui.Resources["TextFont"];
        Foreground = Ui.Brush("Ink");
        Center = new(services.Models);
        refresher = new(Dispatcher, Refresh);
        scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body, Focusable = false };
        var root = new Grid { Background = Ui.Brush("Canvas") };
        overlay = new(root);
        context = new(services)
        {
            RequestRefresh = refresher.Request, Navigate = (s, t) => Navigate(s, t), Announce = t => Ui.Announce(this, t),
            Ask = (title, message, confirm, destructive) => overlay.Ask(title, message, confirm, destructive), ShowCard = (b, title, cancel, width) => overlay.Show(b, title, cancel, width),
        };
        Selected = start;
        current = Make(start);
        BuildShell(root);
        Content = overlay;
        BuildPage();

        Center.Changed += refresher.Request;
        Center.CloseWindow += () => CloseRequested?.Invoke();
        Center.SwitchSection += Open;
        services.Settings.PropertyChanged += OnSettings;
        services.Models.Changed += refresher.Request;
        services.Shortcuts.Changed += refresher.Request;
        L10n.Changed += OnLanguage;
        SizeChanged += (_, e) => { if (e.WidthChanged) Fit(e.NewSize.Width); };
        PreviewKeyDown += OnKey;
    }
    public ProviderCenter Center { get; }
    public SettingsSection Selected { get; private set; }
    public Overlay Dialogs => overlay;
    /// <summary>Done, Esc, or unsaved changes discarded on the way out.</summary>
    public event Action? CloseRequested;
    public event Action? SectionChanged;

    /// <summary>After this the view shows nothing new.</summary>
    public void Detach()
    {
        refresher.IsStopped = true;
        current.Dispose();
        var s = context.Services;
        s.Shortcuts.EndRecording();
        s.Settings.PropertyChanged -= OnSettings;
        s.Models.Changed -= refresher.Request;
        s.Shortcuts.Changed -= refresher.Request;
        L10n.Changed -= OnLanguage;
        Center.Detach();
    }

    private Section Make(SettingsSection s) => s switch
    {
        SettingsSection.Ai => new AiSection(context, Center), SettingsSection.Voice => new VoiceSection(context), SettingsSection.Transcription => new TranscriptionSection(context),
        SettingsSection.Commands => new CommandsSection(context), SettingsSection.Shortcuts => new ShortcutsSection(context), SettingsSection.AstraClips => new AstraClipsSection(context, Center),
        SettingsSection.Behavior => new BehaviorSection(context), SettingsSection.Phone => new PhoneSection(context), SettingsSection.Control => new ControlSection(context), SettingsSection.Assistant => new AssistantSection(context), SettingsSection.Permissions => new PermissionsSection(context), _ => new AboutSection(context),
    };

    // ---- Shell

    private void BuildShell(Grid root)
    {
        root.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new());

        var brand = new DockPanel { Margin = new(12, 18, 12, 18) };
        var mark = new Border { Width = 30, Height = 30, CornerRadius = new(9), Background = Ui.Brush("Accent"), Margin = new(0, 0, 10, 0), Child = Ui.Icon(Glyphs.Bar, 15, "OnAccent") };
        DockPanel.SetDock(mark, Dock.Left); brand.Children.Add(mark);
        brand.Children.Add(Ui.Stack(Ui.Text(Brand.Name, 14, "Ink", FontWeights.SemiBold), shell.Detail(() => L10n.Tr("settings.sidebar.subtitle"))));

        var list = new StackPanel { Margin = new(8, 0, 8, 0) };
        KeyboardNavigation.SetTabNavigation(list, KeyboardNavigationMode.Once);
        foreach (var s in SettingsSections.All) list.Children.Add(Tab(s));

        var state = shell.Slot(() => (Center.InspectedId is not null, Center.HasUnsavedChanges, L10n.Language), _ =>
        {
            var (key, tone, glyph) = Center.InspectedId is null || Selected != SettingsSection.Ai ? ("settings.sidebar.autosave", "Ink3", Glyphs.CheckCircle)
                : Center.HasUnsavedChanges ? ("provider.detail.unsaved_changes", "Accent", Glyphs.Edit) : ("provider.detail.manual_save", "Ink3", Glyphs.Info);
            return Ui.IconText(glyph, Ui.Text(L10n.Tr(key), 11.5, tone), tone, 12);
        });
        state.Margin = new(14, 0, 14, 10);
        var done = shell.Button(() => L10n.Tr("settings.sidebar.done"), RequestClose, id: "settings.done"); done.Margin = new(12, 0, 12, 14); done.HorizontalAlignment = HorizontalAlignment.Stretch;
        shell.Do(() => { done.ToolTip = L10n.Tr("settings.sidebar.done.help"); AutomationProperties.SetHelpText(done, L10n.Tr("settings.sidebar.done.help")); });
        var foot = Ui.Stack(state, done);
        DockPanel.SetDock(brand, Dock.Top); DockPanel.SetDock(foot, Dock.Bottom);
        sidebar.Width = 216; sidebar.Background = Ui.Brush("Sidebar"); sidebar.BorderBrush = Ui.Brush("Hairline"); sidebar.BorderThickness = new(0, 0, 1, 0);
        sidebar.Child = new DockPanel { Children = { brand, foot, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = list } } };
        root.Children.Add(sidebar);

        var title = shell.Text(() => Selected.Title(), 21, "Ink", FontWeights.SemiBold);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        var badge = shell.Pill(() => current.Badge?.Text ?? "", () => current.Badge?.Tone ?? Tone.Neutral);
        var head = new FitRow { Margin = new(2, 0, 2, 0), Children = { Ui.Stack(title, shell.Text(() => Selected.Subtitle(), 13, "Ink2").With(t => t.Margin = new(0, 3, 0, 0))), badge } };
        header.Child = head; header.Padding = new(26, 20, 26, 16);
        var right = new Grid();
        right.RowDefinitions.Add(new() { Height = GridLength.Auto }); right.RowDefinitions.Add(new());
        Grid.SetRow(scroll, 1);
        var toast = Toast.Create(shell, () => current.Toast); Grid.SetRow(toast, 1);
        right.Children.Add(header); right.Children.Add(scroll); right.Children.Add(toast);
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
    }
    private readonly Border header = new();

    private RadioButton Tab(SettingsSection s)
    {
        var icon = shell.Slot(() => Selected == s, _ => Ui.Icon(s.Glyph(), 15, Selected == s ? "Accent" : "Ink2")); icon.Width = 20; icon.Margin = new(0, 0, 11, 0); DockPanel.SetDock(icon, Dock.Left);
        var text = shell.Text(() => s.Title()); text.VerticalAlignment = VerticalAlignment.Center;
        shell.Do(() => { text.Foreground = Ui.Brush(Selected == s ? "Ink" : "Ink2"); text.FontWeight = Selected == s ? FontWeights.SemiBold : FontWeights.Normal; });
        var b = new RadioButton { Style = Ui.Style("ButtonPlain"), GroupName = "settings.sections", BorderThickness = default, Padding = new(10, 8, 10, 8), Margin = new(0, 0, 0, 2), Content = new DockPanel { Children = { icon, text } } };
        AutomationProperties.SetAutomationId(b, "section." + s);
        shell.Do(() =>
        {
            b.IsChecked = Selected == s;
            b.Background = Selected == s ? Ui.Brush("RowActive") : System.Windows.Media.Brushes.Transparent; b.Tag = Ui.Brush(Selected == s ? "RowActive" : "RowHover");
            AutomationProperties.SetName(b, s.Title());
            AutomationProperties.SetHelpText(b, s.ShortcutNumber() is { } number ? L10n.Format("settings.sidebar.shortcut_hint", s.Subtitle(), number) : s.Subtitle());
            if (s.ShortcutNumber() is { } digit) b.ToolTip = "Ctrl+" + digit;
        });
        b.Checked += (_, _) => { if (Selected != s) Select(s); }; // Not Click: a screen reader selects without one.
        b.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return;
            var to = e.Key switch { Key.Up => Selected.Stepped(-1), Key.Down => Selected.Stepped(1), Key.Home => SettingsSections.All[0], _ => SettingsSections.All[^1] };
            Select(to);
            if (Selected == to) tabs[to].Focus();
            e.Handled = true;
        };
        return tabs[s] = b;
    }

    // ---- Pages

    private void BuildPage()
    {
        page = new();
        var content = current.Build(page);
        content.Margin = new(Compact ? 16 : 26, 4, Compact ? 16 : 26, 40);
        content.MaxWidth = 900;
        body.Content = content;
    }
    private bool Compact => ActualWidth > 0 && ActualWidth < CompactBelow;
    private void Fit(double width)
    {
        bool compact = width < CompactBelow;
        sidebar.Width = compact ? 184 : 216;
        header.Padding = compact ? new(16, 18, 16, 14) : new(26, 20, 26, 16);
        if (body.Content is FrameworkElement f) f.Margin = new(compact ? 16 : 26, 4, compact ? 16 : 26, 40);
    }

    public void Select(SettingsSection to)
    {
        if (to == Selected || Selected == SettingsSection.Ai && !Center.MayLeaveSection(to)) { shell.Refresh(); return; }
        Open(to);
    }
    private void Open(SettingsSection to)
    {
        current.Dispose();
        Selected = to;
        current = Make(to);
        BuildPage();
        scroll.ScrollToTop();
        shell.Refresh();
        SectionChanged?.Invoke();
        Ui.Announce(this, to.Title());
    }
    public void Navigate(SettingsSection? section, SettingsAITarget? target)
    {
        if (target is not null) section = SettingsSection.Ai;
        if (section is not { } s) return;
        if (s != Selected) Select(s);
        if (target is not null && Selected == SettingsSection.Ai) { Center.Navigate(target); scroll.ScrollToTop(); }
    }

    private string? inspected;
    public void Refresh()
    {
        if (Center.InspectedId != inspected) { inspected = Center.InspectedId; scroll.ScrollToTop(); }
        page.Refresh();
        shell.Refresh();
        AskAboutDiscard();
    }
    private async void AskAboutDiscard()
    {
        if (asking || Center.PendingDiscard is null) return;
        asking = true;
        bool discard = await overlay.Ask(L10n.Tr("provider.discard.title"), L10n.Tr("provider.discard.message"), L10n.Tr("provider.discard.confirm"), true, L10n.Tr("provider.discard.keep_editing"));
        asking = false;
        if (discard) Center.ConfirmDiscard(); else Center.KeepEditing();
        refresher.Request();
    }
    private void OnSettings(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => refresher.Request();
    /// <summary>Everything is said again in the new language, at the same place and with the same focus.</summary>
    private void OnLanguage()
    {
        double at = scroll.VerticalOffset;
        var focus = Live.CurrentFocusKey(body);
        BuildPage();
        shell.Refresh();
        scroll.ScrollToVerticalOffset(at);
        if (focus is not null) Live.RestoreFocus(body, focus);
    }

    // ---- Keys and closing

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || overlay.IsOpen || context.Services.Shortcuts.IsRecording) return;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            int number = e.Key is >= Key.D0 and <= Key.D9 ? e.Key - Key.D0 : e.Key is >= Key.NumPad0 and <= Key.NumPad9 ? e.Key - Key.NumPad0 : -1;
            if (SettingsSections.ForNumber(number) is { } s) { Select(s); if (Selected == s) tabs[s].Focus(); e.Handled = true; }
            else if (e.Key == Key.W) { RequestClose(); e.Handled = true; }
        }
        else if (e.Key == Key.Escape && Keyboard.Modifiers == 0 && !(e.OriginalSource is DependencyObject o && FindOpenCombo(o)))
        {
            if (Selected == SettingsSection.Ai && Center.InspectedId is not null) Center.BackToHub(); else RequestClose();
            e.Handled = true;
        }
    }
    private static bool FindOpenCombo(DependencyObject? o)
    {
        for (; o is not null; o = LogicalTreeHelper.GetParent(o) ?? (o is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(o) : null))
            if (o is ComboBox { IsDropDownOpen: true } or System.Windows.Controls.ContextMenu) return true;
        return false;
    }
    public void RequestClose() { if (MayClose()) CloseRequested?.Invoke(); }
    /// <summary>False: asked about unsaved changes first.</summary>
    public bool MayClose()
    {
        if (Center.MayClose()) return true;
        AskAboutDiscard();
        return false;
    }
    public void FocusStart() => tabs[Selected].Focus();
}

/// <summary>The settings window. Made when shown and gone when closed; it remembers its place while the app runs.</summary>
public sealed class SettingsWindow(SettingsServices services) : ISettingsWindow
{
    private Window? window;
    private SettingsView? view;
    private Rect? place;

    public bool IsOpen => window is not null;

    public void Show(SettingsSection? section = null, SettingsAITarget? target = null)
    {
        if (window is null || view is null) Create(target is not null ? SettingsSection.Ai : section ?? SettingsSection.Ai);
        window!.Bring();
        view!.Navigate(section, target);
    }
    public void Close() => view?.RequestClose();
    private bool failed;
    /// <summary>It can't be drawn: closed without asking. False when it wasn't open or is fine.</summary>
    public bool Drop()
    {
        if (window is not { } w || !LayoutFailure.In(w)) return false;
        failed = true;
        w.Content = null; // At once, or it is drawn again before it closes.
        w.Close();
        failed = false;
        return true;
    }

    private void Create(SettingsSection start)
    {
        var v = view = new(services, start);
        var w = window = new() { Title = Title(), Content = v, Width = 900, Height = 680, MinWidth = 640, MinHeight = 500, WindowStartupLocation = WindowStartupLocation.CenterScreen, UseLayoutRounding = true };
        AutomationProperties.SetAutomationId(w, "Hyperglide.Settings");
        w.MakeDark();
        if (place is { } p && WindowTools.IsOnScreen(p)) { w.WindowStartupLocation = WindowStartupLocation.Manual; (w.Left, w.Top, w.Width, w.Height) = (p.X, p.Y, p.Width, p.Height); }
        w.FitToScreen();
        void Retitle() => w.Title = Title();
        bool leaving = false;
        L10n.Changed += Retitle;
        v.CloseRequested += () => { leaving = true; w.Close(); };
        w.Closing += (_, e) =>
        {
            if (!failed && !leaving && !v.MayClose()) e.Cancel = true;
            else if (!w.RestoreBounds.IsEmpty) place = w.RestoreBounds; // Empty once closed.
        };
        w.Activated += (_, _) => v.Center.Revalidate();
        w.Deactivated += (_, _) => services.Shortcuts.EndRecording();
        w.StateChanged += (_, _) => { if (w.WindowState == WindowState.Minimized) services.Shortcuts.EndRecording(); };
        w.Loaded += (_, _) => v.FocusStart();
        w.Closed += (_, _) =>
        {
            L10n.Changed -= Retitle;
            v.Detach();
            (window, view) = (null, null);
        };
    }
    private static string Title() => $"{Brand.Name} — {L10n.Tr("settings.sidebar.subtitle")}";
}
