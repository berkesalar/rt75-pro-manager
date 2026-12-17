using System.ComponentModel;

namespace Rt75;

public enum Link { None, Cable, Receiver }

/// <param name="Battery">In percent, if known. Before the custom firmware version 5 the keyboard tells it by radio only.</param>
/// <param name="Awake">False if the keyboard does not answer through the receiver.</param>
/// <param name="Power">It gets power from a cable, whether or not it uses that cable for typing. Known with version 5 only.</param>
/// <param name="Charging">And the battery is not full yet.</param>
/// <param name="Ours">It has the custom firmware version 5 or later, which can do more by radio.</param>
public sealed record LinkInfo(Link Link, int? Battery = null, bool Awake = false, bool Power = false, bool Charging = false, bool Ours = false);

/// <summary>
/// Finds the keyboard, by cable or through the 2.4 GHz receiver, and follows its battery. Before the custom firmware version 5, every question by
/// radio keeps the keyboard from falling asleep, so there it mostly asks the receiver only.
/// </summary>
public sealed class LinkWatch(Func<IFeaturePipe?> cable, Func<IFeaturePipe?> receiver)
{
    static readonly TimeSpan AskAgain = TimeSpan.FromSeconds(20), AskByCable = TimeSpan.FromSeconds(10);
    Link last;
    bool asked, flag, awake;
    /// <summary>Whether the keyboard knows our question for its status; null until that was found out.</summary>
    bool? ours;
    KeyboardStatus? told;
    TimeSpan askedAt;
    volatile bool heard;

    public LinkInfo Now { get; private set; } = new(Link.None);

    /// <summary>The settings interface of the keyboard, or null if there is none. In any mode but wired the keyboard is not on the cable,
    /// so the cable comes first.</summary>
    public IFeaturePipe? Open() => cable() ?? (receiver() is { } found ? new ReceiverPipe(found) : null);

    /// <summary>A key was pressed by radio, so the keyboard is awake.</summary>
    public void Heard() => heard = true;

    /// <summary>The keyboard did not answer before, but a key was pressed since: a good time for Look.</summary>
    public bool WokeUp => heard && Now is { Link: Link.Receiver, Awake: false };

    /// <summary>Call this every few seconds, in the background. Changes nothing while something else talks to the keyboard.</summary>
    /// <param name="now">Any clock that does not go back.</param>
    public LinkInfo Look(TimeSpan now)
    {
        KeyboardSettings.IfFree(() =>
        {
            try { Now = Find(now); }
            catch (Exception e) when (e is Win32Exception or IOException)       // unplugged just now
            {
                Now = Seen(Link.None);
            }
        });
        return Now;
    }

    /// <summary>With another connection than before, nothing of what was known is certain any more.</summary>
    LinkInfo Seen(Link link)
    {
        if (link != last)
            (last, asked, ours, told) = (link, false, null, null);
        return new(link);
    }

    LinkInfo Find(TimeSpan now)
    {
        using (var wired = cable())
            if (wired is not null)
            {
                Seen(Link.Cable);
                if (!asked || ours != false && now - askedAt >= AskByCable)
                {
                    (asked, askedAt) = (true, now);
                    try
                    {
                        told = new KeyboardSettings(wired).ReadStatus();
                        ours = told is not null;
                    }
                    catch (KeyboardException) { (told, ours) = (null, null); }
                }
                return Info(Link.Cable, null, true);
            }
        using var found = receiver();
        if (found is null)
            return Seen(Link.None);
        Seen(Link.Receiver);
        using var pipe = new ReceiverPipe(found);
        var status = pipe.ReadStatus();
        // With version 5 a question does not keep the keyboard awake. With others, ask only when something changed, or while it does not
        // answer: then there is no sleep to disturb.
        if (!asked || status.Flag != flag || awake && ours == true || !awake && (heard || now - askedAt >= AskAgain))
        {
            heard = false;
            if ((ours == false && awake ? null : pipe.AskStatus()) is { } answer)
            {
                told = KeyboardStatus.Read(answer);
                (awake, ours) = (true, told is not null);
            }
            else
            {
                // Firmware that is not ours may not answer that one.
                awake = ours != true && pipe.Answers();
                if (awake)
                    (ours, told) = (false, null);
            }
            (asked, askedAt) = (true, now);
            status = pipe.ReadStatus();
            flag = status.Flag;
        }
        return Info(Link.Receiver, status.Battery, awake);
    }

    LinkInfo Info(Link link, int? battery, bool awake) =>
        new(link, told?.Battery ?? battery, awake, awake && told is { Power: true }, awake && told is { Charging: true }, ours == true);
}
