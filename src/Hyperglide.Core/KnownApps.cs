using System.Collections.ObjectModel;
using System.Text.Json;
namespace Hyperglide.Core;

/// <summary>Apps the rest of the code treats specially, by AppId: lower-case exe name without extension. A packaged app may come
/// with its package family name instead; Canonical turns the known ones into the exe name, so every list holds one name per app.</summary>
public static class KnownApps
{
    private static ReadOnlySet<string> Ids(params string[] ids) => new(new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase));

    /// <summary>Browsers: Ctrl+R reloads, Alt+Left and Alt+Right go back and forward, and Ctrl+L focuses the address bar. The one
    /// list for both instant commands and the app launcher (loading pages in the current tab).</summary>
    public static readonly IReadOnlySet<string> BrowserAppIds = Ids("chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen", "chromium",
        "librewolf", "waterfox", "floorp", "thorium", "comet");

    public static readonly IReadOnlySet<string> TerminalAppIds = Ids("windowsterminal", "cmd", "powershell", "pwsh", "conhost", "openconsole", "wezterm-gui",
        "alacritty", "mintty", "tabby", "hyper", "warp");

    /// <summary>Apps where Ctrl+T, Ctrl+W and Ctrl+Tab mean tabs: the browsers and File Explorer. Windows Terminal has its own keys.</summary>
    public static readonly IReadOnlySet<string> TabbedAppIds = Ids([.. BrowserAppIds, "explorer"]);

    /// <summary>Apps where Return sends a message.</summary>
    public static readonly IReadOnlySet<string> MessagingAppIds = Ids("discord", "discordptb", "discordcanary", "slack", "teams", "ms-teams", "msteams",
        "whatsapp", "whatsapp.root", "telegram", "messenger", "signal", "line", "wechat", "weixin", "skype", "viber", "element", "phoneexperiencehost", "kakaotalk", "zalo");

    public static readonly IReadOnlySet<string> MailAppIds = Ids("outlook", "olk", "hxoutlook", "thunderbird", "mailspring", "emclient", "mailbird");

    /// <summary>The name part of known package family names → exe name.</summary>
    private static readonly Dictionary<string, string> Packages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.WindowsTerminal"] = "windowsterminal", ["Microsoft.WindowsTerminalPreview"] = "windowsterminal",
        ["Microsoft.WindowsNotepad"] = "notepad", ["Microsoft.Paint"] = "mspaint", ["Microsoft.WindowsCalculator"] = "calculatorapp",
        ["Microsoft.OutlookForWindows"] = "olk", ["microsoft.windowscommunicationsapps"] = "hxoutlook", ["MSTeams"] = "ms-teams", ["MicrosoftTeams"] = "ms-teams",
        ["Microsoft.YourPhone"] = "phoneexperiencehost", ["Microsoft.SkypeApp"] = "skype", ["5319275A.WhatsAppDesktop"] = "whatsapp",
        ["TelegramMessengerLLP.TelegramDesktop"] = "telegram", ["FACEBOOK.317180B0BB486"] = "messenger", ["Facebook.Messenger"] = "messenger",
        ["91750D7E.Slack"] = "slack", ["SpotifyAB.SpotifyMusic"] = "spotify", ["TheBrowserCompany.Arc"] = "arc", ["Mozilla.Firefox"] = "firefox",
        ["windows.immersivecontrolpanel"] = "systemsettings", ["Microsoft.WindowsStore"] = "winstore.app", ["Microsoft.Windows.Photos"] = "photos",
        ["Microsoft.ScreenSketch"] = "snippingtool", ["Microsoft.Todos"] = "todo", ["Microsoft.MicrosoftStickyNotes"] = "stickynotes",
        ["Microsoft.ZuneMusic"] = "mediaplayer", ["Microsoft.WindowsCamera"] = "camera", ["Microsoft.PowerShell"] = "pwsh",
    };

    /// <summary>The lower-case AppId, with a known package family name ("Microsoft.WindowsTerminal_8wekyb3d8bbwe") as its exe name.</summary>
    public static string? Canonical(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return null;
        var id = appId.Trim();
        int publisher = id.LastIndexOf('_');
        if (Packages.TryGetValue(publisher > 0 ? id[..publisher] : id, out var known)) return known;
        id = id.ToLowerInvariant();
        return id.Ends(".exe") ? id[..^4] : id;
    }

    /// <summary>English names the model writes in `open` → parts of the AppId, where the exe or the localized name says something else.</summary>
    internal static readonly Dictionary<string, string[]> EnglishNames = new()
    {
        ["settings"] = ["systemsettings", "immersivecontrolpanel"], ["windows settings"] = ["systemsettings", "immersivecontrolpanel"],
        ["word"] = ["winword"], ["microsoft word"] = ["winword"], ["excel"] = ["excel"], ["microsoft excel"] = ["excel"],
        ["powerpoint"] = ["powerpnt"], ["microsoft powerpoint"] = ["powerpnt"], ["outlook"] = ["outlook", "olk"], ["mail"] = ["hxoutlook", "olk", "windowscommunicationsapps"],
        ["calendar"] = ["hxcalendar", "olk", "windowscommunicationsapps"], ["edge"] = ["msedge"], ["microsoft edge"] = ["msedge"],
        ["terminal"] = ["windowsterminal"], ["windows terminal"] = ["windowsterminal"], ["command prompt"] = ["cmd", "windowsterminal"],
        ["powershell"] = ["powershell", "pwsh", "windowsterminal"], ["paint"] = ["mspaint", "microsoft.paint"], ["calculator"] = ["calculator", "calc"],
        ["notepad"] = ["notepad"], ["task manager"] = ["taskmgr"], ["visual studio code"] = ["code"], ["vs code"] = ["code"], ["vscode"] = ["code"],
        ["visual studio"] = ["devenv"], ["snipping tool"] = ["snippingtool", "screensketch"], ["photos"] = ["photos"], ["camera"] = ["camera"],
        ["microsoft store"] = ["windowsstore", "winstore"], ["store"] = ["windowsstore", "winstore"], ["sticky notes"] = ["stickynotes"],
        ["control panel"] = ["control", "explorer"], ["registry editor"] = ["regedit"], ["phone link"] = ["yourphone", "phoneexperiencehost"],
        ["media player"] = ["mediaplayer", "zunemusic", "wmplayer"], ["clock"] = ["windowsalarms", "time"], ["teams"] = ["teams"], ["microsoft teams"] = ["teams"],
    };

    /// <summary>Lower-case display names of an app in English and Polish, for apps recognized by name.</summary>
    public static IReadOnlyList<string> NamesOf(string appId) => appId == "explorer"
        ? ["file explorer", "windows explorer", "explorer", "eksplorator plików", "eksplorator windows", "eksplorator"] : [];
}

