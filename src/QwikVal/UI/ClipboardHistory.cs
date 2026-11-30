using System.Windows.Threading;
using QwikVal.Core;
using QwikVal.Native;

namespace QwikVal.UI;

/// <summary>Clipboard history: WM_CLIPBOARDUPDATE → 60 ms later (the owner may still be writing formats) → skip
/// qwikval's own copies, private copies (password managers) and everything that is not a single-line file path
/// (<see cref="ClipText.FilePath"/>) → <see cref="Store.AddAuto"/> +
/// <see cref="Store.TrimHistory"/> → <see cref="Recorded"/>.</summary>
internal sealed class ClipboardHistory
{
    private readonly Store store;
    private readonly IntPtr hwnd;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(60) };

    /// <summary>A value was recorded (the store changed and needs saving).</summary>
    public event Action? Recorded;

    public ClipboardHistory(Store store, IntPtr hwnd)
    {
        this.store = store;
        this.hwnd = hwnd;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Capture();
        };
        Win32.AddClipboardFormatListener(hwnd);
    }

    /// <summary>Called from the window's message hook for WM_CLIPBOARDUPDATE.</summary>
    public void OnClipboardUpdate()
    {
        if (!store.CaptureClipboard || ClipboardAccess.Seq() == ClipboardAccess.OwnSeq) return;
        timer.Stop();
        timer.Start();
    }

    private void Capture()
    {
        if (!store.CaptureClipboard || ClipboardAccess.IsPrivate(hwnd)) return;
        var v = ClipText.FilePath(ClipboardAccess.GetText()); // only file paths are recorded automatically
        if (v == null) return;
        store.AddAuto(v);
        store.TrimHistory();
        Recorded?.Invoke();
    }

    public void Stop()
    {
        timer.Stop();
        Win32.RemoveClipboardFormatListener(hwnd);
    }
}
