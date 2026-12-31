namespace Hyperglide.Platform;

/// <summary>Hyperglide's own windows, as actuation sees them. Perception leaves them out, so input must act as if they weren't there:
/// they give up keyboard focus before keys are posted, and let mouse events through over a pointer target.</summary>
internal static class OwnWindows
{
    private static readonly TimeSpan HandBack = TimeSpan.FromMilliseconds(400);

    public static bool HaveKeyboard => Win.Pid(Win.Foreground) == Win.OwnPid;

    public static Task<bool> ReleaseKeyboardAsync(nint to) =>
        !HaveKeyboard ? Task.FromResult(true) : to == 0 ? Task.FromResult(false) : WindowActivator.ActivateAsync(to, HandBack, CancellationToken.None);

    /// <summary>Windows that already let the mouse through (the overlay) are left alone.</summary>
    public static IDisposable? LetMouseThrough(IReadOnlyList<PointD> points)
    {
        const WINDOW_EX_STYLE through = WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_LAYERED;
        var changed = Win.TopLevel(h => Win.Pid(h) == Win.OwnPid && Win.IsShown(h) && !Win.ExStyle(h).HasFlag(WINDOW_EX_STYLE.WS_EX_TRANSPARENT) && points.Any(Win.Frame(h).Contains))
            .Select(h => (Window: h, Before: Win.ExStyle(h))).ToList();
        if (changed.Count == 0)
        {
            System.Diagnostics.Debug.WriteLine($"[OwnWindows.LetMouseThrough] No windows to make transparent for points: {string.Join(", ", points)}");
            return null;
        }
        foreach (var (h, before) in changed)
        {
            var frame = Win.Frame(h);
            var title = Win.Title(h);
            System.Diagnostics.Debug.WriteLine($"[OwnWindows.LetMouseThrough] Making HWND {h} transparent (was {before}), frame={frame}, title='{title}'");
            PInvoke.SetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)(before | through));
            // A window that wasn't layered shows nothing until its opacity is set.
            if (!before.HasFlag(WINDOW_EX_STYLE.WS_EX_LAYERED)) PInvoke.SetLayeredWindowAttributes(h, default, 255, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        }
        return new Restore(changed);
    }

    private sealed class Restore(List<(HWND Window, WINDOW_EX_STYLE Before)> windows) : IDisposable
    {
        public void Dispose()
        {
            foreach (var (h, before) in windows)
            {
                if (PInvoke.IsWindow(h))
                {
                    var frame = Win.Frame(h);
                    var title = Win.Title(h);
                    System.Diagnostics.Debug.WriteLine($"[OwnWindows.Restore] Restoring HWND {h} to {before}, frame={frame}, title='{title}'");
                    PInvoke.SetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (int)before);
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"[OwnWindows.Restore] HWND {h} no longer exists");
                }
            }
        }
    }
}