/// <summary>Short tips about an app's quirks, shown to the model in the screen block while that app is in front. Built in for common
/// apps; Custom (from the user's AppNotes.json, keyed by AppId) adds to or replaces them.</summary>
public static class AppNotes
{
    private const string Browser = "Ctrl+L focuses the address bar; Ctrl+T opens a tab; type a URL then Enter to load it";
    private const string Terminal = "Enter runs the typed command: check commands before sending Enter; Ctrl+C interrupts the running program, it does not copy";

    public static readonly IReadOnlyDictionary<string, string> BuiltIn = new Dictionary<string, string>
    {
        ["chrome"] = Browser, ["msedge"] = Browser, ["brave"] = Browser, ["opera"] = Browser, ["vivaldi"] = Browser, ["firefox"] = Browser,
        ["arc"] = "Ctrl+L opens the command bar for URLs and search; Ctrl+T opens a new tab",
        ["explorer"] = "Ctrl+L focuses the address bar (type a path or shell:Downloads, then Enter); Delete moves the selection to the Recycle Bin and Shift+Delete erases it for good (destructive); F2 renames; Alt+Up opens the parent folder",
        ["windowsterminal"] = Terminal + "; Ctrl+Shift+C copies, Ctrl+Shift+T opens a tab",
        ["powershell"] = Terminal, ["pwsh"] = Terminal, ["cmd"] = Terminal, ["conhost"] = Terminal,
        ["code"] = "Ctrl+Shift+P opens the command palette; Ctrl+P opens a file by name",
        ["cursor"] = "Ctrl+Shift+P opens the command palette; Ctrl+P opens a file by name",
        ["discord"] = "Ctrl+K jumps to a channel or server; Enter sends a message; Shift+Enter adds a line break",
        ["slack"] = "Ctrl+K jumps to a channel or person; Enter sends a message; Shift+Enter adds a line break",
        ["ms-teams"] = "Ctrl+E focuses search; Alt+N starts a chat; Enter sends a message; Shift+Enter adds a line break",
        ["whatsapp"] = "Ctrl+F searches chats; Enter sends a message; Shift+Enter adds a line break",
        ["telegram"] = "Ctrl+K searches chats; Enter sends a message; Shift+Enter adds a line break",
        ["messenger"] = "Enter sends a message; Shift+Enter adds a line break",
        ["signal"] = "Ctrl+N starts a chat; Enter sends a message; Shift+Enter adds a line break",
        ["outlook"] = "Ctrl+N starts a message in Mail; Ctrl+Enter or Alt+S sends it (needs confirmation); Ctrl+R replies; Ctrl+E focuses search",
        ["olk"] = "Ctrl+N starts a message; Ctrl+Enter sends it (needs confirmation); Ctrl+R replies; the To field takes Enter between addresses",
        ["thunderbird"] = "Ctrl+N starts a message; Ctrl+Enter sends it (needs confirmation); Ctrl+R replies",
        ["notepad"] = "Ctrl+N makes a document (a tab in newer versions); Ctrl+S saves",
        ["winword"] = "Ctrl+N makes a document; Ctrl+S saves; Alt shows key tips for the ribbon; F12 is Save As",
        ["excel"] = "Enter commits a cell and moves down, Tab moves right; F2 edits a cell; Ctrl+G goes to a cell; in Name Box type an address then Enter",
        ["powerpnt"] = "Ctrl+M adds a slide; F5 starts the slide show, Esc ends it",
        ["spotify"] = "Space plays or pauses; Ctrl+K focuses search",
        ["systemsettings"] = "The search field at the top left finds a setting by name; `open \"ms-settings:display\"` and similar open a page directly",
        ["taskmgr"] = "End task closes a program without saving (destructive)",
    };

