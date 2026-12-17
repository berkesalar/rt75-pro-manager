using Microsoft.Win32;

namespace Rt75.App;

/// <summary>Start with Windows, hidden in the tray, for this user only.</summary>
static class Autostart
{
    public const string Argument = "--tray";
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = Rows.AppName;
    static readonly string[] OldNames = ["RT75 Pro Studio", "RT75 Lighting"];
    static string Command => $"\"{Environment.ProcessPath}\" {Argument}";

    /// <summary>If the app was started with Windows under an old name, it now is under the new one, from here.</summary>
    public static void TakeOver()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Run))
            if (!OldNames.Any(name => key?.GetValue(name) is not null))
                return;
        Enabled = true;
        using var run = Registry.CurrentUser.CreateSubKey(Run);
        foreach (string name in OldNames)
            run.DeleteValue(name, false);
    }

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Run);
            return key?.GetValue(Name) as string == Command;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Run);
            if (value)
                key.SetValue(Name, Command);
            else
                key.DeleteValue(Name, false);
        }
    }
}
