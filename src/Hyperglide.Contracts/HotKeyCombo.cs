using System.Windows.Input;
namespace Hyperglide;

public enum ShortcutRole { Glide, Conversation, AstraClip, Halt, Mute }

/// <summary>A global shortcut: a Windows virtual key plus modifiers. Stored as "&lt;vk&gt;:&lt;KeyModifiers&gt;".</summary>
public sealed record HotKeyCombo(int VirtualKey, KeyModifiers Modifiers)
{
    private const KeyModifiers CA = KeyModifiers.Control | KeyModifiers.Alt;
    public static readonly HotKeyCombo ControlAltSpace = new(0x20, CA);
    public static readonly HotKeyCombo ControlAltD = new('D', CA);
    public static readonly HotKeyCombo ControlAltV = new('V', CA);
    /// <summary>Q writes nothing with AltGr on a Polish keyboard.</summary>
    public static readonly HotKeyCombo ControlAltQ = new('Q', CA);
    /// <summary>J for Jarvis; Ctrl+Alt+M is often taken, and Discord mutes with Ctrl+Shift+M.</summary>
    public static readonly HotKeyCombo ControlAltJ = new('J', CA);

    public static IReadOnlyList<HotKeyCombo> Suggestions(ShortcutRole role) => role switch
    {
        ShortcutRole.Glide => [ControlAltSpace, new(0x20, KeyModifiers.Control | KeyModifiers.Shift), new('G', CA), new(0x20, KeyModifiers.Win | KeyModifiers.Alt)],
        ShortcutRole.Conversation => [ControlAltD, new('D', CA | KeyModifiers.Shift), new('R', CA), new(0x7D, 0)],
        ShortcutRole.Halt => [ControlAltQ, new('Q', CA | KeyModifiers.Shift), new(0x13, CA), new(0x7B, CA)],
        ShortcutRole.Mute => [ControlAltJ, new('M', CA | KeyModifiers.Shift), new('J', CA | KeyModifiers.Shift), new('W', CA)],
        _ => [ControlAltV, new('A', CA | KeyModifiers.Shift), new('V', CA | KeyModifiers.Shift), new(0x7C, 0)],
    };
    public static string RoleName(ShortcutRole role) => role switch
    {
        ShortcutRole.Glide => ProductName.Display,
        ShortcutRole.Conversation => L10n.Tr("shortcut.role.conversation"),
        ShortcutRole.Halt => L10n.Tr("menu.halt"),
        ShortcutRole.Mute => L10n.Tr("menu.mute"),
        _ => L10n.Tr("shortcut.role.astra_clip"),
    };
    public static bool CanBeCleared(ShortcutRole role) => role != ShortcutRole.Glide;

    public string StorageString => $"{VirtualKey}:{(int)Modifiers}";
    public static HotKeyCombo? Parse(string? s)
    {
        var parts = (s ?? "").Trim().Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], out int vk) && int.TryParse(parts[1], out int m)
            && vk is > 0 and < 255 && m is >= 0 and < 16 ? new(vk, (KeyModifiers)m) : null;
    }
    public bool IsFunctionKey => VirtualKey is >= 0x70 and <= 0x87;
    public string KeyName => VirtualKey switch
    {
        0x20 => "Space", 0x0D => "Enter", 0x09 => "Tab", 0x1B => "Esc", 0x08 => "Backspace", 0x2E => "Delete", 0x2D => "Insert",
        0x24 => "Home", 0x23 => "End", 0x21 => "Page Up", 0x22 => "Page Down", 0x25 => "←", 0x26 => "↑", 0x27 => "→", 0x28 => "↓",
        >= 0x70 and <= 0x87 => "F" + (VirtualKey - 0x6F),
        (>= '0' and <= '9') or (>= 'A' and <= 'Z') => ((char)VirtualKey).ToString(),
        >= 0x60 and <= 0x69 => "Num " + (VirtualKey - 0x60),
        0xBD => "-", 0xBB => "=", 0xDB => "[", 0xDD => "]", 0xDC => "\\", 0xBA => ";", 0xDE => "'", 0xBC => ",", 0xBE => ".", 0xBF => "/", 0xC0 => "`",
        _ => KeyInterop.KeyFromVirtualKey(VirtualKey).ToString(),
    };
    public string DisplayName => Modifiers == 0 ? KeyName : Modifiers.DisplayName() + "+" + KeyName;

    /// <summary>A localized reason why this can't be a global shortcut, or null.</summary>
    public string? ValidationProblem
    {
        get
        {
            if (VirtualKey is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5)) return L10n.Tr("shortcut.validation.unknown_key");
            if (VirtualKey == 0x1B) return L10n.Tr("shortcut.validation.escape_reserved");
            if (Modifiers == 0 && !IsFunctionKey) return L10n.Tr("shortcut.validation.need_modifier");
            if (Modifiers == KeyModifiers.Shift && !IsFunctionKey) return L10n.Tr("shortcut.validation.shift_alone");
            return Reserved.Contains(this) ? L10n.Format("shortcut.validation.system_reserved", DisplayName) : null;
        }
    }
    private static readonly HashSet<HotKeyCombo> Reserved =
    [
        new(0x20, KeyModifiers.Win), new(0x20, KeyModifiers.Alt), new(0x09, KeyModifiers.Alt), new(0x73, KeyModifiers.Alt), new(0x09, KeyModifiers.Win),
        new('L', KeyModifiers.Win), new('D', KeyModifiers.Win), new('S', KeyModifiers.Win | KeyModifiers.Shift), new(0x2E, CA),
        new('C', KeyModifiers.Control), new('V', KeyModifiers.Control), new('X', KeyModifiers.Control), new('Z', KeyModifiers.Control), new('A', KeyModifiers.Control), new('S', KeyModifiers.Control),
    ];
}
