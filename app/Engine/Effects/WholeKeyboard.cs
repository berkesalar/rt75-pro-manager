using System.Numerics;

namespace Rt75;

public sealed class Breathing() : FieldEffect("breathing", "Breathing")
{
    readonly ColoursSetting colours = new("colours", "Colours (one per breath, in turn)", 12, new Rgb(0xFF, 0x00, 0xDD), new Rgb(0x00, 0xE9, 0xFF));
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting speed = Speed(10, 200, 100);
    double progress;
    int breath;
    Rgb any = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colours, random, speed];
    protected override Vector4 At(double x, double y, int key) =>
        (random.Value ? any : Pick(colours, breath)).With(Math.Pow(Math.Sin(progress), 3));
    protected override void Step(double seconds)
    {
        progress += speed.Value / 100 * seconds;
        if (progress < Math.PI)
            return;
        progress %= Math.PI;
        breath++;
        any = Paint.RandomColour();
    }
}

public sealed class Sequence() : FieldEffect("sequence", "Sequence")
{
    readonly ColoursSetting colours = Colours(12, 0xFF0066, 0x6E06FF, 0x00E9FF, 0x08FF00);
    readonly NumberSetting hold = new("hold", "Show each colour (seconds)", 0.1, 60, 0.1, 1), fade = new("fade", "Fade (seconds)", 0, 60, 0.1, 1);
    double time;
    int at;

    public override IReadOnlyList<Setting> Settings => [colours, hold, fade];
    protected override Vector4 At(double x, double y, int key) =>
        Paint.Mix(Pick(colours, at), Pick(colours, at + 1), time <= hold.Value ? 0 : (time - hold.Value) / fade.Value);
    protected override void Step(double seconds)
    {
        time += seconds;
        if (time < hold.Value + fade.Value)
            return;
        time = 0;
        at = (at + 1) % colours.Colours.Count;
    }
}

public sealed class SmoothBlink() : FieldEffect("smooth-blink", "Smooth Blink")
{
    readonly ColoursSetting colours = new("colours", "Colours (blink, rest)", 2, new Rgb(0xFF, 0x00, 0x66), new Rgb(0x6E, 0x06, 0xFF));
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting interval = new("interval", "Rest (seconds)", 0.1, 20, 0.1, 2), strength = Percent("strength", "Strength", 100);
    readonly NumberSetting pulses = new("pulses", "Blinks in a row", 1, 20, 1, 2), length = new("pulse-duration", "Length of a blink (seconds)", 0.1, 10, 0.1, 0.5);
    readonly ChoiceSetting shape = new("shape", "Shape", "Whole keyboard", "Circle");
    readonly NumberSetting centreX = Percent("cx", "Circle centre, left to right", 50), centreY = Percent("cy", "Circle centre, top to bottom", 50);
    double time;
    Rgb[] before = [Paint.RandomColour(), Paint.RandomColour()], after = [Paint.RandomColour(), Paint.RandomColour()];

    public override IReadOnlyList<Setting> Settings => [colours, random, interval, pulses, length, strength, shape, centreX, centreY];

    Vector4 Colour(int i) => random.Value ? Paint.Mix(before[i], after[i], time / (interval.Value / 2)) : Pick(colours, i).With(1);

    protected override Vector4 At(double x, double y, int key)
    {
        double least = 1 - strength.Value / 200, rest = 1;
        if (time >= interval.Value)
        {
            double wave = (1 + Math.Sin(Math.Tau * (time - interval.Value) / length.Value - Math.PI / 2)) / 2;
            rest = wave - (wave - least) / least;
        }
        if (shape.Value == 1 && rest < 1)
            rest += Distance(x - Right * centreX.Value / 100, y - Bottom * centreY.Value / 100) / (Columns + Rows);
        return Vector4.Lerp(Colour(0), Colour(1), (float)Math.Clamp(rest, 0, 1));
    }

    protected override void Step(double seconds)
    {
        time += seconds;
        if (time < interval.Value + pulses.Value * length.Value)
            return;
        time = 0;
        (before, after) = (after, [Paint.RandomColour(), Paint.RandomColour()]);
    }
}

/// <summary>Up to four patterns one after another. Where the plugin has a list to build up, this has four drop-downs.</summary>
public sealed class CustomBlink() : FieldEffect("custom-blink", "Custom Blink")
{
    static readonly string[] Names =
    [
        "Blink 1", "Blink 2", "Marquee 1", "Marquee 2", "Marquee 3", "Marquee 4", "Breath 1", "Breath 2", "Breath 3", "Breath 4", "Breath 5",
        "Moving band 1", "Moving band 2", "Moving band 3", "Moving band 4", "Flash 1", "Flash 2", "Flash 3", "Flash 4", "Alternate 1", "Alternate 2"
    ];

    readonly ColoursSetting colours = Colours(4, 0xFF0066, 0x00E9FF, 0xFF00DD, 0x08FF00);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting speed = Speed(1, 50, 20), interval = new("interval", "Time per pattern", 1, 100, 1, 10);
    readonly ChoiceSetting[] steps =
    [
        new("pattern-1", "First pattern", Names), new("pattern-2", "Second pattern", ["None", .. Names]) { Value = 8 },
        new("pattern-3", "Third pattern", ["None", .. Names]) { Value = 12 }, new("pattern-4", "Fourth pattern", ["None", .. Names])
    ];
    double time;
    int shown;
    Rgb[] any = Four();

