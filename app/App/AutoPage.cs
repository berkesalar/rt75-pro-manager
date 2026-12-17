using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static Rt75.App.Rows;

namespace Rt75.App;

/// <summary>Which profile and lighting belong to which program. Changes count at once; nothing here needs Apply.</summary>
public sealed class AutoPage : DockPanel
{
    const string Leave = "Leave as it is";
    readonly CheckBox on = new() { Content = "Switch automatically", FontWeight = FontWeights.SemiBold, FontSize = 16 };
    readonly TextBlock state = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 16) };
    readonly StackPanel list = new();
    readonly Button add = new() { Content = "Add program", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 12, 0, 0) };
    const string Wear = "Every automatic change of profile writes to the keyboard's built-in memory, once on the way there and once on the way back. "
        + "That memory only survives a limited number of writes, and nobody has told us how many for this keyboard. If it wears out, the keyboard may lose its settings or stop working properly, and that cannot be repaired.";
    AutoSwitcher? switcher;
    IReadOnlyList<string> presets = [];
    bool filling;

    public AutoPage()
    {
        Margin = new(20, 16, 20, 20);
        AutomationProperties.SetLiveSetting(state, AutomationLiveSetting.Polite);
        Children.Add(Docked(Dock.Top, on));
        Children.Add(Docked(Dock.Top, state));
        Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel
            {
                MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left,
                Children =
                {
                    Note("While one of these programs is in front, the keyboard uses its profile and the app shows its lighting. Afterwards, what you had before comes back.", 0),
                    list, add,
                    new TextBlock
                    {
                        Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new(0, 20, 0, 0),
                        Text = $"Lighting changes after about a second. The profile changes after {AutoSwitch.ProfileDelay.TotalSeconds:0} seconds, and goes back only when you have used other programs for {AutoSwitch.ReturnDelay.TotalSeconds:0} seconds: "
                            + "the keyboard writes to its memory for every change of profile, and how many writes that memory survives is not known. If only the lighting should change, leave the profile as it is: that writes nothing.\n\n"
                            + "While this app's window is in front, you see your own layers, and the profile stays."
                    }
                }
            }
        });
        on.Checked += (_, _) =>
        {
            if (filling)
                return;
            if (Confirm($"{Wear}\n\nIf only the lighting should change, set Profile to \"{Leave}\" for your programs: that writes nothing to the keyboard.\n\nSwitch automatically?"))
                switcher!.Turn(true);
            else
                Fill();                         // off again
        };
        on.Unchecked += (_, _) => { if (!filling) switcher!.Turn(false); };
        add.Click += (_, _) => Add();
        IsVisibleChanged += (_, _) => { if (IsVisible) Fill(); };
    }

    public AutoSwitcher? Switcher
    {
        get => switcher;
        set
        {
            switcher = value;
            switcher!.Updated += ShowState;
            Fill();
        }
    }

    List<SwitchRule> Rules => switcher!.Settings.Rules;

    void Add()
    {
        var menu = new ContextMenu { PlacementTarget = add, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Item(string text, Action action)
        {
            var item = new MenuItem { Header = new TextBlock { Text = text } };
            AutomationProperties.SetName(item, text);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        foreach (var (program, title) in AutoSwitcher.Running().Where(p => !Known(p.Program)))
            Item($"{program}  ({(title.Length > 50 ? title[..50] + "..." : title)})", () => Add(program));
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());
        Item("Choose a program file...", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Programs|*.exe", Title = "Choose the program" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                Add(Path.GetFileName(dialog.FileName));
        });
        menu.IsOpen = true;
    }

    bool Known(string program) => Rules.Any(r => string.Equals(r.Program, program, StringComparison.OrdinalIgnoreCase));

    void Add(string program)
    {
        if (Known(program))
            return;
        Rules.Add(new() { Program = program });
        Save();
    }

    void Save()
    {
        switcher!.Save();
        Fill();
    }

    void Fill()
    {
        if (switcher is null)
            return;
        filling = true;
        presets = switcher.PresetNames;
        on.IsChecked = switcher.Settings.SwitchAutomatically;
        list.Children.Clear();
        if (Rules.Count == 0)
            list.Children.Add(new TextBlock { Text = "No programs yet.", Margin = new(0, 8, 0, 0) });
        foreach (var rule in Rules.ToList())
            list.Children.Add(RuleRow(rule));
        filling = false;
        ShowState();
    }

    Border RuleRow(SwitchRule rule)
    {
        var profile = new ComboBox { Width = 170, ItemsSource = new[] { Leave }.Concat(Enumerable.Range(1, KeyboardSettings.Profiles).Select(p => $"Profile {p}")).ToList(), SelectedIndex = rule.Profile + 1 ?? 0 };
        // A preset that was deleted stays in the list, so that the rule does not quietly change.
        var names = presets.Concat(rule.Preset is { } used && !presets.Contains(used) ? [used] : []).ToList();
        var lighting = new ComboBox { Width = 200, Margin = new(10, 0, 0, 0), ItemsSource = new[] { Leave }.Concat(names).ToList(), SelectedIndex = rule.Preset is null ? 0 : names.IndexOf(rule.Preset) + 1 };
        var remove = new Button { Content = "Remove", Margin = new(10, 0, 0, 0) };
        AutomationProperties.SetName(profile, $"Profile for {rule.Program}");
        AutomationProperties.SetName(lighting, $"Lighting for {rule.Program}");
        AutomationProperties.SetName(remove, $"Remove {rule.Program}");
        profile.SelectionChanged += (_, _) =>
        {
            int? wanted = profile.SelectedIndex == 0 ? null : profile.SelectedIndex - 1;
            if (wanted == rule.Profile)
                return;
            // While it is off, the warning comes when it is switched on.
            if (wanted is not null && rule.Profile is null && switcher!.Settings.SwitchAutomatically && !Confirm($"{Wear}\n\nUse profile {wanted + 1} for {rule.Program}?"))
            {
                profile.SelectedIndex = 0;
                return;
            }
            rule.Profile = wanted;
            switcher!.Save();
            ShowState();
        };
        lighting.SelectionChanged += (_, _) => { rule.Preset = lighting.SelectedIndex == 0 ? null : names[lighting.SelectedIndex - 1]; switcher!.Save(); ShowState(); };
        remove.Click += (_, _) => { Rules.Remove(rule); Save(); };
        return new()
        {
            Margin = new(0, 0, 0, 8),
            Child = new DockPanel
            {
                Children =
                {
                    Docked(Dock.Right, Side(Labelled("Profile", profile), Labelled("Lighting", lighting), remove)),
                    new TextBlock { Text = rule.Program, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MinWidth = 200, MaxWidth = 260, Margin = new(0, 0, 12, 0), ToolTip = rule.Program }
                }
            }
        };
        static StackPanel Labelled(string text, ComboBox box) =>
            Side(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new(box.Margin.Left, 0, 8, 0), Opacity = 0.7 }, box);
    }

    void ShowState()
    {
        if (switcher is null)
            return;
        bool works = switcher.Settings.SwitchAutomatically;
        state.Text = switcher.Problem is { } problem ? $"⚠ {problem}"
            : !works ? switcher.Settings.ReturnTo is null ? "Off. Nothing changes by itself." : "Off. Going back to the profile from before..."
            : Rules.Count == 0 ? "On, but there are no programs yet."
            : switcher.Profile is { } p ? $"On. The keyboard uses profile {p + 1} for a program." : "On.";
    }
}
