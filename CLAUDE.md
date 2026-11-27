# qwikval – notes for agents

Native Rust (egui/eframe 0.37, Rust 2024) **Windows** tray utility: save chosen values with a global hotkey, then
bring the window up from anywhere with another hotkey, search and copy a value to the clipboard. Lines of watched text
files are searched too (shown with ±N lines of context). Sister project of `c:\_work\mavyex` (same look, same scripts).
User-facing docs are in `README.md`. The user writes Slovak; answer in Slovak, keep code/comments/docs in English.

## Commands
- `cargo build` / `cargo test` (9 tests: search, store, files, hotkey parsing). `.\dev.ps1` (-Release, -Watch),
  `.\bump-version.ps1`, `.\release.ps1 -Bundle exe|zip|all` (outputs to `release\`, git-ignored).
- **Kill the running app before building** (`taskkill /F /IM qwikval.exe`), otherwise the exe is locked.
- `QWIKVAL_HOME=<dir>` makes the app use another data folder – use it for every live test, never the user's
  `%APPDATA%\qwikval`.

## Source map (`src/`)
| File | Role |
|---|---|
| `main.rs` | entry: `--background` (start hidden, used by autostart), single-instance check, eframe options (always on top, no taskbar button) |
| `app.rs` | `App` state and all UI: search box, result list, edit dialog, settings window, tray icon, hotkey + tray handlers, theme/style |
| `store.rs` | persisted state `data.json` (items, watched files, hotkeys, options); atomic save after every change |
| `search.rs` | `Query`: whitespace-separated terms (`"quoted"` = one term), all must be substrings (case-insensitive); `highlights` |
| `files.rs` | `Watcher`: background thread polls mtime/size every 1 s, re-reads changed files (UTF-8/UTF-16 BOM, max 20 MB, binary skipped) |
| `hotkey.rs` | parses `"Win+Alt+V"` style strings into `global_hotkey::HotKey` |
| `win.rs` | Win32: show/hide/foreground, previous-window restore, `SendInput` Ctrl+V, single instance (mutex + `FindWindowW`), autostart (HKCU Run) |
| `icon_draw.rs`, `build.rs` | generated "Q" icon (window, tray, embedded in the exe via build.rs) |

## Architecture rules
- **Hidden window = no frames.** eframe does not call `ui()` while the window is hidden. Everything that must happen
  while hidden runs in the hotkey/tray handlers (main thread, between frames): they call `win::show()` themselves
  and send an `Ev` over the channel; the UI applies it on the next frame. Never rely on `request_repaint` to wake a
  hidden window.
- **Store is `Arc<Mutex<Store>>`.** The UI locks it for the whole frame; the save-hotkey handler uses `try_lock`
  (falls back to `Ev::SaveLater`). Never block on the lock inside a handler.
- Every mutation calls `App::changed()` (bumps `rev` → results are recomputed, `dirty` → saved at the end of the frame).
  `recompute` caches on (query, rev, watcher version).
- **Hiding** always goes through `App::hide()` (clears the query, closes the settings window, `win::hide`). With
  `restore_prev` the window that was active before `win::show()` gets the focus back (needed for Ctrl+Enter paste).
- **Settings** is a separate OS window (`show_viewport_immediate`, always on top). It is drawn from the main window's
  frame, so it is closed whenever the main window hides; hide-on-blur is suspended while it (or a dialog) is open.
- Keyboard in the main window: `handle_keys` consumes list keys before the search box is drawn; the search box keeps
  focus whenever no dialog/settings is open. Delete is **Shift+Del** (plain Del edits the search text).
- The close button only hides (`CancelClose`). Real quit = tray menu / settings "Quit": drops the tray icon
  (thread-local `TRAY`) and `process::exit(0)` – the data is already saved.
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
  **Not exercised yet:** actually pressing the global hotkeys, tray menu/click, copy → focus restore, Ctrl+Enter paste,
  save-hotkey note dialog, autostart registry write.

## Ideas not done
See `ROADMAP.md`.
