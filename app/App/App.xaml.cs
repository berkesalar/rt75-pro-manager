using System.IO;
using System.Windows;

namespace Rt75.App;

public partial class App : Application
{
    Mutex? single;
    EventWaitHandle? reveal;
    Player? player;
    RadioPlayer? radio;
    KeyListener? listener;
    TrayIcon? tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Still the old name of the app, so that it never runs together with the version from before it was renamed.
        reveal = new(false, EventResetMode.AutoReset, "RT75 Lighting open window");
        single = new(true, "RT75 Lighting", out bool first);
        if (!first)
        {
            reveal.Set();               // the app that is already running opens its window
            Shutdown();
            return;
        }
        // Next to the program, so the whole app stays in one folder: it is portable.
        if (!Writable(AppContext.BaseDirectory))
        {
            MessageBox.Show($"{Rows.AppName} keeps its files in its own folder, and cannot write there:\n{AppContext.BaseDirectory}\n\n"
                + "Move it into a folder of your own, for example in Documents, and start it from there.", Rows.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }
        var store = new LayerStore(AppContext.BaseDirectory);
        TakeOver(store);
        var stack = new LayerStack();
        stack.Layers.AddRange(LoadLayers(store));
        player = new(stack, HidPipe.Open);
        var link = new LinkWatch(HidFeaturePipe.OpenCable, HidFeaturePipe.OpenReceiver);
        radio = new(player.Latest, HidFeaturePipe.OpenReceiver, () => link.Now);
        var window = new MainWindow(stack, player, radio, store, new(stack, store, LoadSettings(store), link.Open), link) { Usb = () => new WindowsUsb() };
        listener = new(key => { stack.KeyPressed(key); link.Heard(); window.KeyPressed(key); });
        tray = new(window, () => { if (window.MayQuit) { window.Quitting = true; Shutdown(); } });
        window.Hidden += tray.SayStillRunning;
        SessionEnding += (_, e) => { if (window.ChangesFirmware) e.Cancel = true; else window.Quitting = true; };
        ThreadPool.RegisterWaitForSingleObject(reveal, (_, _) => Dispatcher.BeginInvoke(window.Reveal), null, -1, false);
        if (!e.Args.Contains(Autostart.Argument))
            window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        listener?.Dispose();
        radio?.Dispose();
        player?.Dispose();
        single?.Dispose();
        base.OnExit(e);
    }

    static bool Writable(string folder)
    {
        try
        {
            string test = Path.Combine(folder, $".write-test-{Environment.ProcessId}");
            File.WriteAllText(test, "");
            File.Delete(test);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Before 2026-12-17 the app was called RT75 Pro Studio, and before that RT75 Lighting, each in a folder of that name. If one of these is next
    /// to this app's folder and this one has no layers yet, the user's files are copied from there. The old folder stays as it was.
    /// "Start with Windows" under an old name always moves to this app.
    /// </summary>
    static void TakeOver(LayerStore store)
    {
        try { Autostart.TakeOver(); }           // also when the old folder is gone
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        string here = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (Path.GetDirectoryName(here) is not { } parent)
            return;
        foreach (string old in new[] { "RT75 Pro Studio", "RT75 Lighting" }.Select(name => Path.Combine(parent, name)).Where(Directory.Exists))
            try
            {
                if (Path.GetFullPath(old) == Path.GetFullPath(here) || !store.TakeOver(old))
                    continue;
                string official = Path.Combine(old, "firmware", Firmware.OfficialFile), mine = Path.Combine(here, "firmware", Firmware.OfficialFile);
                if (File.Exists(official) && !File.Exists(mine))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
                    File.Copy(official, mine);
                }
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                MessageBox.Show($"Not everything from the folder \"{Path.GetFileName(old)}\" could be copied. It is all still there.\n\n{e.Message}", Rows.AppName);
                return;
            }
    }

    static AppSettings LoadSettings(LayerStore store)
    {
        try { return store.LoadSettings(); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"{e.Message}\n\nAutomatic switching is off and has no programs.", Rows.AppName);
            return new();
        }
    }

    static List<Layer> LoadLayers(LayerStore store)
    {
        try { return store.Load() ?? LayerStack.Default(); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"{e.Message}\n\nStarting with the standard layers.", Rows.AppName);
            return LayerStack.Default();
        }
    }
}
