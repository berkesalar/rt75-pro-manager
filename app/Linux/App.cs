using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Rt75.Linux;

static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        using var single = SingleInstance.Claim();
        if (single is null)
            return 0;                           // the copy that runs already opens its window
        App.Single = single;
        return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}

public sealed class App : Application
{
    internal static SingleInstance? Single;
    Player? player;
    RadioPlayer? radio;
    KeyListener? listener;
    FrontWindow? front;
    Tray? tray;
    PosixSignalRegistration[] signals = [];

    /// <summary>The app's icon, for its windows and the tray.</summary>
    public static WindowIcon? Icon => icon ??= typeof(App).Assembly.GetManifestResourceStream("app.ico") is { } s ? new WindowIcon(s) : null;
    static WindowIcon? icon;

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://rt75-pro-manager/")) { Source = new Uri("avares://Avalonia.Controls.ColorPicker/Themes/Fluent/Fluent.xaml") });
        Name = Rows.AppName;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            Start(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Where the app keeps its files: next to the program if it may write there, so that it is portable as on Windows; otherwise in
    /// ~/.local/share/rt75-pro-manager.
    /// </summary>
    static string Folder()
    {
        string here = AppContext.BaseDirectory;
        if (Writable(here) && !here.StartsWith("/usr/", StringComparison.Ordinal) && !here.StartsWith("/opt/", StringComparison.Ordinal))
            return here;
        string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        string folder = Path.Combine(data, "rt75-pro-manager");
        Directory.CreateDirectory(folder);
        return folder;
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

    void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        string folder = Folder();
        var store = new LayerStore(folder);
        var stack = new LayerStack();
        var problems = new List<string>();
        stack.Layers.AddRange(LoadLayers(store, problems));
        player = new(stack, LinuxHid.OpenLive);
        var link = new LinkWatch(LinuxHid.OpenCable, LinuxHid.OpenReceiver);
        radio = new(player.Latest, LinuxHid.OpenReceiver, () => link.Now);
        front = new FrontWindow();
        var switcher = new AutoSwitcher(stack, store, LoadSettings(store, problems), link.Open, front);
        MainWindow? window = null;
        listener = new(key => { stack.KeyPressed(key); link.Heard(); window?.KeyPressed(key); });
        window = new MainWindow(stack, player, radio, store, switcher, link, listener, folder) { Usb = () => new LinuxUsb() };
        void Quit()
        {
            if (!window.MayQuit)
                return;
            window.Quitting = true;
            window.Close();
            desktop.Shutdown();
        }
        tray = new(window, Quit);
        window.Hidden += () => Notify.Show("Still running", "The lighting keeps going. Choose Quit in the menu of the tray icon to stop it.");
        desktop.ShutdownRequested += (_, e) => { if (window.ChangesFirmware) e.Cancel = true; else window.Quitting = true; };
        desktop.Exit += (_, _) => Stop();
        // Logging out, kill and Ctrl+C end the app properly: KWin forgets its script, the keyboard's last picture stays. Not while firmware is written.
        signals = [.. new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP }.Select(signal => PosixSignalRegistration.Create(signal, context =>
        {
            context.Cancel = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (window.ChangesFirmware)
                    return;
                window.Quitting = true;
                window.Close();
                desktop.Shutdown();
            });
        }))];
        Single?.Listen(() => Dispatcher.UIThread.Post(window.Reveal));
        if (!desktop.Args!.Contains(Autostart.Argument))
            window.Show();
        foreach (string problem in problems)
            _ = Dialogs.Tell(problem);
    }

    void Stop()
    {
        foreach (var signal in signals)
            signal.Dispose();
        foreach (var part in new IDisposable?[] { tray, listener, front, radio, player })
            try { part?.Dispose(); }
            catch (Exception e) { Console.Error.WriteLine(e); }     // the others still have to stop
    }

    static AppSettings LoadSettings(LayerStore store, List<string> problems)
    {
        try { return store.LoadSettings(); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            problems.Add($"{e.Message}\n\nAutomatic switching is off and has no programs.");
            return new();
        }
    }

    static List<Layer> LoadLayers(LayerStore store, List<string> problems)
    {
        try { return store.Load() ?? LayerStack.Default(); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            problems.Add($"{e.Message}\n\nStarting with the standard layers.");
            return LayerStack.Default();
        }
    }
}

/// <summary>The icon in the tray. Its menu follows the presets and the pause.</summary>
sealed class Tray : IDisposable
{
    readonly TrayIcon icon;
    readonly MainWindow window;
    readonly Action quit;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    string shown = "";

    public Tray(MainWindow window, Action quit)
    {
        (this.window, this.quit) = (window, quit);
        icon = new() { Icon = App.Icon, ToolTipText = Rows.AppName, IsVisible = true };
        icon.Clicked += (_, _) => window.Reveal();
        window.LinkChanged += () => icon.ToolTipText = $"{Rows.AppName}\n{LinkBadge.Describe(window.LinkNow)}".Trim();
        TrayIcon.SetIcons(Application.Current!, [icon]);
        Fill();
        timer.Tick += (_, _) => Fill();
        timer.Start();
    }

    /// <summary>Makes the menu anew when something in it changed.</summary>
    void Fill()
    {
        var names = window.PresetNames;
        string now = $"{window.IsPaused}|{string.Join("|", names)}";
        if (now == shown)
            return;
        shown = now;
        var menu = new NativeMenu();
        Add(menu, "Open", window.Reveal);
        var presets = new NativeMenuItem("Presets") { IsEnabled = names.Count > 0 };
        if (names.Count > 0)
        {
            presets.Menu = new NativeMenu();
            foreach (string name in names)
                Add(presets.Menu, name.Replace("_", "__"), () => window.UsePreset(name));
        }
        menu.Items.Add(presets);
        Add(menu, window.IsPaused ? "Resume" : "Pause", () => { window.TogglePause(); Fill(); });
        menu.Items.Add(new NativeMenuItemSeparator());
        Add(menu, "Quit", quit);
        icon.Menu = menu;
    }

    static void Add(NativeMenu menu, string text, Action action)
    {
        var item = new NativeMenuItem(text);
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    public void Dispose()
    {
        timer.Stop();
        icon.IsVisible = false;
        icon.Dispose();
    }
}