    private static volatile IReadOnlyDictionary<string, string> custom = new Dictionary<string, string>();

    /// <summary>Notes from the user, keyed by AppId (any case, or a package family name). An empty string hides a built-in note.</summary>
    public static IReadOnlyDictionary<string, string> Custom
    {
        get => custom;
        set => custom = new Dictionary<string, string>(value.GroupBy(p => KnownApps.Canonical(p.Key) ?? "").Select(g => g.Last())
            .Select(p => KeyValuePair.Create(KnownApps.Canonical(p.Key) ?? "", p.Value)));
    }

    public static string? Note(string? appId)
    {
        if (KnownApps.Canonical(appId) is not { } id) return null;
        var note = custom.GetValueOrDefault(id) ?? BuiltIn.GetValueOrDefault(id);
        return string.IsNullOrEmpty(note) ? null : note;
    }

    /// <summary>Parses an AppNotes.json file: {"chrome": "…"}. Invalid files give no notes.</summary>
    public static IReadOnlyDictionary<string, string> Parse(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return new Dictionary<string, string>(); }
    }

    /// <summary>The user's own notes: AppNotes.json in the data folder.</summary>
    public static string CustomFile => Path.Combine(ProductName.DataFolder, "AppNotes.json");

    /// <summary>Reads CustomFile into Custom (nothing when there is no such file). Call once at launch.</summary>
    public static void LoadCustom()
    {
        try { Custom = File.Exists(CustomFile) ? Parse(File.ReadAllText(CustomFile)) : new Dictionary<string, string>(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
