using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Rt75.App;

/// <summary>Draws the keyboard with its current colours. Clicking a key acts like pressing it.</summary>
public sealed class KeyboardPreview : FrameworkElement
{
    const double Wide = 16, High = 6.25, Gap = 0.05;
    static readonly Brush Case = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14));
    static readonly Typeface Font = new("Segoe UI Semibold");
    readonly Rgb[] colours = new Rgb[Keys.All.Length];
    // The drawing is made once per size. After that only the colours of these brushes change, which is far cheaper.
    readonly SolidColorBrush[] fills = [.. Keys.All.Select(_ => new SolidColorBrush(Colors.Black))], inks = [.. Keys.All.Select(_ => new SolidColorBrush(Colors.White))];
    readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };

    public Action<Rgb[]>? Source { get; set; }
    public event Action<int>? KeyClicked;

    /// <summary>Whether the keys that are not chosen are dimmed.</summary>
    public bool Dim { get; init; } = true;

    /// <summary>A second line on every key.</summary>
    public string[]? Notes
    {
        get => notes;
        set
        {
            if (value is not null && notes is not null && value.AsSpan().SequenceEqual(notes))
                return;
            notes = value;
            InvalidateVisual();
        }
    }
    string[]? notes;

    /// <summary>While set, keys are chosen by clicking or dragging instead of pressed.</summary>
    public bool[]? Chosen
    {
        get => chosen;
        set { chosen = value; Cursor = value is null ? null : Cursors.Hand; InvalidateVisual(); }
    }
    public event Action? ChosenChanged;

    /// <summary>Keys that get an outline.</summary>
    public bool[]? Marked
    {
        get => marked;
        set { marked = value; InvalidateVisual(); }
    }

    static readonly Brush Veil = new SolidColorBrush(Color.FromArgb(0xC8, 0x12, 0x12, 0x14));
    static readonly Pen Outline = new(Brushes.White, 2);
    bool[]? chosen, marked;
    bool painting;

    public KeyboardPreview()
    {
        // Not CompositionTarget.Rendering: that keeps WPF drawing at the monitor's full rate, even while minimised.
        timer.Tick += Refresh;
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) => timer.Stop();
    }

    void Refresh(object? sender, EventArgs e)
    {
        if (Source is null || !IsVisible || Window.GetWindow(this)?.WindowState == WindowState.Minimized)
            return;
        Source(colours);
        for (int i = 0; i < colours.Length; i++)
        {
            var c = colours[i];
            var fill = Color.FromRgb(c.R, c.G, c.B);
            if (fills[i].Color == fill)
                continue;
            fills[i].Color = fill;
            var ink = 0.3 * c.R + 0.59 * c.G + 0.11 * c.B > 120 ? Colors.Black : Colors.White;
            if (inks[i].Color != ink)
                inks[i].Color = ink;
        }
    }

    double Scale => Math.Min(ActualWidth / (Wide + 0.4), ActualHeight / (High + 0.4));
    Point Origin => new((ActualWidth - Wide * Scale) / 2, (ActualHeight - High * Scale) / 2);

    static Rect Area(Key k, double scale, Point origin) => new(origin.X + (k.X + Gap) * scale, origin.Y + (k.Y + Gap) * scale,
        (k.Width - 2 * Gap) * scale, (1 - 2 * Gap) * scale);

    protected override Size MeasureOverride(Size available) => new(
        double.IsInfinity(available.Width) ? 800 : available.Width, double.IsInfinity(available.Height) ? 320 : available.Height);

    protected override void OnRender(DrawingContext g)
    {
        double scale = Scale;
        if (scale <= 0)
            return;
        var origin = Origin;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        g.DrawRoundedRectangle(Case, null, new(origin.X - 0.2 * scale, origin.Y - 0.2 * scale, (Wide + 0.4) * scale, (High + 0.4) * scale),
            0.25 * scale, 0.25 * scale);
        for (int i = 0; i < fills.Length; i++)
        {
            string name = Keys.All[i].Name;
            var area = Area(Keys.All[i], scale, origin);
            g.DrawRoundedRectangle(fills[i], null, area, 0.12 * scale, 0.12 * scale);
            var label = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, scale * (name.Length > 3 ? 0.22 : 0.27), inks[i], dpi);
            g.DrawText(label, new(area.X + (area.Width - label.Width) / 2, area.Y + (area.Height - label.Height) * (notes is null ? 0.5 : 0.2)));
            if (notes is not null)
            {
                var note = new FormattedText(notes[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, scale * 0.21, inks[i], dpi);
                g.DrawText(note, new(area.X + (area.Width - note.Width) / 2, area.Y + (area.Height - note.Height) * 0.88));
            }
            if (marked?[i] == true)
                g.DrawRoundedRectangle(null, Outline, area, 0.12 * scale, 0.12 * scale);
            if (chosen is not null)
                g.DrawRoundedRectangle(chosen[i] || !Dim ? null : Veil, chosen[i] ? Outline : null, area, 0.12 * scale, 0.12 * scale);
        }
    }

    int KeyAt(Point p) => Array.FindIndex(Keys.All, k => Area(k, Scale, Origin).Contains(p));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        int key = KeyAt(e.GetPosition(this));
        if (key < 0)
            return;
        if (chosen is null)
        {
            KeyClicked?.Invoke(key);
            return;
        }
        painting = !chosen[key];        // dragging on does the same to every key it touches
        CaptureMouse();
        Paint(key);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured && KeyAt(e.GetPosition(this)) is >= 0 and var key)
            Paint(key);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    void Paint(int key)
    {
        if (chosen is null || chosen[key] == painting)
            return;
        chosen[key] = painting;
        InvalidateVisual();
        ChosenChanged?.Invoke();
    }
}
