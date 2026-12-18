using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Rt75;

/// <summary>
/// The keyboard's interfaces on Linux, as /dev/hidraw nodes. One node is one USB interface and may hold several HID collections; each of
/// them is described here the way Windows describes it (usage page, usage, report lengths with the report ID), so that the rest of the app
/// chooses them by the same rules. Reading and writing the nodes needs the udev rule in app/Linux/70-rt75-pro.rules.
/// </summary>
public static class LinuxHid
{
    const ushort Vendor = 0x3151;
    public const string RuleHint = "Install the udev rule that comes with the app (70-rt75-pro.rules) and plug the keyboard in again.";

    /// <summary>One top-level collection of a hidraw node. Lengths include the report ID, as on Windows; 0 if there are no such reports.</summary>
    internal sealed record Collection(string Path, ushort Product, ushort Page, ushort Usage, ushort Input, ushort Output, ushort Feature, bool Numbered);

    /// <summary>The live colour interface of the wired keyboard (custom firmware only), or null.</summary>
    public static IReportPipe? OpenLive() =>
        Find(0x5030, page: 0xFF60, usage: 0x61, input: 33, output: 33, feature: 0) is { } c ? HidrawReportPipe.Open(c) : null;

    /// <summary>YUNZII's settings interface of the keyboard by cable, or null if it is not plugged in or not in wired mode.</summary>
    public static IFeaturePipe? OpenCable() => OpenFeatures(0x5030);

    /// <summary>The settings interface of the 2.4 GHz receiver, or null if it is not plugged in.</summary>
    public static IFeaturePipe? OpenReceiver() => OpenFeatures(0x5038);

    static IFeaturePipe? OpenFeatures(ushort product) =>
        Find(product, page: 0xFFFF, usage: 0x02, input: 0, output: 0, feature: 65) is { } c ? HidrawFeaturePipe.Open(c.Path) : null;

    static Collection? Find(ushort product, ushort page, ushort usage, ushort input, ushort output, ushort feature) =>
        Collections().FirstOrDefault(c => c.Product == product && (c.Page, c.Usage, c.Input, c.Output, c.Feature) == (page, usage, input, output, feature));

    /// <summary>Every collection of every device from this manufacturer, for the Flasher.</summary>
    public static IReadOnlyList<UsbPart> Parts() => [.. Collections().Select(c => new UsbPart(c.Product, c.Page, c.Feature, c.Path))];

    /// <summary>An RT75 or its receiver is plugged in, but this user may not use it: the udev rule is missing.</summary>
    public static bool Forbidden() => Collections().Select(c => c.Path).Distinct().Any(path => Native.Allowed(path, 6 /* read and write */) != 0);

