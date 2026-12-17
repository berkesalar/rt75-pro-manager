using System.ComponentModel;

namespace Rt75;

/// <summary>One interface of a device that is plugged in.</summary>
/// <param name="Feature">Length of its feature reports with the report ID, or 0.</param>
public sealed record UsbPart(ushort Product, ushort Page, ushort Feature, string Path);

/// <summary>What the Flasher needs from Windows.</summary>
public interface IUsb
{
    /// <summary>Everything from YUNZII's manufacturer (3151) that is plugged in.</summary>
    IReadOnlyList<UsbPart> List();
    IFeaturePipe OpenFeatures(UsbPart part);
    IReportPipe OpenReports(UsbPart part);
    /// <summary>Never shorter than asked for: the keyboard needs the time.</summary>
    void Sleep(TimeSpan time);
    TimeSpan Now { get; }
}

/// <summary>What the Flasher tells the user and wants to know.</summary>
public interface IFlashScreen
{
    void Say(string text);
    /// <summary>How much of the firmware is sent, from 0 to 1.</summary>
    void Progress(double part);
    /// <summary>The keys change colour now; the user has to say whether they do.</summary>
    void Ask();
    /// <summary>True after "ok" on the keyboard itself, false if the user does not want this firmware, null as long as there is no answer.</summary>
    bool? Answer { get; }
}

public enum FirmwareKind { NotFound, UpdateMode, NotSupported, Official, Custom }

/// <param name="Version">Of the custom firmware, 5 or later; before that it does not tell.</param>
/// <param name="Model">What the keyboard calls itself, if it is not supported.</param>
public sealed record InstalledFirmware(FirmwareKind Kind, int? Version = null, string Model = "");

/// <summary>
/// Writes firmware into the keyboard, by cable: the same steps as firmware/flash/rt75_flash.py, and tested with the same scenarios. This is the only
/// part of the app that can send the commands that erase the keyboard's program, and it does not exist without the official firmware at
/// hand, the way back. Nothing else may talk to the keyboard meanwhile.
/// </summary>
public sealed class Flasher(IUsb usb, IFlashScreen screen, Firmware official)
{
    const ushort Normal = 0x5030, Update = 0x502A, Live = 0xFF60;
    const int Device = 2865, DeviceVersion = 0x0511, Report = 64, Attempts = 4;
    const byte Try = 0x7E, Status = 0, More = 1, Keep = 2;      // the custom firmware on trial
    static readonly byte[] Identify = Command(0x8F), Prepare = Command(0xC5, 0x3A), Enter = Command(0x7F, 0x55, 0xAA, 0x55, 0xAA),
        Ours = Command(KeyboardStatus.Command), Ping = [0xBA, 0xFF, .. new byte[Report - 2]];
    static readonly TimeSpan Second = TimeSpan.FromSeconds(1), Gap = TimeSpan.FromMilliseconds(100);
    /// <summary>After every packet. The keyboard needs about 3 ms to store one.</summary>
    static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(8);

    enum State { None, Normal, Update }

    readonly Firmware official = official.IsOfficial ? official : throw new ArgumentException("The official firmware is needed as the way back.", nameof(official));

    /// <summary>YUNZII's commands: the first eight bytes add up to FF.</summary>
    static byte[] Command(params ReadOnlySpan<byte> head)
    {
        var p = new byte[Report];
        head.CopyTo(p);
        p[7] = (byte)(0xFF - p[..7].Sum(b => b));
        return p;
    }

    static bool Dropped(Exception e) => e is Win32Exception or IOException or UnauthorizedAccessException;

    // ---- Finding it ----

    static UsbPart? Only(IReadOnlyList<UsbPart> hits) => hits.Count > 1
        ? throw new KeyboardException("More than one RT75 PRO is connected. Unplug the other one.") : hits.FirstOrDefault();

    UsbPart? Find(ushort product) => Only([.. usb.List().Where(p => p.Product == product && p.Page >= 0xFF00 && p.Feature == Report + 1)]);

    UsbPart? FindLive() => Only([.. usb.List().Where(p => p.Product == Normal && p.Page == Live)]);

    State Now => Find(Update) is not null ? State.Update : Find(Normal) is not null ? State.Normal : State.None;

