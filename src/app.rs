//! The whole UI: search box, result list (saved values + matching lines of watched files),
//! edit / settings dialogs, tray icon and global hotkeys.
//!
//! Threading: hotkey and tray handlers run on the main thread *between* frames (from the
//! Win32 message loop) and talk to the UI through `Ev` on a channel. They show the window
//! themselves (`win::show`) because a hidden eframe window gets no `update` calls.

use crate::{
    files::{FileData, Watcher},
    hotkey,
    search::Query,
    store::{Item, Store, ThemeChoice},
    win,
};
use eframe::egui::{
    self, Color32, Context, FontId, Key, Modifiers, Rect, Sense, Stroke, TextFormat, Ui,
    text::LayoutJob, vec2,
};
use global_hotkey::{GlobalHotKeyEvent, GlobalHotKeyManager, HotKeyState, hotkey::HotKey};
use std::{
    cell::RefCell,
    path::PathBuf,
    sync::{
        Arc, Mutex,
        atomic::{AtomicU32, Ordering},
        mpsc,
    },
    time::{Duration, Instant},
};
use tray_icon::{
    MouseButton, MouseButtonState, TrayIcon, TrayIconBuilder, TrayIconEvent,
    menu::{Menu, MenuEvent, MenuItem, PredefinedMenuItem},
};

const ACCENT: Color32 = Color32::from_rgb(76, 139, 245);
/// Cap on matching file lines per search (the list stays responsive).
const MAX_FILE_HITS: usize = 300;

thread_local! {
    // TrayIcon is !Send; it lives on the main thread so the Quit handler can drop it
    // (removes the icon from the notification area) before exiting.
    static TRAY: RefCell<Option<TrayIcon>> = const { RefCell::new(None) };
}

/// Messages from hotkey / tray handlers to the UI.
enum Ev {
    /// The window was just shown by a hotkey or the tray: start a fresh search.
    Show,
    /// The save hotkey stored this value (already saved to disk).
    Saved(String),
    /// The save hotkey could not lock the store: add the value in the UI.
    SaveLater(String),
    Settings,
    Toast(String),
}

#[derive(Clone)]
enum Hit {
    Item(usize),
    Line { file: Arc<FileData>, line: usize },
}

enum Dialog {
    Edit {
        /// `None` = new value.
        idx: Option<usize>,
        value: String,
        note: String,
        fresh: bool,
        /// Opened by the save hotkey: closing it hides the window again.
        from_hotkey: bool,
    },
}

/// State of the settings window (text fields not applied yet).
struct Settings {
    show: String,
    save: String,
    new_file: String,
    autostart: bool,
    error: Option<String>,
}

#[derive(Clone, Copy)]
enum Act {
    Copy,
    Paste,
    Edit,
    Pin,
    Delete,
    OpenFile,
    CopyContext,
}

struct Toast {
    text: String,
    until: Instant,
    /// Deleted item that "Undo" puts back.
    undo: Option<(usize, Item)>,
}

pub struct App {
    store: Arc<Mutex<Store>>,
    rx: mpsc::Receiver<Ev>,
    watcher: Watcher,
    clip: crate::clipwatch::ClipWatch,
    hk: Option<GlobalHotKeyManager>,
    hk_keys: [Option<HotKey>; 2],
    hk_ids: [Arc<AtomicU32>; 2],
    hk_errors: [Option<String>; 2],

    query: String,
    hits: Vec<Hit>,
    hit_query: Query,
    truncated: bool,
    /// (query, store revision, watcher version) the hits were computed for.
    computed: Option<(String, u64, u64, u64)>,
    rev: u64,
    dirty: bool,
    cursor: usize,
    scroll_to_cursor: bool,
    dialog: Option<Dialog>,
    settings: Option<Settings>,
    toast: Option<Toast>,
    was_focused: bool,
    /// No hide-on-blur before this (file dialogs, freshly shown window).
    blur_grace: Instant,
    applied_theme: Option<ThemeChoice>,
}

impl App {
    pub fn new(cc: &eframe::CreationContext<'_>, background: bool) -> Self {
        setup_style(&cc.egui_ctx);
        if let Some(h) = main_hwnd(cc) {
            win::set_main(h);
        }
        let store = Arc::new(Mutex::new(Store::load()));
        let (tx, rx) = mpsc::channel::<Ev>();
        let ctx = cc.egui_ctx.clone();

        let paths: Vec<PathBuf> = store
            .lock()
            .unwrap()
            .files
            .iter()
            .map(PathBuf::from)
            .collect();
        let watcher = Watcher::start(paths, ctx.clone());
        let clip = crate::clipwatch::ClipWatch::start(store.clone(), ctx.clone());

        let hk_ids = [
            Arc::new(AtomicU32::new(u32::MAX)),
            Arc::new(AtomicU32::new(u32::MAX)),
        ];
        {
            let (store, tx, ctx, ids) = (store.clone(), tx.clone(), ctx.clone(), hk_ids.clone());
            GlobalHotKeyEvent::set_event_handler(Some(move |e: GlobalHotKeyEvent| {
                if e.state() != HotKeyState::Pressed {
                    return;
                }
                if e.id() == ids[0].load(Ordering::Relaxed) {
                    if win::is_active() {
                        win::hide(true);
                    } else {
                        win::show();
                        let _ = tx.send(Ev::Show);
                    }
                } else if e.id() == ids[1].load(Ordering::Relaxed) {
                    on_save_hotkey(&store, &tx);
                }
                ctx.request_repaint();
            }));
        }

        let tray_err = build_tray(tx.clone(), ctx.clone()).err();

        let mut app = App {
            store,
            rx,
            watcher,
            clip,
            hk: None,
            hk_keys: [None, None],
            hk_ids,
            hk_errors: [None, None],
            query: String::new(),
            hits: vec![],
            hit_query: Query::default(),
            truncated: false,
            computed: None,
            rev: 0,
            dirty: false,
            cursor: 0,
            scroll_to_cursor: false,
            dialog: None,
            settings: None,
            toast: None,
            was_focused: false,
            blur_grace: Instant::now() + Duration::from_millis(800),
            applied_theme: None,
        };
        match GlobalHotKeyManager::new() {
            Ok(m) => app.hk = Some(m),
            Err(e) => app.hk_errors = [Some(format!("hotkeys unavailable: {e}")), None],
        }
        let (show, save) = {
            let st = app.store.lock().unwrap();
            (st.hotkey_show.clone(), st.hotkey_save.clone())
        };
        app.register_hotkeys(&show, &save);
        if let Some(e) = tray_err {
            app.toast(format!("Tray icon failed: {e}"));
        }
        if !background {
            app.blur_grace = Instant::now() + Duration::from_millis(1500);
        }
        app
    }

    fn toast(&mut self, text: impl Into<String>) {
        self.toast = Some(Toast {
            text: text.into(),
            until: Instant::now() + Duration::from_secs(4),
            undo: None,
        });
    }

