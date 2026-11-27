//! Win32 glue: show / hide the main window from hotkey and tray handlers, give focus back
//! to the previous window, send Ctrl+V, single instance, autostart.
//!
//! Why raw Win32 for show/hide: eframe does not run `update` for a hidden window on Windows
//! (no redraw events), so the hotkey handler must make the window visible itself.

use std::sync::atomic::{AtomicIsize, Ordering};
use windows::Win32::{
    Foundation::{HWND, POINT, RECT},
    Graphics::Gdi::{
        GetMonitorInfoW, MONITOR_DEFAULTTONEAREST, MONITORINFO, MonitorFromPoint, MonitorFromWindow,
    },
    System::Threading::{AttachThreadInput, GetCurrentThreadId},
    UI::{
        Input::KeyboardAndMouse::{
            INPUT, INPUT_0, INPUT_KEYBOARD, KEYBD_EVENT_FLAGS, KEYBDINPUT, KEYEVENTF_KEYUP,
            SendInput, VIRTUAL_KEY, VK_CONTROL, VK_V,
        },
        WindowsAndMessaging::{
            BringWindowToTop, GetCursorPos, GetForegroundWindow, GetWindowRect,
            GetWindowThreadProcessId, IsIconic, IsWindow, IsWindowVisible, SW_HIDE, SW_RESTORE,
            SW_SHOW, SWP_NOACTIVATE, SWP_NOSIZE, SWP_NOZORDER, SetForegroundWindow, SetWindowPos,
            ShowWindow,
        },
    },
};

pub const TITLE: &str = "qwikval";

static MAIN: AtomicIsize = AtomicIsize::new(0);
static PREV: AtomicIsize = AtomicIsize::new(0);

fn hwnd_of(v: isize) -> Option<HWND> {
    (v != 0).then_some(HWND(v as *mut _))
}

pub fn set_main(hwnd: isize) {
    MAIN.store(hwnd, Ordering::Relaxed);
}

pub fn main_hwnd() -> Option<HWND> {
    hwnd_of(MAIN.load(Ordering::Relaxed))
}

/// Visible and in the foreground.
pub fn is_active() -> bool {
    let Some(h) = main_hwnd() else { return false };
    unsafe { IsWindowVisible(h).as_bool() && GetForegroundWindow() == h }
}

pub fn is_visible() -> bool {
    main_hwnd().is_some_and(|h| unsafe { IsWindowVisible(h).as_bool() })
}

/// Shows the main window on the monitor under the mouse and gives it the keyboard focus.
/// Remembers the previously active window for `hide(true)`.
pub fn show() {
    let Some(h) = main_hwnd() else { return };
    unsafe {
        let fg = GetForegroundWindow();
        if fg != h && !fg.is_invalid() {
            PREV.store(fg.0 as isize, Ordering::Relaxed);
        }
        if !IsWindowVisible(h).as_bool() {
            move_to_cursor_monitor(h);
        }
        let _ = ShowWindow(
            h,
            if IsIconic(h).as_bool() {
                SW_RESTORE
            } else {
                SW_SHOW
            },
        );
        if !SetForegroundWindow(h).as_bool() || GetForegroundWindow() != h {
            // Foreground lock: borrow the input queue of the current foreground thread.
            let fg = GetForegroundWindow();
            let fg_thread = GetWindowThreadProcessId(fg, None);
            let me = GetCurrentThreadId();
            if fg_thread != 0 && fg_thread != me {
                let _ = AttachThreadInput(me, fg_thread, true);
                let _ = BringWindowToTop(h);
                let _ = SetForegroundWindow(h);
                let _ = AttachThreadInput(me, fg_thread, false);
            }
        }
    }
}

/// Hides the main window; with `restore_prev` the window that was active before `show` gets the focus back.
pub fn hide(restore_prev: bool) {
    let Some(h) = main_hwnd() else { return };
    unsafe {
        let _ = ShowWindow(h, SW_HIDE);
        if restore_prev {
            if let Some(p) = hwnd_of(PREV.load(Ordering::Relaxed)) {
                if IsWindow(Some(p)).as_bool() {
                    let _ = SetForegroundWindow(p);
                }
            }
        }
    }
}

