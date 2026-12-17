using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using static Rt75.App.Rows;
using Forms = System.Windows.Forms;

namespace Rt75.App;

/// <summary>
/// Groups of keys of which only one at a time counts as pressed (SOCD). The groups are saved in the keyboard, which does the work;
/// they are read whenever the page is shown, and written only by Apply. Changes that were not applied yet are kept until then.
/// </summary>
public sealed class SocdPage : Grid
{
    const string NotSaved = "Not applied yet. The keyboard still uses the old groups.";

    static readonly (SocdRule Rule, string Name, string Meaning)[] Rules =
    [
        (SocdRule.LastPressed, "Last pressed key", "The key you pressed last counts. Release it, and the one pressed before it counts again if you still hold it."),
        (SocdRule.FirstPressed, "First pressed key", "The key you pressed first counts until you release it. Then the next one takes over."),
        (SocdRule.Neither, "None of them", "While you hold more than one, none of them counts."),
        (SocdRule.Priority, "Fixed order", "The key highest in the list below counts, whatever you pressed first."),
        (SocdRule.Deepest, "Deepest key", "The key you push down furthest counts. At the same depth, the one pressed last.")
    ];

    readonly ComboBox profiles = new() { MinWidth = 190 };
    readonly CheckBox on = new() { Content = "Use these groups", Margin = new(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox everywhere = new() { Content = "Apply globally (all 4 profiles)", Margin = new(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Button undo = new() { Content = "Undo changes", Margin = new(0, 0, 8, 0) }, apply = new() { Content = "Apply", MinWidth = 90 };
    readonly Button again = new() { Content = "Try again", Margin = new(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock result = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly KeyboardPreview board = new() { Cursor = System.Windows.Input.Cursors.Hand };
    readonly TextBlock warning = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = Brushes.Orange };
    readonly Button move = new() { Margin = new(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly ListBox list = new();
    readonly Button add = new() { Content = "Add group", Margin = new(0, 0, 6, 0) }, remove = new() { Content = "Remove" };
    readonly StackPanel details = new() { Margin = new(0, 0, 16, 0) };

    readonly SocdProfile[] shown = [.. Enumerable.Range(0, KeyboardSettings.Profiles).Select(_ => new SocdProfile())];
    byte[][]? saved;                            // as the keyboard last reported them; null if it could not be asked
    bool busy, filling, supported = true, choseProfile;
    int active, waitingKey = -1;

    /// <summary>Finds the keyboard's settings interface; null if the keyboard is not there.</summary>
    public Func<IFeaturePipe?> Open { get; set; } = () => null;

    SocdProfile Profile => shown[Math.Max(0, profiles.SelectedIndex)];
    SocdGroup? Selected => list.SelectedIndex >= 0 && list.SelectedIndex < Profile.Groups.Count ? Profile.Groups[list.SelectedIndex] : null;

    public SocdPage()
    {
        Margin = new(20, 16, 20, 20);
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new(1.1, GridUnitType.Star), GridLength.Auto, new(1, GridUnitType.Star), GridLength.Auto })
            RowDefinitions.Add(new() { Height = height });
        AutomationProperties.SetName(profiles, "Keyboard profile");
        AutomationProperties.SetName(list, "Groups");
        AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(warning, AutomationLiveSetting.Assertive);

        Put(0, new DockPanel
        {
            Children =
            {
                Docked(Dock.Right, new StackPanel { Orientation = Orientation.Horizontal, Children = { everywhere, undo, apply } }),
                new StackPanel { Orientation = Orientation.Horizontal, Children = { profiles, on } }
            }
        });
        Put(1, new DockPanel { Margin = new(0, 10, 0, 10), MinHeight = 32, LastChildFill = false, Children = { result, again } });
        Put(2, board);
        Put(3, new DockPanel { Margin = new(0, 10, 0, 6), MinHeight = 32, LastChildFill = false, Children = { warning, move } });
        var bottom = new Grid { ColumnDefinitions = { new() { Width = new(300) }, new() { Width = new(24) }, new() } };
        bottom.Children.Add(new DockPanel
        {
            Children =
            {
                Docked(Dock.Top, new TextBlock { Text = "Groups", FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 8) }),
                Docked(Dock.Bottom, new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 8, 0, 0), Children = { add, remove } }),
                list
            }
        });
        var right = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = details };
        SetColumn(right, 2);
        bottom.Children.Add(right);
        Put(4, bottom);
        Put(5, new TextBlock
        {
            Text = "Some games forbid this. Counter-Strike 2, for example, removes players for it on its official servers.",
            Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0)
        });

        board.Source = Colours;
        board.KeyClicked += Clicked;
        profiles.SelectionChanged += (_, _) => { if (!filling) { choseProfile = true; Fill(0); } };
        on.Checked += (_, _) => Change(() => Profile.On = true);
        on.Unchecked += (_, _) => Change(() => Profile.On = false);
        everywhere.Checked += (_, _) => ShowState();
        everywhere.Unchecked += (_, _) => ShowState();
        list.SelectionChanged += (_, _) => { if (!filling) { Warn(null); FillDetails(); } };
        add.Click += (_, _) => Change(Profile.AddGroup, int.MaxValue);
        remove.Click += (_, _) => Change(() => Profile.Groups.RemoveAt(list.SelectedIndex), list.SelectedIndex);
        move.Click += (_, _) =>
        {
            int key = waitingKey;
            Change(() =>
            {
                Profile.Groups[Profile.GroupOf(key)].Keys.Remove(key);
                Selected!.Keys.Add(key);
            }, list.SelectedIndex);
        };
        undo.Click += (_, _) => Change(() => shown[profiles.SelectedIndex] = SocdProfile.FromBytes(saved![profiles.SelectedIndex]), 0);
        apply.Click += async (_, _) => await Save();
        again.Click += async (_, _) => await Read();
        IsVisibleChanged += async (_, _) => { if (IsVisible) await Read(); };
        Fill(0);
    }

