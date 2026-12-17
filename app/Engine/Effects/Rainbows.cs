using System.Numerics;

namespace Rt75;

public sealed class Bloom() : FieldEffect("bloom", "Bloom")
{
    readonly NumberSetting speed = Speed(10, 200, 100), saturation = Percent("saturation", "Colour strength", 100);
    readonly (double Start, double Pace)[] flowers = [.. Keys.All.Select(_ => (Between(0, 360), Between(1, 2)))];
    double turned;

    public override IReadOnlyList<Setting> Settings => [speed, saturation];
    protected override Vector4 At(double x, double y, int key) =>
        Paint.Hue(flowers[key].Start + turned * flowers[key].Pace, saturation.Value / 100);
    protected override void Step(double seconds) => turned += speed.Value * seconds;
}

public sealed class ColorWheel() : FieldEffect("color-wheel", "Color Wheel")
{
    readonly NumberSetting speed = Speed(10, 200, 100), centreX = Percent("cx", "Centre, left to right", 50), centreY = Percent("cy", "Centre, top to bottom", 50);
    readonly ChoiceSetting direction = new("direction", "Direction", "Clockwise", "Counter-clockwise");
    double turned;

    public override IReadOnlyList<Setting> Settings => [speed, direction, centreX, centreY];
    protected override Vector4 At(double x, double y, int key)
    {
        double angle = Math.Atan2(x - Right * centreX.Value / 100, y - Bottom * centreY.Value / 100) * 180 / Math.PI;
        return Paint.Hue(turned + 180 + (direction.Value == 0 ? angle : -angle));
    }
    protected override void Step(double seconds) => turned += speed.Value * seconds;
}

public sealed class RotatingRainbow() : FieldEffect("rotating-rainbow", "Rotating Rainbow")
{
    readonly NumberSetting speed = Speed(1, 100, 20), colourSpeed = new("colour-speed", "Colour speed", 1, 100, 1, 30);
    readonly SwitchSetting reverse = Reverse();
    double time, hue;

    public override IReadOnlyList<Setting> Settings => [speed, colourSpeed, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key) =>
        Paint.Hue(hue + 360 * ((y - Bottom / 2) * 2 * Math.Cos(time) + (x - Right / 2) * 2 * Math.Sin(time)) / 128);
    protected override void Step(double seconds)
    {
        double step = 0.1 * speed.Value * seconds;
        time += step;
        hue += step * colourSpeed.Value;
    }
}

public sealed class DoubleRotatingRainbow() : FieldEffect("double-rotating-rainbow", "Double Rotating Rainbow")
{
    readonly NumberSetting speed = Speed(1, 100, 50), colourSpeed = new("colour-speed", "Colour speed", 1, 100, 1, 20), frequency = new("frequency", "Frequency", 1, 20, 1, 5);
    readonly SwitchSetting reverse = Reverse();
    double time, hue;

    public override IReadOnlyList<Setting> Settings => [speed, colourSpeed, frequency, reverse];
    protected override Vector4 At(double x, double y, int key)
    {
        double sine = reverse.Value ? -Math.Sin(time) : Math.Sin(time);
        return Paint.Hue(hue + 360 * frequency.Value * ((y - Bottom / 2) * Math.Cos(time) + (56 - Math.Abs(x - Right / 2)) * sine) / 128);
    }
    protected override void Step(double seconds)
    {
        double step = 0.01 * speed.Value * seconds;
        time += step;
        hue += step * colourSpeed.Value;
    }
}

public sealed class RadialRainbow() : FieldEffect("radial-rainbow", "Radial Rainbow")
{
    readonly NumberSetting speed = Speed(1, 200, 100), frequency = new("frequency", "Frequency", 1, 100, 1, 50);
    readonly NumberSetting centreX = Percent("cx", "Centre, left to right", 50), centreY = Percent("cy", "Centre, top to bottom", 50);
    readonly ChoiceSetting shape = new("shape", "Shape", "Circles", "Squares");
    readonly SwitchSetting reverse = Reverse();
    double turned;

    public override IReadOnlyList<Setting> Settings => [speed, frequency, shape, centreX, centreY, reverse];
    protected override Vector4 At(double x, double y, int key)
    {
        double dx = x - Right * centreX.Value / 100, dy = y - Bottom * centreY.Value / 100;
        return Paint.Hue((shape.Value == 0 ? Distance(dx, dy) : Math.Max(Math.Abs(dx), Math.Abs(dy))) * frequency.Value / 2 + turned);
    }
    protected override void Step(double seconds) => turned += (reverse.Value ? 1 : -1) * speed.Value * seconds;
}

public sealed class RainbowWave() : FieldEffect("rainbow-wave", "Rainbow Wave")
{
    readonly NumberSetting speed = Speed(1, 100, 15), frequency = new("frequency", "Frequency", 1, 50, 1, 10);
    readonly SwitchSetting reverse = Reverse();
    double hue;

    public override IReadOnlyList<Setting> Settings => [speed, frequency, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key) => Paint.Hue(hue + x * frequency.Value);
    protected override void Step(double seconds) => hue += speed.Value * frequency.Value * seconds;
}

public sealed class SpectrumCycling() : FieldEffect("spectrum-cycling", "Spectrum Cycling")
{
    readonly NumberSetting speed = Speed(1, 100, 50), saturation = Percent("saturation", "Colour strength", 100);
    double hue;

