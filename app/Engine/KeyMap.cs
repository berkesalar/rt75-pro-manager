namespace Rt75;

/// <summary>What a key does, as the four bytes the keyboard stores.</summary>
/// <param name="Kind">0 = up to three keys of a normal keyboard at once, 1 = mouse, 3 = media key, 8 = profile, 10 = Fn and the like, 13 = lighting, 14 = connection.</param>
public readonly record struct KeyAction(byte Kind, byte A, byte B, byte C)
{
    public static readonly KeyAction Nothing = default, Fn = new(10, 1, 0, 0);
    const byte FirstModifier = 0xE0, LastModifier = 0xE7;

    /// <summary>One key of a normal keyboard, by its number in the USB standard.</summary>
    public static KeyAction Press(byte usage) => new(0, 0, usage, 0);

    /// <summary>A key together with up to two modifiers (Ctrl, Shift, Alt, Win).</summary>
    public static KeyAction Shortcut(IReadOnlyList<byte> modifiers, byte usage) => modifiers.Count switch
    {
        0 => Press(usage),
        1 => new(0, 0, modifiers[0], usage),
        2 => new(0, modifiers[0], modifiers[1], usage),
        _ => throw new ArgumentException("The keyboard has room for two modifiers and a key.")
    };

    static bool IsModifier(byte usage) => usage is >= FirstModifier and <= LastModifier;

    /// <summary>The keys it presses, if it is a key or a shortcut.</summary>
    public IEnumerable<byte> Usages => Kind == 0 ? new[] { A, B, C }.Where(u => u != 0) : [];

    /// <summary>The modifiers and the key of a shortcut; a lone modifier counts as the key.</summary>
    public (byte[] Modifiers, byte Key) Parts
    {
        get
        {
            byte[] used = [.. Usages], plain = [.. used.Where(u => !IsModifier(u))];
            return plain.Length > 0 ? ([.. used.Where(IsModifier)], plain[^1]) : used.Length > 0 ? (used[..^1], used[^1]) : ([], (byte)0);
        }
    }

    static KeyChoice? Find(KeyAction action) => KeyActions.All.FirstOrDefault(a => a.Action == action);

    public string Name => Find(this)?.Name
        ?? (Kind != 0 ? $"Other ({Kind:X2} {A:X2} {B:X2} {C:X2})" : string.Join(" + ", Usages.Select(u => Find(Press(u))?.Name.Replace("Left ", "") ?? $"Key {u:X2}")));

    /// <summary>For the picture of the keyboard.</summary>
    public string Short => Find(this)?.Short ?? (Kind != 0 ? "other" : string.Join("+", Usages.Select(u => Find(Press(u))?.Short ?? "?")));
}

/// <summary>Something a key can be set to.</summary>
/// <param name="ScanCode">What Windows reports for it, as in Keys.All; 0 if it is not a normal key.</param>
public sealed record KeyChoice(string Group, string Name, string Short, KeyAction Action, int ScanCode = 0);

public static class KeyActions
{
    public const string KeysGroup = "Keys";

    public static readonly IReadOnlyList<KeyChoice> All = [.. Make()];
    public static readonly IReadOnlyList<string> Groups = [.. All.Select(a => a.Group).Distinct()];

