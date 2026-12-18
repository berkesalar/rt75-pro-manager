using System.Diagnostics;
using Avalonia.Threading;

namespace Rt75.Linux;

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
    /// <summary>Tells which program is in front.</summary>
    public FrontWindow Front { get; }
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

    public AutoSwitcher(LayerStack stack, LayerStore store, AppSettings settings, Func<IFeaturePipe?> open, FrontWindow front)
    {
        (this.stack, this.store, Settings, this.open, Front) = (stack, store, settings, open, front);
        timer.Tick += async (_, _) => await Tick();
        // Also while off, so that "Add program" can offer the programs that were in front lately.
        timer.Start();
    }

    /// <summary>The off switch also puts back the profile and the lighting from before.</summary>
    public void Turn(bool on)
    {
        Settings.SwitchAutomatically = on;
        Problem = null;
        retryAt = default;
        Save();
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
        string? program = Front.Program();
        if (Away)
            return;
        bool on = Settings.SwitchAutomatically;
        if (on)
        {
            if (program is null)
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
            return;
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
}
