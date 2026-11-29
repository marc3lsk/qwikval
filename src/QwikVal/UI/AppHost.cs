using System.Windows;
using System.Windows.Input;
using QwikVal.Core;
using QwikVal.Native;

namespace QwikVal.UI;

/// <summary>Everything the main window does outside itself: clipboard, focus / foreground, paste into another app,
/// writing data.json, modal dialogs, and the system integration (global hotkeys, tray icon, clipboard history).
/// The app uses <see cref="DesktopHost"/>; UI tests pass a fake, so a test window runs in the background without
/// touching the user's clipboard, focus, tray or data.</summary>
internal interface IAppHost
{
    /// <summary>Register global hotkeys, add the tray icon and record the clipboard history.</summary>
    bool Integrate { get; }

    bool SetClipboard(string text);
    string? GetClipboard();

    /// <summary>Called before showing: remember the window that has the focus now.</summary>
    void RememberPrevious(IntPtr own);
    /// <summary>Give the focus back to that window (after hiding).</summary>
    void RestorePrevious();
    void MoveToCursorMonitor(IntPtr own);
    /// <summary>Activate the window, force it to the foreground and focus <paramref name="focus"/>.</summary>
    void BringToFront(Window window, IInputElement focus);
    /// <summary>Ctrl+V into whatever has the focus, a moment after qwikval hid itself.</summary>
    void SendPaste();

    void Save(Store store);
    bool? ShowDialog(Window dialog);
}

/// <summary>The real desktop.</summary>
internal sealed class DesktopHost : IAppHost
{
    public bool Integrate => true;
    public bool SetClipboard(string text) => ClipboardAccess.SetText(text);
    public string? GetClipboard() => ClipboardAccess.GetText();
    public void RememberPrevious(IntPtr own) => WindowFocus.RememberPrevious(own);
    public void RestorePrevious() => WindowFocus.RestorePrevious();
    public void MoveToCursorMonitor(IntPtr own) => WindowFocus.MoveToCursorMonitor(own);

    public void BringToFront(Window window, IInputElement focus)
    {
        window.Activate();
        WindowFocus.ForceForeground(new System.Windows.Interop.WindowInteropHelper(window).Handle);
        focus.Focus();
        Keyboard.Focus(focus);
    }

    public void SendPaste() => WindowFocus.SendPaste();
    public void Save(Store store) => store.Save();
    public bool? ShowDialog(Window dialog) => dialog.ShowDialog();
}
