using System.Diagnostics;

namespace Rt75;

/// <summary>The real thing.</summary>
public sealed class WindowsUsb : IUsb
{
    readonly Stopwatch clock = Stopwatch.StartNew();

    public IReadOnlyList<UsbPart> List() => HidPipe.Parts();
    public IFeaturePipe OpenFeatures(UsbPart part) => HidFeaturePipe.Open(part.Path);
    public IReportPipe OpenReports(UsbPart part) => HidPipe.Open(part.Path);
    public TimeSpan Now => clock.Elapsed;

    public void Sleep(TimeSpan time)
    {
        var end = clock.Elapsed + time;
        Thread.Sleep(time);
        while (clock.Elapsed < end)             // Windows may wake us a little early
            Thread.Sleep(1);
    }
}
