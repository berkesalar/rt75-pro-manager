using System.Globalization;
using Rt75;

// Runs the app's Flasher against the emulated keyboard. analysis/emulator/test_flash.py starts this and is the USB port, the clock and the user:
// every line written here is a question to it, and it answers with one line. Never touches real hardware.
//   FlashTest <install|restore|look|update|write-ours|write-official> <official firmware> <the custom firmware>

string Ask(string question)
{
    Console.Out.WriteLine(question);
    Console.Out.Flush();
    string answer = Console.In.ReadLine() ?? throw new InvalidOperationException("The test is gone.");
    return answer == "gone" ? throw new IOException("gone") : answer;
}

var screen = new Screen(Ask);
string result;
try
{
    var official = Firmware.Load(args[1], official: true);
    var flasher = new Flasher(new Usb(Ask), screen, official);
    switch (args[0])
    {
        case "install": result = $"RESULT {flasher.Install(Firmware.Load(args[2], official: false))}"; break;
        case "restore": flasher.Restore(); result = "RESULT True"; break;
        case "look": result = $"RESULT {flasher.Look()}"; break;
        case "update":
            if (!flasher.IsInUpdateMode())
                flasher.EnterUpdate();
            result = "RESULT True";
            break;
        case "write-ours": flasher.Write(Firmware.Load(args[2], official: false)); result = "RESULT True"; break;
        case "write-official": flasher.Write(official); result = "RESULT True"; break;
        default: return 1;
    }
}
catch (KeyboardException e) { result = $"PROBLEM {e.Message}"; }
catch (IOException e) { result = $"DROPPED {e.Message}"; }
Console.WriteLine(result.ReplaceLineEndings(" "));
return 0;

sealed class Usb(Func<string, string> ask) : IUsb
{
    static readonly CultureInfo Plain = CultureInfo.InvariantCulture;
    public TimeSpan Now => TimeSpan.FromSeconds(double.Parse(ask("NOW"), Plain));
    public void Sleep(TimeSpan time) => ask($"SLEEP {time.TotalSeconds.ToString(Plain)}");

    public IReadOnlyList<UsbPart> List() => [.. ask("LIST").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split(','))
        .Select(p => new UsbPart(ushort.Parse(p[0]), ushort.Parse(p[1]), ushort.Parse(p[2]), p[3]))];

    public IFeaturePipe OpenFeatures(UsbPart part) => Open(part);
    public IReportPipe OpenReports(UsbPart part) => Open(part);

    Pipe Open(UsbPart part)
    {
        ask($"OPEN {part.Path}");
        return new(ask, part.Path);
    }

    sealed class Pipe(Func<string, string> ask, string path) : IFeaturePipe, IReportPipe
    {
        public void Set(ReadOnlySpan<byte> report) => ask($"SET {path} {Convert.ToHexString(report)}");
        public byte[] Get() => Convert.FromHexString(ask($"GET {path}"));
        public void Write(ReadOnlySpan<byte> report) => ask($"WRITE {path} {Convert.ToHexString(report)}");
        public byte[]? Read(int milliseconds) => ask($"READ {path}") is var r && r == "none" ? null : Convert.FromHexString(r);
        public void Dispose() { }
    }
}

sealed class Screen(Func<string, string> ask) : IFlashScreen
{
    public void Say(string text) => ask($"SAY {text}");
    public void Progress(double part) { }
    public void Ask() => ask("ASK");
    public bool? Answer => ask("ANSWER") switch { "yes" => true, "no" => false, _ => null };
}
