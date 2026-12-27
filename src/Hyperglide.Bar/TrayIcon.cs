using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
namespace Hyperglide.Bar;

/// <summary>Menu entries TrayActions has no room for. An entry the app leaves null isn't in the menu.</summary>
public sealed record TrayExtras(Action? ClearAnnotations = null, Func<bool>? LaunchesAtLogin = null, Action<bool>? SetLaunchAtLogin = null, Action? ShowLicenses = null, Func<bool>? IsHalted = null, Action<bool>? SetHalted = null);

/// <summary>One menu entry; without a title, a separator.</summary>
internal sealed record TrayItem(string? Title, Action? Run = null, bool Enabled = true, bool Checked = false, bool Radio = false, bool Default = false, IReadOnlyList<TrayItem>? Items = null)
{
    public static readonly TrayItem Separator = new((string?)null);
}

/// <summary>What the tray menu contains, read anew each time it opens.</summary>
internal static class TrayMenu
{
    public static List<TrayItem> Build(TrayActions a, AppSettings settings, StudioMode? studio, BarPreferences? bar, TrayExtras extras, bool busy)
    {
        string Key(ShortcutRole role) => settings.HotKey(role) is { } k ? "\t" + k.DisplayName : "";
        bool conversation = a.IsConversationOn();
        var items = new List<TrayItem>
        {
            new(L10n.Tr("menu.open") + Key(ShortcutRole.Glide), a.ToggleBar, Default: true),
            new(L10n.Tr(conversation ? "menu.conversation.stop" : "menu.conversation.start") + Key(ShortcutRole.Conversation), a.ToggleConversation),
            new(L10n.Tr("menu.notes"), a.ShowShelf),
            new(L10n.Tr("menu.stop_task"), a.Stop, busy || a.CanStop()),
            new(L10n.Tr("menu.new_thread"), a.NewConversation, !busy),
            new(L10n.Tr("menu.wake_word"), () => settings.WakeWord = !settings.WakeWord, Checked: settings.WakeWord),
            new(L10n.Tr("menu.mute") + Key(ShortcutRole.Mute), () => settings.MicrophoneMuted = !settings.MicrophoneMuted, Checked: settings.MicrophoneMuted),
            TrayItem.Separator,
        };
        if (extras is { IsHalted: { } halted, SetHalted: { } set })
        {
            bool off = halted();
            items.Insert(4, new(L10n.Tr(off ? "menu.resume" : "menu.halt") + (off ? "" : Key(ShortcutRole.Halt)), () => set(!off)));
        }
        int group = items.Count;
        if (studio is not null)
        {
            items.Add(new(L10n.Tr("menu.presentation_mode"), () => studio.IsManual = !studio.IsManual, Checked: studio.IsActive));
            items.Add(new(L10n.Tr("menu.ptt_sounds"), () => studio.SoundsEnabled = !studio.SoundsEnabled, Checked: studio.SoundsEnabled));
        }
        if (extras.ClearAnnotations is { } clear) items.Add(new(L10n.Tr("menu.clear_annotations"), clear));
        if (items.Count > group) items.Add(TrayItem.Separator);
        if (bar is not null)
            items.Add(new(L10n.Tr("menu.bar_appearance"), Items:
            [
                new(L10n.Tr("menu.bar.classic"), () => bar.HybridBar = false, Checked: !bar.HybridBar, Radio: true),
                new(L10n.Tr("menu.bar.hybrid"), () => bar.HybridBar = true, Checked: bar.HybridBar, Radio: true),
            ]));
        if (extras is { LaunchesAtLogin: { } reads, SetLaunchAtLogin: { } sets })
        {
            bool on = reads();
            items.Add(new(L10n.Tr("menu.launch_at_login"), () => sets(!on), Checked: on));
        }
        items.Add(new(L10n.Tr("menu.settings"), a.OpenSettings));
        items.Add(new(L10n.Tr("menu.setup"), a.ShowOnboarding));
        if (extras.ShowLicenses is { } licenses) items.Add(new(L10n.Tr("menu.licenses"), licenses));
        items.Add(TrayItem.Separator);
        items.Add(new(L10n.Tr("menu.quit"), a.Quit));
        return items;
    }

    public static string Tip(bool busy, bool presenting, bool muted = false) => (busy ? L10n.Tr("menu.status.working") : presenting ? L10n.Tr("menu.status.presentation") : Brand.Name)
        + (muted ? " · " + L10n.Tr("app.sphere.muted") : "");

