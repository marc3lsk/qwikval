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
                    if is_json(path) {
                        fd.lines = fd.lines.iter().map(|l| json_unescape_line(l)).collect();
                    }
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

/// JSON-like files get their string escapes decoded for display, search and copy.
pub fn is_json(path: &Path) -> bool {
    let ext = path.extension().map(|e| e.to_string_lossy().to_lowercase()).unwrap_or_default();
    matches!(ext.as_str(), "json" | "jsonc" | "json5" | "jsonl" | "ndjson" | "geojson")
}

/// Decodes escapes (`\"` `\\` `\/` `\n` `\t` `\uXXXX`…) inside JSON string literals of one line;
/// everything outside strings stays as is. `\r\n` becomes one line break.
pub fn json_unescape_line(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut it = s.chars().peekable();
    let mut in_str = false;
    while let Some(c) = it.next() {
        if !in_str {
            in_str = c == '"';
            out.push(c);
            continue;
        }
        match c {
            '"' => {
                in_str = false;
                out.push(c);
            }
            '\\' => match it.next() {
                Some('"') => out.push('"'),
                Some('\\') => out.push('\\'),
                Some('/') => out.push('/'),
                Some('n') => out.push('\n'),
                Some('t') => out.push('\t'),
                Some('b') => out.push('\u{8}'),
                Some('f') => out.push('\u{c}'),
                Some('r') => {
                    let mut ahead = it.clone();
                    if !(ahead.next() == Some('\\') && ahead.next() == Some('n')) {
                        out.push('\n');
                    }
                }
                Some('u') => {
                    let hex = |it: &mut std::iter::Peekable<std::str::Chars>| -> Option<u32> {
                        let h: String = (0..4).filter_map(|_| it.next()).collect();
                        if h.len() == 4 { u32::from_str_radix(&h, 16).ok() } else { None }
                    };
                    let mut probe = it.clone();
                    match hex(&mut probe) {
                        None => out.push_str("\\u"),
                        Some(hi) => {
                            it = probe;
                            if (0xD800..0xDC00).contains(&hi) {
                                // surrogate pair \uD83D\uDE00
                                let mut p2 = it.clone();
                                if p2.next() == Some('\\') && p2.next() == Some('u') {
                                    if let Some(lo) = hex(&mut p2).filter(|lo| (0xDC00..0xE000).contains(lo)) {
                                        it = p2;
                                        let cp = 0x10000 + ((hi - 0xD800) << 10) + (lo - 0xDC00);
                                        out.push(char::from_u32(cp).unwrap_or('\u{FFFD}'));
                                        continue;
                                    }
                                }
                                out.push('\u{FFFD}');
                            } else {
                                out.push(char::from_u32(hi).unwrap_or('\u{FFFD}'));
                            }
                        }
                    }
                }
                Some(o) => {
                    out.push('\\');
                    out.push(o);
                }
                None => out.push('\\'),
            },
            _ => out.push(c),
        }
    }
    out
}

#[cfg(test)]
mod tests {
    #[test]
    fn json_unescape() {
        let f = super::json_unescape_line;
        assert_eq!(f(r#"  "path": "C:\\temp\\x.txt","#), r#"  "path": "C:\temp\x.txt","#);
        assert_eq!(f(r#""q": "say \"hi\"""#), r#""q": "say "hi"""#);
        assert_eq!(f(r#""s": "a\nb\r\nc""#), "\"s\": \"a\nb\nc\"");
        assert_eq!(f(r#""u": "\u00e1\ud83d\ude00\/""#), "\"u\": \"\u{e1}\u{1F600}/\"");
        assert_eq!(f(r#"x \n "a\tb" \"#), "x \\n \"a\tb\" \\");
        assert_eq!(f(r#""bad": "\u12""#), r#""bad": "\u12""#);
    }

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
