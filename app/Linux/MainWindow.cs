using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using static Rt75.Linux.Rows;

namespace Rt75.Linux;

public sealed class MainWindow : Window
{
    readonly LayerStack stack;
    readonly Player player;
    readonly RadioPlayer radio;
    readonly LayerStore store;
    readonly AutoSwitcher switcher;
    readonly LinkWatch link;
    readonly KeyListener listener;
    readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer linkTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer rateTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    bool rateReady;
    bool filling, openRgbRuns, linked, looking;
    int ticks;

    // ---- What the window is made of ----

    readonly TabControl tabs = new();
    readonly List<(TabItem Tab, IPage Page)> pages = [];
    readonly Button pauseButton = new() { Content = "Pause", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    readonly Button presetsButton = new() { Content = "Presets", Margin = new(0, 0, 8, 0) };
    readonly CheckBox autostartBox = new() { Content = "Start with the desktop", Margin = new(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Button takeButton = new() { Content = "Use my layers again", Margin = new(0, 0, 8, 0), IsVisible = false };
    readonly Ellipse statusDot = new() { Width = 10, Height = 10, Margin = new(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock statusText = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 12, 0) };
    readonly Slider rateSlider = new() { Width = 210, VerticalAlignment = VerticalAlignment.Center, IsSnapToTickEnabled = true, TickFrequency = 1, SmallChange = 1, LargeChange = 10 };
    readonly TextBlock rateText = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 28, Margin = new(8, 0, 0, 0) };
    readonly TextBlock rateNote = new() { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(12, 0, 0, 0) };
    readonly DockPanel radioRow = new() { Margin = new(0, 0, 0, 12), IsVisible = false };
    readonly ComboBox radioBox = new() { MinWidth = 210, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock radioNote = new() { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(12, 0, 0, 0) };
    readonly KeyboardPreview preview = new();
    readonly ListBox layerList = new();
    readonly Button addButton = new() { Content = "Add", Margin = new(0, 0, 6, 0) }, removeButton = new() { Content = "Remove", Margin = new(0, 0, 6, 0) },
        upButton = new() { Content = "Up", Margin = new(0, 0, 6, 0) }, downButton = new() { Content = "Down" };
    readonly StackPanel settingsPanel = new() { Margin = new(0, 0, 16, 0) };
    readonly LinkBadge badge = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 10, 24, 0) };
    readonly SwitchPage switchPage = new();
    readonly KeysPage keysPage = new();
    readonly SocdPage socdPage = new();
    readonly KeyboardPage keyboardPage = new() { Margin = new(20, 16, 20, 20) };
    readonly AutoPage autoPage = new();
    readonly FirmwarePage firmwarePage = new() { Margin = new(20, 16, 20, 20) };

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

    public MainWindow(LayerStack stack, Player player, RadioPlayer radio, LayerStore store, AutoSwitcher switcher, LinkWatch link, KeyListener listener, string folder)
    {
        (this.stack, this.player, this.radio, this.store, this.switcher, this.link, this.listener) = (stack, player, radio, store, switcher, link, listener);
        Title = AppName;
        (Width, Height, MinWidth, MinHeight) = (1000, 820, 760, 620);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (App.Icon is { } icon)
            Icon = icon;
        Build();
        radioBox.ItemsSource = RadioChoices.Select(c => c.Name).ToList();
        radio.Format = switcher.Settings.RadioLighting;
        radioBox.SelectedIndex = Array.FindIndex(RadioChoices, c => c.Format == radio.Format);
        player.Rate = radio.Rate = switcher.Settings.PicturesPerSecond;
        (rateSlider.Minimum, rateSlider.Maximum, rateSlider.Value) = (Player.Fewest, Player.Most, player.Rate);
        rateText.Text = player.Rate.ToString();
        rateReady = true;
        rateNote.Text = $"From {Player.Fewest} to {Player.Most}: the keyboard cannot show more than {Player.Most}.";
        rateTimer.Tick += (_, _) => { rateTimer.Stop(); switcher.Save(); };
        keyboardPage.Store = store;
        keyboardPage.Open = socdPage.Open = switchPage.Open = keysPage.Open = link.Open;
        switchPage.BlockKeys = on => listener.Hold = on;
        autoPage.Switcher = switcher;
        (firmwarePage.Store, firmwarePage.Open, firmwarePage.Reserve, firmwarePage.Folder) = (store, link.Open, Reserve, System.IO.Path.Combine(folder, "firmware"));
        firmwarePage.KeysChanged += FollowKeys;
        switcher.ProfileChanged += FollowKeys;
        keyboardPage.KeysChanged += FollowKeys;
        keyboardPage.WasReset += TakeControl;
        keyboardPage.RateWorks = () => player.PollingRateWorks;
        preview.Source = player.Latest;
        preview.KeyClicked += stack.KeyPressed;
        autostartBox.IsChecked = Autostart.Enabled;
        autostartBox.IsCheckedChanged += async (_, _) => await SetAutostart(autostartBox.IsChecked == true);
        preview.ChosenChanged += () => { if (preview.Chosen is { } only) choosing?.Invoke(only); };
        statusTimer.Tick += (_, _) => ShowStatus();
        statusTimer.Start();
        linkTimer.Tick += (_, _) => Look();
        linkTimer.Start();
        Look();
        saveTimer.Tick += (_, _) => Save();
        FillLayers(0);
        ShowStatus();
        Dialogs.Owner = this;
    }

    void Build()
    {
        var top = new DockPanel { Margin = new(0, 0, 0, 12) };
        foreach (var right in new Control[] { pauseButton, presetsButton, autostartBox, takeButton })
            top.Children.Add(Docked(Dock.Right, right));
        top.Children.Add(statusDot);
        top.Children.Add(statusText);
        AutomationProperties.SetName(rateSlider, "Pictures per second");
        AutomationProperties.SetName(radioBox, "Lighting by 2.4 GHz");
        var rateRow = new DockPanel
        {
            Margin = new(0, 0, 0, 12),
            Children = { new TextBlock { Text = "Pictures per second", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) }, rateSlider, rateText, rateNote }
        };
        radioRow.Children.Add(new TextBlock { Text = "Lighting by 2.4 GHz", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        radioRow.Children.Add(radioBox);
        radioRow.Children.Add(radioNote);

        var layersPart = new DockPanel
        {
            Children =
            {
                Docked(Dock.Top, new TextBlock { Text = "Layers, top to bottom", FontWeight = FontWeight.SemiBold, Margin = new(0, 0, 0, 8) }),
                Docked(Dock.Bottom, new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 8, 0, 0), Children = { addButton, removeButton, upButton, downButton } }),
                layerList
            }
        };
        var settings = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = settingsPanel };
        Grid.SetColumn(settings, 2);
        var bottom = new Grid { Margin = new(0, 16, 0, 0), ColumnDefinitions = { new() { Width = new(300) }, new() { Width = new(24) }, new() }, Children = { layersPart, settings } };

