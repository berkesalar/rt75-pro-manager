using System.ComponentModel;
using System.Diagnostics;

namespace Rt75;

/// <summary>
/// Sends the pictures of the Player through the 2.4 GHz receiver while the keyboard is awake on it, on its own thread. As often as the
/// radio takes them, and giving way to everybody else who talks to the keyboard.
/// </summary>
public sealed class RadioPlayer : IDisposable
{
    static readonly TimeSpan Check = TimeSpan.FromSeconds(1), Idle = TimeSpan.FromMilliseconds(100), Retry = TimeSpan.FromSeconds(2);
    const int Attempts = 5, NotWanted = -1;

    readonly Action<Rgb[]> latest;
    readonly Func<IFeaturePipe?> receiver;
    readonly Func<LinkInfo> link;
    readonly Thread thread;
    volatile bool stop, paused, take;
    volatile int format, rate = Player.Usual;

    /// <param name="latest">Fills in the picture to show.</param>
    /// <param name="receiver">Opens the receiver's settings interface; null if it is not there.</param>
    /// <param name="link">What LinkWatch knows about the connection.</param>
    public RadioPlayer(Action<Rgb[]> latest, Func<IFeaturePipe?> receiver, Func<LinkInfo> link)
    {
        (this.latest, this.receiver, this.link) = (latest, receiver, link);
        thread = new(Run) { IsBackground = true, Name = "Lighting by radio" };
        thread.Start();
    }

    public LinkState State { get; private set; }
    /// <summary>Pictures sent during the last second, also if only a part of them changed.</summary>
    public int PerSecond { get; private set; }
    public bool Paused { get => paused; set => paused = value; }
    /// <summary>Null leaves the lights to the keyboard.</summary>
    public RadioFormat? Format
    {
        get => format == NotWanted ? null : (RadioFormat)format;
        set => format = value is { } f ? (int)f : NotWanted;
    }

    /// <summary>Pictures per second asked for. By radio there are never more than Most for the format.</summary>
    public int Rate { get => rate; set => rate = Math.Clamp(value, Player.Fewest, Player.Most); }

    /// <summary>Seldom enough to leave the radio some time for key presses: each picture takes 3 or 2 packets, and a packet
    /// to the keyboard and back takes about 15 ms (analysis/docs/wireless.md).</summary>
    public static int Most(RadioFormat format) => format == RadioFormat.Full ? 30 : 40;

    /// <summary>Take the lights back after an effect was chosen on the keyboard.</summary>
    public void TakeControl() => take = true;

    TimeSpan Interval(int format) => TimeSpan.FromSeconds(1.0 / Math.Min(rate, Most((RadioFormat)format)));

    void Run()
    {
        using var timer = new PreciseTimer();
        var clock = Stopwatch.StartNew();
        TimeSpan next = default, checkAt = default, secondAt = default, sentAt = default, retryAt = default;
        var picture = new Rgb[Keys.All.Length];
        RadioColours? keyboard = null;
        int sent = 0, shown = NotWanted, starts = 0;

        while (!stop)
        {
            var now = clock.Elapsed;
            if (now >= secondAt)
            {
                (PerSecond, sent) = (sent, 0);
                secondAt = now + TimeSpan.FromSeconds(1);
            }
            var found = link();
            int wanted = format;
            State = found.Link != Link.Receiver || now < retryAt ? LinkState.Searching
                : !found.Awake ? LinkState.Asleep
                : !found.Ours ? LinkState.TooOld
                : wanted == NotWanted ? LinkState.Off
                : paused ? LinkState.Paused
                : State == LinkState.KeyboardEffect ? State : LinkState.Streaming;
            if (State is not (LinkState.Streaming or LinkState.KeyboardEffect))
            {
                Close(giveBack: State is LinkState.Off or LinkState.Paused);
                timer.Wait(Idle);
                continue;
            }
            try
            {
                if (keyboard is null)
                {
                    if (receiver() is not { } pipe)
                    {
                        retryAt = now + Retry;
                        continue;
                    }
                    keyboard = new(new ReceiverPipe(pipe));
                    take = true;
                }
                if (take || wanted != shown && State == LinkState.Streaming)
                {
                    (take, shown, starts, checkAt) = (false, wanted, Attempts, default);
                    State = LinkState.Streaming;
                }
                bool check = now >= checkAt;
                if (KeyboardSettings.IfIdle(() => Frame(check)))
                    next += State == LinkState.Streaming ? Interval(shown) : Idle;
                else
                    next = clock.Elapsed + TimeSpan.FromMilliseconds(5);
                if (next < clock.Elapsed)
                    next = clock.Elapsed;       // do not rush to catch up
                else
                    timer.Wait(next - clock.Elapsed);
            }
            catch (Exception e) when (e is KeyboardException or IOException or Win32Exception)
            {
                Close(giveBack: false);
                retryAt = clock.Elapsed + Retry;
            }
        }
        Close(giveBack: true);

        void Frame(bool check)
        {
            if (check)
            {
                // Our colours are gone if an effect was chosen with Fn, but also if others needed the keyboard for too long.
                bool late = clock.Elapsed - sentAt > RadioColours.GivesUp - Check / 2;
                if (starts == Attempts)
                    Begin();
                else if (keyboard.Status() is { } status)
                {
                    if (status.Live)
                        (State, starts) = (LinkState.Streaming, 0);
                    else if (starts > 0 || late && State == LinkState.Streaming)
                        Begin();
                    else
                        State = LinkState.KeyboardEffect;
                }
                checkAt = clock.Elapsed + (starts > 0 ? Check / 10 : Check);        // soon after a start, to see whether it arrived
            }
            if (State != LinkState.Streaming)
                return;
            latest(picture);
            keyboard.Show(picture, everything: check);
            sentAt = clock.Elapsed;
            sent++;
        }

        void Begin()
        {
            starts = (starts > 0 ? starts : Attempts) - 1;
            keyboard.Start((RadioFormat)shown);
        }

        void Close(bool giveBack)
        {
            if (keyboard is null)
                return;
            try
            {
                if (giveBack)
                    KeyboardSettings.Alone(() => { keyboard.Stop(); return 0; });
            }
            catch (Exception e) when (e is IOException or Win32Exception) { }      // unplugged; its own effect returns by itself
            keyboard.Dispose();
            keyboard = null;
        }
    }

    public void Dispose()
    {
        stop = true;
        thread.Join(2000);
    }
}
