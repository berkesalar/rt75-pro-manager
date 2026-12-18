using System.Runtime.InteropServices;

namespace Rt75.Linux;

/// <summary>
/// Tells which keys of the RT75 are pressed, whatever window is in front: it reads the keyboard's own /dev/input/event nodes, by cable and
/// through the receiver, and no other keyboard. Only the key's position is passed on, for the effects; nothing is stored.
/// Reading them needs the udev rule that comes with the app. It can also hold the keys back from the desktop for a while (calibration).
/// </summary>
public sealed unsafe class KeyListener : IDisposable
{
    const ushort Vendor = 0x3151;
    static readonly ushort[] Products = [0x5030, 0x5038];       // by cable and through the receiver
    const int EventSize = 24, KeyEvent = 1;
    const uint Grab = 0x40044590;               // EVIOCGRAB
    readonly Action<int> pressed;
    readonly Action<int>? released;
    readonly bool[] down = new bool[Keys.All.Length];
    readonly Dictionary<string, int> open = [];
    readonly Lock sync = new();
    readonly Thread thread;
    volatile bool stop;
    bool holding;

    /// <summary>Why the keys cannot be heard, if they cannot.</summary>
    public string? Problem { get; private set; }

    /// <summary>Both are called on the listener's own thread.</summary>
    public KeyListener(Action<int> pressed, Action<int>? released = null)
    {
        (this.pressed, this.released) = (pressed, released);
        thread = new(Run) { IsBackground = true, Name = "Keys" };
        thread.Start();
    }

    /// <summary>While on, the RT75's keys reach only this app, not the desktop.</summary>
    public bool Hold
    {
        get => holding;
        set
        {
            lock (sync)
            {
                if (value == holding)
                    return;
                holding = value;
                foreach (int fd in open.Values)
                    Native.Ioctl(fd, Grab, (byte*)(value ? 1 : 0));
            }
        }
    }

    void Run()
    {
        var buffer = new byte[EventSize * 64];
        var lookedAt = DateTime.MinValue;
        while (!stop)
        {
            if (DateTime.UtcNow - lookedAt > TimeSpan.FromSeconds(1))
            {
                Look();
                lookedAt = DateTime.UtcNow;
            }
            int[] fds;
            lock (sync)
                fds = [.. open.Values];
            if (fds.Length == 0)
            {
                Thread.Sleep(250);
                continue;
            }
            var polls = new PollFd[fds.Length];
            for (int i = 0; i < fds.Length; i++)
                polls[i] = new() { Fd = fds[i], Events = 1 };
            int ready;
            fixed (PollFd* p = polls)
                ready = Poll(p, (nuint)fds.Length, 250);
            if (ready <= 0)
                continue;
            for (int i = 0; i < fds.Length; i++)
            {
                if ((polls[i].Returned & 0x18) != 0)        // unplugged
                {
                    Drop(fds[i]);
                    continue;
                }
                if ((polls[i].Returned & 1) == 0)
                    continue;
                nint n;
                fixed (byte* p = buffer)
                    n = Native.Read(fds[i], p, buffer.Length);
                if (n < 0 && Marshal.GetLastPInvokeError() != 11)
                {
                    Drop(fds[i]);
                    continue;
                }
                for (int at = 0; at + EventSize <= n; at += EventSize)
                    Handle(BitConverter.ToUInt16(buffer, at + 16), BitConverter.ToUInt16(buffer, at + 18), BitConverter.ToInt32(buffer, at + 20));
            }
        }
        lock (sync)
        {
            foreach (int fd in open.Values)
                Native.Close(fd);
            open.Clear();
        }
    }

    void Handle(ushort type, ushort code, int value)
    {
        if (type != KeyEvent || value == 2 || ScanCode(code) is not (not 0 and var scan))      // 2: a held key repeats
            return;
        int key = Keys.FromScanCode(scan);
        if (key < 0)
            return;
        bool isDown = value == 1;
        if (isDown && !down[key])
            pressed(key);
        else if (!isDown && down[key])
            released?.Invoke(key);
        down[key] = isDown;
    }

