namespace Rt75;

/// <summary>One key and its light. Row and Col are the firmware's grid; X, Y and Width are for drawing and effects, in key widths.</summary>
/// <param name="ScanCode">What Windows reports for the key on the standard key map (0xE0xx = extended); 0 if it reports nothing (Fn).</param>
/// <param name="Slot">The number of its switch in the firmware (settings, key maps, SOCD groups).</param>
public sealed record Key(string Name, int Row, int Col, double X, double Y, double Width, int ScanCode, int Slot)
{
    public double CentreX => X + Width / 2;
}

public static class Keys
{
    /// <summary>In the order the firmware numbers its lights. Checked against the keyboard on every connection.</summary>
    public static readonly Key[] All =
    [
        new("Esc", 0, 0, 0.0, 0, 1, 0x0001, 0),
        new("F1", 0, 3, 1.25, 0, 1, 0x003B, 12),
        new("F2", 0, 4, 2.25, 0, 1, 0x003C, 18),
        new("F3", 0, 5, 3.25, 0, 1, 0x003D, 24),
        new("F4", 0, 6, 4.25, 0, 1, 0x003E, 30),
        new("F5", 0, 7, 5.5, 0, 1, 0x003F, 36),
        new("F6", 0, 8, 6.5, 0, 1, 0x0040, 42),
        new("F7", 0, 9, 7.5, 0, 1, 0x0041, 48),
        new("F8", 0, 10, 8.5, 0, 1, 0x0042, 54),
        new("F9", 0, 11, 9.75, 0, 1, 0x0043, 60),
        new("F10", 0, 12, 10.75, 0, 1, 0x0044, 66),
        new("F11", 0, 13, 11.75, 0, 1, 0x0057, 72),
        new("F12", 0, 14, 12.75, 0, 1, 0x0058, 78),
        new("`", 1, 0, 0.0, 1.25, 1, 0x0029, 1),
        new("1", 1, 2, 1.0, 1.25, 1, 0x0002, 7),
        new("2", 1, 3, 2.0, 1.25, 1, 0x0003, 13),
        new("3", 1, 4, 3.0, 1.25, 1, 0x0004, 19),
        new("4", 1, 5, 4.0, 1.25, 1, 0x0005, 25),
        new("5", 1, 6, 5.0, 1.25, 1, 0x0006, 31),
        new("6", 1, 7, 6.0, 1.25, 1, 0x0007, 37),
        new("7", 1, 8, 7.0, 1.25, 1, 0x0008, 43),
        new("8", 1, 9, 8.0, 1.25, 1, 0x0009, 49),
        new("9", 1, 10, 9.0, 1.25, 1, 0x000A, 55),
        new("0", 1, 11, 10.0, 1.25, 1, 0x000B, 61),
        new("-", 1, 12, 11.0, 1.25, 1, 0x000C, 67),
        new("=", 1, 13, 12.0, 1.25, 1, 0x000D, 73),
        new("Bksp", 1, 14, 13.0, 1.25, 2, 0x000E, 79),
        new("Del", 1, 15, 15.0, 1.25, 1, 0xE053, 85),
        new("Tab", 2, 0, 0.0, 2.25, 1.5, 0x000F, 2),
        new("Q", 2, 2, 1.5, 2.25, 1, 0x0010, 8),
        new("W", 2, 3, 2.5, 2.25, 1, 0x0011, 14),
        new("E", 2, 4, 3.5, 2.25, 1, 0x0012, 20),
        new("R", 2, 5, 4.5, 2.25, 1, 0x0013, 26),
        new("T", 2, 6, 5.5, 2.25, 1, 0x0014, 32),
        new("Y", 2, 7, 6.5, 2.25, 1, 0x0015, 38),
        new("U", 2, 8, 7.5, 2.25, 1, 0x0016, 44),
        new("I", 2, 9, 8.5, 2.25, 1, 0x0017, 50),
        new("O", 2, 10, 9.5, 2.25, 1, 0x0018, 56),
        new("P", 2, 11, 10.5, 2.25, 1, 0x0019, 62),
        new("[", 2, 12, 11.5, 2.25, 1, 0x001A, 68),
        new("]", 2, 13, 12.5, 2.25, 1, 0x001B, 74),
        new("\\", 2, 14, 13.5, 2.25, 1.5, 0x002B, 80),
        new("End", 2, 15, 15.0, 2.25, 1, 0xE04F, 86),
        new("Caps", 3, 0, 0.0, 3.25, 1.75, 0x003A, 3),
        new("A", 3, 2, 1.75, 3.25, 1, 0x001E, 9),
        new("S", 3, 3, 2.75, 3.25, 1, 0x001F, 15),
        new("D", 3, 4, 3.75, 3.25, 1, 0x0020, 21),
        new("F", 3, 5, 4.75, 3.25, 1, 0x0021, 27),
        new("G", 3, 6, 5.75, 3.25, 1, 0x0022, 33),
        new("H", 3, 7, 6.75, 3.25, 1, 0x0023, 39),
        new("J", 3, 8, 7.75, 3.25, 1, 0x0024, 45),
        new("K", 3, 9, 8.75, 3.25, 1, 0x0025, 51),
        new("L", 3, 10, 9.75, 3.25, 1, 0x0026, 57),
        new(";", 3, 11, 10.75, 3.25, 1, 0x0027, 63),
        new("'", 3, 12, 11.75, 3.25, 1, 0x0028, 69),
        new("Enter", 3, 14, 12.75, 3.25, 2.25, 0x001C, 81),
        new("PgUp", 3, 15, 15.0, 3.25, 1, 0xE049, 87),
        new("Shift", 4, 0, 0.0, 4.25, 2.25, 0x002A, 4),
        new("Z", 4, 2, 2.25, 4.25, 1, 0x002C, 16),
        new("X", 4, 3, 3.25, 4.25, 1, 0x002D, 22),
        new("C", 4, 4, 4.25, 4.25, 1, 0x002E, 28),
        new("V", 4, 5, 5.25, 4.25, 1, 0x002F, 34),
        new("B", 4, 6, 6.25, 4.25, 1, 0x0030, 40),
        new("N", 4, 7, 7.25, 4.25, 1, 0x0031, 46),
        new("M", 4, 8, 8.25, 4.25, 1, 0x0032, 52),
        new(",", 4, 9, 9.25, 4.25, 1, 0x0033, 58),
        new(".", 4, 10, 10.25, 4.25, 1, 0x0034, 64),
        new("/", 4, 11, 11.25, 4.25, 1, 0x0035, 70),
        new("Shift", 4, 13, 12.25, 4.25, 1.75, 0x0036, 76),
        new("Up", 4, 14, 14.0, 4.25, 1, 0xE048, 82),
        new("PgDn", 4, 15, 15.0, 4.25, 1, 0xE051, 88),
        new("Ctrl", 5, 0, 0.0, 5.25, 1.25, 0x001D, 5),
        new("Win", 5, 1, 1.25, 5.25, 1.25, 0xE05B, 11),
        new("Alt", 5, 2, 2.5, 5.25, 1.25, 0x0038, 17),
        new("Space", 5, 6, 3.75, 5.25, 6.25, 0x0039, 41),
        new("Alt", 5, 10, 10.0, 5.25, 1, 0xE038, 59),
        new("Fn", 5, 11, 11.0, 5.25, 1, 0x0000, 65),
        new("Ctrl", 5, 12, 12.0, 5.25, 1, 0xE01D, 71),
        new("Left", 5, 13, 13.0, 5.25, 1, 0xE04B, 77),
        new("Down", 5, 14, 14.0, 5.25, 1, 0xE050, 83),
        new("Right", 5, 15, 15.0, 5.25, 1, 0xE04D, 89),
    ];

    public const int Columns = 16, Rows = 6;

    static readonly Dictionary<int, int> Standard =
        All.Select((k, i) => (k.ScanCode, i)).Where(p => p.ScanCode != 0).ToDictionary(p => p.ScanCode, p => p.i);

    static volatile Dictionary<int, int> current = Standard;

    /// <summary>The light under a key, or -1.</summary>
    public static int FromScanCode(int code) => current.GetValueOrDefault(code, -1);

    /// <summary>From now on, find keys the way they are mapped here.</summary>
    public static void Follow(KeyMap map) => current = map.ScanCodes();

    /// <summary>Every key does what is printed on it, like in a new keyboard.</summary>
    public static void FollowPrint() => current = Standard;
}
