using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Rt75.Linux;

/// <summary>A tab's page. It is told when it comes into view and when it leaves, because it reads the keyboard only while it is seen.</summary>
public interface IPage
{
    void Showing(bool visible);
}

/// <summary>The same few building blocks for every page.</summary>
public static class Rows
{
    public const string AppName = "RT75 Pro Manager";
    public const double LabelWidth = 190;

    public static T Docked<T>(Dock side, T element) where T : Control
    {
        DockPanel.SetDock(element, side);
        return element;
    }

    public static TextBlock Heading(string text, double above = 0) =>
        new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 18, TextWrapping = TextWrapping.Wrap, Margin = new(0, above, 0, 12) };

    public static DockPanel Row(string label, Control control) => new()
    {
        Margin = new(0, 0, 0, 10),
        Children = { Docked(Dock.Left, new TextBlock { Text = label, Width = LabelWidth, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }), control }
    };

    public static TextBlock Note(string text, double left = LabelWidth) =>
        new() { Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new(left, left > 0 ? -4 : 0, 0, 10) };

    public static StackPanel Side(params Control[] elements)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
        foreach (var e in elements)
            panel.Children.Add(e);
        return panel;
    }

    /// <summary>What can go wrong while talking to the keyboard.</summary>
    public static bool Expected(Exception e) => e is KeyboardException or Win32Exception or IOException or UnauthorizedAccessException;

    /// <summary>Asks before something that cannot be undone.</summary>
    public static Func<string, Task<bool>> Confirm { get; set; } = question => Dialogs.Ask(question, warning: true);

    public static SolidColorBrush Brush(Rgb c) => new(Color.FromRgb(c.R, c.G, c.B));
}
