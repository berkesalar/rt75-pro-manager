// Does the RT75's polling rate setting limit its key presses? Set 125 Hz in the app, then press many keys in this window.
// Only listens: sends nothing to the keyboard and stores nothing. With --self-test it judges simulated typing instead.
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Rt75.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--self-test", var file])
            return SelfTest.Run(file);
        var app = new Application { ThemeMode = ThemeMode.Dark };
        try { app.Run(new TimingWindow()); }
        catch (Win32Exception e) { MessageBox.Show($"Windows does not allow listening to the keyboard.\n\n{e.Message}", "Key timing test"); return 1; }
        return 0;
    }
}

sealed class TimingWindow : Window
{
    readonly object sync = new();
    readonly TextBlock verdict = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 18, 0, 8) };
    readonly TextBlock numbers = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8, LineHeight = 22 };
    readonly ProgressBar progress = new() { Maximum = Gaps.Needed, Height = 6, Margin = new(0, 18, 0, 0) };
    Gaps gaps = new();
    volatile bool front;

    public TimingWindow()
    {
        (Title, Width, SizeToContent, ResizeMode) = ("Key timing test", 620, SizeToContent.Height, ResizeMode.CanMinimize);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AutomationProperties.SetName(progress, "Progress");
        var restart = new Button { Content = "Start again", Focusable = false, Margin = new(0, 18, 0, 0) };     // a key must not click it
        restart.Click += (_, _) => { lock (sync) gaps = new(); Show(this, EventArgs.Empty); };
        Content = new StackPanel
        {
            Margin = new(24),
            Children =
            {
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, LineHeight = 22,
                    Text = "1. In RT75 Pro Manager, open the Keyboard tab, choose 125 Hz and click Apply.\n" +
                           "2. Click this window.\n" +
                           "3. Put your fingers on A S D F and J K L ; and drum quickly on all of them, until the bar is full."
                },
                progress, verdict, numbers, restart
            }
        };
        PreviewKeyDown += (_, e) => e.Handled = true;
        Activated += (_, _) => front = true;
        Deactivated += (_, _) => front = false;
        var listener = new KeyListener(Moved, Moved);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += Show;
        timer.Start();
        Closed += (_, _) => listener.Dispose();
        Show(this, EventArgs.Empty);
    }

    /// <summary>On the listener's thread, which does nothing else.</summary>
    void Moved(int key)
    {
        double now = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
        if (Thread.CurrentThread.Priority != ThreadPriority.Highest)
            Thread.CurrentThread.Priority = ThreadPriority.Highest;
        if (!front)
            return;
        lock (sync)
            gaps.Add(now);
    }

    void Show(object? sender, EventArgs e)
    {
        lock (sync)
        {
            progress.Value = gaps.Judged;
            verdict.Text = gaps.Verdict switch
            {
                Verdict.Faster => "Key presses arrive faster than 125 Hz allows. If 125 Hz is set, the setting does not limit them.",
                Verdict.FitsLimit => "Key presses arrive as if limited to 125 Hz. To be sure, set 8000 Hz in the app, click Start again and compare.",
                Verdict.Unclear => "Not clear yet. Keep drumming.",
                _ => "Waiting for key presses."
            };
            numbers.Text = $"{gaps.TooClose} times, two key movements came 1.5 to 6.5 ms apart. 125 Hz cannot do that.\n" +
                           $"{gaps.Apart} times, they came 6.5 to 40 ms apart. Any rate can do that.";
        }
    }
}

/// <summary>Simulated drumming, sent by a keyboard with and without a limit, and delivered by Windows with realistic delays.</summary>
static class SelfTest
{
    public static int Run(string file)
    {
        using var log = new StreamWriter(file);
        int failed = 0;
        foreach (var (name, grid, wanted) in new[] { ("no limit", 0.125, Verdict.Faster), ("limited to 125 Hz", 8.0, Verdict.FitsLimit) })
        {
            var shares = new List<double>();
            int right = 0;
            for (int seed = 0; seed < 500; seed++)
            {
                var gaps = Drum(new Random(seed), grid);
                shares.Add(gaps.Share);
                if (gaps.Verdict == wanted)
                    right++;
                else if (gaps.Verdict != Verdict.Unclear)
                    failed++;               // a wrong answer is worse than none
            }
            if (right < 490)
                failed++;
            log.WriteLine($"{name}: {right} of 500 judged right, too close in {shares.Min():P1} to {shares.Max():P1}");
        }
        log.WriteLine(failed == 0 ? "All passed." : "FAILED.");
        return failed == 0 ? 0 : 1;
    }

    static Gaps Drum(Random random, double grid)
    {
        var moves = new List<double>();
        for (int finger = 0; finger < 8; finger++)
            for (double t = random.NextDouble() * 150; t < 60_000; t += 90 + random.NextDouble() * 120)
            {
                moves.Add(t);                                       // down, and up again 40 to 80 ms later
                moves.Add(t + 40 + random.NextDouble() * 40);
            }
        moves.Sort();
        var gaps = new Gaps();
        double before = 0;
        foreach (double move in moves)
        {
            double delay = 0.05 + random.NextDouble() * 0.3 + (random.Next(200) == 0 ? random.NextDouble() * 4 : 0);
            before = Math.Max(before + 0.01, Math.Ceiling(move / grid) * grid + delay);
            gaps.Add(before);
            if (gaps.Judged >= Gaps.Needed)
                break;
        }
        return gaps;
    }
}
