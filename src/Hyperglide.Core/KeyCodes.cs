namespace Hyperglide.Core;

public static class KeyComboText
{
    /// <summary>Whether this key inserts a character (a letter, digit, sign or space, also with Shift). Ctrl+Alt is AltGr,
    /// which types letters such as "ą" on many layouts; Alt alone opens menus.</summary>
    public static bool TypesCharacter(this KeyCombo c)
    {
        if (c.Modifiers.HasFlag(KeyModifiers.Win) || !(c.Key.Length == 1 || c.Key == "space")) return false;
        return c.Modifiers.HasFlag(KeyModifiers.Control) == c.Modifiers.HasFlag(KeyModifiers.Alt);
    }

    /// <summary>Whether this shortcut inserts stored text: Ctrl+V with any other modifiers, Win+V (clipboard history)
    /// or Shift+Insert.</summary>
    public static bool Pastes(this KeyCombo c) =>
        (c.Key == "v" && (c.Modifiers & (KeyModifiers.Control | KeyModifiers.Win)) != 0)
        || (c.Key == "insert" && c.Modifiers.HasFlag(KeyModifiers.Shift));

    /// <summary>Whether this key puts text into the focused field.</summary>
    public static bool EntersText(this KeyCombo c) => c.TypesCharacter() || c.Pastes();

    /// <summary>Tab or Shift+Tab: the next key may go to another field.</summary>
    public static bool TabsToAnotherField(this KeyCombo c) => c.Key == "tab" && (c.Modifiers & ~KeyModifiers.Shift) == 0;

    /// <summary>The character of a key that can move the focus: a Tab, or a Return (a two-step sign-in).</summary>
    public static string? FocusMovingKey(this KeyCombo c) => c.TabsToAnotherField() ? "\t" : c.IsReturn() ? "\n" : null;

    public static bool IsReturn(this KeyCombo c) => c.Key is "return" or "keypadenter";
}

/// <summary>Key names → Windows virtual key codes (US layout), and modifier parsing. Punctuation codes depend on the
/// layout; the actuation layer translates characters through the active layout and uses these as a fallback.</summary>
public static class KeyCodes
{
    /// <summary>Canonical key name → virtual key code. "delete" is the Delete key, "backspace" is Backspace.</summary>
    public static readonly IReadOnlyDictionary<string, ushort> Codes = MakeCodes();

    private static Dictionary<string, ushort> MakeCodes()
    {
        var m = new Dictionary<string, ushort>
        {
            ["backspace"] = 0x08, ["tab"] = 0x09, ["return"] = 0x0D, ["keypadenter"] = 0x0D, ["pause"] = 0x13, ["capslock"] = 0x14,
            ["escape"] = 0x1B, ["space"] = 0x20, ["pageup"] = 0x21, ["pagedown"] = 0x22, ["end"] = 0x23, ["home"] = 0x24,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["printscreen"] = 0x2C, ["insert"] = 0x2D,
            ["delete"] = 0x2E, ["help"] = 0x2F, ["win"] = 0x5B, ["contextmenu"] = 0x5D, ["numlock"] = 0x90, ["scrolllock"] = 0x91,
            ["mute"] = 0xAD, ["volumedown"] = 0xAE, ["volumeup"] = 0xAF,
            ["nexttrack"] = 0xB0, ["previoustrack"] = 0xB1, ["stopmedia"] = 0xB2, ["playpause"] = 0xB3,
            [";"] = 0xBA, ["="] = 0xBB, [","] = 0xBC, ["-"] = 0xBD, ["."] = 0xBE, ["/"] = 0xBF, ["`"] = 0xC0,
            ["["] = 0xDB, ["\\"] = 0xDC, ["]"] = 0xDD, ["'"] = 0xDE,
        };
        for (char c = 'a'; c <= 'z'; c++) m[c.ToString()] = (ushort)(c - 32);
        for (char c = '0'; c <= '9'; c++) m[c.ToString()] = c;
        for (int n = 1; n <= 24; n++) m["f" + n] = (ushort)(0x6F + n);
        return m;
    }

    /// <summary>Keys SendInput must send with KEYEVENTF_EXTENDEDKEY.</summary>
    public static readonly IReadOnlySet<string> ExtendedKeys = new HashSet<string>
    {
        "keypadenter", "pageup", "pagedown", "end", "home", "left", "up", "right", "down", "printscreen", "insert", "delete",
        "win", "contextmenu", "numlock", "mute", "volumedown", "volumeup", "nexttrack", "previoustrack", "stopmedia", "playpause",
    };