        var lighting = new Grid { Margin = new(20, 16, 20, 20) };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new(1.1, GridUnitType.Star), new(1, GridUnitType.Star) })
            lighting.RowDefinitions.Add(new() { Height = height });
        var rows = new StackPanel { Children = { rateRow, radioRow } };
        Grid.SetRow(rows, 1);
        Grid.SetRow(preview, 2);
        Grid.SetRow(bottom, 3);
        lighting.Children.Add(top);
        lighting.Children.Add(rows);
        lighting.Children.Add(preview);
        lighting.Children.Add(bottom);

        var lightingTab = new TabItem { Header = "Lighting", Content = lighting };
        tabs.Items.Add(lightingTab);
        foreach (var (name, page) in new (string, Control)[] { ("Switches", switchPage), ("Keys", keysPage), ("SOCD", socdPage), ("Keyboard", keyboardPage), ("Automatic", autoPage), ("Firmware", firmwarePage) })
        {
            var tab = new TabItem { Header = name, Content = page };
            tabs.Items.Add(tab);
            pages.Add((tab, (IPage)page));
        }
        tabs.PropertyChanged += (_, e) => { if (e.Property == SelectingItemsControl.SelectedIndexProperty) TellPages(); };
        tabs.Resources["TabItemHeaderFontSize"] = 17.0;         // Fluent's are bigger than the rest of the window wants
        Content = new Grid { Children = { tabs, badge } };

        pauseButton.Click += (_, _) => TogglePause();
        presetsButton.Click += (_, _) => Presets();
        takeButton.Click += (_, _) => TakeControl();
        rateSlider.ValueChanged += (_, _) => RateChanged();
        radioBox.SelectionChanged += (_, _) => RadioChanged();
        layerList.SelectionChanged += (_, _) =>
        {
            if (filling)
                return;
            preview.Chosen = null;
            FillSettings();
        };
        addButton.Click += (_, _) => Add();
        removeButton.Click += (_, _) => Remove();
        upButton.Click += (_, _) => Move(-1);
        downButton.Click += (_, _) => Move(1);
    }

    /// <summary>Tells every page whether it is in view now.</summary>
    void TellPages()
    {
        foreach (var (tab, page) in pages)
            page.Showing(IsVisible && tab.IsSelected);
    }

    Layer? Selected => (layerList.SelectedItem as ListBoxItem)?.Tag as Layer;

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
            _ = Dialogs.Tell($"The layers could not be saved.\n\n{e.Message}");
        }
    }

    /// <summary>Gives the keyboard to the Firmware tab alone, or takes it back.</summary>
    async Task Reserve(bool on)
    {
        foreach (TabItem tab in tabs.Items.OfType<TabItem>())
            tab.IsEnabled = !on || tab.IsSelected;
        player.Away = switcher.Away = on;
        for (int i = 0; i < 60 && on && player.State != LinkState.Away; i++)
            await Task.Delay(50);
        if (on && player.State != LinkState.Away)
            throw new KeyboardException("The lighting does not let go of the keyboard. Nothing was changed. Quit the app and start it again.");
        ShowStatus();
    }

    /// <summary>Reaches the keyboard for changing its firmware. Without it, the Firmware tab does nothing.</summary>
    public Func<IUsb>? Usb { set => firmwarePage.Usb = value; }

    /// <summary>A key was pressed on the RT75 itself. Can be called from any thread.</summary>
    public void KeyPressed(int key) => firmwarePage.KeyPressed(key);

    /// <summary>False while the firmware is being changed; then the window shows up to tell why.</summary>
    public bool MayQuit
    {
        get
        {
            if (!firmwarePage.Busy)
                return true;
            Reveal();
            _ = Dialogs.Tell("The keyboard's firmware is being changed. The app has to stay open until that is done.");
            return false;
        }
    }
    public bool ChangesFirmware => firmwarePage.Busy;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (firmwarePage.Busy && !Quitting)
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
            TellPages();
            if (!hiddenBefore)
                Hidden?.Invoke();
            hiddenBefore = true;
        }
        base.OnClosing(e);
    }

    public void Reveal()
    {
        bool was = IsVisible;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        if (!was)
            TellPages();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        TellPages();
    }

    async Task SetAutostart(bool on)
    {
        if (on == Autostart.Enabled)
            return;
        try { Autostart.Enabled = on; }
        catch (Exception x) when (x is UnauthorizedAccessException or IOException)
        {
            await Dialogs.Tell($"The autostart file could not be changed.\n\n{x.Message}");
        }
        autostartBox.IsChecked = Autostart.Enabled;
    }

    void ShowStatus()
    {
        if (ticks++ % 6 == 0)
            openRgbRuns = Notify.IsRunning("openrgb", "OpenRGB");
        if (link.WokeUp)
            Look();                             // sooner than the timer, so that the lights are back soon
        var now = link.Now;
        bool byRadio = now.Link == Link.Receiver;
        var state = byRadio ? radio.State : player.State;
        bool found = byRadio ? now.Awake : state is LinkState.Streaming or LinkState.KeyboardEffect;
        radioRow.IsVisible = byRadio && now.Ours;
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
            _ when LinuxHid.Forbidden() => ($"The keyboard is plugged in, but Linux does not let this app use it. {LinuxHid.RuleHint}", Colors.OrangeRed),
            _ => (KeyboardSettings.NotFound, Colors.Orange)
        };
        if (openRgbRuns)
            (text, colour) = (text + "  OpenRGB is running too: close it, or both will fight over the lights.", Colors.Orange);
        if (listener.Problem is { } deaf && found)
            text += $"  {deaf}";
        statusText.Text = text;
        statusDot.Fill = new SolidColorBrush(colour);
        takeButton.IsVisible = state == LinkState.KeyboardEffect;
        pauseButton.Content = player.Paused ? "Resume" : "Pause";
    }

    /// <summary>Looks which connection there is and asks the receiver for the battery, in the background.</summary>
    async void Look()
    {
        if (looking)
            return;
        looking = true;
        var before = link.Now;
        LinkInfo now;
        try { now = await Task.Run(() => link.Look(clock.Elapsed)); }
        catch (Exception e) when (Expected(e)) { now = new(Link.None); }
        looking = false;
        if (now == before)
            return;
        badge.Show(now);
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
        catch (Exception e) when (Expected(e)) { }         // stays with the map it knows
    }

    public bool IsPaused => player.Paused;

    public void TogglePause()
    {
        player.Paused = radio.Paused = !player.Paused;
        ShowStatus();
    }

    void TakeControl()
    {
        player.TakeControl();
        radio.TakeControl();
    }

    void RateChanged()
    {
        int rate = (int)Math.Round(rateSlider.Value);
        rateText.Text = rate.ToString();
        if (!rateReady || player.Rate == rate)
            return;
        player.Rate = radio.Rate = switcher.Settings.PicturesPerSecond = rate;
        rateTimer.Stop();       // save once the slider has rested for a second
        rateTimer.Start();
    }

    void RadioChanged()
    {
        if (radioBox.SelectedIndex < 0)
            return;
        var choice = RadioChoices[radioBox.SelectedIndex];
        radioNote.Text = choice.Meaning;
        if (radio.Format == choice.Format)
            return;
        radio.Format = switcher.Settings.RadioLighting = choice.Format;
        switcher.Save();
    }

    // ---- Presets ----

    public IReadOnlyList<string> PresetNames => store.PresetNames;

    void Presets()
    {
        var menu = Dialogs.Menu(presetsButton);
        var names = PresetNames;
        foreach (string name in names)
            menu.Items.Add(Dialogs.Item(name, () => UsePreset(name)));
        if (names.Count > 0)
            menu.Items.Add(new Separator());
        menu.Items.Add(Dialogs.Item("Save as preset...", SavePreset));
        if (names.Count > 0)
        {
            var delete = Dialogs.Item("Delete", () => { });
            foreach (string name in names)
                delete.Items.Add(Dialogs.Item(name, () => DeletePreset(name)));
            menu.Items.Add(delete);
        }
        menu.Open(presetsButton);
    }

    public void UsePreset(string name) => WithFiles(async () =>
    {
        var layers = store.LoadPreset(name);
        if (stack.Layers.Count > 0 && !store.IsSaved(stack.Layers) &&
            !await Dialogs.Ask($"Your current layers are not saved as a preset. Replace them with \"{name}\"?"))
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

    void SavePreset() => WithFiles(async () =>
    {
        if (await Dialogs.AskName(lastPreset) is not { } name || store.PresetExists(name) && !await Dialogs.Ask($"Replace the preset \"{name}\"?"))
            return;
        store.SavePreset(name, stack.Layers);
        lastPreset = name;
    });

    void DeletePreset(string name) => WithFiles(async () =>
    {
        if (await Dialogs.Ask($"Delete the preset \"{name}\"? This cannot be undone.", warning: true))
            store.DeletePreset(name);
    });

    static async void WithFiles(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await Dialogs.Tell(e.Message);
        }
    }

    // ---- Layer list ----

    void FillLayers(int select)
    {
        filling = true;
        layerList.Items.Clear();
        foreach (var layer in stack.Layers)
        {
            var on = new CheckBox { IsChecked = layer.Enabled, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(on, "Show this layer");
            on.IsCheckedChanged += (_, _) => { bool value = on.IsChecked == true; Change(() => layer.Enabled = value); };
            var name = new TextBlock { Text = layer.Effect.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 0, 0) };
            var item = new ListBoxItem { Tag = layer, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { on, name } } };
            AutomationProperties.SetName(item, layer.Effect.Name);
            AutomationProperties.SetName(on, $"Show {layer.Effect.Name}");
            layerList.Items.Add(item);
        }
        layerList.SelectedIndex = Math.Min(select, layerList.ItemCount - 1);
        if (layerList.SelectedItem is { } chosen)
            layerList.ScrollIntoView(chosen);
        filling = false;
        preview.Chosen = null;
        FillSettings();
    }

    void Add()
    {
        var menu = Dialogs.Menu(addButton, PlacementMode.Top);
        foreach (var (group, effects) in Effects.Groups)
        {
            var entry = new MenuItem { Header = group };
            foreach (var make in effects)
                entry.Items.Add(Dialogs.Item(make().Name, () =>
                {
                    Change(() => stack.Layers.Insert(0, new(make())));
                    FillLayers(0);
                }));
            menu.Items.Add(entry);
        }
        menu.Open(addButton);
    }

    void Remove()
    {
        if (Selected is not { } layer)
            return;
        int at = layerList.SelectedIndex;
        Change(() => stack.Layers.Remove(layer));
        FillLayers(at);
    }

    void Move(int by)
    {
        int from = layerList.SelectedIndex, to = from + by;
        if (from < 0 || to < 0 || to >= stack.Layers.Count)
            return;
        Change(() => (stack.Layers[from], stack.Layers[to]) = (stack.Layers[to], stack.Layers[from]));
        FillLayers(to);
    }

    // ---- Settings of the selected layer ----

    void StopChoosing()
    {
        if (preview.Chosen is null)
            return;
        preview.Chosen = null;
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
        void Add(string text, Action action)
        {
            var button = new Button { Content = text, Margin = new(0, 0, 6, 0) };
            button.Click += (_, _) => action();
            row.Children.Add(button);
        }
        Count();
        if (preview.Chosen is null)
            Add("Choose keys", () =>
            {
                choosing = Set;
                preview.Chosen = layer.Only is { } only ? [.. only] : [.. Keys.All.Select(_ => true)];
                FillSettings();
            });
        else
        {
            void All(bool on)
            {
                preview.Chosen = [.. Keys.All.Select(_ => on)];
                Set(preview.Chosen);
            }
            choosing = Set;
            Add("Done", StopChoosing);
            Add("All", () => All(true));
            Add("None", () => All(false));
        }
        AddRow("Shows on", row);
        if (preview.Chosen is not null)
            settingsPanel.Children.Add(new TextBlock { Text = "Click keys in the picture above, or drag over them, to add or remove them.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new(190, -4, 0, 10) });
    }

    /// <summary>Takes over the keys chosen in the preview for the layer being edited.</summary>
    Action<bool[]>? choosing;

    void FillSettings()
    {
        settingsPanel.Children.Clear();
        int at = layerList.SelectedIndex;
        removeButton.IsEnabled = at >= 0;
        upButton.IsEnabled = at > 0;
        downButton.IsEnabled = at >= 0 && at < stack.Layers.Count - 1;
        if (Selected is not { } layer)
        {
            settingsPanel.Children.Add(new TextBlock { Text = "Add a layer to start.", Opacity = 0.7 });
            return;
        }
        settingsPanel.Children.Add(new TextBlock { Text = layer.Effect.Name, FontWeight = FontWeight.SemiBold, FontSize = 18, Margin = new(0, 0, 0, 12) });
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
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) { int chosen = box.SelectedIndex; Change(() => set(chosen)); } };
        AddRow(label, box);
    }

    void AddSwitch(SwitchSetting setting)
    {
        var box = new CheckBox { IsChecked = setting.Value };
        AutomationProperties.SetName(box, setting.Label);
        box.IsCheckedChanged += (_, _) => { bool value = box.IsChecked == true; Change(() => setting.Value = value); };
        AddRow(setting.Label, box);
    }

    void AddRow(string label, Control control)
    {
        var row = new DockPanel { Margin = new(0, 0, 0, 10) };
        var text = new TextBlock { Text = label, Width = 190, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(text, Dock.Left);
        row.Children.Add(text);
        row.Children.Add(control);
        settingsPanel.Children.Add(row);
    }

    void AddSlider(string label, double min, double max, double step, double value, string format, Action<double> set)
    {
        var slider = new Slider
        {
            Minimum = min, Maximum = max, Value = value, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 4, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(slider, label);
        var number = new TextBlock { Text = value.ToString(format), Width = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) =>
        {
            number.Text = e.NewValue.ToString(format);
            double chosen = e.NewValue;
            Change(() => set(chosen));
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
                    Width = 34, Height = 34, Padding = new(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                    Content = new Border { Width = 24, Height = 24, CornerRadius = new(4), Background = Brush(colour) }
                };
                ToolTip.SetTip(swatch, "Choose a colour");
                swatch.Click += async (_, _) =>
                {
                    if (await Dialogs.ChooseColour(colour) is { } chosen)
                        Replace(at, chosen);
                };
                var code = new TextBox { Text = colour.ToString(), Width = 92, Margin = new(4, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
                var one = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 14, 8), Children = { swatch, code } };
                void Typed()
                {
                    if (!panel.Children.Contains(one))
                        return;                 // already replaced by a newer row
                    if (!Rgb.TryParse(code.Text ?? "", out var typed))
                        code.Text = colour.ToString();
                    else if (typed != colour)
                        Replace(at, typed);
                }
                code.LostFocus += (_, _) => Typed();
                code.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Typed(); };
                if (setting.Colours.Count > 1)
                {
                    var remove = new Button { Content = "×", Width = 30, Padding = new(0), Margin = new(4, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
                    ToolTip.SetTip(remove, "Remove this colour");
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
                    var menu = Dialogs.Menu(sets);
                    foreach (var (name, colours) in ColourSets.All)
                        menu.Items.Add(Dialogs.Item(name, () => Set([.. colours])));
                    menu.Open(sets);
                };
                panel.Children.Add(sets);
            }
        }
        Fill();
        AddRow(setting.Label, panel);
    }
}
