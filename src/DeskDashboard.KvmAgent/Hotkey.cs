namespace DeskDashboard.KvmAgent;

/// <summary>A global hotkey such as "Ctrl+Alt+Win+K", as <c>RegisterHotKey</c> wants it.</summary>
public readonly record struct Hotkey(uint Modifiers, Keys Key)
{
    public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;

    /// <summary>Null if the text isn't modifiers plus exactly one key.</summary>
    public static Hotkey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        uint mods = 0;
        Keys? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= ModControl; break;
                case "alt": mods |= ModAlt; break;
                case "shift": mods |= ModShift; break;
                case "win" or "windows": mods |= ModWin; break;
                default:
                    if (key is not null) return null;
                    var name = raw.Length == 1 && char.IsDigit(raw[0]) ? "D" + raw : raw;
                    if (!Enum.TryParse<Keys>(name, ignoreCase: true, out var k) || k is Keys.None) return null;
                    key = k;
                    break;
            }
        }
        // A bare key would steal it from every app; require at least one modifier.
        return key is { } found && mods != 0 ? new Hotkey(mods, found) : null;
    }
}
