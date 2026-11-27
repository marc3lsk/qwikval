using System.Runtime.InteropServices;
using static QwikVal.Native.Win32;

namespace QwikVal.Native;

/// <summary>Clipboard reading / writing with retries (another app may hold it open), sequence numbers to recognise
/// qwikval's own copies, and the privacy flags password managers set.</summary>
internal static class ClipboardAccess
{
    /// <summary>Sequence number of the content qwikval set itself (ignored by the history).</summary>
    public static uint OwnSeq { get; private set; }

    public static uint Seq() => GetClipboardSequenceNumber();

    public static bool SetText(string text)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                System.Windows.Clipboard.SetDataObject(text, true);
                OwnSeq = Seq();
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(40);
            }
        }
        return false;
    }

    public static string? GetText()
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null;
            }
            catch (COMException)
            {
                Thread.Sleep(40);
            }
        }
        return null;
    }

    /// <summary>Content marked as private by password managers / apps (the flags Windows' own clipboard history honours).</summary>
    public static bool IsPrivate(IntPtr hwnd)
    {
        uint ex = RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");
        if (ex != 0 && IsClipboardFormatAvailable(ex)) return true;
        foreach (var name in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
        {
            uint f = RegisterClipboardFormatW(name);
            if (f == 0 || !IsClipboardFormatAvailable(f)) continue;
            // DWORD 0 = do not keep. If the clipboard cannot be opened, be safe.
            if (!OpenClipboard(hwnd)) return true;
            bool zero = false;
            try
            {
                var h = GetClipboardData(f);
                var p = h == IntPtr.Zero ? IntPtr.Zero : GlobalLock(h);
                if (p != IntPtr.Zero)
                {
                    zero = Marshal.ReadInt32(p) == 0;
                    GlobalUnlock(h);
                }
            }
            finally
            {
                CloseClipboard();
            }
            if (zero) return true;
        }
        return false;
    }
}
