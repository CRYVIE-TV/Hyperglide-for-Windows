using Hyperglide.Core;
using Windows.Win32.UI.Input.KeyboardAndMouse;
namespace Hyperglide.Platform;

/// <summary>A key to press: a virtual key (with Shift when the layout needs it), or a character sent as text.</summary>
internal readonly record struct ResolvedKey(ushort VirtualKey, bool AddShift, bool DropShift = false, char? Text = null);

/// <summary>Characters → keys on the layout of the window in front.</summary>
internal static class KeyboardLayout
{
    public static unsafe HKL Active
    {
        get
        {
            uint thread = PInvoke.GetWindowThreadProcessId(Win.Foreground, null);
            var layout = PInvoke.GetKeyboardLayout(thread);
            return layout.IsNull ? PInvoke.GetKeyboardLayout(0) : layout;
        }
    }

    /// <summary>Null when no key is known. A character that needs AltGr is sent as text when it is pressed alone, and with
    /// Ctrl, Alt or Win falls back to the key's usual place: Ctrl+AltGr is another shortcut.</summary>
    public static ResolvedKey? Resolve(KeyCombo combo, HKL layout)
    {
        var key = combo.Key;
        if (key.Length == 1 && !char.IsAsciiDigit(key[0]))
        {
            char c = key[0];
            bool shiftOnly = (combo.Modifiers & ~KeyModifiers.Shift) == 0;
            // `key ?` arrives as Shift and "/"; on this layout "?" may be elsewhere.
            if (combo.Modifiers.HasFlag(KeyModifiers.Shift) && KeyCodes.Shifted.FirstOrDefault(p => p.Value == key).Key is { Length: 1 } upper)
            {
                short s = PInvoke.VkKeyScanEx(upper[0], layout);
                if (s != -1 && (s >> 8) == 1) return new((ushort)(s & 0xFF), false);
                if (s != -1 && (s >> 8) == 0) return new((ushort)(s & 0xFF), false, DropShift: true);
                if (s != -1 && shiftOnly) return new(0, false, Text: upper[0]);
            }
            short scan = PInvoke.VkKeyScanEx(char.ToLowerInvariant(c), layout);
            if (scan != -1)
            {
                int state = scan >> 8;
                if (state is 0 or 1) return new((ushort)(scan & 0xFF), state == 1);
                if (combo.Modifiers == 0) return new(0, false, Text: c);
            }
            else if (combo.Modifiers == 0 && !KeyCodes.Codes.ContainsKey(key)) return new(0, false, Text: c);
        }
        return KeyCodes.KeyCode(key) is { } code ? new(code, false) : null;
    }

    /// <summary>What AltGr with this key types ("ą" for A on the Polish programmer's layout), or null.</summary>
    public static unsafe string? AltGrText(int virtualKey, bool shift, HKL layout)
    {
        var state = new byte[256];
        state[(int)VIRTUAL_KEY.VK_CONTROL] = state[(int)VIRTUAL_KEY.VK_MENU] = 0x80;
        if (shift) state[(int)VIRTUAL_KEY.VK_SHIFT] = 0x80;
        var text = new char[8];
        fixed (byte* s = state)
        fixed (char* t = text)
        {
            // Flag 4: don't change the thread's dead-key state.
            int n = PInvoke.ToUnicodeEx((uint)virtualKey, 0, s, t, text.Length, 4, layout);
            return n > 0 && !char.IsControl(text[0]) && !char.IsWhiteSpace(text[0]) ? new(text, 0, n) : null;
        }
    }
}
