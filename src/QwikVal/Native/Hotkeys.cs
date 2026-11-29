using QwikVal.Core;
using static QwikVal.Native.Win32;

namespace QwikVal.Native;

/// <summary>State of one global hotkey: registered, or the reason it is not (null error = registered or disabled).</summary>
internal readonly record struct HotkeyState(bool Active, string? Error);

/// <summary>The two global hotkeys (show / save), registered on the main window's handle. WM_HOTKEY arrives in the
/// main window's message hook even while the window is hidden.</summary>
internal sealed class Hotkeys(IntPtr hwnd)
{
    public const int ShowId = 1, SaveId = 2;

    public HotkeyState Show { get; private set; }
    public HotkeyState Save { get; private set; }

    /// <summary>The first registration problem, for the status bar.</summary>
    public string? FirstError => Show.Error ?? Save.Error;

    public void Register(string show, string save)
    {
        Show = RegisterOne(ShowId, show);
        Save = RegisterOne(SaveId, save);
    }

    private HotkeyState RegisterOne(int id, string spec)
    {
        UnregisterHotKey(hwnd, id);
        if (string.IsNullOrWhiteSpace(spec)) return new(false, null); // disabled
        try
        {
            var hk = Hotkey.Parse(spec);
            return RegisterHotKey(hwnd, id, hk.Modifiers | MOD_NOREPEAT, hk.Vk)
                ? new(true, null)
                : new(false, $"{spec}: already used by another app");
        }
        catch (FormatException e)
        {
            return new(false, e.Message);
        }
    }

    public void UnregisterAll()
    {
        UnregisterHotKey(hwnd, ShowId);
        UnregisterHotKey(hwnd, SaveId);
    }
}
