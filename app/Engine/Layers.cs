using System.Numerics;

namespace Rt75;

public enum Blend { Normal, Add, Screen, Multiply, Lighten }

public sealed class Layer(Effect effect)
{
    double opacity = 1;

    public Effect Effect => effect;
    public bool Enabled { get; set; } = true;
    public Blend Blend { get; set; }
    /// <summary>The keys this layer shows on, one entry per key; null means all of them. Replace it, do not change it.</summary>
    public bool[]? Only { get; set; }
    public double Opacity { get => opacity; set => opacity = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : opacity; }

    /// <summary>Normal blending of two colours that may both be partly transparent.</summary>
    public static Vector4 Over(Vector4 below, Vector4 above)
    {
        float w = above.W + below.W * (1 - above.W);
        if (w <= 0)
            return default;
        var c = (above * above.W + below * (below.W * (1 - above.W))) / w;
        c.W = w;
        return c;
    }

    /// <summary>Put a colour on an opaque background.</summary>
    public static Vector4 Mix(Vector4 below, Vector4 above, Blend blend, float opacity)
    {
        var mixed = blend switch
        {
            Blend.Add => Vector4.Min(below + above, Vector4.One),
            Blend.Screen => below + above - below * above,
            Blend.Multiply => below * above,
            Blend.Lighten => Vector4.Max(below, above),
            _ => above
        };
        var result = Vector4.Lerp(below, mixed, above.W * opacity);
        result.W = 1;
        return result;
    }
}

/// <summary>The layers, topmost first. Lock <see cref="Sync"/> while changing them or their settings.</summary>
public sealed class LayerStack
{
    readonly Vector4[] one = new Vector4[Keys.All.Length], all = new Vector4[Keys.All.Length];

    public object Sync { get; } = new();
    public List<Layer> Layers { get; } = [];
    /// <summary>Shown instead of Layers while set. The user's own layers are not touched, so they cannot get lost.</summary>
    public List<Layer>? Instead { get; set; }

    /// <summary>Ripple over rain over a solid colour.</summary>
    public static List<Layer> Default() => [new(new Ripple()), new(new Rain()), new(new Solid())];

    public void KeyPressed(int key)
    {
        lock (Sync)
            foreach (var layer in Instead ?? Layers)
                if (layer.Enabled)
                    layer.Effect.KeyPressed(key);
    }

    public void Render(double seconds, Span<Rgb> picture)
    {
        lock (Sync)
        {
            Array.Fill(all, new Vector4(0, 0, 0, 1));
            var layers = Instead ?? Layers;
            for (int l = layers.Count - 1; l >= 0; l--)
            {
                var layer = layers[l];
                if (!layer.Enabled)
                    continue;
                Array.Clear(one);
                layer.Effect.Render(seconds, one);
                for (int i = 0; i < all.Length; i++)
                    if (one[i].W > 0 && layer.Only?[i] != false)
                        all[i] = Layer.Mix(all[i], one[i], layer.Blend, (float)layer.Opacity);
            }
        }
        for (int i = 0; i < picture.Length; i++)
            picture[i] = Rgb.From(all[i]);
    }
}