    public override IReadOnlyList<Setting> Settings => [speed, saturation];
    protected override Vector4 At(double x, double y, int key) => Paint.Hue(hue, saturation.Value / 100);
    protected override void Step(double seconds) => hue += speed.Value * seconds;
}

public sealed class Spiral() : FieldEffect("spiral", "Spiral")
{
    readonly ColoursSetting colour = Colours(1, 0xB000FF);
    readonly SwitchSetting rainbow = RandomColours("Rainbow instead"), reverse = Reverse();
    readonly NumberSetting speed = Speed(1, 500, 200), shape = new("shape", "Spiral shape", 1, 100, 1, 10);
    double turned;

    public override IReadOnlyList<Setting> Settings => [colour, rainbow, speed, shape, reverse];
    protected override bool Mirrored => reverse.Value;
    protected override Vector4 At(double x, double y, int key)
    {
        double dx = x - Right / 2, dy = y - Bottom / 2;
        double angle = turned + Math.Atan2(dx, dy) * 180 / Math.PI - shape.Value * Distance(dx, dy);
        return rainbow.Value ? Paint.Hue(angle) : Pick(colour, 0).With(1 - Paint.Mod(angle, 360) / 360);
    }
    protected override void Step(double seconds) => turned += speed.Value * seconds;
}

public sealed class Hypnotoad() : FieldEffect("hypnotoad", "Hypnotoad")
{
    readonly ChoiceSetting source = new("colour-mode", "Colour source", "Rainbow", "My colours");
    readonly ColoursSetting colours = new("colours", "My colours", 12, ColourSets.Named("Vaporwave"));
    readonly NumberSetting speed = Speed(1, 100, 50), spacing = new("spacing", "Ring spacing", 1, 10, 1, 1), thickness = new("thickness", "Ring thickness", 1, 10, 1, 7);
    readonly NumberSetting turning = new("colour-speed", "Colour speed", 0, 100, 1, 40);
    readonly ChoiceSetting rings = new("ring-direction", "Rings move", "To the inside", "To the outside"), turn = new("colour-direction", "Colours turn", "Clockwise", "Counter-clockwise");
    readonly NumberSetting centreX = Percent("cx", "Centre, left to right", 50), centreY = Percent("cy", "Centre, top to bottom", 50);
    double progress, turned;

    public override IReadOnlyList<Setting> Settings => [source, colours, speed, spacing, thickness, rings, turning, turn, centreX, centreY];
    protected override Vector4 At(double x, double y, int key)
    {
        double dx = x - Right * centreX.Value / 100, dy = y - Bottom * centreY.Value / 100, distance = Distance(dx, dy);
        double wave = Math.Cos((rings.Value == 0 ? 1 : -1) * distance / spacing.Value + progress);
        double angle = Paint.Mod(Math.Atan2(dy, dx) * 180 / Math.PI + distance + turned, 360);
        var colour = source.Value == 0 ? Paint.Hue(angle) : Paint.Along(colours.Colours, angle / 360);
        return colour with { W = (float)Math.Pow((wave + 1) / 2, 11 - thickness.Value) };
    }
    protected override void Step(double seconds)
    {
        double step = 0.1 * speed.Value * seconds;
        progress += step;
        turned += (turn.Value == 0 ? -1 : 1) * 0.01 * turning.Value * turning.Value * step;
    }
}

public sealed class NoiseMap() : FieldEffect("noise-map", "Noise Map")
{
    readonly ChoiceSetting source = new("colour-mode", "Colour source", "Rainbow", "Inverse rainbow", "My colours") { Value = 2 };
    readonly ColoursSetting colours = new("colours", "My colours", 12, ColourSets.Named("Lava"));
    readonly NumberSetting speed = Speed(1, 100, 20), frequency = new("frequency", "Fineness", 0.01, 0.5, 0.01, 0.12);
    readonly NumberSetting detail = new("octaves", "Layers of detail", 1, 8, 1, 2), finer = new("lacunarity", "Detail fineness", 0.1, 5, 0.05, 0.75), weight = new("persistence", "Detail strength", 0.05, 2, 0.05, 0.5);
    readonly ChoiceSetting motion = new("motion", "Drifts", "Up", "Down", "Left", "Right");
    readonly NumberSetting drift = new("motion-speed", "Drift speed (keys per second)", 0, 20, 0.5, 0);
    double progress, shiftX, shiftY;

    public override IReadOnlyList<Setting> Settings => [source, colours, speed, frequency, detail, finer, weight, motion, drift];
    protected override Vector4 At(double x, double y, int key)
    {
        double value = (1 + Noise.Fractal((int)detail.Value, frequency.Value, finer.Value, weight.Value, x + shiftX, y + shiftY, progress)) / 2;
        return source.Value switch { 0 => Paint.Hue(360 * value), 1 => Paint.Hue(-360 * value), _ => Paint.Along(colours.Colours, 1 - value) };
    }
    protected override void Step(double seconds)
    {
        progress += 0.1 * speed.Value * seconds;
        double by = drift.Value * seconds;
        (shiftX, shiftY) = motion.Value switch { 0 => (shiftX, shiftY + by), 1 => (shiftX, shiftY - by), 2 => (shiftX + by, shiftY), _ => (shiftX - by, shiftY) };
    }
}
