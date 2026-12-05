using System.Text;

namespace HighTemplar.Windows.Hotkeys;

[Flags]
public enum ChordModifiers : uint { None = 0, Alt = 1, Ctrl = 2, Shift = 4, Win = 8 }

/// <summary>A parsed global hotkey: modifier set plus one Windows virtual-key code.</summary>
public readonly record struct HotkeyChord(ChordModifiers Modifiers, int VirtualKey)
{
    /// <summary>Normalized text, e.g. "Ctrl+Alt+Space". Round-trips through <see cref="TryParse"/>.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        if (Modifiers.HasFlag(ChordModifiers.Ctrl)) sb.Append("Ctrl+");
        if (Modifiers.HasFlag(ChordModifiers.Alt)) sb.Append("Alt+");
        if (Modifiers.HasFlag(ChordModifiers.Shift)) sb.Append("Shift+");
        if (Modifiers.HasFlag(ChordModifiers.Win)) sb.Append("Win+");
        sb.Append(KeyName(VirtualKey));
        return sb.ToString();
    }

    public static HotkeyChord Parse(string text) =>
        TryParse(text, out var chord, out var error) ? chord : throw new FormatException(error);

    public static bool TryParse(string? text, out HotkeyChord chord, out string error)
    {
        chord = default;
        error = "";
        if (string.IsNullOrWhiteSpace(text)) { error = "Hotkey is empty."; return false; }
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        // A literal plus key is written "Ctrl+Plus"; a trailing empty segment means a dangling '+'.
        if (parts.Any(p => p.Length == 0)) { error = "Hotkey has an empty part."; return false; }

        var mods = ChordModifiers.None;
        int key = 0;
        foreach (var part in parts)
        {
            if (ModifierFromName(part) is { } m)
            {
                if (mods.HasFlag(m)) { error = $"Modifier '{part}' is repeated."; return false; }
                mods |= m;
                continue;
            }
            if (key != 0) { error = "Hotkey has more than one non-modifier key."; return false; }
            key = KeyFromName(part);
            if (key == 0) { error = $"Unknown key '{part}'."; return false; }
        }
        if (key == 0) { error = "Hotkey needs a key besides modifiers."; return false; }
        bool functionKey = key is >= 0x70 and <= 0x87;
        if (mods == ChordModifiers.None && !functionKey)
        {
            error = "Hotkey needs at least one modifier unless it is a function key (F1 to F24).";
            return false;
        }
        chord = new HotkeyChord(mods, key);
        return true;
    }

    static ChordModifiers? ModifierFromName(string name) => name.ToLowerInvariant() switch
    {
        "ctrl" or "control" or "ctl" => ChordModifiers.Ctrl,
        "alt" or "option" => ChordModifiers.Alt,
        "shift" => ChordModifiers.Shift,
        "win" or "windows" or "super" or "meta" or "cmd" => ChordModifiers.Win,
        _ => null
    };

    static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["space"] = 0x20, ["spacebar"] = 0x20, ["enter"] = 0x0D, ["return"] = 0x0D, ["tab"] = 0x09,
        ["esc"] = 0x1B, ["escape"] = 0x1B, ["backspace"] = 0x08, ["bksp"] = 0x08,
        ["insert"] = 0x2D, ["ins"] = 0x2D, ["delete"] = 0x2E, ["del"] = 0x2E,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["pause"] = 0x13, ["printscreen"] = 0x2C, ["prtsc"] = 0x2C, ["scrolllock"] = 0x91, ["capslock"] = 0x14,
        ["numlock"] = 0x90,
        ["plus"] = 0xBB, ["minus"] = 0xBD, ["comma"] = 0xBC, ["period"] = 0xBE,
        ["semicolon"] = 0xBA, ["slash"] = 0xBF, ["backslash"] = 0xDC, ["backtick"] = 0xC0, ["grave"] = 0xC0,
        ["quote"] = 0xDE, ["lbracket"] = 0xDB, ["rbracket"] = 0xDD
    };

    static int KeyFromName(string name)
    {
        if (name.Length == 1)
        {
            char c = char.ToUpperInvariant(name[0]);
            if (c is >= 'A' and <= 'Z') return c;
            if (c is >= '0' and <= '9') return c;
        }
        if (name.Length is 2 or 3 && (name[0] is 'F' or 'f') && int.TryParse(name.AsSpan(1), out int f) && f is >= 1 and <= 24)
            return 0x70 + f - 1;
        return Named.TryGetValue(name, out int vk) ? vk : 0;
    }

    static string KeyName(int vk)
    {
        if (vk is >= 'A' and <= 'Z' or >= '0' and <= '9') return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6F);
        // Prefer the first (primary) name registered for the code.
        return vk switch
        {
            0x20 => "Space", 0x0D => "Enter", 0x09 => "Tab", 0x1B => "Esc", 0x08 => "Backspace",
            0x2D => "Insert", 0x2E => "Delete", 0x24 => "Home", 0x23 => "End", 0x21 => "PageUp", 0x22 => "PageDown",
            0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down", 0x13 => "Pause", 0x2C => "PrintScreen",
            0x91 => "ScrollLock", 0x14 => "CapsLock", 0x90 => "NumLock",
            0xBB => "Plus", 0xBD => "Minus", 0xBC => "Comma", 0xBE => "Period", 0xBA => "Semicolon", 0xBF => "Slash",
            0xDC => "Backslash", 0xC0 => "Backtick", 0xDE => "Quote", 0xDB => "LBracket", 0xDD => "RBracket",
            _ => "0x" + vk.ToString("X2")
        };
    }

    /// <summary>Virtual-key codes whose release ends a hold (the chord's key and its modifiers).</summary>
    public IReadOnlyList<int> ReleaseKeys()
    {
        var keys = new List<int> { VirtualKey };
        if (Modifiers.HasFlag(ChordModifiers.Ctrl)) keys.AddRange([0x11, 0xA2, 0xA3]);
        if (Modifiers.HasFlag(ChordModifiers.Alt)) keys.AddRange([0x12, 0xA4, 0xA5]);
        if (Modifiers.HasFlag(ChordModifiers.Shift)) keys.AddRange([0x10, 0xA0, 0xA1]);
        if (Modifiers.HasFlag(ChordModifiers.Win)) keys.AddRange([0x5B, 0x5C]);
        return keys;
    }
}
