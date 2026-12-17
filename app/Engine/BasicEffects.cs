using System.Numerics;

namespace Rt75;

public sealed class Solid : Effect
{
    readonly ColoursSetting colour = new("colour", "Colour", 1, new Rgb(0x6E, 0x06, 0xFF));

    public override string Id => "solid";
    public override string Name => "Solid colour";
    public override IReadOnlyList<Setting> Settings => [colour];
    public override void Render(double seconds, Span<Vector4> picture) => picture.Fill(colour.Colours[0].With(1));
}

/// <summary>Every key press starts a ring that spreads and fades. Same shape as in firmware v2 (cover() in firmware/custom.c).</summary>
public sealed class Ripple : Effect
{
    const int MostRings = 64;

    sealed class Ring { public int Key; public double Radius; public Rgb Colour; }

    readonly ColoursSetting colours = new("colours", "Colours (one per press, in turn)", 12, new Rgb(0x08, 0xFF, 0x00));
    readonly NumberSetting speed = new("speed", "Speed (keys per second)", 1, 40, 0.5, 12);
    readonly NumberSetting size = new("size", "Size (how many keys far)", 1, 20, 0.5, 8);
    readonly NumberSetting thickness = new("thickness", "Ring thickness (keys)", 0.5, 5, 0.25, 1.25);
    readonly List<Ring> rings = [];
    int presses;

    public override string Id => "ripple";
    public override string Name => "Ripple";
    public override IReadOnlyList<Setting> Settings => [colours, speed, size, thickness];

    public override void KeyPressed(int key)
    {
        if (rings.Count == MostRings)
            rings.RemoveAt(0);
        rings.Add(new() { Key = key, Colour = colours.Colours[presses++ % colours.Colours.Count] });
    }

    public override void Render(double seconds, Span<Vector4> picture)
    {
        foreach (var ring in rings)
        {
            double fade = 1 - ring.Radius * ring.Radius / (size.Value * size.Value);
            if (fade <= 0)
                continue;
            var from = Keys.All[ring.Key];
            for (int i = 0; i < picture.Length; i++)
            {
                double dx = Keys.All[i].CentreX - from.CentreX, dy = Keys.All[i].Row - from.Row;
                double gap = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - ring.Radius);
                double strength = (1 - gap / thickness.Value) * fade;
                if (strength > picture[i].W)
                    picture[i] = ring.Colour.With(strength);
            }
        }
        foreach (var ring in rings)
            ring.Radius += seconds * speed.Value;
        rings.RemoveAll(r => r.Radius >= size.Value);
    }
}

/// <summary>Drops falling at different paces with a fading trail. Same behaviour as effects/rain-solid.glsl.</summary>
public sealed class Rain : Effect
{
    /// <summary>Very wide keys only catch drops near their middle; otherwise the space bar would be lit most of the time.</summary>
    const double MostReach = 1.25;

    sealed class Drop { public int Column, Colour; public double Pace, Front, Wait; }

    readonly ColoursSetting colours = new("colours", "Colours (picked at random)", 12,
        new Rgb(0xFF, 0x07, 0xD6), new Rgb(0xFF, 0x00, 0x66), new Rgb(0x00, 0xFF, 0xEA), new Rgb(0xFF, 0x00, 0xDD), new Rgb(0x00, 0xE9, 0xFF));
    readonly NumberSetting speed = new("speed", "Speed", 0.5, 20, 0.5, 4);
    readonly NumberSetting drops = new("drops", "Drops", 1, 50, 1, 10);
    readonly NumberSetting size = new("size", "Drop size", 1, 6, 1, 1);
    readonly SwitchSetting randomColours = new("random", "Random colours"), upwards = new("reverse", "Upwards");
    readonly List<Drop> falling = [];
    readonly Random random;

    public Rain() : this(new Random()) { }
    public Rain(Random random) => this.random = random;

    public override string Id => "rain";
    public override string Name => "Rain";
    public override IReadOnlyList<Setting> Settings => [colours, randomColours, speed, drops, size, upwards];

    public override void Render(double seconds, Span<Vector4> picture)
    {
        while (falling.Count > drops.Value)
            falling.RemoveAt(falling.Count - 1);
        while (falling.Count < drops.Value)
            falling.Add(Start(new Drop(), random.NextDouble() * 1.5));

        foreach (var drop in falling)
        {
            double trail = Math.Floor((drop.Pace - 1) * (Math.Floor(size.Value / 2) + 1));
            var colour = randomColours.Value ? Paint.Hue(drop.Colour) : colours.Colours[drop.Colour % colours.Colours.Count].With(1);
            for (int i = 0; i < picture.Length; i++)
            {
                var key = Keys.All[i];
                double reach = Math.Min(key.Width / 2, MostReach) + (size.Value - 1) / 2;
                double aside = drop.Column + size.Value / 2 - key.CentreX;
                if (aside < -reach || aside >= reach)       // one edge counts, so a key between two columns belongs to one
                    continue;
                double visible = Opacity(drop.Front - (upwards.Value ? Keys.Rows - 1 - key.Row : key.Row), trail);
                if (visible > 0)
                    picture[i] = Layer.Over(picture[i], colour with { W = (float)visible });
            }
            if (drop.Wait > 0)
                drop.Wait -= seconds;
            else
                drop.Front += seconds * 0.5 * speed.Value * drop.Pace;
            if (drop.Front - (Keys.Rows - 1) >= size.Value + 1 + trail)
                Start(drop, random.NextDouble() * 0.4);
        }
    }

    Drop Start(Drop drop, double wait)
    {
        drop.Column = random.Next(Keys.Columns);
        drop.Colour = random.Next(colours.Most * 1000);
        drop.Pace = 1 + random.Next(3) + random.NextDouble();
        drop.Front = 0;
        drop.Wait = wait;
        return drop;
    }

    /// <summary>Some rows behind a drop's front: a soft front, the solid drop, a fading trail.</summary>
    double Opacity(double behind, double trail)
    {
        if (behind < 0 || behind >= size.Value + 1 + trail)
            return 0;
        double row = Math.Floor(behind);
        return row < 1 ? behind : row <= size.Value ? 1 : 0.75 / (row - size.Value);
    }
}
