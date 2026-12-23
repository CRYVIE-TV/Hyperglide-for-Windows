using System.Windows;
using System.Windows.Media;
namespace Hyperglide.Settings.UI;

/// <summary>Whether a window can't be drawn, and which: any other mistake that repeats is no reason to close one.</summary>
public static class LayoutFailure
{
    /// <summary>Thrown while something was measured or arranged, not by a timer or a click.</summary>
    public static bool IsOne(Exception e)
    {
        var trace = e.ToString();
        return trace.Contains("System.Windows.UIElement.Measure(", StringComparison.Ordinal) || trace.Contains("System.Windows.UIElement.Arrange(", StringComparison.Ordinal);
    }

    /// <summary>Something visible in it is still waiting for its layout, as what failed is.</summary>
    public static bool In(DependencyObject root)
    {
        if (root is UIElement e)
        {
            if (!e.IsVisible) return false;
            if (!e.IsMeasureValid || !e.IsArrangeValid) return true;
        }
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(root); i < n; i++)
            if (In(VisualTreeHelper.GetChild(root, i))) return true;
        return false;
    }
}
