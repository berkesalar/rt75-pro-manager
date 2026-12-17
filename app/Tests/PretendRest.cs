using Rt75;

/// <summary>
/// Profiles, sleep times, key maps, key depth, calibration and factory reset, the way the official firmware does them
/// (checked against the emulated firmware in analysis/emulator/test_flash.py, app_commands). Give it a request after its checksum was checked;
/// it makes the reply. Throws at anything the app has no business sending.
/// </summary>
public sealed class PretendRest(PretendSwitches switches)
{
    public const byte Rest = 10;                // readings at rest are this times 256
    public byte[][] Maps = [.. Enumerable.Range(0, 4).Select(_ => StandardMap(false))];
    public byte[][] FnMaps = [.. Enumerable.Range(0, 4).Select(_ => StandardMap(true))];     // Windows twice, then Mac twice
    byte[]? work;
    readonly byte[] fnWork = new byte[KeyMap.Size];
    public byte[] Sleep = [120, 0, 120, 0, 0x08, 0x07, 0x08, 0x07];
    public byte System, Set, SleepExtra = 7;
    public int ProfileSaves, MapSaves, FnSaves, SleepSaves, Resets;
    /// <summary>How many pages of a key map get lost on the way.</summary>
    public int Lose;
    /// <summary>Called when the keyboard is reset, for the settings kept elsewhere.</summary>
    public Action? OnReset;

    public readonly int[] Depth = new int[128], Reading = [.. Enumerable.Repeat(Rest * 256, 128)], Top = new int[128], Bottom = new int[128];
    readonly int[] lowest = new int[128];
    public bool MeasuresTop, MeasuresBottom;
    public int TopStarts, TopSaves, BottomSaves;

    public static byte[] StandardMap(bool fn)
    {
        var map = new KeyMap(new byte[KeyMap.Size], new byte[KeyMap.Size]);
        for (int place = 0; place < KeyMap.Places; place++)
            map[place, fn] = KeyMap.Standard(place, fn);
        byte[] bytes = [.. map.Table(fn)];
        if (!fn)                                // the knob's second function, which the app does not show
            new byte[] { 0x0D, 2, 1, 0, 0x0D, 2, 2, 0, 0x0D, 3, 1, 0, 0x0D, 3, 2, 0 }.CopyTo(bytes, 94 * 4);
        return bytes;
    }

    /// <summary>Pushes a key down this far, in the units of the sensor.</summary>
    public void Press(int slot, int amount)
    {
        Reading[slot] = Rest * 256 - amount;
        Depth[slot] = amount < 30 ? 0 : amount;
        lowest[slot] = Math.Min(lowest[slot], Reading[slot]);
    }

    static Exception Wrong(byte[] p) => new($"The app sent {Convert.ToHexString(p)}");

    public void Obey(byte[] p)
    {
        work ??= [.. Maps[switches.Active]];
        switch (p[0])
        {
            case 0x04:
                if (p[1] > 3)
                    throw Wrong(p);
                ProfileSaves++;
                switches.Switch(p[1]);
                work = [.. Maps[p[1]]];
                break;
            case 0x91:
                (p[1], p[2]) = (0, SleepExtra);
                Sleep.CopyTo(p, 8);
                break;
            case 0x11:
                if (p[1] != 0 || p[2] != SleepExtra || p[14] != Sleep[6] || p[15] != Sleep[7])
                    throw Wrong(p);             // values it does not use have to stay
                SleepSaves++;
                Sleep = p[8..16];
                break;
            case 0x89:
                (p[1], p[2]) = (System, Set);
                break;
            case 0x8A:
                if (p[1] > 3 || p[2] != 0xFF || p[3] > 7 || p[4] != 0)
                    throw Wrong(p);
                Maps[p[1]].AsSpan(p[3] * 64, 64).CopyTo(p);
                break;
            case 0x90:
                if (p[1] > 1 || p[2] > 1 || p[3] != 0xFF || p[4] > 7)
                    throw Wrong(p);
                FnMaps[p[1] * 2 + p[2]].AsSpan(p[4] * 64, 64).CopyTo(p);
                break;
            case 0x0A:
                if (p[1] != switches.Active || p[2] != 0xFF || p[3] > 9 || p[4] != (p[3] == 9 ? 8 : 56) || p[5] != (p[3] == 9 ? 1 : 0) || p[6] != 0)
                    throw Wrong(p);
                if (Lose > 0 && p[5] == 0 && Lose-- > 0)
                    break;
                p.AsSpan(8, p[4]).CopyTo(work.AsSpan(p[3] * 56));
                if (p[5] == 1)
                {
                    MapSaves++;
                    Maps[p[1]] = [.. work];
                }
                break;
            case 0x10:
                if (p[1] != System || p[2] != Set || p[3] != 0xFF || p[4] > 9 || p[5] != (p[4] == 9 ? 8 : 56) || p[6] != (p[4] == 9 ? 1 : 0))
                    throw Wrong(p);
                p.AsSpan(8, p[5]).CopyTo(fnWork.AsSpan(p[4] * 56));
                if (p[6] == 1)
                {
                    FnSaves++;
                    FnMaps[p[1] * 2 + p[2]] = [.. fnWork];
                }
                break;
            case 0xE5 when p[1] is 0xFE or 0xFF:
                if (p[2] != 1 || p[3] > 2)
                    throw Wrong(p);
                var from = p[1] == 0xFE ? Depth : Reading;
                int first = p[3] * 32;
                for (int i = 0; i < 32; i++)
                    BitConverter.TryWriteBytes(p.AsSpan(i * 2), (ushort)from[first + i]);
                break;
            case 0x1C:
                if (p[1] == 1)
                    TopStarts++;
                else if (!MeasuresTop)
                    throw Wrong(p);
                else
                {
                    TopSaves++;
                    Reading.CopyTo(Top, 0);
                }
                MeasuresTop = p[1] == 1;
                break;
            case 0x1E:
                if (p[1] == 1)
                    Reading.CopyTo(lowest, 0);
                else if (!MeasuresBottom)
                    throw Wrong(p);
                else
                {
                    BottomSaves++;
                    for (int i = 0; i < 128; i++)
                        if (Top[i] - lowest[i] > 500)
                            Bottom[i] = lowest[i];
                }
                MeasuresBottom = p[1] == 1;
                break;
            case 0x01:
                Resets++;
                Maps = [.. Maps.Select(_ => StandardMap(false))];
                FnMaps = [.. FnMaps.Select(_ => StandardMap(true))];
                Sleep = [120, 0, 120, 0, 0x08, 0x07, 0x08, 0x07];
                SleepExtra = 0;
                work = null;
                switches.Reset();
                OnReset?.Invoke();
                break;
            default: throw Wrong(p);
        }
    }

    /// <summary>The requests this class knows.</summary>
    public static bool Knows(byte[] p) => p[0] is 0x01 or 0x04 or 0x0A or 0x10 or 0x11 or 0x1C or 0x1E or 0x89 or 0x8A or 0x90 or 0x91 || p[0] == 0xE5 && p[1] >= 0xFE;
}