    /// (Re)registers both global hotkeys; errors end up in `hk_errors` (shown in the status bar / settings).
    fn register_hotkeys(&mut self, show: &str, save: &str) {
        let Some(m) = &self.hk else { return };
        for k in self.hk_keys.iter_mut() {
            if let Some(k) = k.take() {
                let _ = m.unregister(k);
            }
        }
        for (i, s) in [show, save].into_iter().enumerate() {
            self.hk_ids[i].store(u32::MAX, Ordering::Relaxed);
            self.hk_errors[i] = None;
            if s.trim().is_empty() {
                continue; // disabled
            }
            match hotkey::parse(s) {
                Err(e) => self.hk_errors[i] = Some(e),
                Ok(k) => match m.register(k) {
                    Ok(()) => {
                        self.hk_ids[i].store(k.id(), Ordering::Relaxed);
                        self.hk_keys[i] = Some(k);
                    }
                    Err(e) => self.hk_errors[i] = Some(format!("{s}: {e} (used by another app?)")),
                },
            }
        }
    }

    fn hide(&mut self, restore_prev: bool) {
        self.query.clear();
        self.cursor = 0;
        self.was_focused = false;
        self.settings = None;
        win::hide(restore_prev);
    }

    fn recompute(&mut self, st: &Store) {
        let key = (
            self.query.clone(),
            self.rev,
            self.watcher.version.load(Ordering::Relaxed),
            self.clip.rev.load(Ordering::Relaxed),
        );
        if self.computed.as_ref() == Some(&key) {
            return;
        }
        let q = Query::parse(&self.query);
        let mut idx: Vec<usize> = (0..st.items.len())
            .filter(|&i| {
                let it = &st.items[i];
                q.is_empty()
                    || q.matches_lower(&format!(
                        "{}\n{}",
                        it.value.to_lowercase(),
                        it.note.to_lowercase()
                    ))
            })
            .collect();
        idx.sort_by(|&a, &b| {
            let (x, y) = (&st.items[a], &st.items[b]);
            y.pinned
                .cmp(&x.pinned)
                .then(y.used.max(y.added).cmp(&x.used.max(x.added)))
        });
        let mut hits: Vec<Hit> = idx.into_iter().map(Hit::Item).collect();
        self.truncated = false;
        if !q.is_empty() {
            let order: Vec<PathBuf> = st.files.iter().map(PathBuf::from).collect();
            let mut n = 0;
            'files: for f in self.watcher.snapshot(&order) {
                for (i, l) in f.lower.iter().enumerate() {
                    if q.matches_lower(l) {
                        if n == MAX_FILE_HITS {
                            self.truncated = true;
                            break 'files;
                        }
                        hits.push(Hit::Line {
                            file: f.clone(),
                            line: i,
                        });
                        n += 1;
                    }
                }
            }
        }
        if self.computed.as_ref().is_none_or(|c| c.0 != key.0) {
            self.cursor = 0; // new query: back to the best match
        }
        self.cursor = self.cursor.min(hits.len().saturating_sub(1));
        self.hits = hits;
        self.hit_query = q;
        self.computed = Some(key);
    }

    fn changed(&mut self) {
        self.rev += 1;
        self.dirty = true;
    }

    fn act(&mut self, st: &mut Store, n: usize, act: Act) {
        let Some(hit) = self.hits.get(n).cloned() else {
            return;
        };
        self.cursor = n;
        match (act, hit) {
            (Act::Copy | Act::Paste, hit) => {
                let text = match &hit {
                    Hit::Item(i) => {
                        st.mark_used(*i);
                        self.changed();
                        st.items[*i].value.clone()
                    }
                    Hit::Line { file, line } => file.lines[*line].trim().to_string(),
                };
                self.copy_and_hide(text, matches!(act, Act::Paste));
            }
            (Act::CopyContext, Hit::Line { file, line }) => {
                let (a, b) = context_range(&file, line, st.context);
                self.copy_and_hide(file.lines[a..b].join("\r\n"), false);
            }
            (Act::Edit, Hit::Item(i)) => {
                let it = &st.items[i];
                self.dialog = Some(Dialog::Edit {
                    idx: Some(i),
                    value: it.value.clone(),
                    note: it.note.clone(),
                    fresh: true,
                    from_hotkey: false,
                });
            }
            (Act::Pin, Hit::Item(i)) => {
                st.items[i].pinned = !st.items[i].pinned;
                self.changed();
            }
            (Act::Delete, Hit::Item(i)) => {
                let it = st.items.remove(i);
                self.changed();
                let label = one_line(
                    if it.note.is_empty() {
                        &it.value
                    } else {
                        &it.note
                    },
                    40,
                );
                self.toast = Some(Toast {
                    text: format!("Deleted \"{label}\""),
                    until: Instant::now() + Duration::from_secs(8),
                    undo: Some((i, it)),
                });
            }
            (Act::OpenFile, Hit::Line { file, .. }) => {
                self.blur_grace = Instant::now() + Duration::from_secs(2);
                if let Err(e) = open::that_detached(&file.path) {
                    self.toast(format!("Cannot open {}: {e}", file.path.display()));
                }
            }
            _ => {}
        }
    }

    fn copy_and_hide(&mut self, text: String, paste: bool) {
        match arboard::Clipboard::new().and_then(|mut c| c.set_text(text)) {
            Ok(()) => {
                self.clip.own_seq.store(crate::clipwatch::seq(), Ordering::Relaxed);
                self.hide(true);
                if paste {
                    win::send_paste();
                }
            }
            Err(e) => self.toast(format!("Clipboard error: {e}")),
        }
    }

    fn handle_events(&mut self, st: &mut Store) {
        while let Ok(ev) = self.rx.try_recv() {
            match ev {
                Ev::Show => {
                    self.query.clear();
                    self.cursor = 0;
                    self.scroll_to_cursor = true;
                    self.blur_grace = Instant::now() + Duration::from_millis(400);
                }
                Ev::Saved(v) | Ev::SaveLater(v) => {
                    let i = match st.items.iter().position(|it| it.value == v) {
                        Some(i) => i,
                        None => {
                            self.dirty = true;
                            st.add_value(v, String::new())
                        }
                    };
                    self.rev += 1;
                    if st.note_on_save && win::is_visible() {
                        let it = &st.items[i];
                        self.dialog = Some(Dialog::Edit {
                            idx: Some(i),
                            value: it.value.clone(),
                            note: it.note.clone(),
                            fresh: true,
                            from_hotkey: true,
                        });
                        self.blur_grace = Instant::now() + Duration::from_millis(400);
                    } else {
                        self.toast("Value saved");
                    }
                }
                Ev::Settings => self.open_settings(st),
                Ev::Toast(t) => self.toast(t),
            }
        }
    }

    fn open_settings(&mut self, st: &Store) {
        self.settings = Some(Settings {
            show: st.hotkey_show.clone(),
            save: st.hotkey_save.clone(),
            new_file: String::new(),
            autostart: win::autostart_enabled(),
            error: None,
        });
    }

    /// List navigation and actions; consumed before the search box sees the keys.
    fn handle_keys(&mut self, ctx: &Context, st: &mut Store) {
        let n = self.hits.len();
        let mut act: Option<Act> = None;
        ctx.input_mut(|i| {
            let mut mv = |d: isize| {
                if n > 0 {
                    self.cursor = (self.cursor as isize + d).clamp(0, n as isize - 1) as usize;
                    self.scroll_to_cursor = true;
                }
            };
            if i.consume_key(Modifiers::NONE, Key::ArrowDown) {
                mv(1);
            }
            if i.consume_key(Modifiers::NONE, Key::ArrowUp) {
                mv(-1);
            }
            if i.consume_key(Modifiers::NONE, Key::PageDown) {
                mv(8);
            }
            if i.consume_key(Modifiers::NONE, Key::PageUp) {
                mv(-8);
            }
            if i.consume_key(Modifiers::COMMAND, Key::Enter) {
                act = Some(Act::Paste);
            } else if i.consume_key(Modifiers::SHIFT, Key::Enter) {
                act = Some(Act::CopyContext);
            } else if i.consume_key(Modifiers::NONE, Key::Enter) {
                act = Some(Act::Copy);
            }
            if i.consume_key(Modifiers::SHIFT, Key::Delete) {
                act = Some(Act::Delete);
            }
            if i.consume_key(Modifiers::NONE, Key::F2) {
                act = Some(Act::Edit);
            }
            if i.consume_key(Modifiers::NONE, Key::F4) {
                act = Some(Act::OpenFile);
            }
            if i.consume_key(Modifiers::COMMAND, Key::P) {
                act = Some(Act::Pin);
            }
        });
        if let Some(a) = act {
            self.act(st, self.cursor, a);
        }
        if ctx.input_mut(|i| i.consume_key(Modifiers::COMMAND, Key::N)) {
            let clip = arboard::Clipboard::new()
                .and_then(|mut c| c.get_text())
                .unwrap_or_default();
            self.dialog = Some(Dialog::Edit {
                idx: None,
                value: clip,
                note: String::new(),
                fresh: true,
                from_hotkey: false,
            });
        }
        if ctx.input_mut(|i| i.consume_key(Modifiers::COMMAND, Key::Comma)) {
            self.open_settings(st);
        }
        if ctx.input_mut(|i| i.consume_key(Modifiers::NONE, Key::Escape)) {
            if self.query.is_empty() {
                self.hide(true);
            } else {
                self.query.clear();
            }
        }
    }

    fn ui_top(&mut self, ui: &mut Ui, st: &mut Store) {
        ui.add_space(8.0);
        ui.horizontal(|ui| {
            let btn_w = 3.0 * 38.0 + ui.spacing().item_spacing.x * 3.0;
            let hint = if st.items.is_empty() && st.files.is_empty() {
                "Search…  (nothing saved yet – see below)"
            } else {
                "Search values and files…"
            };
            let out = egui::TextEdit::singleline(&mut self.query)
                .font(FontId::proportional(18.0))
                .hint_text(hint)
                .margin(vec2(10.0, 7.0))
                .desired_width(ui.available_width() - btn_w)
                .show(ui);
            if self.dialog.is_none() && self.settings.is_none() && !out.response.has_focus() {
                out.response.request_focus();
            }
            let h = out.response.rect.height();
            if icon_button(ui, Icon::Plus, h).on_hover_text("New value (Ctrl+N)").clicked() {
                self.dialog = Some(Dialog::Edit {
                    idx: None,
                    value: String::new(),
                    note: String::new(),
                    fresh: true,
                    from_hotkey: false,
                });
            }
            if icon_button(ui, Icon::Gear, h).on_hover_text("Settings: hotkeys, watched files (Ctrl+,)").clicked() {
                self.open_settings(st);
            }
            // System -> Light -> Dark -> System
            let (icon, name, next) = match st.theme {
                ThemeChoice::System => (Icon::System, "System", ThemeChoice::Light),
                ThemeChoice::Light => (Icon::Sun, "Light", ThemeChoice::Dark),
                ThemeChoice::Dark => (Icon::Moon, "Dark", ThemeChoice::System),
            };
            if icon_button(ui, icon, h).on_hover_text(format!("Theme: {name} (click to switch)")).clicked() {
                st.theme = next;
                self.changed();
            }
        });
        ui.add_space(6.0);
    }

    fn ui_status(&mut self, ui: &mut Ui, st: &mut Store) {
        ui.horizontal(|ui| {
            let mut undo = None;
            if let Some(t) = &mut self.toast {
                if Instant::now() > t.until {
                    self.toast = None;
                } else {
                    ui.label(egui::RichText::new(&t.text).color(ACCENT));
                    if t.undo.is_some() && ui.small_button("Undo").clicked() {
                        undo = t.undo.take();
                    }
                    ui.ctx().request_repaint_after(Duration::from_millis(250));
                }
            }
            if let Some((i, it)) = undo {
                st.items.insert(i.min(st.items.len()), it);
                self.changed();
                self.toast = None;
            }
            if self.toast.is_none() {
                if let Some(e) = self.hk_errors.iter().flatten().next() {
                    ui.colored_label(ui.visuals().error_fg_color, e).on_hover_text("Fix it in Settings (⚙)");
                } else {
                    let items = self.hits.iter().filter(|h| matches!(h, Hit::Item(_))).count();
                    let lines = self.hits.len() - items;
                    let mut s = format!("{items} values");
                    if !self.hit_query.is_empty() {
                        s += &format!(" · {lines}{} file lines", if self.truncated { "+" } else { "" });
                    }
                    ui.weak(s);
                }
            }
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                ui.weak("Enter copy · Ctrl+Enter paste · F2 edit · Ctrl+P pin · Shift+Del delete · Esc hide");
            });
        });
    }

    fn ui_list(&mut self, ui: &mut Ui, st: &mut Store) {
        if self.hits.is_empty() {
            ui.add_space(30.0);
            ui.vertical_centered(|ui| {
                if !self.hit_query.is_empty() {
                    ui.weak("No match.");
                } else {
                    ui.label("No values yet.");
                    ui.add_space(6.0);
                    ui.weak(format!(
                        "Copy something anywhere and press {} to save it,",
                        st.hotkey_save
                    ));
                    ui.weak("or click + to add a value by hand.");
                    ui.weak(format!(
                        "{} shows this window from anywhere.",
                        st.hotkey_show
                    ));
                    ui.add_space(6.0);
                    ui.weak("Lines of watched text files (⚙ Settings) are searched too.");
                }
            });
            return;
        }
        let dark = ui.visuals().dark_mode;
        let hl = Hl {
            fg: if dark {
                Color32::from_rgb(255, 196, 92)
            } else {
                Color32::from_rgb(176, 84, 0)
            },
            bg: if dark {
                Color32::from_rgba_unmultiplied(255, 196, 92, 28)
            } else {
                Color32::from_rgba_unmultiplied(255, 160, 40, 45)
            },
        };
        let mut pending: Option<(usize, Act)> = None;
        let scroll = std::mem::take(&mut self.scroll_to_cursor);
        let ctx_lines = st.context;
        egui::ScrollArea::vertical()
            .auto_shrink([false, false])
            .show(ui, |ui| {
                ui.spacing_mut().item_spacing.y = 4.0;
                let mut prev_file: Option<PathBuf> = None;
                for (n, hit) in self.hits.iter().enumerate() {
                    if let Hit::Line { file, .. } = hit {
                        if prev_file.as_ref() != Some(&file.path) {
                            ui.add_space(6.0);
                            ui.horizontal(|ui| {
                                ui.label(egui::RichText::new(file.name()).strong().size(12.5));
                                ui.weak(
                                    egui::RichText::new(
                                        file.path
                                            .parent()
                                            .map(|p| p.display().to_string())
                                            .unwrap_or_default(),
                                    )
                                    .size(11.5),
                                );
                            });
                            prev_file = Some(file.path.clone());
                        }
                    }
                    let selected = n == self.cursor;
                    let fill = if selected {
                        ACCENT.gamma_multiply(if dark { 0.32 } else { 0.22 })
                    } else {
                        tint(dark, 7)
                    };
                    let frame = egui::Frame::new()
                        .fill(fill)
                        .corner_radius(egui::CornerRadius::same(6))
                        .inner_margin(egui::Margin::symmetric(10, 6));
                    // The row's own click sense sits *behind* its labels (UiBuilder::sense), so the
                    // labels stay selectable (drag to select text, Ctrl+C copies it).
                    let row = ui.scope_builder(
                        egui::UiBuilder::new().id_salt(("row", n)).sense(Sense::click()),
                        |ui| {
                            frame
                                .show(ui, |ui| {
                                    ui.set_width(ui.available_width());
                                    match hit {
                                        Hit::Item(i) => {
                                            let (r, del) = item_row(ui, &st.items[*i], &self.hit_query, hl);
                                            if del {
                                                pending = Some((n, Act::Delete));
                                            }
                                            r
                                        }
                                        Hit::Line { file, line } => {
                                            line_row(ui, file, *line, ctx_lines, &self.hit_query, hl)
                                        }
                                    }
                                })
                                .inner
                        },
                    );
                    let resp = row.response;
                    // Pressing on a label is taken by the label: still make the row current.
                    let (pressed, hover) = ui.input(|i| (i.pointer.primary_pressed() || i.pointer.secondary_pressed(), i.pointer.hover_pos()));
                    let over = hover.is_some_and(|p| resp.rect.contains(p) && ui.clip_rect().contains(p));
                    if over && !selected {
                        ui.painter().rect_filled(resp.rect, 6.0, tint(dark, 8));
                    }
                    if selected {
                        ui.painter().rect_stroke(
                            resp.rect,
                            6.0,
                            Stroke::new(1.0, ACCENT.gamma_multiply(0.8)),
                            egui::StrokeKind::Inside,
                        );
                        if scroll {
                            resp.scroll_to_me(None);
                        }
                    }
                    if pressed && over {
                        self.cursor = n;
                    }
                    // A plain click (row background or text) copies and hides; dragging over the text
                    // selects it instead (no click), and the × button is its own widget on top.
                    let all = resp.union(row.inner);
                    if all.clicked() && pending.is_none() {
                        pending = Some((n, Act::Copy));
                    }
                    let is_item = matches!(hit, Hit::Item(_));
                    all.context_menu(|ui| {
                        let mut item = |ui: &mut Ui, label: &str, a: Act| {
                            if ui.button(label).clicked() {
                                pending = Some((n, a));
                                ui.close();
                            }
                        };
                        if is_item {
                            item(ui, "Copy  (Enter)", Act::Copy);
                            item(ui, "Copy and paste  (Ctrl+Enter)", Act::Paste);
                            item(ui, "Edit…  (F2)", Act::Edit);
                            item(ui, "Pin / unpin  (Ctrl+P)", Act::Pin);
                            item(ui, "Delete  (Shift+Del)", Act::Delete);
                        } else {
                            item(ui, "Copy line  (Enter)", Act::Copy);
                            item(ui, "Copy and paste line  (Ctrl+Enter)", Act::Paste);
                            item(ui, "Copy shown lines  (Shift+Enter)", Act::CopyContext);
                            item(ui, "Open file  (F4)", Act::OpenFile);
                        }
                    });
                }
                if self.truncated {
                    ui.add_space(4.0);
                    ui.weak(format!(
                        "Only the first {MAX_FILE_HITS} file lines are shown – refine the search."
                    ));
                }
            });
        if let Some((n, a)) = pending {
            self.act(st, n, a);
        }
    }

    fn ui_dialog(&mut self, ctx: &Context, st: &mut Store) {
        let Some(mut dlg) = self.dialog.take() else {
            return;
        };
        let esc = ctx.input_mut(|i| i.consume_key(Modifiers::NONE, Key::Escape));
        let mut close = esc;
        let mut hide_after = false;
        let title = match &dlg {
            Dialog::Edit { idx: None, .. } => "New value",
            Dialog::Edit { .. } => "Edit value",
        };
        egui::Window::new(title)
            .collapsible(false)
            .resizable(false)
            .anchor(egui::Align2::CENTER_CENTER, [0.0, -20.0])
            .show(ctx, |ui| {
                ui.spacing_mut().button_padding = vec2(16.0, 6.0);
                ui.spacing_mut().item_spacing = vec2(8.0, 6.0);
                match &mut dlg {
                    Dialog::Edit { idx, value, note, fresh, from_hotkey } => {
                        ui.set_width(460.0);
                        if *from_hotkey {
                            ui.weak("Saved from the clipboard. Add a note so you can find it later (optional).");
                        }
                        ui.label("Value");
                        ui.add(egui::TextEdit::multiline(value).desired_rows(3).desired_width(f32::INFINITY).font(egui::TextStyle::Monospace));
                        ui.label("Note (searched too)");
                        let mut out = egui::TextEdit::singleline(note).desired_width(f32::INFINITY).hint_text("e.g. prod API key").show(ui);
                        if *fresh {
                            out.response.request_focus();
                            let end = note.chars().count();
                            out.state.cursor.set_char_range(Some(egui::text::CCursorRange::two(egui::text::CCursor::new(0), egui::text::CCursor::new(end))));
                            out.state.store(ctx, out.response.id);
                            *fresh = false;
                        }
                        let enter_in_note = out.response.lost_focus() && ui.input(|i| i.key_pressed(Key::Enter));
                        let ctrl_enter = ui.input_mut(|i| i.consume_key(Modifiers::COMMAND, Key::Enter));
                        ui.add_space(4.0);
                        let mut ok = enter_in_note || ctrl_enter;
                        ui.horizontal(|ui| {
                            let b = ui.add(egui::Button::new("Save").fill(ACCENT.gamma_multiply(0.75)));
                            accent_hover(ui, &b);
                            ok |= b.clicked();
                            close |= ui.button("Cancel").clicked();
                            ui.weak("Enter in note / Ctrl+Enter saves");
                        });
                        if ok {
                            if value.trim().is_empty() {
                                if let Some(i) = *idx {
                                    if i < st.items.len() {
                                        st.items.remove(i);
                                    }
                                }
                            } else {
                                match *idx {
                                    Some(i) if i < st.items.len() => {
                                        st.items[i].value = value.clone();
                                        st.items[i].note = note.trim().to_string();
                                    }
                                    _ => {
                                        let i = st.add_value(value.clone(), note.trim().to_string());
                                        st.items[i].note = note.trim().to_string();
                                    }
                                }
                            }
                            self.changed();
                            close = true;
                        }
                        if close && *from_hotkey {
                            hide_after = true;
                        }
                    }
                }
            });
        if !close {
            self.dialog = Some(dlg);
        } else if hide_after {
            self.hide(true);
        }
    }

    fn settings_body(&mut self, ui: &mut Ui, st: &mut Store, set: &mut Settings, close: &mut bool) {
        ui.spacing_mut().button_padding = vec2(12.0, 4.0);
        ui.spacing_mut().item_spacing = vec2(8.0, 6.0);
        ui.strong("Global hotkeys");
        egui::Grid::new("hk")
            .num_columns(3)
            .spacing(vec2(10.0, 6.0))
            .show(ui, |ui| {
                for (i, (label, s)) in [
                    ("Show / hide", &mut set.show as &mut String),
                    ("Save clipboard", &mut set.save),
                ]
                .into_iter()
                .enumerate()
                {
                    ui.label(label);
                    ui.add_sized([200.0, 24.0], egui::TextEdit::singleline(s));
                    match &self.hk_errors[i] {
                        Some(e) => ui.colored_label(ui.visuals().error_fg_color, e),
                        None if self.hk_keys[i].is_some() => ui.weak("✔ active"),
                        None => ui.weak("off"),
                    };
                    ui.end_row();
                }
            });
        ui.horizontal(|ui| {
            if ui.button("Apply hotkeys").clicked() {
                self.register_hotkeys(&set.show.clone(), &set.save.clone());
                st.hotkey_show = set.show.trim().to_string();
                st.hotkey_save = set.save.trim().to_string();
                self.changed();
            }
            ui.weak("e.g. Win+Alt+V, Ctrl+Shift+F12. Avoid Ctrl+Alt (= AltGr).");
        });

        ui.separator();
        ui.strong("Watched files");
        ui.weak("Lines of these text files are searched; changes are picked up automatically.");
        let mut remove = None;
        let order: Vec<PathBuf> = st.files.iter().map(PathBuf::from).collect();
        let loaded = self.watcher.snapshot(&order);
        egui::ScrollArea::vertical()
            .max_height(180.0)
            .show(ui, |ui| {
                for (i, f) in st.files.iter().enumerate() {
                    ui.horizontal(|ui| {
                        if ui
                            .small_button("✕")
                            .on_hover_text("Stop watching")
                            .clicked()
                        {
                            remove = Some(i);
                        }
                        // status first, so a long path is truncated instead of pushing it out of view
                        match loaded.iter().find(|d| d.path == PathBuf::from(f)) {
                            Some(d) => match &d.error {
                                Some(e) => ui.colored_label(ui.visuals().error_fg_color, e),
                                None => ui.weak(format!("{} lines", d.lines.len())),
                            },
                            None => ui.weak("loading…"),
                        };
                        ui.add(egui::Label::new(f).truncate()).on_hover_text(f);
                    });
                }
            });
        let mut add: Option<String> = None;
        ui.horizontal(|ui| {
            let r = ui.add(
                egui::TextEdit::singleline(&mut set.new_file)
                    .desired_width(330.0)
                    .hint_text(r"C:\path\to\file.txt"),
            );
            if ui.button("Add").clicked()
                || (r.lost_focus() && ui.input(|i| i.key_pressed(Key::Enter)))
            {
                add = Some(set.new_file.trim().trim_matches('"').to_string());
            }
            if ui.button("Browse…").clicked() {
                if let Some(p) = rfd::FileDialog::new().set_title("Watch file").pick_file() {
                    add = Some(p.display().to_string());
                }
                self.blur_grace = Instant::now() + Duration::from_secs(1);
            }
        });
        if let Some(p) = add.filter(|p| !p.is_empty()) {
            let pb = PathBuf::from(&p);
            if !pb.is_file() {
                set.error = Some(format!("Not a file: {p}"));
            } else if !st.files.iter().any(|f| PathBuf::from(f) == pb) {
                st.files.push(p);
                set.new_file.clear();
                set.error = None;
                self.changed();
            }
        }
        if let Some(i) = remove {
            st.files.remove(i);
            self.changed();
        }
        if let Some(e) = &set.error {
            ui.colored_label(ui.visuals().error_fg_color, e.as_str());
        }
        if add_or_remove_changed(&order, &st.files) {
            self.watcher
                .set_paths(st.files.iter().map(PathBuf::from).collect());
        }

        ui.separator();
        ui.strong("Options");
        if ui
            .checkbox(&mut st.hide_on_blur, "Hide the window when it loses focus")
            .changed()
        {
            self.changed();
        }
        if ui
            .checkbox(
                &mut st.note_on_save,
                "After the save hotkey, ask for a note",
            )
            .changed()
        {
            self.changed();
        }
        ui.horizontal(|ui| {
            if ui.checkbox(&mut st.capture_clipboard, "Remember every copied single-line text, keep the last").changed() {
                self.changed();
            }
            if ui.add(egui::DragValue::new(&mut st.history_limit).range(10..=5000)).changed() {
                self.changed();
            }
        });
        ui.weak("Values with a note or a pin are always kept. Password managers' private copies are skipped.");
        if ui
            .checkbox(&mut set.autostart, "Start with Windows (in the background)")
            .changed()
        {
            if let Err(e) = win::set_autostart(set.autostart) {
                set.error = Some(format!("Autostart: {e}"));
                set.autostart = win::autostart_enabled();
            }
        }
        ui.horizontal(|ui| {
            ui.label("Lines around a file match");
            if ui
                .add(egui::DragValue::new(&mut st.context).range(0..=10))
                .changed()
            {
                self.changed();
            }
        });
        ui.horizontal(|ui| {
            ui.label("Theme");
            for (t, name) in [
                (ThemeChoice::System, "System"),
                (ThemeChoice::Light, "Light"),
                (ThemeChoice::Dark, "Dark"),
            ] {
                if ui.selectable_label(st.theme == t, name).clicked() {
                    st.theme = t;
                    self.changed();
                }
            }
        });
        let data = crate::store::data_dir()
            .join("data.json")
            .display()
            .to_string();
        ui.add(egui::Label::new(egui::RichText::new(format!("Data: {data}")).weak()).truncate())
            .on_hover_text(&data);
        ui.add_space(4.0);
        ui.horizontal(|ui| {
            *close |= ui.button("Close").clicked();
            if ui.button("Quit qwikval").clicked() {
                quit();
            }
        });
    }

    /// Settings live in their own OS window (like mavyex's Operations window). It is drawn from the main
    /// window's frame, so it is closed whenever the main window hides (a hidden window gets no frames).
    fn ui_settings(&mut self, ctx: &Context, st: &mut Store) {
        let Some(mut set) = self.settings.take() else {
            return;
        };
        let mut builder = egui::ViewportBuilder::default()
            .with_title("qwikval – Settings")
            .with_inner_size([600.0, 600.0])
            .with_min_inner_size([480.0, 380.0])
            .with_always_on_top()
            .with_icon(egui::IconData {
                rgba: crate::icon_draw::render_icon(64),
                width: 64,
                height: 64,
            });
        if let Some(r) = ctx.input(|i| i.viewport().outer_rect) {
            builder = builder.with_position(r.min + vec2(40.0, 40.0));
        }
        let mut close = false;
        ctx.show_viewport_immediate(
            egui::ViewportId::from_hash_of("qwikval-settings"),
            builder,
            |ui, class| {
                if ui.ctx().input_mut(|i| {
                    i.viewport().close_requested() || i.consume_key(Modifiers::NONE, Key::Escape)
                }) {
                    close = true;
                    return;
                }
                if class == egui::ViewportClass::EmbeddedWindow {
                    egui::Window::new("Settings")
                        .collapsible(false)
                        .show(ui.ctx(), |ui| {
                            self.settings_body(ui, st, &mut set, &mut close)
                        });
                } else {
                    egui::CentralPanel::default().show(ui, |ui| {
                        egui::ScrollArea::vertical()
                            .auto_shrink([false, false])
                            .show(ui, |ui| self.settings_body(ui, st, &mut set, &mut close));
                    });
                }
            },
        );
        if !close {
            self.settings = Some(set);
        }
    }
}

