using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static Rt75.App.Rows;

namespace Rt75.App;

/// <summary>
/// Settings of the keyboard as a whole: profile, copies of the profiles on this PC, polling rate, sleep times and factory reset. They are
/// read whenever the page is shown, and written only by the buttons.
/// </summary>
public sealed class KeyboardPage : DockPanel
{
    static readonly int[] Minutes = [1, 2, 5, 10, 15, 30, 60, 120, 240, 480];

    readonly TextBlock result = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly Button again = new() { Content = "Try again", Margin = new(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly StackPanel sections = new() { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 16, 0) };

    readonly ComboBox profiles = Box("Profile");
    readonly Button useProfile = new() { Content = "Use this profile", Margin = new(8, 0, 0, 0) };
    readonly ComboBox from = Box("Copy from"), to = Box("Copy to");
    readonly CheckBox switches = new() { Content = "Switch settings", IsChecked = true }, keys = new() { Content = "Key functions", IsChecked = true }, socd = new() { Content = "SOCD groups", IsChecked = true };
    readonly Button copy = new() { Content = "Copy", MinWidth = 90 };
    readonly ComboBox what = Box("What to save"), files = Box("Saved file"), part = Box("What to put back"), into = Box("Put back into");
    readonly Button save = new() { Content = "Save on this PC...", Margin = new(8, 0, 0, 0) };
    readonly Button putBack = new() { Content = "Put back in the keyboard", Margin = new(0, 0, 8, 0) }, delete = new() { Content = "Delete file..." };
    readonly TextBlock fileNote = Note("");
    readonly ComboBox rates = Box("Polling rate");
    readonly Button applyRate = new() { Content = "Apply", MinWidth = 90, Margin = new(8, 0, 0, 0) };
    readonly TextBlock rateNote = Note("", 0);
    readonly ComboBox bluetooth = Box("Sleep with Bluetooth"), receiver = Box("Sleep with the 2.4 GHz receiver"), deep = Box("Deep sleep with Bluetooth");
    readonly Button applySleep = new() { Content = "Apply sleep times", HorizontalAlignment = HorizontalAlignment.Left };
    readonly Button reset = new() { Content = "Factory reset...", HorizontalAlignment = HorizontalAlignment.Left };

    readonly TextBlock cableNote = Space(Note("", 0));

    /// <summary>As the keyboard last reported it.</summary>
    /// <param name="Saved">The polling rate in the keyboard.</param>
    sealed record State(int Profile, int? Saved, SleepTimes Sleep, bool Wireless, bool Socd, bool RadioRate)
    {
        /// <summary>The polling rate that counts on this connection.</summary>
        public int? Rate => Wireless && Saved > KeyboardSettings.FastestByRadio ? KeyboardSettings.FastestByRadio : Saved;
    }

    /// <summary>The polling rates to choose from.</summary>
    IReadOnlyList<int> Offered => KeyboardSettings.RatesBy(radio: current?.Wireless == true);
    State? current;
    /// <summary>The chosen file, if it can be used.</summary>
    KeyboardBackup? backup;

    /// <summary>Where copies of the profiles are kept on this PC.</summary>
    public LayerStore? Store { get; set; }

    /// <summary>Asks what to call a copy; null means not to save one. Tests answer by themselves.</summary>
    public Func<string, string?> AskName { get; set; }
    bool busy, filling;

    /// <summary>Finds the keyboard's settings interface; null if the keyboard is not there.</summary>
    public Func<IFeaturePipe?> Open { get; set; } = () => null;

    /// <summary>Whether this keyboard's firmware applies the polling rate to key presses.</summary>
    public Func<bool> RateWorks { get; set; } = () => false;

    /// <summary>Keys may do something else now: another profile, copied key functions or a factory reset.</summary>
    public event Action? KeysChanged;
    /// <summary>The keyboard was reset, also its lighting.</summary>
    public event Action? WasReset;

    static ComboBox Box(string name)
    {
        var box = new ComboBox { MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(box, name);
        return box;
    }

    public KeyboardPage()
    {
        AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Polite);
        Children.Add(Docked(Dock.Top, new DockPanel { Margin = new(0, 0, 0, 12), MinHeight = 32, LastChildFill = false, Children = { result, again } }));
        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sections });
        foreach (var box in new[] { switches, keys, socd })
            box.Margin = new(0, 0, 16, 0);
        rates.ItemsSource = Offered.Select(r => $"{r} Hz").ToList();
        from.ItemsSource = Enumerable.Range(1, KeyboardSettings.Profiles).Select(p => $"Profile {p}").ToList();
        what.ItemsSource = Enumerable.Range(1, KeyboardSettings.Profiles).Select(p => $"Only profile {p}").Prepend("Everything, all 4 profiles").ToList();
        what.SelectedIndex = 0;
        into.ItemsSource = Enumerable.Range(1, KeyboardSettings.Profiles).Select(p => $"into profile {p}").ToList();
        into.Margin = new(8, 0, 0, 0);
        into.MinWidth = 140;
        AskName = suggestion => NameDialog.Ask(Window.GetWindow(this)!, suggestion, "Save on this PC", "File name");