    State WaitFor(int seconds, params State[] wanted)
    {
        var end = usb.Now + seconds * Second;
        while (usb.Now < end)
        {
            var now = Now;
            if (wanted.Contains(now))
            {
                usb.Sleep(Second);              // lets Windows finish setting it up
                if (Now == now)
                    return now;
            }
            usb.Sleep(Second / 4);
        }
        return State.None;
    }

    /// <summary>A command to the keyboard in normal mode.</summary>
    byte[] AskNormal(byte[] question)
    {
        if (question != Identify && question != Ours)
            throw new InvalidOperationException("Refusing to send an unknown command.");
        using var pipe = usb.OpenFeatures(Find(Normal) ?? throw new IOException("The keyboard is gone."));
        pipe.Set(question);
        usb.Sleep(Gap);
        return pipe.Get();
    }

    (int Device, int Version) Who()
    {
        for (int i = 0; i < 5; i++)
            if (AskNormal(Identify) is { } r && r[0] == Identify[0])
                return (BitConverter.ToInt32(r, 1), BitConverter.ToUInt16(r, 7));
        throw new KeyboardException("The keyboard does not say what it is.");
    }

    /// <summary>What is plugged in. Only asks harmless questions.</summary>
    public InstalledFirmware Look()
    {
        switch (Now)
        {
            case State.None: return new(FirmwareKind.NotFound);
            case State.Update: return new(FirmwareKind.UpdateMode);
        }
        var who = Who();
        if (who != (Device, DeviceVersion))
            return new(FirmwareKind.NotSupported, Model: $"device {who.Device}, firmware {who.Version:X4}");
        if (FindLive() is null)
            return new(FirmwareKind.Official);
        return new(FirmwareKind.Custom, KeyboardStatus.Read(AskNormal(Ours)) is { } status ? status.RadioRate ? 6 : 5 : null);
    }

    // ---- Normal mode to update mode ----

    internal void EnterUpdate()
    {
        screen.Say("Switching the keyboard to update mode. Its keys stop working now.");
        try
        {
            using var pipe = usb.OpenFeatures(Find(Normal) ?? throw new IOException("The keyboard is gone."));
            foreach (var p in new[] { Prepare, Enter })
            {
                pipe.Set(p);
                usb.Sleep(Gap);
            }
        }
        catch (Exception e) when (Dropped(e)) { }       // it may vanish while Windows still waits for it to take the command
        if (WaitFor(30, State.Update) != State.Update)
            throw new KeyboardException("The keyboard did not switch to update mode. If it still types, nothing has changed. If not, unplug it, switch it off for "
                + "10 seconds, plug it in and write the official firmware.");
    }

    // ---- Writing, in update mode ----

    /// <returns>What went wrong, or null.</returns>
    string? TransferOnce(Firmware firmware)
    {
        using var pipe = usb.OpenFeatures(Find(Update) ?? throw new IOException("The keyboard is gone."));
        pipe.Set(Ping);
        usb.Sleep(Gap / 2);
        if (!pipe.Get().AsSpan().StartsWith((ReadOnlySpan<byte>)[0xAB, 0xFF]))
            return "the keyboard is still busy with an earlier transfer";
        pipe.Set(firmware.Begin);
        usb.Sleep(Gap / 2);
        if (!pipe.Get().AsSpan().StartsWith((ReadOnlySpan<byte>)[0xAB, 0xC0, .. firmware.Begin.AsSpan(2, 2)]))
            return "the transfer was not accepted";
        int sent = 0;
        foreach (var chunk in firmware.Chunks)
        {
            pipe.Set(chunk);
            usb.Sleep(Pace);
            if (++sent % 20 == 0 || sent == firmware.Chunks.Count)
                screen.Progress(sent / (double)firmware.Chunks.Count);
        }
        usb.Sleep(Gap);
        return Finish(pipe, firmware);
    }

    string? Finish(IFeaturePipe pipe, Firmware firmware)
    {
        pipe.Set(firmware.End);
        usb.Sleep(Gap);
        var r = pipe.Get();
        return r[0] != 0xAB || r[1] != 0xC2 ? "the keyboard did not receive everything"
            : r[4] != 0x55 || (r[5] | r[6] << 8 | r[7] << 16) != firmware.Sum ? "the keyboard reports a wrong sum or could not store something" : null;
    }

