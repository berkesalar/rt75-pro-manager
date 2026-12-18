using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace Rt75.Linux;

/// <summary>Start with the desktop, hidden in the tray, for this user only: a file in ~/.config/autostart, as the freedesktop.org standard says.</summary>
static class Autostart
{
    public const string Argument = "--tray";

    static string File => Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } config ? config
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "autostart", "rt75-pro-manager.desktop");

    /// <summary>
    /// The Exec line: the path in quotes, with the characters the standard reserves escaped. Inside an AppImage the program lives in a folder
    /// that exists only while it runs, so the AppImage file itself is started ($APPIMAGE).
    /// </summary>
    static string Command => $"\"{Quote(Program)}\" {Argument}";

    static string Program => Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image ? image : Environment.ProcessPath ?? "rt75-pro-manager";

    static string Quote(string path)
    {
        var s = new StringBuilder();
        foreach (char c in path)
        {
            if (c is '"' or '`' or '$' or '\\')
                s.Append('\\');
            s.Append(c);
        }
        return s.ToString().Replace("%", "%%");
    }

    public static bool Enabled
    {
        get
        {
            try { return System.IO.File.Exists(File) && System.IO.File.ReadLines(File).Contains($"Exec={Command}"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        set
        {
            if (!value)
            {
                System.IO.File.Delete(File);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, $"""
                [Desktop Entry]
                Type=Application
                Name={Rows.AppName}
                Comment=Lighting and settings of the YUNZII RT75 PRO
                Exec={Command}
                Icon=input-keyboard
                Terminal=false
                X-GNOME-Autostart-enabled=true

                """);
        }
    }
}

/// <summary>
/// Only one copy of the app runs: a second one asks the first to open its window, then ends. They talk through a socket in the user's
/// runtime folder, which only the user can reach.
/// </summary>
sealed class SingleInstance : IDisposable
{
    readonly Socket socket;
    readonly string path;

    SingleInstance(Socket socket, string path) => (this.socket, this.path) = (socket, path);

    static string Where => Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run ? run : Path.GetTempPath(),
        $"rt75-pro-manager-{Native.UserId()}.socket");

    /// <summary>Null if another copy runs already; it has been asked to show itself.</summary>
    public static SingleInstance? Claim()
    {
        string path = Where;
        try
        {
            using var other = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            other.Connect(new UnixDomainSocketEndPoint(path));
            other.Send("show\n"u8);
            return null;
        }
        catch (SocketException) { }             // nobody there
        try { System.IO.File.Delete(path); }    // left over from a copy that crashed
        catch (IOException) { }
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Bind(new UnixDomainSocketEndPoint(path));
            socket.Listen(4);
        }
        catch (SocketException)
        {
            socket.Dispose();
            return null;                        // another one started at the same moment
        }
        return new(socket, path);
    }

    /// <summary>Calls this, on a thread of its own, whenever another copy was started.</summary>
    public void Listen(Action reveal) => new Thread(() =>
    {
        var buffer = new byte[16];
        while (true)
            try
            {
                using var other = socket.Accept();
                other.ReceiveTimeout = 1000;
                if (other.Receive(buffer) > 0)
                    reveal();
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { return; }
    }) { IsBackground = true, Name = "Single instance" }.Start();

    public void Dispose()
    {
        socket.Dispose();
        try { System.IO.File.Delete(path); }
        catch (IOException) { }
    }
}

/// <summary>Keeps the computer from going to sleep while it is alive, through systemd-logind. Without systemd it does nothing.</summary>
sealed class StayAwake : IDisposable
{
    readonly Process? process;

    public StayAwake(string why)
    {
        try
        {
            process = Process.Start(new ProcessStartInfo("systemd-inhibit")
            {
                ArgumentList = { "--what=sleep:idle:handle-lid-switch", $"--who={Rows.AppName}", $"--why={why}", "--mode=block", "sleep", "infinity" },
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            });
        }
        catch (System.ComponentModel.Win32Exception) { }       // no systemd
    }

    public void Dispose()
    {
        try { process?.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        process?.Dispose();
    }
}

static class Notify
{
    /// <summary>A desktop notification, if notify-send is there.</summary>
    public static void Show(string title, string text)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("notify-send") { ArgumentList = { "-a", Rows.AppName, "-i", "input-keyboard", title, text }, UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Whether a program of this name runs, for example OpenRGB, which would fight over the lights.</summary>
    public static bool IsRunning(params string[] names)
    {
        foreach (string name in names)
        {
            var hits = Process.GetProcessesByName(name);
            foreach (var p in hits)
                p.Dispose();
            if (hits.Length > 0)
                return true;
        }
        return false;
    }
}
