using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
namespace Hyperglide.Settings.UI;

/// <summary>Questions and small editors shown over the window's content: the rest is dimmed and out of reach, Tab stays
/// inside, Esc is the second button. Better than a system message box: dark, in the interface language, and readable.</summary>
internal sealed class Overlay : Grid
{
    private readonly UIElement content;
    private readonly Stack<(Border Card, Action Cancel, IInputElement? Before)> open = new();

    public Overlay(UIElement content)
    {
        this.content = content;
        Children.Add(content);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || open.Count == 0) return;
            open.Peek().Cancel();
            e.Handled = true;
        };
    }
    public bool IsOpen => open.Count > 0;

    /// <summary>Shows a card; the returned action takes it away and gives the focus back.</summary>
    public Action Show(FrameworkElement body, string title, Action cancel, double width = 440)
    {
        var card = new Border
        {
            Width = width, MaxWidth = Math.Max(320, ActualWidth - 40), Background = Ui.Brush("Elevated"), BorderBrush = Ui.Brush("Border"), BorderThickness = new(1), CornerRadius = new(14), Padding = new(24), Child = body,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new(20),
            Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.55, Direction = 270 },
        };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(card, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(card, title);
        var dim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = card } };
        open.Push((card, cancel, Keyboard.FocusedElement));
        Enable(false);
        Children.Add(dim);
        card.Loaded += (_, _) => card.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        bool closed = false;
        return () =>
        {
            if (closed) return;
            closed = true;
            Children.Remove(dim);
            var before = open.Pop().Before;
            if (open.Count == 0) Enable(true); else ((UIElement)Children[^1]).IsEnabled = true;
            if (before is UIElement { IsVisible: true } b) b.Focus(); else content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
    }
    private void Enable(bool on)
    {
        foreach (UIElement c in Children) c.IsEnabled = on;
        content.Opacity = 1;
    }

    /// <summary>True for the first button. A destructive question starts with the focus on the other one.</summary>
    public Task<bool> Ask(string title, string message, string confirm, bool destructive, string? cancel = null)
    {
        var answer = new TaskCompletionSource<bool>();
        Action close = null!;
        void Say(bool yes) { close(); answer.TrySetResult(yes); }
        var yes = new Button { Content = confirm, Style = Ui.Style(destructive ? "ButtonDanger" : "ButtonAccent"), IsDefault = !destructive };
        var no = new Button { Content = cancel ?? L10n.Tr("provider.key.cancel"), Style = Ui.Style("ButtonBase") };
        AutomationProperties.SetAutomationId(yes, "dialog.confirm"); AutomationProperties.SetAutomationId(no, "dialog.cancel");
        yes.Click += (_, _) => Say(true);
        no.Click += (_, _) => Say(false);
        var head = Ui.Text(title, 16, "Ink", FontWeights.SemiBold);
        AutomationProperties.SetHeadingLevel(head, AutomationHeadingLevel.Level1);
        var text = Ui.Text(message, 13, "Ink2"); text.Margin = new(0, 8, 0, 20); text.LineHeight = 19;
        var buttons = Ui.Line(8, no, yes); buttons.HorizontalAlignment = HorizontalAlignment.Right;
        AutomationProperties.SetHelpText(no, message);
        close = Show(Ui.Stack(head, text, buttons), title, () => Say(false), 420);
        return answer.Task;
    }
}

/// <summary>A short confirmation at the bottom of the window.</summary>
internal static class Toast
{
    public static FrameworkElement Create(Live l, Func<string?> text)
    {
        var slot = l.Slot(text, _ => text() is not { } s ? null : new Border
        {
            Background = Ui.Brush("Elevated"), BorderBrush = Ui.Brush("Border"), BorderThickness = new(1), CornerRadius = new(17), Padding = new(14, 8, 16, 8),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.45, Direction = 270 },
            Child = Ui.Line(8, Ui.Icon(Glyphs.CheckCircle, 14, "Positive"), Ui.Text(s, 12.5, "Ink", FontWeights.Medium).With(t => AutomationProperties.SetLiveSetting(t, AutomationLiveSetting.Polite))),
        });
        slot.HorizontalAlignment = HorizontalAlignment.Center; slot.VerticalAlignment = VerticalAlignment.Bottom; slot.Margin = new(16, 0, 16, 18); slot.IsHitTestVisible = false;
        return slot;
    }
}
