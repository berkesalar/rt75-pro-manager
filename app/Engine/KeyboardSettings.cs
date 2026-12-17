namespace Rt75;

/// <summary>64-byte feature reports to and from the keyboard's settings interface.</summary>
public interface IFeaturePipe : IDisposable
{
    void Set(ReadOnlySpan<byte> report);
    byte[] Get();
    /// <summary>By radio, commands that set something can get lost without a sign.</summary>
    bool Wireless => false;
}

/// <summary>
/// The settings saved in the keyboard, through YUNZII's own commands (analysis/docs/protocol.md). Unlike live colours, every
/// change here erases and rewrites a piece of the keyboard's flash: only change something when the user asks for it.
/// Open it, use it and dispose it; do not keep it.
/// </summary>
public sealed partial class KeyboardSettings : IDisposable
{
    const byte Identify = 0x8F, GetRate = 0x83, SetRate = 0x03, Unanswered = 0xFF;
    const byte GetGroups = 0xEA, SetGroups = 0x6A, SaveGroups = 0xFF, Done = 0xA5;    // only the custom firmware v4 and later know these
    const byte GetProfile = 0x84, GetSwitches = 0xE5, SetSwitches = 0x65;
    const int Page = 56, Pages = 10;
    const int Report = 64, Tries = 5, DeviceId = 2865, Version = 0x0511;
    static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(100), Saving = TimeSpan.FromMilliseconds(500);

    /// <summary>In Hz. The place in this list is the number the keyboard stores: 8000 divided by 2, that many times.</summary>
    public static readonly IReadOnlyList<int> PollingRates = [8000, 4000, 2000, 1000, 500, 250, 125];

    /// <summary>By 2.4 GHz the firmware never sends more often than this, whatever is saved.</summary>
    public const int FastestByRadio = 4000;

    /// <summary>The rates that make a difference on this connection.</summary>
    public static IReadOnlyList<int> RatesBy(bool radio) => radio ? [.. PollingRates.Where(r => r <= FastestByRadio)] : PollingRates;

    /// <summary>The keyboard has profiles 0 to 3.</summary>
    public const int Profiles = 4;

    public const string NotFound = "Keyboard not found. Connect it by cable and set it to wired mode, or plug in its 2.4 GHz receiver and set it to 2.4 GHz.";

    static readonly Lock OneAtATime = new();            // the keyboard has a single buffer for questions and answers
    readonly IFeaturePipe pipe;

    /// <summary>Opens the keyboard's settings in the background, does something with them and closes them again.</summary>
    public static Task<T> Use<T>(Func<IFeaturePipe?> open, Func<KeyboardSettings, T> action) => Task.Run(() => Alone(() => Now(open, action)));

    /// <summary>Does something while nobody else talks to the keyboard or its receiver.</summary>
    public static T Alone<T>(Func<T> action)
    {
        Interlocked.Increment(ref waiting);
        OneAtATime.Enter();
        Interlocked.Decrement(ref waiting);
        try { return action(); }
        finally { OneAtATime.Exit(); }
    }
    static int waiting;

    /// <summary>The same, but not at all if somebody else is at it for longer than a picture by radio takes.</summary>
    public static void IfFree(Action action) => Try(action, TimeSpan.FromMilliseconds(250));

    /// <summary>The same, but at once or not at all, and only if nobody else waits.</summary>
    /// <returns>Whether it was done.</returns>
    public static bool IfIdle(Action action) => Volatile.Read(ref waiting) == 0 && Try(action, TimeSpan.Zero);

    static bool Try(Action action, TimeSpan patience)
    {
        if (!OneAtATime.TryEnter(patience))
            return false;
        try { action(); }
        finally { OneAtATime.Exit(); }
        return true;
    }

    static T Now<T>(Func<IFeaturePipe?> open, Func<KeyboardSettings, T> action)
    {
        using var pipe = open() ?? throw new KeyboardException(NotFound);
        using var keyboard = new KeyboardSettings(pipe);
        return action(keyboard);
    }