    internal static IEnumerable<Collection> Collections()
    {
        const string Root = "/sys/class/hidraw";
        if (!Directory.Exists(Root))
            yield break;
        foreach (string node in Directory.GetDirectories(Root).Order(StringComparer.Ordinal))
        {
            string name = System.IO.Path.GetFileName(node);
            ushort product;
            byte[] descriptor;
            try
            {
                // HID_ID=0003:00003151:00005030 is bus, vendor and product.
                string? id = File.ReadLines(System.IO.Path.Combine(node, "device", "uevent")).FirstOrDefault(l => l.StartsWith("HID_ID=", StringComparison.Ordinal));
                if (id?[7..].Split(':') is not [_, var v, var p] || !uint.TryParse(v, NumberStyles.HexNumber, null, out uint vendor) || vendor != Vendor
                    || !uint.TryParse(p, NumberStyles.HexNumber, null, out uint pid))
                    continue;
                product = (ushort)pid;
                descriptor = ReadAll(System.IO.Path.Combine(node, "device", "report_descriptor"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }      // unplugged just now
            foreach (var c in Describe(descriptor))
                yield return c with { Path = $"/dev/{name}", Product = product };
        }
    }

    /// <summary>Sysfs claims a size of 4096 for every file and then gives less, which File.ReadAllBytes takes for an error.</summary>
    static byte[] ReadAll(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.None);
        using var copy = new MemoryStream();
        file.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>The top-level collections in a report descriptor, with what Windows would call their capabilities.</summary>
    internal static List<Collection> Describe(byte[] d)
    {
        var found = new List<(ushort Page, ushort Usage, Dictionary<(int Kind, byte Id), int> Bits)>();
        var globals = new Stack<(ushort Page, uint Size, uint Count, byte Id)>();
        ushort page = 0;
        uint size = 0, count = 0;
        byte id = 0;
        bool numbered = false;
        var usages = new List<uint>();
        int depth = 0;
        for (int i = 0; i < d.Length;)
        {
            byte prefix = d[i];
            if (prefix == 0xFE)                 // long item: never used for anything that matters here
            {
                if (i + 1 >= d.Length)
                    break;
                i += 3 + d[i + 1];
                continue;
            }
            int length = (prefix & 3) == 3 ? 4 : prefix & 3, type = (prefix >> 2) & 3, tag = prefix >> 4;
            if (i + 1 + length > d.Length)
                break;
            uint data = 0;
            for (int b = 0; b < length; b++)
                data |= (uint)d[i + 1 + b] << (8 * b);
            i += 1 + length;
            switch (type, tag)
            {
                case (0, 0xA):                  // collection
                    if (depth++ == 0)
                    {
                        uint first = usages.Count > 0 ? usages[0] : 0;
                        found.Add((length == 4 || first > 0xFFFF ? (ushort)(first >> 16) : page, (ushort)first, []));
                    }
                    usages.Clear();
                    break;
                case (0, 0xC):                  // end of a collection
                    depth = Math.Max(0, depth - 1);
                    usages.Clear();
                    break;
                case (0, 8 or 9 or 0xB):        // input, output, feature
                    if (found.Count > 0)
                    {
                        var bits = found[^1].Bits;
                        var key = (tag, id);
                        bits[key] = bits.GetValueOrDefault(key) + (int)(size * count);
                    }
                    usages.Clear();
                    break;
                case (1, 0): page = (ushort)data; break;
                case (1, 7): size = data; break;
                case (1, 8): (id, numbered) = ((byte)data, true); break;
                case (1, 9): count = data; break;
                case (1, 0xA): globals.Push((page, size, count, id)); break;
                case (1, 0xB):
                    if (globals.Count > 0)
                        (page, size, count, id) = globals.Pop();
                    break;
                case (2, 0):                    // usage; four bytes carry their own page
                    usages.Add(length == 4 ? data : (uint)page << 16 | (ushort)data);
                    break;
            }
        }
        ushort Length(Dictionary<(int Kind, byte Id), int> bits, int kind) =>
            bits.Where(b => b.Key.Kind == kind && b.Value > 0).Select(b => (b.Value + 7) / 8).DefaultIfEmpty(-1).Max() is var most and >= 0 ? (ushort)(most + 1) : (ushort)0;
        return [.. found.Select(c => new Collection("", 0, c.Page, c.Usage, Length(c.Bits, 8), Length(c.Bits, 9), Length(c.Bits, 0xB), numbered))];
    }
}

/// <summary>A hidraw node, opened for reading and writing.</summary>
sealed class HidrawHandle : SafeHandle
{
    HidrawHandle() : base(-1, true) { }
    public override bool IsInvalid => handle == -1;
    protected override bool ReleaseHandle() => Native.Close((int)handle) == 0;

    public int Fd => (int)handle;

    public static HidrawHandle Open(string path)
    {
        int fd = Native.Open(path, Native.ReadWrite | Native.NonBlocking | Native.CloseOnExec);
        if (fd < 0)
            throw Native.Error(Marshal.GetLastPInvokeError(), path);
        var h = new HidrawHandle();
        h.SetHandle(fd);
        return h;
    }
}

/// <summary>YUNZII's settings interface by feature reports: the keyboard's own by cable, or the receiver's.</summary>
public sealed unsafe class HidrawFeaturePipe : IFeaturePipe
{
    const int Length = 65;                      // report ID 0 comes first
    readonly HidrawHandle handle;

    HidrawFeaturePipe(HidrawHandle handle) => this.handle = handle;

    internal static HidrawFeaturePipe Open(string path) => new(HidrawHandle.Open(path));

    public void Set(ReadOnlySpan<byte> report)
    {
        var buffer = new byte[Length];
        report.CopyTo(buffer.AsSpan(1));
        Control(Native.SetFeature(Length), buffer);
    }

    public byte[] Get()
    {
        var buffer = new byte[Length];          // buffer[0] is the report ID asked for: 0
        Control(Native.GetFeature(Length), buffer);
        return buffer[1..];
    }

    void Control(nuint request, byte[] buffer)
    {
        bool added = false;
        handle.DangerousAddRef(ref added);
        try
        {
            fixed (byte* p = buffer)
                if (Native.Ioctl(handle.Fd, request, p) < 0)
                    throw Native.Error(Marshal.GetLastPInvokeError(), "");
        }
        finally { if (added) handle.DangerousRelease(); }
    }

    public void Dispose() => handle.Dispose();
}

/// <summary>The live colour interface: 32-byte input and output reports.</summary>
public sealed unsafe class HidrawReportPipe : IReportPipe
{
    const int Size = 32;
    readonly HidrawHandle handle;
    readonly bool numbered;

    HidrawReportPipe(HidrawHandle handle, bool numbered)
    {
        (this.handle, this.numbered) = (handle, numbered);
        byte* old = stackalloc byte[64];
        while (Native.Read(handle.Fd, old, 64) > 0) { }      // like HidD_FlushQueue: nothing from before
    }

    internal static HidrawReportPipe Open(LinuxHid.Collection c) => new(HidrawHandle.Open(c.Path), c.Numbered);

    /// <summary>For the Flasher, which finds its interface with Parts.</summary>
    internal static HidrawReportPipe Open(string path) =>
        new(HidrawHandle.Open(path), LinuxHid.Collections().FirstOrDefault(c => c.Path == path)?.Numbered ?? false);

    public void Write(ReadOnlySpan<byte> report)
    {
        var buffer = new byte[Size + 1];        // report ID 0 comes first
        report.CopyTo(buffer.AsSpan(1));
        fixed (byte* p = buffer)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                nint n = Native.Write(handle.Fd, p, buffer.Length);
                if (n == buffer.Length)
                    return;
                int error = Marshal.GetLastPInvokeError();
                if (n < 0 && error is Native.Again && clock.ElapsedMilliseconds < 500 && Native.Wait(handle.Fd, Native.Out, 50))
                    continue;
                throw n < 0 && error is not (Native.Again or Native.TimedOut) ? Native.Error(error, "") : new KeyboardException("The keyboard does not accept messages.");
            }
        }
    }

