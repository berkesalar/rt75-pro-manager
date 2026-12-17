using System.Numerics;

namespace Rt75;

public sealed class BreathingCircle() : FieldEffect("breathing-circle", "Breathing Circle")
{
    readonly ColoursSetting colour = Colours(1, 0xFF00DD);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting speed = Speed(5, 100, 20), thickness = new("thickness", "Thickness", 1, 20, 1, 3);
    double time;
    Rgb any = Paint.RandomColour();

    double Size => 0.35 * (1 + Math.Sin(0.1 * time));

    public override IReadOnlyList<Setting> Settings => [colour, random, speed, thickness];
    protected override Vector4 At(double x, double y, int key)
    {
        double inside = Size - Math.Min(1, Distance(0.5 - x / Right, 0.5 - y / Bottom));
        return inside < 0 || inside > thickness.Value / ((Right + Bottom) / 2) ? default : (random.Value ? any : Pick(colour, 0)).With(1);
    }
    protected override void Step(double seconds)
    {
        bool grows = Math.Cos(0.1 * time) > 0;
        time += speed.Value * seconds;
        if (!grows && Math.Cos(0.1 * time) > 0)
            any = Paint.RandomColour();
    }
}

public sealed class CrossingBeams() : FieldEffect("crossing-beams", "Crossing Beams")
{
    readonly ColoursSetting colours = Colours(2, 0xFF0066, 0x00E9FF);
    readonly SwitchSetting rainbow = RandomColours("Rainbow instead");
    readonly NumberSetting speed = Speed(1, 10, 5), across = new("h-speed", "Left-right speed", 1, 100, 1, 30), down = new("v-speed", "Up-down speed", 1, 100, 1, 20);
    readonly NumberSetting glow = new("glow", "Glow", 1, 100, 1, 20), thickness = new("thickness", "Thickness (keys)", 0, 10, 0.5, 0.5);
    double beamX, beamY, hue;

    public override IReadOnlyList<Setting> Settings => [colours, rainbow, speed, across, down, glow, thickness];
    protected override Vector4 At(double x, double y, int key)
    {
        double Light(double distance, int size) => 1 - Math.Min(1, Math.Pow(distance / size, distance > thickness.Value ? glow.Value / 100 : 1));
        var (a, b) = rainbow.Value ? (Paint.Hue(hue), Paint.Hue(hue + 180)) : (Pick(colours, 0).With(1), Pick(colours, 1).With(1));
        return Paint.Glow(a, Light(Math.Abs((1 + Math.Sin(beamX)) / 2 * Right - x), Columns), b, Light(Math.Abs((1 + Math.Sin(beamY)) / 2 * Bottom - y), Rows));
    }
    protected override void Step(double seconds)
    {
        beamX += 0.01 * speed.Value * across.Value * seconds;
        beamY += 0.01 * speed.Value * down.Value * seconds;
        hue += 60 * seconds;
    }
}

public sealed class CustomGradientWave() : FieldEffect("custom-gradient-wave", "Custom Gradient Wave")
{
    readonly ColoursSetting colours = new("colours", "Colours", 12, ColourSets.Named("Unicorn vomit"));
    readonly NumberSetting speed = Speed(1, 200, 25), spread = Percent("spread", "Spread", 100);
    readonly ChoiceSetting direction = new("direction", "Direction", "Horizontal", "Vertical", "Radial out", "Radial in");
    readonly NumberSetting centreX = Percent("cx", "Radial centre, left to right", 50), centreY = Percent("cy", "Radial centre, top to bottom", 50);
    readonly SwitchSetting reverse = Reverse();
    double progress;

    public override IReadOnlyList<Setting> Settings => [colours, speed, spread, direction, centreX, centreY, reverse];
    protected override Vector4 At(double x, double y, int key)
    {
        double place = direction.Value switch
        {
            0 => x / Columns, 1 => y / Rows, _ => Distance(x - Right * centreX.Value / 100, y - Bottom * centreY.Value / 100) / Columns
        };
        return Paint.Along(colours.Colours, Paint.Mod(place * spread.Value / 100 + progress, 1));
    }
    protected override void Step(double seconds) => progress += (reverse.Value == (direction.Value == 2) ? 0.01 : -0.01) * speed.Value * seconds;
}

