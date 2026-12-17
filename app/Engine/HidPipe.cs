using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Rt75;

/// <summary>The wired RT75 PRO's live colour interface: USB 3151:5030, usage page FF60, usage 61.</summary>
public sealed unsafe class HidPipe : IReportPipe
{
    /// <summary>USB product IDs: the keyboard by cable, and its 2.4 GHz receiver.</summary>
    internal const string Cable = "5030", Receiver = "5038";
    const uint ReadWrite = 0xC0000000, ShareAll = 3, OpenExisting = 3, Overlapped = 0x40000000;
    readonly FileStream stream;

    HidPipe(SafeFileHandle handle)
    {
        HidD_FlushQueue(handle);
        stream = new(handle, FileAccess.ReadWrite, 0, isAsync: true);
    }

    /// <summary>Null if the keyboard is not plugged in or does not have the live colthe custom firmware.</summary>
    public static HidPipe? Open()
    {
        var handle = OpenPart(Cable, page: 0xFF60, usage: 0x61, input: 33, output: 33, feature: 0, Overlapped);
        return handle is null ? null : new(handle);
    }

    /// <summary>Opens the part of the device with this description (lengths include the report ID), or null if it is not there.</summary>
    internal static SafeFileHandle? OpenPart(string product, ushort page, ushort usage, ushort input, ushort output, ushort feature, uint flags)
    {
        foreach (string path in Paths())
        {
            if (path.Contains($"vid_3151&pid_{product}", StringComparison.OrdinalIgnoreCase) && Describe(path).AsSpan().SequenceEqual([usage, page, input, output, feature]))
                return OpenPath(path, flags);
        }
        return null;
    }

    internal static SafeFileHandle OpenPath(string path, uint flags)
    {
        var handle = CreateFileW(path, ReadWrite, ShareAll, 0, OpenExisting, flags, 0);
        return handle.IsInvalid ? throw new Win32Exception(Marshal.GetLastPInvokeError()) : handle;
    }

    /// <summary>For the Flasher, which finds its interface with Parts.</summary>
    internal static HidPipe Open(string path) => new(OpenPath(path, Overlapped));

    /// <summary>Every interface of every device from this manufacturer. Opens them for their description only.</summary>
    internal static IReadOnlyList<UsbPart> Parts()
    {
        const string Maker = "vid_3151&pid_";
        var parts = new List<UsbPart>();
        foreach (string path in Paths())
            if (path.IndexOf(Maker, StringComparison.OrdinalIgnoreCase) is >= 0 and var at && Describe(path) is [_, var page, _, _, var feature]
                && ushort.TryParse(path.AsSpan(at + Maker.Length, 4), System.Globalization.NumberStyles.HexNumber, null, out ushort product))
                parts.Add(new(product, page, feature, path));
        return parts;
    }

    public void Write(ReadOnlySpan<byte> report)
    {
        var buffer = new byte[33];              // report ID 0 comes first
        report.CopyTo(buffer.AsSpan(1));
        using var limit = new CancellationTokenSource(500);
        try { stream.WriteAsync(buffer, limit.Token).AsTask().GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { throw new KeyboardException("The keyboard does not accept messages."); }
    }

    public byte[]? Read(int milliseconds)
    {
        var buffer = new byte[33];
        using var limit = new CancellationTokenSource(milliseconds);
        try { return stream.ReadAsync(buffer, limit.Token).AsTask().GetAwaiter().GetResult() == 33 ? buffer[1..] : null; }
        catch (OperationCanceledException) { return null; }
    }

    public void Dispose() => stream.Dispose();

    /// <summary>Usage, page, input, output and feature length; null if it does not tell.</summary>
    static ushort[]? Describe(string path)
    {
        using var handle = CreateFileW(path, 0, ShareAll, 0, OpenExisting, 0, 0);       // description only
        if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out nint data))
            return null;
        ushort* caps = stackalloc ushort[32];   // HIDP_CAPS: usage, page, input, output and feature length, ...
        HidP_GetCaps(data, caps);
        HidD_FreePreparsedData(data);
        return new ReadOnlySpan<ushort>(caps, 5).ToArray();
    }

    static string[] Paths()
    {
        HidD_GetHidGuid(out var hid);
        if (CM_Get_Device_Interface_List_SizeW(out uint length, hid, null, 0) != 0 || length < 2)
            return [];
        var buffer = new char[length];
        fixed (char* p = buffer)
            if (CM_Get_Device_Interface_ListW(hid, null, p, length, 0) != 0)
                return [];                      // something was plugged in meanwhile; the caller tries again
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint how, uint flags, nint template);
    [DllImport("hid")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid")] static extern byte HidD_FlushQueue(SafeFileHandle handle);
    [DllImport("hid")][return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint data);
    [DllImport("hid")] static extern byte HidD_FreePreparsedData(nint data);
    [DllImport("hid")] static extern int HidP_GetCaps(nint data, ushort* caps);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)]
    static extern uint CM_Get_Device_Interface_List_SizeW(out uint length, in Guid guid, string? device, uint flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)]
    static extern uint CM_Get_Device_Interface_ListW(in Guid guid, string? device, char* buffer, uint length, uint flags);
}
