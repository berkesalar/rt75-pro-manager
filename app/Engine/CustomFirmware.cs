using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Rt75;

/// <summary>
/// Makes the custom firmware out of YUNZII's official image: the last steps of main() in firmware/build.py. Our code was compiled beforehand
/// and comes with the app (CustomFirmware.json, written by build.py); the stock code is not changed except in the places listed here.
/// The result must have exactly the checksum build.py wrote down, or nothing comes out.
/// </summary>
public static class CustomFirmware
{
    const uint Base = 0x08000000, Groups = 0x08027800, Reset = 0x08005204, StockReset = 0x080054F9, RamInitEntry = 0x08023AC0;
    /// <summary>Where the stock code keeps the addresses of its USB handler tables: stock RAM address, our table, entries.</summary>
    static readonly (uint Where, uint Stock, string Name, int Entries)[] Pointers = [(0x080144F0, 0x20000164, "class_table", 10), (0x080144EC, 0x2000018C, "desc_table", 11)];
    /// <summary>Calls in the main loop: the instruction, where it led, our function, whether it keeps a return address.</summary>
    static readonly (uint Where, string Stock, uint Target, string Name, bool Link)[] Branches =
    [
        (0x0801665E, "f7fcfe31", 0x080132C4, "send_reports", true), (0x08006324, "f00cbfce", 0x080132C4, "send_reports", false),
        (0x08016676, "f7f6ff85", 0x0800D584, "every_ms", true), (0x0801667A, "f003ffd5", 0x0801A628, "turn_knob", true),
        (0x0801665A, "f7fcff19", 0x08013490, "settings_command", true), (0x0800737E, "f00bfa4b", 0x08012818, "factory_reset", true),
        (0x080179F8, "f7fbbd4a", 0x08013490, "radio_command", false), (0x08016706, "f7f0fdd3", 0x080072B0, "save_settings", true),
        (0x08016662, "f001fa0b", 0x08017A7C, "send_by_radio", true), (0x0800631C, "f011bbae", 0x08017A7C, "send_by_radio", false),
    ];
    /// <summary>First instruction of a stock routine, and our function that takes its place.</summary>
    static readonly (uint Where, string Stock, string Name)[] Entries = [(0x08011FFC, "e92d47f0", "key_event")];
    /// <summary>Stock handlers that our tables replace, as they must be.</summary>
    static readonly Dictionary<(string, int), uint> Replaced = new()
    {
        [("class_table", 0)] = 0x0801491D, [("class_table", 1)] = 0x08014875, [("class_table", 2)] = 0x08014965, [("class_table", 4)] = 0x08014885,
        [("class_table", 5)] = 0x080148F5, [("desc_table", 2)] = 0x08015C81, [("desc_table", 10)] = 0x08015E41,
    };

    sealed record Patch(int Version, string Sha256, uint Address, Dictionary<string, uint> Symbols, string Code);

    static readonly Lazy<Patch> patch = new(() =>
    {
        using var stream = typeof(CustomFirmware).Assembly.GetManifestResourceStream("CustomFirmware.json")!;
        return JsonSerializer.Deserialize<Patch>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    });

    /// <summary>The checksum of the result.</summary>
    public static string Sum => patch.Value.Sha256;
    internal static int Version => patch.Value.Version;

