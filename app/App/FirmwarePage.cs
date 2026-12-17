using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static Rt75.App.Rows;

namespace Rt75.App;

/// <summary>
/// Changes the keyboard's firmware: the custom firmware, or YUNZII's official one. The custom firmware is made from YUNZII's file, which the
/// user gives the app once. The Flasher does the work; this page asks first, keeps
/// everything else away from the keyboard meanwhile, and saves the user's profiles before and puts them back after.
/// </summary>
public sealed class FirmwarePage : DockPanel
{
    static readonly string[] Disturbers = ["OpenRGB", "iot_driver", "iot-driver", "ry_upgrade"];

    readonly StackPanel start = new() { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 16, 0) };
    readonly StackPanel work = new() { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    readonly TextBlock found = Text(), result = Text(), file = Text();
    readonly Button choose = new() { Content = "Choose YUNZII's file...", Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
    readonly Button again = new() { Content = "Look again", Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
    readonly Button install = new() { Margin = new(0, 0, 0, 10) }, restore = new() { Content = "Write the official firmware...", Margin = new(0, 0, 0, 10) };
    readonly CheckBox keep = new() { Content = "Save my profiles on this PC first, and put them back afterwards", IsChecked = true, Margin = new(0, 0, 0, 6) };
    readonly TextBlock title = Heading(""), doing = Text(), steps = Text();
    readonly ProgressBar bar = new() { Height = 6, Margin = new(0, 12, 0, 12), Maximum = 1 };
    readonly StackPanel question;
    readonly Button no = new() { Content = "No, put the official firmware back", HorizontalAlignment = HorizontalAlignment.Left };

    InstalledFirmware? installed;
    bool looking;
    volatile bool asking, sawO;
    /// <summary>0 as long as there is none, 1 yes, 2 no.</summary>
    volatile int answer;

    /// <summary>Reaches the keyboard for changing its firmware. Not set means never.</summary>
    public Func<IUsb>? Usb { get; set; }
    /// <summary>Finds the keyboard's settings interface.</summary>
    public Func<IFeaturePipe?> Open { get; set; } = () => null;
    public LayerStore? Store { get; set; }
    /// <summary>Where YUNZII's firmware is kept.</summary>
    public string Folder { get; set; } = Path.Combine(AppContext.BaseDirectory, "firmware");
    /// <summary>Asks the user for YUNZII's file. Tests replace it.</summary>
    public Func<string?> ChooseFile { get; set; } = () =>
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "YUNZII's firmware: the zip file RT75PRO UPGRADE 251211, or the file x1 in it",
            Filter = "YUNZII's updater or firmware|*.zip;x1;*.bin|All files|*.*"
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    };
    /// <summary>Names of running programs that may talk to the keyboard. Tests replace it.</summary>
    public Func<IReadOnlyList<string>> Running { get; set; } = () => [.. Disturbers.Where(IsRunning)];
    /// <summary>Keeps the rest of the app away from the keyboard, or lets it back.</summary>
    public Func<bool, Task> Reserve { get; set; } = _ => Task.CompletedTask;
    /// <summary>The keyboard starts over, or has other key functions than before.</summary>
    public event Action? KeysChanged;

    /// <summary>The app must not end now.</summary>
    public bool Busy { get; private set; }

    static TextBlock Text() => new() { TextWrapping = TextWrapping.Wrap };

    static bool IsRunning(string name)
    {
        var hits = Process.GetProcessesByName(name);
        foreach (var p in hits)
            p.Dispose();
        return hits.Length > 0;
    }

    public FirmwarePage()
    {
        AutomationProperties.SetLiveSetting(found, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(doing, AutomationLiveSetting.Assertive);
        AutomationProperties.SetName(bar, "Progress");
        found.VerticalAlignment = VerticalAlignment.Center;
        result.Margin = new(0, 0, 0, 16);
        result.Visibility = Visibility.Collapsed;
        install.HorizontalAlignment = restore.HorizontalAlignment = HorizontalAlignment.Left;
        start.Children.Add(Heading("Firmware of the keyboard"));
        start.Children.Add(result);
        start.Children.Add(new DockPanel { Margin = new(0, 0, 0, 6), Children = { Docked(Dock.Right, choose), file } });
        var where = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new(0, 0, 0, 16) };
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("yunzii.com/pages/manuals")) { NavigateUri = new(Manuals) };
        link.RequestNavigate += (_, e) => Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        where.Inlines.AddRange(new System.Windows.Documents.Inline[] { new System.Windows.Documents.Run("YUNZII's updater \"RT75PRO UPGRADE 251211\" is on "), link,
            new System.Windows.Documents.Run(", under RT75 PRO, \"Update/Refresh Firmware\". Choose the zip file as you downloaded it, or the file x1 in its folder \"resources\". "
                + "The app takes the firmware out of it and makes the custom firmware from that. It does not run YUNZII's updater.") });
        start.Children.Add(where);
        start.Children.Add(new DockPanel { Margin = new(0, 0, 0, 16), Children = { Docked(Dock.Right, again), found } });
        start.Children.Add(install);
        start.Children.Add(Note("The custom firmware: YUNZII's official one with additions for this app, such as lighting, SOCD groups, the battery level and a polling rate that counts. "
            + "It is tested before it stays. If anything is wrong with it, the official firmware is put back.", 0));
        start.Children.Add(restore);
        start.Children.Add(Note("YUNZII's firmware from 2025-12-11. Also the way out if the keyboard does not react at all any more.", 0));
        start.Children.Add(Heading("Your settings", 12));
        start.Children.Add(keep);
        start.Children.Add(Note("Changing the firmware resets the keyboard. Profiles, SOCD groups, sleep times and the polling rate can be put back. Macros and the keyboard's own "
            + "lighting cannot: write them down first.", 0));
        start.Children.Add(Heading("Before you start", 12));
        start.Children.Add(Note("• Plug the keyboard straight into the PC, not into a hub, and set it to wired mode.\n"
            + "• Its keys do not work for about a minute. Have a mouse at hand.\n"
            + "• Close YUNZII's website and updater, and OpenRGB.\n"
            + "• Do not unplug it before it is done. If that happens anyway, nothing is broken: plug it in, come back here and write the official firmware.", 0));

        question = new()
        {
            Visibility = Visibility.Collapsed, Margin = new(0, 16, 0, 20),
            Children =
            {
                new TextBlock { FontSize = 20, TextWrapping = TextWrapping.Wrap, Text = "Look at the keyboard. Do all its keys turn red, green and blue, over and over?", Margin = new(0, 0, 0, 10) },
                new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Text = "If they do, type  o  and then  k  on the RT75 itself.", Margin = new(0, 0, 0, 10) },
                Note("That also shows that typing works. Without an answer, the official firmware is put back after 2 minutes.", 0),
                no
            }
        };
        work.Children.Add(title);
        work.Children.Add(doing);
        work.Children.Add(bar);
        work.Children.Add(question);
        work.Children.Add(steps);
        steps.Opacity = 0.7;
        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Grid { Children = { start, work } } });

        no.Click += (_, _) => answer = 2;
        again.Click += async (_, _) => await Look();
        choose.Click += async (_, _) => await Choose();
        install.Click += async (_, _) => await Change(custom: true);
        restore.Click += async (_, _) => await Change(custom: false);
        IsVisibleChanged += async (_, _) =>
        {
            if (IsVisible && !Busy)
                await Look();
        };
        ShowFound();
    }

    /// <summary>A key was pressed on the RT75 itself. Can be called from any thread.</summary>
    public void KeyPressed(int key)
    {
        if (!asking)
            return;
        string name = Keys.All[key].Name;
        if (sawO && name == "K")
            answer = 1;
        sawO = name == "O";
    }

    // ---- What is there ----

    const string Manuals = "https://www.yunzii.com/pages/manuals";

    async Task Choose()
    {
        if (Busy || looking || ChooseFile() is not { } path)
            return;
        looking = true;
        ShowButtons();
        try
        {
            await Task.Run(() => Firmware.Import(path, Folder));
            Finish("");
        }
        catch (Exception e) when (Expected(e) || e is InvalidDataException) { Finish(e.Message); }
        looking = false;
        await Look();
    }

    async Task Look()
    {
        if (looking)
            return;
        bool has = Firmware.HasOfficial(Folder);
        file.Text = has ? "YUNZII's firmware 251211 is here. The custom firmware is made from it." : "First, the app needs YUNZII's firmware file, once.";
        file.FontWeight = has ? FontWeights.Normal : FontWeights.SemiBold;
        if (Usb is null || !has)
        {
            (installed, found.Text) = (null, "");
            ShowButtons();
            return;
        }
        looking = true;
        found.Text = "Looking for the keyboard...";
        ShowButtons();
        installed = null;
        try
        {
            var usb = Usb;
            installed = await Task.Run(() => KeyboardSettings.Alone(() =>
            {
                var official = Firmware.Official(Folder);
                Firmware.Custom(official);      // better to know now than halfway
                return new Flasher(usb(), new Silent(), official).Look();
            }));
            ShowFound();
        }
        catch (Exception e) when (Expected(e)) { found.Text = e.Message; }
        looking = false;
        ShowButtons();
    }

    void ShowFound()
    {
        found.Text = installed switch
        {
            null => "",
            { Kind: FirmwareKind.NotFound } => "No RT75 PRO on the cable. Connect it by cable and set it to wired mode: firmware cannot be changed by 2.4 GHz.",
            { Kind: FirmwareKind.UpdateMode } => "The keyboard is in update mode: it has no working firmware. Write the official one or the custom one. If an earlier attempt failed, take the official one.",
            { Kind: FirmwareKind.NotSupported, Model: var model } => $"This keyboard is not supported ({model}). Its firmware stays as it is.",
            { Kind: FirmwareKind.Official } => "The keyboard has YUNZII's official firmware.",
            { Version: Firmware.Version } => $"The keyboard has the custom firmware, version {Firmware.Version}: the newest one.",
            { Version: { } version } => $"The keyboard has the custom firmware, version {version}. Version {Firmware.Version} is newer.",
            _ => $"The keyboard has an older version of the custom firmware. Version {Firmware.Version} is newer."
        };
        ShowButtons();
    }

    void ShowButtons()
    {
        install.Content = installed is { Kind: FirmwareKind.Custom, Version: Firmware.Version } ? "Install the custom firmware again..." : $"Install the custom firmware, version {Firmware.Version}...";
        bool can = !Busy && !looking && installed is { Kind: FirmwareKind.UpdateMode or FirmwareKind.Official or FirmwareKind.Custom };
        choose.IsEnabled = !Busy && !looking;
        install.IsEnabled = restore.IsEnabled = can;
        again.IsEnabled = !Busy && !looking;
        keep.IsEnabled = can && installed!.Kind != FirmwareKind.UpdateMode;
    }

    // ---- Changing it ----

    void Finish(string text)
    {
        result.Text = text;
        result.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task Change(bool custom)
    {
        if (Busy || Usb is not { } usb || installed is not { } before)
            return;
        Finish("");
        if (Running() is { Count: > 0 } others)
        {
            Finish($"Close this first, it may talk to the keyboard meanwhile: {string.Join(", ", others)}. OpenRGB can also run as a Windows service; stop it in the Services app.");
            return;
        }
        bool hasSettings = before.Kind != FirmwareKind.UpdateMode, saving = hasSettings && keep.IsChecked == true;
        string what = custom ? $"the custom firmware, version {Firmware.Version}" : "YUNZII's official firmware";
        if (!Confirm($"This erases the firmware in the keyboard and writes {what}. Its keys do not work for about a minute.\n\n"
            + (!hasSettings ? "" : saving ? "Your profiles are saved on this PC first and put back afterwards. Macros and the keyboard's own lighting are lost.\n\n"
                : "All settings in the keyboard are LOST: key functions, switch settings, SOCD groups, macros and its own lighting.\n\n")
            + "Leave the cable in until it is done. Start now?"))
            return;
        Busy = true;
        (steps.Text, doing.Text, title.Text) = ("", "", custom ? "Installing the custom firmware" : "Writing the official firmware");
        bar.Value = 0;
        bar.Visibility = question.Visibility = Visibility.Collapsed;
        start.Visibility = Visibility.Collapsed;
        work.Visibility = Visibility.Visible;
        ShowButtons();
        Store?.Log($"--- {title.Text}");
        string end;
        try { end = await Run(usb, custom, saving); }
        catch (Exception e)                     // whatever it was, the app has to be usable again
        {
            end = e is KeyboardException ? e.Message : $"It did not work. {e.Message}";
        }
        Store?.Log(end);
        asking = false;
        await Reserve(false);
        Busy = false;
        work.Visibility = Visibility.Collapsed;
        start.Visibility = Visibility.Visible;
        Finish(end);
        KeysChanged?.Invoke();
        await Look();
    }

    /// <returns>How it ended.</returns>
    async Task<string> Run(Func<IUsb> usb, bool custom, bool saving)
    {
        KeyboardBackup? backup = null;
        string name = $"Before firmware {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
        // From a file that is missing or wrong, nothing is erased.
        var (official, image) = await Task.Run(() =>
        {
            var official = Firmware.Official(Folder);
            return (official, custom ? Firmware.Custom(official) : null);
        });
        await Reserve(true);
        if (saving)
            try
            {
                Say("Saving your profiles on this PC...");
                var read = await KeyboardSettings.Use(Open, k => k.ReadBackup(null));
                Store!.SaveBackup(name, read);
                backup = Store.LoadBackup(name);        // what is put back later is what really is in the file
                if (backup.Problem is { } problem)
                    throw new KeyboardException(problem);
                Say($"Saved as \"{name}\".");
            }
            catch (Exception e) when (Expected(e) || e is InvalidDataException)
            {
                return $"Your profiles could not be saved, so the firmware was not touched. {e.Message}\n\nTry again, or take out the tick to go on without saving them.";
            }
        (answer, sawO, asking) = (0, false, false);
        Keys.FollowPrint();                     // the keyboard forgets what its keys were changed to
        var screen = new Screen(this);
        bool runs = await OnOwnThread(() => KeyboardSettings.Alone(() =>
        {
            var flasher = new Flasher(usb(), screen, official);
            if (image is not null)
                return flasher.Install(image);
            flasher.Restore();
            return false;
        }));
        question.Visibility = bar.Visibility = Visibility.Collapsed;
        string end = runs ? $"The custom firmware, version {Firmware.Version}, is installed and works."
            : custom ? "The new firmware was not confirmed, so the official firmware is back in the keyboard. The file firmware-log.txt next to the app tells why." : "The official firmware is in the keyboard.";
        if (backup is null)
            return end + (Store?.BackupNames.Count > 0 ? " If you want your saved profiles back: \"Keyboard\" tab, \"Profiles on this PC\"." : "");
        bool dropped = !runs && backup.Profiles.Values.Any(p => p.Socd is { Groups.Count: > 0 });
        if (!runs)                              // the official firmware does not know SOCD groups
            backup = backup with { Profiles = backup.Profiles.ToDictionary(p => p.Key, p => p.Value with { Socd = null }) };
        try
        {
            Say("Putting your profiles back. Please do not unplug the keyboard...");
            await KeyboardSettings.Use(Open, k => { k.RestoreAll(backup); return 0; });
            return $"{end} Your profiles are back.{(dropped ? $" Only the SOCD groups are not, as the official firmware does not know them. They are in the file \"{name}\"." : "")}";
        }
        catch (Exception e) when (Expected(e))
        {
            return $"{end} But not all of your profiles could be put back: {e.Message} They are safe in the file \"{name}\": \"Keyboard\" tab, \"Profiles on this PC\", \"Put back in the keyboard\".";
        }
    }

    /// <summary>Windows must not go to sleep meanwhile. It is told so per thread.</summary>
    static Task<T> OnOwnThread<T>(Func<T> action) => Task.Factory.StartNew(() =>
    {
        SetThreadExecutionState(0x80000001);
        try { return action(); }
        finally { SetThreadExecutionState(0x80000000); }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    void Say(string text)
    {
        Store?.Log(text);
        if (doing.Text.Length > 0)
            steps.Text += $"{(steps.Text.Length > 0 ? "\n" : "")}✓ {doing.Text}";
        doing.Text = text;
    }

    void Asking(bool now)
    {
        asking = now;
        question.Visibility = now ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Called on the Flasher's thread.</summary>
    sealed class Screen(FirmwarePage page) : IFlashScreen
    {
        void Do(Action action) => page.Dispatcher.BeginInvoke(action);
        public void Say(string text) => Do(() => { page.bar.Visibility = Visibility.Collapsed; page.Asking(false); page.Say(text); });
        public void Progress(double part) => Do(() => { page.bar.Visibility = Visibility.Visible; page.bar.Value = part; });
        public void Ask() => Do(() => page.Asking(true));
        public bool? Answer => page.answer switch { 1 => true, 2 => false, _ => null };
    }

    sealed class Silent : IFlashScreen
    {
        public void Say(string text) { }
        public void Progress(double part) { }
        public void Ask() { }
        public bool? Answer => false;
    }

    [DllImport("kernel32")] static extern uint SetThreadExecutionState(uint state);
}