    void Put(int row, UIElement element)
    {
        SetRow(element, row);
        Children.Add(element);
    }

    /// <summary>"Left Shift" rather than "Shift" for keys that exist twice.</summary>
    public static string NameOf(int key)
    {
        string name = Keys.All[key].Name;
        int first = Array.FindIndex(Keys.All, k => k.Name == name), last = Array.FindLastIndex(Keys.All, k => k.Name == name);
        return first == last ? name : $"{(key == first ? "Left" : "Right")} {name}";
    }

    // ---- The keyboard ----

    Task Read() => Work("Reading from the keyboard...", _ => { }, () => null);

    Task Save()
    {
        var groups = SocdProfile.FromBytes(Profile.ToBytes());      // a copy, for the other thread
        int? only = everywhere.IsChecked == true ? null : profiles.SelectedIndex;
        return Work("Saving in the keyboard...", k => k.SaveSocd(groups, only), () =>
        {
            for (int i = 0; i < shown.Length; i++)
                if (only is null || only == i)
                    shown[i] = SocdProfile.FromBytes(saved![i]);
            return only is { } one ? $"Saved in the keyboard, for profile {one + 1}." : "Saved in the keyboard, for all 4 profiles.";
        });
    }

    /// <summary>Does something with the keyboard in the background, then reads its groups.</summary>
    async Task Work(string doing, Action<KeyboardSettings> action, Func<string?> done)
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
                return keyboard.ReadSocd();
            });
            supported = read is not null;
            if (read is { } found)
            {
                bool[] edited = [.. shown.Select((_, i) => Edited(i))];
                saved = [.. found.Profiles.Select(p => p.ToBytes())];
                active = found.Active;
                for (int i = 0; i < shown.Length; i++)
                    if (!edited[i])
                        shown[i] = SocdProfile.FromBytes(saved[i]);
                message = done();
                if (!choseProfile && active < shown.Length)
                {
                    filling = true;
                    profiles.SelectedIndex = active;
                    filling = false;
                }
                if (!edited.Contains(true))
                    everywhere.IsChecked = found.Profiles[0].Groups.Count > 0 && saved.All(s => s.AsSpan().SequenceEqual(saved[0]));
            }
        }
        catch (Exception e) when (Expected(e))
        {
            message = e.Message;
            saved = null;
            again.Visibility = Visibility.Visible;
        }
        busy = false;
        Fill(Math.Max(0, list.SelectedIndex), message);
    }

    /// <summary>Whether a profile has changes the keyboard does not know about.</summary>
    bool Edited(int profile) => shown[profile].Problem is not null || !shown[profile].ToBytes().AsSpan().SequenceEqual(saved?[profile] ?? new SocdProfile().ToBytes());

    // ---- The page ----

    /// <summary>Changes the groups on the page, not in the keyboard.</summary>
    void Change(Action change, int? select = null)
    {
        if (filling || busy)
            return;
        change();
        Fill(select ?? list.SelectedIndex);
    }

    void Warn(string? text, string? offer = null)
    {
        warning.Text = text is null ? "" : "⚠ " + text;
        move.Content = offer;
        move.Visibility = offer is null ? Visibility.Collapsed : Visibility.Visible;
    }

    void Clicked(int key)
    {
        if (busy)
            return;
        string name = NameOf(key);
        int group = Profile.GroupOf(key);
        if (Keys.All[key].Name == "Fn")
            Warn("The Fn key cannot be in a group: the keyboard's own shortcuts need it.");
        else if (Selected is not { } selected)
            Warn(Profile.Groups.Count == 0 ? "Click \"Add group\" first, then the keys that belong together." : "Choose a group in the list first.");
        else if (group == list.SelectedIndex)
            Change(() => selected.Keys.Remove(key));
        else if (group < 0)
            Change(() => selected.Keys.Add(key));
        else
        {
            waitingKey = key;
            Warn($"{name} is already in group {group + 1}. A key can only be in one group.", $"Move {name} to group {list.SelectedIndex + 1}");
        }
    }

    void Colours(Rgb[] picture)
    {
        Array.Fill(picture, new(0x2B, 0x2B, 0x30));
        foreach (var group in Profile.Groups)
            foreach (int key in group.Keys)
                picture[key] = Profile.On ? group.Colour : new((byte)(group.Colour.R / 3), (byte)(group.Colour.G / 3), (byte)(group.Colour.B / 3));
    }

    static Border Swatch(Rgb colour, double size) => new()
    {
        Width = size, Height = size, CornerRadius = new(4), VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Color.FromRgb(colour.R, colour.G, colour.B))
    };

    void Fill(int select, string? message = null)
    {
        int profile = Math.Max(0, profiles.SelectedIndex);
        filling = true;
        profiles.ItemsSource = shown.Select((_, i) => $"Profile {i + 1}{(saved is not null && i == active ? " (in use)" : "")}{(Edited(i) ? " *" : "")}").ToList();
        profiles.SelectedIndex = profile;
        on.IsChecked = Profile.On;
        list.Items.Clear();
        foreach (var (group, i) in Profile.Groups.Select((g, i) => (g, i)))
        {
            string keys = group.Keys.Count == 0 ? "no keys yet" : string.Join(", ", group.Keys.Select(NameOf));
            var item = new ListBoxItem
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { Swatch(group.Colour, 16), new TextBlock { Text = $"Group {i + 1}: {keys}", Margin = new(8, 0, 0, 0), MaxWidth = 225, TextTrimming = TextTrimming.CharacterEllipsis } }
                }
            };
            AutomationProperties.SetName(item, $"Group {i + 1}: {keys}");
            list.Items.Add(item);
        }
        list.SelectedIndex = Math.Min(select, list.Items.Count - 1);
        list.ScrollIntoView(list.SelectedItem);
        filling = false;
        Warn(null);
        FillDetails();
        ShowState(message);
    }

    void FillDetails()
    {
        details.Children.Clear();
        board.Marked = Selected is { } marked ? [.. Keys.All.Select((_, i) => marked.Keys.Contains(i))] : null;
        remove.IsEnabled = !busy && Selected is not null;
        if (Selected is not { } group)
        {
            details.Children.Add(new TextBlock { Text = "Click \"Add group\", then click the keys that belong together in the picture. While you hold several keys of a group, the keyboard lets only one of them count.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            return;
        }
        void Row(string label, FrameworkElement control) => details.Children.Add(new DockPanel
        {
            Margin = new(0, 0, 0, 10),
            Children = { Docked(Dock.Left, new TextBlock { Text = label, Width = 190, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }), control }
        });
        void Note(string text) => details.Children.Add(new TextBlock { Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new(190, -4, 0, 10) });

        details.Children.Add(new TextBlock { Text = $"Group {list.SelectedIndex + 1}", FontWeight = FontWeights.SemiBold, FontSize = 18, Margin = new(0, 0, 0, 12) });
        var rule = new ComboBox { ItemsSource = Rules.Select(r => r.Name).ToList(), SelectedIndex = Array.FindIndex(Rules, r => r.Rule == group.Rule), MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(rule, "Which key counts");
        rule.SelectionChanged += (_, _) =>
        {
            bool focused = rule.IsKeyboardFocusWithin;
            Change(() => group.Rule = Rules[rule.SelectedIndex].Rule);
            if (focused)                        // the list was replaced by a new one
                details.Children.OfType<DockPanel>().First().Children.OfType<ComboBox>().First().Focus();
        };
        Row("Which key counts", rule);
        Note(Rules[rule.SelectedIndex].Meaning);
        var colour = new Button { Width = 34, Height = 34, Padding = new(0), ToolTip = "Choose a colour", HorizontalAlignment = HorizontalAlignment.Left, Content = Swatch(group.Colour, 24) };
        AutomationProperties.SetName(colour, "Colour");
        colour.Click += (_, _) =>
        {
            using var dialog = new Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(group.Colour.R, group.Colour.G, group.Colour.B) };
            if (dialog.ShowDialog() == Forms.DialogResult.OK)
                Change(() => group.Colour = new(dialog.Color.R, dialog.Color.G, dialog.Color.B));
        };
        Row("Colour", colour);
        if (group.Rule == SocdRule.Priority && group.Keys.Count > 0)
            Row("Order, highest first", Order(group));
        Note(group.Keys.Count == 0 ? "Click keys in the picture to add them." : "Click keys in the picture to add or remove them.");
    }

    /// <summary>The keys of a group with buttons to move them up.</summary>
    StackPanel Order(SocdGroup group)
    {
        var panel = new StackPanel();
        foreach (var (key, i) in group.Keys.Select((k, i) => (k, i)))
        {
            var up = new Button { Content = "Up", IsEnabled = i > 0, Margin = new(0, 0, 10, 4) };
            AutomationProperties.SetName(up, $"Move {NameOf(key)} up");
            up.Click += (_, _) => Change(() => (group.Keys[i - 1], group.Keys[i]) = (group.Keys[i], group.Keys[i - 1]));
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { up, new TextBlock { Text = $"{i + 1}.  {NameOf(key)}", VerticalAlignment = VerticalAlignment.Center } } });
        }
        return panel;
    }

    /// <summary>The line at the top and which buttons work.</summary>
    void ShowState(string? message = null)
    {
        int profile = Math.Max(0, profiles.SelectedIndex);
        bool edited = Edited(profile), ready = !busy && saved is not null && supported;
        // "Globally" also has something to do if only the other profiles differ.
        bool differs = edited || everywhere.IsChecked == true && saved is not null && saved.Any(s => !s.AsSpan().SequenceEqual(saved[profile]));
        apply.IsEnabled = ready && differs && Profile.Problem is null;
        undo.IsEnabled = ready && edited;
        add.IsEnabled = on.IsEnabled = list.IsEnabled = details.IsEnabled = everywhere.IsEnabled = profiles.IsEnabled = !busy;
        remove.IsEnabled = !busy && Selected is not null;
        result.Text = message ?? (!supported ? "This keyboard's firmware cannot do SOCD groups yet: it needs the custom firmware, version 4 or later. You can look around here, but not save."
            : saved is null ? result.Text
            : Profile.Problem is { } problem ? problem
            : edited ? NotSaved
            : differs ? "The other profiles have different groups. Apply replaces them with these."
            : Profile.Groups.Count == 0 ? "No groups in this profile."
            : Profile.On ? "The keyboard uses these groups." : "These groups are saved in the keyboard, but switched off.");
    }
}
