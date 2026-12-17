using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rt75;

/// <summary>Layers as readable JSON.</summary>
public static class PresetFile
{
    public static string Write(IEnumerable<Layer> layers)
    {
        var list = new JsonArray();
        foreach (var layer in layers)
        {
            var settings = new JsonObject();
            foreach (var s in layer.Effect.Settings)
                settings[s.Id] = s switch
                {
                    NumberSetting n => Math.Round(n.Value, 6),
                    ColoursSetting c => new JsonArray([.. c.Colours.Select(x => (JsonNode)x.ToString())]),
                    ChoiceSetting c => c.Options[c.Value],
                    SwitchSetting w => w.Value,
                    _ => throw new InvalidOperationException(s.GetType().Name)
                };
            var item = new JsonObject
            {
                ["effect"] = layer.Effect.Id, ["enabled"] = layer.Enabled, ["opacity"] = Math.Round(layer.Opacity, 4),
                ["blend"] = layer.Blend.ToString(), ["settings"] = settings
            };
            if (layer.Only is { } only)
                item["keys"] = new JsonArray([.. Enumerable.Range(0, only.Length).Where(i => only[i]).Select(i => (JsonNode)i)]);
            list.Add(item);
        }
        return new JsonObject { ["version"] = 1, ["layers"] = list }.ToJsonString(new() { WriteIndented = true });
    }

    /// <summary>Unknown settings are ignored and missing ones keep their default. Throws if the file makes no sense.</summary>
    public static List<Layer> Read(string text)
    {
        try
        {
            var root = JsonNode.Parse(text)!;
            if ((int?)root["version"] != 1)
                throw new InvalidDataException("This layers file is from another version of the app.");
            var layers = new List<Layer>();
            foreach (var item in root["layers"]!.AsArray())
            {
                string id = (string)item!["effect"]!;
                var effect = Effects.Create(id) ?? throw new InvalidDataException($"Unknown effect: {id}");
                foreach (var s in effect.Settings)
                    if (item["settings"]?[s.Id] is { } value)
                    {
                        if (s is NumberSetting n)
                            n.Value = (double)value;
                        else if (s is ColoursSetting c)
                            c.Colours = [.. value.AsArray().Select(x => Rgb.Parse((string)x!))];
                        else if (s is ChoiceSetting choice)
                            choice.Value = choice.Options.ToList().IndexOf((string)value!);
                        else if (s is SwitchSetting w)
                            w.Value = (bool)value;
                    }
                bool[]? only = null;
                if (item["keys"] is { } keys)
                {
                    only = new bool[Keys.All.Length];
                    foreach (var key in keys.AsArray())
                        only[(int)key!] = true;
                }
                layers.Add(new(effect)
                {
                    Enabled = (bool?)item["enabled"] ?? true, Opacity = (double?)item["opacity"] ?? 1,
                    Blend = Enum.TryParse<Blend>((string?)item["blend"], out var b) && Enum.IsDefined(b) ? b : Blend.Normal,
                    Only = only
                });
            }
            return layers;
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or NullReferenceException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("The layers file is damaged.", e);
        }
    }
}