    /// <summary>Does something again and again until it is told to stop. Makes way whenever Use needs the keyboard.</summary>
    public static Task Follow(Func<IFeaturePipe?> open, Action<KeyboardSettings> frame, CancellationToken stop) => Task.Run(() =>
    {
        while (!stop.IsCancellationRequested)
        {
            lock (OneAtATime)
                Now(open, keyboard =>
                {
                    while (!stop.IsCancellationRequested && Volatile.Read(ref waiting) == 0)
                        frame(keyboard);
                    return 0;
                });
            while (!stop.IsCancellationRequested && Volatile.Read(ref waiting) > 0)
                Thread.Sleep(10);
        }
    });

    /// <summary>Checks that this is the keyboard and firmware the commands were worked out for. Changes nothing.</summary>
    public KeyboardSettings(IFeaturePipe pipe)
    {
        this.pipe = pipe;
        var id = Ask([Identify], r => r[1] != 0);
        int device = BitConverter.ToInt32(id, 1), version = BitConverter.ToUInt16(id, 7);
        if (device != DeviceId || version != Version)
            throw new KeyboardException($"This app does not know the settings of this keyboard (device {device}, firmware {version:X4}).");
    }

    public bool Wireless => pipe.Wireless;

    /// <summary>Battery and the like, or null if the firmware is not ours or older than version 5.</summary>
    public KeyboardStatus? ReadStatus() => TryAsk([KeyboardStatus.Command], r => KeyboardStatus.Read(r) is not null, Wireless ? Tries : 2) is { } r ? KeyboardStatus.Read(r) : null;

    /// <summary>Whether SOCD groups can be read and changed over this connection.</summary>
    public bool ReachesSocd => !Wireless || Ours is not null;

    /// <summary>Whether the polling rate also limits key presses by 2.4 GHz.</summary>
    public bool LimitsRadio => Ours?.RadioRate == true;

    KeyboardStatus? Ours => (ours ??= new(ReadStatus)).Value;
    Lazy<KeyboardStatus?>? ours;

    void NeedsCable(string what)
    {
        if (pipe.Wireless)
            throw new KeyboardException($"{what} only works by cable. Connect the keyboard by cable and set it to wired mode.");
    }

    /// <summary>In Hz, or null if the keyboard holds a number this app does not know.</summary>
    public int? PollingRate
    {
        get
        {
            // A question the keyboard has not got round to yet comes back unchanged, so ask with a number it never answers.
            int stored = Ask([GetRate, 0, Unanswered], r => r[2] != Unanswered)[2];
            return stored < PollingRates.Count ? PollingRates[stored] : null;
        }
    }

    /// <summary>Saves the rate in the keyboard and checks that it arrived. Sends nothing if it is set already.</summary>
    public void SetPollingRate(int hertz)
    {
        int number = PollingRates.ToList().IndexOf(hertz);
        if (!RatesBy(Wireless).Contains(hertz))
            throw new ArgumentOutOfRangeException(nameof(hertz));
        if (PollingRate == hertz)
            return;
        if (!Arrives([SetRate, 0, (byte)number], Wait, () => PollingRate == hertz))
            throw new KeyboardException("The keyboard did not take the new polling rate.");
    }

    /// <summary>The SOCD groups of all profiles and the number of the active one, or null if the firmware has no SOCD groups.</summary>
    public (SocdProfile[] Profiles, int Active)? ReadSocd()
    {
        if (!ReachesSocd)                       // firmware v4 does not hear these commands by radio
            NeedsCable("With this firmware, changing SOCD groups");
        var profiles = new SocdProfile[Profiles];
        int active = 0;
        for (int profile = 0; profile < Profiles; profile++)
        {
            byte[] block = new byte[Page * Pages];
            for (int page = 0; page == 0 || page * Page < SocdProfile.Length(block); page++)
            {
                // Firmware that does not know the question leaves it in the buffer unchanged.
                if (TryAsk([GetGroups, (byte)profile, 0, (byte)page], r => r[1] == profile && r[2] == Done && r[3] == page) is not { } reply)
                    return profile + page == 0 ? null : throw new KeyboardException("The keyboard did not answer.");
                reply.AsSpan(8).CopyTo(block.AsSpan(page * Page));
                active = reply[4];
            }
            profiles[profile] = SocdProfile.FromBytes(block);
        }
        return (profiles, active);
    }