    /// <summary>Friendly aliases → canonical names.</summary>
    public static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>
    {
        ["enter"] = "return", ["ret"] = "return", ["newline"] = "return", ["⏎"] = "return", ["↩"] = "return",
        ["numenter"] = "keypadenter", ["numpadenter"] = "keypadenter",
        ["esc"] = "escape", ["⎋"] = "escape",
        ["bksp"] = "backspace", ["back"] = "backspace", ["⌫"] = "backspace",
        ["del"] = "delete", ["fwddelete"] = "delete", ["forwarddelete"] = "delete", ["forward_delete"] = "delete", ["⌦"] = "delete",
        ["ins"] = "insert", ["prtsc"] = "printscreen", ["prtscn"] = "printscreen", ["prtscr"] = "printscreen", ["print_screen"] = "printscreen",
        ["spacebar"] = "space", ["␣"] = "space",
        ["arrowup"] = "up", ["uparrow"] = "up", ["↑"] = "up",
        ["arrowdown"] = "down", ["downarrow"] = "down", ["↓"] = "down",
        ["arrowleft"] = "left", ["leftarrow"] = "left", ["←"] = "left",
        ["arrowright"] = "right", ["rightarrow"] = "right", ["→"] = "right",
        ["pgup"] = "pageup", ["page_up"] = "pageup", ["pgdn"] = "pagedown", ["pgdown"] = "pagedown", ["page_down"] = "pagedown",
        ["equal"] = "=", ["equals"] = "=", ["plus"] = "=", ["minus"] = "-", ["dash"] = "-", ["hyphen"] = "-",
        ["comma"] = ",", ["period"] = ".", ["dot"] = ".", ["slash"] = "/", ["backslash"] = "\\",
        ["semicolon"] = ";", ["quote"] = "'", ["apostrophe"] = "'", ["grave"] = "`", ["backtick"] = "`",
        ["leftbracket"] = "[", ["rightbracket"] = "]", ["bracketleft"] = "[", ["bracketright"] = "]",
        ["caps"] = "capslock", ["apps"] = "contextmenu", ["menu"] = "contextmenu",
        ["windows"] = "win", ["super"] = "win", ["meta"] = "win",
        ["volumemute"] = "mute", ["mediaplaypause"] = "playpause", ["medianext"] = "nexttrack", ["mediaprevious"] = "previoustrack",
    };

    /// <summary>Shifted characters → base key. Lets the model write `key ctrl+?`.</summary>
    public static readonly IReadOnlyDictionary<string, string> Shifted = new Dictionary<string, string>
    {
        ["!"] = "1", ["@"] = "2", ["#"] = "3", ["$"] = "4", ["%"] = "5", ["^"] = "6", ["&"] = "7", ["*"] = "8", ["("] = "9", [")"] = "0",
        ["_"] = "-", ["+"] = "=", ["{"] = "[", ["}"] = "]", ["|"] = "\\", [":"] = ";", ["\""] = "'", ["<"] = ",", [">"] = ".",
        ["?"] = "/", ["~"] = "`",
    };

    /// <summary>Modifier word → modifier. A Mac's command key is Ctrl here.</summary>
    public static KeyModifiers? Modifier(string raw) => raw.ToLowerInvariant() switch
    {
        "ctrl" or "control" or "ctl" or "⌃" or "cmd" or "command" or "⌘" => KeyModifiers.Control,
        "shift" or "⇧" => KeyModifiers.Shift,
        "alt" or "opt" or "option" or "⌥" => KeyModifiers.Alt,
        "altgr" => KeyModifiers.Control | KeyModifiers.Alt,
        "win" or "windows" or "super" or "meta" or "⊞" => KeyModifiers.Win,
        _ => null,
    };

    /// <summary>Canonical key name for a raw token (after alias resolution), or null if unknown.</summary>
    public static string? CanonicalKey(string raw)
    {
        var lower = raw.ToLowerInvariant();
        return Codes.ContainsKey(lower) ? lower : Aliases.GetValueOrDefault(lower);
    }

    public static ushort? KeyCode(string canonical) => Codes.TryGetValue(canonical, out var c) ? c : null;

    /// <summary>Parses one combo token like `ctrl+shift+t`, `alt+f4`, `tab*3`, `ctrl++`, `ctrl+?`, `win`.</summary>
    public static KeyCombo? ParseCombo(string token)
    {
        var text = token.Trim();
        if (text.Length == 0) return null;

        // Repeat suffix: tab*3, down*10 (but a bare "*" is not a repeat).
        int repeat = 1, star = text.LastIndexOf('*');
        if (star > 0 && int.TryParse(text.AsSpan(star + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
        {
            repeat = Math.Min(n, 100);
            text = text[..star];
        }

        // Split on "+", treating a trailing "++" as the plus key.
        List<string> parts = text == "+" ? ["+"]
            : text.Ends("++") ? [.. text[..^2].Split('+', StringSplitOptions.RemoveEmptyEntries), "+"]
            : [.. text.Split('+', StringSplitOptions.RemoveEmptyEntries)];
        if (parts.Count == 0) return null;

        var keyRaw = parts[^1];
        KeyModifiers mods = 0;
        foreach (var part in parts.SkipLast(1))
        {
            if (Modifier(part) is not { } m) return null;
            mods |= m;
        }
        // A modifier alone is no key press, except the Windows key by itself (Start).
        if (Modifier(keyRaw) is { } alone && (alone != KeyModifiers.Win || mods != 0)) return null;

        // A lone uppercase letter means Shift + letter (`key A`). With other modifiers the case is ignored:
        // models write `Ctrl+C` meaning Ctrl+C, not Ctrl+Shift+C.
        if (mods == 0 && keyRaw.Length == 1 && char.IsLetter(keyRaw[0]) && char.IsUpper(keyRaw[0]) && CanonicalKey(keyRaw) is { } letter)
            return new KeyCombo(KeyModifiers.Shift, letter, repeat);
        if (CanonicalKey(keyRaw) is { } key) return new KeyCombo(mods, key, repeat);
        return Shifted.TryGetValue(keyRaw, out var baseKey) ? new KeyCombo(mods | KeyModifiers.Shift, baseKey, repeat) : null;
    }
}