    /// <summary>After a failed attempt: gets the keyboard to start update mode again, which also erases the partial program.</summary>
    /// <returns>True if only an answer was lost and the keyboard has accepted the firmware after all.</returns>
    bool AcceptedAfterAll(Firmware firmware)
    {
        usb.Sleep(10 * Second);                 // it gives up by itself after about 4 s without anything
        try
        {
            if (Find(Update) is { } part)
            {
                using var pipe = usb.OpenFeatures(part);
                if (Finish(pipe, firmware) is null)     // refused after an incomplete transfer, and starts update mode again
                    return true;
            }
        }
        catch (Exception e) when (Dropped(e)) { }
        // It only ever leaves update mode by itself after accepting a complete firmware.
        return WaitFor(30, State.Update, State.Normal) == State.Normal;
    }

    /// <summary>Writes a firmware, starting in update mode. Returns once the keyboard has accepted all of it.</summary>
    internal void Write(Firmware firmware)
    {
        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            if (WaitFor(30, State.Update) != State.Update)
                throw new KeyboardException("The keyboard is not in update mode any more. Unplug it, plug it in and write the official firmware.");
            screen.Say($"Writing {firmware.Name}. Do not unplug the keyboard.");
            string? error;
            try { error = TransferOnce(firmware); }
            catch (Exception e) when (Dropped(e)) { error = $"the connection dropped ({e.Message})"; }
            if (error is null)
            {
                screen.Say("All data received and verified by the keyboard.");
                return;
            }
            screen.Say($"Attempt {attempt}: {error}. Checking what the keyboard has stored.");
            if (AcceptedAfterAll(firmware))
            {
                screen.Say("The keyboard had received and verified everything after all.");
                return;
            }
            screen.Say("The firmware is incomplete. The keyboard is still in update mode, so it is sent again.");
        }
        throw new KeyboardException("Writing failed four times. The keyboard is still in update mode and can be tried again: use another USB port or cable, then write the official firmware.");
    }

    // ---- The custom firmware on trial ----

    static byte[] AskLive(IReportPipe pipe, params ReadOnlySpan<byte> question)
    {
        var report = new byte[32];
        question.CopyTo(report);
        bool allowed = report[0] switch
        {
            Try => question is [Try, (byte)'T', (byte)'R', (byte)'Y', <= Keep],
            1 => question.Length == 1,
            0xFE => question is [0xFE, 0],
            7 => question is [7, 0x41, 1, 0] or [7, 0x42, < 81, 0, 9, ..],
            8 => question is [8, 0x43],
            _ => false
        };
        if (!allowed)
            throw new InvalidOperationException("Refusing to send an unknown command.");
        for (int i = 0; i < 3; i++)
        {
            pipe.Write(report);
            for (int n = 0; n < 8 && pipe.Read(1000) is { } r; n++)
                if (report[0] == 0xFE || r[0] == report[0] && (report[0] != Try || r[4] == report[4]))
                    return r;
        }
        throw new KeyboardException("The live colour interface does not answer.");
    }

    static byte Trial(IReportPipe pipe, byte what) => AskLive(pipe, [Try, .. "TRY"u8, what])[5];

    static void Paint(IReportPipe pipe, byte hue)
    {
        for (byte first = 0; first < Keys.All.Length; first += 9)
            AskLive(pipe, [7, 0x42, first, 0, 9, .. Enumerable.Repeat<byte[]>([hue, 255, 255], 9).SelectMany(c => c)]);
    }

    /// <summary>While the new firmware is on trial. True only if everything works and the user says so.</summary>
    bool Works()
    {
        bool No(string why)
        {
            screen.Say(why);
            return false;
        }
        if (WaitFor(60, State.Normal, State.Update) != State.Normal)
            return No("The new firmware did not start properly.");
        var part = FindLive();
        for (int i = 0; i < 40 && part is null; i++)
        {
            usb.Sleep(Second / 4);
            part = FindLive();
        }
        if (part is null)
            return No("The live colour interface did not appear.");
        try
        {
            using var pipe = usb.OpenReports(part);
            if (Trial(pipe, More) != 1)
                return No("The new firmware is not on trial.");
            if (Who() != (Device, DeviceVersion))
                return No("The keyboard identifies itself wrongly.");
            if (AskLive(pipe, 1) is not [_, _, 9, 0, ..] || AskLive(pipe, 0xFE, 0)[12] != 1 || AskLive(pipe, 8, 0x43)[2] != Keys.All.Length)
                return No("The live colour interface gives wrong answers.");
            Trial(pipe, More);
            AskLive(pipe, 7, 0x41, 1, 0);
            screen.Say("The USB checks passed. Waiting for your answer.");
            // Again and again, as nobody looks at the keys all the time. Every round also keeps the trial going.
            var end = usb.Now + 126 * Second;
            for (int round = 0; usb.Now < end; round++)
            {
                Paint(pipe, (byte)(round % 3 * 171 / 2));
                if (round == 0)
                    screen.Ask();
                for (int i = 0; i < 8; i++)
                {
                    usb.Sleep(Second / 4);
                    if (screen.Answer is not { } answer)
                        continue;
                    return answer ? Confirm(pipe) || No("The keyboard could not store the confirmation.") : No("You chose not to keep this firmware.");
                }
                Trial(pipe, More);
            }
            return No("There was no answer for 2 minutes.");
        }
        catch (Exception e) { return No($"The test failed: {e.Message}"); }     // whatever it was, the way back is the same
    }

    bool Confirm(IReportPipe pipe)
    {
        for (int i = 0; i < 20; i++)
        {
            if (Trial(pipe, Keep) == 2)
                return true;
            usb.Sleep(Second / 4);
        }
        return false;
    }

    /// <summary>The keyboard restarts about a second after confirming, at the latest after 26.</summary>
    bool ConfirmedAfterRestart()
    {
        screen.Say("Confirmed. The keyboard restarts once more.");
        usb.Sleep(4 * Second);
        for (int i = 0; i < 60; i++)
        {
            try
            {
                if (Now == State.Update)
                    return false;
                if (FindLive() is { } part)
                {
                    using var pipe = usb.OpenReports(part);
                    if (Trial(pipe, Status) == 2)
                        return true;
                }
            }
            catch (Exception e) when (Dropped(e) || e is KeyboardException) { }
            usb.Sleep(Second);
        }
        return false;
    }

    // ---- Whole jobs ----

    /// <summary>The keyboard's state. Refuses everything that is not a known RT75 PRO.</summary>
    internal bool IsInUpdateMode()
    {
        switch (Now)
        {
            case State.None:
                throw new KeyboardException("No RT75 PRO found. Plug it in with the USB cable and set it to wired mode.");
            case State.Normal:
                var who = Who();
                if (who != (Device, DeviceVersion))
                    throw new KeyboardException($"This is device {who.Device}, firmware {who.Version:X4}, not the supported RT75 PRO ({Device}, {DeviceVersion:X4}). Nothing was changed.");
                return false;
        }
        screen.Say("The keyboard is in update mode.");
        usb.Sleep(10 * Second);                 // an interrupted transfer times out and starts again first
        if (WaitFor(30, State.Update) != State.Update)
            throw new KeyboardException("The keyboard left update mode. Start this again.");
        return true;
    }

    /// <summary>Writes YUNZII's firmware.</summary>
    public void Restore()
    {
        if (!IsInUpdateMode())
            EnterUpdate();
        Write(official);
        if (WaitFor(60, State.Normal) != State.Normal)
            throw new KeyboardException("The official firmware was written, but the keyboard has not come back yet. Unplug it, switch it off for 10 seconds and plug it in again.");
        if (Who() != (Device, DeviceVersion))
            throw new KeyboardException("The keyboard came back but identifies itself wrongly.");
        screen.Say("Done. The official firmware is running.");
    }

    /// <summary>Writes the custom firmware, tests it, and puts the official one back if anything is wrong with it.</summary>
    /// <returns>Whether the custom firmware runs now.</returns>
    public bool Install(Firmware ours)
    {
        if (!IsInUpdateMode())
            EnterUpdate();
        Write(ours);
        if (Works() && ConfirmedAfterRestart())
        {
            screen.Say("Done. The new firmware is running and confirmed.");
            return true;
        }
        screen.Say("Putting the official firmware back.");
        if (WaitFor(45, State.Normal, State.Update) == State.Normal)
            try { EnterUpdate(); }
            catch (Exception e) when (Dropped(e) || e is KeyboardException) { screen.Say("Waiting for the keyboard to restart by itself."); }
        if (WaitFor(45, State.Update) != State.Update)
            throw new KeyboardException("The keyboard did not return to update mode by itself. Unplug it, switch it off for 10 seconds, plug it in and write the official firmware.");
        Restore();
        return false;
    }
}
