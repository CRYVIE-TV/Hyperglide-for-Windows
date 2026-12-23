using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
namespace Hyperglide.Bar.Demo;

/// <summary>The real windows with invented data: an interactive demo, and a short self-check that closes itself.</summary>
internal static class Live
{
    private delegate bool Each(nint h, nint l);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, Each each, nint l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint h, out uint a);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint h, int i);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Native.Pt p);

    internal static (CommandPanel, Overlay, TrayIcon) Build(Application app, Action<string> log)
    {
        var settings = new AppSettings { Model = "sonnet", AiActivationState = AIActivationState.Activated };
        var preferences = new BarPreferences();
        var studio = new StudioMode(settings, preferences);
        var catalog = new FakeCatalog(settings);
        var panel = new CommandPanel(settings, catalog, studio, preferences);
        panel.Delegate = new FakeApp(panel, catalog) { Log = log };
        var overlay = new Overlay(settings, studio);
        bool login = false;
        var tray = new TrayIcon(new(panel.Toggle, () => panel.Delegate.PanelRequestedStop(), panel.ToggleConversation, panel.ClearConversation, () => log("shelf"), () => log("settings"),
            () => log("setup"), app.Shutdown, () => panel.Model.Phase.IsBusy, () => false), settings, studio, preferences, new(overlay.ClearAnnotations, () => login, v => login = v, () => log("licenses")));
        return (panel, overlay, tray);
    }

    public static void Interactive()
    {
        L10n.SetSelection(InterfaceLanguage.Polish);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        TrayIcon? icon = null;
        var (panel, overlay, tray) = Build(app, s => icon!.ShowNotification("Hyperglide", s));
        icon = tray;
        panel.Show();
        var work = Native.MonitorAt(Native.Cursor).Work;
        overlay.ShowAnnotation(new(AnnotationKind.Box, new(work.MidX - 80, work.MidY - 25, 160, 50), ValueList<PointD>.Empty, "Przykładowa adnotacja", null, null));
        overlay.TaskEnded();
        app.Run();
        tray.Dispose(); overlay.Dispose(); panel.Dispose();
    }

    public static void Check(string report)
    {
        var text = new StringBuilder();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { text.AppendLine(e.Exception.ToString()); e.Handled = true; app.Shutdown(); };
        app.Startup += async (_, _) =>
        {
            var (panel, overlay, tray) = Build(app, _ => { });
            nint before = Native.GetForegroundWindow();
            panel.Show();
            await Task.Delay(400);
            text.AppendLine($"shown without focus: {Native.GetForegroundWindow() == before}, IsFocused {panel.IsFocused}, frame {panel.Window.Frame}");
            var area = Native.MonitorAt(Native.Cursor).Work;
            var mark = overlay.ShowAnnotation(new(AnnotationKind.Box, new(area.MidX - 60, area.MidY - 20, 120, 40), ValueList<PointD>.Empty, "Test", null, null));
            overlay.SetWorking(true);
            overlay.MoveAgentCursor(new(area.MidX, area.MidY), TimeSpan.Zero);
            overlay.MoveAgentCursor(new(area.MidX + 60, area.MidY + 60), TimeSpan.FromMilliseconds(180));
            overlay.ShowClickRipple(new(area.MidX + 60, area.MidY + 60));
            await Task.Delay(280);
            Describe(text);
            nint under = WindowFromPoint(new() { X = (int)area.MidX, Y = (int)area.MidY });
            text.AppendLine($"overlay is click-through: {!Native.IsOwn(under)}");
            overlay.RemoveAnnotation(mark);
            overlay.HideAgentCursor();
            overlay.SetWorking(false);
            await Task.Delay(500);
            text.AppendLine("--- after clearing");
            Describe(text);
            before = Native.GetForegroundWindow();
            panel.FocusInput();
            await Task.Delay(150);
            text.AppendLine($"FocusInput took the keyboard: window {panel.IsFocused}, field {System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox}");
            panel.Hide();
            await Task.Delay(300);
            text.AppendLine($"keyboard returned: {Native.GetForegroundWindow() == before}, visible {panel.IsVisible}");
            tray.SetBusy(true);
            text.AppendLine($"tray icon added: {tray.IsAdded}");
            tray.Dispose(); overlay.Dispose(); panel.Dispose();
            text.AppendLine("--- after dispose");
            Describe(text);
            app.Shutdown();
        };
        app.Run();
        File.WriteAllText(report, text.ToString());
    }

    private static void Describe(StringBuilder text) => EnumThreadWindows(GetCurrentThreadId(), (h, _) =>
    {
        if (!IsWindowVisible(h)) return true;
        var name = new StringBuilder(80);
        GetWindowTextW(h, name, 80);
        GetWindowDisplayAffinity(h, out uint affinity);
        text.AppendLine($"  \"{name}\" {Native.WindowRect(h)} ex 0x{GetWindowLongPtrW(h, -20):X} affinity 0x{affinity:X}");
        return true;
    }, 0);
}
