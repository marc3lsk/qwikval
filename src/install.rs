//! Per-user install / uninstall (no admin rights, no external installer), modelled on mavyex:
//!   qwikval --install     copy to %LOCALAPPDATA%\Programs\qwikval, register in "Apps & features",
//!                         create a Start menu shortcut, keep / move the autostart entry
//!   qwikval --uninstall   undo all of that (data in %APPDATA%\qwikval is kept)
//! A copy of the exe named `*_setup.exe` runs the install with prompts when double-clicked.
//! No PATH entry: qwikval is a tray app, not a command-line tool.
//!
//! **Not run on the user's machine yet** (like mavyex's installer) – test in a VM / throwaway account.

use std::{
    env, fs,
    os::windows::process::CommandExt,
    path::{Path, PathBuf},
    process::Command,
};
use windows::{Win32::UI::WindowsAndMessaging::*, core::PCWSTR};
use winreg::{RegKey, enums::*};

const UNINSTALL_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Uninstall\qwikval";
const NO_WINDOW: u32 = 0x0800_0000;
const DETACHED: u32 = 0x0000_0008;

pub fn install_dir() -> PathBuf {
    PathBuf::from(env::var_os("LOCALAPPDATA").unwrap_or_default())
        .join("Programs")
        .join("qwikval")
}

fn shortcut_path() -> PathBuf {
    PathBuf::from(env::var_os("APPDATA").unwrap_or_default())
        .join(r"Microsoft\Windows\Start Menu\Programs\qwikval.lnk")
}

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(Some(0)).collect()
}

pub fn msgbox(title: &str, text: &str, style: MESSAGEBOX_STYLE) -> MESSAGEBOX_RESULT {
    let (t, x) = (wide(title), wide(text));
    unsafe { MessageBoxW(None, PCWSTR(x.as_ptr()), PCWSTR(t.as_ptr()), style) }
}

/// Stops every running `qwikval.exe` except this process (it would lock the exe we replace).
/// The setup exe has another image name (`qwikval_<ver>_x64_setup.exe`), so it is never matched.
fn stop_running() {
    let me = std::process::id();
    let _ = Command::new("taskkill")
        .args(["/F", "/IM", "qwikval.exe", "/FI", &format!("PID ne {me}")])
        .creation_flags(NO_WINDOW)
        .status();
    std::thread::sleep(std::time::Duration::from_millis(400));
}

// -------------------------------------------------------------- install

/// `autostart`: Some(true/false) sets it, None keeps the current choice (re-pointed to the installed exe).
pub fn install(autostart: Option<bool>) -> Result<PathBuf, String> {
    let err = |what: &str, e: &dyn std::fmt::Display| format!("{what}: {e}");
    let exe = env::current_exe().map_err(|e| err("cannot locate this exe", &e))?;
    let dir = install_dir();
    let dest = dir.join("qwikval.exe");
    fs::create_dir_all(&dir).map_err(|e| err("cannot create install folder", &e))?;

    let same = fs::canonicalize(&exe).ok() == fs::canonicalize(&dest).ok();
    if !same {
        stop_running();
        fs::copy(&exe, &dest).map_err(|e| {
            format!(
                "Could not copy to {}: {e}\n\nIs qwikval still running? Quit it from the tray icon and try again.",
                dest.display()
            )
        })?;
    }

    // "Apps & features" entry
    let (u, _) = RegKey::predef(HKEY_CURRENT_USER)
        .create_subkey(UNINSTALL_KEY)
        .map_err(|e| err("cannot register uninstaller", &e))?;
    let exe_str = dest.to_string_lossy().into_owned();
    let dir_str = dir.to_string_lossy().into_owned();
    let _ = u.set_value("DisplayName", &"qwikval");
    let _ = u.set_value("DisplayVersion", &env!("CARGO_PKG_VERSION"));
    let _ = u.set_value("Publisher", &"qwikval");
    let _ = u.set_value("InstallLocation", &dir_str);
    let _ = u.set_value("DisplayIcon", &exe_str);
    let _ = u.set_value("UninstallString", &format!("\"{exe_str}\" --uninstall"));
    let _ = u.set_value("NoModify", &1u32);
    let _ = u.set_value("NoRepair", &1u32);

    // Start menu shortcut (best effort)
    let q = |s: &str| s.replace('\'', "''");
    let script = format!(
        "$s=(New-Object -ComObject WScript.Shell).CreateShortcut('{}');$s.TargetPath='{}';$s.WorkingDirectory='{}';$s.Save()",
        q(&shortcut_path().to_string_lossy()),
        q(&exe_str),
        q(&dir_str)
    );
    let _ = Command::new("powershell")
        .args(["-NoProfile", "-WindowStyle", "Hidden", "-Command", &script])
        .creation_flags(NO_WINDOW)
        .status();

    // Autostart must point to the installed exe, not to the setup file / an old portable copy.
    let on = autostart.unwrap_or_else(crate::win::autostart_enabled);
    crate::win::set_autostart_for(on.then_some(dest.as_path()))
        .map_err(|e| err("cannot set autostart", &e))?;
    Ok(dest)
}

