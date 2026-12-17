using System.ComponentModel;
using System.Diagnostics;

namespace Rt75;

public enum LinkState
{
    Searching, Streaming, Paused, KeyboardEffect, Problem,
    /// <summary>By radio only: the keyboard does not answer, its firmware cannot do this yet, or the user does not want it.</summary>
    Asleep, TooOld, Off,
    /// <summary>The Player does not touch the keyboard at all, because its firmware is being changed.</summary>
    Away
}

/// <summary>Renders the layers on its own thread, as many times a second as asked, and streams them while a keyboard is there.</summary>
public sealed class Player : IDisposable
{
    /// <summary>Pictures per second one can choose. Fewer than 10 would slow the effects down, because one step of them is at most 0.1 s.
    /// More than 74 the keyboard cannot show: it needs 13.5 ms to draw a whole picture (analysis/docs/lighting.md).</summary>
    public const int Fewest = 10, Most = 74, Usual = 60;
    static readonly TimeSpan Retry = TimeSpan.FromSeconds(2), Check = TimeSpan.FromSeconds(1);

    readonly LayerStack stack;
    readonly Func<IReportPipe?> open;
    readonly Thread thread;
    readonly object latestLock = new();
    readonly Rgb[] latest = new Rgb[Keys.All.Length];
    volatile bool stop, paused, take, away;
    volatile int rate = Usual;

    public Player(LayerStack stack, Func<IReportPipe?> open)
    {
        (this.stack, this.open) = (stack, open);
        thread = new(Run) { IsBackground = true, Name = "Lighting", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public LinkState State { get; private set; }
    /// <summary>What went wrong, when State is Problem.</summary>
    public string Problem { get; private set; } = "";
    /// <summary>Pictures sent during the last second.</summary>
    public int PerSecond { get; private set; }
    /// <summary>Whether the last keyboard found applies its polling rate to key presses.</summary>
    public bool PollingRateWorks { get; private set; }
    public bool Paused { get => paused; set => paused = value; }
    /// <summary>Pictures per second, from Fewest to Most.</summary>
    public int Rate { get => rate; set => rate = Math.Clamp(value, Fewest, Most); }

    /// <summary>Lets go of the keyboard completely. It did once State is Away.</summary>
    public bool Away { get => away; set => away = value; }

    /// <summary>Take the lights back after an effect was chosen on the keyboard.</summary>
    public void TakeControl() => take = true;

    public void Latest(Rgb[] picture)
    {
        lock (latestLock)
            latest.CopyTo(picture, 0);
    }

    void Run()
    {
        using var timer = new PreciseTimer();
        var clock = Stopwatch.StartNew();
        TimeSpan last = default, next = default, retryAt = default, checkAt = default, secondAt = default;
        var picture = new Rgb[Keys.All.Length];
        LiveColours? keyboard = null;
        int sent = 0;

        while (!stop)
        {
            next += TimeSpan.FromSeconds(1.0 / rate);
            if (clock.Elapsed - next > TimeSpan.FromMilliseconds(100))
                next = clock.Elapsed;           // we were held up: do not rush to catch up
            else
                timer.Wait(next - clock.Elapsed);
            var now = clock.Elapsed;
            stack.Render(Math.Min((now - last).TotalSeconds, 0.1), picture);
            last = now;
            lock (latestLock)
                picture.CopyTo(latest, 0);

            if (now >= secondAt)
            {
                (PerSecond, sent) = (sent, 0);
                secondAt = now + TimeSpan.FromSeconds(1);
            }
            if (away)
            {
                keyboard?.Dispose();
                (keyboard, retryAt, State) = (null, default, LinkState.Away);
                continue;
            }
            try
            {
                if (keyboard is null)
                {
                    if (now < retryAt)
                        continue;
                    retryAt = now + Retry;
                    if (paused)
                    {
                        State = LinkState.Paused;
                        continue;
                    }
                    if (open() is not { } pipe)
                    {
                        State = LinkState.Searching;
                        continue;
                    }
                    try { keyboard = new(pipe); }
                    catch { pipe.Dispose(); throw; }
                    PollingRateWorks = keyboard.PollingRateWorks;
                    take = true;
                }
                if (paused)
                {
                    State = LinkState.Paused;
                    continue;
                }
                bool check = now >= checkAt;
                if (check)
                    checkAt = now + Check;
                if (take)
                {
                    take = false;
                    keyboard.TakeControl();
                    State = LinkState.Streaming;
                }
                else if (check || State == LinkState.Paused)
                    State = keyboard.InControl ? LinkState.Streaming : LinkState.KeyboardEffect;
                if (State == LinkState.Streaming)
                {
                    keyboard.Show(picture, everything: check);
                    sent++;
                }
            }
            catch (Exception e) when (e is KeyboardException or IOException or Win32Exception or UnauthorizedAccessException)
            {
                keyboard?.Dispose();
                keyboard = null;
                retryAt = clock.Elapsed + Retry;
                Problem = e.Message;
                State = LinkState.Problem;
            }
        }
        keyboard?.Dispose();
    }

    public void Dispose()
    {
        stop = true;
        thread.Join(2000);
    }
}
