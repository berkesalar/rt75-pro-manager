using System.Globalization;
using System.Numerics;

namespace Rt75;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb Parse(string text) => TryParse(text, out var c) ? c : throw new FormatException($"Not a colour: {text}");

    public static bool TryParse(string? text, out Rgb colour)
    {
        colour = default;
        text = text?.Trim().TrimStart('#');
        if (text is not { Length: 6 } || !int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int v))
            return false;
        colour = new((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static Rgb Hex(int colour) => new((byte)(colour >> 16), (byte)(colour >> 8), (byte)colour);

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>0-1 per channel with opacity in W.</summary>
    public Vector4 With(double opacity) => new(R / 255f, G / 255f, B / 255f, (float)Math.Clamp(opacity, 0, 1));

    public static Rgb From(Vector4 c) => new(ToByte(c.X), ToByte(c.Y), ToByte(c.Z));

    static byte ToByte(float v) => (byte)Math.Clamp(MathF.Round(v * 255), 0, 255);
}

/// <summary>The keyboard takes colours as 8-bit hue, saturation and value and converts them back itself.</summary>
public static class KeyboardColour
{
    static readonly Dictionary<Rgb, (byte H, byte S, byte V)> Cache = [];

    /// <summary>Exactly what the firmware does (set_slot in the first custom firmware).</summary>
    public static Rgb ToRgb(uint h, uint s, uint v)
    {
        uint pos = h * 6, f = pos & 0xFF;
        uint p = (v * (256 - s)) >> 8, q = (v * (65536 - s * f)) >> 16, t = (v * (65536 - s * (256 - f))) >> 16;
        if (s == 0)
            p = q = t = v;
        var (r, g, b) = (pos >> 8) switch
        {
            0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q)
        };
        return new((byte)r, (byte)g, (byte)b);
    }

    /// <summary>The closest colour the firmware can produce. For use by one thread.</summary>
    public static (byte H, byte S, byte V) FromRgb(Rgb c)
    {
        if (Cache.TryGetValue(c, out var known))
            return known;
        int max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B)), range = max - min;
        (byte, byte, byte) best = (0, 0, (byte)max);
        if (range > 0)
        {
            double hue = max == c.R ? (c.G - c.B) / (double)range : max == c.G ? 2 + (c.B - c.R) / (double)range : 4 + (c.R - c.G) / (double)range;
            int h0 = (int)Math.Round(hue * 256 / 6), s0 = (int)Math.Round(range * 256.0 / max), least = int.MaxValue;
            for (int dh = -1; dh <= 1; dh++)
                for (int s = Math.Max(1, s0 - 2); s <= Math.Min(255, s0 + 2); s++)
                {
                    int h = (h0 + dh) & 0xFF;
                    var got = ToRgb((uint)h, (uint)s, (uint)max);
                    int dr = got.R - c.R, dg = got.G - c.G, db = got.B - c.B, error = dr * dr + dg * dg + db * db;
                    if (error < least)
                        (least, best) = (error, ((byte)h, (byte)s, (byte)max));
                }
        }
        if (Cache.Count > 50_000)
            Cache.Clear();
        return Cache[c] = best;
    }
}
