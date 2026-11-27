//! Persisted state: `%APPDATA%\qwikval\data.json` (override the folder with `QWIKVAL_HOME`).
//! Saved atomically (temp file + rename) after every change.

use serde::{Deserialize, Serialize};
use std::path::PathBuf;

#[derive(Serialize, Deserialize, Clone, Debug, PartialEq)]
pub struct Item {
    pub value: String,
    #[serde(default)]
    pub note: String,
    #[serde(default)]
    pub pinned: bool,
    /// Unix seconds.
    #[serde(default)]
    pub added: u64,
    /// Unix seconds of the last copy (0 = never).
    #[serde(default)]
    pub used: u64,
    #[serde(default)]
    pub uses: u32,
    /// Stored automatically from the clipboard. Such items are dropped (oldest first) once there are more
    /// than `history_limit` of them – unless they got a note or a pin, or were saved explicitly.
    #[serde(default)]
    pub auto: bool,
}

impl Item {
    pub fn new(value: String, note: String) -> Self {
        Item {
            value,
            note,
            pinned: false,
            added: now(),
            used: 0,
            uses: 0,
            auto: false,
        }
    }
}

#[derive(Serialize, Deserialize, Clone, Copy, Debug, PartialEq, Eq, Default)]
pub enum ThemeChoice {
    #[default]
    System,
    Light,
    Dark,
}

#[derive(Serialize, Deserialize, Clone, Debug)]
#[serde(default)]
pub struct Store {
    pub items: Vec<Item>,
    /// Watched text files whose lines are searched too.
    pub files: Vec<String>,
    /// Global hotkey that shows / hides the window, e.g. "Win+Alt+V".
    pub hotkey_show: String,
    /// Global hotkey that saves the current clipboard text as a new item.
    pub hotkey_save: String,
    pub theme: ThemeChoice,
    /// Hide the window when it loses focus (launcher style).
    pub hide_on_blur: bool,
    /// After the save hotkey, show the window so the new value can get a note.
    pub note_on_save: bool,
    /// Lines shown before and after a matching file line.
    pub context: usize,
    /// Store every single-line text copied anywhere (clipboard history).
    pub capture_clipboard: bool,
    /// How many automatically stored values are kept (without note / pin).
    pub history_limit: usize,
}

impl Default for Store {
    fn default() -> Self {
        Store {
            items: vec![],
            files: vec![],
            hotkey_show: "Win+Alt+V".into(),
            hotkey_save: "Win+Alt+C".into(),
            theme: ThemeChoice::System,
            hide_on_blur: true,
            note_on_save: true,
            context: 2,
            capture_clipboard: true,
            history_limit: 300,
        }
    }
}

pub fn now() -> u64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

pub fn data_dir() -> PathBuf {
    if let Some(h) = std::env::var_os("QWIKVAL_HOME") {
        return PathBuf::from(h);
    }
    dirs::config_dir()
        .unwrap_or_else(std::env::temp_dir)
        .join("qwikval")
}

fn data_file() -> PathBuf {
    data_dir().join("data.json")
}

impl Store {
    pub fn load() -> Self {
        let Ok(text) = std::fs::read_to_string(data_file()) else {
            return Store::default();
        };
        match serde_json::from_str(&text) {
            Ok(s) => s,
            Err(_) => {
                // Never lose the user's values: keep the unreadable file next to the new one.
                let _ = std::fs::copy(
                    data_file(),
                    data_dir().join(format!("data.broken-{}.json", now())),
                );
                Store::default()
            }
        }
    }

    pub fn save(&self) -> std::io::Result<()> {
        let dir = data_dir();
        std::fs::create_dir_all(&dir)?;
        let tmp = dir.join("data.json.tmp");
        std::fs::write(
            &tmp,
            serde_json::to_vec_pretty(self).map_err(std::io::Error::other)?,
        )?;
        std::fs::rename(&tmp, data_file())
    }

    /// Adds a value, or moves an existing identical one to the top (no duplicates).
    /// Returns the index of the item.
    pub fn add_value(&mut self, value: String, note: String) -> usize {
        if let Some(i) = self.items.iter().position(|it| it.value == value) {
            let it = &mut self.items[i];
            it.added = now();
            it.auto = false; // saved explicitly: keep it
            if !note.is_empty() {
                it.note = note;
            }
            return i;
        }
        self.items.push(Item::new(value, note));
        self.items.len() - 1
    }

    /// Clipboard history: a new auto item, or an existing one moved to the top. Only appends or updates in
    /// place (indices stay valid); `trim_history` removes the surplus later.
    pub fn add_auto(&mut self, value: String) {
        if let Some(it) = self.items.iter_mut().find(|it| it.value == value) {
            it.added = now();
            return;
        }
        let mut it = Item::new(value, String::new());
        it.auto = true;
        self.items.push(it);
    }

    /// Drops the oldest auto items without note / pin beyond `history_limit`. Returns true when something was removed.
    pub fn trim_history(&mut self) -> bool {
        let disposable = |it: &Item| it.auto && !it.pinned && it.note.is_empty();
        let n = self.items.iter().filter(|it| disposable(it)).count();
        if n <= self.history_limit {
            return false;
        }
        let mut times: Vec<u64> = self.items.iter().filter(|it| disposable(it)).map(|it| it.used.max(it.added)).collect();
        times.sort_unstable();
        let mut drop = n - self.history_limit;
        let cutoff = times[drop - 1];
        self.items.retain(|it| {
            if drop > 0 && disposable(it) && it.used.max(it.added) <= cutoff {
                drop -= 1;
                false
            } else {
                true
            }
        });
        true
    }

    pub fn mark_used(&mut self, i: usize) {
        if let Some(it) = self.items.get_mut(i) {
            it.used = now();
            it.uses += 1;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn add_value_dedups() {
        let mut s = Store::default();
        let a = s.add_value("x".into(), String::new());
        let b = s.add_value("y".into(), "note".into());
        let c = s.add_value("x".into(), "named".into());
        assert_eq!((a, b, c), (0, 1, 0));
        assert_eq!(s.items.len(), 2);
        assert_eq!(s.items[0].note, "named");
    }

    #[test]
    fn history_trim_keeps_noted_and_pinned() {
        let mut s = Store { history_limit: 2, ..Store::default() };
        for (i, v) in ["a", "b", "c", "d"].iter().enumerate() {
            s.add_auto(v.to_string());
            s.items.last_mut().unwrap().added = 100 + i as u64;
        }
        s.items[0].note = "keep".into(); // "a" has a note
        assert!(s.trim_history());
        let left: Vec<&str> = s.items.iter().map(|i| i.value.as_str()).collect();
        assert_eq!(left, vec!["a", "c", "d"]);
        s.add_auto("c".into()); // re-copy: no duplicate
        assert_eq!(s.items.len(), 3);
        assert!(!s.trim_history());
    }

    #[test]
    fn missing_fields_get_defaults() {
        let s: Store = serde_json::from_str(r#"{"items":[{"value":"v"}]}"#).unwrap();
        assert_eq!(s.items[0].value, "v");
        assert_eq!(s.context, 2);
        assert!(s.hide_on_blur);
    }
}
