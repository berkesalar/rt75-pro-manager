/// <summary>
/// Judges whether key events arrive closer together than 125 reports a second allow. Such a keyboard sends on an 8 ms grid:
/// events come together (several keys in one report) or about 8, 16, 24 ms apart, but never 2 to 6 ms apart.
/// Windows delivers events with a delay that varies a little, so the middle of the gap is judged and a few strays are allowed.
/// </summary>
public sealed class Gaps
{
    public const int Needed = 200;
    const double Together = 1.5, Grid = 6.5, Pause = 40, Strays = 0.015, Proof = 0.05;
    double last = double.NaN;

    /// <summary>Gaps that 125 Hz cannot produce, and gaps that it can.</summary>
    public int TooClose { get; private set; }
    public int Apart { get; private set; }
    public int Judged => TooClose + Apart;
    public double Share => Judged == 0 ? 0 : (double)TooClose / Judged;

    /// <summary>A key went down or up, at this time in milliseconds.</summary>
    public void Add(double time)
    {
        double gap = time - last;
        last = time;
        if (gap is >= Together and < Grid)
            TooClose++;
        else if (gap is >= Grid and < Pause)
            Apart++;
    }

    public Verdict Verdict => Judged < Needed ? Verdict.NotYet : Share >= Proof ? Verdict.Faster : Share <= Strays ? Verdict.FitsLimit : Verdict.Unclear;
}

public enum Verdict { NotYet, Faster, FitsLimit, Unclear }
