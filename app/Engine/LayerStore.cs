namespace Rt75;

/// <summary>The current layers (layers.json), the saved presets (presets/name.json), the app's settings (settings.json) and settings of the
/// keyboard (profiles/name.json), all in one folder.</summary>
public sealed class LayerStore(string folder)
{
    string Current => Path.Combine(folder, "layers.json");
    string Presets => Path.Combine(folder, "presets");
    string Settings => Path.Combine(folder, "settings.json");
    /// <summary>Where the keyboard's profiles are kept on this PC.</summary>
    public string Profiles => Path.Combine(folder, "profiles");

    /// <summary>Null if nothing was saved yet. Throws InvalidDataException if the file is damaged, after putting a copy aside.</summary>
    public List<Layer>? Load() => Load(Current, PresetFile.Read);

    /// <summary>Copies what another folder has, if this one has no layers yet. Leaves the other folder as it is.</summary>
    /// <returns>Whether there was something to copy.</returns>
    public bool TakeOver(string other)
    {
        var from = new LayerStore(other);
        if (File.Exists(Current) || !File.Exists(from.Current))
            return false;
        void Copy(string source, string target)
        {
            if (!File.Exists(target))
                File.Copy(source, target);
        }
        if (Directory.Exists(from.Presets))
        {
            Directory.CreateDirectory(Presets);
            foreach (string preset in Directory.GetFiles(from.Presets, "*.json"))
                Copy(preset, Path.Combine(Presets, Path.GetFileName(preset)));
        }
        if (Directory.Exists(from.Profiles))
        {
            Directory.CreateDirectory(Profiles);
            foreach (string profile in Directory.GetFiles(from.Profiles, "*.json"))
                Copy(profile, Path.Combine(Profiles, Path.GetFileName(profile)));
        }
        if (File.Exists(from.Settings))
            Copy(from.Settings, Settings);
        Copy(from.Current, Current);            // last: with this file in place it is done
        return true;
    }

    T? Load<T>(string path, Func<string, T> read) where T : class
    {
        if (!File.Exists(path))
            return null;
        try { return read(File.ReadAllText(path)); }
        catch (InvalidDataException e)
        {
            string kept = $"{Path.GetFileNameWithoutExtension(path)}-unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            File.Copy(path, Path.Combine(folder, kept), true);
            throw new InvalidDataException($"{e.Message} It is kept as {kept}.", e);
        }
    }

    /// <summary>The app's own settings. Throws like Load.</summary>
    public AppSettings LoadSettings() => Load(Settings, AppSettings.Read) ?? new();

    public void SaveSettings(AppSettings settings) => Write(Settings, settings.Write());

    public void Save(IEnumerable<Layer> layers) => Write(Current, PresetFile.Write(layers));

    public IReadOnlyList<string> PresetNames => Names(Presets);

    static IReadOnlyList<string> Names(string folder) => !Directory.Exists(folder) ? [] :
        [.. Directory.GetFiles(folder, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>What Windows forbids in file names. Linux would take most of it, but then the files could not go to Windows.</summary>
    static readonly char[] Forbidden = [.. "\\/:*?\"<>|", .. Enumerable.Range(0, 32).Select(c => (char)c)];

    /// <summary>Why a name cannot be used, or null if it can.</summary>
    public static string? NameProblem(string name) =>
        name.Trim().Length == 0 ? "Type a name first."
        : name.Trim().Length > 60 ? "That name is too long."
        : name.IndexOfAny(Forbidden) >= 0 ? "A name cannot contain \\ / : * ? \" < > |"
        : name.Trim().EndsWith('.') ? "A name cannot end with a dot."
        : null;

    public bool PresetExists(string name) => File.Exists(PresetPath(name));

    public List<Layer> LoadPreset(string name) => PresetFile.Read(File.ReadAllText(PresetPath(name)));

    public void SavePreset(string name, IEnumerable<Layer> layers)
    {
        Directory.CreateDirectory(Presets);
        Write(PresetPath(name), PresetFile.Write(layers));
    }

    public void DeletePreset(string name) => File.Delete(PresetPath(name));

    /// <summary>Whether these exact layers are already stored in some preset.</summary>
    public bool IsSaved(IEnumerable<Layer> layers)
    {
        string text = PresetFile.Write(layers);
        return PresetNames.Any(n => File.ReadAllText(PresetPath(n)) == text);
    }

    string PresetPath(string name) => PathOf(Presets, name);

    static string PathOf(string folder, string name)
    {
        if (NameProblem(name) is { } problem)
            throw new ArgumentException(problem);
        string file = name.Trim() + ".json";
        // Names count regardless of case, as on Windows, also where the file system tells them apart (Linux).
        return (Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json").FirstOrDefault(f => string.Equals(Path.GetFileName(f), file, StringComparison.OrdinalIgnoreCase)) : null)
            ?? Path.Combine(folder, file);
    }

    // ---- Settings of the keyboard ----

    public IReadOnlyList<string> BackupNames => Names(Profiles);

    public bool BackupExists(string name) => File.Exists(PathOf(Profiles, name));

    /// <summary>Throws InvalidDataException if the file is damaged.</summary>
    public KeyboardBackup LoadBackup(string name) => KeyboardBackup.Read(File.ReadAllText(PathOf(Profiles, name)));

    public void SaveBackup(string name, KeyboardBackup backup)
    {
        Directory.CreateDirectory(Profiles);
        Write(PathOf(Profiles, name), backup.Write());
    }

    public void DeleteBackup(string name) => File.Delete(PathOf(Profiles, name));

    /// <summary>Notes what happens to the keyboard's firmware, in firmware-log.txt. Never fails, as that must not disturb the work itself.</summary>
    public void Log(string text)
    {
        try { File.AppendAllText(Path.Combine(folder, "firmware-log.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void Write(string path, string text)
    {
        File.WriteAllText(path + ".new", text);     // never leaves half a file behind
        File.Move(path + ".new", path, true);
    }
}
