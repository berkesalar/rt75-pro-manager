using System.Text;

namespace Rt75;

/// <summary>32-byte reports to and from the keyboard's live colour interface.</summary>
public interface IReportPipe : IDisposable
{
    void Write(ReadOnlySpan<byte> report);
    /// <summary>The next report, or null if none came in time.</summary>
    byte[]? Read(int milliseconds);
}

public class KeyboardException(string message) : Exception(message);

/// <summary>
/// The live colour part of firmware v1 and v2 (analysis/docs/protocol.md). Everything here only changes the keyboard's
/// memory, never its flash. Other commands, such as the ones that change settings or firmware, are refused.
/// </summary>
public sealed class LiveColours : IDisposable
{
    const int Report = 32, PerMessage = 9, Timeout = 250;
    readonly IReportPipe pipe;
    readonly Rgb?[] shown = new Rgb?[Keys.All.Length];

    /// <summary>Checks that this is the custom firmware and that its lights are numbered as expected. Does not change the lighting yet.</summary>
    public LiveColours(IReportPipe pipe)
    {
        this.pipe = pipe;
        var id = Ask([0xFE, 0x00], r => Encoding.ASCII.GetString(r, 4, 8) == "RT75LIVE");
        if (id[0] != 6)
            throw new KeyboardException("This keyboard's live colthe custom firmware is not a known version.");
        PollingRateWorks = (id[13] & 1) != 0;
        int count = BitConverter.ToUInt16(Ask([0x08, 0x43]), 2);
        if (count != Keys.All.Length)
            throw new KeyboardException($"The keyboard reports {count} lights instead of {Keys.All.Length}.");
        for (int i = 0; i < count; i++)
        {
            var r = Ask([0x08, 0x44, (byte)i, 0]);
            if (r[5] != Keys.All[i].Row || r[6] != Keys.All[i].Col)
                throw new KeyboardException($"Light {i} is not where it should be.");
        }
    }

    /// <summary>True with firmware v3 and later. Before that the keyboard stores the polling rate but ignores it for key presses.</summary>
    public bool PollingRateWorks { get; }

    /// <summary>False once another effect was chosen on the keyboard (Fn) or it was restarted.</summary>
    public bool InControl => Ask([0x08, 0x41])[2] == 1;

    public void TakeControl()
    {
        Array.Clear(shown);
        Ask([0x07, 0x41, 1, 0]);
    }

    /// <summary>Show a picture, sending only the groups of lights that changed.</summary>
    public void Show(ReadOnlySpan<Rgb> picture, bool everything = false)
    {
        Span<byte> request = stackalloc byte[5 + PerMessage * 3];
        for (int first = 0; first < picture.Length; first += PerMessage)
        {
            int n = Math.Min(PerMessage, picture.Length - first);
            bool changed = everything;
            for (int i = first; i < first + n && !changed; i++)
                changed = shown[i] != picture[i];
            if (!changed)
                continue;
            request[0] = 0x07; request[1] = 0x42; request[2] = (byte)first; request[3] = 0; request[4] = (byte)n;
            for (int i = 0; i < n; i++)
                (request[5 + i * 3], request[6 + i * 3], request[7 + i * 3]) = KeyboardColour.FromRgb(picture[first + i]);
            Ask(request[..(5 + n * 3)]);
            for (int i = first; i < first + n; i++)
                shown[i] = picture[i];
        }
    }

    static bool Allowed(ReadOnlySpan<byte> r) => (r[0], r[1]) switch
    {
        (0xFE, 0x00) or (0x08, 0x41) or (0x08, 0x43) => r.Length == 2,
        (0x08, 0x44) => r.Length == 4,
        (0x07, 0x41) => r.Length == 4 && r[2] == 1 && r[3] == 0,
        (0x07, 0x42) => r.Length == 5 + r[4] * 3 && r[4] is > 0 and <= PerMessage && r[3] == 0 && r[2] + r[4] <= Keys.All.Length,
        _ => false
    };

    byte[] Ask(ReadOnlySpan<byte> request, Func<byte[], bool>? isReply = null)
    {
        if (!Allowed(request))
            throw new InvalidOperationException("Refusing to send anything but live colours.");
        Span<byte> report = stackalloc byte[Report];
        report.Clear();
        request.CopyTo(report);
        pipe.Write(report);
        // Replies to other programs arrive here too, so wait for our own. It repeats the start of the request.
        int same = request[0] == 0x07 ? Math.Min(request.Length, 5) : 2;
        long end = Environment.TickCount64 + Timeout;
        for (long left = Timeout; left > 0; left = end - Environment.TickCount64)
        {
            if (pipe.Read((int)left) is not { Length: Report } reply)
                continue;
            if (isReply is not null ? isReply(reply) : reply.AsSpan(0, same).SequenceEqual(request[..same]))
                return reply;
            if (reply[0] == 0xFF && reply.AsSpan(1, same - 1).SequenceEqual(request[1..same]))
                throw new KeyboardException("The keyboard refused a live colour message.");
        }
        throw new KeyboardException("The keyboard did not answer.");
    }

    public void Dispose() => pipe.Dispose();
}