public sealed class FractalMotion() : FieldEffect("fractal-motion", "Fractal Motion")
{
    readonly ColoursSetting colour = Colours(1, 0x00FFEA);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting speed = Speed(20, 200, 50), thickness = new("thickness", "Thickness (rows)", 0.5, 10, 0.5, 2);
    readonly NumberSetting amplitude = new("amplitude", "Height", 1, 100, 1, 10), frequency = new("frequency", "Frequency", 1, 100, 1, 20);
    double time, fade;
    Rgb any = Paint.RandomColour(), next = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colour, random, speed, thickness, amplitude, frequency];
    protected override Vector4 At(double x, double y, int key)
    {
        double at = x * frequency.Value * 0.01;
        double wave = Math.Sin(at) + Math.Sin(at * 2.1 - time) * 4.5 + Math.Sin(at * 1.72 - time * 1.121) * 4
            + Math.Sin(at * 2.221 - time * 0.437) * 5 + Math.Sin(at * 2.1122 - time * 1.5) * 1.72;
        double light = 1 - Math.Abs((1 + wave * 0.1 * amplitude.Value * 0.06) / 2 * Bottom - y) / thickness.Value;
        return (random.Value ? Paint.Mix(any, next, fade) : Pick(colour, 0).With(1)) with { W = (float)Math.Clamp(light, 0, 1) };
    }
    protected override void Step(double seconds)
    {
        time += 0.001 * speed.Value * speed.Value * seconds;
        fade += 0.005 * speed.Value * seconds;
        if (fade >= 1)
            (fade, any, next) = (0, next, Paint.RandomColour());
    }
}

public sealed class GradientWave() : FieldEffect("gradient-wave", "Gradient Wave")
{
    readonly ColoursSetting colours = Colours(2, 0x00E9FF, 0xFF00DD);
    readonly SwitchSetting random = RandomColours(), reverse = Reverse();
    readonly NumberSetting speed = Speed(1, 30, 10);
    readonly Rgb any1 = Paint.RandomColour(), any2 = Paint.RandomColour();
    double progress;

    public override IReadOnlyList<Setting> Settings => [colours, random, speed, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key)
    {
        double part = 1 - Math.Abs(1 - Paint.Mod(progress + x, 2 * Columns) / Columns);
        return random.Value ? Paint.Mix(any1, any2, part) : Paint.Mix(Pick(colours, 0), Pick(colours, 1), part);
    }
    protected override void Step(double seconds) => progress += speed.Value * seconds;
}

public sealed class MovingPanes() : FieldEffect("moving-panes", "Moving Panes")
{
    readonly ColoursSetting colours = Colours(2, 0xFF0066, 0x6E06FF);
    readonly NumberSetting speed = Speed(1, 100, 50), divisions = new("divisions", "Divisions", 2, 16, 1, 4);
    readonly SwitchSetting reverse = Reverse();
    double time;

    public override IReadOnlyList<Setting> Settings => [colours, speed, divisions, reverse];
    protected override Vector4 At(double x, double y, int key)
    {
        int odd = (int)((x + 0.5) / (Columns / divisions.Value)) % 2;
        double wave = (1 + Math.Sin(y / (Rows * 0.25) + (odd == 1 ? 1 : -1) * time + Math.PI / 4)) / 2;
        return Paint.Mix(Pick(colours, odd), Pick(colours, 1 - odd), wave);
    }
    protected override void Step(double seconds) => time += (reverse.Value ? 0.1 : -0.1) * speed.Value * seconds;
}

public sealed class RandomSpin() : FieldEffect("random-spin", "Random Spin")
{
    readonly ColoursSetting colours = Colours(2, 0x6E06FF, 0x00FFEA);
    readonly NumberSetting speed = Speed(1, 100, 50);
    double place, pace, left;
    bool rests = true;

