using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Rt75.App;

/// <summary>The same few building blocks for every page.</summary>
public static class Rows
{
    public const string AppName = "RT75 Pro Manager";
    public const double LabelWidth = 190;

    public static T Docked<T>(Dock side, T element) where T : UIElement
    {
        DockPanel.SetDock(element, side);
        return element;
    }

    public static TextBlock Heading(string text, double above = 0) =>
        new() { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 18, TextWrapping = TextWrapping.Wrap, Margin = new(0, above, 0, 12) };

    public static DockPanel Row(string label, UIElement control) => new()
    {
        Margin = new(0, 0, 0, 10),
        Children = { Docked(Dock.Left, new TextBlock { Text = label, Width = LabelWidth, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }), control }
    };

    public static TextBlock Note(string text, double left = LabelWidth) =>
        new() { Text = text, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new(left, left > 0 ? -4 : 0, 0, 10) };

    public static StackPanel Side(params UIElement[] elements)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var e in elements)
            panel.Children.Add(e);
        return panel;
    }

    /// <summary>What can go wrong while talking to the keyboard.</summary>
    public static bool Expected(Exception e) => e is KeyboardException or Win32Exception or IOException or UnauthorizedAccessException;

    /// <summary>Asks before something that cannot be undone. Tests answer by themselves.</summary>
    public static Func<string, bool> Confirm { get; set; } = question =>
        MessageBox.Show(question, AppName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
}
