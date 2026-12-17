using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Rt75.App;

/// <summary>The battery at the top right, on every page. By cable, only the custom firmware version 5 and later says how full it is.</summary>
public sealed class LinkBadge : StackPanel
{
    const double Inside = 20;
    const int Low = 20;
    readonly Rectangle level = new() { HorizontalAlignment = HorizontalAlignment.Left, Height = 8, RadiusX = 1, RadiusY = 1, Margin = new(1.5) };
    readonly StackPanel battery;
    readonly TextBlock text = new() { VerticalAlignment = VerticalAlignment.Center };

    public LinkBadge()
    {
        Orientation = Orientation.Horizontal;
        Background = Brushes.Transparent;       // so that the tooltip also shows between the parts
        var outline = new SolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA0));
        battery = new()
        {
            Orientation = Orientation.Horizontal, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border { Width = Inside + 5, Height = 13, BorderThickness = new(1), CornerRadius = new(3), BorderBrush = outline, Child = level },
                new Rectangle { Width = 2, Height = 5, Fill = outline, VerticalAlignment = VerticalAlignment.Center }
            }
        };
        Children.Add(battery);
        Children.Add(text);
        Show(new(Link.None));
    }

    public void Show(LinkInfo now)
    {
        Visibility = now.Link == Link.None ? Visibility.Collapsed : Visibility.Visible;
        battery.Visibility = now is { Link: not Link.None, Battery: not null } ? Visibility.Visible : Visibility.Collapsed;
        level.Width = Inside * (now.Battery ?? 0) / 100;
        level.Fill = new SolidColorBrush(now.Charging ? Colors.LimeGreen : now.Battery <= Low ? Colors.OrangeRed : Color.FromRgb(0xD0, 0xD0, 0xD0));
        text.Text = now switch
        {
            { Battery: { } percent } => $"{percent}%{Power(now)}",
            { Link: Link.Cable } => "Cable",
            _ => "Battery unknown"
        };
        Opacity = now.Awake ? 1 : 0.5;
        ToolTip = now switch
        {
            { Link: Link.Cable, Ours: false } => "Connected by cable. With this firmware, the keyboard only tells its battery level through the 2.4 GHz receiver.",
            { Link: Link.Cable, Battery: null } => "Connected by cable. The keyboard does not know its battery level yet.",
            { Link: Link.Cable } => "Connected by cable. Battery level as the keyboard measures it.",
            { Battery: null } => "The receiver does not know the battery level yet. Press a key on the keyboard.",
            { Awake: false } => "Battery level as the receiver last heard it. The keyboard does not answer now: it may be asleep.",
            { Ours: true } => "Battery level as the keyboard measures it.",
            _ => "Battery level of the keyboard, as the receiver reports it."
        };
        AutomationProperties.SetName(this, Describe(now));
        AutomationProperties.SetName(text, Describe(now));
    }

    /// <summary>What the cable does for the battery. Below this level, "full" would be hard to believe.</summary>
    static string Power(LinkInfo now) => now.Charging ? ", charging" : !now.Power ? "" : now.Battery >= 90 ? ", full" : ", plugged in";

    /// <summary>In words, for the icon next to the clock and for screen readers.</summary>
    public static string Describe(LinkInfo now) => now switch
    {
        { Link: Link.None } => "Keyboard not connected",
        { Link: Link.Cable } => $"Connected by cable{(now.Battery is { } percent ? $", battery {percent}%{Power(now)}" : "")}",
        { Battery: { } percent } => $"Battery {percent}%{Power(now)}{(now.Awake ? "" : " (keyboard asleep or away)")}",
        _ => "Connected by receiver, battery unknown"
    };
}
