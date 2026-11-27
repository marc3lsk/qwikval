namespace QwikVal.Core;

/// <summary>A global hotkey as RegisterHotKey wants it.</summary>
public readonly record struct Hotkey(uint Modifiers, uint Vk)
{
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8;

    /// <summary>Parses "Win+Alt+V", "Ctrl+Shift+F12", "Alt+Space" … Avoid Ctrl+Alt on Slovak/German layouts (= AltGr).</summary>
    public static Hotkey Parse(string s)
    {
        uint mods = 0;
        uint? vk = null;
        foreach (var raw in s.Split('+'))
        {
            var part = raw.Trim();
            if (part.Length == 0) continue;
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= MOD_CONTROL; break;
                case "alt": mods |= MOD_ALT; break;
                case "shift": mods |= MOD_SHIFT; break;
                case "win" or "super" or "meta": mods |= MOD_WIN; break;
                default:
                    if (vk != null) throw new FormatException($"\"{s}\": more than one key");
                    vk = KeyCode(part.ToLowerInvariant()) ?? throw new FormatException($"\"{s}\": unknown key \"{part}\"");
                    break;
            }
        }
        if (vk == null) throw new FormatException($"\"{s}\": no key");
        if (mods == 0) throw new FormatException($"\"{s}\": needs at least one modifier (Ctrl, Alt, Shift, Win)");
        return new Hotkey(mods, vk.Value);
    }

    private static uint? KeyCode(string k)
    {
        if (k.Length == 1 && k[0] is >= 'a' and <= 'z') return (uint)char.ToUpperInvariant(k[0]);
        if (k.Length == 1 && k[0] is >= '0' and <= '9') return k[0];
        if (k.Length >= 2 && k[0] == 'f' && int.TryParse(k[1..], out int n) && n is >= 1 and <= 24) return (uint)(0x70 + n - 1);
        return k switch
        {
            "space" => 0x20,
            "insert" or "ins" => 0x2D,
            "delete" or "del" => 0x2E,
            "home" => 0x24,
            "end" => 0x23,
            "pageup" or "pgup" => 0x21,
            "pagedown" or "pgdn" => 0x22,
            "enter" or "return" => 0x0D,
            "tab" => 0x09,
            "`" or "backquote" => 0xC0,
            "," or "comma" => 0xBC,
            "." or "period" => 0xBE,
            "/" or "slash" => 0xBF,
            ";" or "semicolon" => 0xBA,
            "-" or "minus" => 0xBD,
            "=" or "equal" => 0xBB,
            "pause" => 0x13,
            "scrolllock" => 0x91,
            _ => null,
        };
    }
}
