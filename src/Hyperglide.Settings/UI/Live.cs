using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
namespace Hyperglide.Settings.UI;

internal enum Tone { Neutral, Accent, Positive, Warning, Danger }
internal enum Look { Normal, Accent, Danger, Link }
internal sealed record Option<T>(T Value, string Text);

/// <summary>A piece of a window whose controls read their state again on Refresh. Controls are built once and
/// updated in place, so typing, focus and scrolling survive; only a Slot whose key changed is built anew.</summary>
internal sealed class Live
{
    private readonly List<Action> updates = [];
    private bool refreshing, again;

    public void Do(Action update) { update(); updates.Add(update); }

    public void Refresh()
    {
        if (refreshing) { again = true; return; }
        refreshing = true;
        try
        {
            do { again = false; foreach (var u in updates.ToArray()) u(); } while (again);
        }
        finally { refreshing = false; }
    }

    /// <summary>Content that is built again whenever its key changes. Null content takes no room.</summary>
    public FrameworkElement Slot(Func<object?> key, Func<Live, UIElement?> build)
    {
        var host = new SlotHost();
        object? last = new();
        Live? inner = null;
        Do(() =>
        {
            var now = key();
            if (Equals(now, last)) { inner!.Refresh(); return; }
            last = now;
            string? focused = host.IsKeyboardFocusWithin && Keyboard.FocusedElement is DependencyObject f ? FocusKey(f) : null;
            inner = new Live();
            host.Child = build(inner);
            host.Visibility = host.Child is null ? Visibility.Collapsed : Visibility.Visible; // Its margin goes too.
            if (focused is not null) RestoreFocus(host, focused);
        });
        return host;
    }
    private sealed class SlotHost : Decorator;

    private static string FocusKey(DependencyObject o) =>
        AutomationProperties.GetAutomationId(o) is { Length: > 0 } id ? "#" + id : AutomationProperties.GetName(o);

