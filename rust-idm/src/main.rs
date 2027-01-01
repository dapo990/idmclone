#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod bridge;
mod downloader;
mod i18n;
mod manager;
mod models;
mod scheduler;
mod storage;
mod throttler;
mod ui;
mod windows_os;

use eframe::egui;
use std::collections::HashMap;
use std::sync::{Arc, OnceLock};
use tokio::sync::mpsc;

pub const MAIN_WINDOW_TITLE: &str = concat!("IDM Clone v", env!("CARGO_PKG_VERSION"), " - Internet Download Manager");

fn main() {
    let args: Vec<String> = std::env::args().collect();

    if args.iter().any(|a| a.starts_with("chrome-extension://") || a.eq_ignore_ascii_case("--native-host")) {
        bridge::run_native_host_stdio();
        return;
    }

    let start_minimized = args.iter().any(|a| a.eq_ignore_ascii_case("--minimized"));
    let dry_run_power = args.iter().any(|a| a.eq_ignore_ascii_case("--dry-run-power"));

    let _guard = windows_os::SingleInstanceGuard::acquire("Local\\IdmCloneRust_SingleInstance_v1");
    if _guard.already_exists {
        return;
    }

    let rt = tokio::runtime::Builder::new_multi_thread()
        .enable_all()
        .build()
        .expect("Failed to start Tokio runtime");

    let (bridge_cap_tx, mut bridge_cap_rx) = mpsc::unbounded_channel();
    let (ui_cap_tx, ui_cap_rx) = mpsc::unbounded_channel();
    let (mgr_event_tx, mut mgr_event_rx) = mpsc::unbounded_channel();
    let (ui_event_tx, ui_event_rx) = mpsc::unbounded_channel();
    let ui_ctx_slot: Arc<OnceLock<egui::Context>> = Arc::new(OnceLock::new());

    let mgr = manager::DownloadManager::new(rt.handle().clone(), mgr_event_tx, None, None);
    let _ = bridge::register_native_host_default();

    let s = mgr.settings();
    let port = s.bridge_port;
    let token = s.bridge_token;
    let _ = rt.block_on(bridge::start_bridge_server(port, token, bridge_cap_tx));

    let mgr_ev = Arc::clone(&mgr);
    let ui_ctx_ev = Arc::clone(&ui_ctx_slot);
    std::thread::spawn(move || {
        while let Some(ev) = mgr_event_rx.blocking_recv() {
            let needs_wake = match &ev {
                manager::ManagerEvent::QueueCompletedWithAction(..) => true,
                manager::ManagerEvent::DownloadCompleted(id) => mgr_ev
                    .get_download(id)
                    .is_some_and(|d| d.power_action_on_complete != models::CompletionPowerAction::None || d.exit_app_on_complete),
                manager::ManagerEvent::DownloadStarted(_) => false,
            };
            let _ = ui_event_tx.send(ev);
            if needs_wake && !windows_os::is_window_visible_by_title(MAIN_WINDOW_TITLE) {
                windows_os::show_window_by_title(MAIN_WINDOW_TITLE);
            }
            if windows_os::is_window_visible_by_title(MAIN_WINDOW_TITLE) {
                if let Some(ctx) = ui_ctx_ev.get() {
                    ctx.request_repaint();
                }
            }
        }
    });

    let mgr_cap = Arc::clone(&mgr);
    let ui_ctx_cap = Arc::clone(&ui_ctx_slot);
    std::thread::spawn(move || {
        while let Some(cap) = bridge_cap_rx.blocking_recv() {
            if cap.auto_start {
                let mut hdrs = HashMap::new();
                if let Some(ref r) = cap.referrer {
                    hdrs.insert("Referer".to_string(), r.clone());
                }
                if let Some(ref u) = cap.user_agent {
                    hdrs.insert("User-Agent".to_string(), u.clone());
                }
                if let Some(ref c) = cap.cookies {
                    hdrs.insert("Cookie".to_string(), c.clone());
                }
                let pwr = models::CompletionPowerAction::parse(cap.on_complete_action.as_deref());
                let file_name = models::resolve_file_name(cap.file_name.as_deref(), None, &cap.url);
                mgr_cap.add_download(
                    cap.url,
                    Some(file_name),
                    cap.save_directory,
                    None,
                    None,
                    false,
                    cap.max_connections,
                    hdrs,
                    cap.page_title.unwrap_or_default(),
                    cap.media_type,
                    true,
                    pwr,
                    None,
                );
            } else {
                let _ = ui_cap_tx.send(cap);
                windows_os::show_window_by_title(MAIN_WINDOW_TITLE);
            }
            if windows_os::is_window_visible_by_title(MAIN_WINDOW_TITLE) {
                if let Some(ctx) = ui_ctx_cap.get() {
                    ctx.request_repaint();
                }
            }
        }
    });

    let dump_size: Option<[f32; 2]> = args
        .windows(2)
        .find(|w| w[0].eq_ignore_ascii_case("--dump-size"))
        .and_then(|w| {
            let mut sp = w[1].split('x');
            let dw: f32 = sp.next()?.parse().ok()?;
            let dh: f32 = sp.next()?.parse().ok()?;
            Some([dw.max(960.0), dh.max(520.0)])
        });

    let icon_rgba = ui::icons::build_app_icon_rgba(32);
    let init_size = dump_size.unwrap_or([s.main_window_width.max(960.0), s.main_window_height.max(520.0)]);
    let mut vp = egui::ViewportBuilder::default()
        .with_inner_size(init_size)
        .with_min_inner_size([960.0, 520.0])
        .with_icon(egui::IconData { rgba: icon_rgba, width: 32, height: 32 });
    if start_minimized {
        vp = vp.with_position([-20000.0, -20000.0]).with_taskbar(false);
    }

    let native_options = eframe::NativeOptions {
        viewport: vp,
        ..Default::default()
    };

    let rt_handle = rt.handle().clone();
    let mgr_for_ui = Arc::clone(&mgr);
    let ui_ctx_for_ui = Arc::clone(&ui_ctx_slot);
    let _ = eframe::run_native(
        MAIN_WINDOW_TITLE,
        native_options,
        Box::new(move |cc| {
            Ok(Box::new(ui::app::IdmRustApp::new(
                cc,
                mgr_for_ui,
                rt_handle,
                ui_cap_rx,
                ui_event_rx,
                ui_ctx_for_ui,
                start_minimized,
                dry_run_power,
            )))
        }),
    );

    mgr.pause_all();
}
