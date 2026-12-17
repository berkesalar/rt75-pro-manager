using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Rt75.App;

public partial class MainWindow : Window
{
    readonly LayerStack stack;
    readonly Player player;
    readonly RadioPlayer radio;
    readonly LayerStore store;
    readonly AutoSwitcher switcher;
    readonly LinkWatch link;
    readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer linkTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer rateTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    bool rateReady;
    bool filling, openRgbRuns, linked, looking;
    int ticks;

    /// <summary>Set when the app ends; otherwise closing the window only hides it.</summary>
    public bool Quitting { get; set; }
    /// <summary>The window was closed for the first time while the lighting goes on.</summary>
    public event Action? Hidden;
    /// <summary>The connection or the battery changed.</summary>
    public event Action? LinkChanged;
    bool hiddenBefore;

    static readonly (RadioFormat? Format, string Name, string Meaning)[] RadioChoices =
    [
        (RadioFormat.Full, "Full colours", $"At most {RadioPlayer.Most(RadioFormat.Full)} pictures per second."),
        (RadioFormat.Fast, "Faster, coarser colours", $"At most {RadioPlayer.Most(RadioFormat.Fast)} pictures per second, but only 16 steps for red, green and blue."),
        (null, "Off", "The keyboard shows its own lighting on 2.4 GHz.")
    ];

    public MainWindow(LayerStack stack, Player player, RadioPlayer radio, LayerStore store, AutoSwitcher switcher, LinkWatch link)
    {
        (this.stack, this.player, this.radio, this.store, this.switcher, this.link) = (stack, player, radio, store, switcher, link);
        InitializeComponent();
        RadioBox.ItemsSource = RadioChoices.Select(c => c.Name).ToList();
        radio.Format = switcher.Settings.RadioLighting;
        RadioBox.SelectedIndex = Array.FindIndex(RadioChoices, c => c.Format == radio.Format);
        player.Rate = radio.Rate = switcher.Settings.PicturesPerSecond;
        (RateSlider.Minimum, RateSlider.Maximum, RateSlider.Value) = (Player.Fewest, Player.Most, player.Rate);
        rateReady = true;
        RateNote.Text = $"From {Player.Fewest} to {Player.Most}: the keyboard cannot show more than {Player.Most}.";
        rateTimer.Tick += (_, _) => { rateTimer.Stop(); switcher.Save(); };
        KeyboardSettingsPage.Store = store;
        KeyboardSettingsPage.Open = SocdGroupsPage.Open = SwitchSettingsPage.Open = KeyFunctionsPage.Open = link.Open;
        AutomaticPage.Switcher = switcher;
        (FirmwareTab.Store, FirmwareTab.Open, FirmwareTab.Reserve) = (store, link.Open, Reserve);
        FirmwareTab.KeysChanged += FollowKeys;
        switcher.ProfileChanged += FollowKeys;
        KeyboardSettingsPage.KeysChanged += FollowKeys;
        KeyboardSettingsPage.WasReset += TakeControl;
        KeyboardSettingsPage.RateWorks = () => player.PollingRateWorks;
        Preview.Source = player.Latest;
        Preview.KeyClicked += stack.KeyPressed;
        AutostartBox.IsChecked = Autostart.Enabled;
        AutostartBox.Checked += (_, _) => SetAutostart(true);       // not Click, which assistive software does not cause
        AutostartBox.Unchecked += (_, _) => SetAutostart(false);
        Preview.ChosenChanged += () => { if (Preview.Chosen is { } only) choosing?.Invoke(only); };
        statusTimer.Tick += (_, _) => ShowStatus();
        statusTimer.Start();
        linkTimer.Tick += (_, _) => Look();
        linkTimer.Start();
        Look();
        saveTimer.Tick += (_, _) => Save();
        FillLayers(0);
        ShowStatus();
    }

    Layer? Selected => (LayerList.SelectedItem as ListBoxItem)?.Tag as Layer;

