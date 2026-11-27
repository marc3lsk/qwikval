# qwikval – notes for agents

Native Rust (egui/eframe 0.37, Rust 2024) **Windows** tray utility: remembers every single-line text copied anywhere
(clipboard history) and values saved with a global hotkey, then
bring the window up from anywhere with another hotkey, search and copy a value to the clipboard. Lines of watched text
files are searched too (shown with ±N lines of context). Sister project of `c:\_work\mavyex` (same look, same scripts).
User-facing docs are in `README.md`. The user writes Slovak; answer in Slovak, keep code/comments/docs in English.

## Commands
- `cargo build` / `cargo test` (12 tests: search, store incl. history trim, files incl. JSON unescape, clipboard single-line filter, hotkey parsing). `.\dev.ps1` (-Release, -Watch),
  `.\bump-version.ps1`, `.\release.ps1 -Bundle exe|setup|zip|all` (outputs to `release\`, git-ignored).
- **Kill the running app before building** (`taskkill /F /IM qwikval.exe`), otherwise the exe is locked.
- `QWIKVAL_HOME=<dir>` makes the app use another data folder – use it for every live test, never the user's
  `%APPDATA%\qwikval`.

## Source map (`src/`)
| File | Role |
|---|---|
| `main.rs` | entry: `--install/--uninstall`, `*_setup.exe` wizard, `--background` (start hidden, used by autostart), single-instance check, eframe options (always on top, no taskbar button) |
| `app.rs` | `App` state and all UI: search box, result list, edit dialog, settings window, tray icon, hotkey + tray handlers, theme/style |
| `store.rs` | persisted state `data.json` (items, watched files, hotkeys, options); atomic save after every change |
| `search.rs` | `Query`: whitespace-separated terms (`"quoted"` = one term), all must be substrings (case-insensitive); `highlights` |
| `files.rs` | `Watcher`: background thread polls mtime/size every 1 s, re-reads changed files (UTF-8/UTF-16 BOM, max 20 MB, binary skipped) |
| `clipwatch.rs` | clipboard history: thread polls `GetClipboardSequenceNumber` (400 ms), stores single-line text (`Store::add_auto`), skips own copies (`own_seq`) and private copies of password managers |
| `hotkey.rs` | parses `"Win+Alt+V"` style strings into `global_hotkey::HotKey` |
| `win.rs` | Win32: show/hide/foreground, previous-window restore, `SendInput` Ctrl+V, single instance (mutex + `FindWindowW`), autostart (HKCU Run) |
| `install.rs` | per-user installer like mavyex's (copy to `%LOCALAPPDATA%\Programs\qwikval`, Apps & features, Start menu, autostart re-pointed to the installed exe; kills other `qwikval.exe` first; no PATH). **Never run on the user's machine / untested** |
| `icon_draw.rs`, `build.rs` | generated "Q" icon (window, tray, embedded in the exe via build.rs) |

## Architecture rules
- **Hidden window = no frames.** eframe does not call `ui()` while the window is hidden. Everything that must happen
  while hidden runs in the hotkey/tray handlers (main thread, between frames): they call `win::show()` themselves
  and send an `Ev` over the channel; the UI applies it on the next frame. Never rely on `request_repaint` to wake a
  hidden window.
- **Store is `Arc<Mutex<Store>>`.** The UI locks it for the whole frame; the save-hotkey handler uses `try_lock`
  (falls back to `Ev::SaveLater`). Never block on the lock inside a handler.
- Every mutation calls `App::changed()` (bumps `rev` → results are recomputed, `dirty` → saved at the end of the frame).
  `recompute` caches on (query, rev, watcher version, clipwatch rev).
- **Hiding** always goes through `App::hide()` (clears the query, closes the settings window, `win::hide`). With
  `restore_prev` the window that was active before `win::show()` gets the focus back (needed for Ctrl+Enter paste).
- **Settings** is a separate OS window (`show_viewport_immediate`, always on top). It is drawn from the main window's
  frame, so it is closed whenever the main window hides; hide-on-blur is suspended while it (or a dialog) is open.
- Keyboard in the main window: `handle_keys` consumes list keys before the search box is drawn; the search box keeps
  focus whenever no dialog/settings is open. Delete is **Shift+Del** (plain Del edits the search text).
- The close button only hides (`CancelClose`). Real quit = tray menu / settings "Quit": drops the tray icon
  (thread-local `TRAY`) and `process::exit(0)` – the data is already saved.
- **Selectable rows:** each row is `ui.scope_builder(UiBuilder::new().sense(Sense::click()))` – the row's click sense
  sits *behind* its labels, so labels (`selectable(true)`) get drags = text selection, and egui's
  `LabelSelectionState` copies on Ctrl+C (the focused search TextEdit ignores Copy without its own selection).
  A press anywhere in the row (also on a label) makes it the current row; a *click* on `row.response.union(labels)`
  copies and hides (a drag on a label is a selection, not a click); the context menu uses the same union. Do not go back to `ui.interact` *after* drawing the row – that covers the labels.
- **JSON files** (`files::is_json`): lines are run through `json_unescape_line` at load time, so display, search,
  Enter-copy and selection-copy all see the unescaped text (`\n` inside a string becomes a real line break).
- Top bar buttons are vector icons (`icon_button`/`Icon`), not font glyphs – glyphs never center well.
- **Clipboard history and item indices:** the UI holds item indices (`Hit::Item(i)`, `Dialog::Edit { idx }`, undo).
  Background code (clip watcher, save-hotkey handler) may only *append* items or update them in place – never remove
  or reorder. Removing happens in the UI thread: `Store::trim_history` (oldest `auto` items without note/pin beyond
  `history_limit`) runs at the start of a frame and only while no dialog is open. `add_value` (explicit save) clears
  `auto`, so explicitly saved values are never trimmed. Copies made by qwikval itself set `clip.own_seq` and are ignored.
- Item rows have a vector × delete button (`x_button`) and an age label (`ago`); list order is pinned first, then
  `max(used, added)` descending.
- Default hotkeys `Win+Alt+V` (show/hide) and `Win+Alt+C` (save clipboard). Do not suggest Ctrl+Alt combos: on Slovak
  layouts Ctrl+Alt = AltGr (AltGr+V types `@`).

## Gotchas / workflow
- Bash tool: heredocs with quotes or backslashes get mangled. For non-trivial edits write a script file with the Write
  tool and run `python -I script.py`, or use Edit.
- egui 0.37: `App::ui(&mut self, ui, frame)`, panels take `ui` (`egui::Panel::bottom(..).show(ui, ..)`),
  `Ui::id` is deprecated (`scope_id`). muda's `MenuEvent::set_event_handler` takes `Option<Arc<dyn Fn>>`;
  tray-icon's `TrayIconEvent::set_event_handler` takes a plain closure. `Modifiers::SUPER` is deprecated → `META` (= Win).
- Live testing: screenshot only the qwikval window (PrintWindow, find it with `FindWindowW(NULL, "qwikval")` –
  in PowerShell pass `[NullString]::Value`, `$null` becomes `""`). Hide-on-blur hides the window as soon as another
  window gets focus, which makes later screenshots black – expected. Temporary demo hooks must be removed (grep `DEMO`).
- Tested live: window rendering (light/dark), file search with context + highlight, live file reload, single-instance
  re-show of a hidden window, settings window, hotkey registration (status "active").
  Mouse/keyboard input cannot be simulated with PostMessage (winit ignores posted mouse messages and reads Ctrl
  from the real keyboard state) – real input tests are up to the user.
  Clipboard history capture was tested live (Set-Clipboard: single lines stored newest first, multi-line skipped).
  **Not exercised yet:** password-manager exclusion flags, mouse text selection + Ctrl+C in the list, actually pressing the global hotkeys, tray menu/click, copy → focus restore, Ctrl+Enter paste,
  save-hotkey note dialog, autostart registry write.

## Ideas not done
See `ROADMAP.md`.
