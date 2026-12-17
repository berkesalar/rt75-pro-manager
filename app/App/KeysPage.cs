using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using static Rt75.App.Rows;

namespace Rt75.App;

/// <summary>
/// What every key does, alone and together with Fn. The keyboard stores it, for the active profile. It is read whenever the page is
/// shown and written only by Apply; other changes are kept until then.
/// </summary>
public sealed class KeysPage : Grid
{
    static readonly Rgb Plain = new(0x2B, 0x2B, 0x30), Changed = new(0x1C, 0x5A, 0x8C);
    static readonly (byte Usage, string Name)[] Modifiers = [(0xE0, "Ctrl"), (0xE1, "Shift"), (0xE2, "Alt"), (0xE3, "Win")];

    readonly TextBlock profileText = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly Button undo = new() { Content = "Undo changes", Margin = new(0, 0, 8, 0) }, apply = new() { Content = "Apply", MinWidth = 90 };
    readonly Button again = new() { Content = "Try again", Margin = new(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock result = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock warning = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Foreground = Brushes.Orange, Margin = new(0, 0, 0, 10), Visibility = Visibility.Collapsed,
        Text = "⚠ No key is Fn any more. Then nothing in \"Together with Fn\" can be reached, not even switching to Bluetooth or back." };
    readonly RadioButton alone = new() { Content = "Key alone", IsChecked = true, Margin = new(0, 0, 16, 0) }, withFn = new() { Content = "Together with Fn", Margin = new(0, 0, 24, 0) };
    readonly StackPanel knob = new() { Orientation = Orientation.Horizontal };
    readonly KeyboardPreview board = new() { Dim = false, Cursor = System.Windows.Input.Cursors.Hand };
    readonly StackPanel details = new() { Margin = new(0, 0, 16, 0) };

    KeyMap? shown, saved;                       // saved is as the keyboard last reported it; null if it could not be asked
    int profile, selected = -1;
    bool busy, filling, failed;

    /// <summary>Finds the keyboard's settings interface; null if the keyboard is not there.</summary>
    public Func<IFeaturePipe?> Open { get; set; } = () => null;

    bool Fn => withFn.IsChecked == true;
    bool Edited => saved is not null && !shown!.Same(saved);

    public KeysPage()
    {
        Margin = new(20, 16, 20, 20);
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new(1.1, GridUnitType.Star), GridLength.Auto, new(1, GridUnitType.Star) })
            RowDefinitions.Add(new() { Height = height });
        AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(warning, AutomationLiveSetting.Assertive);
        Put(0, new DockPanel { Children = { Docked(Dock.Right, Side(undo, apply)), profileText } });
        Put(1, new DockPanel { Margin = new(0, 10, 0, 10), MinHeight = 32, LastChildFill = false, Children = { result, again } });
        Put(2, warning);
        Put(3, board);
        Put(4, new DockPanel
        {
            Margin = new(0, 10, 0, 12),
            Children =
            {
                Docked(Dock.Left, Side(alone, withFn, knob)),
                new TextBlock { Text = "Blue: not the usual function. The small text says what it is.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }
            }
        });
        Put(5, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = details });
        foreach (var (name, i) in KeyMap.Knob.Select((k, i) => (k.Name, i)))
        {
            var button = new Button { Content = name, Margin = new(0, 0, 6, 0) };
            button.Click += (_, _) => Select(Keys.All.Length + i);
            knob.Children.Add(button);
        }

