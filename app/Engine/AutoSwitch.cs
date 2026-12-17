using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rt75;

/// <summary>What to use while a program is in front.</summary>
public sealed class SwitchRule
{
    /// <summary>File name of the program, such as game.exe.</summary>
    public string Program { get; set; } = "";
    /// <summary>0 to 3, or null to leave the keyboard's profile alone.</summary>
    public int? Profile { get; set; }
    /// <summary>Name of a lighting preset, or null to leave the lighting alone.</summary>
    public string? Preset { get; set; }
}

/// <summary>Settings of the app itself, in settings.json next to the layers.</summary>
public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    public bool SwitchAutomatically { get; set; }
    public List<SwitchRule> Rules { get; set; } = [];
    /// <summary>The profile to go back to, while a rule has changed it. Kept in the file in case the app ends meanwhile.</summary>
    public int? ReturnTo { get; set; }
    /// <summary>How the lighting travels by 2.4 GHz; null leaves the lights to the keyboard there.</summary>
    public RadioFormat? RadioLighting { get; set; } = RadioFormat.Full;
    /// <summary>How many pictures of the lighting are sent each second.</summary>
    public int PicturesPerSecond { get; set; } = Player.Usual;

    static readonly JsonSerializerOptions Format = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false) } };
    public string Write() => JsonSerializer.Serialize(this, Format);

    public static AppSettings Read(string text)
    {
        try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(text, Format);
            static bool Wrong(int? profile) => profile is < 0 or >= KeyboardSettings.Profiles;
            if (s is not { Version: 1, Rules: not null } || Wrong(s.ReturnTo) || s.Rules.Any(r => r?.Program is null || Wrong(r.Profile)))
                throw new InvalidDataException("The settings file is damaged or from another version of the app.");
            return s;
        }
        catch (JsonException e) { throw new InvalidDataException("The settings file is damaged.", e); }
    }
}

/// <summary>
/// Decides which profile and preset belong to the program in front. Presets change almost at once. Profiles wait longer, above all on the
/// way back, because the keyboard writes to its flash for every change and that wears out: a short look at another window must not cost two.
/// </summary>
public sealed class AutoSwitch
{
    public static readonly TimeSpan PresetDelay = TimeSpan.FromSeconds(1), ProfileDelay = TimeSpan.FromSeconds(2), ReturnDelay = TimeSpan.FromSeconds(15);
    string? front;
    TimeSpan since;

    /// <summary>The rule's preset, or null for the user's own layers.</summary>
    public string? Preset { get; private set; }
    /// <summary>The rule's profile, or null for the one that was in use before.</summary>
    public int? Profile { get; private set; }
    /// <summary>Whether a program was in front long enough to know the profile.</summary>
    public bool Decided { get; private set; }

    /// <summary>Call this regularly.</summary>
    /// <param name="program">File name of the program in front; empty while the app's own window is, which shows the user's
    /// own layers but leaves the profile alone, so that a game's profile can be adjusted.</param>
    public void Tick(IReadOnlyList<SwitchRule> rules, string program, TimeSpan now)
    {
        if (!string.Equals(front, program, StringComparison.OrdinalIgnoreCase))
            (front, since) = (program, now);
        var held = now - since;
        var rule = program == "" ? null : rules.FirstOrDefault(r => string.Equals(r.Program, program, StringComparison.OrdinalIgnoreCase));
        if (held >= PresetDelay)
            Preset = rule?.Preset;
        if (program != "" && held >= (rule?.Profile is null ? ReturnDelay : ProfileDelay))
            (Profile, Decided) = (rule?.Profile, true);
    }

    public void Stop() => (front, Preset, Profile, Decided) = (null, null, null, false);

    /// <summary>Puts the keyboard on the wanted profile, or back on the one before.</summary>
    /// <param name="before">The profile to go back to, if one was changed already.</param>
    /// <returns>The profile to go back to from now on.</returns>
    public static int? Apply(KeyboardSettings keyboard, int? wanted, int? before)
    {
        if (wanted is { } profile)
        {
            int active = keyboard.ActiveProfile;
            keyboard.UseProfile(profile);
            return before ?? active;
        }
        if (before is { } back)
            keyboard.UseProfile(back);
        return null;
    }
}
