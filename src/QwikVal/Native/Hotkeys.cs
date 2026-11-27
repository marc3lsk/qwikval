using QwikVal.Core;
using static QwikVal.Native.Win32;

namespace QwikVal.Native;

/// <summary>The two global hotkeys (show / save), registered on the main window's handle. WM_HOTKEY arrives in the
/// main window's message hook even while the window is hidden.</summary>
internal sealed class Hotkeys(IntPtr hwnd)
{
    public const int ShowId = 1, SaveId = 2;

    /// <summary>Error per hotkey (index 0 = show, 1 = save), null = registered or disabled.</summary>
    public string?[] Errors { get; } = new string?[2];
    public bool[] Active { get; } = new bool[2];

    public void Register(string show, string save)
    {
        string[] specs = [show, save];
        for (int i = 0; i < 2; i++)
        {
            int id = i + 1;
            UnregisterHotKey(hwnd, id);
            Active[i] = false;
            Errors[i] = null;
            if (string.IsNullOrWhiteSpace(specs[i])) continue; // disabled
            try
            {
                var hk = Hotkey.Parse(specs[i]);
                if (RegisterHotKey(hwnd, id, hk.Modifiers | MOD_NOREPEAT, hk.Vk)) Active[i] = true;
                else Errors[i] = $"{specs[i]}: already used by another app";
            }
            catch (FormatException e)
            {
                Errors[i] = e.Message;
            }
        }
    }

    public void UnregisterAll()
    {
        UnregisterHotKey(hwnd, ShowId);
        UnregisterHotKey(hwnd, SaveId);
    }
}