fn add_or_remove_changed(before: &[PathBuf], now: &[String]) -> bool {
    before.len() != now.len() || before.iter().zip(now).any(|(a, b)| *a != PathBuf::from(b))
}

impl eframe::App for App {
    fn ui(&mut self, ui: &mut Ui, _frame: &mut eframe::Frame) {
        let ctx = ui.ctx().clone();
        let store = self.store.clone();
        let mut st = store.lock().unwrap();

        if self.applied_theme != Some(st.theme) {
            ctx.set_theme(match st.theme {
                ThemeChoice::System => egui::ThemePreference::System,
                ThemeChoice::Light => egui::ThemePreference::Light,
                ThemeChoice::Dark => egui::ThemePreference::Dark,
            });
            self.applied_theme = Some(st.theme);
        }
        self.handle_events(&mut st);
        if self.dialog.is_none() && st.trim_history() {
            self.changed();
        }

        // Ctrl+C with selected text in the list: egui copies it itself (the search box ignores
        // Copy when it has no selection); just confirm it.
        if ctx.input(|i| i.events.iter().any(|e| matches!(e, egui::Event::Copy)))
            && ctx.plugin::<egui::text_selection::LabelSelectionState>().lock().has_selection()
        {
            self.toast("Selection copied");
        }

        // The close button only hides: qwikval keeps running in the tray.
        if ctx.input(|i| i.viewport().close_requested()) {
            ctx.send_viewport_cmd(egui::ViewportCommand::CancelClose);
            self.hide(false);
        }
        let focused = ctx.input(|i| i.viewport().focused).unwrap_or(true);
        if self.was_focused
            && !focused
            && st.hide_on_blur
            && self.dialog.is_none()
            && self.settings.is_none()
            && Instant::now() > self.blur_grace
            && win::is_visible()
        {
            self.hide(false);
        }
        self.was_focused = focused;

        self.recompute(&st);
        if self.dialog.is_none() {
            self.handle_keys(&ctx, &mut st);
        }

        egui::Panel::bottom("status").show(ui, |ui| self.ui_status(ui, &mut st));
        egui::CentralPanel::default().show(ui, |ui| {
            self.ui_top(ui, &mut st);
            self.recompute(&st);
            self.ui_list(ui, &mut st);
        });
        self.ui_dialog(&ctx, &mut st);
        self.ui_settings(&ctx, &mut st);

        if self.dirty {
            self.dirty = false;
            if let Err(e) = st.save() {
                self.toast(format!("Saving failed: {e}"));
            }
        }
    }
}

