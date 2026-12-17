using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static Rt75.App.Rows;

namespace Rt75.App;

/// <summary>Leads through the calibration of the switches, with a picture of the keys that still have to be pressed.</summary>
public sealed class CalibrationView : Grid
{
    static readonly Rgb Todo = new(0x2B, 0x2B, 0x30), Half = new(0xE0, 0x9A, 0x20), Ready = new(0x1E, 0x8B, 0x55), Again = new(0xC8, 0x32, 0x32);

    readonly TextBlock title = Heading(""), text = new() { TextWrapping = TextWrapping.Wrap, FontSize = 15, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Button go = new() { MinWidth = 90, Margin = new(0, 0, 8, 0) }, close = new() { Content = "Close", MinWidth = 90 };
    readonly KeyboardPreview board = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly KeyBlocker blocker;
    Calibration? calibration;
    CancellationTokenSource finish = new();
    bool running;

    /// <summary>Finds the keyboard's settings interface; null if the keyboard is not there.</summary>
    public Func<IFeaturePipe?> Open { get; set; } = () => null;
    public event Action? Closed;
    /// <summary>Only tests switch this off.</summary>
    public bool BlockKeys { get; set; } = true;

    public CalibrationView()
    {
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new(1, GridUnitType.Star) })
            RowDefinitions.Add(new() { Height = height });
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        text.MinHeight = 110;
        Put(0, title);
        Put(1, text);
        Put(2, new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 12, 0, 16), Children = { go, close } });
        Put(3, board);
        // Space and Enter must not press buttons while keys are being calibrated.
        blocker = new(() => Window.GetWindow(this)?.IsActive == true);
        board.Source = picture =>
        {
            for (int i = 0; i < picture.Length; i++)
                picture[i] = calibration is not { } c ? Todo : c.Down[i] > 0.15 ? Half : c.Short[i] ? Again : c.Pressed[i] ? Ready : Todo;
        };
        go.Click += async (_, _) =>
        {
            if (running)
                finish.Cancel();
            else
                await Run();
        };
        close.Click += (_, _) => Closed?.Invoke();
        timer.Tick += (_, _) => Show();
        // Leaving the page ends the part where keys have to be pressed. The keyboard keeps the keys done so far.
        IsVisibleChanged += (_, _) => { if (!IsVisible) finish.Cancel(); };
        Start();
    }

    void Put(int row, UIElement element)
    {
        SetRow(element, row);
        Children.Add(element);
    }

    /// <summary>Shows the first page.</summary>
    public void Start()
    {
        if (running)
            return;
        calibration = null;
        title.Text = "Calibrate the switches";
        text.Text = "The keyboard learns where the top and the bottom of every key are. Do this after putting in other switches or changing the switch type, or when depths look wrong.\n\n"
            + "It takes about a minute: first you do not touch the keyboard for a few seconds, then you press every key all the way down once. It replaces the old calibration, for all 4 profiles.";
        go.Content = "Start";
        go.Visibility = close.Visibility = Visibility.Visible;
    }

    async Task Run()
    {
        running = true;
        finish = new();
        var c = calibration = new();
        timer.Start();
        Show();
        try
        {
            var stop = finish.Token;
            await KeyboardSettings.Use(Open, keyboard => { c.Run(keyboard, stop); return 0; });
            int done = c.Pressed.Count(p => p), all = c.Pressed.Length;
            title.Text = "Calibration saved";
            text.Text = done == all ? "All keys are calibrated."
                : $"{done} of {all} keys have a new calibration. The others have a new top, but keep their old bottom. If they behave oddly, calibrate again and press every key.";
            if (NamesOfShort(c) is { Length: > 0 } names)
                text.Text += $"\n\nThese went down less far than the others: {names}. If they behave oddly, calibrate again and press them all the way down.";
        }
        catch (Exception e) when (Expected(e))
        {
            title.Text = "The calibration did not finish";
            text.Text = $"{e.Message}\n\nYou can start again at any time.";
        }
        finally
        {
            blocker.On = running = false;
            timer.Stop();
        }
        go.Content = "Calibrate again";
        go.Visibility = close.Visibility = Visibility.Visible;
    }

    static string NamesOfShort(Calibration c) => string.Join(", ", Enumerable.Range(0, c.Short.Length).Where(i => c.Short[i]).Select(SocdPage.NameOf));

    void Show()
    {
        if (!running || calibration is not { } c)
            return;
        bool press = c.Now == Calibration.Step.Press;
        blocker.On = BlockKeys && press && IsVisible;
        close.Visibility = Visibility.Collapsed;
        go.Visibility = press ? Visibility.Visible : Visibility.Collapsed;
        go.Content = "Finish now";
        (title.Text, text.Text) = c.Now switch
        {
            Calibration.Step.Released => ("Step 1 of 2: take your hands off the keyboard", $"Do not touch any key for {Math.Ceiling(c.Left.TotalSeconds):0} seconds. Keep the cable connected."
                + (c.Moved >= 0 ? $"\n\n{SocdPage.NameOf(c.Moved)} moved, so it started again." : "")),
            Calibration.Step.Press => ("Step 2 of 2: press every key all the way down", $"One after the other, slowly. A key turns green when you let go of it. {c.Pressed.Count(p => p)} of {c.Pressed.Length} keys are done.\n\n"
                + (NamesOfShort(c) is { Length: > 0 } names ? $"Red keys went down less far than the others. Press them once more, all the way down: {names}.\n\n" : "")
                + "Meanwhile the keys do nothing in Windows, as long as this window is in front. Actuation points and dead zones do not matter here. It finishes by itself after the last key. \"Finish now\" (with the mouse) stops earlier: keys that were not pressed keep their old bottom."),
            _ => ("Saving...", "Keep the cable connected.")
        };
    }
}

/// <summary>Keeps key presses from Windows while it is on and its condition holds.</summary>
sealed class KeyBlocker(Func<bool> when)
{
    delegate nint Hook(int code, nint w, nint l);
    Hook? keep;                                 // Windows only has a pointer to it
    nint hook;

    public bool On
    {
        get => hook != 0;
        set
        {
            if (value == On)
                return;
            if (value)
                hook = SetWindowsHookExW(13 /* all keyboards */, keep = (code, w, l) => code >= 0 && when() ? 1 : CallNextHookEx(0, code, w, l), GetModuleHandleW(0), 0);
            else
            {
                UnhookWindowsHookEx(hook);
                hook = 0;
            }
        }
    }

    [DllImport("user32")] static extern nint SetWindowsHookExW(int kind, Hook hook, nint module, uint thread);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] static extern nint CallNextHookEx(nint hook, int code, nint w, nint l);
    [DllImport("kernel32")] static extern nint GetModuleHandleW(nint name);
}
