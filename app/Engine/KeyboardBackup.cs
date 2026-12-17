using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rt75;

/// <summary>One profile of the keyboard, for a file on this PC.</summary>
/// <param name="Keys">The keyboard's table of what the keys do, without Fn.</param>
/// <param name="Socd">Null if the firmware had no SOCD groups.</param>
public sealed record SavedProfile(KeySwitch[] Switches, byte[] Keys, SocdProfile? Socd);

/// <summary>What belongs to the keyboard as a whole.</summary>
/// <param name="Fn">What the keys do together with Fn, the same in every profile.</param>
/// <param name="Types">The switch type of every key, also the same in every profile.</param>
/// <param name="Active">The profile that was in use.</param>
public sealed record SavedKeyboard(byte[] Fn, byte[] Types, SleepTimes Sleep, int? PollingRate, int Active);

/// <summary>
/// Settings of the keyboard, kept in a file on this PC: they are lost when the firmware is updated. Either all profiles and what
/// belongs to the keyboard as a whole, or a single profile. Macros, the calibration and the keyboard's own lighting are not part of it.
/// </summary>
/// <param name="Profiles">By number, 0 to 3.</param>
/// <param name="Whole">Null in the file of a single profile.</param>
public sealed record KeyboardBackup(DateTime Saved, IReadOnlyDictionary<int, SavedProfile> Profiles, SavedKeyboard? Whole)
{
    const int Version = 1;

    /// <summary>Why this cannot be put into a keyboard, or null if it can.</summary>
    public string? Problem =>
        Profiles.Values.Any(p => p.Switches.Any(s => !s.Valid)) ? "It has switch settings outside the keyboard's limits."
        : Profiles.Values.Select(p => p.Socd?.Problem).FirstOrDefault(p => p is not null);

    public string Write()
    {
        static JsonArray Numbers(IEnumerable<int> values) => new([.. values.Select(v => (JsonNode)v)]);
        var profiles = new JsonObject();
        foreach (var (number, p) in Profiles.OrderBy(p => p.Key))
            profiles[$"{number + 1}"] = new JsonObject
            {
                ["press"] = Numbers(p.Switches.Select(s => s.Press)), ["release"] = Numbers(p.Switches.Select(s => s.Release)),
                ["rapidPress"] = Numbers(p.Switches.Select(s => s.RapidPress)), ["rapidRelease"] = Numbers(p.Switches.Select(s => s.RapidRelease)),
                ["top"] = Numbers(p.Switches.Select(s => s.Top)), ["bottom"] = Numbers(p.Switches.Select(s => s.Bottom)),
                ["mode"] = Numbers(p.Switches.Select(s => (int)s.Mode)),
                ["keys"] = Convert.ToBase64String(p.Keys), ["socd"] = p.Socd is { } groups ? Convert.ToBase64String(groups.ToBytes()) : null
            };
        var content = new JsonObject { ["saved"] = Saved.ToString("s"), ["profiles"] = profiles };
        if (Whole is { } w)
            content["keyboard"] = new JsonObject
            {
                ["fn"] = Convert.ToBase64String(w.Fn), ["switchTypes"] = Numbers(w.Types.Select(t => (int)t)),
                ["sleep"] = Numbers([w.Sleep.Bluetooth, w.Sleep.Receiver, w.Sleep.Deep]), ["pollingRate"] = w.PollingRate, ["active"] = w.Active + 1
            };
        return new JsonObject { ["what"] = "RT75 PRO keyboard settings", ["version"] = Version, ["sum"] = Sum(content), ["content"] = content }
            .ToJsonString(new() { WriteIndented = true });
    }

    /// <summary>The keyboard believes whatever it is given, so a file that was changed or damaged must not get that far.</summary>
    static string Sum(JsonNode content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content.ToJsonString())));

    /// <summary>Throws InvalidDataException if the file makes no sense.</summary>
    public static KeyboardBackup Read(string text)
    {
        static byte[] Bytes(JsonNode? node, int length) => Convert.FromBase64String((string)node!) is { } b && b.Length == length ? b : throw new FormatException();
        static int[] Numbers(JsonNode? node, int length) => node!.AsArray().Select(n => (int)n!).ToArray() is { } a && a.Length == length ? a : throw new FormatException();
        static int Profile(int number) => number is >= 1 and <= KeyboardSettings.Profiles ? number - 1 : throw new FormatException();
        try
        {
            var root = JsonNode.Parse(text)!;
            if ((int?)root["version"] != Version)
                throw new InvalidDataException("This file is from another version of the app.");
            var content = root["content"]!;
            if ((string?)root["sum"] != Sum(content))
                throw new InvalidDataException("This file was changed or damaged.");
            int keys = Keys.All.Length;
            var profiles = new Dictionary<int, SavedProfile>();
            foreach (var (number, p) in content["profiles"]!.AsObject())
            {
                int[] press = Numbers(p!["press"], keys), release = Numbers(p["release"], keys), rapidPress = Numbers(p["rapidPress"], keys),
                    rapidRelease = Numbers(p["rapidRelease"], keys), top = Numbers(p["top"], keys), bottom = Numbers(p["bottom"], keys), mode = Numbers(p["mode"], keys);
                profiles[Profile(int.Parse(number))] = new(
                    [.. Enumerable.Range(0, keys).Select(i => new KeySwitch
                    {
                        Press = press[i], Release = release[i], RapidPress = rapidPress[i], RapidRelease = rapidRelease[i], Top = top[i], Bottom = bottom[i], Mode = checked((byte)mode[i])
                    })],
                    Bytes(p["keys"], KeyMap.Size), p["socd"] is { } groups ? SocdProfile.FromBytes(Bytes(groups, SocdProfile.Size)) : null);
            }
            SavedKeyboard? whole = null;
            if (content["keyboard"] is { } k)
            {
                int[] sleep = Numbers(k["sleep"], 3);
                whole = new(Bytes(k["fn"], KeyMap.Size), [.. Numbers(k["switchTypes"], keys).Select(t => checked((byte)t))], new(sleep[0], sleep[1], sleep[2]), (int?)k["pollingRate"], Profile((int)k["active"]!));
            }
            if (profiles.Count != (whole is null ? 1 : KeyboardSettings.Profiles))
                throw new FormatException();
            return new(DateTime.Parse((string)content["saved"]!, System.Globalization.CultureInfo.InvariantCulture), profiles, whole);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or NullReferenceException or OverflowException or KeyboardException or ArgumentException)
        {
            throw new InvalidDataException("This file is damaged.", e);
        }
    }
}

