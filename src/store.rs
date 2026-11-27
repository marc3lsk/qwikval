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
            if !note.is_empty() {
                it.note = note;
            }
            return i;
        }
        self.items.push(Item::new(value, note));
        self.items.len() - 1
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
    fn missing_fields_get_defaults() {
        let s: Store = serde_json::from_str(r#"{"items":[{"value":"v"}]}"#).unwrap();
        assert_eq!(s.items[0].value, "v");
        assert_eq!(s.context, 2);
        assert!(s.hide_on_blur);
    }
}