        foreach (var element in new UIElement[]
        {
            Heading("Profile"),
            Side(profiles, useProfile),
            Space(Note("The keyboard has 4 profiles. Each has its own key functions, switch settings and SOCD groups. Fn + Z, X, C and V switch between them too.", 0)),
            Row("Copy from", from),
            Row("Copy to", to),
            Row("What to copy", Side(switches, keys, socd)),
            Row("", copy),
            Heading("Profiles on this PC", 16),
            Space(Note("Keeps a copy in a file next to this app. Installing firmware resets the keyboard. The Firmware tab can save everything before and put it back afterwards.", 0)),
            Row("Save", Side(what, save)),
            Row("Saved file", files),
            fileNote,
            Row("Put back", Side(part, into)),
            Row("", Side(putBack, delete)),
            Note("A profile holds key functions, switch settings and SOCD groups. Everything also has the functions with Fn, switch types, sleep times and polling rate. Never included: macros, the calibration and the keyboard's own lighting effect."),
            Heading("Polling rate", 16),
            Side(rates, applyRate),
            Space(rateNote),
            Heading("Sleep without a cable", 16),
            Row("With Bluetooth, after", bluetooth),
            Row("With the 2.4 GHz receiver, after", receiver),
            Row("With Bluetooth, deep sleep after another", deep),
            Note("Deep sleep saves more battery, but waking up and connecting again takes longer. By cable the keyboard never sleeps."),
            Row("", applySleep),
            Heading("Factory reset", 16),
            Space(Note("Puts everything in the keyboard back to how it was when new. This app's lighting layers and presets stay.", 0)),
            reset,
            cableNote
        })
            sections.Children.Add(element);
        copy.HorizontalAlignment = HorizontalAlignment.Left;

