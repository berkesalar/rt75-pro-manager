using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Rt75;

/// <summary>
/// Precise waiting, also while the window is minimised (Windows coarsens normal sleeping then). For use by one thread.
/// On Linux, normal sleeping is already precise to well under a millisecond.
/// </summary>
sealed class PreciseTimer : IDisposable
{
    readonly Waitable? windows;

    public PreciseTimer()
    {
        if (OperatingSystem.IsWindows())
            windows = new();
    }

    public void Wait(TimeSpan time)
    {
        if (time <= TimeSpan.Zero)
            return;
        if (windows is not null)
            windows.Wait(time);
        else
            Thread.Sleep(time);
    }

    public void Dispose() => windows?.Dispose();

    sealed class Waitable : WaitHandle
    {
        public Waitable()
        {
            SafeWaitHandle = new SafeWaitHandle(CreateWaitableTimerExW(0, 0, 2 /* high resolution */, 0x1F0003), true);
            if (SafeWaitHandle.IsInvalid)
                throw new Win32Exception();
        }

        public void Wait(TimeSpan time)
        {
            long due = -time.Ticks;
            if (due < 0 && SetWaitableTimer(SafeWaitHandle, in due, 0, 0, 0, false))
                WaitOne(1000);
        }
    }

    [DllImport("kernel32", SetLastError = true)]
    static extern nint CreateWaitableTimerExW(nint security, nint name, uint flags, uint access);
    [DllImport("kernel32")]
    static extern bool SetWaitableTimer(SafeHandle timer, in long due, int period, nint routine, nint argument, bool resume);
}
