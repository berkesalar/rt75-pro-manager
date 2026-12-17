using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Rt75.App;

/// <summary>
/// Tells which keys of the RT75 are pressed, whatever window is in front. Only the key's position is passed on, for the
/// effects; nothing is stored, and other keyboards are ignored.
/// </summary>
public sealed unsafe class KeyListener : IDisposable
{
    const int WmInput = 0xFF, HeaderSize = 24;
    static readonly string[] Ids = ["VID_3151&PID_5030", "VID_3151&PID_5038"];      // by cable and through the receiver
    readonly Action<int> pressed;
    readonly Action<int>? released;
    readonly Dictionary<nint, bool> isOurs = [];
    readonly bool[] down = new bool[Keys.All.Length];
    readonly Dispatcher dispatcher;

    /// <summary>Both are called on the listener's own thread.</summary>
    public KeyListener(Action<int> pressed, Action<int>? released = null)
    {
        (this.pressed, this.released) = (pressed, released);
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new HwndSource(new HwndSourceParameters("RT75 keys") { ParentWindow = -3, WindowStyle = 0 });   // message only
                window.AddHook(Hook);
                var keyboards = new RawInputDevice { Page = 1, Usage = 6, Flags = 0x100 /* also in the background */, Window = window.Handle };
                if (!RegisterRawInputDevices(in keyboards, 1, (uint)sizeof(RawInputDevice)))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }
            catch (Exception e) when (ready.TrySetException(e)) { }
        }) { IsBackground = true, Name = "Keys" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    nint Hook(nint window, int message, nint w, nint l, ref bool handled)
    {
        if (message != WmInput)
            return 0;
        byte* data = stackalloc byte[256];
        uint size = 256;
        if (GetRawInputData(l, 0x10000003, data, ref size, HeaderSize) is uint.MaxValue or < HeaderSize + 8 || *(uint*)data != 1)
            return 0;
        nint device = *(nint*)(data + 8);
        ushort code = *(ushort*)(data + HeaderSize), flags = *(ushort*)(data + HeaderSize + 2);
        if (!isOurs.TryGetValue(device, out bool ours))
            isOurs[device] = ours = NameOf(device) is var name && Ids.Any(id => name.Contains(id, StringComparison.OrdinalIgnoreCase));
        if (!ours)
            return 0;
        int key = Keys.FromScanCode(code | ((flags & 2) != 0 ? 0xE000 : 0));
        if (key < 0)
            return 0;
        bool isDown = (flags & 1) == 0;
        if (isDown && !down[key])               // a held key repeats
            pressed(key);
        else if (!isDown && down[key])
            released?.Invoke(key);
        down[key] = isDown;
        return 0;
    }

    static string NameOf(nint device)
    {
        uint length = 0;
        if (device == 0 || GetRawInputDeviceInfoW(device, 0x20000007, null, ref length) != 0 || length == 0)
            return "";
        var name = new char[length];
        fixed (char* p = name)
            return GetRawInputDeviceInfoW(device, 0x20000007, p, ref length) is uint.MaxValue or 0 ? "" : new(name);
    }

    public void Dispose() => dispatcher.InvokeShutdown();

    [StructLayout(LayoutKind.Sequential)]
    struct RawInputDevice { public ushort Page, Usage; public uint Flags; public nint Window; }

    [DllImport("user32", SetLastError = true)] static extern bool RegisterRawInputDevices(in RawInputDevice devices, uint count, uint size);
    [DllImport("user32")] static extern uint GetRawInputData(nint input, uint command, byte* data, ref uint size, uint headerSize);
    [DllImport("user32")] static extern uint GetRawInputDeviceInfoW(nint device, uint command, char* data, ref uint size);
}
