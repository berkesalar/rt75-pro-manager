using System.Numerics;

namespace Rt75;

// The effects in this folder are ported from OpenRGB's Effects plugin 1.1 (GPL-2.0-or-later). Where the plugin draws black,
// they are transparent, so that lower layers show. Speeds no longer depend on how many pictures are drawn per second.

/// <summary>Colour and number helpers shared by the effects. Colours are 0-1 with opacity in W.</summary>
static class Paint
{
    /// <summary>Remainder that is never negative.</summary>
    public static double Mod(double a, double b) => a - Math.Floor(a / b) * b;

    public static double Part(double from, double to, double part) => from + (to - from) * part;

    public static double Rad(double degrees) => degrees * Math.PI / 180;

    public static Vector4 Hue(double degrees, double saturation = 1, double value = 1)
    {
        float Channel(double shift)
        {
            double k = Mod(shift + degrees / 60, 6);
            return (float)(value - value * saturation * Math.Clamp(Math.Min(k, 4 - k), 0, 1));
        }
        return new(Channel(5), Channel(3), Channel(1), 1);
    }

    public static (double Hue, double Saturation, double Value) ToHsv(Rgb c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), range = max - Math.Min(c.R, Math.Min(c.G, c.B));
        if (range == 0)
            return (0, 0, max / 255);
        double sixth = max == c.R ? (c.G - c.B) / range : max == c.G ? 2 + (c.B - c.R) / range : 4 + (c.R - c.G) / range;
        return (Mod(sixth * 60, 360), range / max, max / 255);
    }

    public static Rgb RandomColour() => Rgb.From(Hue(Random.Shared.Next(360)));

    public static Vector4 Mix(Rgb from, Rgb to, double part) => Vector4.Lerp(from.With(1), to.With(1), (float)Math.Clamp(part, 0, 1));

    /// <summary>Evenly spaced colours blending into each other; part runs from 0 to 1.</summary>
    public static Vector4 Along(IReadOnlyList<Rgb> colours, double part)
    {
        double at = Math.Clamp(part, 0, 1) * (colours.Count - 1);
        int i = Math.Min((int)at, colours.Count - 2);
        return i < 0 ? colours[0].With(1) : Mix(colours[i], colours[i + 1], at - i);
    }

    /// <summary>Two lights that brighten each other. Where both are dark the result is transparent.</summary>
    public static Vector4 Glow(Vector4 a, double strengthA, Vector4 b, double strengthB)
    {
        a *= (float)Math.Clamp(strengthA, 0, 1);
        b *= (float)Math.Clamp(strengthB, 0, 1);
        var both = a + b - a * b;
        float w = both.W;
        if (w <= 0)
            return default;
        both = Vector4.Min(both / w, Vector4.One);
        both.W = w;
        return both;
    }
}

/// <summary>Colour sets of the plugin, offered wherever an effect takes several colours.</summary>
public static class ColourSets
{
    public static readonly IReadOnlyList<(string Name, Rgb[] Colours)> All =
    [
        Set("Borealis", 0x14E81E, 0x00EA8D, 0x017ED5, 0xB53DFF, 0x8D00C4, 0x14E81E),
        Set("Chemicals", 0x9346FF, 0x8868B5, 0x7AFC94, 0x29FF48, 0x4BFF00),
        Set("Lava", 0xFF5500, 0xFFC800, 0xC80000),
        Set("Light blue and purple", 0x03FFFA, 0x55007F, 0x55007F, 0x03FFFA),
        Set("Ocean", 0x00007F, 0x0000FF, 0x00FFFF, 0x00AAFF, 0x00007F),
        Set("Pink and blue", 0xFE00C5, 0x00C5FF, 0x00C5FF, 0xFE00C5),
        Set("Pink and gold", 0xFEE000, 0xFE00FE, 0xFE00FE, 0xFEE000),
        Set("Police beacon", 0xFF0000, 0x0000FF, 0x0000FF, 0xFF0000, 0xFF0000),
        Set("Pulse", 0xFF5500, 0x000000, 0x000000, 0x000000, 0xFF5500),
        Set("Purple and orange", 0xFF2100, 0xAA00FF, 0xAA00FF, 0xFF2100, 0xFF2100, 0xFF2100),
        Set("Seabed", 0x00FF00, 0x0032FF, 0x0032FF, 0x00FF00, 0x00FF00),
        Set("Sunset", 0xFF2100, 0xAB006D, 0xC01C52, 0xD53737, 0xEA531B, 0xFF6E00, 0xFF0000, 0xFF2100),
        Set("Unicorn vomit", 0xFF0000, 0xFF00E6, 0x0000FF, 0x00B3FF, 0x00FF51, 0xEAFF00, 0xFFB300, 0xFF0000),
        Set("Vaporwave", 0xFF71CE, 0xB967FF, 0x01CDFE, 0x05FFA1, 0xFFFB96, 0xFF71CE)
    ];

    static (string, Rgb[]) Set(string name, params int[] colours) => (name, [.. colours.Select(Rgb.Hex)]);

    internal static Rgb[] Named(string name) => All.First(s => s.Name == name).Colours;
}

