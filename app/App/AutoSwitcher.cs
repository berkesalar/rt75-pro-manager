using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Rt75.App;

/// <summary>Changes the keyboard's profile and the lighting to fit the program in front, while that is switched on.</summary>
public sealed class AutoSwitcher
{
    static readonly TimeSpan Retry = TimeSpan.FromSeconds(30);
    readonly LayerStack stack;
    readonly LayerStore store;
    readonly Func<IFeaturePipe?> open;
    readonly AutoSwitch logic = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Stopwatch clock = Stopwatch.StartNew();
    string? shownPreset;
    int? usedProfile;
    TimeSpan retryAt;
    bool busy;

    public AppSettings Settings { get; }
    /// <summary>Leaves everything as it is for now, because the keyboard's firmware is being changed.</summary>
    public bool Away { get; set; }
    /// <summary>File name of the program in front, empty for this app, null if Windows does not say. Tests replace it.</summary>
    public Func<string?> Front { get; set; } = FrontProgram;
    /// <summary>What the last problem was, if any.</summary>
    public string? Problem { get; private set; }
    /// <summary>The preset that is shown instead of the user's own layers.</summary>
    public string? Preset => shownPreset;
    /// <summary>The profile that is used for the program in front, if its rule has one.</summary>
    public int? Profile => usedProfile;
    public IReadOnlyList<string> PresetNames => store.PresetNames;
    /// <summary>The keyboard uses another profile now.</summary>
    public event Action? ProfileChanged;
    /// <summary>Something to show changed.</summary>
    public event Action? Updated;

    public AutoSwitcher(LayerStack stack, LayerStore store, AppSettings settings, Func<IFeaturePipe?> open)
    {
        (this.stack, this.store, Settings, this.open) = (stack, store, settings, open);
        timer.Tick += async (_, _) => await Tick();
        if (settings.SwitchAutomatically || settings.ReturnTo is not null)
            timer.Start();
    }

    /// <summary>The off switch also puts back the profile and the lighting from before.</summary>
    public void Turn(bool on)
    {
        Settings.SwitchAutomatically = on;
        Problem = null;
        retryAt = default;
        Save();
        timer.Start();                          // when off, it stops itself once everything is back
        Updated?.Invoke();
    }

    /// <summary>The keyboard answers again: no need to wait any longer after a problem.</summary>
    public void TryAgain() => retryAt = default;

    /// <summary>Rules were changed.</summary>
    public void Save()
    {
        retryAt = default;
        try { store.SaveSettings(Settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Problem = $"The settings could not be saved. {e.Message}"; }
    }

    async Task Tick()
    {
        if (Away)
            return;
        bool on = Settings.SwitchAutomatically;
        if (on)
        {
            if (Front() is not { } program)
                return;
            logic.Tick(Settings.Rules, program, clock.Elapsed);
        }
        else
            logic.Stop();
        ShowPreset(logic.Preset);
        if (busy || on && !logic.Decided || clock.Elapsed < retryAt)
            return;
        int? wanted = logic.Profile, before = Settings.ReturnTo;
        if (wanted == usedProfile && (wanted is not null || before is null))
        {
            if (!on)
                timer.Stop();
            return;
        }
        busy = true;
        try
        {
            int? back = await KeyboardSettings.Use(open, k => AutoSwitch.Apply(k, wanted, before));
            (usedProfile, Settings.ReturnTo, Problem) = (wanted, back, null);
            Save();
            ProfileChanged?.Invoke();
        }
        catch (Exception e) when (Rows.Expected(e))
        {
            Problem = e.Message;
            retryAt = clock.Elapsed + Retry;
        }
        busy = false;
        Updated?.Invoke();
    }

    void ShowPreset(string? name)
    {
        if (name == shownPreset)
            return;
        List<Layer>? layers = null;
        if (name is not null)
            try
            {
                layers = store.LoadPreset(name);
                Problem = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                Problem = $"The preset \"{name}\" cannot be used. {e.Message}";
            }
        shownPreset = name;
        lock (stack.Sync)
            stack.Instead = layers;
        Updated?.Invoke();
    }

    // ---- Windows ----

    static string? FrontProgram()
    {
        nint window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out uint process) == 0)
            return null;
        return process == (uint)Environment.ProcessId ? "" : ProgramOf(process);
    }

    static string? ProgramOf(uint process)
    {
        nint handle = OpenProcess(0x1000 /* may only ask for its name and the like */, false, process);
        if (handle == 0)
            return null;
        try
        {
            var name = new char[1024];
            uint length = (uint)name.Length;
            return QueryFullProcessImageNameW(handle, 0, name, ref length) ? Path.GetFileName(new string(name, 0, (int)length)) : null;
        }
        finally { CloseHandle(handle); }
    }

    /// <summary>Programs that have a window right now, without this app.</summary>
    public static IReadOnlyList<(string Program, string Title)> Running()
    {
        var found = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
            using (process)
                try
                {
                    if (process.Id != Environment.ProcessId && process.MainWindowHandle != 0 && process.MainWindowTitle is { Length: > 0 } title && ProgramOf((uint)process.Id) is { } program)
                        found.TryAdd(program, title);
                }
                catch (InvalidOperationException) { }       // it just ended
        return [.. found.Select(p => (p.Key, p.Value))];
    }

    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("kernel32")] static extern nint OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint process, uint flags, [Out] char[] name, ref uint length);
}
