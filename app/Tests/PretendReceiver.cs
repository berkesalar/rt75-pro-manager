using System.IO;
using System.Diagnostics;
using Rt75;

/// <summary>
/// The 2.4 GHz receiver 3151:5038 with a pretend keyboard behind it: one place for an answer, answers only to commands from 80 up, answers that
/// come late, packets that get lost, and a keyboard that sleeps. Fails on commands that would pair the receiver anew or erase something.
/// </summary>
public sealed class PretendReceiver(IFeaturePipe keyboard) : IFeaturePipe
{
    readonly Queue<(TimeSpan At, byte[] Answer)> coming = [];
    readonly Stopwatch clock = Stopwatch.StartNew();
    byte[] buffer = new byte[64];
    byte[]? waiting;
    TimeSpan readyAt;
    bool aimed;

    public volatile bool Asleep, Flag, Unplugged;
    public byte Battery = 80;
    /// <summary>How many commands that set something, or questions, get lost on the way.</summary>
    public int LoseSets, LoseQuestions;
    /// <summary>Loses only commands for which this holds.</summary>
    public Func<byte[], bool> Losing = _ => true;
    /// <summary>So many answers take this long.</summary>
    public int LateAnswers;
    public TimeSpan Late = TimeSpan.FromMilliseconds(600);
    /// <summary>The keyboard has the custom firmware version 5, which hears the commands for SOCD groups by radio.</summary>
    public bool HearsGroups;
    /// <summary>What went through the air.</summary>
    public int Radio;

    public void Set(ReadOnlySpan<byte> report)
    {
        if (Unplugged)
            throw new IOException("Unplugged.");
        var r = report.ToArray();
        if (r.Length != 64 || (byte)r[..8].Sum(b => b) != 0xFF)
            throw new Exception($"Malformed: {Convert.ToHexString(r)}");
        Arrive();
        switch (r[0])
        {
            case 0xF7:
                buffer = new byte[64];
                (buffer[0], buffer[1], buffer[3], buffer[5], buffer[6]) = (waiting is null ? (byte)0 : (byte)1, Battery, Flag ? (byte)1 : (byte)0, clock.Elapsed >= readyAt ? (byte)1 : (byte)0, 1);
                return;
            case 0xF6 when r[1] == 10: aimed = true; buffer = r; return;
            case 0xFC when waiting is not null: (buffer, waiting) = (waiting, null); return;
            case >= 0xF0 or 0x7A or 0x7F or 0xC5: throw new Exception($"The app sent {Convert.ToHexString(r)} to the receiver");
            case 0xEA or 0x6A when HearsGroups: break;
            case 0xEA or 0x6A or 0x01 or 0x1C or 0x1E: throw new Exception($"Not by radio: {Convert.ToHexString(r)}");
        }
        if (!aimed || clock.Elapsed < readyAt)
            throw new Exception("The receiver was not ready.");
        Radio++;
        buffer = r;
        readyAt = clock.Elapsed + TimeSpan.FromMilliseconds(2);
        bool question = r[0] >= 0x80;
        if (Asleep || Losing(r) && (question ? LoseQuestions > 0 && LoseQuestions-- > 0 : LoseSets > 0 && LoseSets-- > 0))
            return;
        keyboard.Set(r);
        if (!question)
            return;
        var at = readyAt + (LateAnswers > 0 && LateAnswers-- > 0 ? Late : default);
        coming.Enqueue((coming.Count > 0 && coming.Last().At > at ? coming.Last().At : at, keyboard.Get()));
    }

    void Arrive()
    {
        while (coming.TryPeek(out var next) && next.At <= clock.Elapsed)
            waiting = coming.Dequeue().Answer;
    }

    public byte[] Get() => Unplugged ? throw new IOException("Unplugged.") : [.. buffer];
    public void Dispose() { }
}
