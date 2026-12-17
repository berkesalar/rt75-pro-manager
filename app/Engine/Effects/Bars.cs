using System.Numerics;

namespace Rt75;

public sealed class Clock() : FieldEffect("clock", "Clock")
{
    readonly ColoursSetting colours = new("colours", "Colours (hours, minutes, seconds)", 3, new Rgb(0xFF, 0x00, 0x66), new Rgb(0x00, 0xE9, 0xFF), new Rgb(0xFF, 0xFF, 0xFF));
    readonly ChoiceSetting mode = new("mode", "Hours", "12-hour", "24-hour");
    readonly SwitchSetting reverse = Reverse();
    double hour, minute, second;

    public override IReadOnlyList<Setting> Settings => [colours, mode, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key)
    {
        Vector4 Hand(int colour, double part) => Pick(colours, colour).With(1 - Math.Abs(x - part * Right));
        return Layer.Over(Layer.Over(Hand(2, second), Hand(1, minute)), Hand(0, hour));
    }
    protected override void Step(double seconds)
    {
        var now = DateTime.Now.TimeOfDay;
        hour = now.TotalHours / (mode.Value == 0 ? 12 : 24) % 1;
        minute = now.TotalHours % 1;
        second = now.TotalMinutes % 1;
    }
}

public sealed class Comet() : FieldEffect("comet", "Comet")
{
    readonly ColoursSetting colour = Colours(1, 0x00E9FF);
    readonly SwitchSetting rainbow = RandomColours("Rainbow instead"), reverse = Reverse();
    readonly NumberSetting speed = Speed(1, 50, 25), size = Percent("size", "Comet size", 50, 1);
    double time;

    public override IReadOnlyList<Setting> Settings => [colour, rainbow, speed, size, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key)
    {
        double tail = size.Value / 100 * Columns, behind = time % 1 * 2 * Columns - x;
        if (behind < 0 || behind > tail)
            return default;
        double light = 1 - behind / tail;
        var (hue, saturation, value) = Paint.ToHsv(Pick(colour, 0));
        if (rainbow.Value)
            (hue, saturation, value) = (1000 * time + behind / tail * 360, 1, 1);
        return Paint.Hue(hue, Math.Pow(light, 0.2) * saturation, value) with { W = (float)Math.Pow(light, 3) };
    }
    protected override void Step(double seconds) => time += 0.01 * speed.Value * seconds;
}

public sealed class CustomMarquee() : FieldEffect("custom-marquee", "Custom Marquee")
{
    readonly ColoursSetting colours = Colours(16, 0xFF0066, 0xFF00DD, 0x6E06FF, 0x0040FF, 0x00E9FF);
    readonly NumberSetting speed = Speed(1, 50, 8);
    readonly SwitchSetting reverse = Reverse();
    double progress;

    public override IReadOnlyList<Setting> Settings => [colours, speed, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key) =>
        colours.Colours[(int)Paint.Mod(Column(x) + Math.Floor(progress), colours.Colours.Count)].With(1);
    protected override void Step(double seconds) => progress += speed.Value * seconds;
}

public sealed class Fill() : FieldEffect("fill", "Fill")
{
    readonly ColoursSetting colour = Colours(1, 0xFF00DD);
    readonly SwitchSetting random = RandomColours(), reverse = Reverse();
    readonly NumberSetting speed = Speed(10, 100, 50);
    double time;
    Rgb any = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colour, random, speed, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key) =>
        (random.Value ? any : Pick(colour, 0)).With(time >= 1 ? 2 - time : time * Columns - x);
    protected override void Step(double seconds)
    {
        time += 0.01 * speed.Value * seconds;       // fills up to 1, then fades until 2
        if (time < 2)
            return;
        time %= 2;
        any = Paint.RandomColour();
    }
}

public sealed class Marquee() : FieldEffect("marquee", "Marquee")
{
    readonly ColoursSetting colour = Colours(1, 0xFF0066);
    readonly SwitchSetting rainbow = RandomColours("Rainbow instead"), reverse = Reverse();
    readonly NumberSetting speed = Speed(1, 200, 50), spacing = new("spacing", "Spacing", 2, 16, 1, 4);
    double progress, hue;

