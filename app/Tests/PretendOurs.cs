using System.Diagnostics;
using Rt75;

/// <summary>Battery and colours by radio like status_command() and colour_command() in firmware/custom.c, version 5 or 6. Give it a request after
/// its checksum was checked; it makes the reply.</summary>
public sealed class PretendOurs
{
    public byte Battery = 64;
    public bool Power, NotFull, Wired;
    /// <summary>Version 6: the polling rate counts by radio too.</summary>
    public bool RadioRate;
    /// <summary>Busy saving something: refuses to start.</summary>
    public volatile bool Storing;
    public readonly Rgb[] Lights = new Rgb[Keys.All.Length];
    public int Pages, Starts;
    public byte Fade, LastPage;
    readonly Stopwatch quiet = new();
    volatile bool started, otherEffect;

    /// <summary>Whether it shows our colours now.</summary>
    public bool Live => started && !otherEffect && (Wired || quiet.Elapsed < TimeSpan.FromSeconds(3));

    /// <summary>Like Fn on the keyboard.</summary>
    public void ChooseEffect() => otherEffect = true;

    public static bool Knows(byte[] p) => p[0] is 0xEB or 0x6B;

    public void Obey(byte[] p)
    {
        if (p[0] == 0xEB)
        {
            if (p[2] == 0)
                (p[1], p[2], p[3], p[4], p[5]) = (1, 0xA5, Battery, (byte)((Power ? NotFull ? 3 : 1 : 0) | (Wired ? 4 : 0) | (RadioRate ? 8 : 0)), (byte)(Live ? 1 : 0));
            return;
        }
        switch (p[1])
        {
            case 0xFF when p[2] == 1:
                if (!Live && Storing)
                    return;
                Starts++;
                Fade = p[3];
                (started, otherEffect) = (true, false);
                break;
            case 0xFF when p[2] == 0:
                started = false;
                break;
            case < 3 or 0x10 or 0x11:
                if (!Live)
                    return;
                Pages++;
                LastPage = p[1];
                if (p[1] < 3)
                    for (int i = 0; i < 28 && p[1] * 28 + i < Lights.Length; i++)
                    {
                        int v = p[8 + 2 * i] | p[9 + 2 * i] << 8;
                        Lights[p[1] * 28 + i] = new(Shade(v >> 11, 31), Shade(v >> 5 & 63, 63), Shade(v & 31, 31));
                    }
                else
                    for (int i = 0; i < 122 && (p[1] & 15) * 122 + i < Lights.Length * 3; i++)
                    {
                        int at = (p[1] & 15) * 122 + i;
                        byte v = Shade(p[i < 10 ? 2 + i / 2 : 3 + i / 2] >> (i & 1) * 4 & 15, 15);
                        var c = Lights[at / 3];
                        Lights[at / 3] = (at % 3) switch { 0 => c with { R = v }, 1 => c with { G = v }, _ => c with { B = v } };
                    }
                break;
            default: throw new Exception($"The app sent {Convert.ToHexString(p)}");
        }
        quiet.Restart();
    }

    static byte Shade(int n, int most) => (byte)((n * n * 255 + most * most - 1) / (most * most));
}
