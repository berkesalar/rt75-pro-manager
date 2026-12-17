using System.Diagnostics;

namespace Rt75;

/// <summary>
/// The settings interface by radio, through the 2.4 GHz receiver (analysis/docs/wireless.md). The receiver passes questions on to the
/// keyboard and keeps a single answer. This class makes that look like the cable: Get returns the answer, or the question itself if
/// none came. Commands below 80 are never answered by radio.
/// </summary>
public sealed class ReceiverPipe(IFeaturePipe receiver) : IFeaturePipe
{
    const byte Status = 0xF7, Target = 0xF6, Keyboard = 10, Fetch = 0xFC, Identify = 0x8F;
    const int Report = 64, Nonce = 10;
    /// <summary>The keyboard usually answers within 15 ms; the longest seen was 156 ms.</summary>
    static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(500);
    const int Meetings = 3;
    static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(1);
    static int number = Environment.TickCount;

    readonly PreciseTimer timer = new();
    byte[] question = new byte[Report];
    byte[]? answer;
    bool due;
    /// <summary>An answer may still be on its way, from before this was opened or because it did not come in time.</summary>
    bool unsure = true;

    public bool Wireless => true;

    /// <summary>What the receiver knows by itself. Asking costs the keyboard nothing and does not keep it awake.</summary>
    /// <param name="Battery">In percent; null until the keyboard has told the receiver.</param>
    /// <param name="Flag">Not known. It is not "charging": tried on a real keyboard. A change may mean that the keyboard went away.</param>
    public sealed record ReceiverStatus(bool Waiting, int? Battery, bool Flag, bool Ready);

    public ReceiverStatus ReadStatus()
    {
        Tell(Status);
        var r = receiver.Get();
        for (int i = 0; i < 5 && r[0] == Status; i++)       // still the question
            r = receiver.Get();
        return new(r[0] == 1, r[1] is > 0 and <= 100 ? r[1] : null, r[3] != 0, r[5] == 1);
    }

    public void Set(ReadOnlySpan<byte> report)
    {
        Refuse(report);
        if (unsure)
            Meet();
        Forward(report);
    }

    /// <summary>Sends something that has no answer, such as colours. Nobody will know whether it arrived.</summary>
    public void Push(ReadOnlySpan<byte> command)
    {
        var report = new byte[Report];
        command.CopyTo(report);
        Sign(report);
        Refuse(report);
        if (report[0] >= 0x80)
            throw new InvalidOperationException("This one has an answer.");
        Forward(report);
    }

    /// <summary>The receiver obeys these itself, or they would leave the keyboard without firmware.</summary>
    static void Refuse(ReadOnlySpan<byte> report)
    {
        if (report.Length != Report || report[0] is >= 0xF0 or 0x7A or 0x7F or 0xC5)
            throw new InvalidOperationException("Refusing to send this through the receiver.");
    }

    public byte[] Get()
    {
        if (answer is null && due)
        {
            answer = Collect(Patience);
            due = false;
            unsure = answer is null;
        }
        return [.. answer ?? question];
    }

    /// <summary>Whether the RT75 PRO answers right now. It does not while it sleeps, is off or uses another connection.</summary>
    public bool Answers()
    {
        try { Meet(); }
        catch (KeyboardException) { return false; }
        return true;
    }

    /// <summary>The question that KeyboardStatus reads the answer to. Older firmware sends it back unchanged. Null if nothing came.</summary>
    public byte[]? AskStatus(int tries = 2, TimeSpan? patience = null) => AskNumbered(KeyboardStatus.Command, tries, patience ?? Patience);

    void Meet()
    {
        if (AskNumbered(Identify, Meetings, Patience) is null)
            throw new KeyboardException("The keyboard does not answer through the receiver. If it is asleep, press a key on it. Otherwise check that it is switched to 2.4 GHz.");
    }

    /// <summary>
    /// Answers do not say what they belong to, so a late one could pass for the next. This asks with a number the keyboard sends
    /// back. Once that comes, everything older is gone: answers arrive in order, and the receiver keeps only the last.
    /// </summary>
    byte[]? AskNumbered(byte command, int tries, TimeSpan patience)
    {
        var ask = new byte[Report];
        for (int i = 0; i < tries; i++)
        {
            ushort mine = (ushort)Interlocked.Increment(ref number);
            ask[0] = command;
            BitConverter.TryWriteBytes(ask.AsSpan(Nonce), mine);
            Sign(ask);
            Forward(ask);
            var clock = Stopwatch.StartNew();
            while (patience - clock.Elapsed is var left && left > TimeSpan.Zero)
                if (Collect(left) is { } reply && reply[0] == command && (command != Identify || reply[1] != 0) && BitConverter.ToUInt16(reply, Nonce) == mine)
                {
                    due = unsure = false;
                    return reply;
                }
        }
        unsure = true;
        return null;
    }

    void Forward(ReadOnlySpan<byte> report)
    {
        for (var clock = Stopwatch.StartNew(); !ReadStatus().Ready && clock.Elapsed < Patience;)
            timer.Wait(Moment);
        Tell(Target, Keyboard);
        receiver.Set(report);
        question = report.ToArray();
        answer = null;
        due = report[0] >= 0x80;
    }

    byte[]? Collect(TimeSpan patience)
    {
        for (var clock = Stopwatch.StartNew(); !ReadStatus().Waiting;)
        {
            if (clock.Elapsed > patience)
                return null;
            timer.Wait(Moment);
        }
        Tell(Fetch);
        return receiver.Get();
    }

    /// <summary>A command for the receiver itself. These three are the only ones; others pair it anew or erase its firmware.</summary>
    void Tell(byte command, byte value = 0)
    {
        var report = new byte[Report];
        (report[0], report[1]) = (command, value);
        Sign(report);
        receiver.Set(report);
    }

    static void Sign(byte[] report)
    {
        int sum = 0;
        foreach (byte b in report.AsSpan(0, 7))
            sum += b;
        report[7] = (byte)(0xFF - sum);
    }

    public void Dispose()
    {
        timer.Dispose();
        receiver.Dispose();
    }
}