    /// <summary>Saves groups for one profile, or for all of them, in one go.</summary>
    public void SaveSocd(SocdProfile groups, int? only)
    {
        if (only is < 0 or >= Profiles)
            throw new ArgumentOutOfRangeException(nameof(only));
        if (!ReachesSocd)
            NeedsCable("With this firmware, changing SOCD groups");
        byte[] block = groups.ToBytes(), full = new byte[Page * Pages];
        block.CopyTo(full, 0);
        int sum = block.Sum(b => b), profiles = only is { } one ? 1 << one : (1 << Profiles) - 1;
        void SendAll(Action<byte[]> send)
        {
            for (int page = 0; page * Page < SocdProfile.Length(block); page++)
                send([SetGroups, (byte)page, 0, 0, 0, 0, 0, 0, .. full.AsSpan(page * Page, Page)]);
            send([SetGroups, SaveGroups, 0, (byte)profiles, (byte)sum, (byte)(sum >> 8)]);
        }
        if (!Wireless)
        {
            SendAll(command =>
            {
                if (Ask(command, r => r[1] == command[1] && r[2] != 0)[2] != Done)
                    throw new KeyboardException("The keyboard refused the SOCD groups.");
            });
            return;
        }
        // By radio nothing is confirmed. If a page got lost, the sum is wrong and the keyboard keeps its old groups.
        for (int i = 0; i < Tries; i++)
        {
            SendAll(command => Send(command));
            Thread.Sleep(Saving);
            if (ReadSocd() is { } now && now.Profiles.Where((_, p) => (profiles >> p & 1) != 0).All(p => p.ToBytes().AsSpan().SequenceEqual(block)))
                return;
        }
        throw new KeyboardException("The keyboard did not take the SOCD groups.");
    }

    // ---- Switches ----

    /// <summary>One value of all switches. Wide ones take two bytes per key. Late ones are reported only after they were saved.</summary>
    sealed record Table(byte Number, bool Wide, Func<KeySwitch, int> Of, bool Late = false);

    const int Slots = 112;                      // two of the keyboard's pages of 56; the highest key is 89
    const int Witness = Slots - 1;              // a place without a key
    static readonly Table Modes = new(7, false, k => k.Mode), Tops = new(0xFB, false, k => k.Top, Late: true), Types = new(0xFC, false, k => k.Type, Late: true);
    static readonly Table[] Tables =
    [
        new(0, true, k => k.Press), new(1, true, k => k.Release), new(2, true, k => k.RapidPress), new(3, true, k => k.RapidRelease),
        new(6, true, k => k.Bottom), Modes, Tops, Types
    ];

    /// <summary>The number of the active profile.</summary>
    public int ActiveProfile => Ask([GetProfile, Unanswered], r => r[1] != Unanswered)[1];

    /// <summary>The switch settings of every key (in the order of Keys.All) in the active profile. The switch types belong to all profiles.</summary>
    public (KeySwitch[] Keys, int Profile) ReadSwitches()
    {
        int profile = ActiveProfile;
        var t = Tables.Select(Read).ToArray();
        if (ActiveProfile != profile)
            throw new KeyboardException("The keyboard switched to another profile in between.");
        return ([.. Keys.All.Select(k => new KeySwitch
        {
            Press = t[0][k.Slot], Release = t[1][k.Slot], RapidPress = t[2][k.Slot], RapidRelease = t[3][k.Slot],
            Bottom = t[4][k.Slot], Mode = (byte)t[5][k.Slot], Top = t[6][k.Slot], Type = (byte)t[7][k.Slot]
        })], profile);
    }