    public override IReadOnlyList<Setting> Settings => [colour, rainbow, speed, spacing, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key) =>
        Paint.Mod(Column(x) + Math.Floor(progress), spacing.Value) != 0 ? default : rainbow.Value ? Paint.Hue(hue) : Pick(colour, 0).With(1);
    protected override void Step(double seconds)
    {
        progress += 0.1 * speed.Value * seconds;
        hue += 60 * seconds;
    }
}

public sealed class RandomMarquee() : FieldEffect("random-marquee", "Random Marquee")
{
    readonly ColoursSetting colour = Colours(1, 0x08FF00);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting speed = Speed(1, 200, 50);
    double left, moved, pace = 1, length = 1;
    int spacing = 2, way = 1;
    Rgb any = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colour, random, speed];
    protected override Vector4 At(double x, double y, int key) =>
        Paint.Mod(Column(x) + way * Math.Floor(moved), 2 * spacing) == 0 ? (random.Value ? any : Pick(colour, 0)).With(1) : default;
    protected override void Step(double seconds)
    {
        double step = 0.005 * speed.Value * length * seconds;
        moved += 20 * step * pace;
        left -= step;
        if (left > 0)
            return;
        (left, pace, length, way, spacing, any) = (1, Between(0.5, 1.5), Between(0.5, 1.5), Random.Shared.Next(2) * 2 - 1, 1 + Random.Shared.Next(3), Paint.RandomColour());
    }
}

public sealed class MotionPoint() : FieldEffect("motion-point", "Motion Point")
{
    readonly ColoursSetting colour = Colours(1, 0xFF0000);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting speed = Speed(1, 50, 25);
    double progress;
    Rgb any = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colour, random, speed];
    protected override Vector4 At(double x, double y, int key) =>
        (random.Value ? any : Pick(colour, 0)).With(1 - Math.Abs(x - (1 + Math.Sin(progress)) / 2 * Right) / 2);
    protected override void Step(double seconds)
    {
        bool right = Math.Cos(progress) > 0;
        progress += 0.1 * speed.Value * seconds;
        if (right != Math.Cos(progress) > 0)
            any = Paint.RandomColour();
    }
}

/// <summary>A soft border between two colours that sweeps to the right and back.</summary>
public abstract class Sweep(string id, string name) : FieldEffect(id, name)
{
    readonly NumberSetting speed = Speed(1, 100, 50), width = Percent("width", "Width", 20, 1);
    protected double Progress { get; private set; }
    protected bool Turned { get; private set; }

    public override IReadOnlyList<Setting> Settings => [speed, width];

    /// <param name="leading">The colour that spreads on the way to the right.</param>
    protected Vector4 Sweeping(double x, Vector4 leading, Vector4 other)
    {
        double w = Math.Max(1.5 / Columns, width.Value / 100), part = Progress % 1;
        bool right = part < 0.5;
        double gap = (right ? 2 * part : 2 * (1 - part)) * (1 + 4 * w) - 1.5 * w - x / Right;
        double outside = gap < 0 ? 1 + gap / w : gap > w ? 2 - gap / w : 1;        // both ends fade out
        var colour = Vector4.Lerp(other, leading, (float)Math.Clamp(gap / w, 0, 1));
        if (!right)
            colour = Vector4.Lerp(leading, other, (float)Math.Clamp(gap / w, 0, 1));
        colour.W *= (float)Math.Clamp(outside, 0, 1);
        return colour;
    }

    protected override void Step(double seconds)
    {
        int half = (int)(Progress * 2);
        Progress += 0.01 * speed.Value * seconds;
        Turned = (int)(Progress * 2) != half;
    }
}

public sealed class Visor() : Sweep("visor", "Visor")
{
    readonly ColoursSetting colours = Colours(2, 0xFF0000, 0x0000FF);
    readonly SwitchSetting random = RandomColours();
    Rgb any1 = Paint.RandomColour(), any2 = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colours, random, .. base.Settings];
    protected override Vector4 At(double x, double y, int key) => random.Value
        ? Sweeping(x, any1.With(1), any2.With(1)) : Sweeping(x, Pick(colours, 0).With(1), Pick(colours, 1).With(1));
    protected override void Step(double seconds)
    {
        base.Step(seconds);
        if (Turned)
            (any1, any2) = (Paint.RandomColour(), Paint.RandomColour());
    }
}

