using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static Rt75.App.Rows;

namespace Rt75.App;

/// <summary>
/// When keys count as pressed: actuation point, rapid trigger, dead zones and the type of switch. The keyboard stores all of it, for
/// the active profile. It is read whenever the page is shown and written only by Apply; other changes are kept until then.
/// </summary>
public sealed class SwitchPage : Grid
{
    static readonly Rgb Plain = new(0x2B, 0x2B, 0x30), Rapid = new(0x1E, 0x6B, 0x45), Deep = new(0x2E, 0x7D, 0xE0), Pressed = new(0xE0, 0x9A, 0x20);

    readonly TextBlock profileText = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly Button undo = new() { Content = "Undo changes", Margin = new(0, 0, 8, 0) }, apply = new() { Content = "Apply", MinWidth = 90 };
    readonly Button again = new() { Content = "Try again", Margin = new(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock result = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly KeyboardPreview board = new() { Dim = false, Chosen = new bool[Keys.All.Length] };
    readonly Button calibrate = new() { Content = "Calibrate...", Margin = new(0, 0, 24, 0) };
    readonly CheckBox live = new() { Content = "Show live depth", Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer liveTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    readonly TextBlock legend = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
    readonly CalibrationView calibration = new() { Visibility = Visibility.Collapsed };
    readonly StackPanel choose = new() { Orientation = Orientation.Horizontal };
    readonly StackPanel details = new() { Margin = new(0, 0, 16, 0) };

    KeySwitch[] shown = [.. Keys.All.Select(_ => new KeySwitch())];
    KeySwitch[]? saved;                         // as the keyboard last reported them; null if it could not be asked
    int profile;
    bool busy, filling, failed, releaseApart, wireless;
    volatile int[]? depths;                     // how far every key is down, while that is shown
    CancellationTokenSource? following;

    /// <summary>Finds the keyboard's settings interface; null if the keyboard is not there.</summary>
    public Func<IFeaturePipe?> Open
    {
        get => calibration.Open;
        set => calibration.Open = value;
    }

    List<int> Chosen => [.. Enumerable.Range(0, Keys.All.Length).Where(i => board.Chosen![i])];
    bool Edited => saved is not null && !shown.SequenceEqual(saved);

    public SwitchPage()
    {
        Margin = new(20, 16, 20, 20);
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new(1.1, GridUnitType.Star), GridLength.Auto, new(1, GridUnitType.Star) })
            RowDefinitions.Add(new() { Height = height });
        AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Polite);

        Put(0, new DockPanel { Children = { Docked(Dock.Right, new StackPanel { Orientation = Orientation.Horizontal, Children = { calibrate, undo, apply } }), profileText } });
        Put(1, new DockPanel { Margin = new(0, 10, 0, 10), MinHeight = 32, LastChildFill = false, Children = { result, again } });
        Put(2, board);
        Put(3, new DockPanel
        {
            Margin = new(0, 10, 0, 12),
            Children =
            {
                Docked(Dock.Left, choose),
                Docked(Dock.Left, live),
                legend
            }
        });
        Put(4, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = details });
        Put(0, calibration);
        SetRowSpan(calibration, RowDefinitions.Count);

        void Chooser(string text, Func<Key, bool> which)
        {
            var button = new Button { Content = text, Margin = new(0, 0, 6, 0) };
            button.Click += (_, _) => Choose([.. Keys.All.Select(which)]);
            choose.Children.Add(button);
        }
        Chooser("Select all", _ => true);
        Chooser("Select W A S D", k => k.Name is "W" or "A" or "S" or "D");
        Chooser("Select none", _ => false);