pub fn uninstall() -> Result<(), String> {
    stop_running();
    let dir = install_dir();
    let _ = crate::win::set_autostart_for(None);
    let _ = RegKey::predef(HKEY_CURRENT_USER).delete_subkey_all(UNINSTALL_KEY);
    let _ = fs::remove_file(shortcut_path());
    // We may be running from the install folder: delete it a moment after we exit.
    let cmd = format!("ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"{}\"", dir.display());
    let _ = Command::new("cmd")
        .args(["/c", &cmd])
        .creation_flags(NO_WINDOW | DETACHED)
        .spawn();
    Ok(())
}

fn launch(exe: &Path) {
    let _ = Command::new(exe).spawn();
}

// --------------------------------------------------------- entry points

/// `qwikval --install` / `qwikval --uninstall`: silent apart from the result box.
pub fn run_cli(uninstall_mode: bool) {
    if uninstall_mode {
        match uninstall() {
            Ok(()) => {
                msgbox(
                    "qwikval",
                    "qwikval was uninstalled.\nYour values and settings in %APPDATA%\\qwikval were kept.",
                    MB_OK | MB_ICONINFORMATION,
                );
            }
            Err(e) => {
                msgbox("qwikval uninstall failed", &e, MB_OK | MB_ICONERROR);
            }
        }
    } else {
        match install(None) {
            Ok(dest) => {
                msgbox("qwikval", &format!("Installed to {}", dest.display()), MB_OK | MB_ICONINFORMATION);
            }
            Err(e) => {
                msgbox("qwikval install failed", &e, MB_OK | MB_ICONERROR);
            }
        }
    }
}

/// Double-clicked `qwikval_<ver>_x64_setup.exe`: ask, install, start.
pub fn run_setup_wizard() {
    let ask = format!(
        "Install qwikval {} for the current user?\n\n\u{2022} copies it to {}\n\u{2022} adds a Start menu shortcut and an \"Apps & features\" entry\n\u{2022} a running qwikval is closed and restarted",
        env!("CARGO_PKG_VERSION"),
        install_dir().display()
    );
    if msgbox("qwikval setup", &ask, MB_YESNO | MB_ICONQUESTION) != IDYES {
        return;
    }
    let autostart = msgbox(
        "qwikval setup",
        "Start qwikval automatically when you sign in to Windows?\n\n(It waits in the tray; press Win+Alt+V to open it.)",
        MB_YESNO | MB_ICONQUESTION,
    ) == IDYES;
    match install(Some(autostart)) {
        Ok(dest) => {
            launch(&dest);
            msgbox(
                "qwikval setup",
                "Installation finished – qwikval is running in the tray.\n\nWin+Alt+V  show / hide\nWin+Alt+C  save the clipboard text",
                MB_OK | MB_ICONINFORMATION,
            );
        }
        Err(e) => {
            msgbox("qwikval setup failed", &e, MB_OK | MB_ICONERROR);
        }
    }
}
