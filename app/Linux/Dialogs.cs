using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Rt75.Linux;

/// <summary>Small windows that tell something or ask. Avalonia has no message box of its own.</summary>
public static class Dialogs
{
    /// <summary>The main window, which owns them.</summary>
    public static Window? Owner { get; set; }

    public static Task Tell(string text) => Show(text, ["OK"], warning: false);

    /// <summary>True for yes. Escape or closing the window means no.</summary>
    public static async Task<bool> Ask(string text, bool warning = false) => await Show(text, ["Yes", "No"], warning) == 0;

    /// <summary>Shows the window, owned by the main window while that is on screen, and waits for it to close.</summary>
    public static async Task<T> Run<T>(Window dialog, Func<T> result)
    {
        if (Owner is { IsVisible: true } owner)
            await dialog.ShowDialog(owner);
        else
        {
            var closed = new TaskCompletionSource();
            dialog.Closed += (_, _) => closed.TrySetResult();
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Show();
            await closed.Task;
        }
        return result();
    }

    /// <returns>The index of the button, or the last one's if the window was closed.</returns>
    static Task<int> Show(string text, string[] buttons, bool warning)
    {
        int chosen = buttons.Length - 1;
        var dialog = new Window
        {
            Title = Rows.AppName, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, MaxWidth = 560
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new(0, 16, 0, 0) };
        for (int i = 0; i < buttons.Length; i++)
        {
            int at = i;
            // Questions that cannot be undone start on "No", like on Windows.
            var button = new Button { Content = buttons[i], MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = buttons.Length == 1 || at == buttons.Length - 1 && warning || at == 0 && !warning, IsCancel = at == buttons.Length - 1 };
            button.Click += (_, _) => { chosen = at; dialog.Close(); };
            row.Children.Add(button);
        }
        var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 500 };
        var content = new DockPanel { Margin = new(20), Children = { Rows.Docked(Dock.Bottom, row) } };
        if (warning)
            content.Children.Add(Rows.Docked(Dock.Left, new TextBlock { Text = "⚠", FontSize = 26, Foreground = Brushes.Orange, Margin = new(0, -4, 14, 0) }));
        content.Children.Add(body);
        dialog.Content = content;
        dialog.Opened += (_, _) => row.Children.OfType<Button>().FirstOrDefault(b => b.IsDefault)?.Focus(NavigationMethod.Tab);
        return Run(dialog, () => chosen);
    }

    /// <summary>The colour picker. Null if cancelled.</summary>
    public static Task<Rgb?> ChooseColour(Rgb start)
    {
        Rgb? chosen = null;
        var view = new ColorView
        {
            Color = Color.FromRgb(start.R, start.G, start.B), IsAlphaEnabled = false, IsAlphaVisible = false, Width = 520, Height = 420
        };
        var dialog = new Window
        {
            Title = "Choose a colour", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => { var c = view.Color; chosen = new Rgb(c.R, c.G, c.B); dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new DockPanel
        {
            Margin = new(16),
            Children =
            {
                Rows.Docked(Dock.Bottom, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new(0, 12, 0, 0), Children = { ok, cancel } }),
                view
            }
        };
        return Run(dialog, () => chosen);
    }

    /// <summary>Asks for a name to save something under. Null if cancelled.</summary>
    public static Task<string?> AskName(string suggestion, string title = "Save as preset", string label = "Preset name")
    {
        string? result = null;
        var box = new TextBox { Text = suggestion, MinWidth = 300 };
        Avalonia.Automation.AutomationProperties.SetName(box, label);
        var problem = new TextBlock { Margin = new(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 300, MinHeight = 20 };
        var dialog = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var save = new Button { Content = "Save", IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        save.Click += (_, _) =>
        {
            if (LayerStore.NameProblem(box.Text ?? "") is { } p)
                problem.Text = p;
            else
            {
                result = (box.Text ?? "").Trim();
                dialog.Close();
            }
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new(20),
            Children =
            {
                new TextBlock { Text = "Name", Margin = new(0, 0, 0, 6) }, box, problem,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new(0, 8, 0, 0), Children = { save, cancel } }
            }
        };
        dialog.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        return Run(dialog, () => result);
    }

    /// <summary>A menu that opens below (or above) a button.</summary>
    public static ContextMenu Menu(Control target, PlacementMode placement = PlacementMode.Bottom) => new() { PlacementTarget = target, Placement = placement };

    public static MenuItem Item(string text, Action action)
    {
        var item = new MenuItem { Header = new TextBlock { Text = text } };     // a plain string would take "_" for an access key
        Avalonia.Automation.AutomationProperties.SetName(item, text);
        item.Click += (_, _) => action();
        return item;
    }
}