    /// <summary>Saves the settings of every key in the active profile, if that is still the one they are meant for. Sends only what differs.</summary>
    public void SaveSwitches(IReadOnlyList<KeySwitch> keys, int profile)
    {
        if (keys.Count != Keys.All.Length)
            throw new ArgumentException("One setting per key.", nameof(keys));
        if (ActiveProfile != profile)
            throw new KeyboardException("The keyboard was switched to another profile. Nothing was saved.");
        var old = Tables.ToDictionary(t => t, Read);
        var wanted = Tables.ToDictionary(t => t, t =>
        {
            var values = (int[])old[t].Clone();
            for (int i = 0; i < keys.Count; i++)
                values[Keys.All[i].Slot] = t.Of(keys[i]);
            return values;
        });
        for (int i = 0; i < keys.Count; i++)
            if (!keys[i].Valid && Tables.Any(t => wanted[t][Keys.All[i].Slot] != old[t][Keys.All[i].Slot]))
                throw new ArgumentOutOfRangeException(nameof(keys));

        bool newTypes = !old[Types].SequenceEqual(wanted[Types]);
        if (newTypes)
            NeedsCable("Changing the switch type");             // if one of its two pages got lost, other keys would lose their type

        // Nothing has an effect before the keyboard is told to save, which it does once for all tables of the profile.
        var changed = Tables.Where(t => t != Types && !old[t].SequenceEqual(wanted[t])).ToList();
        if (changed.Count > 0)
        {
            // Most tables are reported back before they are saved, so by radio nobody would notice if the command to save got lost.
            // The top dead zones are reported from the flash: change one there that belongs to no key, and look whether it arrived.
            if (Wireless)
            {
                wanted[Tops][Witness] ^= 1;
                changed = [.. changed.Append(Tops).Distinct()];
            }
            foreach (var t in changed)
                WriteChanged(t);
            for (int i = 0; i < Tries; i++)
            {
                Write(Modes, wanted[Modes], 0, save: true);
                Thread.Sleep(Saving);
                if (!Wireless || Read(Tops).SequenceEqual(wanted[Tops]))
                    break;
                WriteChanged(Tops);
            }
        }
        void WriteChanged(Table t)
        {
            for (int page = 0; page * PerPage(t) < Slots; page++)
                if (!Part(old[t], t, page).SequenceEqual(Part(wanted[t], t, page)))
                    Write(t, wanted[t], page, save: false);
        }
        // The keyboard keeps a working copy of this list that can be out of date, and saves all of it. So always send all of it.
        // A third page would spill over into the top dead zones.
        if (newTypes)
        {
            Write(Types, wanted[Types], 0, save: false);
            Write(Types, wanted[Types], 1, save: true);
            Thread.Sleep(Saving);
        }
        if (ActiveProfile != profile)
            throw new KeyboardException("The keyboard was switched to another profile while saving. Check both profiles.");
        if (Tables.Any(t => !Read(t).SequenceEqual(wanted[t])))
            throw new KeyboardException("The keyboard did not take all switch settings.");
    }

    static int PerPage(Table t) => t.Wide ? Page / 2 : Page;
    static IEnumerable<int> Part(int[] values, Table t, int page) => values.Skip(page * PerPage(t)).Take(PerPage(t));

    int[] Read(Table t)
    {
        var bytes = new List<byte>();
        for (int page = 0; bytes.Count < Slots * (t.Wide ? 2 : 1); page++)
            bytes.AddRange(AskPlain([GetSwitches, t.Number, 1, (byte)page]));
        return [.. Enumerable.Range(0, Slots).Select(i => t.Wide ? bytes[2 * i] | bytes[2 * i + 1] << 8 : bytes[i])];
    }

    /// <summary>Sends one page and, where the keyboard can tell, makes sure that it arrived.</summary>
    void Write(Table t, int[] values, int page, bool save)
    {
        var part = Part(values, t, page);
        byte[] data = t.Wide ? [.. part.SelectMany(v => new[] { (byte)v, (byte)(v >> 8) })] : [.. part.Select(v => (byte)v)];
        for (int i = 0; i < Tries; i++)
        {
            Send([SetSwitches, t.Number, 1, (byte)page, (byte)(save ? 1 : 0), 0, 0, 0, .. data]);
            Thread.Sleep(Wait);
            if (save || t.Late || Part(Read(t), t, page).SequenceEqual(part))
                return;
        }
        throw new KeyboardException("The keyboard did not take the switch settings.");
    }

