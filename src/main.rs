#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod app;
mod clipwatch;
mod files;
mod hotkey;
mod icon_draw;
mod install;
mod search;
mod store;
mod win;

fn main() -> eframe::Result {
    let args: Vec<String> = std::env::args().skip(1).collect();

    match args.first().map(String::as_str) {
        Some("--install") => return Ok(install::run_cli(false)),
        Some("--uninstall") => return Ok(install::run_cli(true)),
        _ => {}
    }
    // `qwikval_<ver>_x64_setup.exe` double-clicked: run the setup wizard.
    let is_setup = std::env::current_exe()
        .ok()
        .and_then(|p| p.file_stem().map(|s| s.to_string_lossy().to_lowercase()))
        .is_some_and(|s| s.ends_with("_setup"));
    if is_setup && args.is_empty() {
        return Ok(install::run_setup_wizard());
    }

    // `--background`: start hidden in the tray (used by autostart).
    let background = args.iter().any(|a| a == "--background");

    // One instance per user: a second start just shows the running window.
    if win::another_instance_running() {
        return Ok(());
    }

    let viewport = eframe::egui::ViewportBuilder::default()
        .with_title(win::TITLE)
        .with_inner_size([760.0, 540.0])
        .with_min_inner_size([420.0, 260.0])
        .with_always_on_top()
        .with_taskbar(false)
        .with_visible(!background)
        .with_icon(eframe::egui::IconData {
            rgba: icon_draw::render_icon(64),
            width: 64,
            height: 64,
        });
    let options = eframe::NativeOptions {
        viewport,
        centered: true,
        ..Default::default()
    };
    eframe::run_native(
        "qwikval",
        options,
        Box::new(move |cc| Ok(Box::new(app::App::new(cc, background)))),
    )
}