    static Rgb[] Four() => [Paint.RandomColour(), Paint.RandomColour(), Paint.RandomColour(), Paint.RandomColour()];

    public override IReadOnlyList<Setting> Settings => [colours, random, speed, interval, .. steps];

    protected override Vector4 At(double x, double y, int key)
    {
        int i = Column(x);
        bool even = Paint.Mod(Math.Floor(time), 2) == 0;
        double Wave(double pace) => (1 + Math.Sin(pace * time)) / 2;
        Vector4 Colour(int c, double opacity = 1) => (random.Value ? any[c] : Pick(colours, c)).With(opacity);
        int Moved(double pace) => (int)Math.Floor(i + pace * time);
        bool Every(int at, int n) => Paint.Mod(at, n) == 0;

        Vector4 Pairs(int at, int c) => Every(at, 2) ? default : Colour(c + (Every(at + 1, 4) == even ? 0 : 1));
        Vector4 Breath(int at, int c) => Every(at, 2) ? default : Every(at + 1, 4) ? Colour(c, Wave(1)) : Colour(c + 1, Wave(2));
        Vector4 Band(int at) => Colour((int)Paint.Mod(at, 4));
        Vector4 Flash(double pace) => Wave(pace) > 0.5 ? Colour(i % 4) : default;
        Vector4 Halves(int c) => Colour(c + (i >= Columns / 2 == even ? 0 : 1));

        return shown switch
        {
            0 => Pairs(i, 0), 1 => Pairs(i, 2),
            2 => Pairs(Moved(1), 0), 3 => Pairs(Moved(-1), 2), 4 => Pairs(Moved(2), 0), 5 => Pairs(Moved(-2), 2),
            6 => Breath(i, 0), 7 => Breath(Moved(1), 0), 8 => Breath(i, 2), 9 => Breath(Moved(-1), 2),
            10 => Colour(i % 4, i % 2 == 0 ? Wave(1) : 1 - Wave(1)),
            11 => Band(Moved(1)), 12 => Band(Moved(-1)), 13 => Band(Moved(2)), 14 => Band(Moved(-2)),
            15 => Flash(2), 16 => Flash(4), 17 => Flash(8), 18 => Flash(16),
            19 => Halves(0), _ => Halves(2)
        };
    }

    protected override void Step(double seconds)
    {
        time += 0.1 * speed.Value * seconds;
        int[] chosen = [steps[0].Value, .. steps.Skip(1).Where(s => s.Value > 0).Select(s => s.Value - 1)];
        int now = chosen[(int)(time / interval.Value) % chosen.Length];
        if (now != shown)
            any = Four();
        shown = now;
    }
}

public sealed class Lightning() : FieldEffect("lightning", "Lightning")
{
    readonly ColoursSetting colour = Colours(1, 0xC8E4FF);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting speed = new("speed", "How often", 1, 100, 1, 20), decay = new("decay", "Decay", 2, 60, 1, 10);
    readonly ChoiceSetting mode = new("mode", "Strikes", "Whole keyboard", "Single keys");
    readonly double[] light = new double[Keys.All.Length];
    readonly Vector4[] any = new Vector4[Keys.All.Length];

    public override IReadOnlyList<Setting> Settings => [colour, random, speed, decay, mode];
    protected override Vector4 At(double x, double y, int key)
    {
        int i = mode.Value == 0 ? 0 : key;
        return (random.Value ? any[i] : Pick(colour, 0).With(1)) with { W = (float)light[i] };
    }
    protected override void Step(double seconds)
    {
        for (int i = 0; i < light.Length; i++)
        {
            light[i] *= Math.Exp(-decay.Value * seconds);
            if (!Chance(speed.Value / (mode.Value == 0 ? 1000 : 1000 * light.Length), seconds))
                continue;
            light[i] = 1;
            any[i] = Paint.Hue(Between(0, 360), Between(0, 1));
        }
    }
}

public sealed class SparkleFade() : FieldEffect("sparkle-fade", "Sparkle Fade")
{
    readonly ColoursSetting colour = Colours(1, 0xFFB000);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting off = new("off", "Dark (seconds)", 0, 60, 0.1, 0.5), fadeIn = new("fade-in", "Fade in (seconds)", 0.1, 60, 0.1, 3), fadeOut = new("fade-out", "Fade out (seconds)", 0.1, 60, 0.1, 10);
    readonly (double Wait, double Fade)[] keys = new (double, double)[Keys.All.Length];
    double time;
    Rgb any = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colour, random, off, fadeIn, fadeOut];
    protected override Vector4 At(double x, double y, int key)
    {
        double rising = (time - off.Value) / fadeIn.Value, falling = time - off.Value - fadeIn.Value;
        // Every key waits for up to half of the time, then takes up to the other half to fade.
        double half = fadeOut.Value / 2, left = 1 - (falling - keys[key].Wait * half) / Math.Max(keys[key].Fade * half, 0.001);
        return (random.Value ? any : Pick(colour, 0)).With(falling < 0 ? rising : left);
    }
    protected override void Step(double seconds)
    {
        if (time == 0)
            for (int i = 0; i < keys.Length; i++)
                keys[i] = (Between(0, 1), Between(0, 1));
        time += seconds;
        if (time < off.Value + fadeIn.Value + fadeOut.Value)
            return;
        time = 0;
        any = Paint.RandomColour();
    }
}
