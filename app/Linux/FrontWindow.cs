using System.Runtime.InteropServices;
using System.Text;
using Tmds.DBus.Protocol;

namespace Rt75.Linux;

/// <summary>
/// Which program has the window in front. Linux has no one way to ask: on X11 the window manager tells it, on KDE Plasma (also with Wayland)
/// a small KWin script tells the app over D-Bus. Other Wayland desktops do not tell any program, so there automatic switching cannot work.
/// </summary>
public sealed class FrontWindow : IDisposable
{
    readonly X11? x11;
    readonly KWin? kwin;
    readonly List<string> recent = [];

    /// <summary>Null if this desktop cannot tell.</summary>
    public string? Problem { get; }

    public FrontWindow()
    {
        string session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "";
        string desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
        if (session != "wayland" && Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 })
            x11 = X11.Open();
        else if (desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase))
            kwin = new KWin();
        else
            Problem = $"This desktop ({(desktop.Length > 0 ? desktop : "unknown")} with Wayland) does not tell programs which window is in front, so automatic switching cannot work here. It works with X11, and on KDE Plasma.";
        if (x11 is null && kwin is null && Problem is null)
            Problem = "The window manager does not tell which window is in front.";
    }

    /// <summary>File name of the program in front, such as firefox or game.exe; empty for this app; null if nobody says.</summary>
    public string? Program()
    {
        if ((x11?.ActivePid() ?? kwin?.ActivePid) is not { } id)
            return null;
        if (id == Environment.ProcessId)
            return "";
        string? name = NameOf(id);
        if (name is not null)
        {
            recent.Remove(name);
            recent.Insert(0, name);
            if (recent.Count > 12)
                recent.RemoveAt(recent.Count - 1);
        }
        return name;
    }

    /// <summary>Programs that were in front lately, newest first, without this app.</summary>
    public IReadOnlyList<string> Recent => recent;

    public string? Trouble => Problem ?? kwin?.Problem;

    /// <summary>
    /// The program's own name: the first word of its command line, without the folder. For Windows games under Wine or Proton that is
    /// the .exe itself, such as game.exe, as on Windows.
    /// </summary>
    static string? NameOf(int pid)
    {
        try
        {
            var line = File.ReadAllBytes($"/proc/{pid}/cmdline");
            int end = Array.IndexOf(line, (byte)0);
            string first = Encoding.UTF8.GetString(line, 0, end < 0 ? line.Length : end).Trim();
            if (first.Length == 0)
                first = File.ReadAllText($"/proc/{pid}/comm").Trim();
            string name = first[(first.LastIndexOfAny(['/', '\\']) + 1)..];
            return name.Length > 0 ? name : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Dispose()
    {
        x11?.Dispose();
        kwin?.Dispose();
    }

    /// <summary>_NET_ACTIVE_WINDOW and _NET_WM_PID, as every X11 window manager of the last 20 years sets them.</summary>
    sealed unsafe class X11 : IDisposable
    {
        readonly nint display;
        readonly nint root, active, pid;

        X11(nint display)
        {
            this.display = display;
            root = XDefaultRootWindow(display);
            active = XInternAtom(display, "_NET_ACTIVE_WINDOW", false);
            pid = XInternAtom(display, "_NET_WM_PID", false);
        }

        public static X11? Open()
        {
            try { return XOpenDisplay(0) is var d and not 0 ? new X11(d) : null; }
            catch (DllNotFoundException) { return null; }
        }

        long? Property(nint window, nint atom)
        {
            if (XGetWindowProperty(display, window, atom, 0, 1, false, 0, out _, out int format, out nuint count, out _, out nint data) != 0 || data == 0)
                return null;
            try { return format == 32 && count > 0 ? *(long*)data : null; }     // 32-bit items come as C longs
            finally { XFree(data); }
        }

        public int? ActivePid() => Property(root, active) is { } window and not 0 && Property((nint)window, pid) is { } id ? (int)id : null;

        public void Dispose() => XCloseDisplay(display);

        [DllImport("libX11.so.6")] static extern nint XOpenDisplay(nint name);
        [DllImport("libX11.so.6")] static extern int XCloseDisplay(nint display);
        [DllImport("libX11.so.6")] static extern nint XDefaultRootWindow(nint display);
        [DllImport("libX11.so.6")] static extern nint XInternAtom(nint display, [MarshalAs(UnmanagedType.LPStr)] string name, bool onlyIfExists);
        [DllImport("libX11.so.6")] static extern int XFree(nint data);
        [DllImport("libX11.so.6")]
        static extern int XGetWindowProperty(nint display, nint window, nint property, nint offset, nint length, bool delete, nint type,
            out nint actualType, out int format, out nuint count, out nuint bytesAfter, out nint data);
    }

    /// <summary>
    /// A KWin script that calls the app over D-Bus whenever another window comes to the front. KWin forgets the script when it ends, and the
    /// app unloads it when it quits.
    /// </summary>
    sealed class KWin : IDisposable, IMethodHandler
    {
        const string Plugin = "rt75-pro-manager-front", Me = "/rt75/front", Interface = "org.rt75.Front";
        readonly Connection bus = new(Address.Session!);
        readonly string script = System.IO.Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } run ? run : System.IO.Path.GetTempPath(), $"{Plugin}.js");
        volatile int active = -1;
        /// <summary>KWin's own address on the bus: only KWin is believed.</summary>
        volatile string? kwin;

        public string? Problem { get; private set; }
        public int? ActivePid => active >= 0 ? active : null;
        public string Path => Me;

        public KWin() => _ = Start();

        async Task Start()
        {
            try
            {
                await bus.ConnectAsync();
                kwin = await Owner();
                bus.AddMethodHandler(this);
                File.WriteAllText(script, $$"""
                    function tell(w) {
                        callDBus("{{bus.UniqueName}}", "{{Me}}", "{{Interface}}", "Active", w ? String(w.pid) : "-1");
                    }
                    if (workspace.windowActivated) {
                        workspace.windowActivated.connect(tell);
                        tell(workspace.activeWindow);
                    } else {
                        workspace.clientActivated.connect(tell);
                        tell(workspace.activeClient);
                    }
                    """);
                await Unload();
                int id = await LoadScript(script);
                // Plasma 6 names the script's object /Scripting/ScriptN, Plasma 5 /N. KWin does not answer "run".
                Run($"/Scripting/Script{id}");
                Run($"/{id}");
            }
            catch (Exception e)                 // whatever it was, only automatic switching is affected
            {
                Problem = $"KWin did not take the script that tells which window is in front. {e.Message}";
            }
        }

        Task<string> Owner()
        {
            using var writer = bus.GetMessageWriter();
            writer.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetNameOwner", "s", MessageFlags.None);
            writer.WriteString("org.kde.KWin");
            return bus.CallMethodAsync(writer.CreateMessage(), (Message m, object? _) => m.GetBodyReader().ReadString(), null);
        }

        Task<int> LoadScript(string file)
        {
            using var writer = bus.GetMessageWriter();
            writer.WriteMethodCallHeader("org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting", "loadScript", "ss", MessageFlags.None);
            writer.WriteString(file);
            writer.WriteString(Plugin);
            return bus.CallMethodAsync(writer.CreateMessage(), (Message m, object? _) => m.GetBodyReader().ReadInt32(), null);
        }

        void Run(string path)
        {
            using var writer = bus.GetMessageWriter();
            writer.WriteMethodCallHeader("org.kde.KWin", path, "org.kde.kwin.Script", "run", null, MessageFlags.NoReplyExpected);
            bus.TrySendMessage(writer.CreateMessage());
        }

        /// <summary>Forgets the script, if it is loaded. MessageWriter is a struct, so it is written to here and nowhere else.</summary>
        Task Unload()
        {
            using var writer = bus.GetMessageWriter();
            writer.WriteMethodCallHeader("org.kde.KWin", "/Scripting", "org.kde.kwin.Scripting", "unloadScript", "s", MessageFlags.None);
            writer.WriteString(Plugin);
            return bus.CallMethodAsync(writer.CreateMessage(), (Message m, object? _) => m.GetBodyReader().ReadBool(), null);
        }

        public bool RunMethodHandlerSynchronously(Message message) => true;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var request = context.Request;
            if (request.MemberAsString == "Active" && request.SignatureAsString == "s" && request.SenderAsString == kwin)
            {
                active = int.TryParse(request.GetBodyReader().ReadString(), out int pid) ? pid : -1;
                if (!context.NoReplyExpected)
                {
                    using var reply = context.CreateReplyWriter(null);
                    context.Reply(reply.CreateMessage());
                }
            }
            else
                context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", "Only Active is known here.");
            return ValueTask.CompletedTask;
        }

        public void Dispose()
        {
            try
            {
                File.Delete(script);
                Unload().Wait(500);
                bus.Dispose();
            }
            catch (Exception) { }               // KWin also forgets it by itself, at the latest when the session ends
        }
    }
}