/// Keeps the window size, centers it on the monitor with the mouse cursor if it is on another one.
fn move_to_cursor_monitor(h: HWND) {
    unsafe {
        let mut pt = POINT::default();
        if GetCursorPos(&mut pt).is_err() {
            return;
        }
        let target = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        if target == MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST) {
            return;
        }
        let mut mi = MONITORINFO {
            cbSize: size_of::<MONITORINFO>() as u32,
            ..Default::default()
        };
        let mut wr = RECT::default();
        if !GetMonitorInfoW(target, &mut mi).as_bool() || GetWindowRect(h, &mut wr).is_err() {
            return;
        }
        let (w, hgt) = (wr.right - wr.left, wr.bottom - wr.top);
        let work = mi.rcWork;
        let x = work.left + ((work.right - work.left) - w).max(0) / 2;
        let y = work.top + ((work.bottom - work.top) - hgt).max(0) / 3;
        let _ = SetWindowPos(
            h,
            None,
            x,
            y,
            0,
            0,
            SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE,
        );
    }
}

/// Sends Ctrl+V to whatever window has the focus (call after `hide(true)`).
pub fn send_paste() {
    std::thread::spawn(|| {
        std::thread::sleep(std::time::Duration::from_millis(120));
        let key = |vk: VIRTUAL_KEY, up: bool| INPUT {
            r#type: INPUT_KEYBOARD,
            Anonymous: INPUT_0 {
                ki: KEYBDINPUT {
                    wVk: vk,
                    wScan: 0,
                    dwFlags: if up {
                        KEYEVENTF_KEYUP
                    } else {
                        KEYBD_EVENT_FLAGS(0)
                    },
                    time: 0,
                    dwExtraInfo: 0,
                },
            },
        };
        let inputs = [
            key(VK_CONTROL, false),
            key(VK_V, false),
            key(VK_V, true),
            key(VK_CONTROL, true),
        ];
        unsafe {
            SendInput(&inputs, size_of::<INPUT>() as i32);
        }
    });
}

/// `true` when another qwikval of this user is already running (it was asked to show itself).
pub fn another_instance_running() -> bool {
    use windows::{
        Win32::{
            Foundation::{ERROR_ALREADY_EXISTS, GetLastError},
            System::Threading::CreateMutexW,
            UI::WindowsAndMessaging::FindWindowW,
        },
        core::PCWSTR,
    };
    let user = std::env::var("USERNAME").unwrap_or_default();
    let name: Vec<u16> = format!("Local\\qwikval-instance-{user}")
        .encode_utf16()
        .chain(Some(0))
        .collect();
    let Ok(mutex) = (unsafe { CreateMutexW(None, false, PCWSTR(name.as_ptr())) }) else {
        return false;
    };
    if unsafe { GetLastError() } != ERROR_ALREADY_EXISTS {
        let _ = mutex; // HANDLE is Copy and never closed: held for the lifetime of the process
        return false;
    }
    let title: Vec<u16> = TITLE.encode_utf16().chain(Some(0)).collect();
    if let Ok(h) = unsafe { FindWindowW(PCWSTR::null(), PCWSTR(title.as_ptr())) } {
        MAIN.store(h.0 as isize, Ordering::Relaxed);
        show();
    }
    true
}

const RUN_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Run";

pub fn autostart_enabled() -> bool {
    let hk = winreg::RegKey::predef(winreg::enums::HKEY_CURRENT_USER);
    hk.open_subkey(RUN_KEY)
        .and_then(|k| k.get_value::<String, _>(TITLE))
        .is_ok()
}

/// Autostart for the running exe (Settings checkbox).
pub fn set_autostart(on: bool) -> std::io::Result<()> {
    let exe = std::env::current_exe()?;
    set_autostart_for(on.then_some(exe.as_path()))
}

/// `Some(exe)` = start that exe hidden at sign-in, `None` = remove the entry.
pub fn set_autostart_for(exe: Option<&std::path::Path>) -> std::io::Result<()> {
    let hk = winreg::RegKey::predef(winreg::enums::HKEY_CURRENT_USER);
    let (key, _) = hk.create_subkey(RUN_KEY)?;
    if let Some(exe) = exe {
        key.set_value(TITLE, &format!("\"{}\" --background", exe.display()))
    } else {
        match key.delete_value(TITLE) {
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(()),
            r => r,
        }
    }
}
