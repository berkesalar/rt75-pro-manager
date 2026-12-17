using System.Numerics;

namespace Rt75;

public sealed class BouncingBall() : FieldEffect("bouncing-ball", "Bouncing Ball")
{
    readonly NumberSetting radius = new("radius", "Ball size (keys)", 1, 15, 0.5, 3), gravity = new("gravity", "Gravity", 1, 100, 1, 15), drop = Percent("drop-height", "Bounce height", 90, 10);
    readonly NumberSetting sideways = new("horizontal-velocity", "Sideways speed (keys per second)", 0, 100, 1, 6), colourSpeed = new("spectrum-velocity", "Colour speed", 0, 100, 1, 30);
    double ballX = Between(0, Right), ballY, fall, hue = Between(0, 360);
    int heading = Random.Shared.Next(2) * 2 - 1;

    public override IReadOnlyList<Setting> Settings => [radius, gravity, drop, sideways, colourSpeed];
    protected override Vector4 At(double x, double y, int key) =>
        Paint.Hue(hue) with { W = (float)Math.Clamp(1 - Distance(x - ballX, y - ballY) / radius.Value, 0, 1) };

    protected override void Step(double seconds)
    {
        hue += colourSpeed.Value * seconds;
        ballX += heading * sideways.Value * seconds;
        if (ballX is < 0 or > Right)
            heading = ballX < 0 ? 1 : -1;
        ballX = Math.Clamp(ballX, 0, Right);

        double pull = gravity.Value <= 10 ? gravity.Value : 10 + Math.Pow(1.07, gravity.Value);
        fall += pull * seconds;
        ballY += fall * seconds;
        if (ballY < Bottom)
            return;
        ballY = Bottom;
        fall = -Math.Sqrt(2 * pull * Bottom * drop.Value / 100);    // always the speed that reaches the full height again
    }
}

public sealed class Bubbles() : FieldEffect("bubbles", "Bubbles")
{
    sealed class Bubble { public double X, Y, Radius, Pace; public Rgb Colour; }

    readonly ColoursSetting colours = Colours(12, 0xFF07D6, 0xFF0066, 0x00FFEA, 0x6E06FF, 0x00E9FF);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting speed = Speed(1, 100, 8), most = new("max-bubbles", "Most bubbles at once", 1, 20, 1, 10), rarity = new("rarity", "Rarity", 1, 1000, 1, 60);
    readonly NumberSetting expansion = new("max-expansion", "Size (keys)", 1, 50, 1, 18), thickness = new("thickness", "Thickness", 1, 50, 1, 5);
    readonly List<Bubble> bubbles = [];

    public override IReadOnlyList<Setting> Settings => [colours, random, speed, most, rarity, expansion, thickness];
    protected override Vector4 At(double x, double y, int key)
    {
        var brightest = default(Vector4);
        foreach (var b in bubbles)
        {
            double shallow = Math.Abs(Distance(Columns * b.X - x, Rows * b.Y - y) - b.Radius) / (0.1 * thickness.Value);
            double value = shallow <= 1 ? 1 : 1 / (shallow * shallow);
            if (value > brightest.W)
                brightest = b.Colour.With(value);
        }
        return brightest;
    }
    protected override void Step(double seconds)
    {
        foreach (var b in bubbles)
            b.Radius += 0.2 * speed.Value * b.Pace * seconds;
        bubbles.RemoveAll(b => b.Radius > expansion.Value);
        if (bubbles.Count < most.Value && Chance(1 / rarity.Value, seconds))
            bubbles.Add(new() { X = Between(0, 1), Y = Between(0, 1), Pace = Between(1, 11), Colour = PickAny(colours, random) });
    }
}

public sealed class Mosaic() : FieldEffect("mosaic", "Mosaic")
{
    readonly ColoursSetting colours = Colours(12, 0xFF07D6, 0xFF0066, 0x00FFEA, 0xFF00DD, 0x00E9FF);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting speed = Speed(1, 200, 10), rarity = new("rarity", "Rarity", 10, 2000, 10, 100);
    readonly (double Light, double Pace, Rgb Colour)[] tiles = new (double, double, Rgb)[Keys.All.Length];

