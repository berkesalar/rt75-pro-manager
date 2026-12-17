namespace Rt75;

/// <summary>The kind of magnetic switch, so that the keyboard turns the magnet's strength into the right depth.</summary>
/// <param name="Number">What the keyboard stores; from YUNZII's web driver.</param>
public sealed record SwitchType(string Name, int Number);

/// <summary>When one key counts as pressed. Distances are in steps of 0.005 mm from the top, the way the keyboard stores them.</summary>
public sealed record KeySwitch
{
    public const int PerMillimetre = 200;
    /// <summary>YUNZII's limits, in mm. Closer to the bottom than the last press point, a key might never get there.</summary>
    public const double MinPoint = 0.1, MaxPoint = 3.3, MinRapid = 0.005, MaxRapid = 2, MaxDeadZone = 1;
    const int RapidBit = 0x80;

    /// <summary>The choices YUNZII offers for this keyboard, in its order.</summary>
    public static readonly IReadOnlyList<SwitchType> Types =
    [
        new("Outemu", 0), new("Magnetic Jade", 1), new("Magnetic Jade Pro", 2), new("Magnetic Jade Gaming", 3),
        new("Heavenly King", 4), new("Magneto", 5), new("Red Sky Axis", 46)
    ];

    /// <summary>Where the key starts to count as pressed, and where it stops. Both are counted from the end of the top dead zone.</summary>
    public int Press { get; init; } = 400;
    public int Release { get; init; } = 400;
    /// <summary>With rapid trigger: how far to push down before it presses again, and how far to let go before it releases.</summary>
    public int RapidPress { get; init; } = 60;
    public int RapidRelease { get; init; } = 60;
    /// <summary>Movement at the very top and bottom that is ignored.</summary>
    public int Top { get; init; }
    public int Bottom { get; init; } = 60;
    /// <summary>Bit 7 is rapid trigger. The low bits are other functions of YUNZII's driver (several actions, SOCD pairs) and are kept.</summary>
    public byte Mode { get; init; }
    public byte Type { get; init; }

    public bool RapidTrigger
    {
        get => (Mode & RapidBit) != 0;
        init => Mode = (byte)(value ? Mode | RapidBit : Mode & ~RapidBit);
    }
    /// <summary>Whether YUNZII's driver gave this key a function of its own.</summary>
    public bool Special => (Mode & ~RapidBit) != 0;

    /// <summary>These settings, with the functions that YUNZII's driver gave to another key.</summary>
    public KeySwitch WithFunctionsOf(KeySwitch other) => this with { Mode = (byte)(Mode & RapidBit | other.Mode & ~RapidBit) };

    public static int Steps(double millimetres) => (int)Math.Round(millimetres * PerMillimetre);
    public static double Millimetres(int steps) => steps / (double)PerMillimetre;

    /// <summary>Whether the keyboard may be given these values. It does not check them itself.</summary>
    public bool Valid => In(Press, MinPoint, MaxPoint) && In(Release, MinPoint, MaxPoint) && In(RapidPress, MinRapid, MaxRapid) && In(RapidRelease, MinRapid, MaxRapid)
        && In(Top, 0, MaxDeadZone) && In(Bottom, 0, MaxDeadZone);

    static bool In(int steps, double min, double max) => steps >= Steps(min) && steps <= Steps(max);
}