    /// <summary>Fits the shell's fixed buffers without splitting a character.</summary>
    public static string Fit(string s, int max)
    {
        s = s.ReplaceLineEndings(" ");
        if (s.Length <= max) return s;
        int cut = max - 1;
        if (char.IsHighSurrogate(s[cut - 1])) cut--;
        return s[..cut].TrimEnd() + "…";
    }
}

/// <summary>The notification-area icon. Left click opens the bar; right click, the menu key or Shift+F10 opens the menu.
/// It comes back when Explorer restarts.</summary>
public sealed class TrayIcon : ITrayIcon
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Data
    {
        public int Size; public nint Window; public uint Id, Flags, Message; public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags; public Guid Item; public nint BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IconInfo { public int IsIcon, X, Y; public nint Mask, Color; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint what, ref Data data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(nint h, uint msg, uint action, nint info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string cls, string? title);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint h);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern nint CreateIconIndirect(in IconInfo info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("gdi32.dll")] private static extern nint CreateBitmap(int w, int h, uint planes, uint bits, byte[]? data);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint o);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nint id, string? text);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(nint menu, uint item, bool byPosition);
    [DllImport("user32.dll")] private static extern bool CheckMenuRadioItem(nint menu, uint first, uint last, uint check, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint h, nint p);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("uxtheme.dll", EntryPoint = "#135")] private static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] private static extern void FlushMenuThemes();

    private const uint Callback = 0x8001; // WM_APP + 1
    private readonly TrayActions actions;
    private readonly AppSettings settings;
    private readonly StudioMode? studio;
    private readonly BarPreferences? bar;
    private readonly TrayExtras extras;
    private readonly NativeWindow window;
    private readonly uint taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private readonly DispatcherTimer retry = new() { Interval = TimeSpan.FromSeconds(2) };
    private (int Size, bool Busy, bool Light, bool Muted) drawn;
    private nint icon, balloon;
    private bool busy, added, menuOpen, disposed;

    /// <summary>studio adds the presentation and sounds entries, bar the appearance ones.</summary>
    public TrayIcon(TrayActions actions, AppSettings settings, StudioMode? studio = null, BarPreferences? bar = null, TrayExtras? extras = null)
    {
        (this.actions, this.settings, this.studio, this.bar, this.extras) = (actions, settings, studio, bar, extras ?? new());
        // Lets the native menu follow the dark app theme. Undocumented, so an older Windows may lack it: the menu is then light.
        try { SetPreferredAppMode(1); FlushMenuThemes(); } catch (EntryPointNotFoundException) { }
        window = new(Brand.Name, Native.WsExToolWindow) { Handler = Handle };
        ChangeWindowMessageFilterEx(window.Handle, taskbarCreated, 1, 0); // Explorer's message also reaches an elevated app.
        retry.Tick += (_, _) => Update();
        if (studio is not null) studio.Changed += Update;
        L10n.Changed += Update;
        settings.PropertyChanged += SettingChanged;
        Update();
    }
    private void SettingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(AppSettings.MicrophoneMuted)) Update(); }

    internal bool IsAdded => added;
    public void SetBusy(bool on) { if (busy != on) { busy = on; Update(); } }

    public void ShowNotification(string title, string text)
    {
        if (disposed) return;
        if (balloon == 0) balloon = MakeIcon(AppIcon.Image(GetSystemMetricsForDpi(11, Dpi)));
        var d = Fresh(0x10); // NIF_INFO
        (d.Title, d.Info, d.InfoFlags, d.BalloonIcon) = (TrayMenu.Fit(title, 63), TrayMenu.Fit(text, 255), 0x4 | 0x20 | 0x80, balloon); // User icon, large, respects quiet hours.
        Shell_NotifyIconW(1, ref d);
    }

    private Data Fresh(uint flags) => new() { Size = Marshal.SizeOf<Data>(), Window = window.Handle, Id = 1, Flags = flags, Tip = "", Info = "", Title = "" };
    private static uint Dpi => FindWindowW("Shell_TrayWnd", null) is var h and not 0 && GetDpiForWindow(h) is var dpi and > 0 ? dpi : 96;
    private static bool LightTaskbar => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;

    private void Update()
    {
        if (disposed) return;
        var look = (GetSystemMetricsForDpi(49, Dpi), busy, LightTaskbar, settings.MicrophoneMuted);
        nint old = 0;
        if (icon == 0 || look != drawn) { old = icon; drawn = look; icon = MakeIcon(AppIcon.Tray(look.Item1, busy, look.Item3, look.MicrophoneMuted)); }
        var d = Fresh(0x1 | 0x2 | 0x4 | 0x80); // Message, icon, tip, and the standard tooltip.
        (d.Message, d.Icon, d.Tip) = (Callback, icon, TrayMenu.Fit(TrayMenu.Tip(busy, studio?.IsActive == true, settings.MicrophoneMuted), 127));
        if (!added || !Shell_NotifyIconW(1, ref d))
        {
            Shell_NotifyIconW(2, ref d); // A stale one of this window.
            added = Shell_NotifyIconW(0, ref d);
            if (added) { d.Version = 4; Shell_NotifyIconW(4, ref d); }
        }
        // At sign-in the taskbar may not be there yet.
        if (added) retry.Stop(); else retry.Start();
        if (old != 0) DestroyIcon(old);
    }

    private nint? Handle(uint msg, nint w, nint l)
    {
        if (msg == taskbarCreated) { added = false; Update(); return 0; }
        if (msg is Native.WmSettingChange or Native.WmDpiChanged or Native.WmDisplayChange) { Later(Update); return null; }
        if (msg != Callback) return null;
        switch ((uint)l & 0xFFFF)
        {
            case 0x400 or 0x401: actions.ToggleBar(); break; // NIN_SELECT, NIN_KEYSELECT
            case 0x7B: OpenMenu((short)((long)w & 0xFFFF), (short)((long)w >> 16 & 0xFFFF)); break;
        }
        return 0;
    }
    private static void Later(Action a) => Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, a);

    private void OpenMenu(int x, int y)
    {
        if (menuOpen) return;
        var run = new List<Action>();
        nint menu = Fill(TrayMenu.Build(actions, settings, studio, bar, extras, busy), run);
        menuOpen = true;
        int chosen;
        try
        {
            SetForegroundWindow(window.Handle); // Otherwise the menu stays open when the user clicks elsewhere.
            chosen = TrackPopupMenuEx(menu, 0x100 | 0x2 | (SystemParameters.MenuDropAlignment ? 0x8u : 0), x, y, window.Handle, 0); // Returns the choice.
            PostMessageW(window.Handle, 0, 0, 0);
        }
        finally { menuOpen = false; DestroyMenu(menu); }
        if (chosen > 0 && chosen <= run.Count) Later(run[chosen - 1]);
    }

    private static nint Fill(IReadOnlyList<TrayItem> items, List<Action> run)
    {
        nint menu = CreatePopupMenu();
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Title is null) { AppendMenuW(menu, 0x800, 0, null); continue; }
            var title = item.Title.Replace("&", "&&");
            uint flags = (item.Enabled ? 0u : 0x1) | (item.Checked ? 0x8u : 0);
            if (item.Items is { } inner) { AppendMenuW(menu, flags | 0x10, Fill(inner, run), title); continue; }
            run.Add(item.Run ?? (() => { }));
            AppendMenuW(menu, flags, run.Count, title);
            if (item.Default) SetMenuDefaultItem(menu, (uint)i, true);
            if (item is { Radio: true, Checked: true }) CheckMenuRadioItem(menu, (uint)i, (uint)i, (uint)i, 0x400);
        }
        return menu;
    }

    private static nint MakeIcon(BitmapSource image)
    {
        int n = image.PixelWidth;
        var pixels = new byte[n * n * 4];
        image.CopyPixels(pixels, n * 4, 0);
        nint color = CreateBitmap(n, n, 1, 32, pixels), mask = CreateBitmap(n, n, 1, 1, new byte[(n + 15) / 16 * 2 * n]);
        nint made = CreateIconIndirect(new() { IsIcon = 1, Mask = mask, Color = color });
        DeleteObject(color);
        DeleteObject(mask);
        return made;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        retry.Stop();
        if (studio is not null) studio.Changed -= Update;
        L10n.Changed -= Update;
        settings.PropertyChanged -= SettingChanged;
        var d = Fresh(0);
        Shell_NotifyIconW(2, ref d);
        window.Dispose();
        if (icon != 0) DestroyIcon(icon);
        if (balloon != 0) DestroyIcon(balloon);
    }
}
