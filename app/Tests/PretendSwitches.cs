/// <summary>
/// Stores switch settings like FUN_080066a4 and FUN_08006334 in the official firmware, with their oddities: changes go to a working
/// copy that only counts once it is saved, a third page of switch types spills over into the top dead zones, and the list of switch
/// types that gets saved is not filled in beforehand. Give it a request after its checksum was checked; it makes the reply.
/// </summary>
public sealed class PretendSwitches
{
    const int Types = 0xA00, Top = 0xA80;
    public readonly byte[][] Profiles = [.. Enumerable.Range(0, 4).Select(_ => Fresh())];
    public readonly byte[] LiveTypes = new byte[128];
    byte[] work;
    public byte Active;
    public int Saves, TypeSaves, Requests;
    /// <summary>Forgets to save.</summary>
    public bool Forgetful;

    public PretendSwitches() => work = [.. Profiles[0]];

    static byte[] Fresh()
    {
        var p = new byte[0x1000];
        foreach (var (at, value) in new[] { (0x80, 400), (0x180, 400), (0x280, 60), (0x380, 60), (0x480, 60), (0x800, 60) })
            for (int i = 0; i < 126; i++)
                (p[at + i], p[at + 128 + i]) = ((byte)value, (byte)(value >> 8));
        p.AsSpan(0x900, 128).Fill(0xFF);
        p.AsSpan(Types, 128).Fill(0xFF);
        return p;
    }

    /// <summary>Like Fn on the keyboard.</summary>
    public void Switch(byte profile) => (Active, work) = (profile, [.. Profiles[profile]]);

    /// <summary>Factory reset: everything but the switch types.</summary>
    public void Reset()
    {
        for (int i = 0; i < Profiles.Length; i++)
            Profiles[i] = Fresh();
        Switch(0);
    }

    public int Word(int profile, int table, int slot) => Profiles[profile][At(table) + slot] | Profiles[profile][At(table) + 128 + slot] << 8;
    public byte Mode(int profile, int slot) => Profiles[profile][slot];
    public byte TopZone(int profile, int slot) => Profiles[profile][Top + slot];

    static int At(int table) => table switch { <= 4 => 0x80 + 0x100 * table, 6 => 0x800, _ => throw new Exception($"Table {table}") };

    public void Obey(byte[] p)
    {
        Requests++;
        if (p[0] == 0x84)
        {
            p[1] = Active;
            return;
        }
        if (p[2] != 1 || p[4] > 1 || p[5] != 0 || p[6] != 0)
            throw new Exception($"The app sent {Convert.ToHexString(p)}");
        int table = p[1], page = p[3];
        bool wide = table is <= 4 or 6;
        if (p[0] == 0xE5)
        {
            byte[] from = table == 0xFC ? LiveTypes : table == 0xFB ? Profiles[Active] : work;
            int start = table switch { 7 or 0xFC => 0, 0xFB => Top, _ => 0 };
            for (int i = 0; i < 64; i++)
                p[i] = wide ? from[At(table) + page * 32 + i / 2 + (i & 1) * 128] : from[start + page * 64 + i];
            return;
        }
        for (int i = 0; i < 56; i++)
            if (!wide)
                work[table switch { 7 => 0, 0xFB => Top, 0xFC => Types, _ => throw new Exception($"Table {table}") } + page * 56 + i] = p[8 + i];
            else if (page < 4 || i < 32)
                work[At(table) + page * 28 + i / 2 + (i & 1) * 128] = p[8 + i];
        if (p[4] == 0 || Forgetful)
            return;
        if (table == 0xFC)
        {
            TypeSaves++;
            work.AsSpan(Types, 126).CopyTo(LiveTypes);
            return;
        }
        Saves++;
        Profiles[Active] = [.. work];
    }
}