    static IEnumerable<KeyChoice> Make()
    {
        static KeyChoice Key(string group, int usage, int scanCode, string name, string? brief = null) => new(group, name, brief ?? name, KeyAction.Press((byte)usage), scanCode);
        const string numpad = "Number pad", media = "Media", mouse = "Mouse", board = "Keyboard functions";

        int[] letters = [0x1E, 0x30, 0x2E, 0x20, 0x12, 0x21, 0x22, 0x23, 0x17, 0x24, 0x25, 0x26, 0x32, 0x31, 0x18, 0x19, 0x10, 0x13, 0x1F, 0x14, 0x16, 0x2F, 0x11, 0x2D, 0x15, 0x2C];
        for (int i = 0; i < 26; i++)
            yield return Key(KeysGroup, 4 + i, letters[i], $"{(char)('A' + i)}");
        for (int i = 0; i < 10; i++)
            yield return Key(KeysGroup, 0x1E + i, 2 + i, $"{(i + 1) % 10}");
        foreach (var (usage, code, name, brief) in new (int, int, string, string?)[]
        {
            (0x28, 0x1C, "Enter", null), (0x29, 1, "Esc", null), (0x2A, 0x0E, "Backspace", "Bksp"), (0x2B, 0x0F, "Tab", null), (0x2C, 0x39, "Space", null),
            (0x2D, 0x0C, "-", null), (0x2E, 0x0D, "=", null), (0x2F, 0x1A, "[", null), (0x30, 0x1B, "]", null), (0x31, 0x2B, "\\", null), (0x33, 0x27, ";", null), (0x34, 0x28, "'", null), (0x35, 0x29, "`", null),
            (0x36, 0x33, ",", null), (0x37, 0x34, ".", null), (0x38, 0x35, "/", null), (0x64, 0x56, "Extra key of ISO keyboards", "ISO"), (0x39, 0x3A, "Caps Lock", "Caps")
        })
            yield return Key(KeysGroup, usage, code, name, brief);
        for (int i = 0; i < 12; i++)
            yield return Key(KeysGroup, 0x3A + i, i < 10 ? 0x3B + i : 0x57 + i - 10, $"F{i + 1}");
        for (int i = 0; i < 12; i++)
            yield return Key(KeysGroup, 0x68 + i, i < 11 ? 0x64 + i : 0x76, $"F{i + 13}");
        foreach (var (usage, code, name, brief) in new (int, int, string, string?)[]
        {
            (0x46, 0xE037, "Print Screen", "PrtSc"), (0x47, 0x46, "Scroll Lock", "ScrLk"), (0x48, 0x45, "Pause", null), (0x49, 0xE052, "Insert", "Ins"), (0x4A, 0xE047, "Home", null), (0x4B, 0xE049, "Page Up", "PgUp"),
            (0x4C, 0xE053, "Delete", "Del"), (0x4D, 0xE04F, "End", null), (0x4E, 0xE051, "Page Down", "PgDn"), (0x4F, 0xE04D, "Right", null), (0x50, 0xE04B, "Left", null), (0x51, 0xE050, "Down", null), (0x52, 0xE048, "Up", null), (0x65, 0xE05D, "Menu", null),
            (0xE0, 0x1D, "Left Ctrl", "Ctrl"), (0xE1, 0x2A, "Left Shift", "Shift"), (0xE2, 0x38, "Left Alt", "Alt"), (0xE3, 0xE05B, "Left Win", "Win"),
            (0xE4, 0xE01D, "Right Ctrl", "RCtrl"), (0xE5, 0x36, "Right Shift", "RShift"), (0xE6, 0xE038, "Right Alt", "RAlt"), (0xE7, 0xE05C, "Right Win", "RWin")
        })
            yield return Key(KeysGroup, usage, code, name, brief);

        int[] pad = [0x4F, 0x50, 0x51, 0x4B, 0x4C, 0x4D, 0x47, 0x48, 0x49, 0x52];
        for (int i = 0; i < 10; i++)
            yield return Key(numpad, 0x59 + i, pad[i], $"Number pad {(i + 1) % 10}", $"N{(i + 1) % 10}");
        foreach (var (usage, code, name, brief) in new[]
        {
            (0x53, 0xE045, "Num Lock", "Num"), (0x54, 0xE035, "Number pad /", "N/"), (0x55, 0x37, "Number pad *", "N*"), (0x56, 0x4A, "Number pad -", "N-"),
            (0x57, 0x4E, "Number pad +", "N+"), (0x58, 0xE01C, "Number pad Enter", "NEnt"), (0x63, 0x53, "Number pad .", "N.")
        })
            yield return Key(numpad, usage, code, name, brief);

        foreach (var (number, name, brief) in new[]
        {
            (0xCD, "Play or pause", "Play"), (0xB5, "Next track", "Next"), (0xB6, "Previous track", "Prev"), (0xB7, "Stop", "Stop"), (0xE2, "Mute", "Mute"), (0xE9, "Volume up", "Vol+"), (0xEA, "Volume down", "Vol-"),
            (0x6F, "Screen brighter", "Scr+"), (0x70, "Screen darker", "Scr-"), (0x192, "Calculator", "Calc"), (0x194, "File Explorer", "Files"), (0x18A, "Mail", "Mail"), (0x183, "Media player", "Player"),
            (0x223, "Browser", "Web"), (0x221, "Search", "Search"), (0x224, "Browser back", "Back"), (0x225, "Browser forward", "Fwd"), (0x227, "Browser refresh", "Refr")
        })
            yield return new(media, name, brief, new(3, 0, (byte)number, (byte)(number >> 8)));

        foreach (var (button, name, brief) in new[] { (0xF0, "Left button", "LMB"), (0xF1, "Right button", "RMB"), (0xF2, "Middle button", "MMB"), (0xF3, "Back button", "MBack"), (0xF4, "Forward button", "MFwd") })
            yield return new(mouse, name, brief, new(1, 0, (byte)button, 0));

        yield return new(board, "Nothing", "off", KeyAction.Nothing);
        yield return new(board, "Fn", "Fn", KeyAction.Fn);
        yield return new(board, "Turn the Win key off or on", "WinLk", new(10, 3, 0, 0));
        for (int i = 0; i < KeyboardSettings.Profiles; i++)
            yield return new(board, $"Profile {i + 1}", $"Prof{i + 1}", new(8, 0, 4, (byte)i));
        yield return new(board, "Next profile", "Prof>", new(8, 0, 3, 0));
        yield return new(board, "Built-in lighting: next effect", "Effect", new(13, 1, 0, 0));
        yield return new(board, "Built-in lighting: brighter", "Light+", new(13, 2, 1, 0));
        yield return new(board, "Built-in lighting: darker", "Light-", new(13, 2, 2, 0));
        for (int i = 0; i < 3; i++)
            yield return new(board, $"Bluetooth {i + 1}", $"BT{i + 1}", new(14, 0, (byte)i, 0));
        yield return new(board, "2.4 GHz receiver", "2.4G", new(14, 0, 5, 0));
    }
}