// ------------------------------------------------------------------ icon buttons

#[derive(Clone, Copy)]
enum Icon {
    Plus,
    Gear,
    System,
    Sun,
    Moon,
}

/// Square button with a vector icon: exactly centered, unlike font glyphs.
fn icon_button(ui: &mut Ui, icon: Icon, size: f32) -> egui::Response {
    let (rect, resp) = ui.allocate_exact_size(vec2(size, size), Sense::click());
    let vis = ui.style().interact(&resp).clone();
    let p = ui.painter();
    p.rect_filled(rect, 6.0, vis.weak_bg_fill);
    let c = rect.center();
    let col = vis.fg_stroke.color;
    let thin = Stroke::new(1.6, col);
    let dir = |k: usize, n: usize| {
        let a = k as f32 * std::f32::consts::TAU / n as f32;
        vec2(a.cos(), a.sin())
    };
    match icon {
        Icon::Plus => {
            p.line_segment([c - vec2(7.0, 0.0), c + vec2(7.0, 0.0)], Stroke::new(1.8, col));
            p.line_segment([c - vec2(0.0, 7.0), c + vec2(0.0, 7.0)], Stroke::new(1.8, col));
        }
        Icon::Gear => {
            for k in 0..8 {
                p.line_segment([c + dir(k, 8) * 5.5, c + dir(k, 8) * 8.6], Stroke::new(2.8, col));
            }
            p.circle_stroke(c, 5.6, Stroke::new(2.0, col));
            p.circle_stroke(c, 2.0, Stroke::new(1.4, col));
        }
        Icon::Sun => {
            p.circle_filled(c, 3.8, col);
            for k in 0..8 {
                p.line_segment([c + dir(k, 8) * 6.2, c + dir(k, 8) * 8.6], thin);
            }
        }
        Icon::Moon => {
            p.circle_filled(c, 7.5, col);
            p.circle_filled(c + vec2(3.6, -3.0), 6.2, vis.weak_bg_fill);
        }
        Icon::System => {
            p.circle_stroke(c, 7.0, thin);
            // left half filled: half disc as a convex polygon
            let pts: Vec<egui::Pos2> = (0..=24)
                .map(|k| {
                    let a = std::f32::consts::FRAC_PI_2 + k as f32 * std::f32::consts::PI / 24.0;
                    c + vec2(a.cos(), a.sin()) * 7.0
                })
                .collect();
            p.add(egui::Shape::convex_polygon(pts, col, Stroke::NONE));
        }
    }
    resp
}