    public override IReadOnlyList<Setting> Settings => [colours, speed];
    protected override Vector4 At(double x, double y, int key)
    {
        // Two bands of the second colour, a tenth of the keyboard wide on either side.
        double part = Paint.Mod(x / Columns + place, 0.5);
        return Paint.Mix(Pick(colours, 1), Pick(colours, 0), Math.Abs(part - 0.25) / 0.1);
    }
    protected override void Step(double seconds)
    {
        double step = 0.01 * speed.Value * seconds;
        if (!rests)
            place += pace * step;
        left -= step;
        if (left > 0)
            return;
        rests = !rests;
        left = Between(1, rests ? 1.5 : 3.5);
        pace = Between(1, 5) * (Random.Shared.Next(2) * 2 - 1);
    }
}

public sealed class RotatingBeam() : FieldEffect("rotating-beam", "Rotating Beam")
{
    readonly ColoursSetting colours = new("colours", "Colours (beam, background)", 2, new Rgb(0x00, 0xFF, 0xEA), new Rgb(0x6E, 0x06, 0xFF));
    readonly SwitchSetting rainbow = RandomColours("Rainbow instead");
    readonly ChoiceSetting mode = new("mode", "Movement", "Clockwise", "Counter clockwise", "Pendulum", "Wipers", "Swing horizontally", "Swing vertically");
    readonly NumberSetting speed = Speed(1, 100, 30), glow = new("glow", "Glow", 1, 50, 1, 20), thickness = new("thickness", "Thickness (keys)", 0, 10, 0.5, 1);
    double progress, hue;

    public override IReadOnlyList<Setting> Settings => [colours, rainbow, mode, speed, glow, thickness];
    protected override Vector4 At(double x, double y, int key)
    {
        double swing = (1 + Math.Cos(progress)) / 2, turn = (1 + Math.Sin(progress)) / 2;
        var (x1, y1, x2, y2) = mode.Value switch
        {
            0 => (swing, turn, 1 - swing, 1 - turn), 1 => (swing, 1 - turn, 1 - swing, turn), 2 => (0.5, 0, swing, 1),
            3 => (swing, 0, 0.5, 1), 4 => (0, swing, 1, 1 - swing), _ => (swing, 0, 1 - swing, 1.0)
        };
        double dx = (x2 - x1) * Right, dy = (y2 - y1) * Bottom;
        double off = Math.Abs(dx * (y1 * Bottom - y) - (x1 * Right - x) * dy) / Distance(dx, dy), part = Math.Min(1, off / ((Right + Bottom) / 2));
        var (beam, behind) = rainbow.Value ? (Paint.Hue(hue), Paint.Hue(hue + 180)) : (Pick(colours, 0).With(1), Pick(colours, 1).With(1));
        // The beam's light drops with the distance while the background's grows.
        double light = (1 - Math.Pow(part, off < thickness.Value ? 1 : glow.Value / 100)) * (1 - part), w = light + part;
        return w <= 0 ? default : ((beam * (float)light + behind * (float)part) / (float)w) with { W = (float)w };
    }
    protected override void Step(double seconds)
    {
        progress += 0.1 * speed.Value * seconds;
        hue += 60 * seconds;
    }
}

public sealed class Sunrise() : FieldEffect("sunrise", "Sunrise")
{
    readonly ColoursSetting colours = new("colours", "Colours (middle to rim)", 3, new Rgb(0xFF, 0xFF, 0xFF), new Rgb(0xFF, 0xFF, 0x00), new Rgb(0xFF, 0x00, 0x00));
    readonly NumberSetting speed = Speed(1, 20, 10), radius = Percent("radius", "Size", 50, 1), growth = new("grow-speed", "Growing curve", 1, 50, 1, 10);
    readonly NumberSetting intensity = new("max-intensity", "Most intensity (%)", 1, 99, 1, 80), brightening = new("intensity-speed", "Intensity curve", 1, 100, 1, 10);
    readonly SwitchSetting motion = new("motion", "Rise from below"), once = new("run-once", "Rise once and stay");
    double time;
    bool wasOnce;

