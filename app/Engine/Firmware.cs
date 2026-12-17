using System.IO.Compression;
using System.Security.Cryptography;

namespace Rt75;

/// <summary>
/// A firmware image, cut into the packets that the keyboard takes in update mode. There are only two: YUNZII's official one, which the user
/// gives the app once (<see cref="Import"/>), and the custom firmware, which the app makes from it (<see cref="CustomFirmware"/>).
/// </summary>
public sealed class Firmware
{
    /// <summary>The version of the custom firmware that comes with this app. Keep it in step with VERSION in firmware/build.py.</summary>
    public const int Version = 6;
    public const string OfficialFile = "RT75PRO_official_251211.bin", OfficialSum = "0F4073EC9EB271F5511DD958DE1AAB7D76E55C60B550E1AEC4513E3DD81D7C78";
    /// <summary>Where YUNZII's updater keeps the keyboard's firmware, and how much padding is around its compressed data.</summary>
    const string UpdaterEntry = "resources/x1";
    const int Padding = 202;

    /// <summary>Where the program starts in the file, where the keyboard's settings begin, and the size of a packet.</summary>
    const int Program = 0x5000, Limit = 0x28000, Chunk = 64;

    readonly byte[][] chunks;
    readonly byte[] begin, end, image;

    public string Name { get; }
    public bool IsOfficial { get; }
    internal int Sum { get; }
    internal IReadOnlyList<byte[]> Chunks => chunks;
    internal byte[] Begin => begin;
    internal byte[] End => end;

    /// <summary>Whether YUNZII's firmware has been given to the app.</summary>
    public static bool HasOfficial(string folder) => File.Exists(Path.Combine(folder, OfficialFile));

    /// <summary>YUNZII's firmware, as <see cref="Import"/> put it into this folder.</summary>
    public static Firmware Official(string folder)
    {
        string path = Path.Combine(folder, OfficialFile);
        if (!File.Exists(path))
            throw new KeyboardException("The app needs YUNZII's firmware file first: \"Firmware\" tab, \"Choose YUNZII's file...\". Nothing was sent to the keyboard.");
        return new(Read(path), "YUNZII's official firmware", OfficialSum, true);
    }

    /// <summary>The custom firmware, made from the official one.</summary>
    public static Firmware Custom(Firmware official) => new(CustomFirmware.Build(official.image), $"the custom firmware, version {Version}", CustomFirmware.Sum, false);

    /// <summary>Loads a file if it is one of the two. Only for tests.</summary>
    internal static Firmware Load(string path, bool official) => official ? new(Read(path), OfficialFile, OfficialSum, true) : new(Read(path), Path.GetFileName(path), CustomFirmware.Sum, false);

    /// <summary>
    /// Takes YUNZII's firmware out of what the user chose: the updater as downloaded (a zip), the file x1 from its folder "resources", or
    /// the firmware itself. Checks it, and keeps it in the folder. Talks to no keyboard.
    /// </summary>
    public static Firmware Import(string path, string folder)
    {
        byte[] file = Read(path), image;
        if (Matches(file, OfficialSum))
            image = file;
        else if (file.AsSpan().StartsWith("PK\x03\x04"u8))
        {
            using var zip = new ZipArchive(new MemoryStream(file));
            var x1 = zip.Entries.Where(e => e.FullName.Replace('\\', '/').EndsWith(UpdaterEntry, StringComparison.OrdinalIgnoreCase)).ToList();
            if (x1.Count != 1)
                throw new KeyboardException("This zip file is not YUNZII's updater for the RT75 PRO: it has no file resources\\x1.");
            using var stream = x1[0].Open();
            image = Unpack(ReadAtMost(stream, 1 << 20));
        }
        else
            image = Unpack(file);
        if (!Matches(image, OfficialSum))
            throw new KeyboardException("This is not the firmware this app was made for: YUNZII's RT75 PRO firmware 251211 (\"RT75PRO UPGRADE 251211\").");
        var firmware = new Firmware(image, "YUNZII's official firmware", OfficialSum, true);
        Custom(firmware);                       // so that a file the app cannot use is not kept
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, OfficialFile), image);
        return firmware;
    }

    /// <summary>YUNZII's updater keeps the firmware as raw DEFLATE, with its first and last byte moved 202 bytes outwards.</summary>
    static byte[] Unpack(byte[] x1)
    {
        if (x1.Length < 2 * Padding + 3)
            throw NotX1();
        var stream = new byte[x1.Length - 2 * Padding];
        (stream[0], stream[^1]) = (x1[0], x1[^1]);
        x1.AsSpan(1 + Padding, stream.Length - 2).CopyTo(stream.AsSpan(1));
        try
        {
            using var inflate = new DeflateStream(new MemoryStream(stream), CompressionMode.Decompress);
            return ReadAtMost(inflate, Limit);
        }
        catch (InvalidDataException) { throw NotX1(); }
    }

    static KeyboardException NotX1() => new("This is not YUNZII's firmware file. Choose the zip file of \"RT75PRO UPGRADE 251211\" as it was downloaded, or the file x1 in its folder \"resources\".");

    static byte[] ReadAtMost(Stream stream, int most)
    {
        var buffer = new MemoryStream();
        var part = new byte[81920];
        for (int n; (n = stream.Read(part)) > 0;)
        {
            buffer.Write(part, 0, n);
            if (buffer.Length > most)
                throw NotX1();
        }
        return buffer.ToArray();
    }

    static bool Matches(byte[] data, string sum) => Convert.ToHexString(SHA256.HashData(data)) == sum;

    static byte[] Read(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new KeyboardException($"{Path.GetFileName(path)} cannot be read. {e.Message}");
        }
    }

    Firmware(byte[] file, string name, string sum, bool official)
    {
        (Name, IsOfficial, image) = (name, official, file);
        if (!Matches(file, sum))
            throw new KeyboardException($"{name} is not the file this app was tested with. Nothing was sent to the keyboard.");
        if (file.Length is <= Program or > Limit || !file.AsSpan(Program).StartsWith("AT32F405 8KMKB"u8))
            throw new KeyboardException($"{name} does not look like RT75 PRO firmware.");

        var program = new byte[(file.Length - Program + Chunk - 1) / Chunk * Chunk];
        Array.Fill(program, (byte)0xFF);
        file.AsSpan(Program).CopyTo(program);
        chunks = [.. program.Chunk(Chunk)];
        Sum = program.Sum(b => b) & 0xFFFFFF;
        byte[] Packet(byte command, int number) =>
            [0xBA, command, (byte)chunks.Length, (byte)(chunks.Length >> 8), (byte)number, (byte)(number >> 8), (byte)(number >> 16)];
        begin = [.. Packet(0xC0, program.Length), .. new byte[Chunk - 7]];
        // The keyboard ignores the rest of the last packet. It is chosen so that this packet, if it were ever mistaken for a part of the
        // firmware after one got lost, could not make the sum come out right.
        var sums = chunks.Select(c => c.Sum(b => b)).ToHashSet();
        end = Enumerable.Range(1, 255).Select(f => (byte[])[.. Packet(0xC2, Sum), .. Enumerable.Repeat((byte)f, Chunk - 7)]).First(p => !sums.Contains(p.Sum(b => b)));
    }
}
