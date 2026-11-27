//! Clipboard history: every single-line text copied anywhere is stored as an item (auto = true).
//!
//! A background thread polls `GetClipboardSequenceNumber` (cheap, no clipboard open). It skips
//! qwikval's own copies (`own_seq`) and content that password managers mark as private
//! (`ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory` = 0).
//!
//! The thread only *appends* items or updates them in place (never removes), so item indices
//! held by the UI (hits, open edit dialog) stay valid; trimming happens in the UI thread.

use crate::store::Store;
use eframe::egui;
use std::{
    sync::{
        Arc, Mutex,
        atomic::{AtomicU32, AtomicU64, Ordering},
    },
    time::Duration,
};
use windows::{
    Win32::{
        Foundation::HGLOBAL,
        System::{
            DataExchange::{
                CloseClipboard, GetClipboardData, GetClipboardSequenceNumber,
                IsClipboardFormatAvailable, OpenClipboard, RegisterClipboardFormatW,
            },
            Memory::{GlobalLock, GlobalUnlock},
        },
    },
    core::PCWSTR,
};

/// Longer texts are not stored automatically (use the save hotkey).
pub const MAX_CHARS: usize = 1000;

pub struct ClipWatch {
    /// Sequence number of the clipboard content qwikval set itself (ignored).
    pub own_seq: Arc<AtomicU32>,
    /// Bumped after every stored value – the UI re-runs the search.
    pub rev: Arc<AtomicU64>,
}

pub fn seq() -> u32 {
    unsafe { GetClipboardSequenceNumber() }
}

impl ClipWatch {
    pub fn start(store: Arc<Mutex<Store>>, ctx: egui::Context) -> Self {
        let own_seq = Arc::new(AtomicU32::new(0));
        let rev = Arc::new(AtomicU64::new(0));
        let (own2, rev2) = (own_seq.clone(), rev.clone());
        std::thread::Builder::new()
            .name("clip-watch".into())
            .spawn(move || {
                let mut last = seq();
                loop {
                    std::thread::sleep(Duration::from_millis(400));
                    let s = seq();
                    if s == last {
                        continue;
                    }
                    last = s;
                    if s == own2.load(Ordering::Relaxed) || !store.lock().unwrap().capture_clipboard {
                        continue;
                    }
                    std::thread::sleep(Duration::from_millis(60)); // let the owner finish writing all formats
                    if excluded() {
                        continue;
                    }
                    let Ok(text) = arboard::Clipboard::new().and_then(|mut c| c.get_text()) else { continue };
                    let Some(v) = single_line(&text) else { continue };
                    {
                        let mut st = store.lock().unwrap();
                        st.add_auto(v);
                        let _ = st.save();
                    }
                    rev2.fetch_add(1, Ordering::Relaxed);
                    ctx.request_repaint();
                }
            })
            .expect("spawn clipboard watcher");
        ClipWatch { own_seq, rev }
    }
}

/// The trimmed text when it is one non-empty line of at most `MAX_CHARS` characters.
pub fn single_line(text: &str) -> Option<String> {
    let v = text.trim();
    (!v.is_empty() && !v.contains(['\n', '\r']) && v.chars().count() <= MAX_CHARS).then(|| v.to_string())
}

/// Content marked as private by password managers / apps (the same flags Windows' own
/// clipboard history honours).
fn excluded() -> bool {
    let fmt = |name: &str| {
        let w: Vec<u16> = name.encode_utf16().chain(Some(0)).collect();
        unsafe { RegisterClipboardFormatW(PCWSTR(w.as_ptr())) }
    };
    unsafe {
        let ex = fmt("ExcludeClipboardContentFromMonitorProcessing");
        if ex != 0 && IsClipboardFormatAvailable(ex).is_ok() {
            return true;
        }
        for name in ["CanIncludeInClipboardHistory", "CanUploadToCloudClipboard"] {
            let f = fmt(name);
            if f == 0 || IsClipboardFormatAvailable(f).is_err() {
                continue;
            }
            // DWORD 0 = do not keep. Opening fails when another app holds the clipboard: then be safe.
            if OpenClipboard(None).is_err() {
                return true;
            }
            let mut zero = false;
            if let Ok(h) = GetClipboardData(f) {
                let p = GlobalLock(HGLOBAL(h.0));
                if !p.is_null() {
                    zero = *(p as *const u32) == 0;
                    let _ = GlobalUnlock(HGLOBAL(h.0));
                }
            }
            let _ = CloseClipboard();
            if zero {
                return true;
            }
        }
    }
    false
}

#[cfg(test)]
mod tests {
    use super::single_line;

    #[test]
    fn only_single_lines() {
        assert_eq!(single_line("  abc \r\n").as_deref(), Some("abc"));
        assert_eq!(single_line("a\nb"), None);
        assert_eq!(single_line("   "), None);
        assert_eq!(single_line(&"x".repeat(1001)), None);
    }
}
