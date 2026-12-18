using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Threading;

namespace Rt75.Linux;

/// <summary>Draws the keyboard with its current colours. Clicking a key acts like pressing it.</summary>
public sealed class KeyboardPreview : Control, ICustomHitTest
{
    const double Wide = 16, High = 6.25, Gap = 0.05;
    static readonly IBrush Case = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14));
    static readonly Typeface Font = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    readonly Rgb[] colours = new Rgb[Keys.All.Length];
    readonly Rgb[] shown = new Rgb[Keys.All.Length];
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
        set { chosen = value; Cursor = value is null ? Cursor.Default : new Cursor(StandardCursorType.Hand); InvalidateVisual(); }
    }
    public event Action? ChosenChanged;

    /// <summary>Keys that get an outline.</summary>
    public bool[]? Marked
    {
        get => marked;
        set { marked = value; InvalidateVisual(); }
    }

    static readonly IBrush Veil = new SolidColorBrush(Color.FromArgb(0xC8, 0x12, 0x12, 0x14));
    static readonly IPen Outline = new Pen(Brushes.White, 2);
    bool[]? chosen, marked;
    bool painting, dragging;

    public KeyboardPreview()
    {
        ClipToBounds = true;
        timer.Tick += Refresh;
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    void Refresh(object? sender, EventArgs e)
    {
        if (Source is null || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized } or Window { IsVisible: false })
            return;
        Source(colours);
        if (colours.AsSpan().SequenceEqual(shown))
            return;
        colours.CopyTo(shown, 0);
        InvalidateVisual();
    }

    double Scale => Math.Min(Bounds.Width / (Wide + 0.4), Bounds.Height / (High + 0.4));
    Point Origin => new((Bounds.Width - Wide * Scale) / 2, (Bounds.Height - High * Scale) / 2);

    static Rect Area(Key k, double scale, Point origin) => new(origin.X + (k.X + Gap) * scale, origin.Y + (k.Y + Gap) * scale,
        (k.Width - 2 * Gap) * scale, (1 - 2 * Gap) * scale);

    protected override Size MeasureOverride(Size available) => new(
        double.IsInfinity(available.Width) ? 800 : available.Width, double.IsInfinity(available.Height) ? 320 : available.Height);

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    public override void Render(DrawingContext g)
    {
        double scale = Scale;
        if (scale <= 0)
            return;
        var origin = Origin;
        g.DrawRectangle(Case, null, new Rect(origin.X - 0.2 * scale, origin.Y - 0.2 * scale, (Wide + 0.4) * scale, (High + 0.4) * scale), 0.25 * scale, 0.25 * scale);
        for (int i = 0; i < shown.Length; i++)
        {
            var c = shown[i];
            IBrush fill = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            IBrush ink = 0.3 * c.R + 0.59 * c.G + 0.11 * c.B > 120 ? Brushes.Black : Brushes.White;
            string name = Keys.All[i].Name;
            var area = Area(Keys.All[i], scale, origin);
            g.DrawRectangle(fill, null, area, 0.12 * scale, 0.12 * scale);
            var label = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, scale * (name.Length > 3 ? 0.22 : 0.27), ink);
            g.DrawText(label, new Point(area.X + (area.Width - label.Width) / 2, area.Y + (area.Height - label.Height) * (notes is null ? 0.5 : 0.2)));
            if (notes is not null)
            {
                var note = new FormattedText(notes[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, scale * 0.21, ink);
                g.DrawText(note, new Point(area.X + (area.Width - note.Width) / 2, area.Y + (area.Height - note.Height) * 0.88));
            }
            if (marked?[i] == true)
                g.DrawRectangle(null, Outline, area, 0.12 * scale, 0.12 * scale);
            if (chosen is not null)
                g.DrawRectangle(chosen[i] || !Dim ? null : Veil, chosen[i] ? Outline : null, area, 0.12 * scale, 0.12 * scale);
        }
    }

    int KeyAt(Point p)
    {
        double scale = Scale;
        var origin = Origin;
        return Array.FindIndex(Keys.All, k => Area(k, scale, origin).Contains(p));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || KeyAt(e.GetPosition(this)) is not (>= 0 and var key))
            return;
        if (chosen is null)
        {
            KeyClicked?.Invoke(key);
            return;
        }
        painting = !chosen[key];        // dragging on does the same to every key it touches
        dragging = true;
        e.Pointer.Capture(this);
        Paint(key);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (dragging && KeyAt(e.GetPosition(this)) is >= 0 and var key)
            Paint(key);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        dragging = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        dragging = false;
    }

    void Paint(int key)
    {
        if (chosen is null || chosen[key] == painting)
            return;
        chosen[key] = painting;
        InvalidateVisual();
        ChosenChanged?.Invoke();
    }
}
