# qwikval

A tiny Windows tray app for single-line values you need again and again: paths, hosts, IDs, tokens, commands.

- **Clipboard history:** every **file path** you copy anywhere is remembered automatically (`C:\dir\file`,
  `\\server\share\…`, `%USERPROFILE%\…`, also in quotes from Explorer's *Copy as path*). Other text is ignored – save
  it with the hotkey or the + button. Copies that password managers mark as private (KeePass, 1Password, … – the same flag Windows' own
  clipboard history honours) are skipped.
- **Find it from anywhere:** press **Win+Alt+V**. The most recently copied values are on top (pinned ones first).
  Type a few letters, then **click** the row or press **Enter**. The value is in the clipboard and you are back in the
  window you came from. **Ctrl+Enter** also pastes it.
- **Save with a note:** copy a value and press **Win+Alt+C**. It is kept for good and you can add a note, which is
  searchable too.
- Each row shows how long ago the value was copied and has a **×** to delete it.

Only the last 300 automatically recorded values are kept (configurable). Values saved with Win+Alt+C, values with a
note and pinned values are never dropped.

## Columns
A value can have several columns, e.g. a login and a password. They are shown side by side in one row and each is
copied on its own: click a column, or move to it with Tab / Shift+Tab and press Enter. The right-click menu also
copies all columns, separated by tabs. Add columns with **+ Column** in the edit dialog (F2). A copied text with tabs
(a spreadsheet row) is split into columns automatically.

## Search
Type words separated by spaces. A value (or its note) matches when it contains **all** of them, in any order and
ignoring case. Use `"two words"` to search for a phrase.

## Keys (main window)
| Key | Action |
|---|---|
| ↑ ↓ PgUp PgDn | move in the list |
| Enter / click on a row | copy and hide (for a value with columns: the active column) |
| Tab / Shift+Tab | next / previous column |
| → at the end of the search text, then ← | next column, and back to the first one (in the first column ← moves the caret again) |
| drag over a value, then Ctrl+C | copy only the selected part (the window stays open, Esc clears the selection) |
| Ctrl+Enter | copy, hide and paste into the previous window |
| F2 | edit value and note |
| Ctrl+P | pin / unpin (pinned values stay on top) |
| Shift+Del / × | delete value (Undo in the status bar) |
| Ctrl+N | new value (prefilled from the clipboard) |
| Ctrl+, | settings |
| Esc | clear the search, then hide |

The right-click menu on a row offers the same actions. The buttons next to the search box add a value, open
Settings and switch the theme (System → Light → Dark).

## Settings
Settings open in their own window (⚙ or the tray menu). You can change the hotkeys and the clipboard history (on/off,
how many values to keep). There are also options to hide the window when it loses focus, ask for a note after the
save hotkey and start with Windows, plus the theme.

Hotkey format: `Win+Alt+V`, `Ctrl+Shift+F12`, `Alt+Space` … Avoid `Ctrl+Alt+…` on Slovak/German keyboards,
because that combination is AltGr and types characters.

## Install
Double-click `qwikval_<version>_x64_setup.exe`. It needs no admin rights, but it does need the
[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) unless it was built with
`-SelfContained`. The setup:
- copies qwikval to `%LOCALAPPDATA%\Programs\qwikval`,
- adds a Start menu shortcut and an "Apps & features" entry (uninstall from there),
- asks whether qwikval should start with Windows (in the tray),
- closes a running qwikval and starts the installed one.

From the command line, use `qwikval --install` or `qwikval --uninstall`. The plain `qwikval_<version>_x64.exe` is
portable and needs no installation.

## Data
Everything is in `%APPDATA%\qwikval\data.json` (plain JSON, **not encrypted**). With the clipboard history on, it
contains the file paths you copy (except password-manager private copies). Set `QWIKVAL_HOME` to use another folder.
Unexpected errors are written to `crash.log` in the same folder.

Closing the window with × or Esc does not quit qwikval: it keeps running in the tray. Quit it from the tray menu or
from Settings.

## Build
Requires the .NET 10 SDK.

```powershell
.\dev.ps1                       # build + run (stops a running qwikval first)
.\dev.ps1 -DataDir $env:TEMP\q  # test instance with its own data, next to the installed one
.\dev.ps1 -Watch                # rebuild + restart on changes
.\release.ps1                   # tests + single-file exe, setup exe and zip into .\release\
.\release.ps1 -SelfContained    # same, with the .NET runtime inside (~70 MB)
.\bump-version.ps1              # 0.2.0 -> 0.2.1
dotnet test qwikval.slnx
```