// ------------------------------------------------------------------ rows

#[derive(Clone, Copy)]
struct Hl {
    fg: Color32,
    bg: Color32,
}

/// One saved value: first line (+ "n lines"), pin, age and a delete button; the note below.
/// Returns the union of the text labels and whether the delete button was clicked.
fn item_row(ui: &mut Ui, it: &Item, q: &Query, hl: Hl) -> (egui::Response, bool) {
    let w = ui.available_width();
    let text_color = ui.visuals().text_color();
    let weak = ui.visuals().weak_text_color();
    let mut lines = it.value.lines();
    let first = lines.next().unwrap_or("");
    let more = lines.count();
    let mut delete = false;
    let right_w = 150.0;
    let value = ui
        .horizontal(|ui| {
            let mut job = LayoutJob::default();
            hl_append(&mut job, clip(first, 2000), q, FontId::proportional(14.5), text_color, hl);
            let r = ui
                .allocate_ui_with_layout(vec2(w - right_w, 20.0), egui::Layout::left_to_right(egui::Align::Center), |ui| {
                    ui.add(egui::Label::new(job).selectable(true).truncate())
                })
                .inner;
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                delete = x_button(ui).on_hover_text("Delete (Shift+Del)").clicked();
                ui.add_space(4.0);
                let small = |t: String, c: Color32| egui::Label::new(egui::RichText::new(t).size(11.5).color(c)).selectable(false);
                ui.add(small(ago(it.used.max(it.added)), weak)).on_hover_text(if it.auto { "Copied (clipboard history)" } else { "Saved" });
                if it.pinned {
                    ui.add(small("★".into(), ACCENT));
                }
                if more > 0 {
                    ui.add(small(format!("+{more} lines"), weak));
                }
            });
            r
        })
        .inner;
    if it.note.is_empty() {
        return (value, delete);
    }
    let mut job = LayoutJob::default();
    hl_append(&mut job, clip(&it.note, 2000), q, FontId::proportional(12.5), weak, hl);
    let note = ui.add(egui::Label::new(job).selectable(true).truncate());
    (value.union(note), delete)
}

