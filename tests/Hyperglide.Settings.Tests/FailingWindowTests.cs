using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Hyperglide.Settings.UI;
namespace Hyperglide.Settings.Tests;

/// <summary>23.12.2026: Windows Terminal was updated while Hyperglide ran, its font file was gone, and Settings › Voice failed 130 times in half a
/// second, with the microphone and the task on the same thread.</summary>
public class FailingWindowTests
{
    private sealed class Broken : FrameworkElement
    {
        public bool Fails;
        public int Asked;
        protected override Size MeasureOverride(Size available)
        {
            Asked++;
            return Fails ? throw new FileNotFoundException() : new(1, 1);
        }
    }

    [Fact] public void AFailingLayoutIsTriedForEverUnlessItsContentGoes() => Ui.Run(async _ =>
    {
        var inside = new Broken();
        using var window = new HwndSource(new("test") { WindowStyle = 0, Width = 50, Height = 50 }) { RootVisual = new System.Windows.Controls.Border { Child = inside } };
        using var fine = new HwndSource(new("fine") { WindowStyle = 0, Width = 50, Height = 50 }) { RootVisual = new System.Windows.Controls.Border { Child = new Broken() } };
        await Ui.Settle();
        Assert.False(LayoutFailure.In(window.RootVisual));
        var errors = new RepeatedErrors(() => Environment.TickCount64 / 1000.0);
        int seen = 0, ended = 0;
        (bool, bool) told = default;
        void Failed(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            seen++;
            if (errors.Report(e.Exception) != RepeatedErrors.Verdict.Break) return;
            ended++;
            Assert.True(LayoutFailure.IsOne(e.Exception));
            told = (LayoutFailure.In(window.RootVisual), LayoutFailure.In(fine.RootVisual));
            window.RootVisual = null;
        }
        Dispatcher.CurrentDispatcher.UnhandledException += Failed;
        try
        {
            inside.Fails = true;
            inside.InvalidateMeasure();
            for (int i = 0; i < 200 && ended == 0; i++) await Task.Delay(10);
            Assert.Equal((12, 1), (seen, ended));
            Assert.Equal((true, false), told); // Only the one that fails is to go.
            await Task.Delay(200);
            Assert.Equal(12, seen);
        }
        finally { Dispatcher.CurrentDispatcher.UnhandledException -= Failed; }
    });

    [Fact] public void AMistakeInATimerIsNoFailingWindow()
    {
        try { throw new InvalidOperationException("tick"); }
        catch (InvalidOperationException e) { Assert.False(LayoutFailure.IsOne(e)); }
    }

    [Fact] public void NoTextNeedsAFontOfAStoreApp() => Ui.Run(_ =>
    {
        foreach (var key in new[] { "TextFont", "MonoFont", "IconFont" })
            Assert.DoesNotContain("Cascadia", ((FontFamily)Hyperglide.Settings.UI.Ui.Resources[key]).Source);
        Assert.True(new Typeface((FontFamily)Hyperglide.Settings.UI.Ui.Resources["MonoFont"], FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var g));
        Assert.DoesNotContain("WindowsApps", g.FontUri.LocalPath, StringComparison.OrdinalIgnoreCase);
    });
}