    internal static void RestoreFocus(FrameworkElement root, string key) => root.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        // Only while nothing else has taken the focus since.
        if (Keyboard.FocusedElement is UIElement { IsVisible: true } and not Window) return;
        if (key.Length > 0 && Find(root, key) is { } same) { same.Focus(); return; }
        root.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    });
    internal static string? CurrentFocusKey(FrameworkElement root) =>
        root.IsKeyboardFocusWithin && Keyboard.FocusedElement is DependencyObject f ? FocusKey(f) : null;

    private static UIElement? Find(DependencyObject root, string key)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is Control { Focusable: true, IsEnabled: true } e && FocusKey(e) == key) return e;
            if (Find(c, key) is { } found) return found;
        }
        return null;
    }

    // ---- Text

    public TextBlock Text(Func<string> text, double size = 13, string brush = "Ink", FontWeight? weight = null)
    {
        var t = Ui.Text("", size, brush, weight);
        Do(() => { var s = text(); if (t.Text != s) t.Text = s; });
        return t;
    }
    public TextBlock Detail(Func<string> text, string brush = "Ink2") => Text(text, 12, brush);

    /// <summary>A line that is there only while it has something to say; errors are read out by a screen reader.</summary>
    public FrameworkElement Message(Func<string?> text, Func<Tone> tone, bool icon = true) => Slot(() => (text(), tone()), l =>
    {
        if (text() is not { Length: > 0 } s) return null;
        var t = tone();
        var line = Ui.Text(s, 12, Ui.ToneBrush(t));
        AutomationProperties.SetName(line, t is Tone.Danger or Tone.Warning ? L10n.Format("provider.a11y.repair_needed", s) : s);
        AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
        if (!icon) return line;
        return Ui.IconText(t switch { Tone.Positive => Glyphs.CheckCircle, Tone.Neutral => Glyphs.Info, _ => Glyphs.Warning }, line, Ui.ToneBrush(t));
    });

    // ---- Controls

    public Button Button(Func<string> title, Action action, Look look = Look.Normal, Func<bool>? enabled = null, string? id = null, string? help = null, Func<string>? name = null)
    {
        var b = new Button { Style = Ui.Style(look switch { Look.Accent => "ButtonAccent", Look.Danger => "ButtonDanger", Look.Link => "ButtonLink", _ => "ButtonBase" }) };
        if (id is not null) AutomationProperties.SetAutomationId(b, id);
        if (help is not null) { AutomationProperties.SetHelpText(b, help); b.ToolTip = help; ToolTipService.SetShowOnDisabled(b, true); }
        Do(() =>
        {
            var s = title();
            if (!Equals(b.Content, s)) b.Content = s;
            AutomationProperties.SetName(b, name?.Invoke() ?? s);
            b.IsEnabled = enabled?.Invoke() ?? true;
        });
        b.Click += (_, _) => action();
        return b;
    }

    public Button IconButton(string glyph, Func<string> name, Action action, Func<bool>? enabled = null, string? id = null, Func<string>? help = null)
    {
        var b = new Button { Style = Ui.Style("ButtonIcon"), Content = Ui.Icon(glyph, 14, null) };
        if (id is not null) AutomationProperties.SetAutomationId(b, id);
        Do(() => { AutomationProperties.SetName(b, name()); b.ToolTip = help?.Invoke() ?? name(); b.IsEnabled = enabled?.Invoke() ?? true; });
        b.Click += (_, _) => action();
        return b;
    }

    public CheckBox Toggle(Func<bool> get, Action<bool> set, string id, Func<bool>? enabled = null)
    {
        var c = new CheckBox();
        AutomationProperties.SetAutomationId(c, id);
        bool quiet = false;
        Do(() => { quiet = true; c.IsChecked = get(); c.IsEnabled = enabled?.Invoke() ?? true; quiet = false; });
        c.Checked += (_, _) => { if (!quiet) set(true); };
        c.Unchecked += (_, _) => { if (!quiet) set(false); };
        return c;
    }

    public ComboBox Combo<T>(Func<IReadOnlyList<Option<T>>> options, Func<T> get, Action<T> set, string id, double width = 250, Func<bool>? enabled = null)
    {
        var c = new ComboBox { Width = width, HorizontalAlignment = HorizontalAlignment.Right, DisplayMemberPath = "" };
        AutomationProperties.SetAutomationId(c, id);
        bool quiet = false;
        IReadOnlyList<Option<T>> shown = [];
        Do(() =>
        {
            quiet = true;
            var now = options();
            if (!now.SequenceEqual(shown))
            {
                shown = now;
                c.Items.Clear();
                foreach (var o in now)
                {
                    var item = new ComboBoxItem { Content = o.Text, Tag = o };
                    AutomationProperties.SetName(item, o.Text);
                    TextSearch.SetText(item, o.Text);
                    c.Items.Add(item);
                }
            }
            var value = get();
            int index = -1;
            for (int i = 0; i < shown.Count; i++) if (EqualityComparer<T>.Default.Equals(shown[i].Value, value)) { index = i; break; }
            if (c.SelectedIndex != index) c.SelectedIndex = index;
            AutomationProperties.SetItemStatus(c, index >= 0 ? shown[index].Text : "");
            c.IsEnabled = enabled?.Invoke() ?? true;
            quiet = false;
        });
        c.SelectionChanged += (_, e) => { if (!quiet && c.SelectedItem is ComboBoxItem { Tag: Option<T> o }) set(o.Value); };
        // A wheel over a closed list scrolls the page instead of changing the choice.
        c.PreviewMouseWheel += (_, e) =>
        {
            if (c.IsDropDownOpen) return;
            e.Handled = true;
            (VisualTreeHelper.GetParent(c) as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
        };
        return c;
    }

    public FrameworkElement Segmented<T>(IReadOnlyList<T> values, Func<T, string> text, Func<T> get, Action<T> set, string id)
    {
        var grid = new UniformGrid { Rows = 1 };
        var box = new Border { Background = Ui.Brush("Field"), BorderBrush = Ui.Brush("Border"), BorderThickness = new(1), CornerRadius = new(8), Padding = new(2), Child = grid, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetAutomationId(box, id);
        KeyboardNavigation.SetDirectionalNavigation(grid, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetTabNavigation(grid, KeyboardNavigationMode.Once);
        bool quiet = false;
        var group = Guid.NewGuid().ToString();
        foreach (var v in values)
        {
            var r = new RadioButton { GroupName = group };
            AutomationProperties.SetAutomationId(r, $"{id}.{v}");
            Do(() => { quiet = true; var s = text(v); r.Content = s; AutomationProperties.SetName(r, s); r.IsChecked = EqualityComparer<T>.Default.Equals(get(), v); quiet = false; });
            r.Checked += (_, _) => { if (!quiet) set(v); };
            grid.Children.Add(r);
        }
        return box;
    }

    public TextBox Field(Func<string> get, Action<string> set, string id, Func<string>? hint = null, bool mono = false, double? width = null, Func<bool>? enabled = null, Action? onEnter = null)
    {
        var t = new TextBox { Tag = hint?.Invoke() ?? "" };
        if (width is { } w) t.Width = w;
        if (mono) t.FontFamily = (FontFamily)Ui.Resources["MonoFont"];
        AutomationProperties.SetAutomationId(t, id);
        bool quiet = false;
        Do(() =>
        {
            t.Tag = hint?.Invoke() ?? "";
            t.IsEnabled = enabled?.Invoke() ?? true;
            var s = get();
            if (t.Text == s) return;
            quiet = true; t.Text = s; quiet = false;
        });
        t.TextChanged += (_, _) => { if (!quiet) set(t.Text); };
        if (onEnter is not null) t.KeyDown += (_, e) => { if (e.Key == Key.Enter) { onEnter(); e.Handled = true; } };
        return t;
    }

    /// <summary>A protected field: what is typed can't be copied or shown, and nothing saved is ever put into it.</summary>
    public FrameworkElement Secret(Func<string> get, Action<string> set, string id, Func<string> hint, Func<string> name, Func<bool>? enabled = null)
    {
        var p = new PasswordBox();
        AutomationProperties.SetAutomationId(p, id);
        var h = Ui.Text("", 13, "Ink3", wrap: false);
        h.Margin = new(12, 0, 12, 1); h.VerticalAlignment = VerticalAlignment.Center; h.IsHitTestVisible = false; h.TextTrimming = TextTrimming.CharacterEllipsis;
        bool quiet = false;
        void ShowHint() => h.Visibility = p.SecurePassword.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Do(() =>
        {
            h.Text = hint(); p.IsEnabled = enabled?.Invoke() ?? true;
            AutomationProperties.SetName(p, name()); AutomationProperties.SetHelpText(p, hint());
            var s = get();
            if (p.Password != s) { quiet = true; p.Password = s; quiet = false; }
            ShowHint();
        });
        p.PasswordChanged += (_, _) => { ShowHint(); if (!quiet) set(p.Password); };
        return new Grid { Children = { p, h } };
    }

    public FrameworkElement Pill(Func<string> text, Func<Tone> tone) => Slot(() => (text(), tone()), _ => text() is { Length: > 0 } s ? Ui.Pill(s, tone()) : null);
    public FrameworkElement Keys(Func<string> text) => Slot(text, _ => Ui.Keycap(text()));

    // ---- Layout

    /// <summary>A labelled line of a card: text on the left, the control on the right, or under it when narrow.</summary>
    public FrameworkElement Row(Func<string> label, FrameworkElement control, Func<string>? detail = null, string? glyph = null)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Text(label));
        if (detail is not null) { var d = Detail(detail); d.Margin = new(0, 2, 0, 0); words.Children.Add(d); }
        Do(() =>
        {
            foreach (var c in Named(control)) { AutomationProperties.SetName(c, label()); if (detail is not null) AutomationProperties.SetHelpText(c, detail()); }
        });
        FrameworkElement left = glyph is null ? words : Ui.IconText(glyph, words, "Ink2", 15);
        return new FitRow { Margin = Ui.RowMargin, Children = { left, control } };
    }
    private static IEnumerable<FrameworkElement> Named(FrameworkElement control) => control switch
    {
        CheckBox or ComboBox or TextBox or Slider or Border => [control],
        Panel p => p.Children.OfType<FrameworkElement>().Where(c => c is CheckBox or ComboBox or TextBox or Slider),
        _ => [],
    };

    public FrameworkElement ToggleRow(Func<string> label, Func<bool> get, Action<bool> set, string id, Func<string>? detail = null, Func<bool>? enabled = null) =>
        Row(label, Toggle(get, set, id, enabled), detail);

    public FrameworkElement Card(Func<string>? header, Func<string?>? footer, params UIElement?[] rows)
    {
        var all = new StackPanel { Margin = new(0, 0, 0, 22) };
        if (header is not null)
        {
            var h = Text(header, 12.5, "Ink2", FontWeights.SemiBold);
            h.Margin = new(4, 0, 4, 8);
            AutomationProperties.SetHeadingLevel(h, AutomationHeadingLevel.Level2);
            all.Children.Add(h);
        }
        var stack = new RowStack();
        foreach (var r in rows) if (r is not null) stack.Children.Add(r);
        all.Children.Add(new Border { Background = Ui.Brush("Card"), BorderBrush = Ui.Brush("Hairline"), BorderThickness = new(1), CornerRadius = new(12), Child = stack });
        if (footer is not null)
            all.Children.Add(Slot(footer, _ => footer() is { Length: > 0 } s ? Ui.Text(s, 12, "Ink2").With(t => t.Margin = new(4, 8, 4, 0)) : null));
        return all;
    }

    /// <summary>What the state is and the one step that helps.</summary>
    public FrameworkElement Banner(Func<string> glyph, Func<Tone> tone, Func<string> headline, Func<string> detail, UIElement? action = null)
    {
        var words = new StackPanel();
        words.Children.Add(Text(headline, 13.5, "Ink", FontWeights.SemiBold));
        var d = Detail(detail); d.Margin = new(0, 3, 0, 0);
        words.Children.Add(d);
        if (action is not null) words.Children.Add(action);
        var icon = Slot(() => (glyph(), tone()), _ => Ui.IconBadge(glyph(), tone()));
        icon.Margin = new(0, 1, 12, 0); icon.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(icon, Dock.Left);
        return new DockPanel { Margin = Ui.RowMargin, Children = { icon, words } };
    }
}

