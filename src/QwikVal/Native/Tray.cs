using System.Runtime.InteropServices;
using static QwikVal.Native.Win32;

namespace QwikVal.Native;

/// <summary>Notification-area icon with a Win32 popup menu, driven by the main window's message hook
/// (<see cref="HandleMessage"/>). Re-adds itself when Explorer restarts (TaskbarCreated).</summary>
internal sealed class Tray : IDisposable
{
    public const int CallbackMessage = WM_APP + 1;
    private static readonly int TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    private readonly IntPtr hwnd;
    private IntPtr icon;
    private bool added;

    public event Action? LeftClick;
    /// <summary>Menu entries: (label, action); null label = separator.</summary>
    public List<(string? Label, Action? Run)> Menu { get; } = [];

    public Tray(IntPtr hwnd)
    {
        this.hwnd = hwnd;
        var small = new IntPtr[1];
        if (Environment.ProcessPath is { } exe && ExtractIconExW(exe, 0, null, small, 1) > 0) icon = small[0];
        Add();
    }

    private NOTIFYICONDATAW Data() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = hwnd,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = CallbackMessage,
        hIcon = icon,
        szTip = "qwikval",
        szInfo = "",
        szInfoTitle = "",
    };

    private void Add()
    {
        var d = Data();
        added = Shell_NotifyIconW(NIM_ADD, ref d);
    }

    /// <summary>Returns true when the message was the tray's.</summary>
    public bool HandleMessage(int msg, IntPtr lParam)
    {
        if (msg == TaskbarCreated)
        {
            Add();
            return true;
        }
        if (msg != CallbackMessage) return false;
        int mouse = (int)(lParam.ToInt64() & 0xFFFF);
        if (mouse == WM_LBUTTONUP) LeftClick?.Invoke();
        else if (mouse is WM_RBUTTONUP or WM_CONTEXTMENU) ShowMenu();
        return true;
    }

    private void ShowMenu()
    {
        var m = CreatePopupMenu();
        for (int i = 0; i < Menu.Count; i++)
        {
            if (Menu[i].Label is { } label) AppendMenuW(m, MF_STRING, (UIntPtr)(i + 1), label);
            else AppendMenuW(m, MF_SEPARATOR, UIntPtr.Zero, null);
        }
        GetCursorPos(out var pt);
        SetForegroundWindow(hwnd); // otherwise the menu does not close when clicking elsewhere
        int cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, 0, hwnd, IntPtr.Zero);
        PostMessageW(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(m);
        if (cmd > 0 && cmd <= Menu.Count) Menu[cmd - 1].Run?.Invoke();
    }

    public void Dispose()
    {
        if (added)
        {
            var d = Data();
            Shell_NotifyIconW(NIM_DELETE, ref d);
            added = false;
        }
        if (icon != IntPtr.Zero)
        {
            DestroyIcon(icon);
            icon = IntPtr.Zero;
        }
    }
}