    /// <summary>Opens event nodes of the RT75 that came, forgets those that went.</summary>
    void Look()
    {
        const string Root = "/sys/class/input";
        var wanted = new List<string>();
        try
        {
            foreach (string node in Directory.GetDirectories(Root, "event*"))
            {
                string id = Path.Combine(node, "device", "id");
                if (Hex(Path.Combine(id, "vendor")) == Vendor && Products.Contains(Hex(Path.Combine(id, "product"))))
                    wanted.Add($"/dev/input/{Path.GetFileName(node)}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        string? problem = null;
        lock (sync)
        {
            foreach (string gone in open.Keys.Except(wanted).ToList())
            {
                Native.Close(open[gone]);
                open.Remove(gone);
            }
            foreach (string path in wanted.Where(p => !open.ContainsKey(p)))
            {
                int fd = Native.Open(path, Native.NonBlocking | Native.CloseOnExec);         // read only
                if (fd < 0)
                {
                    problem = $"The app may not read the RT75's key presses, so effects do not react to them. {LinuxHid.RuleHint}";
                    continue;
                }
                open[path] = fd;
                if (holding)
                    Native.Ioctl(fd, Grab, (byte*)1);
            }
        }
        Problem = problem;
    }

    void Drop(int fd)
    {
        lock (sync)
            foreach (var (path, f) in open.Where(p => p.Value == fd).ToList())
            {
                Native.Close(f);
                open.Remove(path);
            }
    }

    static ushort Hex(string file)
    {
        try { return ushort.TryParse(File.ReadAllText(file).Trim(), System.Globalization.NumberStyles.HexNumber, null, out ushort v) ? v : (ushort)0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>
    /// Linux key codes as the scan codes that Windows reports, which the rest of the app speaks (0xE0xx = extended). Up to F12 they are the
    /// same; beyond, they are listed. Windows reports Pause as 45 and Num Lock as E045.
    /// </summary>
    internal static int ScanCode(int code) => code switch
    {
        69 => 0xE045,                           // Num Lock
        >= 1 and <= 88 and not 84 => code,
        96 => 0xE01C, 97 => 0xE01D, 98 => 0xE035, 99 => 0xE037, 100 => 0xE038,         // pad Enter, right Ctrl, pad /, Print Screen, right Alt
        102 => 0xE047, 103 => 0xE048, 104 => 0xE049, 105 => 0xE04B, 106 => 0xE04D,     // Home, Up, Page Up, Left, Right
        107 => 0xE04F, 108 => 0xE050, 109 => 0xE051, 110 => 0xE052, 111 => 0xE053,     // End, Down, Page Down, Insert, Delete
        119 => 0x45,                            // Pause
        125 => 0xE05B, 126 => 0xE05C, 127 => 0xE05D,                                  // left and right Win, Menu
        >= 183 and <= 193 => 0x64 + code - 183, 194 => 0x76,                            // F13 to F24
        _ => 0
    };

    public void Dispose()
    {
        stop = true;
        thread.Join(1000);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PollFd { public int Fd; public short Events, Returned; }

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)] static extern int Poll(PollFd* fds, nuint count, int milliseconds);
}

/// <summary>The few calls into the C library the app itself needs.</summary>
static unsafe class Native
{
    public const int NonBlocking = 0x800, CloseOnExec = 0x80000;

    [DllImport("libc", EntryPoint = "open", SetLastError = true)] public static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "close", SetLastError = true)] public static extern int Close(int fd);
    [DllImport("libc", EntryPoint = "read", SetLastError = true)] public static extern nint Read(int fd, byte* buffer, nint count);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] public static extern int Ioctl(int fd, nuint request, byte* argument);
    [DllImport("libc", EntryPoint = "getuid")] public static extern uint UserId();
}
