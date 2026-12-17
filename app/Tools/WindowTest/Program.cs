// Opens the real window off screen, without a keyboard and with a temporary folder for its files, so it can run
// while the user's app is open. Adds every effect and works every control.
// dotnet run --project Tools/WindowTest [-- <folder for screenshots>]
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rt75;
using Rt75.App;

static class Program
{
    const BindingFlags Inside = BindingFlags.NonPublic | BindingFlags.Instance;
    static int failed;
    static ContextMenu? opened;

    static void Check(string what, bool ok, object? got = null)
    {
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(got is null ? "" : $"  ({got})")}");
        if (!ok)
            failed++;
    }

    /// <summary>Lets the window work for a while.</summary>
    static void Wait(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>For what takes a while, and longer on a busy PC.</summary>
    static void Until(Func<bool> done, int most)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !done() && clock.ElapsedMilliseconds < most;)
            Wait(50);
    }

    static IEnumerable<T> All<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
                yield return found;
            foreach (var deeper in All<T>(child))
                yield return deeper;
        }
    }

    static ContextMenu MenuOf(Button button)
    {
        opened = null;
        button.RaiseEvent(new(ButtonBase.ClickEvent));
        Wait(150);
        return opened ?? throw new Exception("No menu opened.");
    }

    static void Choose(MenuItem item)
    {
        item.RaiseEvent(new(MenuItem.ClickEvent));
        Wait(30);
    }

    static void Screenshot(FrameworkElement of, string file)
    {
        var area = new Rect(0, 0, of.ActualWidth, of.ActualHeight);
        var drawing = new DrawingVisual();
        using (var g = drawing.RenderOpen())
        {
            g.DrawRectangle(new SolidColorBrush(Color.FromRgb(32, 32, 32)), null, area);
            g.DrawRectangle(new VisualBrush(of), null, area);
        }
        var picture = new RenderTargetBitmap((int)area.Width, (int)area.Height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(drawing);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
        using var stream = File.Create(file);
        png.Save(stream);
    }

    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application { ThemeMode = ThemeMode.Dark, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Check("no unhandled error", false, e.Exception); e.Handled = true; };
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((menu, _) => opened = (ContextMenu)menu));

        string folder = Directory.CreateTempSubdirectory("rt75-window-").FullName;
        var store = new LayerStore(folder);
        var stack = new LayerStack();
        var player = new Player(stack, () => null);
        PretendSettings? settings = null;
        PretendReceiver? receiver = null;
        var link = new LinkWatch(() => settings, () => receiver);
        var radio = new RadioPlayer(player.Latest, () => receiver, () => link.Now);
        var switcher = new AutoSwitcher(stack, store, store.LoadSettings(), link.Open);
        KeyboardSettings.FactoryTime = TimeSpan.FromMilliseconds(100);
        Calibration.StillTime = TimeSpan.FromMilliseconds(900);
        var window = new MainWindow(stack, player, radio, store, switcher, link) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        Wait(500);
        T Named<T>(string name) => (T)typeof(MainWindow).GetField(name, Inside)!.GetValue(window)!;
        var panel = Named<StackPanel>("SettingsPanel");
        void Show(string tab)
        {
            var tabs = Named<TabControl>("Tabs");
            tabs.SelectedItem = tabs.Items.Cast<TabItem>().Single(t => (string)t.Header == tab);
            Wait(100);
        }

        var groups = MenuOf(Named<Button>("AddButton")).Items.Cast<MenuItem>().ToList();
        var items = groups.SelectMany(g => g.Items.Cast<MenuItem>()).ToList();
        Check("the Add menu has every effect", groups.Count == Effects.Groups.Count && items.Count == Effects.All.Count, $"{items.Count} in {groups.Count} groups");
        int worked = 0;
        foreach (var item in items)
        {
            Choose(item);
            var effect = stack.Layers[0].Effect;
            if (effect.Name != (string)item.Header)
                Check($"adding {item.Header}", false, effect.Name);
            T? Setting<T>(UIElement control) where T : Setting => effect.Settings.OfType<T>().FirstOrDefault(s => s.Label == AutomationProperties.GetName(control));
            void Worked(Setting setting, bool ok)
            {
                worked++;
                if (!ok)
                    Check($"{effect.Name}: {setting.Label}", false);
            }
            foreach (var box in All<ComboBox>(panel).ToList())
                if (Setting<ChoiceSetting>(box) is { } choice)
                {
                    box.SelectedIndex = box.Items.Count - 1;
                    Worked(choice, choice.Value == choice.Options.Count - 1);
                }
            foreach (var box in All<CheckBox>(panel).ToList())
                if (Setting<SwitchSetting>(box) is { } turn)
                {
                    box.IsChecked = !box.IsChecked;
                    Worked(turn, turn.Value == box.IsChecked);
                }
            foreach (var slider in All<Slider>(panel).ToList())
                if (Setting<NumberSetting>(slider) is { } number)
                {
                    slider.Value = slider.Maximum;
                    Worked(number, Math.Abs(number.Value - number.Max) < 1e-6);
                }
            if (panel.Children.Count - 4 != effect.Settings.Count)      // besides title, keys, opacity and blending
                Check($"{effect.Name}: one row per setting", false, panel.Children.Count - 4);
        }
        int expected = stack.Layers.Sum(l => l.Effect.Settings.Count(s => s is not ColoursSetting));
        Check("every list, switch and slider changes its setting", failed == 0 && worked == expected, $"{worked} of {expected}");
        Wait(1500);
        Check("everything is saved", PresetFile.Write(store.Load()!) == PresetFile.Write(stack.Layers));

        int stars = stack.Layers.FindIndex(l => l.Effect is StarryNight);
        Named<ListBox>("LayerList").SelectedIndex = stars;
        Wait(300);
        Choose(MenuOf(All<Button>(panel).First(b => b.Content is "Colour sets")).Items.Cast<MenuItem>().First(i => (string)i.Header == "Ocean"));
        var ocean = ColourSets.All.First(s => s.Name == "Ocean").Colours;
        Check("a colour set replaces the colours", stack.Layers[stars].Effect.Settings.OfType<ColoursSetting>().First().Colours.SequenceEqual(ocean));

        if (args.Length > 0)
        {
            Directory.CreateDirectory(args[0]);
            Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], "window.png"));
        }

        // The Keyboard tab, first without a keyboard
        var page = Named<KeyboardPage>("KeyboardSettingsPage");
        Show("Keyboard");
        Wait(600);
        var rates = All<ComboBox>(page).Single(b => AutomationProperties.GetName(b) == "Polling rate");
        Button Find(string text) => All<Button>(page).Single(b => b.Content is string s && s == text);
        // Through the dispatcher, like a real click: otherwise the page could not return to this thread after waiting.
        void Press(string text) => window.Dispatcher.Invoke(() => Find(text).RaiseEvent(new(ButtonBase.ClickEvent)));
        string Shown() => string.Join(" | ", All<TextBlock>(page).Select(t => t.Text));
        Check("without a keyboard the page says so", Shown().Contains("Keyboard not found") && !rates.IsEnabled && !Find("Apply").IsEnabled && Find("Try again").IsVisible);
        if (args.Length > 0)
            Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], "keyboard-missing.png"));
        settings = new();
        Press("Try again");
        Wait(1200);
        Check("it shows the keyboard's rate", Shown().Contains("a polling rate of 8000 Hz.") && rates.SelectedIndex == 0 && rates.IsEnabled && !Find("Try again").IsVisible);
        Check("nothing to apply, nothing written", !Find("Apply").IsEnabled && settings.Writes == 0);
        rates.SelectedIndex = 3;
        Wait(600);
        Check("choosing alone writes nothing", Find("Apply").IsEnabled && settings.Writes == 0);
        Press("Apply");
        Wait(50);
        Check("no second click while it works", !Find("Apply").IsEnabled && !rates.IsEnabled);
        Wait(1800);
        Check("Apply saves the rate once", settings.Writes == 1 && settings.Rate == 3 && Shown().Contains("Saved in the keyboard: 1000 Hz.") && rates.SelectedIndex == 3 && !Find("Apply").IsEnabled);
        if (args.Length > 0)
            Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], "keyboard.png"));
        Check("the note says that old firmware ignores the rate", Shown().Contains("only affects its built-in mouse test"));
        page.RateWorks = () => true;
        settings.Rate = 1;                      // changed behind the app's back
        Show("Lighting");
        Wait(300);
        Check("the Lighting tab still works", Named<ListBox>("LayerList").IsVisible && All<Slider>(panel).Any());
        Show("Keyboard");
        Wait(1200);
        Check("opening the page reads the rate again", rates.SelectedIndex == 1 && settings.Writes == 1);
        Check("and the note fits firmware that obeys it", Shown().Contains("at most this many times a second"));
        SocdTab();
        SwitchTab();
        KeyboardTab();
        KeysTab();
        DepthAndCalibration();
        AutomaticTab();
        FirmwareTab();
        ByRadio();

        window.Quitting = true;
        window.Close();
        radio.Dispose();
        player.Dispose();
        Directory.Delete(folder, true);
        Console.WriteLine(failed == 0 ? "All passed." : $"{failed} FAILED.");
        return failed == 0 ? 0 : 1;

        void FirmwareTab()
        {
            var page = Named<FirmwarePage>("FirmwareTab");
            string Shown() => string.Join(" | ", All<TextBlock>(page).Where(t => t.IsVisible).Select(t => t.Text));
            Button Get(string start) => All<Button>(page).Single(b => b.Content is string s && s.StartsWith(start));
            void Press(string start) { window.Dispatcher.BeginInvoke(() => Get(start).RaiseEvent(new(ButtonBase.ClickEvent))); Wait(50); }
            void Type(string keys) { foreach (char c in keys) page.KeyPressed(Enumerable.Range(0, Keys.All.Length).First(i => Keys.All[i].Name == $"{char.ToUpper(c)}")); }
            void Settle() { Wait(50); Until(() => !page.Busy && Get("Look again").IsEnabled, 60000); }
            void LookAgain() { Settle(); Press("Look again"); Settle(); }
            void Picture(string name)
            {
                Wait(150);
                if (args.Length > 0)
                    Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], name));
            }
            void MakeUpdater(string path)       // like YUNZII's: the firmware as raw DEFLATE, its first and last byte moved 202 bytes outwards
            {
                byte[] image = File.ReadAllBytes(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../RT75PRO_official_251211.bin")));
                var packed = new MemoryStream();
                using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal, true))
                    deflate.Write(image);
                byte[] stream = packed.ToArray(), x1 = new byte[stream.Length + 404];
                Random.Shared.NextBytes(x1);
                (x1[0], x1[^1]) = (stream[0], stream[^1]);
                stream.AsSpan(1, stream.Length - 2).CopyTo(x1.AsSpan(203));
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                using var entry = zip.CreateEntry("RT75PRO UPGRADE 251211/resources/x1").Open();
                entry.Write(x1);
            }
            bool HasBeen(string text) => File.Exists(Path.Combine(folder, "firmware-log.txt")) && File.ReadAllText(Path.Combine(folder, "firmware-log.txt")).Contains(text);
            var confirm = Rows.Confirm;
            string asked = "";
            bool yes = false;
            Rows.Confirm = question => { asked = question; return yes; };
            IReadOnlyList<string> others = [];
            page.Running = () => others;
            var usb = new PretendUsb { Missing = true };
            settings = null;
            Show("Firmware");
            Wait(300);
            Check("Firmware: without a way to the keyboard nothing can be pressed", !Get("Install").IsEnabled && !Get("Write").IsEnabled);
            page.Folder = Path.Combine(folder, "firmware");
            page.Usb = () => usb;
            LookAgain();
            Check("Firmware: YUNZII's file is needed first", Shown().Contains("needs YUNZII's firmware file") && !Get("Install").IsEnabled && !Get("Write").IsEnabled && Get("Choose").IsEnabled);
            Picture("firmware-file.png");
            string junk = Path.Combine(folder, "x1");
            File.WriteAllBytes(junk, new byte[5000]);
            page.ChooseFile = () => junk;
            Press("Choose");
            Settle();
            Check("Firmware: another file is refused", Shown().Contains("not YUNZII's firmware file") && !Firmware.HasOfficial(page.Folder), Shown());
            string updater = Path.Combine(folder, "RT75PRO UPGRADE 251211.zip");
            MakeUpdater(updater);
            page.ChooseFile = () => updater;
            Press("Choose");
            Settle();
            Check("Firmware: YUNZII's updater as downloaded", Firmware.HasOfficial(page.Folder) && Shown().Contains("is here") && !Shown().Contains("not YUNZII's"), Shown());
            Check("Firmware: no keyboard", Shown().Contains("No RT75 PRO on the cable") && !Get("Install").IsEnabled && !Get("Write").IsEnabled);
            (usb.Missing, usb.WrongDevice) = (false, true);
            LookAgain();
            Check("Firmware: another device", Shown().Contains("not supported") && !Get("Install").IsEnabled && !Get("Write").IsEnabled);
            usb.WrongDevice = false;

            // From the official firmware to ours, with profiles that have to come back
            settings = new();
            foreach (int at in new[] { 0x80, 0x180 })       // profile 2, press and release point of one key
                (settings.Switches.Profiles[1][at + 9], settings.Switches.Profiles[1][at + 128 + 9]) = (111, 0);
            usb.WasErased += () => settings = new() { Groups = new() };
            LookAgain();
            Check("Firmware: official", Shown().Contains("has YUNZII's official firmware") && Get("Install the custom firmware, version 6...").IsEnabled && Get("Write").IsEnabled);
            Picture("firmware.png");
            others = ["OpenRGB"];
            Press("Install");
            Check("Firmware: other programs first", Shown().Contains("Close this first") && asked == "" && usb.Erased == 0);
            others = [];
            Press("Install");
            Settle();
            Check("Firmware: asks, and no means no", asked.Contains("erases the firmware") && asked.Contains("saved on this PC first") && usb.Erased == 0 && !page.Busy && player.State != LinkState.Away);
            string kept = page.Folder;
            page.Folder = folder;
            yes = true;
            Press("Install");
            Settle();
            Check("Firmware: no file, nothing erased", Shown().Contains("needs YUNZII's firmware file first") && usb.Erased == 0, Shown());
            page.Folder = kept;
            LookAgain();

            usb.Go.Reset();
            Press("Install");
            Until(() => usb.Erased == 1, 20000);
            Check("Firmware: profiles are saved before", store.BackupNames.Any(n => n.StartsWith("Before firmware")) && player.State == LinkState.Away && switcher.Away);
            Until(() => Shown().Contains("Writing"), 10000);
            Wait(500);
            var tabs = Named<TabControl>("Tabs").Items.Cast<TabItem>().ToList();
            Check("Firmware: the rest of the app waits", page.Busy && window.ChangesFirmware && tabs.Count(t => t.IsEnabled) == 1 && !Shown().Contains("Look at the keyboard"));
            window.Close();
            Check("Firmware: the window stays", window.IsVisible);
            Picture("firmware-writing.png");
            Type("ok");                         // too early to count
            usb.Go.Set();
            Until(() => Shown().Contains("Look at the keyboard"), 60000);
            Wait(1500);
            Check("Firmware: waits for an answer while the keys change colour", usb.Painted >= 27 && page.Busy && usb.OnTrial, File.ReadAllText(Path.Combine(folder, "firmware-log.txt")));
            Picture("firmware-question.png");
            Type("kko");
            Type("a");
            Wait(300);
            Check("Firmware: other keys are no answer", Shown().Contains("Look at the keyboard"));
            Type("ok");
            Settle();
            Check("Firmware: installed, profiles back", Shown().Contains("The custom firmware, version 6, is installed and works. Your profiles are back.") && usb is { Ours: true, OnTrial: false, Erased: 1 }
                && settings!.Switches.Word(1, 0, 9) == 111, Shown());
            Check("Firmware: custom", Shown().Contains("the custom firmware, version 6: the newest one") && Get("Install the custom firmware again...").IsEnabled && tabs.All(t => t.IsEnabled) && player.State != LinkState.Away && !switcher.Away);
            Picture("firmware-done.png");
            usb.Version = 5;
            LookAgain();
            Check("Firmware: an older custom one", Shown().Contains("the custom firmware, version 5. Version 6 is newer.") && Get("Install the custom firmware, version 6...").IsEnabled);
            usb.Version = 6;

            // The user does not want it: back to the official one, which has no SOCD groups
            settings!.Groups!.Saved[2] = new SocdProfile { Groups = [new() { Keys = [1, 2] }] }.ToBytes();
            usb.WasErased += () => settings = new();
            Press("Install");
            Until(() => Shown().Contains("Look at the keyboard"), 60000);
            Press("No, put");
            Settle();
            Check("Firmware: unwanted, the official one is back", Shown().Contains("was not confirmed, so the official firmware is back") && Shown().Contains("Only the SOCD groups are not") && usb is { Ours: false, Erased: 3 }
                && HasBeen("You chose not to keep this firmware"), Shown());

            // Broken firmware, without saving
            usb.Broken = true;
            All<CheckBox>(page).Single().IsChecked = false;
            int files = store.BackupNames.Count;
            Press("Install");
            Settle();
            Check("Firmware: broken, the official one is back", asked.Contains("LOST") && Shown().Contains("was not confirmed") && HasBeen("The live colour interface did not appear") && !usb.Ours && store.BackupNames.Count == files);
            usb.Broken = false;

            // Found in update mode
            usb.InUpdateMode = true;
            settings = null;
            LookAgain();
            Check("Firmware: in update mode", Shown().Contains("no working firmware") && Get("Write").IsEnabled && !All<CheckBox>(page).Single().IsEnabled);
            Picture("firmware-update-mode.png");
            Press("Write");
            Settle();
            Check("Firmware: rescued", Shown().Contains("The official firmware is in the keyboard.") && usb is { Ours: false, InUpdateMode: false }, Shown());
            All<CheckBox>(page).Single().IsChecked = true;
            Press("Write");
            Settle();
            Check("Firmware: no saving, no change", Shown().Contains("could not be saved, so the firmware was not touched") && !usb.InUpdateMode, Shown());
            Rows.Confirm = confirm;
            page.Usb = null;
            Show("Lighting");
        }

        void ByRadio()
        {
            string Shown(DependencyObject page) => string.Join(" | ", All<TextBlock>(page).Where(t => t.IsVisible).Select(t => t.Text));
            void Picture(string name)
            {
                Wait(150);
                if (args.Length > 0)
                    Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], name));
            }
            var badge = Named<LinkBadge>("Badge");
            string Badge() => badge.IsVisible ? Shown(badge) : "";
            string Status() => Named<TextBlock>("StatusText").Text;

            Show("Lighting");
            (settings, receiver) = (null, null);
            Wait(4000);
            Check("Radio: no battery without a keyboard", Badge() == "" && Status().Contains("Keyboard not found") && Status().Contains("receiver"));
            settings = new();
            Wait(4000);
            Check("Radio: by cable there is no battery level", Badge() == "Cable" && ((string)badge.ToolTip).Contains("only tells its battery"));
            Picture("link-cable.png");

            var keyboard = new PretendSettings();
            (settings, receiver) = (null, new(keyboard));
            Wait(4500);
            Check("Radio: shows the battery", Badge() == "80%" && badge.Opacity == 1 && Status().StartsWith("Connected by the 2.4 GHz receiver"));
            Picture("radio-lighting.png");
            Check("Radio: with version 4 the layers need the cable", Status().Contains("needs the custom firmware, version 5") && !Named<DockPanel>("RadioRow").IsVisible);
            (receiver.Asleep, receiver.Battery) = (true, 15);
            receiver.Flag = true;
            Wait(5500);
            Check("Radio: asleep", Badge() == "15%" && badge.Opacity < 1 && Status().Contains("press a key"));
            Picture("radio-asleep.png");
            Show("Switches");
            Wait(2500);
            var page = Named<SwitchPage>("SwitchSettingsPage");
            Check("Radio: a page says that the keyboard sleeps", Shown(page).Contains("press a key on it"));
            receiver.Asleep = false;
            link.Heard();
            Wait(4500);
            Check("Radio: awake after a key press", badge.Opacity == 1);
            T Get<T>(DependencyObject on, string name) where T : DependencyObject => All<T>(on).First(c => c is ButtonBase { Content: string s } && s == name || AutomationProperties.GetName(c) == name);
            void Press(DependencyObject on, string name) { window.Dispatcher.Invoke(() => Get<Button>(on, name).RaiseEvent(new(ButtonBase.ClickEvent))); Wait(50); }
            Press(page, "Try again");
            Wait(2500);
            Press(page, "Select all");
            Check("Radio: switches can be changed, but not their type or calibration", Shown(page).Contains("Settings of profile 1") && !Get<Button>(page, "Calibrate...").IsEnabled && !Get<ComboBox>(page, "Switch type").IsEnabled && Get<Slider>(page, "Actuation point").IsEnabled);
            Get<Slider>(page, "Actuation point").Value = 1;
            Press(page, "Apply");
            Wait(7000);
            Check("Radio: Apply saves", keyboard.Switches.Saves == 1 && keyboard.Switches.Word(0, 0, 9) == 200 && Shown(page).Contains("Saved in the keyboard"));
            Picture("radio-switches.png");

            Show("SOCD");
            Wait(1500);
            Check("Radio: SOCD needs the cable", Shown(Named<SocdPage>("SocdGroupsPage")).Contains("only works by cable"));
            Picture("radio-socd.png");
            Show("Keyboard");
            Wait(1500);
            var settingsPage = Named<KeyboardPage>("KeyboardSettingsPage");
            Check("Radio: no reset or SOCD copy", !Get<Button>(settingsPage, "Factory reset...").IsEnabled && !Get<CheckBox>(settingsPage, "SOCD groups").IsEnabled && Get<Button>(settingsPage, "Copy").IsEnabled && Shown(settingsPage).Contains("only limits key presses by cable"));
            Picture("radio-keyboard.png");
            Check("Radio: no copies on this PC either", !Get<Button>(settingsPage, "Save on this PC...").IsEnabled && Shown(settingsPage).Contains("SOCD groups, copies on this PC and the factory reset only work by cable"));
            receiver = null;
            Wait(4000);
            Check("Radio: the battery goes away with the receiver", Badge() == "");

            // The custom firmware version 5
            var ours = new PretendOurs { Power = true, NotFull = true };
            keyboard = new() { Groups = new(), Ours = ours };
            Show("Lighting");
            receiver = new(keyboard) { HearsGroups = true };
            Wait(5000);
            var choice = Named<ComboBox>("RadioBox");
            Check("Version 5: lighting by radio", ours.Live && ours.Pages > 20 && ours.LastPage < 3 && Status().Contains("receiver, ") && Status().Contains("pictures per second") && choice.IsVisible && choice.SelectedIndex == 0, Status());
            Check("Version 5: battery and charging", Badge() == "64%, charging");
            Picture("radio5-lighting.png");
            choice.SelectedIndex = 1;
            Wait(1500);
            Check("Version 5: the other format, and saved", ours.LastPage >= 0x10 && store.LoadSettings().RadioLighting == RadioFormat.Fast);
            var pictures = Named<Slider>("RateSlider");
            Check("Pictures per second: 60 at first, 10 to 74", pictures.Value == 60 && pictures.Minimum == 10 && pictures.Maximum == 74 && Named<TextBlock>("RateText").Text == "60");
            pictures.Value = 20;
            Wait(3000);
            Check("Pictures per second: by radio too, and saved", Named<TextBlock>("RateText").Text == "20" && System.Text.RegularExpressions.Regex.Match(Status(), @"(\d+) pictures per second") is { Success: true } m && int.Parse(m.Groups[1].Value) is >= 15 and <= 21
                && store.LoadSettings().PicturesPerSecond == 20, Status());
            pictures.Value = 60;
            Wait(1500);
            choice.SelectedIndex = 2;
            Wait(1200);
            Check("Version 5: off", !ours.Live && Status().Contains("shows its own lighting") && store.LoadSettings().RadioLighting is null);
            choice.SelectedIndex = 0;
            Wait(1500);
            ours.ChooseEffect();
            Wait(2500);
            var take = Named<Button>("TakeButton");
            Check("Version 5: an effect chosen on the keyboard", take.IsVisible && Status().Contains("chosen on the keyboard"));
            take.RaiseEvent(new(ButtonBase.ClickEvent));
            Wait(1500);
            Check("Version 5: take the lights back", ours.Live && !take.IsVisible);
            window.TogglePause();
            Wait(1200);
            Check("Version 5: pause", !ours.Live && Status().Contains("Paused. The keyboard shows its own lighting."));
            window.TogglePause();
            receiver.Asleep = true;
            Wait(5000);
            Check("Version 5: asleep", badge.Opacity < 1 && Status().Contains("press a key"));
            receiver.Asleep = false;
            link.Heard();
            Wait(2000);
            Check("Version 5: the lights are back soon after a key press", ours.Live && badge.Opacity == 1);
            Show("SOCD");
            Wait(2000);
            Check("Version 5: SOCD groups by radio", Shown(Named<SocdPage>("SocdGroupsPage")).Contains("The keyboard still uses the old groups"));       // with what an earlier test left on the page
            Show("Keyboard");
            Wait(2000);
            Check("Version 5: can copy them too, the rest needs the cable", Get<CheckBox>(settingsPage, "SOCD groups").IsEnabled && !Get<Button>(settingsPage, "Factory reset...").IsEnabled && Shown(settingsPage).Contains("Copies on this PC and the factory reset only work by cable"));
            Check("Version 5: the polling rate is for the cable", Shown(settingsPage).Contains("only limits key presses by cable. For 2.4 GHz too"));
            ours.RadioRate = true;
            Show("Lighting");
            Show("Keyboard");
            Wait(2000);
            var rate = Get<ComboBox>(settingsPage, "Polling rate");
            Check("Version 6: the polling rate counts by radio", Shown(settingsPage).Contains("The same setting counts by cable and by 2.4 GHz") && rate.IsEnabled);
            Check("Version 6: by radio the rates end at 4000 Hz", rate.Items.Count == 6 && (string)rate.Items[0] == "4000 Hz" && (string)rate.SelectedItem == "4000 Hz" && keyboard.Rate == 0
                && Shown(settingsPage).Contains("a polling rate of 4000 Hz") && Shown(settingsPage).Contains("uses the 8000 Hz that are saved") && !Get<Button>(settingsPage, "Apply").IsEnabled);
            Picture("radio6-fastest.png");
            rate.SelectedIndex = 2;
            window.Dispatcher.BeginInvoke(() => Get<Button>(settingsPage, "Apply").RaiseEvent(new(ButtonBase.ClickEvent)));
            Until(() => Shown(settingsPage).Contains("Saved in the keyboard"), 10000);
            Check("Version 6: a polling rate by radio", Shown(settingsPage).Contains("Saved in the keyboard: 1000 Hz."), Shown(settingsPage)[..200]);
            Picture("radio6-keyboard.png");
            Show("Lighting");
            (ours.Wired, ours.NotFull, ours.Battery) = (true, false, 100);
            (settings, receiver) = (keyboard, null);
            Wait(4500);
            Check("Version 5: battery by cable", Badge() == "100%, full" && ((string)badge.ToolTip).Contains("by cable") && !Named<DockPanel>("RadioRow").IsVisible, Badge());
            settings = null;
        }

        void KeyboardTab()
        {
            var page = Named<KeyboardPage>("KeyboardSettingsPage");
            T? Get<T>(string name) where T : DependencyObject => All<T>(page).FirstOrDefault(c => c is ButtonBase { Content: string s } && s == name || AutomationProperties.GetName(c) == name);
            string Shown() => string.Join(" | ", All<TextBlock>(page).Where(t => t.IsVisible).Select(t => t.Text));
            void Press(string name) { window.Dispatcher.Invoke(() => Get<Button>(name)!.RaiseEvent(new(ButtonBase.ClickEvent))); Wait(50); }
            void Picture(string name)
            {
                Wait(150);
                if (args.Length > 0)
                    Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], name));
            }
            string? asked = null;
            bool answer = false;
            Rows.Confirm = question => { asked = question; return answer; };
            int changes = 0, resets = 0;
            page.KeysChanged += () => changes++;
            page.WasReset += () => resets++;

            Show("Lighting");
            settings = new() { Groups = new() };
            var (sw, rest) = (settings.Switches, settings.Rest);
            settings.Groups.Saved[0][5] = 1;                // something to copy
            Show("Keyboard");
            Wait(1500);
            var profiles = Get<ComboBox>("Profile")!;
            Check("Keyboard: shows the profile", profiles.SelectedIndex == 0 && (string)profiles.SelectedItem == "Profile 1 (in use)" && !Get<Button>("Use this profile")!.IsEnabled && Shown().Contains("uses profile 1 and a polling rate of 8000 Hz"));
            Picture("keyboard-all.png");
            profiles.SelectedIndex = 2;
            Press("Use this profile");
            Check("Keyboard: nothing else can be pressed meanwhile", !Get<Button>("Copy")!.IsEnabled && !Get<Button>("Factory reset...")!.IsEnabled);
            Wait(2500);
            Check("Keyboard: changes the profile", sw.Active == 2 && rest.ProfileSaves == 1 && (string)profiles.SelectedItem == "Profile 3 (in use)" && changes == 1);

            Get<ComboBox>("Sleep with Bluetooth")!.SelectedIndex = 2;
            Get<ComboBox>("Sleep with the 2.4 GHz receiver")!.SelectedIndex = Get<ComboBox>("Sleep with the 2.4 GHz receiver")!.Items.Count - 1;
            Press("Apply sleep times");
            Wait(2500);
            Check("Keyboard: saves the sleep times", rest.SleepSaves == 1 && rest.Sleep[0] == 300 % 256 && rest.Sleep[1] == 1 && rest.Sleep[2] == 0 && rest.Sleep[3] == 0 && Shown().Contains("sleep times are saved") && !Get<Button>("Apply sleep times")!.IsEnabled);
            Check("Keyboard: deep sleep has no \"never\"", Get<ComboBox>("Deep sleep with Bluetooth")!.Items.Cast<ComboBoxItem>().All(i => (string)i.Content != "never"));

            var to = Get<ComboBox>("Copy to")!;
            Check("Keyboard: copies to other profiles only", string.Join(",", to.Items.Cast<string>()) == "Profile 2,Profile 3,Profile 4,All others");
            to.SelectedIndex = 2;
            Press("Copy");
            Check("Keyboard: asks before copying, and no means no", asked!.Contains("switch settings, key functions and SOCD groups of profile 4 with those of profile 1") && settings.Groups.Saves == 0 && rest.ProfileSaves == 1);
            answer = true;
            Press("Copy");
            Until(() => Shown().Contains("Copied from"), 20000);
            Check("Keyboard: copies", settings.Groups.Saves == 1 && Shown().Contains("Copied from profile 1 to profile 4.") && sw.Active == 2 && changes == 2);

            // Copies on this PC
            answer = true;
            string? called = null, suggested = null;
            page.AskName = s => { suggested = s; return called; };
            Check("Backup: nothing yet", Shown().Contains("Nothing is saved yet.") && !Get<Button>("Put back in the keyboard")!.IsEnabled && !Get<Button>("Delete file...")!.IsEnabled);
            Press("Save on this PC...");
            Check("Backup: no name, no copy", suggested!.StartsWith("Keyboard 20") && store.BackupNames.Count == 0);
            called = "Mine";
            Press("Save on this PC...");
            Wait(1500);
            Check("Backup: says where it is", Shown().Contains("Reading profile"));
            Wait(14000);
            Check("Backup: saved", store.BackupNames.SequenceEqual(["Mine"]) && Shown().Contains("Saved on this PC as \"Mine\"") && sw.Active == 2 && store.LoadBackup("Mine").Profiles.Count == 4);
            var part = Get<ComboBox>("What to put back")!;
            Check("Backup: offers everything or one profile", part.Items.Count == 5 && part.SelectedIndex == 0 && !Get<ComboBox>("Put back into")!.IsVisible && Get<Button>("Put back in the keyboard")!.IsEnabled);
            All<ScrollViewer>(page).First().ScrollToVerticalOffset(330);
            Picture("keyboard-copies.png");
            sw.Profiles[3][0x80 + 9] = 77;
            rest.Sleep[0] = 99;
            answer = false;
            Press("Put back in the keyboard");
            Check("Backup: asks first, and no means no", asked!.Contains("all 4 profiles") && asked.Contains("cannot be undone") && sw.Profiles[3][0x80 + 9] == 77 && Get<Button>("Put back in the keyboard")!.IsEnabled);
            answer = true;
            int changed = changes;
            Press("Put back in the keyboard");
            Wait(22000);
            Check("Backup: puts everything back", sw.Word(3, 0, 9) == 400 && rest.Sleep[0] == 300 % 256 && changes == changed + 1 && sw.Active == 2 && Shown().Contains("Everything from \"Mine\" is back"));
            sw.Profiles[3][0x80 + 9] = 88;
            part.SelectedIndex = 4;
            Wait(50);
            var into = Get<ComboBox>("Put back into")!;
            bool same = into.IsVisible && into.SelectedIndex == 3;
            into.SelectedIndex = 1;
            Press("Put back in the keyboard");
            Check("Backup: says which profile goes where", same && asked!.Contains("of profile 2 in the keyboard with those of profile 4"));
            Wait(7000);
            Check("Backup: one profile only", sw.Profiles[3][0x80 + 9] == 88 && Shown().Contains("Profile 4 from \"Mine\" is now profile 2"));
            File.WriteAllText(Path.Combine(store.Profiles, "Broken.json"), "{");
            Show("Lighting");
            Show("Keyboard");
            Wait(1500);
            Get<ComboBox>("Saved file")!.SelectedItem = "Broken";
            Wait(50);
            Check("Backup: a damaged file cannot be used", Shown().Contains("This file is damaged.") && !Get<Button>("Put back in the keyboard")!.IsEnabled);
            answer = false;
            Press("Delete file...");
            bool kept = store.BackupNames.Count == 2;
            answer = true;
            Press("Delete file...");
            Check("Backup: deletes a file", kept && store.BackupNames.SequenceEqual(["Mine"]) && (string)Get<ComboBox>("Saved file")!.SelectedItem == "Mine");

            answer = false;
            Press("Factory reset...");
            Check("Keyboard: warns before the reset", asked!.Contains("Lost for good") && rest.Resets == 0);
            answer = true;
            Press("Factory reset...");
            Wait(2500);
            Check("Keyboard: resets", rest.Resets == 1 && resets == 1 && Shown().Contains("as it was when new") && (string)profiles.SelectedItem == "Profile 1 (in use)");
        }

        void KeysTab()
        {
            var page = Named<KeysPage>("KeyFunctionsPage");
            T? Get<T>(string name) where T : DependencyObject => All<T>(page).FirstOrDefault(c => c is ButtonBase { Content: string s } && s == name || AutomationProperties.GetName(c) == name);
            string Shown() => string.Join(" | ", All<TextBlock>(page).Where(t => t.IsVisible).Select(t => t.Text));
            void Press(string name) { window.Dispatcher.Invoke(() => Get<Button>(name)!.RaiseEvent(new(ButtonBase.ClickEvent))); Wait(50); }
            bool CanApply() => Get<Button>("Apply")!.IsEnabled;
            var board = All<KeyboardPreview>(page).First();
            int At(string key) => Enumerable.Range(0, Keys.All.Length).First(k => SocdPage.NameOf(k) == key);
            void Click(string key)
            {
                ((Action<int>)typeof(KeyboardPreview).GetField("KeyClicked", Inside)!.GetValue(board)!)(At(key));
                Wait(30);
            }
            void Pick(string group, string function)
            {
                Get<ComboBox>("Kind of function")!.SelectedItem = group;
                var box = Get<ComboBox>("Function")!;
                box.SelectedItem = box.Items.Cast<ComboBoxItem>().First(i => (string)i.Content == function);
                Wait(50);
            }
            void Picture(string name)
            {
                Wait(150);
                if (args.Length > 0)
                    Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], name));
            }
            settings = null;
            Show("Keys");
            Wait(500);
            board = All<KeyboardPreview>(page).First();
            Click("A");
            Check("Keys: without a keyboard the page says so", Shown().Contains("Keyboard not found") && !CanApply() && Get<ComboBox>("Function") is null);
            settings = new();
            var rest = settings.Rest;
            settings.Switches.Switch(1);
            Press("Try again");
            Wait(2500);
            Check("Keys: shows what every key does", Shown().Contains("Key functions of profile 2") && board.Notes!.All(n => n == "") && !CanApply());
            Click("Caps");
            Check("Keys: the chosen key", Shown().Contains("Caps: Caps Lock") && Get<ComboBox>("Function")!.Text == "Caps Lock");
            Pick("Keys", "C");
            Get<CheckBox>("Together with Ctrl")!.IsChecked = true;
            Wait(50);
            Check("Keys: a shortcut", board.Notes![At("Caps")] == "Ctrl+C" && Shown().Contains("Caps: Ctrl + C") && CanApply() && rest.MapSaves == 0);
            Pick("Keys", "V");
            Check("Keys: another key keeps Ctrl", Shown().Contains("Caps: Ctrl + V"));
            Get<CheckBox>("Together with Shift")!.IsChecked = true;
            Wait(50);
            Check("Keys: at most two more keys", !Get<CheckBox>("Together with Alt")!.IsEnabled && Get<CheckBox>("Together with Ctrl")!.IsEnabled);
            Picture("keys.png");
            Get<CheckBox>("Together with Shift")!.IsChecked = false;
            Wait(50);
            Click("Fn");
            Pick("Keyboard functions", "Nothing");
            Check("Keys: warns when Fn is gone", Shown().Contains("No key is Fn any more"));
            Picture("keys-no-fn.png");
            Press("Back to usual: Fn");
            Check("Keys: and takes it back", !Shown().Contains("No key is Fn any more") && board.Notes![At("Fn")] == "");
            Press("Knob turned right");
            Pick("Media", "Next track");
            Check("Keys: the knob", Shown().Contains("Knob turned right: Next track"));
            Get<RadioButton>("Together with Fn")!.IsChecked = true;
            Wait(50);
            Check("Keys: the Fn functions", board.Notes![At("Z")] == "Prof1" && board.Notes[At("A")] == "" && board.Notes[At("1")] == "BT1" && Shown().Contains("for all 4 profiles") && !Get<Button>("Knob pressed")!.IsVisible);
            Click("A");
            Check("Keys: a key without one", Shown().Contains("Fn + A: The same as without Fn"));
            Pick("Media", "Calculator");
            Picture("keys-fn.png");
            Press("Apply");
            Check("Keys: no second click while it works", !CanApply());
            Wait(6000);
            Check("Keys: Apply saves both tables once", rest.MapSaves == 1 && rest.FnSaves == 1 && rest.Maps[1].AsSpan(12, 4).SequenceEqual(new byte[] { 0, 0, 0xE0, 0x19 }) && rest.Maps[1][93 * 4 + 2] == 0xB5 && rest.FnMaps[0][9 * 4] == 3
                && rest.Maps[0].SequenceEqual(PretendRest.StandardMap(false)) && Shown().Contains("Saved in the keyboard.") && !CanApply());
            Check("Keys: ripples know the new map", Keys.FromScanCode(0x2F) == At("V") && Keys.FromScanCode(0x3A) == -1);
            Get<RadioButton>("Key alone")!.IsChecked = true;
            Wait(50);
            Press("All keys back to usual");
            Check("Keys: all back to usual, not saved yet", board.Notes![At("Caps")] == "" && CanApply() && rest.MapSaves == 1);
            settings.Switches.Switch(2);
            Press("Apply");
            Wait(2500);
            Check("Keys: never saves into another profile", rest.MapSaves == 1 && Shown().Contains("switched to another profile"));
            Press("Try again");
            Wait(2500);
            Check("Keys: and then shows the new one", Shown().Contains("Key functions of profile 3") && Shown().Contains("that were not applied are gone") && !CanApply());
            rest.Maps[2][9 * 4] = 9;
            rest.Maps[2][9 * 4 + 2] = 1;
            Show("Lighting");
            Show("Keys");
            Wait(2500);
            Click("A");
            Check("Keys: a macro is left alone", Shown().Contains("A: Other (09 00 01 00)") && Shown().Contains("cannot set") && Get<ComboBox>("Function")!.SelectedIndex == -1 && !CanApply());
        }

        void DepthAndCalibration()
        {
            var page = Named<SwitchPage>("SwitchSettingsPage");
            T? Get<T>(string name) where T : DependencyObject => All<T>(page).FirstOrDefault(c => c is ButtonBase { Content: string s, IsVisible: true } && s == name || AutomationProperties.GetName(c) == name);
            string Shown() => string.Join(" | ", All<TextBlock>(page).Where(t => t.IsVisible).Select(t => t.Text));
            void Press(string name) { window.Dispatcher.Invoke(() => Get<Button>(name)!.RaiseEvent(new(ButtonBase.ClickEvent))); Wait(50); }
            int At(string key) => Enumerable.Range(0, Keys.All.Length).First(k => SocdPage.NameOf(k) == key);
            void Picture(string name)
            {
                Wait(150);
                if (args.Length > 0)
                    Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], name));
            }
            Show("Lighting");
            settings = new();
            var rest = settings.Rest;
            Show("Switches");
            Wait(2500);
            var board = All<KeyboardPreview>(page).First(b => b.IsVisible);
            rest.Press(Keys.All[At("W")].Slot, 270);
            rest.Press(Keys.All[At("D")].Slot, 500);
            window.Dispatcher.Invoke(() => Get<CheckBox>("Show live depth")!.IsChecked = true);      // like a real click
            Wait(800);
            Check("Depth: shown on the keys", board.Notes![At("W")] == "1.35" && board.Notes[At("D")] == "2.50" && board.Notes[At("A")] == "" && Shown().Contains("past its actuation point"));
            var picture = new Rgb[Keys.All.Length];
            board.Source!(picture);
            Check("Depth: past the point has its own colour", picture[At("W")] != picture[At("A")] && picture[At("D")] != picture[At("W")]);
            Press("Select all");
            Get<Slider>("Actuation point")!.Value = 1;
            Picture("depth.png");
            Press("Apply");
            Wait(5500);
            board.Source!(picture);
            Check("Depth: and follows the point that is saved", picture[At("W")] == picture[At("D")]);
            Check("Depth: goes on while settings are saved", settings.Switches.Saves == 1 && Get<CheckBox>("Show live depth")!.IsChecked == true && board.Notes![At("W")] == "1.35");
            int asked = settings.Switches.Requests + settings.Asked;
            Show("Lighting");
            Wait(600);
            asked = settings.Asked;
            Wait(400);
            Check("Depth: stops when the page is left", settings.Asked == asked);
            Show("Switches");
            Wait(2500);
            Check("Depth: and stays off", Get<CheckBox>("Show live depth")!.IsChecked == false && board.Notes![At("W")] == "1");
            rest.Press(Keys.All[At("W")].Slot, 0);
            rest.Press(Keys.All[At("D")].Slot, 0);

            All<CalibrationView>(page).Single().BlockKeys = false;      // the user may be typing while this test runs
            Press("Calibrate...");
            Check("Calibration: explains itself first", Shown().Contains("Calibrate the switches") && rest.TopStarts == 0 && !board.IsVisible);
            Picture("calibration-start.png");
            Press("Start");
            Wait(250);
            Check("Calibration: step 1", Shown().Contains("take your hands off") && Get<Button>("Close") is null);
            Picture("calibration-top.png");
            Wait(1800);
            Check("Calibration: step 2", Shown().Contains("Step 2 of 2") && rest.TopSaves == 1 && rest.MeasuresBottom && Get<Button>("Finish now") is not null);
            foreach (var key in Keys.All.Take(40))
                rest.Press(key.Slot, key.Name is "3" or "T" ? 560 : 800);
            Wait(300);
            foreach (var key in Keys.All.Take(40))
                rest.Press(key.Slot, 0);
            rest.Press(Keys.All[At("A")].Slot, 300);
            Wait(300);
            Check("Calibration: counts the keys", Shown().Contains("40 of 81 keys are done"));
            Check("Calibration: names keys that went down less", Shown().Contains("all the way down: 3, T."));
            Picture("calibration-bottom.png");
            rest.Press(Keys.All[At("A")].Slot, 0);
            Press("Finish now");
            Wait(1200);
            Check("Calibration: finished early", rest.BottomSaves == 1 && !rest.MeasuresBottom && Shown().Contains("40 of 81 keys have a new calibration") && Shown().Contains("less far than the others: 3, T."));
            Press("Calibrate again");
            Until(() => rest.MeasuresBottom, 10000);
            Wait(300);
            foreach (var key in Keys.All)
                rest.Press(key.Slot, 800);
            Wait(600);
            foreach (var key in Keys.All)
                rest.Press(key.Slot, 0);
            Until(() => Shown().Contains("All keys are calibrated."), 6000);
            Check("Calibration: finishes by itself", rest.BottomSaves == 2 && Shown().Contains("All keys are calibrated."), Shown());
            Press("Calibrate again");
            Until(() => rest.MeasuresBottom, 10000);
            Show("Lighting");
            Wait(1200);
            Check("Calibration: leaving the page ends it", rest.BottomSaves == 3 && !rest.MeasuresBottom);
            Show("Switches");
            Wait(300);
            Press("Close");
            Wait(2500);
            Check("Calibration: and back", board.IsVisible && Shown().Contains("The keyboard uses these settings."));
        }

        void AutomaticTab()
        {
            var page = Named<AutoPage>("AutomaticPage");
            T? Get<T>(string name) where T : DependencyObject => All<T>(page).FirstOrDefault(c => c is ButtonBase { Content: string s } && s == name || AutomationProperties.GetName(c) == name);
            string Shown() => string.Join(" | ", All<TextBlock>(page).Where(t => t.IsVisible).Select(t => t.Text));
            string? front = "explorer.exe";
            switcher.Front = () => front;
            settings = new();
            var (sw, rest) = (settings.Switches, settings.Rest);
            sw.Switch(3);
            store.SavePreset("Plain", [new(new Solid())]);
            Show("Automatic");
            Wait(200);
            var on = Get<CheckBox>("Switch automatically")!;
            Check("Automatic: off at first", on.IsChecked == false && Shown().Contains("Off. Nothing changes by itself.") && Shown().Contains("No programs yet."));
            Check("Automatic: can see running programs", AutoSwitcher.Running().Count > 0, AutoSwitcher.Running().Count);
            var menu = MenuOf(Get<Button>("Add program")!);
            Check("Automatic: offers them", menu.Items.Count >= 2);
            menu.IsOpen = false;
            var add = typeof(AutoPage).GetMethod("Add", Inside, [typeof(string)])!;
            add.Invoke(page, ["game.exe"]);
            add.Invoke(page, ["GAME.exe"]);
            add.Invoke(page, ["a program with a rather long name.exe"]);
            Wait(100);
            Check("Automatic: no program twice", switcher.Settings.Rules.Count == 2);
            Get<ComboBox>("Profile for game.exe")!.SelectedIndex = 2;
            Get<ComboBox>("Lighting for game.exe")!.SelectedItem = "Plain";
            front = "game.exe";
            Wait(3500);
            Check("Automatic: does nothing while it is off", sw.Active == 3 && stack.Instead is null);
            front = "explorer.exe";
            string? asked = null;
            bool answer = false;
            int questions = 0;
            Rows.Confirm = question => { (asked, questions) = (question, questions + 1); return answer; };
            on.IsChecked = true;
            Wait(200);
            Check("Automatic: warns about the memory, and no means off", asked!.Contains("limited number of writes") && asked.Contains("nobody has told us how many") && on.IsChecked == false && !switcher.Settings.SwitchAutomatically && Shown().Contains("Off. Nothing changes by itself."));
            answer = true;
            on.IsChecked = true;
            Wait(1500);
            questions = 0;
            answer = false;
            var other = Get<ComboBox>("Profile for a program with a rather long name.exe")!;
            other.SelectedIndex = 1;
            Wait(50);
            Check("Automatic: warns again when a program gets a profile", questions == 1 && asked!.Contains("Use profile 1 for a program with a rather long name.exe?") && other.SelectedIndex == 0 && switcher.Settings.Rules[1].Profile is null);
            Get<ComboBox>("Lighting for a program with a rather long name.exe")!.SelectedIndex = 1;
            Get<ComboBox>("Lighting for a program with a rather long name.exe")!.SelectedIndex = 0;
            Check("Automatic: but not for lighting", questions == 1);
            answer = true;
            Check("Automatic: on, and saved", Shown().Contains("On.") && store.LoadSettings() is { SwitchAutomatically: true, Rules: [{ Program: "game.exe", Profile: 1, Preset: "Plain" }, _] } && rest.ProfileSaves == 0);
            front = "Game.exe";
            Until(() => stack.Instead is not null, 5000);
            Check("Automatic: the lighting first, the user's layers stay", stack.Instead is { Count: 1 } && stack.Layers.Count > 1);
            Wait(3000);
            Check("Automatic: then the profile", sw.Active == 1 && rest.ProfileSaves == 1 && Shown().Contains("uses profile 2 for a program") && store.LoadSettings().ReturnTo == 3);
            if (args.Length > 0)
                Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], "automatic.png"));
            front = "explorer.exe";
            Wait(3000);
            Check("Automatic: a short look elsewhere", sw.Active == 1 && stack.Instead is null);
            front = "game.exe";
            Wait(3500);
            Check("Automatic: costs nothing", rest.ProfileSaves == 1 && stack.Instead is not null);
            on.IsChecked = false;
            Wait(2500);
            Check("Automatic: off puts everything back", sw.Active == 3 && rest.ProfileSaves == 2 && stack.Instead is null && store.LoadSettings() is { SwitchAutomatically: false, ReturnTo: null } && Shown().Contains("Off. Nothing changes by itself."));
            settings = null;
            on.IsChecked = true;
            Wait(4000);
            Check("Automatic: says what is wrong", Shown().Contains("Keyboard not found"));
            on.IsChecked = false;
            All<Button>(page).First(b => AutomationProperties.GetName(b) == "Remove game.exe").RaiseEvent(new(ButtonBase.ClickEvent));
            Wait(100);
            Check("Automatic: removes a program", store.LoadSettings().Rules.Count == 1 && !Shown().Contains("game.exe"));
        }

        void SwitchTab()
        {
            var page = Named<SwitchPage>("SwitchSettingsPage");
            T? Get<T>(string name) where T : DependencyObject => All<T>(page).FirstOrDefault(c => c is ButtonBase { Content: string s } && s == name || AutomationProperties.GetName(c) == name);
            string Shown() => string.Join(" | ", All<TextBlock>(page).Where(t => t.IsVisible).Select(t => t.Text));
            void Press(string name) { window.Dispatcher.Invoke(() => Get<Button>(name)!.RaiseEvent(new(ButtonBase.ClickEvent))); Wait(50); }
            bool CanApply() => Get<Button>("Apply")!.IsEnabled;
            KeyboardPreview Board() => All<KeyboardPreview>(page).First(b => b.ActualWidth > 0);
            int At(string key) => Enumerable.Range(0, Keys.All.Length).First(k => SocdPage.NameOf(k) == key);
            void Click(string key)              // the same as a mouse click on the picture
            {
                var paint = typeof(KeyboardPreview).GetMethod("Paint", Inside)!;
                typeof(KeyboardPreview).GetField("painting", Inside)!.SetValue(Board(), !Board().Chosen![At(key)]);
                paint.Invoke(Board(), [At(key)]);
                Wait(30);
            }
            void Visit()
            {
                Show("Lighting");
                Show("Switches");
                Wait(2500);
            }
            void Picture(string name)
            {
                Wait(150);
                if (args.Length > 0)
                    Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], name));
            }
            string Box(string name) => Get<TextBox>(name + " in mm")!.Text;
            void Write(string name, string text) { Get<TextBox>(name + " in mm")!.Text = text; Wait(30); }

            settings = null;
            Visit();
            Check("Switches: without a keyboard the page says so", Shown().Contains("Keyboard not found") && !CanApply() && Get<Button>("Try again")!.IsVisible);
            settings = new();
            var sw = settings.Switches;
            sw.Switch(1);
            Press("Try again");
            Wait(2500);
            Check("Switches: shows the profile in use and every key's point", Shown().Contains("Settings of profile 2") && Board().Notes!.All(n => n == "2") && !CanApply() && Shown().Contains("Choose keys first"));
            Picture("switches-none.png");
            Press("Select W A S D");
            Check("Switches: four keys chosen", Shown().Contains("W, A, S, D") && Box("Actuation point") == "2" && Get<CheckBox>("Release at the same point")!.IsChecked == true && Get<Slider>("Release point") is null);
            Get<Slider>("Actuation point")!.Value = 1.2;
            Wait(50);
            Check("Switches: the slider sets the chosen keys, release follows", Box("Actuation point") == "1.2" && Board().Notes![At("W")] == "1.2" && Board().Notes![At("Q")] == "2" && CanApply() && sw.Saves == 0);
            Write("Actuation point", "0,855");
            Check("Switches: exact values can be typed, also with a comma", Board().Notes![At("A")] == "0.855" && CanApply());
            Write("Actuation point", "9");
            Check("Switches: a value that is too large does nothing yet", Board().Notes![At("A")] == "0.855");
            Get<TextBox>("Actuation point in mm")!.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, System.Windows.Input.Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
            Check("Switches: Enter brings it back to the limit", Box("Actuation point") == "3.3" && Board().Notes![At("A")] == "3.3");
            Write("Actuation point", "0.8");
            Get<CheckBox>("Rapid trigger")!.IsChecked = true;
            Wait(100);
            Check("Switches: rapid trigger brings its two distances", Box("Let go this far to release") == "0.3" && Box("Push down this far to press") == "0.3" && Get<CheckBox>("Release at the same point") is null);
            Write("Let go this far to release", "0.15");
            Write("Push down this far to press", "0.1");
            Picture("switches-rapid.png");
            Press("Apply");
            Check("Switches: no second click while it works", !CanApply());
            Wait(5000);
            int slot = Keys.All[At("A")].Slot;
            Check("Switches: Apply saves once, in the profile in use", sw.Saves == 1 && sw.TypeSaves == 0 && sw.Word(1, 0, slot) == 160 && sw.Word(1, 1, slot) == 160 && sw.Word(1, 3, slot) == 30 && sw.Word(1, 2, slot) == 20 && sw.Mode(1, slot) == 0x80
                && sw.Word(1, 0, Keys.All[At("Q")].Slot) == 400 && sw.Word(0, 0, slot) == 400 && Shown().Contains("Saved in the keyboard, for profile 2.") && !CanApply(), Shown()[..80]);
            Click("Q");
            Check("Switches: keys that differ say so", Shown().Contains("Q, W, A, S, D") && Box("Actuation point") == "differs" && Get<CheckBox>("Rapid trigger")!.IsChecked is null && !CanApply());
            Picture("switches-mixed.png");
            Press("Select none");
            Click("Space");
            Get<CheckBox>("Release at the same point")!.IsChecked = false;
            Wait(100);
            Write("Release point", "1.5");
            Write("Actuation point", "2.5");
            Check("Switches: a release point of its own stays put", Get<Slider>("Release point")!.Value == 1.5 && Board().Notes![At("Space")] == "2.5");
            var typing = Get<TextBox>("At the top in mm")!;
            typing.Text = "0.2";
            Click("Enter");
            Press("Select none");
            Click("Enter");
            Check("Switches: what was typed stays with the keys it was typed for", Box("At the top") == "0" && Box("Actuation point") == "2");
            Get<ComboBox>("Switch type")!.SelectedIndex = 6;
            Wait(50);
            Visit();
            Check("Switches: coming back keeps what was not applied", Board().Notes![At("Space")] == "2.5" && CanApply() && Shown().Contains("Not applied yet"));
            Press("Apply");
            Wait(5500);
            int space = Keys.All[At("Space")].Slot, enter = Keys.All[At("Enter")].Slot;
            Check("Switches: types and points are saved together", sw.Saves == 2 && sw.TypeSaves == 1 && sw.LiveTypes[enter] == 46 && sw.LiveTypes[space] == 0 && sw.Word(1, 0, space) == 500 && sw.Word(1, 1, space) == 300 && sw.TopZone(1, space) == 40 && sw.TopZone(1, enter) == 0);
            Picture("switches-type.png");
            Press("Select all");
            Check("Switches: all keys at once", Shown().Contains("All keys") && Shown().Contains("These keys have different switch types."));
            Press("Standard values");
            Check("Switches: standard values, types stay", Board().Notes!.All(n => n == "2") && CanApply());
            Press("Undo changes");
            Check("Switches: and it can be undone", Board().Notes![At("Space")] == "2.5" && Board().Notes![At("W")] == "0.8" && !CanApply() && sw.Saves == 2);
            Get<Slider>("Actuation point")!.Value = 1;
            sw.Switch(0);                       // with Fn on the keyboard
            Press("Apply");
            Wait(1500);
            Check("Switches: never saves into another profile", sw.Saves == 2 && Shown().Contains("switched to another profile") && Get<Button>("Try again")!.IsVisible && !CanApply());
            Press("Try again");
            Wait(2500);
            Check("Switches: and then shows the new one", Shown().Contains("Settings of profile 1") && Shown().Contains("that were not applied are gone") && Board().Notes!.All(n => n == "2") && !CanApply());
        }

        void SocdTab()
        {
            var page = Named<SocdPage>("SocdGroupsPage");
            var preview = All<KeyboardPreview>(page).FirstOrDefault();
            T? Get<T>(string name) where T : DependencyObject => All<T>(page).FirstOrDefault(c => c is ButtonBase { Content: string s } && s.StartsWith(name) || AutomationProperties.GetName(c) == name);
            string Shown() => string.Join(" | ", All<TextBlock>(page).Where(t => t.IsVisible).Select(t => t.Text));
            void Press(string name) => window.Dispatcher.Invoke(() => Get<Button>(name)!.RaiseEvent(new(ButtonBase.ClickEvent)));
            void Click(string key)
            {
                int at = Enumerable.Range(0, Keys.All.Length).First(k => SocdPage.NameOf(k) == key);
                ((Action<int>)typeof(KeyboardPreview).GetField("KeyClicked", Inside)!.GetValue(preview)!)(at);
                Wait(20);
            }
            void Visit(int milliseconds)
            {
                Show("Lighting");
                Show("SOCD");
                Wait(milliseconds);
                preview = All<KeyboardPreview>(page).First();
            }
            void Picture(string name)
            {
                Wait(150);
                if (args.Length > 0)
                    Screenshot((FrameworkElement)window.Content, Path.Combine(args[0], name));
            }
            Rgb ColourOf(string key)
            {
                var picture = new Rgb[Keys.All.Length];
                preview!.Source!(picture);
                return picture[Enumerable.Range(0, picture.Length).First(k => SocdPage.NameOf(k) == key)];
            }
            bool CanApply() => Get<Button>("Apply")!.IsEnabled;

            settings = null;
            Visit(400);
            Check("SOCD: without a keyboard the page says so", Shown().Contains("Keyboard not found") && !CanApply() && Get<Button>("Try again")!.IsVisible);
            settings = new();
            window.Dispatcher.Invoke(() => Get<Button>("Try again")!.RaiseEvent(new(ButtonBase.ClickEvent)));
            Wait(1200);
            Press("Add group");
            Click("A");
            Click("D");
            Check("SOCD: firmware without groups: can be tried, not saved", Shown().Contains("needs the custom firmware, version 4") && Shown().Contains("Group 1: A, D") && !CanApply());
            Picture("socd-old-firmware.png");
            Press("Remove");
            var groups = settings.Groups = new() { Active = 1 };
            Visit(1500);
            var profiles = Get<ComboBox>("Keyboard profile")!;
            Check("SOCD: shows the profile in use", profiles.SelectedIndex == 1 && (string)profiles.SelectedItem == "Profile 2 (in use)" && Shown().Contains("No groups in this profile.") && !CanApply());
            Click("W");
            Check("SOCD: a key without a group explains what to do", Shown().Contains("Click \"Add group\" first"));
            Press("Add group");
            Click("A");
            Check("SOCD: a group of one key cannot be saved", !CanApply() && Shown().Contains("Group 1 needs at least 2 keys."));
            Click("D");
            Check("SOCD: two keys can, nothing is written yet", CanApply() && groups.Saves == 0 && Shown().Contains("Not applied yet") && Get<ComboBox>("Which key counts")!.SelectedIndex == 0);
            Press("Add group");
            foreach (string key in new[] { "W", "S", "Space", "Left Shift" })
                Click(key);
            Check("SOCD: each group has its own colour on its keys", ColourOf("A") == ColourOf("D") && ColourOf("W") == ColourOf("Left Shift") && ColourOf("A") != ColourOf("W") && ColourOf("Q") != ColourOf("A") && ColourOf("Right Shift") == ColourOf("Q"));
            Click("A");
            Check("SOCD: warns about a key that is in another group, and leaves it there", Shown().Contains("A is already in group 1. A key can only be in one group.") && Shown().Contains("Group 1: A, D") && Get<Button>("Move A to group 2") is { IsVisible: true });
            Picture("socd-warning.png");
            Press("Move A to group 2");
            Wait(50);
            Check("SOCD: it can be moved", Shown().Contains("Group 1: D") && Shown().Contains("Space, Left Shift, A") && !Shown().Contains("already in") && !CanApply());
            Get<ListBox>("Groups")!.SelectedIndex = 0;
            Click("A");
            Press("Move A to group 1");
            Click("A");
            Check("SOCD: clicking a key of the group takes it out", Shown().Contains("Group 1: D") && !Shown().Contains("Group 1: D, A"));
            Click("A");
            Click("Fn");
            Check("SOCD: Fn is refused", Shown().Contains("Fn key cannot be in a group"));
            Get<ListBox>("Groups")!.SelectedIndex = 1;
            Get<ComboBox>("Which key counts")!.SelectedIndex = 3;
            Wait(50);
            Press("Move S up");
            Wait(50);
            Check("SOCD: the order can be changed", Shown().Contains("Group 2: S, W, Space, Left Shift") && !Get<Button>("Move S up")!.IsEnabled);
            Press("Apply");
            Wait(50);
            Check("SOCD: no second click while it works", !CanApply());
            Wait(2200);
            var stored = SocdProfile.FromBytes(groups.Saved[1]);
            Check("SOCD: Apply saves this profile only, once", groups.Saves == 1 && stored.Groups.Count == 2 && stored.Groups[1].Rule == SocdRule.Priority && stored.Groups[0].Rule == SocdRule.LastPressed
                && string.Join(",", stored.Groups[1].Keys.Select(SocdPage.NameOf)) == "S,W,Space,Left Shift" && groups.Saved[0][0] == 0 && groups.Saved[2][0] == 0 && Shown().Contains("for profile 2.") && !CanApply());
            Picture("socd.png");
            profiles = Get<ComboBox>("Keyboard profile")!;
            profiles.SelectedIndex = 0;
            Wait(50);
            Check("SOCD: another profile has its own groups", Get<ListBox>("Groups")!.Items.Count == 0 && ColourOf("A") == ColourOf("Q"));
            profiles.SelectedIndex = 1;
            Wait(50);
            Get<CheckBox>("Apply globally")!.IsChecked = true;
            Check("SOCD: globally has something to do", CanApply() && Shown().Contains("The other profiles have different groups."));
            Press("Apply");
            Wait(2500);
            Check("SOCD: globally saves all profiles in one go", groups.Saves == 2 && groups.Saved.All(s => s.SequenceEqual(groups.Saved[1])) && !CanApply() && Shown().Contains("for all 4 profiles."));
            Get<CheckBox>("Use these groups")!.IsChecked = false;
            Wait(50);
            Check("SOCD: switching off needs Apply too", CanApply() && groups.Saves == 2);
            Visit(1500);
            Check("SOCD: coming back keeps what was not applied", Get<CheckBox>("Use these groups")!.IsChecked == false && CanApply() && (string)Get<ComboBox>("Keyboard profile")!.SelectedItem == "Profile 2 (in use) *" && Get<CheckBox>("Apply globally")!.IsChecked == true);
            Press("Undo changes");
            Wait(50);
            Check("SOCD: and it can be undone", Get<CheckBox>("Use these groups")!.IsChecked == true && !CanApply() && groups.Saves == 2);
            for (int i = 0; i < 12; i++)
                Press("Add group");
            Wait(100);
            Check("SOCD: many groups", Get<ListBox>("Groups")!.Items.Count == 14);
            Press("Undo changes");
        }
    }
}

