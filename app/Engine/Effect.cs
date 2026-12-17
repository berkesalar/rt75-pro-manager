using System.Numerics;

namespace Rt75;

/// <summary>An option of an effect. The window builds its controls, and the preset file its contents, from these.</summary>
public abstract class Setting(string id, string label)
{
    public string Id => id;
    public string Label => label;
}

public sealed class NumberSetting(string id, string label, double min, double max, double step, double value) : Setting(id, label)
{
    double current = value;
    public double Min => min;
    public double Max => max;
    public double Step => step;
    public double Value
    {
        get => current;
        set => current = double.IsFinite(value) ? Math.Clamp(Math.Round(value / step) * step, min, max) : current;
    }
}

public sealed class ColoursSetting(string id, string label, int most, params Rgb[] colours) : Setting(id, label)
{
    Rgb[] current = colours;
    /// <summary>How many colours may be given. There is always at least one.</summary>
    public int Most => most;
    public IReadOnlyList<Rgb> Colours
    {
        get => current;
        set { if (value.Count > 0) current = [.. value.Take(most)]; }
    }
}

/// <summary>One of several options. Files store the option's text, so never reword one.</summary>
public sealed class ChoiceSetting(string id, string label, params string[] options) : Setting(id, label)
{
    int current;
    public IReadOnlyList<string> Options => options;
    /// <summary>Position in <see cref="Options"/>.</summary>
    public int Value { get => current; set => current = value >= 0 && value < options.Length ? value : current; }
}

public sealed class SwitchSetting(string id, string label, bool value = false) : Setting(id, label)
{
    public bool Value { get; set; } = value;
}

public abstract class Effect
{
    /// <summary>Name in preset files. Never change one.</summary>
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract IReadOnlyList<Setting> Settings { get; }

    /// <summary>Advance by some seconds and write colour and opacity (W) of every key. The picture starts fully transparent.</summary>
    public abstract void Render(double seconds, Span<Vector4> picture);

    public virtual void KeyPressed(int key) { }
}

public static class Effects
{
    /// <summary>Every effect, grouped for the Add menu.</summary>
    public static readonly IReadOnlyList<(string Group, Func<Effect>[] Make)> Groups =
    [
        ("Reacts to key presses", [() => new Ripple()]),
        ("Whole keyboard", [() => new Solid(), () => new Breathing(), () => new CustomBlink(), () => new Lightning(), () => new Sequence(),
            () => new SmoothBlink(), () => new SparkleFade()]),
        ("Rainbows", [() => new Bloom(), () => new ColorWheel(), () => new DoubleRotatingRainbow(), () => new Hypnotoad(), () => new NoiseMap(),
            () => new RadialRainbow(), () => new RainbowWave(), () => new RotatingRainbow(), () => new SpectrumCycling(), () => new Spiral()]),
        ("Drops, stars and balls", [() => new BouncingBall(), () => new Bubbles(), () => new Mosaic(), () => new MotionPoints(), () => new Rain(),
            () => new StarryNight()]),
        ("Moving bars", [() => new Clock(), () => new Comet(), () => new CustomMarquee(), () => new Fill(), () => new Marquee(), () => new MotionPoint(),
            () => new Policing(), () => new RandomMarquee(), () => new Stack(), () => new Swap(), () => new Visor(), () => new ZigZag()]),
        ("Waves and shapes", [() => new BreathingCircle(), () => new CrossingBeams(), () => new CustomGradientWave(), () => new FractalMotion(),
            () => new GradientWave(), () => new MovingPanes(), () => new RandomSpin(), () => new RotatingBeam(), () => new Sunrise(),
            () => new SwirlCircles(), () => new Wavy()])
    ];

    public static readonly IReadOnlyList<Func<Effect>> All = [.. Groups.SelectMany(g => g.Make)];

    public static Effect? Create(string id) => All.Select(make => make()).FirstOrDefault(e => e.Id == id);
}