    /// <summary>The custom firmware made from YUNZII's official image.</summary>
    public static byte[] Build(byte[] official)
    {
        var p = patch.Value;
        if (Convert.ToHexString(SHA256.HashData(official)) != Firmware.OfficialSum)
            throw new KeyboardException("This is not YUNZII's official firmware 251211.");
        if (p.Version != Firmware.Version || official.Length > p.Address - Base)
            throw Broken("its parts do not fit together");
        byte[] code = Convert.FromHexString(p.Code), image = [.. official];
        var ram = UnpackRam(official);
        uint Word(byte[] b, long at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)at));
        void SetWord(byte[] b, long at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan((int)at), value);
        uint Symbol(string name) => p.Symbols.TryGetValue(name, out uint a) ? a : throw Broken($"{name} is missing");
        var replaced = new Dictionary<(string, int), uint>(Replaced);

        foreach (var (where, stock, name, entries) in Pointers)
        {
            if (Word(image, where - Base) != stock)
                throw Broken($"unexpected pointer at 0x{where:X8}");
            long at = Symbol(name) - p.Address;
            for (int i = 0; i < entries; i++)
            {
                uint ours = Word(code, at + 4 * i), theirs = Word(ram, stock - 0x20000000 + 4 * i);
                if (ours == 0)
                    SetWord(code, at + 4 * i, theirs);
                else if (!replaced.Remove((name, i), out uint expected) || expected != theirs)
                    throw Broken($"stock {name}[{i}] is not what the custom firmware expects");
            }
            SetWord(image, where - Base, Symbol(name));
        }
        if (Word(image, Reset - Base) != StockReset)
            throw Broken("unexpected start address");
        SetWord(image, Reset - Base, Symbol("trial_start") | 1);
        foreach (var (where, stock, target, name, link) in Branches)
        {
            if (!Branch(where, target, link).SequenceEqual(Instruction(stock)) || !image.AsSpan((int)(where - Base), 4).SequenceEqual(Instruction(stock)))
                throw Broken($"unexpected instruction at 0x{where:X8}");
            Branch(where, Symbol(name), link).CopyTo(image, where - Base);
        }
        foreach (var (where, stock, name) in Entries)
        {
            if (!image.AsSpan((int)(where - Base), 4).SequenceEqual(Instruction(stock)))
                throw Broken($"unexpected instruction at 0x{where:X8}");
            Branch(where, Symbol(name), false).CopyTo(image, where - Base);
        }
        if (replaced.Count > 0)
            throw Broken("stock handlers were not replaced");

        var result = new byte[p.Address - Base + code.Length];
        Array.Fill(result, (byte)0xFF);
        image.CopyTo(result, 0);
        code.CopyTo(result, p.Address - Base);
        if (Base + result.Length > Groups)
            throw Broken("it runs into the saved SOCD groups");
        if (Convert.ToHexString(SHA256.HashData(result)) != p.Sha256)
            throw Broken("the result is not the tested file");
        return result;
    }

    static KeyboardException Broken(string why) => new($"The custom firmware could not be made: {why}. Nothing was sent to the keyboard.");

    static byte[] Instruction(string hex) => [Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[6..8], 16), Convert.ToByte(hex[4..6], 16)];

    /// <summary>Thumb-2 BL, or B.W without link.</summary>
    static byte[] Branch(uint where, uint target, bool link)
    {
        int d = (int)(target & ~1u) - (int)(where + 4);
        if (d < -(1 << 24) || d >= 1 << 24)
            throw Broken("a call is too far");
        int s = d >> 24 & 1, j1 = (~(d >> 23) ^ s) & 1, j2 = (~(d >> 22) ^ s) & 1;
        int first = 0xF000 | s << 10 | d >> 12 & 0x3FF, second = (link ? 0xD000 : 0x9000) | j1 << 13 | j2 << 11 | d >> 1 & 0x7FF;
        return [(byte)first, (byte)(first >> 8), (byte)second, (byte)(second >> 8)];
    }

    /// <summary>Undoes the Arm compiler's compression of the initial RAM contents, which hold the stock handler tables.</summary>
    static byte[] UnpackRam(byte[] image)
    {
        int entry = (int)(RamInitEntry - Base);
        uint source = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(entry)), target = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(entry + 4));
        int size = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(entry + 8)), p = (int)(source - Base);
        if (target != 0x20000000 || size is <= 0 or > 0x10000)
            throw Broken("the RAM contents are not where expected");
        var output = new List<byte>(size);
        byte Next() => image[p++];
        while (output.Count < size)
        {
            byte token = Next();
            int literals = token & 7, count = token >> 4;
            if (literals == 0) literals = Next();
            if (count == 0) count = Next();
            for (int i = 0; i < literals - 1; i++)
                output.Add(Next());
            if ((token & 8) != 0)
            {
                int distance = Next();
                for (int i = 0; i < count + 2; i++)
                    output.Add(output[^distance]);
            }
            else
                output.AddRange(new byte[count]);
        }
        return [.. output];
    }
}
