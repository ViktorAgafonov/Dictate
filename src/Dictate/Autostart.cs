using Microsoft.Win32;

namespace Dictate;

/// <summary>HKCU run-key autostart: launches the app hidden into the tray.</summary>
public static class Autostart
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Dictate";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        var value = key?.GetValue(ValueName) as string;
        return !string.IsNullOrEmpty(value);
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        if (key == null)
            return;
        if (enabled)
            key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --hidden");
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
