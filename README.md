# qwikval

A tiny Windows tray app for values you need again and again: tokens, IDs, hosts, commands, SQL snippets.

- **Save** a value from anywhere: copy it (`Ctrl+C`) and press **Win+Alt+C**. qwikval stores the clipboard text and
  asks for an optional note (the note is searchable).
- **Find** it from anywhere: press **Win+Alt+V**, type a few letters, press **Enter**. The value is in the clipboard
  and you are back in the window you came from. **Ctrl+Enter** also pastes it.
- **Watched files:** add text files in Settings and their lines are searched too. A matching line is shown with
  2 lines before and after it (configurable). Files are re-read automatically when they change.

- **Clipboard history:** every **single-line** text you copy anywhere is remembered automatically. When the window
  opens, the most recently copied values are on top (pinned values first). Each row shows how long ago it was
  copied and has a **×** button to delete it. Multi-line text is not recorded – save it with Win+Alt+C.
  Copies that password managers mark as private (KeePass, 1Password, … – the same flag Windows' own clipboard history
  honours) are skipped. Only the last 300 auto-recorded values are kept (configurable); values with a note or a pin
  are kept forever. Turn the history off in Settings.

All text in the list can be **selected with the mouse** and copied with **Ctrl+C**: any part of a value, a note or
the shown file lines (line numbers are not copied).

**JSON files** (`.json`, `.jsonc`, `.json5`, `.jsonl`, `.ndjson`, `.geojson`) are shown, searched and copied
**without escape characters** inside strings: `"C:\\logs"` → `"C:\logs"`, `\"` → `"`, `\n` → a real line break,
`\u00e1` → `á`.

## Search
Type words separated by spaces. A value or line matches when it contains **all** of them, in any order and
ignoring case. Use `"two words"` to search for a phrase.

## Keys (main window)
| Key | Action |
|---|---|
| ↑ ↓ PgUp PgDn | move in the list |
| Enter / click on a row | copy and hide (drag over the text to select part of it instead) |
| Ctrl+Enter | copy, hide and paste into the previous window |
| Shift+Enter | (file line) copy all shown lines |
| F2 | edit value and note |
| F4 | (file line) open the file |
| Ctrl+P | pin / unpin (pinned values stay on top) |
| Shift+Del | delete value (Undo in the status bar) |
| Ctrl+N | new value (prefilled from the clipboard) |
| Ctrl+, | settings |
| Esc | clear the search, then hide |

The right-click menu on a row offers the same actions. The buttons next to the search box add a value, open
Settings, and switch the theme (System → Light → Dark).

## Settings
Settings open in their own window (⚙ or the tray menu). There you can change the hotkeys, the watched files,
hide-on-focus-loss, the note prompt, start with Windows, the context lines and the theme.

Hotkey format: `Win+Alt+V`, `Ctrl+Shift+F12`, `Alt+Space` … Avoid `Ctrl+Alt+…` on Slovak/German keyboards,
because that combination is AltGr and types characters.

## Data
Everything is in `%APPDATA%\qwikval\data.json` (plain JSON, **not encrypted**, so don't store real secrets you would
not keep in a text file). Set `QWIKVAL_HOME` to use another folder.

## Install
Double-click `qwikval_<version>_x64_setup.exe` (no admin rights needed). It:
- copies qwikval to `%LOCALAPPDATA%\Programs\qwikval`,
- adds a Start menu shortcut and an "Apps & features" entry (uninstall from there),
- asks whether qwikval should start with Windows (in the tray),
- closes a running qwikval and starts the installed one.

Your values stay in `%APPDATA%\qwikval` (also after uninstalling). Command line: `qwikval --install`,
`qwikval --uninstall`. The plain `qwikval_<version>_x64.exe` is portable and needs no installation.

## Build
Install Rust (https://rustup.rs) and VS Build Tools ("Desktop development with C++"), then:

```powershell
.\dev.ps1            # debug build + run
.\release.ps1        # optimized exe, setup exe and zip into .\release\
.\bump-version.ps1   # 0.1.0 -> 0.1.1
```

Close the window with ×, or with Esc, and qwikval keeps running in the tray. Quit it from the tray menu.