        board.Source = picture =>
        {
            for (int i = 0; i < picture.Length; i++)
                picture[i] = depths is not { } d ? shown[i].RapidTrigger ? Rapid : Plain
                    : d[i] >= (saved ?? shown)[i] switch { var k => k.Top + k.Press } ? Pressed
                    : Rgb.From(System.Numerics.Vector4.Lerp(Plain.With(1), Deep.With(1), Math.Min(1, d[i] / (float)KeySwitch.Steps(KeySwitch.MaxPoint))));
        };
        live.Checked += async (_, _) => await ShowLive();
        live.Unchecked += (_, _) => following?.Cancel();
        liveTimer.Tick += (_, _) => ShowNotes();
        calibrate.Click += (_, _) => ShowCalibration(true);
        calibration.Closed += async () =>
        {
            ShowCalibration(false);
            await Read();
        };
        board.ChosenChanged += () => { releaseApart = false; FillDetails(); };
        undo.Click += (_, _) => { shown = [.. saved!]; Choose(board.Chosen!); ShowState(); };
        apply.Click += async (_, _) => await Save();
        again.Click += async (_, _) => await Read();
        IsVisibleChanged += async (_, _) =>
        {
            if (IsVisible)
                await Read();
            else
                live.IsChecked = false;
        };
        Fill();
    }

    void Put(int row, UIElement element)
    {
        SetRow(element, row);
        Children.Add(element);
    }

    void Choose(bool[] keys)
    {
        board.Chosen = keys;
        releaseApart = false;
        FillDetails();
    }

    // ---- The keyboard ----

    Task Read() => Work("Reading from the keyboard...", _ => { }, null);

    Task Save()
    {
        var (wanted, to) = (shown.ToArray(), profile);
        return Work("Saving in the keyboard...", k => k.SaveSwitches(wanted, to), $"Saved in the keyboard, for profile {to + 1}.");
    }

    /// <summary>Does something with the keyboard in the background, then reads its switch settings.</summary>
    async Task Work(string doing, Action<KeyboardSettings> action, string? done)
    {
        if (busy)
            return;
        busy = true;
        again.Visibility = Visibility.Collapsed;
        ShowState(doing);
        string? message = null;
        try
        {
            var read = await KeyboardSettings.Use(Open, keyboard =>
            {
                action(keyboard);
                wireless = keyboard.Wireless;
                return keyboard.ReadSwitches();
            });
            message = done;
            bool edited = Edited && done is null;
            if (edited && read.Profile != profile)
            {
                message = $"The keyboard now uses profile {read.Profile + 1}. The changes to profile {profile + 1} that were not applied are gone.";
                edited = false;
            }
            (saved, profile) = read;
            if (!edited)
                shown = [.. saved];
        }
        catch (Exception e) when (Expected(e))
        {
            message = e.Message;
            // Changes that were not applied stay on the page; they are compared with the keyboard again after "Try again".
            again.Visibility = Visibility.Visible;
            failed = true;
            busy = false;
            Fill(message);
            return;
        }
        failed = busy = false;
        Fill(message);
    }

    /// <summary>Asks for the depth of every key again and again, until that is switched off or the page is left.</summary>
    async Task ShowLive()
    {
        var mine = following = new();
        liveTimer.Start();
        string? message = null;
        try { await KeyboardSettings.Follow(Open, keyboard => depths = keyboard.ReadDepths(), mine.Token); }
        catch (Exception e) when (Expected(e)) { message = $"The live depth stopped. {e.Message}"; }
        if (following != mine)
            return;                             // switched on again in the meantime
        liveTimer.Stop();
        depths = null;
        live.IsChecked = false;
        ShowState(message);
    }

    void ShowCalibration(bool show)
    {
        live.IsChecked = false;
        foreach (UIElement part in Children)
            part.Visibility = part == calibration == show ? Visibility.Visible : Visibility.Collapsed;
        calibration.Start();
    }

    // ---- The page ----

    /// <summary>Changes settings on the page, not in the keyboard.</summary>
    void Set(List<int> keys, Func<KeySwitch, KeySwitch> to, bool refill = true)
    {
        if (filling || busy)
            return;
        foreach (int key in keys)
            shown[key] = to(shown[key]);
        if (refill)
            FillDetails();
        ShowState();
    }

    void Fill(string? message = null)
    {
        FillDetails();
        ShowState(message);
    }

    static string Text(int steps) => KeySwitch.Millimetres(steps).ToString("0.###", CultureInfo.InvariantCulture);

    void FillDetails()
    {
        filling = true;
        details.Children.Clear();
        var keys = Chosen;
        if (keys.Count == 0)
            Note("Choose keys first: click them in the picture, or drag across several.", 0);
        else
            FillFor(keys);
        filling = false;
    }

    void FillFor(List<int> keys)
    {
        var first = shown[keys[0]];
        bool Same<T>(Func<KeySwitch, T> of) => keys.All(k => Equals(of(shown[k]), of(first)));
        string names = keys.Count == Keys.All.Length ? "All keys" : string.Join(", ", keys.Take(12).Select(SocdPage.NameOf)) + (keys.Count > 12 ? $" and {keys.Count - 12} more" : "");
        Heading(names, 0);

        Distance(keys, "Actuation point", KeySwitch.MinPoint, KeySwitch.MaxPoint, 0.05, k => k.Press,
            (k, v) => k with { Press = v, Release = k.Release == k.Press && !releaseApart ? v : k.Release });
        Note("How far down a key starts to count as pressed.");
        if (!Same(k => k.RapidTrigger) || !first.RapidTrigger)
        {
            bool apart = releaseApart || keys.Any(k => shown[k].Press != shown[k].Release);
            Tick("Release at the same point", !apart, on =>
            {
                releaseApart = !on;
                Set(keys, k => on ? k with { Release = k.Press } : k);
            });
            if (apart)
            {
                Distance(keys, "Release point", KeySwitch.MinPoint, KeySwitch.MaxPoint, 0.05, k => k.Release, (k, v) => k with { Release = v });
                Note("On the way up, a key stops counting here. Not used with rapid trigger.");
            }
        }

        Heading("Rapid trigger");
        Tick("Rapid trigger", Same(k => k.RapidTrigger) ? first.RapidTrigger : null, on => Set(keys, k => k with { RapidTrigger = on }));
        Note("After the actuation point, a key releases as soon as you let go a little, and presses again as soon as you push down a little. It starts over when you let go completely.");
        if (keys.Any(k => shown[k].RapidTrigger))
        {
            Distance(keys, "Let go this far to release", 0.01, KeySwitch.MaxRapid, 0.01, k => k.RapidRelease, (k, v) => k with { RapidRelease = v }, KeySwitch.MinRapid);
            Distance(keys, "Push down this far to press", 0.01, KeySwitch.MaxRapid, 0.01, k => k.RapidPress, (k, v) => k with { RapidPress = v }, KeySwitch.MinRapid);
            Note("Smaller is faster, but a key may then flicker while you hold it still.");
        }

        Heading("Dead zones");
        Distance(keys, "At the top", 0, KeySwitch.MaxDeadZone, 0.05, k => k.Top, (k, v) => k with { Top = v });
        Note("Ignores this much movement at the start, against accidental touches. The actuation point is counted from here.");
        Distance(keys, "At the bottom", 0, KeySwitch.MaxDeadZone, 0.05, k => k.Bottom, (k, v) => k with { Bottom = v });
        Note("This close to the bottom, a key always counts as pressed.");

        Heading("Switch type");
        var types = new ComboBox { ItemsSource = KeySwitch.Types.Select(t => t.Name).ToList(), MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left };
        types.SelectedIndex = Same(k => k.Type) ? KeySwitch.Types.ToList().FindIndex(t => t.Number == first.Type) : -1;
        AutomationProperties.SetName(types, "Switch type");
        types.SelectionChanged += (_, _) =>
        {
            if (types.SelectedIndex >= 0)
                Set(keys, k => k with { Type = (byte)KeySwitch.Types[types.SelectedIndex].Number }, refill: false);
        };
        Row("Switches in these keys", types);
        if (types.SelectedIndex < 0)
            Note(Same(k => k.Type) ? $"The keyboard has a switch type here that this app does not know (number {first.Type})." : "These keys have different switch types.");
        types.IsEnabled = !wireless;
        if (wireless)
            Note("This can only be changed by cable, and so can the calibration.");
        Note("Only change this after putting in other switches. It applies to all 4 profiles. Click \"Calibrate...\" at the top afterwards.");
        Note("The keyboard treats the three kinds of Magnetic Jade alike, and Outemu like Red Sky Axis.");

        if (keys.Where(k => shown[k].Special).ToList() is { Count: > 0 } special)
            Note($"Given another function in YUNZII's web driver, which is kept: {string.Join(", ", special.Select(SocdPage.NameOf))}.", 0);
        var standard = new Button { Content = "Standard values", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 8), ToolTip = "Everything above as it was when the keyboard was new, except the switch type" };
        standard.Click += (_, _) =>
        {
            releaseApart = false;
            Set(keys, k => new KeySwitch { Mode = k.Mode, Type = k.Type } with { RapidTrigger = false });
        };
        details.Children.Add(standard);
    }

    void Heading(string text, double above = 12) =>
        details.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new(0, above, 0, 10) });

    void Row(string label, FrameworkElement control) => details.Children.Add(Rows.Row(label, control));

    void Note(string text, double left = 190) => details.Children.Add(Rows.Note(text, left));

    /// <summary>A switch; null is for keys that differ.</summary>
    void Tick(string label, bool? value, Action<bool> set)
    {
        var box = new CheckBox { IsChecked = value };
        AutomationProperties.SetName(box, label);
        void Turned(bool on)
        {
            bool focused = box.IsKeyboardFocusWithin;
            set(on);
            if (focused)                        // the row was replaced by a new one
                Again<CheckBox>(label)?.Focus();
        }
        box.Checked += (_, _) => Turned(true);
        box.Unchecked += (_, _) => Turned(false);
        Row(label, box);
    }

    T? Again<T>(string name) where T : FrameworkElement =>
        details.Children.OfType<DockPanel>().SelectMany(r => r.Children.OfType<T>()).FirstOrDefault(c => AutomationProperties.GetName(c) == name);

    /// <summary>A slider with a box for exact values, in mm. The box also takes values between the slider's steps.</summary>
    void Distance(List<int> keys, string label, double min, double max, double step, Func<KeySwitch, int> get, Func<KeySwitch, int, KeySwitch> set, double? least = null)
    {
        int value = get(shown[keys[0]]);
        bool same = keys.All(k => get(shown[k]) == value), own = false;
        var slider = new Slider { Minimum = min, Maximum = max, Value = KeySwitch.Millimetres(value), TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 4, VerticalAlignment = VerticalAlignment.Center };
        var box = new TextBox { Text = same ? Text(value) : "differs", Width = 76, Margin = new(12, 0, 6, 0), TextAlignment = TextAlignment.Right };
        AutomationProperties.SetName(slider, label);
        AutomationProperties.SetName(box, $"{label} in mm");
        void Use(double millimetres)
        {
            if (same && KeySwitch.Steps(millimetres) == value)
                return;
            (value, same) = (KeySwitch.Steps(millimetres), true);
            Set(keys, k => set(k, value), refill: false);
        }
        double? Typed() => double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double typed) && double.IsFinite(typed) ? typed : null;
        void Follow(Action change)              // without taking it for something the user did
        {
            own = true;
            change();
            own = false;
        }
        slider.ValueChanged += (_, e) =>
        {
            if (own)
                return;
            Use(e.NewValue);
            Follow(() => box.Text = Text(value));
        };
        box.TextChanged += (_, _) =>            // at once: otherwise Apply would stay grey until the box is left
        {
            if (own || Typed() is not { } typed || typed < (least ?? min) || typed > max)
                return;
            Use(typed);
            Follow(() => slider.Value = KeySwitch.Millimetres(value));
        };
        void Finish()
        {
            if (Typed() is { } typed)
                Use(Math.Clamp(typed, least ?? min, max));
            Follow(() =>
            {
                slider.Value = KeySwitch.Millimetres(value);
                box.Text = same ? Text(value) : "differs";
            });
        }
        box.LostKeyboardFocus += (_, _) => Finish();
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { Finish(); box.SelectAll(); } };
        box.GotKeyboardFocus += (_, _) => box.SelectAll();
        Row(label, new DockPanel { Children = { Docked(Dock.Right, new TextBlock { Text = "mm", VerticalAlignment = VerticalAlignment.Center }), Docked(Dock.Right, box), slider } });
    }

    void ShowNotes()
    {
        bool now = depths is not null;
        board.Notes = depths is { } d ? [.. d.Select(v => v == 0 ? "" : KeySwitch.Millimetres(v).ToString("0.00", CultureInfo.InvariantCulture))] : [.. shown.Select(k => Text(k.Press))];
        legend.Text = now ? "How far each key is down now, in mm. Orange: past its actuation point." : "The number on a key is its actuation point in mm. Green: rapid trigger is on.";
    }

    /// <summary>The line at the top, the picture and which buttons work.</summary>
    void ShowState(string? message = null)
    {
        ShowNotes();
        profileText.Text = saved is null ? "Switch settings" : $"Settings of profile {profile + 1}, the one the keyboard is using";
        bool ready = !busy && !failed && saved is not null;
        apply.IsEnabled = undo.IsEnabled = ready && Edited;
        live.IsEnabled = !busy && saved is not null;
        calibrate.IsEnabled = live.IsEnabled && !wireless;
        details.IsEnabled = choose.IsEnabled = board.IsEnabled = !busy && saved is not null;
        result.Text = message ?? (failed || saved is null ? result.Text : Edited ? "Not applied yet. The keyboard still uses the old settings." : "The keyboard uses these settings.");
    }
}
