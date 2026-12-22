using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
namespace Hyperglide.Bar;

/// <summary>A dark drop-down in the bar's style, with the native menu's keyboard and accessibility behaviour.</summary>
internal static class BarMenu
{
    private const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
    private static readonly ControlTemplate MenuTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate @NS@ TargetType='ContextMenu'>
          <Border Margin='10,4,10,14' CornerRadius='11' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='5'>
            <ScrollViewer VerticalScrollBarVisibility='Hidden' HorizontalScrollBarVisibility='Disabled' CanContentScroll='False' MaxHeight='460'>
              <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle'/>
            </ScrollViewer>
          </Border>
        </ControlTemplate>
        """.Replace("@NS@", Ns));
    private static readonly ControlTemplate ItemTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate @NS@ TargetType='MenuItem'>
          <Border x:Name='Face' CornerRadius='7' Background='Transparent' Padding='0,5,12,6'>
            <Grid><Grid.ColumnDefinitions><ColumnDefinition Width='28'/><ColumnDefinition/></Grid.ColumnDefinitions>
              <TextBlock x:Name='Check' Text='&#xE73E;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='11' HorizontalAlignment='Center' VerticalAlignment='Center' Visibility='Hidden' Foreground='{TemplateBinding BorderBrush}'/>
              <ContentPresenter Grid.Column='1' ContentSource='Header' VerticalAlignment='Center'/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'><Setter TargetName='Check' Property='Visibility' Value='Visible'/></Trigger>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Face' Property='Background' Value='{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """.Replace("@NS@", Ns));

    public static ContextMenu Create()
    {
        var menu = new ContextMenu
        {
            Template = MenuTemplate, Placement = PlacementMode.Bottom, HasDropShadow = false, Background = Look.HighContrast ? SystemColors.WindowBrush : Look.Solid(0xFF202020), BorderBrush = Look.Hairline(0.14),
            HorizontalOffset = -10, VerticalOffset = 0, MinWidth = 220,
        };
        TextOptions.SetTextRenderingMode(menu, TextRenderingMode.Grayscale);
        menu.Opened += (_, _) => Look.ExcludePopup(menu);
        return menu;
    }

    public static MenuItem Item(string title, Action action, bool isChecked = false, bool enabled = true, string? tip = null)
    {
        var text = Look.Text(title, 13, Look.Primary);
        text.MaxWidth = 340;
        var item = new MenuItem { Header = text, Template = ItemTemplate, IsChecked = isChecked, IsEnabled = enabled, Tag = Look.HighContrast ? Look.Tint(Look.Accent, 0.3) : Look.White(0.1), BorderBrush = Look.Accent };
        // Highlighted text stays readable under high contrast because the highlight is the window color with an underline.
        if (Look.HighContrast) item.GotKeyboardFocus += (_, _) => text.TextDecorations = TextDecorations.Underline;
        if (Look.HighContrast) item.LostKeyboardFocus += (_, _) => text.TextDecorations = null;
        item.Click += (_, _) => action();
        Look.Name(item, title);
        Look.Tip(item, tip);
        return item;
    }

    public static UIElement Caption(string title)
    {
        var t = Look.Text(title, 11, Look.Tertiary, FontWeights.SemiBold);
        t.Margin = new(28, 7, 12, 3);
        t.IsHitTestVisible = false;
        return new MenuItemHost(t);
    }
    public static UIElement Line() => new MenuItemHost(new Border { Height = 1, Background = Look.Hairline(0.1), Margin = new(8, 5, 8, 5) });

    /// <summary>A Separator is the one item a menu's arrow keys and screen readers skip.</summary>
    private sealed class MenuItemHost : Separator
    {
        public MenuItemHost(UIElement content)
        {
            var f = new FrameworkElementFactory(typeof(ContentPresenter));
            f.SetBinding(ContentPresenter.ContentProperty, new System.Windows.Data.Binding("Tag") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            Tag = content;
            Template = new(typeof(Separator)) { VisualTree = f };
            if (content is TextBlock t) Look.Name(this, t.Text);
        }
        public override void OnApplyTemplate() { base.OnApplyTemplate(); IsEnabled = false; }
    }
}
