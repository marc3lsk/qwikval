using Microsoft.Win32;

namespace QwikVal.Native;

/// <summary>"Start with Windows": HKCU\...\Run\qwikval = "exe" --background.</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "qwikval";

    public static bool Enabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(Name) is string;
    }

    /// <summary>For the running exe (Settings checkbox).</summary>
    public static void Set(bool on) => SetFor(on ? Environment.ProcessPath : null);

    /// <summary>exe = start that exe hidden at sign-in; null = remove the entry.</summary>
    public static void SetFor(string? exe)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (exe != null) k.SetValue(Name, $"\"{exe}\" --background");
        else k.DeleteValue(Name, false);
    }
}