/// Small vector "×" (exactly centered); red on hover.
fn x_button(ui: &mut Ui) -> egui::Response {
    let (rect, resp) = ui.allocate_exact_size(vec2(20.0, 20.0), Sense::click());
    let p = ui.painter();
    if resp.hovered() {
        p.rect_filled(rect, 4.0, tint(ui.visuals().dark_mode, 20));
    }
    let col = if resp.hovered() { ui.visuals().error_fg_color } else { ui.visuals().weak_text_color() };
    let c = rect.center();
    let d = 4.0;
    p.line_segment([c + vec2(-d, -d), c + vec2(d, d)], Stroke::new(1.5, col));
    p.line_segment([c + vec2(-d, d), c + vec2(d, -d)], Stroke::new(1.5, col));
    resp
}

/// "now", "5m", "3h", "12d" since a unix timestamp.
fn ago(ts: u64) -> String {
    let s = crate::store::now().saturating_sub(ts);
    match s {
        0..60 => "now".into(),
        60..3600 => format!("{}m", s / 60),
        3600..86400 => format!("{}h", s / 3600),
        _ => format!("{}d", s / 86400),
    }
}

fn context_range(file: &FileData, line: usize, ctx: usize) -> (usize, usize) {
    (line.saturating_sub(ctx), (line + ctx + 1).min(file.lines.len()))
}

