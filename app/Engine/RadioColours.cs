namespace Rt75;

/// <summary>How colours travel by radio. What fits in fewer packets arrives more often.</summary>
public enum RadioFormat
{
    /// <summary>32 to 64 steps for red, green and blue: 3 packets for a whole picture.</summary>
    Full,
    /// <summary>16 steps each: 2 packets.</summary>
    Fast
}

/// <summary>
/// Live colours through the 2.4 GHz receiver, with the custom firmware version 5 (commands 6B and EB in firmware/README.md). They only change the
/// keyboard's memory. The keyboard does not confirm them, so packets can get lost; it fades from one picture to the next by itself. They do
/// not keep it awake, and without any for 3 seconds its own effect returns.
/// </summary>
public sealed class RadioColours(ReceiverPipe pipe) : IDisposable
{
    public static readonly TimeSpan GivesUp = TimeSpan.FromSeconds(3);
    const byte Colours = 0x6B, Control = 0xFF, Coarse = 0x10;
    const int Report = 64, Data = 8, PerPage = 28, HalvesPerPage = 122, Step = 3;
    readonly byte[]?[] sent = new byte[3][];
    RadioFormat format;

    /// <summary>How long the keyboard takes from one picture to the next, in ms: about as long as the packets of one picture.</summary>
    static int Fade(RadioFormat format) => format == RadioFormat.Full ? 45 : 30;

    /// <summary>Null if no answer came in time.</summary>
    public KeyboardStatus? Status() => pipe.AskStatus(1, TimeSpan.FromMilliseconds(150)) is { } answer ? KeyboardStatus.Read(answer) : null;

    /// <summary>Takes over the lights. The keyboard ignores this while it saves something, so look at Status afterwards.</summary>
    public void Start(RadioFormat how)
    {
        format = how;
        Array.Clear(sent);
        Send([Colours, Control, 1, (byte)(Fade(how) / Step)]);
    }

    /// <summary>Gives the lights back to the keyboard's own effect.</summary>
    public void Stop() => Send([Colours, Control, 0]);

    /// <summary>Sends the parts of a picture that changed.</summary>
    public void Show(ReadOnlySpan<Rgb> picture, bool everything = false)
    {
        var pages = Encode(picture, format);
        for (int i = 0; i < pages.Length; i++)
            if (everything || sent[i] is not { } old || !old.AsSpan().SequenceEqual(pages[i]))
                Send(sent[i] = pages[i]);
    }

    /// <summary>The packets of a whole picture. The keyboard turns step n of m into the brightness n² / m², because the eye tells dark
    /// shades apart better than bright ones.</summary>
    public static byte[][] Encode(ReadOnlySpan<Rgb> picture, RadioFormat format)
    {
        var pages = new byte[format == RadioFormat.Full ? 3 : 2][];
        for (int page = 0; page < pages.Length; page++)
        {
            var p = pages[page] = new byte[Report];
            p[0] = Colours;
            p[1] = (byte)(format == RadioFormat.Full ? page : Coarse + page);
            if (format == RadioFormat.Full)
                for (int i = 0; i < PerPage && page * PerPage + i < picture.Length; i++)
                {
                    var c = picture[page * PerPage + i];
                    BitConverter.TryWriteBytes(p.AsSpan(Data + 2 * i), (ushort)(Shade(c.R, 31) << 11 | Shade(c.G, 63) << 5 | Shade(c.B, 31)));
                }
            else                                // half a byte per colour; bytes 2 to 6 are used too
                for (int i = 0; i < HalvesPerPage && page * HalvesPerPage + i < picture.Length * 3; i++)
                {
                    int at = page * HalvesPerPage + i;
                    var c = picture[at / 3];
                    p[i < 10 ? 2 + i / 2 : 3 + i / 2] |= (byte)(Shade((at % 3) switch { 0 => c.R, 1 => c.G, _ => c.B }, 15) << (i & 1) * 4);
                }
        }
        return pages;
    }

    static int Shade(byte value, int most) => (int)Math.Round(Math.Sqrt(value / 255.0) * most);

    static bool Allowed(ReadOnlySpan<byte> r) => r[0] == Colours && r[1] switch
    {
        Control => r.Length == 4 && r[2] == 1 && r[3] > 0 || r.Length == 3 && r[2] == 0,
        < 3 or Coarse or Coarse + 1 => r.Length == Report,
        _ => false
    };

    void Send(ReadOnlySpan<byte> command)
    {
        if (!Allowed(command))
            throw new InvalidOperationException("Refusing to send anything but live colours.");
        pipe.Push(command);
    }

    public void Dispose() => pipe.Dispose();
}
