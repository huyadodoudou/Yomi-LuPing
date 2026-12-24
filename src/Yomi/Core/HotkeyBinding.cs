using System.Text;

namespace Yomi.Core;

/// <summary>
/// A global hotkey (modifiers + key) that can be parsed from text like
/// "F9", "Ctrl+F9" or "Ctrl+Alt+Shift+R" and captured from a key press.
/// </summary>
public sealed record HotkeyBinding(uint Modifiers, uint VirtualKey)
{
    public const uint ModAlt = 0x1;
    public const uint ModControl = 0x2;
    public const uint ModShift = 0x4;
    public const uint ModWin = 0x8;

    public bool IsEmpty => VirtualKey == 0;

    public string KeyName => VirtualKeys.TryGetValue(VirtualKey, out var name) ? name : "?";

    public string Text
    {
        get
        {
            var sb = new StringBuilder(24);
            if ((Modifiers & ModControl) != 0) sb.Append("Ctrl+");
            if ((Modifiers & ModAlt) != 0) sb.Append("Alt+");
            if ((Modifiers & ModShift) != 0) sb.Append("Shift+");
            if ((Modifiers & ModWin) != 0) sb.Append("Win+");
            sb.Append(KeyName);
            return sb.ToString();
        }
    }

    public static HotkeyBinding None => new(0, 0);

    private static readonly Dictionary<uint, string> VirtualKeys = BuildVirtualKeys();
    private static readonly Dictionary<string, uint> NamedKeys = VirtualKeys
        .ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<uint, string> BuildVirtualKeys()
    {
        var map = new Dictionary<uint, string>();
        for (var i = 1; i <= 12; i++) map[(uint)(0x70 + i - 1)] = "F" + i;
        for (var c = 'A'; c <= 'Z'; c++) map[c] = c.ToString();
        for (var d = '0'; d <= '9'; d++) map[d] = d.ToString();
        map[0x2C] = "PrintScreen";
        map[0x2D] = "Insert";
        map[0x2E] = "Delete";
        map[0x24] = "Home";
        map[0x23] = "End";
        map[0x21] = "PageUp";
        map[0x22] = "PageDown";
        map[0x20] = "Space";
        return map;
    }

    private static bool IsFunctionKey(uint vk) => vk is >= 0x70 and <= 0x7B;

    /// <summary>Only F-keys may be used without a modifier (anything else would swallow typing).</summary>
    public static bool IsValid(uint modifiers, uint virtualKey) =>
        virtualKey != 0 && VirtualKeys.ContainsKey(virtualKey) && (modifiers != 0 || IsFunctionKey(virtualKey));

    public static bool TryParse(string? text, out HotkeyBinding binding)
    {
        binding = None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        uint modifiers = 0;
        uint vk = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModControl; continue;
                case "alt": modifiers |= ModAlt; continue;
                case "shift": modifiers |= ModShift; continue;
                case "win" or "windows": modifiers |= ModWin; continue;
            }
            if (!NamedKeys.TryGetValue(raw, out vk)) return false;
        }
        if (!IsValid(modifiers, vk)) return false;
        binding = new HotkeyBinding(modifiers, vk);
        return true;
    }

    public static HotkeyBinding Parse(string? text, HotkeyBinding fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return None; // empty = deliberately disabled
        return TryParse(text, out var binding) ? binding : fallback;
    }

    /// <summary>Builds a binding from a WinForms key event (e.g. from ProcessCmdKey).</summary>
    public static bool TryCreate(Keys keyData, out HotkeyBinding binding)
    {
        binding = None;
        var key = keyData & Keys.KeyCode;
        uint modifiers = 0;
        if ((keyData & Keys.Control) != 0) modifiers |= ModControl;
        if ((keyData & Keys.Alt) != 0) modifiers |= ModAlt;
        if ((keyData & Keys.Shift) != 0) modifiers |= ModShift;
        var vk = (uint)key;
        if (!IsValid(modifiers, vk)) return false;
        binding = new HotkeyBinding(modifiers, vk);
        return true;
    }

    public override string ToString() => Text;
}