/// <summary>Saving profiles on the PC and putting them back.</summary>
public sealed partial class KeyboardSettings
{
    /// <summary>Reads one profile, or all of them and the settings of the keyboard as a whole. The keyboard has to change to each profile for
    /// that, and returns to the one in use. Changes nothing else.</summary>
    /// <param name="progress">Told which profile it is at.</param>
    public KeyboardBackup ReadBackup(int? only, Action<int>? progress = null)
    {
        NeedsCable("Saving profiles on the PC");
        int active = ActiveProfile;
        var socd = ReadSocd()?.Profiles;
        var profiles = new Dictionary<int, SavedProfile>();
        byte[] fn = [], types = [];
        try
        {
            foreach (int p in only is { } one ? [one] : Enumerable.Range(0, Profiles))
            {
                progress?.Invoke(p);
                UseProfile(p);
                var switches = ReadSwitches().Keys;
                var map = ReadKeyMap().Map;
                profiles[p] = new(switches, [.. map.Table(false)], socd?[p]);
                (fn, types) = ([.. map.Table(true)], [.. switches.Select(s => s.Type)]);
            }
        }
        finally { UseProfile(active); }
        return new(DateTime.Now, profiles, only is null ? new(fn, types, ReadSleep(), PollingRate, active) : null);
    }

    /// <summary>Puts everything from a file back: all profiles, what the keys do with Fn, switch types, sleep times and polling rate.</summary>
    public void RestoreAll(KeyboardBackup backup, Action<int>? progress = null)
    {
        if (backup.Whole is not { } whole)
            throw new ArgumentException("This file has a single profile.", nameof(backup));
        bool groups = Ready(backup, backup.Profiles.Values);
        int before = ActiveProfile;
        bool done = false;
        try
        {
            foreach (var (number, saved) in backup.Profiles.OrderBy(p => p.Key))
            {
                progress?.Invoke(number);
                Put(saved, number, whole.Fn, whole.Types, groups);
            }
            if (whole.Sleep.Valid)
                SaveSleep(whole.Sleep);
            if (whole.PollingRate is { } rate && PollingRates.Contains(rate))
                SetPollingRate(rate);
            done = true;
        }
        finally { UseProfile(done ? whole.Active : before); }
    }

    /// <summary>Puts one profile from a file into a profile of the keyboard. What belongs to all profiles stays as it is.</summary>
    public void RestoreProfile(KeyboardBackup backup, int from, int to)
    {
        if (to is < 0 or >= Profiles)
            throw new ArgumentOutOfRangeException(nameof(to));
        var saved = backup.Profiles[from];
        bool groups = Ready(backup, [saved]);
        int before = ActiveProfile;
        try { Put(saved, to, null, null, groups); }
        finally { UseProfile(before); }
    }

    /// <summary>Looks for reasons not to begin, before anything is changed.</summary>
    /// <returns>Whether this firmware has SOCD groups.</returns>
    bool Ready(KeyboardBackup backup, IEnumerable<SavedProfile> profiles)
    {
        NeedsCable("Putting saved profiles back");
        if (backup.Problem is { } problem)
            throw new KeyboardException($"This file cannot be used. {problem} Nothing was changed.");
        bool groups = ReadSocd() is not null;
        if (!groups && profiles.Any(p => p.Socd is { Groups.Count: > 0 }))
            throw new KeyboardException("The file has SOCD groups, but this keyboard's firmware does not know them. Nothing was changed.");
        return groups;
    }

    void Put(SavedProfile saved, int profile, byte[]? fn, byte[]? types, bool groups)
    {
        UseProfile(profile);
        // YUNZII's other functions of a key need settings that the file does not have.
        SaveSwitches([.. saved.Switches.Zip(ReadSwitches().Keys, (s, old) => s.WithFunctionsOf(old) with { Type = old.Type }).Select((s, i) => types is null ? s : s with { Type = types[i] })], profile);
        SaveKeyMap(new(saved.Keys, fn ?? [.. ReadKeyMap().Map.Table(true)]), profile);
        if (groups && saved.Socd is { } wanted && !ReadSocd()!.Value.Profiles[profile].ToBytes().AsSpan().SequenceEqual(wanted.ToBytes()))
            SaveSocd(wanted, profile);
    }
}