public sealed class Policing() : Sweep("policing", "Policing")
{
    const double FlashLength = 0.05;

    readonly ColoursSetting colours = new("colours", "Colours (one per sweep, in turn)", 12, new Rgb(0xFF, 0x00, 0x00), new Rgb(0x00, 0x00, 0xFF));
    readonly SwitchSetting random = RandomColours();
    double flash;
    Rgb any = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colours, random, .. base.Settings];
    protected override Vector4 At(double x, double y, int key)
    {
        var colour = (random.Value ? any : Pick(colours, (int)(Progress * 2))).With(1);
        return flash > 0 ? colour : Sweeping(x, colour, colour with { W = 0 });
    }
    protected override void Step(double seconds)
    {
        base.Step(seconds);
        flash -= seconds;
        if (!Turned)
            return;
        flash = FlashLength;
        any = Paint.RandomColour();
    }
}

public sealed class Stack() : FieldEffect("stack", "Stack")
{
    readonly ColoursSetting colour = Colours(1, 0x6E06FF);
    readonly SwitchSetting random = RandomColours(), reverse = Reverse();
    readonly NumberSetting speed = Speed(1, 20, 10);
    readonly ChoiceSetting direction = new("direction", "Direction", "Horizontal", "Vertical");
    double progress;
    int full, along = -1;       // how many places are filled for good; the direction that was for
    Rgb any = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colour, random, speed, direction, reverse];
    protected override Vector4 At(double x, double y, int key)
    {
        int last = direction.Value == 0 ? Columns - 1 : Rows - 1;
        double at = direction.Value == 0 ? x : y;
        if (reverse.Value)
            at = last - at;
        return (random.Value ? any : Pick(colour, 0)).With(at > last - full + 0.5 ? 1 : 1 - Math.Abs(progress - at));
    }
    protected override void Step(double seconds)
    {
        int places = direction.Value == 0 ? Columns : Rows;
        bool restart = along != direction.Value;
        progress += 0.1 * speed.Value * places * seconds;
        if (progress >= places - 1 - full)
        {
            progress = 0;
            restart |= ++full == places - 1;
        }
        if (!restart)
            return;
        (progress, full, along, any) = (0, 0, direction.Value, Paint.RandomColour());
    }
}

public sealed class Swap() : FieldEffect("swap", "Swap")
{
    readonly ColoursSetting colours = Colours(2, 0xFF00DD, 0x00E9FF);
    readonly SwitchSetting random = RandomColours(), reverse = Reverse();
    readonly NumberSetting speed = Speed(1, 20, 10);
    double time;
    Rgb any1 = Paint.RandomColour(), any2 = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colours, random, speed, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key)
    {
        double filled = (time < 1 ? 1 - time : time - 1) * (Columns + 1);
        var (a, b) = random.Value ? (any1, any2) : (Pick(colours, 0), Pick(colours, 1));
        return Paint.Mix(b, a, filled - x);
    }
    protected override void Step(double seconds)
    {
        bool away = time < 1;
        time = (time + 0.1 * speed.Value * seconds) % 2;
        if (away == time < 1)
            return;
        if (away)
            any1 = Paint.RandomColour();        // each colour changes while it is out of sight
        else
            any2 = Paint.RandomColour();
    }
}

public sealed class ZigZag() : FieldEffect("zig-zag", "Zig Zag")
{
    readonly ColoursSetting colour = Colours(1, 0x00FFEA);
    readonly SwitchSetting rainbow = RandomColours("Rainbow instead"), reverse = Reverse();
    readonly NumberSetting speed = Speed(1, 100, 20);
    double time;

    public override IReadOnlyList<Setting> Settings => [colour, rainbow, speed, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key)
    {
        int column = Column(x);
        double row = reverse.Value ? Rows - 1 - y : y;
        double place = ((column % 2 == 0 ? row : Rows - 1 - row) + column * Rows) / (Columns * Rows), front = time % 1 * 2;
        if (place >= front)
            return default;
        double light = Math.Pow(place / front, 3);
        return (rainbow.Value ? Paint.Hue(light * 360 - 100 * time) : Pick(colour, 0).With(1)) with { W = (float)light };
    }
    protected override void Step(double seconds) => time += 0.01 * speed.Value * seconds;
}