    public override IReadOnlyList<Setting> Settings => [colours, speed, radius, growth, intensity, brightening, motion, once];
    protected override Vector4 At(double x, double y, int key)
    {
        double up = once.Value ? Math.Min(1, time) : (1 - Math.Cos(time)) / 2, size = radius.Value / 100 * Columns * Math.Pow(up, 0.1 * growth.Value);
        double lift = motion.Value && !once.Value ? Bottom / 2 * (2 * up - 1) : 0;
        double part = Distance(x - Right / 2, y + lift - Bottom / 2) / Math.Max(size, 0.001);
        double first = Math.Min(intensity.Value / 100, Math.Pow(up, 0.1 * brightening.Value)), second = (1 + first) / 2;
        var (middle, ring, rim) = (Pick(colours, 0), Pick(colours, 1), Pick(colours, 2));
        return part < first ? Paint.Mix(middle, ring, part / first)
            : part < second ? Paint.Mix(ring, rim, (part - first) / (second - first)) : rim.With(1 - (part - second) / (1 - second));
    }
    protected override void Step(double seconds)
    {
        if (once.Value != wasOnce)
            (time, wasOnce) = (0, once.Value);
        time += 0.1 * speed.Value * seconds;
    }
}

public sealed class SwirlCircles() : FieldEffect("swirl-circles", "Swirl Circles")
{
    readonly ColoursSetting colours = Colours(2, 0xFF0066, 0x00E9FF);
    readonly SwitchSetting rainbow = RandomColours("Rainbow instead"), reverse = Reverse();
    readonly NumberSetting speed = Speed(1, 100, 30), glow = new("glow", "Glow", 1, 100, 1, 30), radius = new("radius", "Size (keys)", 0, 10, 0.5, 1);
    double progress, hue;

    public override IReadOnlyList<Setting> Settings => [colours, rainbow, speed, glow, radius, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key)
    {
        double cx = Right / 2 * Math.Cos(progress), cy = Bottom / 2 * Math.Sin(progress), dx = x - Right / 2, dy = y - Bottom / 2;
        double Light(double distance) => distance < radius.Value ? 1 : 1 - Math.Pow(distance / (Columns + Rows), glow.Value / 100);
        var (a, b) = rainbow.Value ? (Paint.Hue(hue), Paint.Hue(hue + 180)) : (Pick(colours, 0).With(1), Pick(colours, 1).With(1));
        return Paint.Glow(a, Light(Distance(dx - cx, dy - cy)), b, Light(Distance(dx + cx, dy + cy)));
    }
    protected override void Step(double seconds)
    {
        progress += 0.1 * speed.Value * seconds;
        hue += 60 * seconds;
    }
}

public sealed class Wavy() : FieldEffect("wavy", "Wavy")
{
    readonly ColoursSetting colours = Colours(2, 0xFF00DD, 0x00E9FF);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting waves = new("frequency", "Waves", 1, 20, 1, 2), travel = new("wave-speed", "Travelling speed", 0, 100, 1, 25), swing = new("oscillation-speed", "Swinging speed", 1, 100, 1, 40);
    double moved, swung = 0.5;
    Rgb any = Paint.RandomColour();

    public override IReadOnlyList<Setting> Settings => [colours, random, waves, travel, swing];
    protected override Vector4 At(double x, double y, int key)
    {
        double height = 1 - Math.Abs(1 - swung) * 2;        // swings evenly between -1 and 1
        double part = 0.5 + height * Math.Sin(Math.Tau * waves.Value * (x / Columns + moved)) / 2;
        return random.Value ? Paint.Mix(any, new((byte)~any.R, (byte)~any.G, (byte)~any.B), part) : Paint.Mix(Pick(colours, 0), Pick(colours, 1), part);
    }
    protected override void Step(double seconds)
    {
        bool up = swung is > 0.5 and < 1.5;
        moved = (moved + 0.01 * travel.Value * seconds) % 1;
        swung = (swung + 0.02 * swing.Value * seconds) % 2;
        if (up != swung is > 0.5 and < 1.5)
            any = Paint.RandomColour();
    }
}