    public override IReadOnlyList<Setting> Settings => [colours, random, speed, rarity];
    protected override Vector4 At(double x, double y, int key) => tiles[key].Colour.With(tiles[key].Light);
    protected override void Step(double seconds)
    {
        foreach (ref var tile in tiles.AsSpan())
            if (tile.Light > 0)
                tile.Light -= 0.03 * speed.Value * tile.Pace * seconds;
            else if (Chance(1 / rarity.Value, seconds))
                tile = (1, Between(1, 2), PickAny(colours, random));
    }
}

public sealed class MotionPoints() : FieldEffect("motion-points", "Motion Points")
{
    sealed class Point { public double X = -1, Y, Pace; public int Way; public Rgb Colour; }

    readonly ColoursSetting colours = Colours(12, 0xFF00DD, 0x00E9FF);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting speed = Speed(1, 200, 60), count = new("count", "Number of points", 1, 100, 1, 20);
    readonly List<Point> points = [];

    public override IReadOnlyList<Setting> Settings => [colours, random, speed, count];
    protected override Vector4 At(double x, double y, int key)
    {
        var nearest = default(Vector4);
        foreach (var p in points)
        {
            double near = 1 - Distance(p.X * Right - x, p.Y * Bottom - y);
            if (near > nearest.W)
                nearest = p.Colour.With(near);
        }
        return nearest;
    }
    protected override void Step(double seconds)
    {
        while (points.Count > count.Value)
            points.RemoveAt(points.Count - 1);
        while (points.Count < count.Value)
            points.Add(new());
        foreach (var p in points)
        {
            double by = 0.006 * speed.Value * p.Pace * seconds;
            (p.X, p.Y) = p.Way switch { 0 => (p.X - by, p.Y), 1 => (p.X + by, p.Y), 2 => (p.X, p.Y - by), _ => (p.X, p.Y + by) };
            if (p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1)
                continue;
            (p.Way, p.Pace, p.Colour) = (Random.Shared.Next(4), Between(1, 2), PickAny(colours, random));
            double any = Between(0, 1);
            (p.X, p.Y) = p.Way switch { 0 => (1, any), 1 => (0, any), 2 => (any, 1), _ => (any, 0.0) };
        }
    }
}

public sealed class StarryNight() : FieldEffect("starry-night", "Starry Night")
{
    sealed class Star { public double Time, Wait, In, On, Out; public Rgb Colour; }

    readonly ColoursSetting colours = Colours(12, 0xFFFFFF, 0x9FC8FF, 0xFFE0A0);
    readonly SwitchSetting random = RandomColours();
    readonly NumberSetting density = Percent("density", "Keys with a star", 30, 5);
    readonly NumberSetting fadeIn = new("fade-in", "Fade in (seconds, about)", 0.1, 10, 0.1, 2), on = new("on", "Shine (seconds, about)", 0.1, 10, 0.1, 2), fadeOut = new("fade-out", "Fade out (seconds, about)", 0.1, 10, 0.1, 2);
    readonly Star?[] sky = new Star?[Keys.All.Length];

    public override IReadOnlyList<Setting> Settings => [colours, random, density, fadeIn, on, fadeOut];
    protected override Vector4 At(double x, double y, int key)
    {
        if (sky[key] is not { } s)
            return default;
        double t = s.Time - s.Wait;
        return s.Colour.With(t < s.In ? t / s.In : 1 - (t - s.In - s.On) / s.Out);
    }
    protected override void Step(double seconds)
    {
        for (int i = 0; i < sky.Length; i++)
            if (sky[i] is { } s && (s.Time += seconds) > s.Wait + s.In + s.On + s.Out)
                sky[i] = null;
        int[] free = [.. Enumerable.Range(0, sky.Length).Where(i => sky[i] is null)];
        int missing = (int)Math.Ceiling(sky.Length * density.Value / 100) - (sky.Length - free.Length);
        Random.Shared.Shuffle(free);
        double About(NumberSetting time) => time.Value * Between(0.5, 1.5);
        foreach (int i in free.Take(Math.Max(missing, 0)))
            sky[i] = new() { Wait = Between(0, 1), In = About(fadeIn), On = About(on), Out = About(fadeOut), Colour = PickAny(colours, random) };
    }
}