/// <summary>An effect that gives every place on the keyboard a colour and then moves on a little.</summary>
public abstract class FieldEffect(string id, string name) : Effect
{
    /// <summary>The places run from 0 to these, in key widths and rows.</summary>
    protected const double Right = 15, Bottom = 5;
    protected const int Columns = 16, Rows = 6;

    public sealed override string Id => id;
    public sealed override string Name => name;

    /// <summary>Mirrors the picture left to right.</summary>
    protected virtual bool Mirrored => false;
    protected abstract Vector4 At(double x, double y, int key);
    protected virtual void Step(double seconds) { }

    public sealed override void Render(double seconds, Span<Vector4> picture)
    {
        for (int i = 0; i < picture.Length; i++)
        {
            double x = Keys.All[i].CentreX - 0.5;
            picture[i] = At(Mirrored ? Right - x : x, Keys.All[i].Row, i);
        }
        Step(seconds);
    }

    protected static int Column(double x) => (int)Math.Floor(x + 0.5);

    protected static double Distance(double x, double y) => Math.Sqrt(x * x + y * y);

    /// <summary>For something the plugin does with this chance in each of its 60 steps per second.</summary>
    protected static bool Chance(double perStep, double seconds) => Random.Shared.NextDouble() < 1 - Math.Pow(1 - Math.Clamp(perStep, 0, 1), seconds * 60);

    protected static double Between(double min, double max) => Paint.Part(min, max, Random.Shared.NextDouble());

    protected static NumberSetting Speed(double min, double max, double value) => new("speed", "Speed", min, max, 1, value);
    protected static NumberSetting Percent(string id, string label, double value, double min = 0) => new(id, label + " (%)", min, 100, 1, value);
    protected static SwitchSetting Reverse() => new("reverse", "Other direction");
    protected static SwitchSetting RandomColours(string label = "Random colours") => new("random", label);
    protected static ColoursSetting Colours(int most, params int[] colours) =>
        new("colours", most == 1 ? "Colour" : "Colours", most, [.. colours.Select(Rgb.Hex)]);
    protected static Rgb Pick(ColoursSetting from, int i) => from.Colours[i % from.Colours.Count];
    protected static Rgb PickAny(ColoursSetting from, SwitchSetting random) =>
        random.Value ? Paint.RandomColour() : from.Colours[Random.Shared.Next(from.Colours.Count)];
}

/// <summary>Simplex noise in three dimensions, after Ken Perlin and Stefan Gustavson. Values run from -1 to 1.</summary>
static class Noise
{
    static readonly byte[] Order = MakeOrder();
    static readonly sbyte[] Gx = [1, -1, 1, -1, 1, -1, 1, -1, 0, 0, 0, 0], Gy = [1, 1, -1, -1, 0, 0, 0, 0, 1, -1, 1, -1], Gz = [0, 0, 0, 0, 1, 1, -1, -1, 1, 1, -1, -1];

    static byte[] MakeOrder()
    {
        byte[] once = [.. Enumerable.Range(0, 256).Select(i => (byte)i)];
        new Random(75).Shuffle(once);
        return [.. once, .. once];
    }

    static double Corner(double x, double y, double z, int i, int j, int k)
    {
        double t = 0.6 - x * x - y * y - z * z;
        if (t <= 0)
            return 0;
        int g = Order[(i & 255) + Order[(j & 255) + Order[k & 255]]] % 12;
        return t * t * t * t * (Gx[g] * x + Gy[g] * y + Gz[g] * z);
    }

    public static double At(double x, double y, double z)
    {
        double s = (x + y + z) / 3;
        int i = (int)Math.Floor(x + s), j = (int)Math.Floor(y + s), k = (int)Math.Floor(z + s);
        double t = (i + j + k) / 6.0, x0 = x - i + t, y0 = y - j + t, z0 = z - k + t;
        // Ranking the three offsets says which of six small pyramids the point is in.
        int rx = (x0 >= y0 ? 1 : 0) + (x0 >= z0 ? 1 : 0), ry = (y0 > x0 ? 1 : 0) + (y0 >= z0 ? 1 : 0), rz = 3 - rx - ry;
        int i1 = rx / 2, j1 = ry / 2, k1 = rz / 2, i2 = Math.Min(rx, 1), j2 = Math.Min(ry, 1), k2 = Math.Min(rz, 1);
        return 32 * (Corner(x0, y0, z0, i, j, k)
            + Corner(x0 - i1 + 1 / 6.0, y0 - j1 + 1 / 6.0, z0 - k1 + 1 / 6.0, i + i1, j + j1, k + k1)
            + Corner(x0 - i2 + 1 / 3.0, y0 - j2 + 1 / 3.0, z0 - k2 + 1 / 3.0, i + i2, j + j2, k + k2)
            + Corner(x0 - 0.5, y0 - 0.5, z0 - 0.5, i + 1, j + 1, k + 1));
    }

    /// <summary>Several finer and finer layers of noise, averaged.</summary>
    public static double Fractal(int layers, double frequency, double finer, double weaker, double x, double y, double z)
    {
        double sum = 0, total = 0, weight = 1;
        for (int n = 0; n < layers; n++, frequency *= finer, weight *= weaker)
        {
            sum += weight * At(x * frequency, y * frequency, z * frequency);
            total += weight;
        }
        return sum / total;
    }
}