        board.Source = picture =>
        {
            for (int i = 0; i < picture.Length; i++)
                picture[i] = shown is { } map && map[i, Fn] != KeyMap.Standard(i, Fn) ? Changed : Plain;
        };
        board.KeyClicked += Select;
        alone.Checked += (_, _) => Fill();
        withFn.Checked += (_, _) =>
        {
            if (selected >= Keys.All.Length)
                selected = -1;                  // the knob has only one function
            Fill();
        };
        undo.Click += (_, _) => { shown = saved!.Clone(); Fill(); };
        apply.Click += async (_, _) => await Save();
        again.Click += async (_, _) => await Read();
        IsVisibleChanged += async (_, _) => { if (IsVisible) await Read(); };
        Fill();
    }

    void Put(int row, UIElement element)
    {
        SetRow(element, row);
        Children.Add(element);
    }

    static string NameOf(int place) => place < Keys.All.Length ? SocdPage.NameOf(place) : KeyMap.Knob[place - Keys.All.Length].Name;

    void Select(int place)
    {
        if (shown is null)
            return;
        selected = place;
        Fill();
    }

    // ---- The keyboard ----

    Task Read() => Work("Reading from the keyboard...", _ => { }, null);

    Task Save()
    {
        var (wanted, to) = (shown!.Clone(), profile);
        return Work("Saving in the keyboard...", k => k.SaveKeyMap(wanted, to), $"Saved in the keyboard. The keys of profile {to + 1} work like this now.");
    }

    /// <summary>Does something with the keyboard in the background, then reads its key map.</summary>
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
                return keyboard.ReadKeyMap();
            });
            Keys.Follow(read.Map);
            message = done;
            bool edited = Edited && done is null;
            if (edited && read.Profile != profile)
            {
                message = $"The keyboard now uses profile {read.Profile + 1}. The changes to profile {profile + 1} that were not applied are gone.";
                edited = false;
            }
            (saved, profile) = read;
            if (!edited)
                shown = saved.Clone();
            failed = false;
        }
        catch (Exception e) when (Expected(e))
        {
            message = e.Message;                // changes that were not applied stay on the page
            failed = true;
            again.Visibility = Visibility.Visible;
        }
        busy = false;
        Fill(message);
    }

    // ---- The page ----

    /// <summary>Changes a key on the page, not in the keyboard.</summary>
    void Set(KeyAction action)
    {
        if (filling || busy || shown is null || selected < 0)
            return;
        shown[selected, Fn] = action;
        Fill();
    }

    void Fill(string? message = null)
    {
        filling = true;
        details.Children.Clear();
        if (shown is null || selected < 0)
            details.Children.Add(Note(Fn ? "Click a key to choose what it does while you hold Fn. These functions are the same in all 4 profiles."
                : "Click a key, or a part of the knob, to choose what it does. Every profile has its own functions.", 0));
        else
            FillKey(shown[selected, Fn]);
        if (shown is not null)
        {
            var all = new Button { Content = Fn ? "All keys with Fn back to usual" : "All keys back to usual", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 8),
                IsEnabled = Enumerable.Range(0, Fn ? Keys.All.Length : KeyMap.Places).Any(p => shown[p, Fn] != KeyMap.Standard(p, Fn)) };
            all.Click += (_, _) =>
            {
                for (int p = 0; p < (Fn ? Keys.All.Length : KeyMap.Places); p++)
                    shown[p, Fn] = KeyMap.Standard(p, Fn);
                Fill();
            };
            details.Children.Add(all);
        }
        filling = false;
        ShowState(message);
    }

    string Describe(KeyAction action) => Fn && action == KeyAction.Nothing ? SameAsAlone : action.Name;
    const string SameAsAlone = "The same as without Fn";

    void FillKey(KeyAction action)
    {
        var standard = KeyMap.Standard(selected, Fn);
        string key = Fn ? $"Fn + {NameOf(selected)}" : NameOf(selected);
        details.Children.Add(Heading($"{key}: {Describe(action)}"));

        var (held, main) = action.Parts;
        bool shortcut = action.Kind == 0 && held.Length > 0;
        var look = shortcut ? KeyAction.Press(main) : action;
        var known = KeyActions.All.FirstOrDefault(a => a.Action == look);
        var groups = new ComboBox { ItemsSource = KeyActions.Groups, MinWidth = 220, SelectedItem = known?.Group ?? KeyActions.KeysGroup };
        var choices = new ComboBox { MinWidth = 260, Margin = new(8, 0, 0, 0), MaxDropDownHeight = 420 };
        AutomationProperties.SetName(groups, "Kind of function");
        AutomationProperties.SetName(choices, "Function");
        void Offer()
        {
            // Fn itself makes no sense while Fn is held.
            choices.ItemsSource = KeyActions.All.Where(a => a.Group == (string)groups.SelectedItem && !(Fn && a.Action == KeyAction.Fn))
                .Select(a => new ComboBoxItem { Content = Describe(a.Action), Tag = a.Action }).ToList();
        }
        Offer();
        choices.SelectedIndex = choices.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (KeyAction)i.Tag == look);
        groups.SelectionChanged += (_, _) => Offer();
        choices.SelectionChanged += (_, _) =>
        {
            if (choices.SelectedItem is not ComboBoxItem { Tag: KeyAction chosen })
                return;
            bool focused = choices.IsKeyboardFocusWithin;
            bool keep = chosen.Kind == 0 && shortcut && chosen.Usages.Any() && !held.Contains(chosen.Parts.Key);
            Set(keep ? KeyAction.Shortcut(held, chosen.Parts.Key) : chosen);
            if (focused)                        // the list was replaced by a new one
                details.Children.OfType<DockPanel>().SelectMany(r => r.Children.OfType<StackPanel>()).SelectMany(r => r.Children.OfType<ComboBox>()).Skip(1).FirstOrDefault()?.Focus();
        };
        details.Children.Add(Row("Does", Side(groups, choices)));

        if (action.Kind == 0 && main != 0)
        {
            var row = Side();
            bool Is(byte usage) => held.Contains(usage) || held.Contains((byte)(usage + 4));     // left or right
            foreach (var (usage, name) in Modifiers)
            {
                var box = new CheckBox { Content = name, IsChecked = Is(usage), Margin = new(0, 0, 16, 0), IsEnabled = Is(usage) || held.Length < 2 && usage != main };
                AutomationProperties.SetName(box, $"Together with {name}");
                void Turn(bool on) => Set(KeyAction.Shortcut([.. on ? held.Append(usage) : held.Where(h => h != usage && h != usage + 4)], main));
                box.Checked += (_, _) => Turn(true);
                box.Unchecked += (_, _) => Turn(false);
                row.Children.Add(box);
            }
            details.Children.Add(Row("Together with", row));
            details.Children.Add(Note("For shortcuts such as Ctrl + C: up to two of these."));
        }
        if (action.Kind != 0 && known is null)
            details.Children.Add(Note("This is one of the keyboard's functions that this app cannot set, for example a macro. It stays as long as you do not choose something else."));
        if (action != standard)
        {
            var back = new Button { Content = $"Back to usual: {Describe(standard)}", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 0) };
            back.Click += (_, _) => Set(standard);
            details.Children.Add(back);
        }
    }

    /// <summary>The line at the top, the picture and which buttons work.</summary>
    void ShowState(string? message = null)
    {
        board.Notes = shown is { } map ? [.. Keys.All.Select((_, i) => map[i, Fn] is var a && a == (Fn ? KeyAction.Nothing : KeyMap.Standard(i, false)) ? "" : a.Short)] : null;
        board.Marked = [.. Keys.All.Select((_, i) => i == selected)];
        profileText.Text = saved is null ? "Key functions" : Fn ? "Functions together with Fn, for all 4 profiles" : $"Key functions of profile {profile + 1}, the one the keyboard is using";
        warning.Visibility = shown?.HasFn == false ? Visibility.Visible : Visibility.Collapsed;
        knob.Visibility = Fn ? Visibility.Collapsed : Visibility.Visible;
        apply.IsEnabled = undo.IsEnabled = !busy && !failed && Edited;
        details.IsEnabled = knob.IsEnabled = board.IsEnabled = alone.IsEnabled = withFn.IsEnabled = !busy && saved is not null;
        result.Text = message ?? (failed || saved is null ? result.Text : Edited ? "Not applied yet. The keyboard still uses the old functions." : "The keyboard uses these functions.");
    }
}