/// The matching line with its context; every line is a selectable, wrapping label
/// (line numbers are not selectable, so a copied selection is pure file text).
fn line_row(ui: &mut Ui, file: &FileData, line: usize, ctx_lines: usize, q: &Query, hl: Hl) -> egui::Response {
    let w = ui.available_width();
    let text_color = ui.visuals().text_color();
    let weak = ui.visuals().weak_text_color();
    let (a, b) = context_range(file, line, ctx_lines);
    let digits = b.to_string().len();
    let mono = FontId::monospace(12.5);
    ui.spacing_mut().item_spacing.y = 1.0;
    let none = Query::default();
    let mut out: Option<egui::Response> = None;
    for i in a..b {
        let is_hit = i == line;
        let bg = ui.painter().add(egui::Shape::Noop);
        let row = ui.horizontal_top(|ui| {
            ui.spacing_mut().item_spacing.x = 0.0;
            let mut num = LayoutJob::default();
            num.append(&format!("{:>digits$}  ", i + 1), 0.0, TextFormat { font_id: mono.clone(), color: weak, ..Default::default() });
            paint_job(ui, num, 80.0);
            let mut job = LayoutJob::default();
            let color = if is_hit { text_color } else { weak };
            hl_append(&mut job, clip(&file.lines[i], 4000), if is_hit { q } else { &none }, mono.clone(), color, hl);
            // own column, so wrapped / multi-line text stays right of the line number
            ui.vertical(|ui| ui.add(egui::Label::new(job).selectable(true).wrap())).inner
        });
        if is_hit {
            let r = row.response.rect;
            let full = Rect::from_min_max(egui::pos2(r.left() - 4.0, r.top()), egui::pos2(r.left() + w, r.bottom()));
            ui.painter().set(bg, egui::Shape::rect_filled(full.expand2(vec2(0.0, 1.0)), 3.0, tint(ui.visuals().dark_mode, 14)));
        }
        out = Some(match out {
            Some(o) => o.union(row.inner),
            None => row.inner,
        });
    }
    out.unwrap_or_else(|| ui.response())
}

fn hl_append(job: &mut LayoutJob, text: &str, q: &Query, font: FontId, color: Color32, hl: Hl) {
    let plain = TextFormat {
        font_id: font.clone(),
        color,
        ..Default::default()
    };
    let mark = TextFormat {
        font_id: font,
        color: hl.fg,
        background: hl.bg,
        ..Default::default()
    };
    let mut pos = 0;
    for r in q.highlights(text) {
        if r.start > pos {
            job.append(&text[pos..r.start], 0.0, plain.clone());
        }
        job.append(&text[r.clone()], 0.0, mark.clone());
        pos = r.end;
    }
    if pos < text.len() || text.is_empty() {
        job.append(&text[pos..], 0.0, plain);
    }
}

/// Lays out a one-row job (overflow ends with "…") and allocates its space.
fn paint_job(ui: &mut Ui, mut job: LayoutJob, max_width: f32) -> Rect {
    job.wrap.max_width = max_width.max(20.0);
    job.wrap.max_rows = 1;
    job.wrap.break_anywhere = true;
    let galley = ui.painter().layout_job(job);
    let (rect, _) = ui.allocate_exact_size(galley.size(), Sense::hover());
    ui.painter()
        .galley(rect.min, galley, ui.visuals().text_color());
    rect
}

fn clip(s: &str, max_chars: usize) -> &str {
    match s.char_indices().nth(max_chars) {
        Some((i, _)) => &s[..i],
        None => s,
    }
}

fn one_line(s: &str, max_chars: usize) -> String {
    let l = s.lines().next().unwrap_or("");
    let c = clip(l, max_chars);
    if c.len() < s.len() {
        format!("{c}…")
    } else {
        c.to_string()
    }
}

// ------------------------------------------------------------------ handlers

fn on_save_hotkey(store: &Arc<Mutex<Store>>, tx: &mpsc::Sender<Ev>) {
    let text = arboard::Clipboard::new()
        .and_then(|mut c| c.get_text())
        .ok()
        .filter(|t| !t.trim().is_empty());
    let Some(text) = text else {
        let _ = tx.send(Ev::Toast("Clipboard has no text – nothing saved".into()));
        win::show();
        return;
    };
    // Normally free (handlers run between frames); never block the message loop.
    let note_on_save = match store.try_lock() {
        Ok(mut st) => {
            st.add_value(text.clone(), String::new());
            let _ = st.save();
            let _ = tx.send(Ev::Saved(text));
            st.note_on_save
        }
        Err(_) => {
            let _ = tx.send(Ev::SaveLater(text));
            true
        }
    };
    if note_on_save {
        win::show();
    }
}