internal static class Glyphs
{
    public const string AI = "\uE950", Voice = "\uE720", Transcription = "\uE7F0", Commands = "\uE8BD", Shortcuts = "\uE765", Clip = "\uE7C8", Behavior = "\uE9E9",
        Lock = "\uE72E", Info = "\uE946", Check = "\uE73E", CheckCircle = "\uEC61", Warning = "\uE7BA", Key = "\uE8D7", Edit = "\uE70F", Add = "\uE710", Delete = "\uE74D",
        Refresh = "\uE72C", Copy = "\uE8C8", Right = "\uE76C", Down = "\uE70D", Left = "\uE76B", Undo = "\uE7A7", Person = "\uE77B", Download = "\uE896", Shield = "\uEA18", Image = "\uE91B",
        Document = "\uE8A5", Circle = "\uEA3A", Sync = "\uE895", Hand = "\uE7C9", Screen = "\uE7F4", Chat = "\uE8F2", Play = "\uE768", Bookmark = "\uE8A4", Code = "\uE943", Bar = "\uE90E", Folder = "\uE838", Globe = "\uE774", Admin = "\uE7EF", Phone = "\uE8EA";
}

internal static class Ui
{
    public static readonly ResourceDictionary Resources = Load();
    public static readonly Thickness RowMargin = new(16, 11, 16, 11);
    private static ResourceDictionary Load()
    {
        L10n.Register(typeof(Ui).Assembly);
        // The pack scheme is registered by Application; a test or tool may have none.
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        return (ResourceDictionary)Application.LoadComponent(new Uri("/Hyperglide.Settings;component/UI/Theme.xaml", UriKind.Relative));
    }
    public static Brush Brush(string name) => (Brush)Resources[name];
    public static Style Style(string name) => (Style)Resources[name];
    public static string ToneBrush(Tone t) => t switch { Tone.Accent => "Accent", Tone.Positive => "Positive", Tone.Warning => "Warning", Tone.Danger => "Danger", _ => "Ink2" };
    private static string SoftBrush(Tone t) => t switch { Tone.Accent => "AccentSoft", Tone.Positive => "PositiveSoft", Tone.Warning => "WarningSoft", Tone.Danger => "DangerSoft", _ => "Well" };
    public static T With<T>(this T item, Action<T> change) { change(item); return item; }

