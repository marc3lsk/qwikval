using System.Diagnostics;
using Microsoft.Win32;
using static QwikVal.Native.Win32;

namespace QwikVal.Native;

/// <summary>Per-user install / uninstall, no admin rights (same idea as mavyex):
///   qwikval --install     copy to %LOCALAPPDATA%\Programs\qwikval, "Apps &amp; features" entry, Start menu shortcut,
///                         autostart kept / re-pointed to the installed exe
///   qwikval --uninstall   undo all of that (data in %APPDATA%\qwikval is kept)
/// A copy of the exe named *_setup.exe runs the install with prompts when double-clicked.
/// Not run on the developer's machine – test in a VM / throwaway account.</summary>
internal static class Installer
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\qwikval";

    public static string InstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "qwikval");

    private static string ShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs\qwikval.lnk");

    private static string Version => typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "?";

    public static bool IsSetupExe(string[] args) =>
        args.Length == 0 &&
        Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "").EndsWith("_setup", StringComparison.OrdinalIgnoreCase);

    private static ProcessStartInfo Hidden(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { CreateNoWindow = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static int Box(string title, string text, uint type) => MessageBoxW(IntPtr.Zero, text, title, type);

    /// <summary>Stops every other running qwikval.exe (it would lock the exe being replaced). The setup exe has another
    /// process name (qwikval_&lt;ver&gt;_x64_setup), so it is never matched.</summary>
    private static void StopRunning()
    {
        int me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("qwikval"))
        {
            if (p.Id == me) continue;
            try
            {
                p.Kill();
                p.WaitForExit(3000);
            }
            catch { }
        }
    }

    /// <summary>autostart: true/false sets it, null keeps the current choice (re-pointed to the installed exe).</summary>
    public static string Install(bool? autostart)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("cannot locate this exe");
        var dir = InstallDir;
        var dest = Path.Combine(dir, "qwikval.exe");
        Directory.CreateDirectory(dir);
        if (!string.Equals(Path.GetFullPath(exe), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
        {
            StopRunning();
            try
            {
                File.Copy(exe, dest, overwrite: true);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException(
                    $"Could not copy to {dest}: {e.Message}\n\nIs qwikval still running? Quit it from the tray icon and try again.");
            }
        }

        using (var u = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            u.SetValue("DisplayName", "qwikval");
            u.SetValue("DisplayVersion", Version);
            u.SetValue("Publisher", "qwikval");
            u.SetValue("InstallLocation", dir);
            u.SetValue("DisplayIcon", dest);
            u.SetValue("UninstallString", $"\"{dest}\" --uninstall");
            u.SetValue("NoModify", 1, RegistryValueKind.DWord);
            u.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        // Start menu shortcut (best effort)
        static string Q(string s) => s.Replace("'", "''");
        var script = $"$s=(New-Object -ComObject WScript.Shell).CreateShortcut('{Q(ShortcutPath)}');" +
                     $"$s.TargetPath='{Q(dest)}';$s.WorkingDirectory='{Q(dir)}';$s.Save()";
        try
        {
            Process.Start(Hidden("powershell", "-NoProfile", "-WindowStyle", "Hidden", "-Command", script))?.WaitForExit(15000);
        }
        catch { }

        // Autostart must point to the installed exe, not to the setup file / an old portable copy.
        bool on = autostart ?? Autostart.Enabled();
        Autostart.SetFor(on ? dest : null);
        return dest;
    }

    public static void Uninstall()
    {
        StopRunning();
        try { Autostart.SetFor(null); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        try { File.Delete(ShortcutPath); } catch { }
        // We may be running from the install folder: delete it a moment after we exit.
        Process.Start(Hidden("cmd", "/c", $"ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"{InstallDir}\""));
    }

    /// <summary>qwikval --install / --uninstall: silent apart from the result box.</summary>
    public static void RunCli(bool uninstall)
    {
        try
        {
            if (uninstall)
            {
                Uninstall();
                Box("qwikval", "qwikval was uninstalled.\nYour values and settings in %APPDATA%\\qwikval were kept.", MB_OK | MB_ICONINFORMATION);
            }
            else
            {
                var dest = Install(null);
                Box("qwikval", $"Installed to {dest}", MB_OK | MB_ICONINFORMATION);
            }
        }
        catch (Exception e)
        {
            Box(uninstall ? "qwikval uninstall failed" : "qwikval install failed", e.Message, MB_OK | MB_ICONERROR);
        }
    }

    /// <summary>Double-clicked qwikval_&lt;ver&gt;_x64_setup.exe: ask, install, start.</summary>
    public static void RunSetupWizard()
    {
        var ask = $"Install qwikval {Version} for the current user?\n\n" +
                  $"• copies it to {InstallDir}\n" +
                  "• adds a Start menu shortcut and an \"Apps & features\" entry\n" +
                  "• a running qwikval is closed and restarted";
        if (Box("qwikval setup", ask, MB_YESNO | MB_ICONQUESTION) != IDYES) return;
        bool autostart = Box("qwikval setup",
            "Start qwikval automatically when you sign in to Windows?\n\n(It waits in the tray; press Win+Alt+V to open it.)",
            MB_YESNO | MB_ICONQUESTION) == IDYES;
        try
        {
            var dest = Install(autostart);
            Process.Start(new ProcessStartInfo(dest) { UseShellExecute = true });
            Box("qwikval setup",
                "Installation finished – qwikval is running in the tray.\n\nWin+Alt+V  show / hide\nWin+Alt+C  save the clipboard text",
                MB_OK | MB_ICONINFORMATION);
        }
        catch (Exception e)
        {
            Box("qwikval setup failed", e.Message, MB_OK | MB_ICONERROR);
        }
    }
}