/// <summary>
/// What all keys of one profile do, alone and together with Fn. Places are those of Keys.All, followed by the knob. Everything else
/// the keyboard stores in these tables is kept.
/// </summary>
public sealed class KeyMap
{
    public const int Size = 512;
    /// <summary>The knob: pressed, turned left, turned right.</summary>
    public static readonly IReadOnlyList<(string Name, int Slot)> Knob = [("Knob pressed", 91), ("Knob turned left", 92), ("Knob turned right", 93)];
    public static int Places => Keys.All.Length + Knob.Count;
    static int Slot(int place) => place < Keys.All.Length ? Keys.All[place].Slot : Knob[place - Keys.All.Length].Slot;

    readonly byte[][] tables;
    public KeyMap(byte[] normal, byte[] fn) => tables = [Copy(normal), Copy(fn)];
    static byte[] Copy(byte[] t) => t.Length == Size ? [.. t] : throw new ArgumentException("A table has 512 bytes.");
    public KeyMap Clone() => new(tables[0], tables[1]);

    public ReadOnlySpan<byte> Table(bool fn) => tables[fn ? 1 : 0];

    public KeyAction this[int place, bool fn]
    {
        get { var t = tables[fn ? 1 : 0]; int at = Slot(place) * 4; return new(t[at], t[at + 1], t[at + 2], t[at + 3]); }
        set { var t = tables[fn ? 1 : 0]; int at = Slot(place) * 4; (t[at], t[at + 1], t[at + 2], t[at + 3]) = (value.Kind, value.A, value.B, value.C); }
    }

    public bool Same(KeyMap other) => Table(false).SequenceEqual(other.Table(false)) && Table(true).SequenceEqual(other.Table(true));

    /// <summary>Whether some key is Fn. Without one, nothing on the Fn layer can be reached.</summary>
    public bool HasFn => Enumerable.Range(0, Places).Any(p => this[p, false] == KeyAction.Fn);

    /// <summary>What the key does in a new keyboard.</summary>
    public static KeyAction Standard(int place, bool fn)
    {
        int slot = Slot(place);
        if (fn)
            return StandardFn.TryGetValue(slot, out uint b) ? new((byte)(b >> 24), (byte)(b >> 16), (byte)(b >> 8), (byte)b) : KeyAction.Nothing;
        if (place >= Keys.All.Length)
            return new(3, 0, (byte)(slot == 91 ? 0xE2 : slot == 92 ? 0xEA : 0xE9), 0);
        var key = Keys.All[place];
        return key.Name == "Fn" ? KeyAction.Fn : KeyActions.All.First(a => a.ScanCode == key.ScanCode).Action;
    }

    // From the official firmware image, at 08021AB8 (Windows mode), by slot
    static readonly Dictionary<int, uint> StandardFn = new()
    {
        [0] = 0x0A020000, [2] = 0x0A040000, [7] = 0x0E000000, [11] = 0x0A030000, [12] = 0x03009401, [13] = 0x0E000100, [16] = 0x08000400, [18] = 0x03002302, [19] = 0x0E000200, [22] = 0x08000401, [24] = 0x03008A01, [25] = 0x0E000500,
        [28] = 0x08000402, [30] = 0x03009201, [34] = 0x08000403, [36] = 0x03008301, [42] = 0x0300B700, [48] = 0x0300B600, [54] = 0x0300CD00, [59] = 0x0A0F0000, [60] = 0x0300B500, [66] = 0x0300E200, [71] = 0x0A080000, [72] = 0x0300EA00,
        [77] = 0x0D030100, [78] = 0x0300E900, [79] = 0x0A0C0000, [80] = 0x0D010000, [81] = 0x0D050100, [82] = 0x0D020100, [83] = 0x0D020200, [85] = 0x00004600, [86] = 0x00004700, [87] = 0x00004900, [88] = 0x00004A00, [89] = 0x0D030200
    };

    /// <summary>Which key Windows means by a scan code. If several keys send the same one, the key that always did wins.</summary>
    public Dictionary<int, int> ScanCodes()
    {
        var found = new Dictionary<int, int>();
        for (int key = 0; key < Keys.All.Length; key++)
        {
            var action = this[key, false];
            if (action.Kind != 0 || action.Parts.Key is not (not 0 and var usage))
                continue;
            int code = KeyActions.All.FirstOrDefault(a => a.Action == KeyAction.Press(usage))?.ScanCode ?? 0;
            if (code != 0 && (!found.ContainsKey(code) || Keys.All[key].ScanCode == code))
                found[code] = key;
        }
        return found;
    }
}