    public static TextBlock Text(string text, double size = 13, string brush = "Ink", FontWeight? weight = null, bool wrap = true) => new()
    {
        Text = text, FontSize = size, Foreground = Brush(brush), FontWeight = weight ?? FontWeights.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
    };
    /// <summary>Decoration only: a screen reader skips it. A null brush inherits the control's.</summary>
    public static TextBlock Icon(string glyph, double size = 13, string? brush = "Ink2")
    {
        var t = new HiddenText { Text = glyph, FontFamily = (FontFamily)Resources["IconFont"], FontSize = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        if (brush is not null) t.Foreground = Brush(brush);
        return t;
    }
    private sealed class HiddenText : TextBlock { protected override AutomationPeer? OnCreateAutomationPeer() => null; }

    public static FrameworkElement IconText(string glyph, FrameworkElement text, string brush = "Ink2", double size = 13)
    {
        var i = Icon(glyph, size, brush); i.VerticalAlignment = VerticalAlignment.Top; i.Margin = new(0, 2, 8, 0);
        DockPanel.SetDock(i, Dock.Left);
        return new DockPanel { Children = { i, text } };
    }
    public static FrameworkElement IconBadge(string glyph, Tone tone, double size = 30) => new Grid
    {
        Width = size, Height = size,
        Children = { new System.Windows.Shapes.Ellipse { Fill = Brush(SoftBrush(tone)) }, Icon(glyph, size * 0.46, ToneBrush(tone)) },
    };
    public static FrameworkElement Pill(string text, Tone tone) => new Border
    {
        Background = Brush(SoftBrush(tone)), CornerRadius = new(10), Padding = new(9, 2, 9, 3), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
        Child = Text(text, 11.5, ToneBrush(tone), FontWeights.Medium, wrap: false),
    };
    public static FrameworkElement Keycap(string text) => new Border
    {
        Background = Brush("Well"), BorderBrush = Brush("Border"), BorderThickness = new(1, 1, 1, 2), CornerRadius = new(5), Padding = new(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Left, Child = Text(text, 12, "Ink", FontWeights.Medium, wrap: false),
    };
    public static StackPanel Stack(params UIElement?[] children) { var s = new StackPanel(); foreach (var c in children) if (c is not null) s.Children.Add(c); return s; }
    public static StackPanel Line(double gap, params UIElement?[] children)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in children) if (c is not null) { if (s.Children.Count > 0 && c is FrameworkElement f) f.Margin = new(gap, f.Margin.Top, f.Margin.Right, f.Margin.Bottom); s.Children.Add(c); }
        return s;
    }
    /// <summary>Buttons that go to the next line when they don't fit.</summary>
    public static WrapPanel Actions(params UIElement?[] children)
    {
        var w = new WrapPanel { Margin = new(0, 6, 0, 0) };
        foreach (var c in children) if (c is FrameworkElement f) { f.Margin = new(0, 4, 8, 0); w.Children.Add(f); }
        return w;
    }
    public static FrameworkElement RowBox(FrameworkElement content) { content.Margin = RowMargin; return content; }
    public static FrameworkElement InfoRow(string glyph, Func<string> title, Func<string> detail, Live l)
    {
        var d = l.Detail(detail); d.Margin = new(0, 2, 0, 0);
        var icon = IconBadge(glyph, Tone.Neutral); icon.Margin = new(0, 0, 12, 0); icon.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(icon, Dock.Left);
        return new DockPanel { Margin = RowMargin, Children = { icon, Stack(l.Text(title, 13, "Ink", FontWeights.Medium), d) } };
    }
    public static FrameworkElement Spinner()
    {
        var a = new System.Windows.Shapes.Ellipse { Width = 15, Height = 15, Stroke = Brush("Accent"), StrokeThickness = 2, StrokeDashArray = [14, 8], RenderTransformOrigin = new(0.5, 0.5), VerticalAlignment = VerticalAlignment.Center };
        var turn = new RotateTransform();
        a.RenderTransform = turn;
        if (SystemParameters.ClientAreaAnimation)
            a.Loaded += (_, _) => turn.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        return a;
    }

