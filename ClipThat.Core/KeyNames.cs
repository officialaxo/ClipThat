namespace ClipThat.Core;

public static class KeyNames
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [0x08] = "Backspace", [0x13] = "Pause", [0x20] = "Space", [0x21] = "Page Up", [0x22] = "Page Down", [0x23] = "End", [0x24] = "Home",
        [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down", [0x2D] = "Insert", [0x2E] = "Delete", [0x91] = "Scroll Lock",
        // Small keyboards often send these from Fn combinations.
        [0x2C] = "Print Screen", [0xA6] = "Browser Back", [0xA7] = "Browser Forward", [0xA8] = "Browser Refresh", [0xA9] = "Browser Stop",
        [0xAA] = "Browser Search", [0xAB] = "Browser Favorites", [0xAC] = "Browser Home", [0xAD] = "Mute", [0xAE] = "Volume Down", [0xAF] = "Volume Up",
        [0xB0] = "Next Track", [0xB1] = "Previous Track", [0xB2] = "Stop Media", [0xB3] = "Play/Pause", [0xB4] = "Mail", [0xB5] = "Media Player",
        [0xB6] = "My Computer", [0xB7] = "Calculator",
        [0x6A] = "Num *", [0x6B] = "Num +", [0x6D] = "Num -", [0x6E] = "Num .", [0x6F] = "Num /",
        [0xBA] = ";", [0xBB] = "=", [0xBC] = ",", [0xBD] = "-", [0xBE] = ".", [0xBF] = "/", [0xC0] = "`", [0xDB] = "[", [0xDC] = "\\", [0xDD] = "]", [0xDE] = "'",
    };

    // Only for push to talk, which leaves the key working in the game.
    private static readonly Dictionary<int, string> TalkNames = new()
    {
        [0x04] = "Middle Mouse", [0x05] = "Mouse 4", [0x06] = "Mouse 5", [0x09] = "Tab", [0x0D] = "Enter", [0x14] = "Caps Lock",
        [0xA0] = "Left Shift", [0xA1] = "Right Shift", [0xA2] = "Left Ctrl", [0xA3] = "Right Ctrl", [0xA4] = "Left Alt", [0xA5] = "Right Alt",
    };

    public static bool CanTalk(int key) => key is > 2 and < 255 and not (0x1B or 0x5B or 0x5C);

    public static string For(int key, KeyModifiers modifiers)
    {
        var name = key switch
        {
            >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
            >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)key).ToString(),
            >= 0x60 and <= 0x69 => $"Num {key - 0x60}",
            _ => Names.GetValueOrDefault(key) ?? TalkNames.GetValueOrDefault(key),
        };
        return (modifiers.HasFlag(KeyModifiers.Ctrl) ? "Ctrl + " : "") + (modifiers.HasFlag(KeyModifiers.Alt) ? "Alt + " : "")
            + (modifiers.HasFlag(KeyModifiers.Shift) ? "Shift + " : "") + (name ?? $"Key {key}");
    }

    /// <summary>Keys used for typing or playing need a modifier, because the clip key stops reaching the game.</summary>
    public static bool Allowed(int key, KeyModifiers modifiers)
    {
        if (key is >= 0x70 and <= 0x87 or >= 0x60 and <= 0x6F or 0x13 or 0x91 or >= 0x21 and <= 0x24 or 0x2D or 0x2E or 0x2C or >= 0xA6 and <= 0xB7) return true;
        return (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt)) != 0 && (Names.ContainsKey(key) || key is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A);
    }
}
