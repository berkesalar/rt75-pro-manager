using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Rt75;

/// <summary>YUNZII's settings interface, usage page FFFF, usage 02: the RT75 PRO's own by cable, or the one of its 2.4 GHz receiver.</summary>
public sealed class HidFeaturePipe : IFeaturePipe
{
    const int Length = 65;                      // report ID 0 comes first
    readonly SafeFileHandle handle;

    HidFeaturePipe(SafeFileHandle handle) => this.handle = handle;

    /// <summary>The keyboard by cable. Null if it is not plugged in or not in wired mode.</summary>
    public static HidFeaturePipe? OpenCable() => OpenProduct(HidPipe.Cable);

    /// <summary>The receiver, which needs a ReceiverPipe to reach the keyboard. Null if it is not plugged in.</summary>
    public static HidFeaturePipe? OpenReceiver() => OpenProduct(HidPipe.Receiver);

    /// <summary>For the Flasher, which finds its interface with HidPipe.Parts.</summary>
    internal static HidFeaturePipe Open(string path) => new(HidPipe.OpenPath(path, flags: 0));

    static HidFeaturePipe? OpenProduct(string product)
    {
        var handle = HidPipe.OpenPart(product, page: 0xFFFF, usage: 0x02, input: 0, output: 0, feature: Length, flags: 0);
        return handle is null ? null : new(handle);
    }

    public void Set(ReadOnlySpan<byte> report)
    {
        var buffer = new byte[Length];
        report.CopyTo(buffer.AsSpan(1));
        if (!HidD_SetFeature(handle, buffer, Length))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    public byte[] Get()
    {
        var buffer = new byte[Length];
        if (!HidD_GetFeature(handle, buffer, Length))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        return buffer[1..];
    }

    public void Dispose() => handle.Dispose();

    [DllImport("hid", SetLastError = true)][return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_SetFeature(SafeFileHandle handle, byte[] buffer, int length);
    [DllImport("hid", SetLastError = true)][return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetFeature(SafeFileHandle handle, byte[] buffer, int length);
}
