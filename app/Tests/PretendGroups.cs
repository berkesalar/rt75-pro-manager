/// <summary>Stores SOCD groups like group_command() in firmware/custom.c. Give it a request after its checksum was checked; it makes the reply.</summary>
public sealed class PretendGroups
{
    public readonly byte[][] Saved = [.. Enumerable.Range(0, 4).Select(_ => new byte[512])];
    readonly byte[] draft = new byte[512];
    public int Saves;
    public byte Active;

    public void Obey(byte[] p)
    {
        if (p[2] != 0)
            return;
        p[2] = 0xEE;
        if (p[0] == 0xEA)
        {
            if (p[1] > 3 || p[3] > 9)
                return;
            for (int i = 0; i < 56; i++)
                p[8 + i] = p[3] * 56 + i < 512 ? Saved[p[1]][p[3] * 56 + i] : (byte)0;
            p[4] = Active;
        }
        else if (p[1] == 0xFF)
        {
            if ((p[3] & 15) == 0 || !Good(p[4] | p[5] << 8))
                return;
            Saves++;
            for (int i = 0; i < 4; i++)
                if ((p[3] >> i & 1) != 0)
                    draft.CopyTo(Saved[i], 0);
        }
        else
        {
            if (p[1] > 9)
                return;
            if (p[1] == 0)
                Array.Clear(draft);
            p.AsSpan(8, Math.Min(56, 512 - p[1] * 56)).CopyTo(draft.AsSpan(p[1] * 56));
        }
        p[2] = 0xA5;
    }

    bool Good(int sum)
    {
        int length = BitConverter.ToUInt16(draft, 6);
        if ((draft.Sum(b => b) & 0xFFFF) != sum || !draft.AsSpan().StartsWith("SCD1"u8) || draft[4] > 1 || length > 504)
            return false;
        var used = new HashSet<byte>();
        for (int at = 8; at < 8 + length; at += 5 + draft[at + 1])
            if (at + 5 + draft[at + 1] > 8 + length || draft[at] is 0 or > 5 || draft[at + 1] == 0 || draft.Skip(at + 5).Take(draft[at + 1]).Any(s => s >= 126 || !used.Add(s)))
                return false;
        return true;
    }
}