        foreach (var box in new[] { profiles, from, to, rates, bluetooth, receiver, deep, what, part, into })
            box.SelectionChanged += (_, _) => ShowButtons();
        from.SelectionChanged += (_, _) => FillTo();
        foreach (var box in new[] { switches, keys, socd })
        {
            box.Checked += (_, _) => ShowButtons();
            box.Unchecked += (_, _) => ShowButtons();
        }
        useProfile.Click += async (_, _) =>
        {
            int wanted = profiles.SelectedIndex;
            if (await Work($"Changing to profile {wanted + 1}...", k => k.UseProfile(wanted), _ => $"The keyboard uses profile {wanted + 1}."))
                KeysChanged?.Invoke();
        };
        copy.Click += async (_, _) => await Copy();
        save.Click += async (_, _) => await Save();
        putBack.Click += async (_, _) => await PutBack();
        delete.Click += (_, _) => Delete();
        files.SelectionChanged += (_, _) => { if (!filling) ShowFile(); };
        part.SelectionChanged += (_, _) => { if (ChosenPart is { } p) into.SelectedIndex = p; };
        applyRate.Click += async (_, _) =>
        {
            int wanted = Offered[rates.SelectedIndex];
            await Work($"Saving {wanted} Hz...", k => k.SetPollingRate(wanted), s => $"Saved in the keyboard: {s.Rate} Hz.");
        };
        applySleep.Click += async (_, _) =>
        {
            if (Chosen is { } wanted)
                await Work("Saving the sleep times...", k => k.SaveSleep(wanted), _ => "The sleep times are saved in the keyboard.");
        };
        reset.Click += async (_, _) => await Reset();
        again.Click += async (_, _) => await Read();
        IsVisibleChanged += async (_, _) =>
        {
            if (!IsVisible)
                return;
            FillFiles(files.SelectedItem as string);
            await Read();
        };
        filling = true;
        from.SelectedIndex = 0;
        filling = false;
        FillTo();
        rateNote.Text = RateNote;
    }

    static T Space<T>(T element) where T : FrameworkElement
    {
        element.Margin = new(0, 8, 0, 14);
        return element;
    }

    Task<bool> Read() => Work("Reading from the keyboard...", _ => { }, s => $"The keyboard uses profile {s.Profile + 1}{(s.Rate is { } rate ? $" and a polling rate of {rate} Hz" : "")}.");

    async Task Copy()
    {
        int source = from.SelectedIndex;
        int[] targets = to.SelectedIndex == to.Items.Count - 1 ? [.. Others(source)] : [Others(source).ElementAt(to.SelectedIndex)];
        var (a, b, c) = (switches.IsChecked == true, socd is { IsChecked: true, IsEnabled: true }, keys.IsChecked == true);
        string where = targets.Length > 1 ? "the other 3 profiles" : $"profile {targets[0] + 1}";
        string[] what = [.. new[] { (a, "switch settings"), (c, "key functions"), (b, "SOCD groups") }.Where(w => w.Item1).Select(w => w.Item2)];
        string list = what.Length == 1 ? what[0] : $"{string.Join(", ", what[..^1])} and {what[^1]}";
        if (Confirm($"This replaces the {list} of {where} with those of profile {source + 1}. It cannot be undone. Go on?")
            && await Work("Copying. This takes a few seconds...", k => k.CopyProfile(source, targets, a, b, c), _ => $"Copied from profile {source + 1} to {where}."))
            KeysChanged?.Invoke();
    }

    // ---- Copies on this PC ----

    /// <summary>The profile in the file to put back, or null for everything.</summary>
    int? ChosenPart => (part.SelectedItem as ComboBoxItem)?.Tag as int?;

    void FillFiles(string? select)
    {
        var names = Store?.BackupNames ?? [];
        filling = true;
        files.ItemsSource = names;
        files.SelectedIndex = Math.Max(names.ToList().FindIndex(n => string.Equals(n, select, StringComparison.CurrentCultureIgnoreCase)), names.Count > 0 ? 0 : -1);
        filling = false;
        ShowFile();
    }

    /// <summary>Reads the chosen file and offers what is in it.</summary>
    void ShowFile()
    {
        backup = null;
        fileNote.Text = "";
        if (files.SelectedItem is string name)
            try
            {
                backup = Store!.LoadBackup(name);
                fileNote.Text = $"Saved on {backup.Saved:D}, {backup.Saved:t}.";
            }
            catch (Exception e) when (Expected(e) || e is InvalidDataException) { fileNote.Text = $"⚠ {e.Message}"; }
        else
            fileNote.Text = "Nothing is saved yet.";
        part.ItemsSource = backup is null ? null : (backup.Whole is null ? [] : new[] { new ComboBoxItem { Content = "Everything" } })
            .Concat(backup.Profiles.Keys.Order().Select(p => new ComboBoxItem { Content = backup.Whole is null ? $"Profile {p + 1}" : $"Only profile {p + 1}", Tag = p })).ToList();
        part.SelectedIndex = backup is null ? -1 : 0;
        ShowButtons();
    }

    async Task Save()
    {
        int? only = what.SelectedIndex == 0 ? null : what.SelectedIndex - 1;
        if (AskName(only is { } p ? $"Profile {p + 1}" : $"Keyboard {DateTime.Now:yyyy-MM-dd}") is not { } name || Store!.BackupExists(name) && !Confirm($"Replace the file \"{name}\"?"))
            return;
        KeyboardBackup? read = null;
        if (!await Work("Reading from the keyboard. This takes a few seconds...", k => read = k.ReadBackup(only, At("Reading")), _ => ""))
            return;
        try
        {
            Store.SaveBackup(name, read!);
            result.Text = $"Saved on this PC as \"{name}\", in {Store.Profiles}";
        }
        catch (Exception e) when (Expected(e)) { result.Text = $"The file could not be saved. {e.Message}"; }
        FillFiles(name);
    }

    /// <summary>Shows on the page which profile the keyboard is at.</summary>
    Action<int> At(string doing) => p => Dispatcher.BeginInvoke(() => { if (busy) result.Text = $"{doing} profile {p + 1}. Please do not unplug the keyboard..."; });

    async Task PutBack()
    {
        if (backup is not { } file)
            return;
        string name = (string)files.SelectedItem, saved = $"saved on {file.Saved:D}, {file.Saved:t}";
        int target = into.SelectedIndex;
        int? only = ChosenPart;
        if (!Confirm((only is { } p
                ? $"This replaces the key functions, switch settings and SOCD groups of profile {target + 1} in the keyboard with those of profile {p + 1} in \"{name}\", {saved}."
                : $"This replaces the key functions, switch settings and SOCD groups of all 4 profiles, the functions with Fn, the switch types, the sleep times and the polling rate in the keyboard with those in \"{name}\", {saved}.")
            + " It cannot be undone. Go on?"))
            return;
        bool done = await Work("Writing to the keyboard. Please do not unplug it...", k =>
        {
            if (only is { } one)
                k.RestoreProfile(file, one, target);
            else
                k.RestoreAll(file, At("Writing"));
        }, _ => only is { } one ? $"Profile {one + 1} from \"{name}\" is now profile {target + 1} in the keyboard." : $"Everything from \"{name}\" is back in the keyboard.");
        if (!done)
            result.Text += " Not everything may have been put back. You can do it again.";
        KeysChanged?.Invoke();
    }

    void Delete()
    {
        if (files.SelectedItem is not string name || !Confirm($"Delete the file \"{name}\" from this PC? This cannot be undone. The keyboard itself stays as it is."))
            return;
        try { Store!.DeleteBackup(name); }
        catch (Exception e) when (Expected(e)) { result.Text = e.Message; }
        FillFiles(null);
    }

    async Task Reset()
    {
        if (!Confirm("This puts the keyboard back to how it was when new. Lost for good, in all 4 profiles:\n\n"
            + "- key functions and macros\n- actuation points, rapid trigger and dead zones\n- SOCD groups\n- the polling rate, sleep times and the keyboard's own lighting\n\n"
            + "Kept: the switch types, the calibration, the firmware, and this app's layers and presets.\n\nReset the keyboard?"))
            return;
        if (await Work("Resetting the keyboard. Please do not unplug it...", k => k.FactoryReset(), _ => "The keyboard is as it was when new."))
        {
            KeysChanged?.Invoke();
            WasReset?.Invoke();
        }
    }

    /// <summary>Does something with the keyboard in the background, then shows what it reports.</summary>
    async Task<bool> Work(string doing, Action<KeyboardSettings> action, Func<State, string> done)
    {
        if (busy)
            return false;
        busy = true;
        result.Text = doing;
        rateNote.Text = RateNote;
        ShowButtons();
        try
        {
            current = await KeyboardSettings.Use(Open, keyboard =>
            {
                action(keyboard);
                return new State(keyboard.ActiveProfile, keyboard.PollingRate, keyboard.ReadSleep(), keyboard.Wireless, keyboard.ReachesSocd, keyboard.LimitsRadio);
            });
            result.Text = done(current);
        }
        catch (Exception e) when (Expected(e))
        {
            current = null;
            result.Text = e.Message;
        }
        busy = false;
        rateNote.Text = RateNote;
        again.Visibility = current is null ? Visibility.Visible : Visibility.Collapsed;
        Fill();
        return current is not null;
    }

    void Fill()
    {
        filling = true;
        profiles.ItemsSource = Enumerable.Range(0, KeyboardSettings.Profiles).Select(p => $"Profile {p + 1}{(p == current?.Profile ? " (in use)" : "")}").ToList();
        profiles.SelectedIndex = current?.Profile ?? -1;
        rates.ItemsSource = Offered.Select(r => $"{r} Hz").ToList();
        rates.SelectedIndex = current?.Rate is { } rate ? Offered.ToList().IndexOf(rate) : -1;
        FillTime(bluetooth, current?.Sleep.Bluetooth, never: true);
        FillTime(receiver, current?.Sleep.Receiver, never: true);
        FillTime(deep, current?.Sleep.Deep, never: false);
        filling = false;
        ShowButtons();
    }

    /// <summary>The usual times, plus the one the keyboard has now.</summary>
    static void FillTime(ComboBox box, int? seconds, bool never)
    {
        var times = Minutes.Select(m => m * 60).Concat(never ? [0] : []).Concat(seconds is { } now ? [now] : []).Distinct().OrderBy(s => s == 0 ? int.MaxValue : s).ToList();
        box.ItemsSource = times.Select(s => new ComboBoxItem { Content = Time(s), Tag = s }).ToList();
        box.SelectedIndex = seconds is { } chosen ? times.IndexOf(chosen) : -1;
    }

    static string Time(int seconds) => seconds switch
    {
        0 => "never",
        60 => "1 minute",
        3600 => "1 hour",
        _ when seconds % 3600 == 0 => $"{seconds / 3600} hours",
        _ when seconds % 60 == 0 => $"{seconds / 60} minutes",
        _ => $"{seconds} seconds"
    };

    SleepTimes? Chosen => bluetooth.SelectedItem is ComboBoxItem { Tag: int a } && receiver.SelectedItem is ComboBoxItem { Tag: int b } && deep.SelectedItem is ComboBoxItem { Tag: int c } ? new(a, b, c) : null;

    static IEnumerable<int> Others(int profile) => Enumerable.Range(0, KeyboardSettings.Profiles).Where(p => p != profile);

    void FillTo()
    {
        to.ItemsSource = Others(from.SelectedIndex).Select(p => $"Profile {p + 1}").Append("All others").ToList();
        to.SelectedIndex = 0;
    }

    string RateNote => current?.RadioRate == true
        ? "Key presses are sent at most this many times a second. The same setting counts by cable and by 2.4 GHz. "
            + (current is not { Wireless: true } ? "By 2.4 GHz the fastest is 4000 Hz, also if 8000 Hz is set here. "
                : current.Saved > KeyboardSettings.FastestByRadio ? $"4000 Hz is the fastest by 2.4 GHz. By cable the keyboard uses the {current.Saved} Hz that are saved, until you choose another rate here. "
                : "4000 Hz is the fastest by 2.4 GHz; 8000 Hz can be chosen by cable. ")
            + "Lower rates add a little delay: up to 1 ms at 1000 Hz, 8 ms at 125 Hz."
        : current?.Wireless == true
        ? "This only limits key presses by cable. For 2.4 GHz too, the keyboard needs the custom firmware, version 6."
        : RateWorks()
        ? "Key presses are sent at most this many times a second, by cable. Lower rates add a little delay: up to 1 ms at 1000 Hz, 8 ms at 125 Hz. For 2.4 GHz too, the keyboard needs the custom firmware, version 6."
        : "With this keyboard's firmware, the rate only affects its built-in mouse test. Key presses are always sent as fast as USB allows, up to 8000 times a second.";

    void ShowButtons()
    {
        if (filling)
            return;
        bool ready = !busy && current is not null;
        bool wireless = current?.Wireless == true;
        sections.IsEnabled = ready;
        socd.IsEnabled = current?.Socd != false;
        reset.IsEnabled = what.IsEnabled = save.IsEnabled = !wireless;
        putBack.IsEnabled = !wireless && backup is not null;
        part.IsEnabled = !wireless && part.Items.Count > 1;
        into.IsEnabled = !wireless;
        into.Visibility = ChosenPart is null ? Visibility.Collapsed : Visibility.Visible;
        files.IsEnabled = files.Items.Count > 0;
        delete.IsEnabled = files.SelectedItem is not null;
        cableNote.Text = $"{(current?.Socd == false ? "SOCD groups, copies" : "Copies")} on this PC and the factory reset only work by cable.";
        cableNote.Visibility = wireless ? Visibility.Visible : Visibility.Collapsed;
        useProfile.IsEnabled = ready && profiles.SelectedIndex >= 0 && profiles.SelectedIndex != current!.Profile;
        copy.IsEnabled = ready && (switches.IsChecked == true || keys.IsChecked == true || socd is { IsChecked: true, IsEnabled: true });
        applyRate.IsEnabled = ready && rates.SelectedIndex >= 0 && Offered[rates.SelectedIndex] != current!.Rate;
        applySleep.IsEnabled = ready && Chosen is { Valid: true } wanted && wanted != current!.Sleep;
    }
}
