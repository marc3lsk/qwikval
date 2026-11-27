using static QwikVal.Native.Win32;

namespace QwikVal.Native;

/// <summary>Foreground handling: remember the window that was active before qwikval showed up, give the focus back,
/// send Ctrl+V to it, move the window to the monitor under the mouse.</summary>
internal static class WindowFocus
{
    private static IntPtr prev;

    public static void RememberPrevious(IntPtr own)
    {
        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != own) prev = fg;
    }

    public static void RestorePrevious()
    {
        if (prev != IntPtr.Zero && IsWindow(prev)) SetForegroundWindow(prev);
    }

    /// <summary>SetForegroundWindow with the AttachThreadInput fallback for the foreground lock.</summary>
    public static void ForceForeground(IntPtr h)
    {
        if (SetForegroundWindow(h) && GetForegroundWindow() == h) return;
        var fg = GetForegroundWindow();
        uint fgThread = GetWindowThreadProcessId(fg, IntPtr.Zero), me = GetCurrentThreadId();
        if (fgThread == 0 || fgThread == me) return;
        AttachThreadInput(me, fgThread, true);
        BringWindowToTop(h);
        SetForegroundWindow(h);
        AttachThreadInput(me, fgThread, false);
    }

    /// <summary>Keeps the size; centers the window on the monitor with the mouse cursor if it is on another one.</summary>
    public static void MoveToCursorMonitor(IntPtr h)
    {
        if (!GetCursorPos(out var pt)) return;
        var target = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        if (target == MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST)) return;
        var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(target, ref mi) || !GetWindowRect(h, out var wr)) return;
        int w = wr.Right - wr.Left, hh = wr.Bottom - wr.Top;
        var work = mi.rcWork;
        int x = work.Left + Math.Max(0, (work.Right - work.Left) - w) / 2;
        int y = work.Top + Math.Max(0, (work.Bottom - work.Top) - hh) / 3;
        SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>Ctrl+V to whatever has the focus, a moment after qwikval hid itself.</summary>
    public static async void SendPaste()
    {
        await Task.Delay(120);
        INPUT Key(ushort vk, bool up) => new()
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? KEYEVENTF_KEYUP : 0 } },
        };
        var inputs = new[] { Key(0x11, false), Key(0x56, false), Key(0x56, true), Key(0x11, true) };
        SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
    }
}
