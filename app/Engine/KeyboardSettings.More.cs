namespace Rt75;

/// <summary>When the keyboard sleeps without a cable, in seconds. 0 is never, except for Deep.</summary>
/// <param name="Deep">With Bluetooth: how long after falling asleep it switches off almost completely.</param>
public sealed record SleepTimes(int Bluetooth, int Receiver, int Deep)
{
    public const int Shortest = 30, Longest = 64800;
    public static readonly SleepTimes Standard = new(120, 120, 1800);
    public bool Valid => In(Bluetooth) && In(Receiver) && In(Deep) && Deep > 0;
    static bool In(int seconds) => seconds is 0 or >= Shortest and <= Longest;
}

/// <summary>Profiles, sleep times, factory reset, key maps, live key depth and calibration.</summary>
public sealed partial class KeyboardSettings
{
    const byte SetProfile = 0x04, GetSleep = 0x91, SetSleep = 0x11, Reset = 0x01, GetOptions = 0x89;
    const byte GetKeys = 0x8A, SetKeys = 0x0A, GetFnKeys = 0x90, SetFnKeys = 0x10, AllKeys = 0xFF;
    const byte MeasureTop = 0x1C, MeasureBottom = 0x1E, DepthTable = 0xFE, ReadingTable = 0xFF;
    const int MapPart = 56, MapReadPart = 64, MapPages = 10, MapRest = KeyMap.Size - (MapPages - 1) * MapPart, MapReadPages = KeyMap.Size / MapReadPart, LivePages = 3;

    /// <summary>How long a factory reset takes. Only tests change this.</summary>
    public static TimeSpan FactoryTime { get; set; } = TimeSpan.FromSeconds(4);

    // ---- Profiles ----

    /// <summary>Changes to another profile. The keyboard saves its number in flash every time, so do not do this all the time.</summary>
    public void UseProfile(int profile)
    {
        if (profile is < 0 or >= Profiles)
            throw new ArgumentOutOfRangeException(nameof(profile));
        if (ActiveProfile == profile)
            return;
        // It saves, then loads the settings of the profile.
        if (!Arrives([SetProfile, (byte)profile], Saving, () => ActiveProfile == profile))
            throw new KeyboardException($"The keyboard did not change to profile {profile + 1}.");
    }

    /// <summary>Copies settings from one profile to others, then returns to the profile that was in use.</summary>
    public void CopyProfile(int from, IReadOnlyList<int> to, bool switches, bool socd, bool keys)
    {
        if (to.Contains(from) || to.Count == 0)
            throw new ArgumentException("Copy to another profile.", nameof(to));
        var groups = socd ? ReadSocd()?.Profiles[from] ?? throw new KeyboardException("This keyboard's firmware has no SOCD groups.") : null;
        if (switches || keys)
        {
            int before = ActiveProfile;
            try
            {
                UseProfile(from);
                var fromSwitches = switches ? ReadSwitches().Keys : null;
                if (fromSwitches?.All(k => k.Valid) == false)
                    throw new KeyboardException("That profile has switch settings outside the keyboard's limits. Nothing was copied.");
                var fromKeys = keys ? ReadKeyMap().Map : null;
                foreach (int profile in to)
                {
                    UseProfile(profile);
                    if (fromSwitches is not null)
                        SaveSwitches([.. fromSwitches.Zip(ReadSwitches().Keys, (k, old) => k.WithFunctionsOf(old))], profile);
                    if (fromKeys is not null)
                        SaveKeyMap(fromKeys, profile);
                }
            }
            finally { UseProfile(before); }
        }
        if (groups is not null)
            foreach (int profile in to)
                SaveSocd(groups, profile);
    }

    // ---- Sleep ----

    byte[] AskSleep() => Ask([GetSleep, Unanswered], r => r[1] != Unanswered);

    public SleepTimes ReadSleep() => Sleep(AskSleep());
    static SleepTimes Sleep(ReadOnlySpan<byte> r) => new(BitConverter.ToUInt16(r[8..]), BitConverter.ToUInt16(r[10..]), BitConverter.ToUInt16(r[12..]));

    public void SaveSleep(SleepTimes times)
    {
        if (!times.Valid)
            throw new ArgumentOutOfRangeException(nameof(times));
        var old = AskSleep();
        if (Sleep(old) == times)
            return;
        // Three more values that the firmware stores but does not use go back as they were.
        if (!Arrives([SetSleep, old[1], old[2], 0, 0, 0, 0, 0, .. new[] { times.Bluetooth, times.Receiver, times.Deep }.SelectMany(t => BitConverter.GetBytes((ushort)t)), old[14], old[15]], Saving, () => ReadSleep() == times))
            throw new KeyboardException("The keyboard did not take the sleep times.");
    }

    // ---- Factory reset ----

    /// <summary>Puts profiles, key maps, macros, switch settings, SOCD groups, lighting and everything else back to how they were when new.
    /// Switch types and calibration stay.</summary>
    public void FactoryReset()
    {
        NeedsCable("The factory reset");
        Send([Reset]);
        Thread.Sleep(FactoryTime);
        if (ActiveProfile != 0 || ReadSleep() != SleepTimes.Standard)
            throw new KeyboardException("The keyboard does not seem to have reset everything.");
    }

    // ---- Key maps ----