/// <summary>A keyboard that only knows its identity and its polling rate. Tests/Program.cs has the stricter one.</summary>
sealed class PretendSettings : IFeaturePipe
{
    byte[] buffer = new byte[64];
    public byte Rate;
    public int Writes;
    public PretendGroups? Groups;
    public PretendOurs? Ours;
    public readonly PretendSwitches Switches = new();
    public readonly PretendRest Rest;
    public int Asked;
    public PretendSettings() => Rest = new(Switches);

    public void Set(ReadOnlySpan<byte> report)
    {
        buffer = report.ToArray();
        Asked++;
        switch (report[0])
        {
            case 0x8F: (buffer[1], buffer[2], buffer[7], buffer[8]) = (0x31, 0x0B, 0x11, 0x05); break;
            case 0x83: buffer[2] = Rate; break;
            case 0x03: (Rate, Writes) = (report[2], Writes + 1); break;
            case var _ when PretendRest.Knows(buffer): Rest.Obey(buffer); break;
            case 0xEA or 0x6A when Groups is not null: Groups.Obey(buffer); break;
            case 0xEA: break;
            case 0xEB when Ours is null: break;
            case 0xEB or 0x6B when Ours is not null: Ours.Obey(buffer); break;
            case 0x84 or 0xE5 or 0x65: Switches.Obey(buffer); break;
            default: throw new Exception($"The app sent {Convert.ToHexString(report)}");
        }
    }

    public byte[] Get() => [.. buffer];
    public void Dispose() { }
}