    /// <summary>A shell command with a copy button.</summary>
    public static FrameworkElement Snippet(string command, Live l)
    {
        bool copied = false;
        var words = new TextBox
        {
            Text = command, IsReadOnly = true, FontFamily = (FontFamily)Resources["MonoFont"], FontSize = 12, Background = Brushes.Transparent, BorderThickness = default, MinHeight = 0,
            Style = PlainText(), Foreground = Brush("Ink"),
        };
        AutomationProperties.SetName(words, command);
        Button copy = null!;
        copy = l.IconButton(Glyphs.Copy, () => L10n.Tr(copied ? "ui.copied" : "ui.copy_command"), async () =>
        {
            if (!TryCopy(command)) return;
            copied = true; l.Refresh(); copy.Content = Icon(Glyphs.Check, 13, "Positive"); Announce(copy, L10n.Tr("ui.copied"));
            await Task.Delay(1500);
            copied = false; l.Refresh(); copy.Content = Icon(Glyphs.Copy, 13, null);
        });
        copy.Width = copy.Height = 26;
        return new Border
        {
            Background = Brush("Field"), BorderBrush = Brush("Hairline"), BorderThickness = new(1), CornerRadius = new(7), Padding = new(10, 3, 4, 3), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 0),
            Child = Line(10, words, copy),
        };
    }
    internal static Style PlainText()
    {
        var s = new Style(typeof(TextBox));
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(UIElement.FocusableProperty, false);
        s.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(TextBox)) { VisualTree = host }));
        s.Setters.Add(new Setter(Control.VerticalAlignmentProperty, VerticalAlignment.Center));
        s.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, Style("FocusRing")));
        return s;
    }
    public static bool TryCopy(string text)
    {
        try { Clipboard.SetDataObject(text, true); return true; }
        catch (System.Runtime.InteropServices.ExternalException) { return false; } // Another program holds the clipboard.
    }

    /// <summary>Tells a screen reader what just happened.</summary>
    public static void Announce(DependencyObject? near, string text)
    {
        if (text.Length == 0 || near is not UIElement e || !AutomationPeer.ListenerExists(AutomationEvents.Notification)) return;
        (UIElementAutomationPeer.FromElement(e) ?? UIElementAutomationPeer.CreatePeerForElement(e))?
            .RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "Hyperglide.Settings");
    }
    public static void Open(string address)
    {
        try { ProgramStart.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

/// <summary>Rows with a hairline between those that take room.</summary>
internal sealed class RowStack : Panel
{
    private readonly List<double> lines = [];
    protected override Size MeasureOverride(Size available)
    {
        double height = 0, width = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new(available.Width, double.PositiveInfinity));
            height += c.DesiredSize.Height; width = Math.Max(width, c.DesiredSize.Width);
        }
        return new(double.IsInfinity(available.Width) ? width : available.Width, height);
    }
    protected override Size ArrangeOverride(Size size)
    {
        lines.Clear();
        double y = 0;
        foreach (UIElement c in InternalChildren)
        {
            double h = c.DesiredSize.Height;
            if (h > 0 && y > 0) lines.Add(y);
            c.Arrange(new(0, y, size.Width, h));
            y += h;
        }
        InvalidateVisual();
        return size;
    }
    protected override void OnRender(DrawingContext dc)
    {
        foreach (var y in lines) dc.DrawRectangle(Ui.Brush("Hairline"), null, new Rect(16, Math.Round(y), Math.Max(0, ActualWidth - 32), 1));
    }
}

