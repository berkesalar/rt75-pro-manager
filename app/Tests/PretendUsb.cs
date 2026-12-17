using System.Diagnostics;
using System.IO;
using Rt75;

/// <summary>
/// An RT75 PRO on the cable whose firmware can be changed, for the Firmware tab: normal mode, update mode, and the custom firmware on trial with its
/// watchdog. Time runs faster. The thorough tests of the Flasher run against the real bootloader code (analysis/run_tests.sh app).
/// </summary>
public sealed class PretendUsb : IUsb
{
    enum Mode { Normal, Update, Gone }
    const double Speed = 12;
    static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(26);

    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly List<byte> received = [];
    Mode mode = Mode.Normal;
    int expected;
    byte[] buffer = new byte[64], reply = new byte[32];
    TimeSpan watchdog = TimeSpan.MaxValue, confirmedAt = TimeSpan.MaxValue, startsAt = TimeSpan.MaxValue;

    public bool Ours, OnTrial, WrongDevice, Missing;
    public byte Version = 6;
    /// <summary>The custom firmware never brings up the live colours.</summary>
    public bool Broken;
    public int Erased, Painted;
    /// <summary>Waits here in the middle of a transfer.</summary>
    public readonly ManualResetEventSlim Go = new(true);
    /// <summary>The program is gone, and with it the settings.</summary>
    public event Action? WasErased;

    public bool InUpdateMode { get => mode == Mode.Update; set => mode = value ? Mode.Update : Mode.Normal; }

    public TimeSpan Now => clock.Elapsed * Speed;
    public void Sleep(TimeSpan time)
    {
        if (time >= TimeSpan.FromMilliseconds(50))      // the pause after every packet would take longer here than in reality
            Thread.Sleep(time / Speed);
    }

    public IReadOnlyList<UsbPart> List()
    {
        if (Now > startsAt)
            (mode, startsAt) = (Mode.Normal, TimeSpan.MaxValue);
        if (Now > watchdog)                     // nobody kept the trial going
            (mode, watchdog, OnTrial, Ours) = (Mode.Update, TimeSpan.MaxValue, false, false);
        if (Now > confirmedAt)
            (confirmedAt, watchdog, OnTrial) = (TimeSpan.MaxValue, TimeSpan.MaxValue, false);
        return Missing ? [] : mode switch
        {
            Mode.Update => [new(0x502A, 0xFF01, 65, "update")],
            Mode.Normal => [new(0x5030, 1, 0, "keys"), new(0x5030, 0xFFFF, 65, "settings"), .. Ours && !Broken ? [new(0x5030, 0xFF60, 0, "live")] : Array.Empty<UsbPart>()],
            _ => []
        };
    }

    public IFeaturePipe OpenFeatures(UsbPart part) => Open(part);
    public IReportPipe OpenReports(UsbPart part) => Open(part);
    Pipe Open(UsbPart part) => List().Contains(part) ? new(this, part) : throw new IOException("gone");

    sealed class Pipe(PretendUsb usb, UsbPart part) : IFeaturePipe, IReportPipe
    {
        void Check() { if (!usb.List().Contains(part)) throw new IOException("gone"); }
        public void Set(ReadOnlySpan<byte> report) { Check(); usb.Settings(report.ToArray(), part.Product == 0x502A); }
        public byte[] Get() { Check(); return [.. usb.buffer]; }
        public void Write(ReadOnlySpan<byte> report) { Check(); usb.Live(report.ToArray()); }
        public byte[]? Read(int milliseconds) { Check(); return [.. usb.reply]; }
        public void Dispose() { }
    }

    void Settings(byte[] p, bool update)
    {
        if (p.Length != 64)
            throw new Exception("Wrong length.");
        if (!update)
        {
            if ((byte)p[..8].Sum(b => b) != 0xFF)
                throw new Exception($"Malformed: {Convert.ToHexString(p)}");
            buffer = p;
            switch (p[0], p[1])
            {
                case (0x8F, 0): (buffer[1], buffer[2], buffer[7], buffer[8]) = ((byte)(WrongDevice ? 0x32 : 0x31), 0x0B, 0x11, 0x05); break;
                case (0xEB, 0):
                    if (Ours && Version >= 5)
                        (buffer[1], buffer[2], buffer[3], buffer[4]) = (1, 0xA5, 64, (byte)(Version >= 6 ? 12 : 4));
                    break;
                case (0xC5, 0x3A): break;
                case (0x7F, 0x55):
                    (mode, Ours, OnTrial, watchdog) = (Mode.Update, false, false, TimeSpan.MaxValue);
                    Erased++;
                    WasErased?.Invoke();
                    break;
                default: throw new Exception($"The app sent {Convert.ToHexString(p)}");
            }
            return;
        }
        if (expected > 0)
        {
            received.AddRange(p);
            expected--;
            if (expected == 1000)
                Go.Wait();
            return;
        }
        buffer = new byte[64];
        (buffer[0], buffer[1]) = (0xAB, p[1]);
        switch (p[0], p[1])
        {
            case (0xBA, 0xFF): break;
            case (0xBA, 0xC0):
                received.Clear();
                expected = p[2] | p[3] << 8;
                (buffer[2], buffer[3]) = (p[2], p[3]);
                break;
            case (0xBA, 0xC2):
                int sum = received.Sum(b => b) & 0xFFFFFF;
                if (sum != (p[4] | p[5] << 8 | p[6] << 16))
                    return;
                (buffer[4], buffer[5], buffer[6], buffer[7]) = (0x55, p[4], p[5], p[6]);
                Ours = received.Count < 0x22000 && received.Count > 0x1ED00;      // ours is longer, with its code after the official program
                OnTrial = Ours;
                watchdog = Ours ? Now + Watchdog : TimeSpan.MaxValue;
                // It restarts only after the answer was fetched.
                startsAt = Now + TimeSpan.FromSeconds(0.3);
                break;
            default: throw new Exception($"The app sent {Convert.ToHexString(p)} in update mode");
        }
    }

    void Live(byte[] p)
    {
        reply = [.. p];
        switch (p[0])
        {
            case 0x7E:
                if (p[4] is 1 or 2 && OnTrial)
                    watchdog = Now + Watchdog;
                if (p[4] == 2)
                    confirmedAt = Now + TimeSpan.FromSeconds(1);
                reply[5] = (byte)(OnTrial && p[4] != 2 ? 1 : 2);
                break;
            case 1: (reply[2], reply[3]) = (9, 0); break;
            case 0xFE: reply[12] = 1; break;
            case 8: (reply[2], reply[3]) = (81, 0); break;
            case 7 when p[1] == 0x42: Painted++; break;
            case 7 when p[1] == 0x41: break;
            default: throw new Exception($"The app sent {Convert.ToHexString(p)}");
        }
    }
}