    public byte[]? Read(int milliseconds)
    {
        var buffer = new byte[64];
        var clock = Stopwatch.StartNew();
        fixed (byte* p = buffer)
            while (true)
            {
                int left = milliseconds - (int)clock.ElapsedMilliseconds;
                if (left < 0 || !Native.Wait(handle.Fd, Native.In, left))
                    return null;
                nint n = Native.Read(handle.Fd, p, buffer.Length);
                if (n < 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error == Native.Again)
                        continue;
                    throw Native.Error(error, "");
                }
                // Without report IDs the data comes alone; with them, its ID comes first. Only report 0 is ours.
                var data = numbered ? n == Size + 1 && buffer[0] == 0 ? buffer[1..(Size + 1)] : null : n == Size ? buffer[..Size] : null;
                if (data is not null)
                    return data;
            }
    }

    public void Dispose() => handle.Dispose();
}

/// <summary>What the Flasher needs, on Linux.</summary>
public sealed class LinuxUsb : IUsb
{
    readonly Stopwatch clock = Stopwatch.StartNew();

    public IReadOnlyList<UsbPart> List() => LinuxHid.Parts();
    public IFeaturePipe OpenFeatures(UsbPart part) => HidrawFeaturePipe.Open(part.Path);
    public IReportPipe OpenReports(UsbPart part) => HidrawReportPipe.Open(part.Path);
    public TimeSpan Now => clock.Elapsed;

    public void Sleep(TimeSpan time)
    {
        var end = clock.Elapsed + time;
        Thread.Sleep(time);
        while (clock.Elapsed < end)
            Thread.Sleep(1);
    }
}

static unsafe class Native
{
    public const int ReadWrite = 2, NonBlocking = 0x800, CloseOnExec = 0x80000;
    public const int Again = 11, Access = 13, NoDevice = 19, NoSuchFile = 2, Gone = 108, TimedOut = 110, Permission = 1, NoDeviceIo = 6;
    public const short In = 1, Out = 4;

    /// <summary>_IOC(_IOC_WRITE | _IOC_READ, 'H', number, length)</summary>
    static nuint Hid(int number, int length) => (nuint)(3u << 30 | (uint)length << 16 | (uint)'H' << 8 | (uint)number);
    public static nuint SetFeature(int length) => Hid(6, length);
    public static nuint GetFeature(int length) => Hid(7, length);

    /// <summary>Errors as the rest of the app expects them: IOException for anything that means "not there (any more)".</summary>
    public static Exception Error(int errno, string path) => errno switch
    {
        Access or Permission => new IOException($"No permission to use the keyboard{(path.Length > 0 ? $" ({path})" : "")}. {LinuxHid.RuleHint}"),
        NoSuchFile or NoDevice or NoDeviceIo or Gone => new IOException("The keyboard is gone."),
        TimedOut => new IOException("The keyboard did not answer in time."),
        _ => new IOException($"{Marshal.GetPInvokeErrorMessage(errno)} (error {errno})")
    };

    /// <summary>Whether the file can be read (In) or written (Out) within this time.</summary>
    public static bool Wait(int fd, short events, int milliseconds)
    {
        var p = new PollFd { Fd = fd, Events = events };
        int n = Poll(&p, 1, milliseconds);
        if (n < 0)
            return Marshal.GetLastPInvokeError() == 4;      // interrupted: let the caller look again
        if ((p.Returned & 0x18) != 0)           // POLLERR, POLLHUP: unplugged
            throw new IOException("The keyboard is gone.");
        return n > 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PollFd { public int Fd; public short Events, Returned; }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)] public static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "close", SetLastError = true)] public static extern int Close(int fd);
    [DllImport("libc", EntryPoint = "read", SetLastError = true)] public static extern nint Read(int fd, byte* buffer, nint count);
    [DllImport("libc", EntryPoint = "write", SetLastError = true)] public static extern nint Write(int fd, byte* buffer, nint count);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] public static extern int Ioctl(int fd, nuint request, byte* argument);
    [DllImport("libc", EntryPoint = "access", SetLastError = true)] public static extern int Allowed([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
    [DllImport("libc", EntryPoint = "poll", SetLastError = true)] static extern int Poll(PollFd* fds, nuint count, int milliseconds);
}