    /// <summary>Change layers or settings, and save once things have been quiet for a second.</summary>
    void Change(Action change)
    {
        lock (stack.Sync)
            change();
        saveTimer.Stop();
        saveTimer.Start();
    }

    void Save()
    {
        saveTimer.Stop();
        try { store.Save(stack.Layers); }     // layers are only ever changed on this thread
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"The layers could not be saved.\n\n{e.Message}", Title);
        }
    }

    /// <summary>Gives the keyboard to the Firmware tab alone, or takes it back.</summary>
    async Task Reserve(bool on)
    {
        foreach (TabItem tab in Tabs.Items)
            tab.IsEnabled = !on || tab.IsSelected;
        player.Away = switcher.Away = on;
        for (int i = 0; i < 60 && on && player.State != LinkState.Away; i++)
            await Task.Delay(50);
        if (on && player.State != LinkState.Away)
            throw new KeyboardException("The lighting does not let go of the keyboard. Nothing was changed. Quit the app and start it again.");
        ShowStatus();
    }

    /// <summary>Reaches the keyboard for changing its firmware. Without it, the Firmware tab does nothing.</summary>
    public Func<IUsb>? Usb { set => FirmwareTab.Usb = value; }

    /// <summary>A key was pressed on the RT75 itself. Can be called from any thread.</summary>
    public void KeyPressed(int key) => FirmwareTab.KeyPressed(key);

    /// <summary>False while the firmware is being changed; then the window shows up to tell why.</summary>
    public bool MayQuit
    {
        get
        {
            if (!FirmwareTab.Busy)
                return true;
            Reveal();
            MessageBox.Show(this, "The keyboard's firmware is being changed. The app has to stay open until that is done.", Title);
            return false;
        }
    }
    public bool ChangesFirmware => FirmwareTab.Busy;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (FirmwareTab.Busy && !Quitting)
        {
            e.Cancel = true;
            return;
        }
        if (saveTimer.IsEnabled)
            Save();
        if (rateTimer.IsEnabled)
        {
            rateTimer.Stop();
            switcher.Save();
        }
        StopChoosing();
        if (!Quitting)
        {
            e.Cancel = true;
            Hide();
            if (!hiddenBefore)
                Hidden?.Invoke();
            hiddenBefore = true;
        }
        base.OnClosing(e);
    }

    public void Reveal()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    void SetAutostart(bool on)
    {
        if (on == Autostart.Enabled)
            return;
        try { Autostart.Enabled = on; }
        catch (Exception x) when (x is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            MessageBox.Show(this, $"Windows did not allow this change.\n\n{x.Message}", Title);
        }
        AutostartBox.IsChecked = Autostart.Enabled;
    }

    void ShowStatus()
    {
        if (ticks++ % 6 == 0)
        {
            var others = Process.GetProcessesByName("OpenRGB");
            openRgbRuns = others.Length > 0;
            foreach (var p in others)
                p.Dispose();
        }
        if (link.WokeUp)
            Look();                             // sooner than the timer, so that the lights are back soon
        var now = link.Now;
        bool byRadio = now.Link == Link.Receiver;
        var state = byRadio ? radio.State : player.State;
        bool found = byRadio ? now.Awake : state is LinkState.Streaming or LinkState.KeyboardEffect;
        RadioRow.Visibility = byRadio && now.Ours ? Visibility.Visible : Visibility.Collapsed;
        const string ByReceiver = "Connected by the 2.4 GHz receiver";
        string instead = switcher.Preset is { } name ? $". Showing \"{name}\" for a program" : "";
        if (found && !linked)
            FollowKeys();
        linked = found;
        var (text, colour) = state switch
        {
            LinkState.Streaming when byRadio => ($"{ByReceiver}, {radio.PerSecond} pictures per second{instead}", Colors.LimeGreen),
            LinkState.Streaming => ($"Connected, {player.PerSecond} pictures per second{instead}", Colors.LimeGreen),
            LinkState.Paused when byRadio => ("Paused. The keyboard shows its own lighting.", Colors.Gray),
            LinkState.Paused => ("Paused. The keyboard keeps the last picture.", Colors.Gray),
            LinkState.KeyboardEffect => ("An effect was chosen on the keyboard itself.", Colors.Orange),
            LinkState.Away => ("The keyboard's firmware is being changed.", Colors.Orange),
            LinkState.Problem => ($"{player.Problem} Trying again.", Colors.OrangeRed),
            LinkState.TooOld => ($"{ByReceiver}. With this firmware these layers need the cable: lighting by 2.4 GHz needs the custom firmware, version 5 or later. The keyboard shows its own lighting.", Colors.LimeGreen),
            LinkState.Off => ($"{ByReceiver}. The keyboard shows its own lighting.", Colors.LimeGreen),
            _ when byRadio && now.Awake => ($"{ByReceiver}.", Colors.LimeGreen),
            _ when byRadio => ("The receiver is there, but the keyboard does not answer. If it is asleep, press a key on it. Otherwise switch it to 2.4 GHz.", Colors.Orange),
            _ => (KeyboardSettings.NotFound, Colors.Orange)
        };
        if (openRgbRuns)
            (text, colour) = (text + "  OpenRGB is running too: close it, or both will fight over the lights.", Colors.Orange);
        StatusText.Text = text;
        StatusDot.Fill = new SolidColorBrush(colour);
        TakeButton.Visibility = state == LinkState.KeyboardEffect ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.Content = player.Paused ? "Resume" : "Pause";
    }

    /// <summary>Looks which connection there is and asks the receiver for the battery, in the background.</summary>
    async void Look()
    {
        if (looking)
            return;
        looking = true;
        var before = link.Now;
        var now = await Task.Run(() => link.Look(clock.Elapsed));
        looking = false;
        if (now == before)
            return;
        Badge.Show(now);
        if (now.Awake && !before.Awake)
            switcher.TryAgain();
        ShowStatus();
        LinkChanged?.Invoke();
    }

    public LinkInfo LinkNow => link.Now;

    /// <summary>Asks the keyboard which key does what, so that ripples start at the right key.</summary>
    async void FollowKeys()
    {
        try { Keys.Follow((await KeyboardSettings.Use(link.Open, k => k.ReadKeyMap())).Map); }
        catch (Exception e) when (Rows.Expected(e)) { }         // stays with the map it knows
    }

    void Pause_Click(object sender, RoutedEventArgs e) => TogglePause();

    public bool IsPaused => player.Paused;

    public void TogglePause()
    {
        player.Paused = radio.Paused = !player.Paused;
        ShowStatus();
    }

    void Take_Click(object sender, RoutedEventArgs e) => TakeControl();

    void TakeControl()
    {
        player.TakeControl();
        radio.TakeControl();
    }

    void RateSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int rate = (int)Math.Round(RateSlider.Value);
        RateText.Text = rate.ToString();
        if (!rateReady || player.Rate == rate)
            return;
        player.Rate = radio.Rate = switcher.Settings.PicturesPerSecond = rate;
        rateTimer.Stop();       // save once the slider has rested for a second
        rateTimer.Start();
    }

    void RadioBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RadioBox.SelectedIndex < 0)
            return;
        var choice = RadioChoices[RadioBox.SelectedIndex];
        RadioNote.Text = choice.Meaning;
        if (radio.Format == choice.Format)
            return;
        radio.Format = switcher.Settings.RadioLighting = choice.Format;
        switcher.Save();
    }

    // ---- Presets ----

    public IReadOnlyList<string> PresetNames => store.PresetNames;

    void Presets_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = PresetsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Item(string text, Action action)
        {
            var item = new MenuItem { Header = new TextBlock { Text = text } };
            AutomationProperties.SetName(item, text);
            item.Click += (_, _) => action();
            return item;
        }
        var names = PresetNames;
        foreach (string name in names)
            menu.Items.Add(Item(name, () => UsePreset(name)));
        if (names.Count > 0)
            menu.Items.Add(new Separator());
        menu.Items.Add(Item("Save as preset...", SavePreset));
        if (names.Count > 0)
        {
            var delete = Item("Delete", () => { });
            foreach (string name in names)
                delete.Items.Add(Item(name, () => DeletePreset(name)));
            menu.Items.Add(delete);
        }
        menu.IsOpen = true;
    }

    public void UsePreset(string name) => WithFiles(() =>
    {
        var layers = store.LoadPreset(name);
        if (stack.Layers.Count > 0 && !store.IsSaved(stack.Layers) &&
            MessageBox.Show($"Your current layers are not saved as a preset. Replace them with \"{name}\"?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        Change(() =>
        {
            stack.Layers.Clear();
            stack.Layers.AddRange(layers);
        });
        lastPreset = name;
        FillLayers(0);
    });

    string lastPreset = "";

    void SavePreset() => WithFiles(() =>
    {
        if (NameDialog.Ask(this, lastPreset) is not { } name || store.PresetExists(name) &&
            MessageBox.Show(this, $"Replace the preset \"{name}\"?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        store.SavePreset(name, stack.Layers);
        lastPreset = name;
    });

    void DeletePreset(string name) => WithFiles(() =>
    {
        if (MessageBox.Show(this, $"Delete the preset \"{name}\"? This cannot be undone.", Title, MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            store.DeletePreset(name);
    });

    void WithFiles(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(e.Message, Title);
        }
    }

    // ---- Layer list ----

    void FillLayers(int select)
    {
        filling = true;
        LayerList.Items.Clear();
        foreach (var layer in stack.Layers)
        {
            var on = new CheckBox { IsChecked = layer.Enabled, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Show this layer" };
            on.Checked += (_, _) => Change(() => layer.Enabled = true);
            on.Unchecked += (_, _) => Change(() => layer.Enabled = false);
            var name = new TextBlock { Text = layer.Effect.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 0, 0) };
            var item = new ListBoxItem { Tag = layer, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { on, name } } };
            AutomationProperties.SetName(item, layer.Effect.Name);
            AutomationProperties.SetName(on, $"Show {layer.Effect.Name}");
            LayerList.Items.Add(item);
        }
        LayerList.SelectedIndex = Math.Min(select, LayerList.Items.Count - 1);
        LayerList.ScrollIntoView(LayerList.SelectedItem);
        filling = false;
        Preview.Chosen = null;
        FillSettings();
    }

    void LayerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (filling)
            return;
        Preview.Chosen = null;
        FillSettings();
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AddButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var (group, effects) in Effects.Groups)
        {
            var entry = new MenuItem { Header = group };
            foreach (var make in effects)
            {
                var item = new MenuItem { Header = make().Name };
                item.Click += (_, _) =>
                {
                    Change(() => stack.Layers.Insert(0, new(make())));
                    FillLayers(0);
                };
                entry.Items.Add(item);
            }
            menu.Items.Add(entry);
        }
        menu.IsOpen = true;
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } layer)
            return;
        int at = LayerList.SelectedIndex;
        Change(() => stack.Layers.Remove(layer));
        FillLayers(at);
    }

    void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    void Down_Click(object sender, RoutedEventArgs e) => Move(1);

    void Move(int by)
    {
        int from = LayerList.SelectedIndex, to = from + by;
        if (from < 0 || to < 0 || to >= stack.Layers.Count)
            return;
        Change(() => (stack.Layers[from], stack.Layers[to]) = (stack.Layers[to], stack.Layers[from]));
        FillLayers(to);
    }

    // ---- Settings of the selected layer ----

    void StopChoosing()
    {
        if (Preview.Chosen is null)
            return;
        Preview.Chosen = null;
        FillSettings();
    }

    void AddKeys(Layer layer)
    {
        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) };
        var row = new WrapPanel { Children = { count } };
        void Count() => count.Text = layer.Only is { } only ? $"{only.Count(on => on)} of {only.Length} keys" : "All keys";
        void Set(bool[] only)
        {
            Change(() => layer.Only = only.All(on => on) ? null : [.. only]);
            Count();
        }
        Button Add(string text, Action action)
        {
            var button = new Button { Content = text, Margin = new(0, 0, 6, 0) };
            button.Click += (_, _) => action();
            row.Children.Add(button);
            return button;
        }
        Count();
        if (Preview.Chosen is null)
            Add("Choose keys", () =>
            {
                choosing = Set;
                Preview.Chosen = layer.Only is { } only ? [.. only] : [.. Keys.All.Select(_ => true)];
                FillSettings();
            });
        else
        {
            void All(bool on)
            {
                Preview.Chosen = [.. Keys.All.Select(_ => on)];
                Set(Preview.Chosen);
            }
            choosing = Set;
            Add("Done", StopChoosing);
            Add("All", () => All(true));
            Add("None", () => All(false));
        }
        AddRow("Shows on", row);
        if (Preview.Chosen is not null)
            SettingsPanel.Children.Add(new TextBlock { Text = "Click keys in the picture above, or drag over them, to add or remove them.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new(190, -4, 0, 10) });
    }

    /// <summary>Takes over the keys chosen in the preview for the layer being edited.</summary>
    Action<bool[]>? choosing;

    void FillSettings()
    {
        SettingsPanel.Children.Clear();
        int at = LayerList.SelectedIndex;
        RemoveButton.IsEnabled = at >= 0;
        UpButton.IsEnabled = at > 0;
        DownButton.IsEnabled = at >= 0 && at < stack.Layers.Count - 1;
        if (Selected is not { } layer)
        {
            SettingsPanel.Children.Add(new TextBlock { Text = "Add a layer to start.", Opacity = 0.7 });
            return;
        }
        SettingsPanel.Children.Add(new TextBlock { Text = layer.Effect.Name, FontWeight = FontWeights.SemiBold, FontSize = 18, Margin = new(0, 0, 0, 12) });
        AddKeys(layer);
        foreach (var setting in layer.Effect.Settings)
        {
            if (setting is NumberSetting n)
                AddSlider(n.Label, n.Min, n.Max, n.Step, n.Value, "0.##", v => n.Value = v);
            else if (setting is ColoursSetting c)
                AddColours(c);
            else if (setting is ChoiceSetting choice)
                AddChoice(choice.Label, choice.Options, choice.Value, v => choice.Value = v);
            else if (setting is SwitchSetting w)
                AddSwitch(w);
        }
        AddSlider("Opacity", 0, 100, 1, layer.Opacity * 100, "0'%'", v => layer.Opacity = v / 100);

        AddChoice("Blending", Enum.GetNames<Blend>(), (int)layer.Blend, v => layer.Blend = (Blend)v);
    }

    void AddChoice(string label, IReadOnlyList<string> options, int value, Action<int> set)
    {
        var box = new ComboBox { ItemsSource = options, SelectedIndex = value, MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(box, label);
        box.SelectionChanged += (_, _) => Change(() => set(box.SelectedIndex));
        AddRow(label, box);
    }

    void AddSwitch(SwitchSetting setting)
    {
        var box = new CheckBox { IsChecked = setting.Value };
        AutomationProperties.SetName(box, setting.Label);
        box.Checked += (_, _) => Change(() => setting.Value = true);
        box.Unchecked += (_, _) => Change(() => setting.Value = false);
        AddRow(setting.Label, box);
    }

    void AddRow(string label, FrameworkElement control)
    {
        var row = new DockPanel { Margin = new(0, 0, 0, 10) };
        var text = new TextBlock { Text = label, Width = 190, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(text, Dock.Left);
        row.Children.Add(text);
        row.Children.Add(control);
        SettingsPanel.Children.Add(row);
    }

    void AddSlider(string label, double min, double max, double step, double value, string format, Action<double> set)
    {
        var slider = new Slider
        {
            Minimum = min, Maximum = max, Value = value, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 4
        };
        AutomationProperties.SetName(slider, label);
        var number = new TextBlock { Text = value.ToString(format), Width = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) =>
        {
            number.Text = e.NewValue.ToString(format);
            Change(() => set(e.NewValue));
        };
        DockPanel.SetDock(number, Dock.Right);
        AddRow(label, new DockPanel { Children = { number, slider } });
    }

    void AddColours(ColoursSetting setting)
    {
        var panel = new WrapPanel();
        void Set(List<Rgb> colours)
        {
            Change(() => setting.Colours = colours);
            Fill();
        }
        void Replace(int at, Rgb colour) => Set([.. setting.Colours.Select((c, i) => i == at ? colour : c)]);
        void Fill()
        {
            panel.Children.Clear();
            for (int i = 0; i < setting.Colours.Count; i++)
            {
                int at = i;
                var colour = setting.Colours[i];
                var swatch = new Button
                {
                    Width = 34, Height = 34, Padding = new(0), ToolTip = "Choose a colour",
                    Content = new Border { Width = 24, Height = 24, CornerRadius = new(4), Background = new SolidColorBrush(Color.FromRgb(colour.R, colour.G, colour.B)) }
                };
                swatch.Click += (_, _) =>
                {
                    using var dialog = new Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(colour.R, colour.G, colour.B) };
                    if (dialog.ShowDialog() == Forms.DialogResult.OK)
                        Replace(at, new(dialog.Color.R, dialog.Color.G, dialog.Color.B));
                };
                var code = new TextBox { Text = colour.ToString(), Width = 92, Margin = new(4, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
                void Typed()
                {
                    if (!panel.Children.Contains((UIElement)code.Parent))
                        return;                 // already replaced by a newer row
                    if (!Rgb.TryParse(code.Text, out var typed))
                        code.Text = colour.ToString();
                    else if (typed != colour)
                        Replace(at, typed);
                }
                code.LostKeyboardFocus += (_, _) => Typed();
                code.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Typed(); };
                var one = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 14, 8), Children = { swatch, code } };
                if (setting.Colours.Count > 1)
                {
                    var remove = new Button { Content = "×", Width = 30, Padding = new(0), Margin = new(4, 0, 0, 0), ToolTip = "Remove this colour" };
                    remove.Click += (_, _) => Set([.. setting.Colours.Where((_, j) => j != at)]);
                    one.Children.Add(remove);
                }
                panel.Children.Add(one);
            }
            if (setting.Colours.Count < setting.Most)
            {
                var add = new Button { Content = "Add colour", Margin = new(0, 0, 0, 8) };
                add.Click += (_, _) => Set([.. setting.Colours, new Rgb(255, 255, 255)]);
                panel.Children.Add(add);
            }
            if (setting.Most > 4)
            {
                var sets = new Button { Content = "Colour sets", Margin = new(setting.Colours.Count < setting.Most ? 6 : 0, 0, 0, 8) };
                sets.Click += (_, _) =>
                {
                    var menu = new ContextMenu { PlacementTarget = sets, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                    foreach (var (name, colours) in ColourSets.All)
                    {
                        var item = new MenuItem { Header = name };
                        item.Click += (_, _) => Set([.. colours]);
                        menu.Items.Add(item);
                    }
                    menu.IsOpen = true;
                };
                panel.Children.Add(sets);
            }
        }
        Fill();
        AddRow(setting.Label, panel);
    }
}