fn build_tray(tx: mpsc::Sender<Ev>, ctx: Context) -> Result<(), String> {
    let menu = Menu::new();
    let show = MenuItem::new("Show qwikval", true, None);
    let settings = MenuItem::new("Settings…", true, None);
    let quit_item = MenuItem::new("Quit", true, None);
    menu.append_items(&[
        &show,
        &settings,
        &PredefinedMenuItem::separator(),
        &quit_item,
    ])
    .map_err(|e| e.to_string())?;
    let icon = tray_icon::Icon::from_rgba(crate::icon_draw::render_icon(32), 32, 32)
        .map_err(|e| e.to_string())?;
    let tray = TrayIconBuilder::new()
        .with_menu(Box::new(menu))
        .with_menu_on_left_click(false)
        .with_tooltip("qwikval")
        .with_icon(icon)
        .build()
        .map_err(|e| e.to_string())?;
    TRAY.with(|t| *t.borrow_mut() = Some(tray));

    let (show_id, settings_id, quit_id) = (
        show.id().clone(),
        settings.id().clone(),
        quit_item.id().clone(),
    );
    {
        let (tx, ctx) = (tx.clone(), ctx.clone());
        MenuEvent::set_event_handler(Some(Arc::new(move |e: MenuEvent| {
            if e.id == quit_id {
                quit();
            } else if e.id == show_id {
                win::show();
                let _ = tx.send(Ev::Show);
            } else if e.id == settings_id {
                win::show();
                let _ = tx.send(Ev::Settings);
            }
            ctx.request_repaint();
        })));
    }
    TrayIconEvent::set_event_handler(Some(move |e: TrayIconEvent| {
        if let TrayIconEvent::Click {
            button: MouseButton::Left,
            button_state: MouseButtonState::Up,
            ..
        } = e
        {
            if win::is_visible() {
                win::hide(false);
            } else {
                win::show();
                let _ = tx.send(Ev::Show);
            }
            ctx.request_repaint();
        }
    }));
    Ok(())
}

/// Data is saved after every change, so quitting is just: remove the tray icon, exit.
fn quit() {
    let _ = TRAY.try_with(|t| t.borrow_mut().take());
    std::process::exit(0);
}

fn main_hwnd(cc: &eframe::CreationContext<'_>) -> Option<isize> {
    use raw_window_handle::{HasWindowHandle, RawWindowHandle};
    match cc.window_handle().ok()?.as_raw() {
        RawWindowHandle::Win32(h) => Some(h.hwnd.get()),
        _ => None,
    }
}

// ------------------------------------------------------------------ style (same look as mavyex)

fn setup_style(ctx: &Context) {
    let mut fonts = egui::FontDefinitions::default();
    let mut add = |key: &str, file: &str, front: bool| {
        if let Ok(bytes) = std::fs::read(format!("C:\\Windows\\Fonts\\{file}")) {
            fonts.font_data.insert(
                key.into(),
                std::sync::Arc::new(egui::FontData::from_owned(bytes)),
            );
            let list = fonts
                .families
                .entry(egui::FontFamily::Proportional)
                .or_default();
            if front {
                list.insert(0, key.into());
            } else {
                list.push(key.into());
            }
            if !front {
                fonts
                    .families
                    .entry(egui::FontFamily::Monospace)
                    .or_default()
                    .push(key.into());
            }
        }
    };
    add("seguisym", "seguisym.ttf", false);
    add("segoeui", "segoeui.ttf", true);
    // Monospace: Cascadia / Consolas in front when present.
    for (key, file) in [
        ("consolas", "consola.ttf"),
        ("cascadia", "CascadiaMono.ttf"),
    ] {
        if let Ok(bytes) = std::fs::read(format!("C:\\Windows\\Fonts\\{file}")) {
            fonts.font_data.insert(
                key.into(),
                std::sync::Arc::new(egui::FontData::from_owned(bytes)),
            );
            fonts
                .families
                .entry(egui::FontFamily::Monospace)
                .or_default()
                .insert(0, key.into());
        }
    }
    ctx.set_fonts(fonts);

    use egui::Theme;
    let mut dark = egui::Visuals::dark();
    dark.selection.bg_fill = ACCENT.gamma_multiply(0.6);
    dark.panel_fill = Color32::from_rgb(28, 29, 33);
    dark.extreme_bg_color = Color32::from_rgb(20, 21, 24);
    dark.widgets.noninteractive.bg_stroke = Stroke::new(1.0, Color32::from_gray(52));
    flatten(&mut dark, true);
    ctx.set_visuals_of(Theme::Dark, dark);

    let mut light = egui::Visuals::light();
    light.selection.bg_fill = ACCENT.gamma_multiply(0.45);
    light.panel_fill = Color32::from_rgb(246, 246, 248);
    light.extreme_bg_color = Color32::WHITE;
    light.override_text_color = Some(Color32::from_gray(20));
    light.widgets.noninteractive.bg_stroke = Stroke::new(1.0, Color32::from_gray(210));
    flatten(&mut light, false);
    ctx.set_visuals_of(Theme::Light, light);

    ctx.all_styles_mut(|s| {
        s.spacing.item_spacing = vec2(6.0, 4.0);
        s.spacing.button_padding = vec2(6.0, 2.0);
    });
}

/// Flat look: no borders on buttons, windows and dialogs; hover / press / focus are shown by the fill only.
fn flatten(v: &mut egui::Visuals, dark: bool) {
    let g = |dk: u8, lt: u8| Color32::from_gray(if dark { dk } else { lt });
    let radius = egui::CornerRadius::same(6);
    for (w, fill) in [
        (&mut v.widgets.inactive, g(46, 228)),
        (&mut v.widgets.hovered, g(62, 213)),
        (&mut v.widgets.active, g(80, 196)),
        (&mut v.widgets.open, g(62, 213)),
    ] {
        w.bg_stroke = Stroke::NONE;
        w.weak_bg_fill = fill;
        w.bg_fill = fill;
        w.expansion = 0.0;
        w.corner_radius = radius;
    }
    v.selection.stroke = Stroke::new(
        0.0,
        if dark {
            Color32::WHITE
        } else {
            Color32::from_gray(15)
        },
    );
    v.window_stroke = Stroke::NONE;
    v.window_shadow = egui::epaint::Shadow {
        offset: [0, 6],
        blur: 24,
        spread: 0,
        color: Color32::from_black_alpha(if dark { 140 } else { 70 }),
    };
    v.popup_shadow = v.window_shadow;
}

fn accent_hover(ui: &Ui, r: &egui::Response) {
    if r.hovered() || r.has_focus() {
        ui.painter().rect_filled(
            r.rect,
            6.0,
            Color32::from_white_alpha(if r.is_pointer_button_down_on() {
                48
            } else {
                28
            }),
        );
    }
}

/// Neutral overlay: white on dark, black on light.
fn tint(dark: bool, alpha: u8) -> Color32 {
    if dark {
        Color32::from_white_alpha(alpha)
    } else {
        Color32::from_black_alpha(alpha)
    }
}
