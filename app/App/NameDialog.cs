using System.Windows;
using System.Windows.Controls;

namespace Rt75.App;

/// <summary>Asks for a name to save something under.</summary>
sealed class NameDialog : Window
{
    readonly TextBox box = new() { MinWidth = 300 };
    readonly TextBlock problem = new() { Margin = new(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 300, MinHeight = 20 };

    NameDialog(Window owner, string name, string title, string label)
    {
        Title = title;
        Owner = owner;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        box.Text = name;
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        var save = new Button { Content = "Save", IsDefault = true, MinWidth = 90, Margin = new(0, 0, 8, 0) };
        save.Click += (_, _) =>
        {
            if (LayerStore.NameProblem(box.Text) is { } p)
                problem.Text = p;
            else
                DialogResult = true;
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        Content = new StackPanel
        {
            Margin = new(20),
            Children =
            {
                new TextBlock { Text = "Name", Margin = new(0, 0, 0, 6) }, box, problem,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 8, 0, 0), Children = { save, cancel } }
            }
        };
        Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
    }

    /// <summary>The name, or null if cancelled.</summary>
    public static string? Ask(Window owner, string suggestion, string title = "Save as preset", string label = "Preset name")
    {
        var dialog = new NameDialog(owner, suggestion, title, label);
        return dialog.ShowDialog() == true ? dialog.box.Text.Trim() : null;
    }
}
