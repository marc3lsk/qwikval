//! Watched files: a background thread re-reads a file whenever its mtime/size changes
//! (polling every second, or right away after `set_paths`). The UI reads `snapshot()`.

use eframe::egui;
use std::{
    collections::HashMap,
    path::{Path, PathBuf},
    sync::{
        Arc, Mutex,
        atomic::{AtomicU64, Ordering},
        mpsc,
    },
    time::{Duration, SystemTime},
};

/// Files larger than this are not indexed.
pub const MAX_SIZE: u64 = 20 * 1024 * 1024;

#[derive(Debug)]
pub struct FileData {
    pub path: PathBuf,
    pub lines: Vec<String>,
    /// `lines` lower-cased (same indices).
    pub lower: Vec<String>,
    /// Why the file could not be indexed (missing, too large, binary…).
    pub error: Option<String>,
    stamp: Option<(SystemTime, u64)>,
}

impl FileData {
    pub fn name(&self) -> String {
        self.path
            .file_name()
            .map(|n| n.to_string_lossy().into_owned())
            .unwrap_or_else(|| self.path.display().to_string())
    }
}

pub struct Watcher {
    data: Arc<Mutex<HashMap<PathBuf, Arc<FileData>>>>,
    tx: mpsc::Sender<Vec<PathBuf>>,
    /// Bumped whenever any file was (re)loaded – the UI re-runs the search.
    pub version: Arc<AtomicU64>,
}

impl Watcher {
    pub fn start(paths: Vec<PathBuf>, ctx: egui::Context) -> Self {
        let data: Arc<Mutex<HashMap<PathBuf, Arc<FileData>>>> = Arc::default();
        let version = Arc::new(AtomicU64::new(0));
        let (tx, rx) = mpsc::channel::<Vec<PathBuf>>();
        let (d2, v2) = (data.clone(), version.clone());
        std::thread::Builder::new()
            .name("file-watch".into())
            .spawn(move || {
                let mut paths = paths;
                loop {
                    let mut changed = false;
                    for p in &paths {
                        let old = d2.lock().unwrap().get(p).cloned();
                        let stamp = std::fs::metadata(p)
                            .ok()
                            .map(|m| (m.modified().unwrap_or(SystemTime::UNIX_EPOCH), m.len()));
                        if old.as_ref().is_some_and(|o| {
                            o.stamp == stamp && (stamp.is_some() || o.error.is_some())
                        }) {
                            continue;
                        }
                        let fd = Arc::new(load(p, stamp));
                        d2.lock().unwrap().insert(p.clone(), fd);
                        changed = true;
                    }
                    {
                        let mut d = d2.lock().unwrap();
                        let before = d.len();
                        d.retain(|k, _| paths.contains(k));
                        changed |= d.len() != before;
                    }
                    if changed {
                        v2.fetch_add(1, Ordering::Relaxed);
                        ctx.request_repaint();
                    }
                    match rx.recv_timeout(Duration::from_secs(1)) {
                        Ok(p) => paths = p,
                        Err(mpsc::RecvTimeoutError::Timeout) => {}
                        Err(mpsc::RecvTimeoutError::Disconnected) => return,
                    }
                }
            })
            .expect("spawn file watcher");
        Watcher { data, tx, version }
    }

    pub fn set_paths(&self, paths: Vec<PathBuf>) {
        let _ = self.tx.send(paths);
    }

    /// Loaded files in the given order (missing ones are skipped until loaded).
    pub fn snapshot(&self, order: &[PathBuf]) -> Vec<Arc<FileData>> {
        let d = self.data.lock().unwrap();
        order.iter().filter_map(|p| d.get(p).cloned()).collect()
    }
}

fn load(path: &Path, stamp: Option<(SystemTime, u64)>) -> FileData {
    let mut fd = FileData {
        path: path.to_path_buf(),
        lines: vec![],
        lower: vec![],
        error: None,
        stamp,
    };
    match stamp {
        None => fd.error = Some("not found".into()),
        Some((_, len)) if len > MAX_SIZE => {
            fd.error = Some(format!(
                "too large ({} MB, max {} MB)",
                len / (1024 * 1024),
                MAX_SIZE / (1024 * 1024)
            ))
        }
        Some(_) => match std::fs::read(path) {
            Err(e) => fd.error = Some(e.to_string()),
            Ok(bytes) => match decode(&bytes) {
                None => fd.error = Some("binary file".into()),
                Some(text) => {
                    fd.lines = text
                        .lines()
                        .map(|l| l.trim_end_matches('\r').to_string())
                        .collect();
                    fd.lower = fd.lines.iter().map(|l| l.to_lowercase()).collect();
                }
            },
        },
    }
    fd
}

/// UTF-8 (with or without BOM) or UTF-16 with BOM; `None` for binary content.
pub fn decode(bytes: &[u8]) -> Option<String> {
    if let Some(rest) = bytes.strip_prefix(&[0xEF, 0xBB, 0xBF]) {
        return Some(String::from_utf8_lossy(rest).into_owned());
    }
    let utf16 = |rest: &[u8], le: bool| {
        let units: Vec<u16> = rest
            .chunks_exact(2)
            .map(|c| {
                if le {
                    u16::from_le_bytes([c[0], c[1]])
                } else {
                    u16::from_be_bytes([c[0], c[1]])
                }
            })
            .collect();
        String::from_utf16_lossy(&units)
    };
    if let Some(rest) = bytes.strip_prefix(&[0xFF, 0xFE]) {
        return Some(utf16(rest, true));
    }
    if let Some(rest) = bytes.strip_prefix(&[0xFE, 0xFF]) {
        return Some(utf16(rest, false));
    }
    if bytes[..bytes.len().min(8000)].contains(&0) {
        return None;
    }
    Some(String::from_utf8_lossy(bytes).into_owned())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn decode_variants() {
        assert_eq!(decode(b"\xEF\xBB\xBFabc").as_deref(), Some("abc"));
        assert_eq!(
            decode(&[0xFF, 0xFE, b'h', 0, b'i', 0]).as_deref(),
            Some("hi")
        );
        assert_eq!(decode(b"a\0b"), None);
        assert_eq!(decode(b"plain").as_deref(), Some("plain"));
    }

    #[test]
    fn load_splits_lines() {
        let dir = std::env::temp_dir().join(format!("qwikval-test-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let p = dir.join("a.txt");
        std::fs::write(&p, "One\r\nTwo\nthree").unwrap();
        let m = std::fs::metadata(&p).unwrap();
        let fd = load(&p, Some((m.modified().unwrap(), m.len())));
        assert_eq!(fd.lines, vec!["One", "Two", "three"]);
        assert_eq!(fd.lower[0], "one");
        let _ = std::fs::remove_dir_all(dir);
    }
}