    /// <summary>For answers that are nothing but data. The request itself comes back while the keyboard has not got round to it.</summary>
    byte[] AskPlain(ReadOnlySpan<byte> question, int pause = 10)
    {
        byte[] request = Report64(question);
        for (int i = 0; i < Tries; i++)
        {
            Send(question);
            for (int waited = 0; waited < 100; waited += pause)
            {
                Thread.Sleep(pause);
                var reply = pipe.Get();
                // Twice the same: not caught halfway through filling in the answer.
                if (reply.Length == Report && !reply.AsSpan(0, 8).SequenceEqual(request.AsSpan(0, 8)) && pipe.Get().AsSpan().SequenceEqual(reply))
                    return reply;
            }
        }
        throw new KeyboardException("The keyboard did not answer.");
    }

    /// <summary>The only gate to the settings. The keyboard checks next to nothing, and some commands erase its firmware.</summary>
    static bool Allowed(ReadOnlySpan<byte> r) => r[0] switch
    {
        Identify or KeyboardStatus.Command => r.Length == 1,
        GetRate => r.Length == 3 && r[1] == 0 && r[2] == Unanswered,
        SetRate => r.Length == 3 && r[1] == 0 && r[2] < PollingRates.Count,
        GetGroups => r.Length == 4 && r[1] < Profiles && r[2] == 0 && r[3] < Pages,
        SetGroups when r.Length == 8 + Page => r[1] < Pages && !r[2..8].ContainsAnyExcept((byte)0),
        SetGroups => r.Length == 6 && r[1] == SaveGroups && r[2] == 0 && r[3] is > 0 and < 1 << Profiles,
        GetProfile => r.Length == 2 && r[1] == Unanswered,
        GetSwitches when r.Length == 4 && TableOf(r[1]) is { } t => r[2] == 1 && r[3] < (t.Wide ? 4 : 2),
        SetSwitches => r.Length == 8 + Page && TableOf(r[1]) is { } t && r[2] == 1 && r[3] < Slots / PerPage(t) && r[4] < 2 && !r[5..8].ContainsAnyExcept((byte)0),
        _ => AllowedHere(r)
    };

    static Table? TableOf(byte number) => Tables.FirstOrDefault(t => t.Number == number);

    void Send(ReadOnlySpan<byte> command)
    {
        if (!Allowed(command))
            throw new InvalidOperationException("Refusing to send an unknown settings command.");
        pipe.Set(Report64(command));
    }

    static byte[] Report64(ReadOnlySpan<byte> command)
    {
        var report = new byte[Report];
        command.CopyTo(report);
        int sum = 0;
        foreach (byte b in report.AsSpan(0, 7))
            sum += b;
        report[7] = (byte)(0xFF - sum);         // makes the first 8 bytes add up to FF
        return report;
    }

    /// <summary>Sends a command that sets something and looks whether that worked. By radio it can get lost, so it gets more chances there.</summary>
    bool Arrives(ReadOnlySpan<byte> command, TimeSpan pause, Func<bool> done)
    {
        for (int i = 0; i < (Wireless ? Tries : 1); i++)
        {
            Send(command);
            Thread.Sleep(pause);
            if (done())
                return true;
        }
        return false;
    }

    byte[] Ask(ReadOnlySpan<byte> question, Func<byte[], bool> answered) =>
        TryAsk(question, answered) ?? throw new KeyboardException("The keyboard did not answer.");

    byte[]? TryAsk(ReadOnlySpan<byte> question, Func<byte[], bool> answered, int tries = Tries)
    {
        for (int i = 0; i < tries; i++)
        {
            Send(question);
            if (!Wireless)                      // the receiver knows when the answer is there
                Thread.Sleep(Wait);
            var reply = pipe.Get();
            if (reply.Length == Report && reply[0] == question[0] && answered(reply))
                return reply;
        }
        return null;
    }

    public void Dispose() => pipe.Dispose();
}