/// <summary>Two elements beside each other when both fit, the second at the right edge; otherwise one under the other.</summary>
internal sealed class FitRow : Panel
{
    public double Gap { get; init; } = 16;
    /// <summary>The first element may wrap down to this width before the second moves under it.</summary>
    public double MinFirst { get; init; } = 190;
    private bool stacked;
    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count < 2) { if (InternalChildren.Count == 1) { InternalChildren[0].Measure(available); return InternalChildren[0].DesiredSize; } return default; }
        UIElement a = InternalChildren[0], b = InternalChildren[1];
        var free = new Size(double.PositiveInfinity, double.PositiveInfinity);
        a.Measure(free); b.Measure(free);
        double gap = b.DesiredSize.Width > 0 ? Gap : 0;
        stacked = Math.Min(a.DesiredSize.Width, MinFirst) + gap + b.DesiredSize.Width > available.Width;
        if (stacked)
        {
            a.Measure(new(available.Width, double.PositiveInfinity)); b.Measure(new(available.Width, double.PositiveInfinity));
            return new(Math.Min(available.Width, Math.Max(a.DesiredSize.Width, b.DesiredSize.Width)), a.DesiredSize.Height + (b.DesiredSize.Height > 0 ? 8 : 0) + b.DesiredSize.Height);
        }
        double left = double.IsInfinity(available.Width) ? double.PositiveInfinity : available.Width - gap - b.DesiredSize.Width;
        a.Measure(new(left, double.PositiveInfinity));
        return new(double.IsInfinity(available.Width) ? a.DesiredSize.Width + gap + b.DesiredSize.Width : available.Width, Math.Max(a.DesiredSize.Height, b.DesiredSize.Height));
    }
    protected override Size ArrangeOverride(Size size)
    {
        if (InternalChildren.Count == 1) InternalChildren[0].Arrange(new(size));
        if (InternalChildren.Count < 2) return size;
        UIElement a = InternalChildren[0], b = InternalChildren[1];
        if (stacked)
        {
            a.Arrange(new(0, 0, size.Width, a.DesiredSize.Height));
            b.Arrange(new(0, size.Height - b.DesiredSize.Height, Math.Min(size.Width, b.DesiredSize.Width), b.DesiredSize.Height));
            return size;
        }
        double gap = b.DesiredSize.Width > 0 ? Gap : 0;
        a.Arrange(new(0, (size.Height - a.DesiredSize.Height) / 2, Math.Max(0, size.Width - gap - b.DesiredSize.Width), a.DesiredSize.Height));
        b.Arrange(new(size.Width - b.DesiredSize.Width, (size.Height - b.DesiredSize.Height) / 2, b.DesiredSize.Width, b.DesiredSize.Height));
        return size;
    }
}
