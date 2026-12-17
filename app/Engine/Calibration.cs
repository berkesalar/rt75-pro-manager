using System.Diagnostics;

namespace Rt75;

/// <summary>
/// Teaches the keyboard where every key is at the top and at the bottom. First nobody may touch a key, then every key has to be pressed
/// all the way down once. Run it in the background; the properties tell how far it is. Meanwhile the keyboard looks at the bare sensors
/// only: actuation points, dead zones and rapid trigger do not count, and no key types.
/// </summary>
public sealed class Calibration
{
    public enum Step { Released, Press, Saving, Finished }

    /// <summary>How long no key may move while the top is measured. Only tests change this.</summary>
    public static TimeSpan StillTime { get; set; } = TimeSpan.FromSeconds(4);
    /// <summary>A key only counts once its sensor changed by this much. The firmware ignores 500 or less; a little more to be sure.</summary>
    public const int Enough = 520;
    /// <summary>More change than this while the keys should be at rest means that somebody touched one.</summary>
    const int Touched = 150;
    /// <summary>A key that moved less than this part of what is usual here was probably not pressed all the way down.</summary>
    const double Clearly = 0.75;
    /// <summary>So many keys have to be done before it is known what is usual.</summary>
    const int Usual = 10;
    const int Restarts = 20;

    public Step Now { get; private set; }
    public TimeSpan Left { get; private set; } = StillTime;
    /// <summary>The key that moved while it should not have, or -1.</summary>
    public int Moved { get; private set; } = -1;
    /// <summary>The keys that were pressed far enough and released again.</summary>
    public bool[] Pressed { get; } = new bool[Keys.All.Length];
    /// <summary>How far every key is down, from 0 to 1 at the depth that is needed.</summary>
    public double[] Down { get; } = new double[Keys.All.Length];
    /// <summary>The keys among them that moved clearly less than the others. Pressing one again settles it, whatever comes out: some
    /// switches simply move less, and the keyboard keeps the deepest press.</summary>
    public bool[] Short { get; } = new bool[Keys.All.Length];

    /// <summary>Does everything. Finishes by itself once every key was pressed and released, or earlier when told to; keys that
    /// were not pressed then keep their old bottom.</summary>
    public void Run(KeyboardSettings keyboard, CancellationToken finish)
    {
        int[] rest = MeasureTop(keyboard);
        Now = Step.Press;
        keyboard.StartMeasuringBottom();
        try
        {
            var released = Stopwatch.StartNew();
            int[] deepest = new int[rest.Length];
            bool[] held = new bool[rest.Length], again = new bool[rest.Length];
            while (!finish.IsCancellationRequested && !(Pressed.All(p => p) && !Short.Contains(true) && released.ElapsedMilliseconds > 1000))
            {
                int[] readings = keyboard.ReadReadings();
                for (int i = 0; i < rest.Length; i++)
                {
                    int moved = rest[i] - readings[i];
                    Down[i] = Math.Clamp(moved / (double)Enough, 0, 1);
                    deepest[i] = Math.Max(deepest[i], moved);
                    held[i] |= moved > Enough;
                    if (moved > Touched)
                        released.Restart();
                    else if (held[i])
                    {
                        held[i] = false;
                        Pressed[i] = true;
                        again[i] |= Short[i];
                    }
                }
                int[] done = [.. deepest.Where((_, i) => Pressed[i]).Order()];
                for (int i = 0; i < rest.Length && done.Length >= Usual; i++)
                    Short[i] = Pressed[i] && !again[i] && deepest[i] < Clearly * done[done.Length / 2];
            }
        }
        catch
        {
            try { keyboard.SaveBottom(); }          // or the keyboard would go on measuring until it is unplugged
            catch (Exception) { }
            throw;
        }
        Now = Step.Saving;
        keyboard.SaveBottom();
        Now = Step.Finished;
    }

    int[] MeasureTop(KeyboardSettings keyboard)
    {
        for (int i = 0; i < Restarts; i++)
        {
            keyboard.StartMeasuringTop();           // also forgets what was measured before
            int[] first = keyboard.ReadReadings();
            var time = Stopwatch.StartNew();
            bool still = true;
            while (still && time.Elapsed < StillTime)
            {
                Left = StillTime - time.Elapsed;
                int[] readings = keyboard.ReadReadings();
                int moved = Enumerable.Range(0, first.Length).FirstOrDefault(k => Math.Abs(readings[k] - first[k]) > Touched, -1);
                still = moved < 0;
                if (!still)
                    Moved = moved;
            }
            if (!still)
                continue;
            Moved = -1;
            keyboard.SaveTop();
            return first;
        }
        throw new KeyboardException("Keys kept moving, so nothing was saved. Unplug the keyboard and plug it in again, then start over without touching it.");
    }
}