    /// <summary>What the keys of the active profile do. The part with Fn is the same for all profiles.</summary>
    public (KeyMap Map, int Profile) ReadKeyMap()
    {
        int profile = ActiveProfile;
        var (system, set) = FnTable();
        var map = new KeyMap(ReadMap(p => [GetKeys, (byte)profile, AllKeys, p, 0]), ReadMap(p => [GetFnKeys, system, set, AllKeys, p]));
        return ActiveProfile == profile ? (map, profile) : throw new KeyboardException("The keyboard switched to another profile in between.");
    }

    /// <summary>Saves the key map for the active profile, if that is still the one it is meant for. Sends only the tables that differ.</summary>
    public void SaveKeyMap(KeyMap map, int profile)
    {
        var (old, active) = ReadKeyMap();
        if (active != profile)
            throw new KeyboardException("The keyboard was switched to another profile. Nothing was saved.");
        var (system, set) = FnTable();
        SaveMap(old, map, false, (page, length, last) => [SetKeys, (byte)profile, AllKeys, page, length, last, 0, 0]);
        SaveMap(old, map, true, (page, length, last) => [SetFnKeys, system, set, AllKeys, page, length, last, 0]);
    }

    /// <summary>The keyboard has Fn tables for Windows and Mac, two sets each. These are the ones it uses now.</summary>
    (byte System, byte Set) FnTable()
    {
        var r = Ask([GetOptions, Unanswered], r => r[1] != Unanswered);
        return ((byte)(r[1] == 1 ? 1 : 0), (byte)(r[2] & 1));
    }

    byte[] ReadMap(Func<byte, byte[]> question) => [.. Enumerable.Range(0, MapReadPages).SelectMany(p => AskPlain(question((byte)p)))];

    void SaveMap(KeyMap old, KeyMap map, bool fn, Func<byte, byte, byte, byte[]> head)
    {
        byte[] wanted = [.. map.Table(fn)];
        if (old.Table(fn).SequenceEqual(wanted))
            return;
        // The last page saves all of them. Only then they can be read back, so a page that got lost means doing it all again.
        for (int i = 0; i < Tries; i++)
        {
            for (byte page = 0; page < MapPages; page++)
            {
                bool last = page == MapPages - 1;
                var part = wanted.AsSpan(page * MapPart, last ? MapRest : MapPart);
                Send([.. head(page, (byte)part.Length, (byte)(last ? 1 : 0)), .. part]);
                Thread.Sleep(Wait);
            }
            Thread.Sleep(Saving);
            if (ReadKeyMap().Map.Table(fn).SequenceEqual(wanted))
                return;
        }
        throw new KeyboardException("The keyboard did not take the key map.");
    }

    // ---- Live key depth and calibration ----

    /// <summary>How far every key is pressed right now, in steps of 0.005 mm. Less than 0.1 mm reads as 0.</summary>
    public int[] ReadDepths() => Live(DepthTable);

    /// <summary>What the sensors measure. Smaller is deeper.</summary>
    public int[] ReadReadings() => Live(ReadingTable);

    int[] Live(byte table)
    {
        byte[] all = [.. Enumerable.Range(0, LivePages).SelectMany(p => AskPlain([GetSwitches, table, 1, (byte)p], 2))];
        return [.. Keys.All.Select(k => (int)BitConverter.ToUInt16(all, k.Slot * 2))];
    }

    /// <summary>Starts measuring all keys while nobody touches them. Starting again forgets what was measured so far.</summary>
    public void StartMeasuringTop()
    {
        NeedsCable("Calibrating");
        Send([MeasureTop, 1]);
    }

    /// <summary>Saves the average as the top of every key. A key that was not measured yet would get 0 and stop working, so give it seconds.</summary>
    public void SaveTop()
    {
        Send([MeasureTop, 0]);
        Thread.Sleep(Saving);
    }

    /// <summary>From now on the deepest reading of every key becomes its bottom.</summary>
    public void StartMeasuringBottom() => Send([MeasureBottom, 1]);

    /// <summary>Saves the bottom of every key that was pressed far enough. The others keep theirs.</summary>
    public void SaveBottom()
    {
        Send([MeasureBottom, 0]);
        Thread.Sleep(Saving);
    }

    static bool AllowedHere(ReadOnlySpan<byte> r) => r[0] switch
    {
        SetProfile => r.Length == 2 && r[1] < Profiles,
        GetSleep or GetOptions => r.Length == 2 && r[1] == Unanswered,
        SetSleep => r.Length == 16 && !r[3..8].ContainsAnyExcept((byte)0) && Sleep(r).Valid,
        Reset => r.Length == 1,
        GetKeys => r.Length == 5 && r[1] < Profiles && r[2] == AllKeys && r[3] < MapReadPages && r[4] == 0,
        GetFnKeys => r.Length == 5 && r[1] < 2 && r[2] < 2 && r[3] == AllKeys && r[4] < MapReadPages,
        SetKeys => r.Length > 8 && r[1] < Profiles && r[2] == AllKeys && MapPage(r, r[3], r[4], r[5]) && r[6] == 0 && r[7] == 0,
        SetFnKeys => r.Length > 8 && r[1] < 2 && r[2] < 2 && r[3] == AllKeys && MapPage(r, r[4], r[5], r[6]) && r[7] == 0,
        GetSwitches => r.Length == 4 && r[1] is DepthTable or ReadingTable && r[2] == 1 && r[3] < LivePages,
        MeasureTop or MeasureBottom => r.Length == 2 && r[1] < 2,
        _ => false
    };

    static bool MapPage(ReadOnlySpan<byte> r, int page, int length, int last) =>
        page < MapPages && length == (page == MapPages - 1 ? MapRest : MapPart) && r.Length == 8 + length && last == (page == MapPages - 1 ? 1 : 0);
}
