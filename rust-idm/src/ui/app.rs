use crate::bridge::{self, APP_VERSION};
use crate::i18n::{power_label, t, Lang};
use crate::manager::{DownloadManager, ManagerEvent};
use crate::models::{
    format_bytes, format_eta, format_speed, CaptureRequest, CompletionPowerAction, DownloadCategory,
    DownloadItem, DownloadSegment, DownloadStatus, ProbeResult, SegmentStatus, MAIN_QUEUE_NAME,
};
use crate::scheduler;
use crate::ui::icons::{
    build_app_icon_rgba, paint_category_icon, paint_toolbar_icon, paint_tree_folder_icon, ToolbarIcon, TreeFolderIcon,
};
use crate::ui::theme::{apply_theme, load_windows_fonts, palette, IdmColors};
use crate::ui::widgets::{draw_idm_progress_bar, draw_segment_progress_bar, paint_vertical_gradient};
use crate::windows_os::{
    execute_power_action, is_startup_enabled, open_containing_folder, open_file, set_startup_enabled,
};
use eframe::egui::{self, Color32, CornerRadius, Margin, Pos2, Rect, Stroke, Vec2, ViewportBuilder, ViewportCommand, ViewportId};
use std::collections::{HashMap, HashSet};
use std::path::PathBuf;
use std::sync::{Arc, Mutex};
use std::time::Instant;
use tokio::sync::mpsc;
use tray_icon::menu::{CheckMenuItem, Menu, MenuEvent, MenuItem, PredefinedMenuItem, Submenu};
use tray_icon::{MouseButton, MouseButtonState, TrayIcon, TrayIconBuilder, TrayIconEvent};

#[derive(Clone, PartialEq, Eq)]
enum TreeFilter {
    All,
    Category(DownloadCategory),
    Unfinished,
    Finished,
    Queue(String),
}

#[allow(dead_code)]
struct ProgressWindowState {
    download_id: String,
    details_expanded: bool,
    tab: usize, // 0=status, 1=limiter, 2=completion
    limiter_kb_text: String,
    power_selected: CompletionPowerAction,
}

struct AddUrlDialog {
    url: String,
    referer: String,
    cookies: String,
    user_agent: String,
}

struct DownloadInfoDialog {
    capture: CaptureRequest,
    save_as: String,
    description: String,
    category: DownloadCategory,
    connections: usize,
    queue_name: String,
    probed: Option<ProbeResult>,
    probe_error: Option<String>,
    probe_rx: Option<std::sync::mpsc::Receiver<Result<ProbeResult, String>>>,
}

struct BatchDialog {
    urls_text: String,
    queue_name: String,
    save_dir: String,
}

struct SchedulerDialog {
    selected_queue: String,
    tab: usize, // 0=schedule, 1=files
    start_at_enabled: bool,
    start_time: String,
    start_once: bool,
    start_date: String,
    days: [bool; 7],
    stop_at_enabled: bool,
    stop_time: String,
    completion_action: CompletionPowerAction,
    force_power: bool,
    max_concurrent: usize,
    new_queue_name: String,
    selected_file_id: Option<String>,
    error_msg: Option<String>,
}

struct OptionsDialog {
    tab: usize,
    default_dir: String,
    max_conn: usize,
    max_concurrent: usize,
    theme: String,
    language: String,
    ffmpeg_path: String,
    show_complete: bool,
    start_with_windows: bool,
    global_limit_enabled: bool,
    global_limit_kb: String,
    custom_ext_id: String,
    status_msg: Option<String>,
    status_ok: bool,
}

#[allow(dead_code)]
struct CompleteDialog {
    file_name: String,
    full_path: PathBuf,
    save_dir: String,
    size_bytes: u64,
    category: DownloadCategory,
}

struct CountdownState {
    action: CompletionPowerAction,
    force: bool,
    total_secs: u64,
    started_at: Instant,
}

pub struct IdmRustApp {
    manager: Arc<DownloadManager>,
    #[allow(dead_code)]
    rt: tokio::runtime::Handle,
    capture_rx: mpsc::UnboundedReceiver<CaptureRequest>,
    event_rx: mpsc::UnboundedReceiver<ManagerEvent>,
    dry_run_power: bool,

    dark: bool,
    lang: Lang,
    main_visible: bool,
    should_exit: bool,
    filter: TreeFilter,
    tree_all_expanded: bool,
    tree_queues_expanded: bool,
    col_widths: [f32; 7],
    selected_queue_name: String,
    selected_ids: HashSet<String>,

    global_power_action: CompletionPowerAction,
    global_force_power: bool,

    progress_windows: Arc<Mutex<HashMap<String, ProgressWindowState>>>,
    countdown: Arc<Mutex<Option<CountdownState>>>,

    add_url_dlg: Option<AddUrlDialog>,
    info_dlg: Option<DownloadInfoDialog>,
    batch_dlg: Option<BatchDialog>,
    sched_dlg: Option<SchedulerDialog>,
    options_dlg: Option<OptionsDialog>,
    complete_dlgs: Vec<CompleteDialog>,
    about_open: bool,

    tray: Option<TrayIcon>,
    tray_ui_rx: mpsc::UnboundedReceiver<TrayIconEvent>,
    menu_ui_rx: mpsc::UnboundedReceiver<MenuEvent>,
    tray_actions: HashMap<String, TrayCmd>,
    last_tray_signature: String,
    last_tray_refresh: Instant,
    dump_screenshot_path: Option<String>,
    dump_options: bool,
    dump_progress: bool,
    dump_sample: bool,
    dump_frame: u32,
}

#[derive(Clone)]
enum TrayCmd {
    ShowMain,
    OpenProgress(String),
    ShowAllProgress,
    OpenScheduler,
    SetGlobalPower(CompletionPowerAction),
    PauseAll,
    Exit,
}

impl IdmRustApp {
    pub fn new(
        cc: &eframe::CreationContext<'_>,
        manager: Arc<DownloadManager>,
        rt: tokio::runtime::Handle,
        capture_rx: mpsc::UnboundedReceiver<CaptureRequest>,
        event_rx: mpsc::UnboundedReceiver<ManagerEvent>,
        ui_ctx_slot: Arc<std::sync::OnceLock<egui::Context>>,
        start_minimized: bool,
        dry_run_power: bool,
    ) -> Self {
        let _ = ui_ctx_slot.set(cc.egui_ctx.clone());
        load_windows_fonts(&cc.egui_ctx);
        let s = manager.settings();
        let dark = s.theme.eq_ignore_ascii_case("Dark");
        let lang = Lang::from_code(&s.language);
        apply_theme(&cc.egui_ctx, dark);

        let rgba = build_app_icon_rgba(32);
        let tray_icon_img = tray_icon::Icon::from_rgba(rgba, 32, 32).ok();
        let (tray_ui_tx, tray_ui_rx) = mpsc::unbounded_channel();
        let (menu_ui_tx, menu_ui_rx) = mpsc::unbounded_channel();
        let ctx_tray = cc.egui_ctx.clone();
        TrayIconEvent::set_event_handler(Some(move |ev: TrayIconEvent| {
            if matches!(
                ev,
                TrayIconEvent::DoubleClick { button: MouseButton::Left, .. }
                    | TrayIconEvent::Click { button: MouseButton::Left, button_state: MouseButtonState::Up, .. }
            ) {
                crate::windows_os::show_window_by_title(crate::MAIN_WINDOW_TITLE);
                let _ = tray_ui_tx.send(ev);
                ctx_tray.request_repaint();
            }
        }));
        let ctx_menu = cc.egui_ctx.clone();
        MenuEvent::set_event_handler(Some(move |ev: MenuEvent| {
            let _ = menu_ui_tx.send(ev);
            crate::windows_os::show_window_by_title(crate::MAIN_WINDOW_TITLE);
            ctx_menu.request_repaint();
        }));
        let tray = tray_icon_img.and_then(|icon| {
            TrayIconBuilder::new()
                .with_tooltip(format!("IDM Clone (Rust) v{}", APP_VERSION))
                .with_icon(icon)
                .build()
                .ok()
        });

        let cli_args: Vec<String> = std::env::args().collect();
        let dump_screenshot_path = cli_args
            .windows(2)
            .find(|w| w[0].eq_ignore_ascii_case("--dump-screenshot"))
            .map(|w| w[1].clone());
        let dump_options = cli_args.iter().any(|a| a.eq_ignore_ascii_case("--dump-options"));
        let dump_progress = cli_args.iter().any(|a| a.eq_ignore_ascii_case("--dump-progress"));
        let dump_sample = cli_args.iter().any(|a| a.eq_ignore_ascii_case("--dump-sample"));
        let dump_dark_override = cli_args.iter().any(|a| a.eq_ignore_ascii_case("--dump-dark"));
        let dump_vi_override = cli_args.iter().any(|a| a.eq_ignore_ascii_case("--dump-vi"));
        let dump_en_override = cli_args.iter().any(|a| a.eq_ignore_ascii_case("--dump-en"));
        let effective_dark = if dump_dark_override { true } else { dark };
        let effective_lang = if dump_vi_override {
            Lang::Vi
        } else if dump_en_override {
            Lang::En
        } else {
            lang
        };
        if effective_dark != dark {
            apply_theme(&cc.egui_ctx, effective_dark);
        }
        let mut init_selected = HashSet::new();
        if dump_sample {
            init_selected.insert("qa2".to_string());
        }

        let mut app = Self {
            manager,
            rt,
            capture_rx,
            event_rx,
            dry_run_power,
            dark: effective_dark,
            lang: effective_lang,
            main_visible: !start_minimized,
            should_exit: false,
            filter: TreeFilter::All,
            tree_all_expanded: true,
            tree_queues_expanded: true,
            col_widths: [26.0, 74.0, 120.0, 68.0, 88.0, 110.0, 104.0],
            selected_queue_name: MAIN_QUEUE_NAME.to_string(),
            selected_ids: init_selected,
            global_power_action: CompletionPowerAction::None,
            global_force_power: false,
            progress_windows: Arc::new(Mutex::new(HashMap::new())),
            countdown: Arc::new(Mutex::new(None)),
            add_url_dlg: None,
            info_dlg: None,
            batch_dlg: None,
            sched_dlg: None,
            options_dlg: None,
            complete_dlgs: Vec::new(),
            about_open: false,
            tray,
            tray_ui_rx,
            menu_ui_rx,
            tray_actions: HashMap::new(),
            last_tray_signature: String::new(),
            last_tray_refresh: Instant::now(),
            dump_screenshot_path,
            dump_options,
            dump_progress,
            dump_sample,
            dump_frame: 0,
        };
        app.refresh_tray_menu(true);
        crate::windows_os::set_window_dark_titlebar(crate::MAIN_WINDOW_TITLE, effective_dark);
        if start_minimized {
            crate::windows_os::hide_window_to_tray_by_title(crate::MAIN_WINDOW_TITLE);
        }
        app
    }

    fn sync_theme_and_lang(&mut self, ctx: &egui::Context, dark: bool, lang: Lang) {
        self.dark = dark;
        self.lang = lang;
        apply_theme(ctx, dark);
        crate::windows_os::set_window_dark_titlebar(crate::MAIN_WINDOW_TITLE, dark);
        let mut s = self.manager.settings();
        s.theme = if dark { "Dark".to_string() } else { "Light".to_string() };
        s.language = lang.code().to_string();
        self.manager.save_settings(s);
        self.refresh_tray_menu(true);
    }

    fn open_progress_window(&self, id: &str) {
        let mut map = self.progress_windows.lock().unwrap();
        if !map.contains_key(id) {
            let item = self.manager.get_download(id);
            let kb = item
                .as_ref()
                .and_then(|i| i.speed_limit_bytes_per_sec)
                .map(|b| (b / 1024).to_string())
                .unwrap_or_else(|| "512".to_string());
            let pwr = item
                .as_ref()
                .map(|i| i.power_action_on_complete)
                .filter(|&a| a != CompletionPowerAction::None)
                .unwrap_or(CompletionPowerAction::Shutdown);
            map.insert(
                id.to_string(),
                ProgressWindowState {
                    download_id: id.to_string(),
                    details_expanded: true,
                    tab: 0,
                    limiter_kb_text: kb,
                    power_selected: pwr,
                },
            );
        }
    }

    fn begin_info_dialog(&mut self, capture: CaptureRequest) {
        let s = self.manager.settings();
        let initial_dir = capture
            .save_directory
            .clone()
            .filter(|d| !d.trim().is_empty())
            .unwrap_or(s.default_save_directory);
        let initial_name = crate::models::resolve_file_name(capture.file_name.as_deref(), None, &capture.url);
        let cat = DownloadCategory::from_file_name(&initial_name);
        let save_as = PathBuf::from(&initial_dir).join(&initial_name).to_string_lossy().to_string();
        let conns = capture.max_connections.unwrap_or(s.default_max_connections);

        let (tx, rx) = std::sync::mpsc::channel();
        let mgr = Arc::clone(&self.manager);
        let url_c = capture.url.clone();
        let mut hdrs = HashMap::new();
        if let Some(ref r) = capture.referrer { hdrs.insert("Referer".to_string(), r.clone()); }
        if let Some(ref u) = capture.user_agent { hdrs.insert("User-Agent".to_string(), u.clone()); }
        if let Some(ref c) = capture.cookies { hdrs.insert("Cookie".to_string(), c.clone()); }
        let sug = capture.file_name.clone();

        std::thread::spawn(move || {
            let res = mgr.probe_blocking(&url_c, &hdrs, sug.as_deref());
            let _ = tx.send(res);
        });

        self.info_dlg = Some(DownloadInfoDialog {
            description: capture.page_title.clone().unwrap_or_default(),
            capture,
            save_as,
            category: cat,
            connections: conns,
            queue_name: MAIN_QUEUE_NAME.to_string(),
            probed: None,
            probe_error: None,
            probe_rx: Some(rx),
        });
    }

    fn refresh_tray_menu(&mut self, force: bool) {
        let Some(ref tray) = self.tray else { return };
        if !force && self.last_tray_refresh.elapsed().as_millis() < 500 {
            return;
        }
        self.last_tray_refresh = Instant::now();

        let all = self.manager.get_all_downloads();
        let active: Vec<DownloadItem> = all
            .into_iter()
            .filter(|i| matches!(i.status, DownloadStatus::Connecting | DownloadStatus::Downloading | DownloadStatus::Merging))
            .collect();

        let mut sig = format!("{:?}|{:?}|", self.lang, self.global_power_action);
        for a in &active {
            sig.push_str(&format!("{}:{:.0};", a.id, a.progress_percent()));
        }
        if !force && sig == self.last_tray_signature {
            return;
        }
        self.last_tray_signature = sig;

        let menu = Menu::new();
        self.tray_actions.clear();

        let show_item = MenuItem::new(t(self.lang, "Mở IDM Clone (Rust)", "Show IDM Clone (Rust)"), true, None);
        self.tray_actions.insert(show_item.id().0.clone(), TrayCmd::ShowMain);
        let _ = menu.append(&show_item);
        let _ = menu.append(&PredefinedMenuItem::separator());

        if active.is_empty() {
            let none_item = MenuItem::new(t(self.lang, "Không có lượt tải đang chạy", "No active downloads"), false, None);
            let _ = menu.append(&none_item);
        } else {
            for item in &active {
                let name = if item.file_name.chars().count() > 34 {
                    format!("{}...", item.file_name.chars().take(31).collect::<String>())
                } else {
                    item.file_name.clone()
                };
                let pct = if item.total_bytes.is_some_and(|t| t > 0) {
                    format!("{:.1}%", item.progress_percent())
                } else {
                    t(self.lang, "Đang tải", "Active").to_string()
                };
                let sp = format_speed(item.current_speed_bytes_per_sec);
                let label = if sp.is_empty() {
                    format!("{} — {}", pct, name)
                } else {
                    format!("{} — {} ({})", pct, name, sp)
                };
                let mi = MenuItem::new(label, true, None);
                self.tray_actions.insert(mi.id().0.clone(), TrayCmd::OpenProgress(item.id.clone()));
                let _ = menu.append(&mi);
            }
            if active.len() >= 2 {
                let label = format!("{} ({})", t(self.lang, "Hiện tất cả tiến độ", "Show All Active Progress"), active.len());
                let mi = MenuItem::new(label, true, None);
                self.tray_actions.insert(mi.id().0.clone(), TrayCmd::ShowAllProgress);
                let _ = menu.append(&mi);
            }
        }

        let _ = menu.append(&PredefinedMenuItem::separator());
        let sched_item = MenuItem::new(t(self.lang, "Lập lịch tải (Scheduler)...", "Scheduler..."), true, None);
        self.tray_actions.insert(sched_item.id().0.clone(), TrayCmd::OpenScheduler);
        let _ = menu.append(&sched_item);

        let when_sub = Submenu::new(t(self.lang, "Khi tải xong", "When Done"), true);
        for act in CompletionPowerAction::all() {
            let chk = CheckMenuItem::new(power_label(self.lang, act), true, self.global_power_action == act, None);
            self.tray_actions.insert(chk.id().0.clone(), TrayCmd::SetGlobalPower(act));
            let _ = when_sub.append(&chk);
        }
        let _ = menu.append(&when_sub);

        let _ = menu.append(&PredefinedMenuItem::separator());
        let pause_item = MenuItem::new(t(self.lang, "Tạm dừng tất cả", "Pause All"), !active.is_empty(), None);
        self.tray_actions.insert(pause_item.id().0.clone(), TrayCmd::PauseAll);
        let _ = menu.append(&pause_item);

        let _ = menu.append(&PredefinedMenuItem::separator());
        let exit_item = MenuItem::new(t(self.lang, "Thoát", "Exit"), true, None);
        self.tray_actions.insert(exit_item.id().0.clone(), TrayCmd::Exit);
        let _ = menu.append(&exit_item);

        tray.set_menu(Some(Box::new(menu)));
    }

    fn process_async_events(&mut self, ctx: &egui::Context) {
        while let Ok(cap) = self.capture_rx.try_recv() {
            if cap.auto_start {
                let mut hdrs = HashMap::new();
                if let Some(ref r) = cap.referrer { hdrs.insert("Referer".to_string(), r.clone()); }
                if let Some(ref u) = cap.user_agent { hdrs.insert("User-Agent".to_string(), u.clone()); }
                if let Some(ref c) = cap.cookies { hdrs.insert("Cookie".to_string(), c.clone()); }
                let pwr = CompletionPowerAction::parse(cap.on_complete_action.as_deref());
                let file_name = crate::models::resolve_file_name(cap.file_name.as_deref(), None, &cap.url);
                let added = self.manager.add_download(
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
                self.open_progress_window(&added.id);
            } else {
                self.begin_info_dialog(cap);
                crate::windows_os::show_window_by_title(crate::MAIN_WINDOW_TITLE);
                self.main_visible = true;
            }
        }

        while let Ok(ev) = self.event_rx.try_recv() {
            match ev {
                ManagerEvent::DownloadStarted(id) => {
                    self.open_progress_window(&id);
                }
                ManagerEvent::DownloadCompleted(id) => {
                    self.progress_windows.lock().unwrap().remove(&id);
                    if let Some(item) = self.manager.get_download(&id) {
                        if item.open_folder_on_complete {
                            open_containing_folder(&item.full_path(), &PathBuf::from(&item.save_directory));
                        }

                        let eff = if item.power_action_on_complete != CompletionPowerAction::None {
                            item.power_action_on_complete
                        } else if item.exit_app_on_complete {
                            CompletionPowerAction::ExitApp
                        } else {
                            self.global_power_action
                        };
                        let eff_force = item.force_power_action || self.global_force_power;

                        if eff != CompletionPowerAction::None {
                            let should_wait = item.wait_for_all_before_power || self.global_power_action != CompletionPowerAction::None;
                            let others_pending = self.manager.get_all_downloads().into_iter().any(|d| {
                                !d.id.eq_ignore_ascii_case(&item.id)
                                    && (matches!(
                                        d.status,
                                        DownloadStatus::Connecting | DownloadStatus::Downloading | DownloadStatus::Merging
                                    ) || (self.manager.is_any_queue_running() && d.status == DownloadStatus::Queued))
                            });
                            if should_wait && others_pending {
                                if self.global_power_action == CompletionPowerAction::None {
                                    self.global_power_action = eff;
                                    self.global_force_power = eff_force;
                                }
                            } else {
                                self.global_power_action = CompletionPowerAction::None;
                                self.global_force_power = false;
                                let mut cd = self.countdown.lock().unwrap();
                                if cd.is_none() {
                                    *cd = Some(CountdownState {
                                        action: eff,
                                        force: eff_force,
                                        total_secs: 30,
                                        started_at: Instant::now(),
                                    });
                                }
                            }
                        } else if self.manager.settings().show_complete_dialog && self.main_visible {
                            self.complete_dlgs.push(CompleteDialog {
                                file_name: item.file_name.clone(),
                                full_path: item.full_path(),
                                save_dir: item.save_directory.clone(),
                                size_bytes: item.total_bytes.unwrap_or(item.downloaded_bytes),
                                category: item.category,
                            });
                        }
                    }
                }
                ManagerEvent::QueueCompletedWithAction(_q, act, force) => {
                    let mut cd = self.countdown.lock().unwrap();
                    if cd.is_none() {
                        *cd = Some(CountdownState {
                            action: act,
                            force,
                            total_secs: 30,
                            started_at: Instant::now(),
                        });
                    }
                }
            }
        }

        while let Ok(tev) = self.tray_ui_rx.try_recv() {
            if let TrayIconEvent::DoubleClick { button: MouseButton::Left, .. }
            | TrayIconEvent::Click { button: MouseButton::Left, button_state: MouseButtonState::Up, .. } = tev
            {
                self.main_visible = true;
                crate::windows_os::show_window_by_title(crate::MAIN_WINDOW_TITLE);
                ctx.send_viewport_cmd(ViewportCommand::Focus);
            }
        }

        while let Ok(mev) = self.menu_ui_rx.try_recv() {
            if let Some(cmd) = self.tray_actions.get(&mev.id.0).cloned() {
                match cmd {
                    TrayCmd::ShowMain => {
                        self.main_visible = true;
                        crate::windows_os::show_window_by_title(crate::MAIN_WINDOW_TITLE);
                        ctx.send_viewport_cmd(ViewportCommand::Focus);
                    }
                    TrayCmd::OpenProgress(id) => {
                        self.open_progress_window(&id);
                    }
                    TrayCmd::ShowAllProgress => {
                        for d in self.manager.get_all_downloads() {
                            if matches!(d.status, DownloadStatus::Connecting | DownloadStatus::Downloading | DownloadStatus::Merging) {
                                self.open_progress_window(&d.id);
                            }
                        }
                    }
                    TrayCmd::OpenScheduler => {
                        self.main_visible = true;
                        crate::windows_os::show_window_by_title(crate::MAIN_WINDOW_TITLE);
                        ctx.send_viewport_cmd(ViewportCommand::Focus);
                        self.open_scheduler_dialog();
                    }
                    TrayCmd::SetGlobalPower(act) => {
                        self.global_power_action = act;
                        if act == CompletionPowerAction::None {
                            self.global_force_power = false;
                        }
                        self.refresh_tray_menu(true);
                    }
                    TrayCmd::PauseAll => {
                        self.manager.pause_all();
                    }
                    TrayCmd::Exit => {
                        self.should_exit = true;
                        self.manager.pause_all();
                        ctx.send_viewport_cmd(ViewportCommand::Close);
                    }
                }
            }
        }
    }

    fn open_scheduler_dialog(&mut self) {
        let q = self
            .manager
            .get_queue(&self.selected_queue_name)
            .unwrap_or_default();
        let mut days = [false; 7];
        for d in &q.repeat_days_of_week {
            if (*d as usize) < 7 {
                days[*d as usize] = true;
            }
        }
        self.sched_dlg = Some(SchedulerDialog {
            selected_queue: q.name.clone(),
            tab: 0,
            start_at_enabled: q.start_at_enabled,
            start_time: if q.start_time.is_empty() { "02:00".to_string() } else { q.start_time },
            start_once: q.start_once_on_date,
            start_date: q.start_date.unwrap_or_else(|| chrono::Local::now().format("%Y-%m-%d").to_string()),
            days,
            stop_at_enabled: q.stop_at_enabled,
            stop_time: if q.stop_time.is_empty() { "06:00".to_string() } else { q.stop_time },
            completion_action: q.completion_action,
            force_power: q.force_power_action,
            max_concurrent: q.max_concurrent_downloads.clamp(1, 10),
            new_queue_name: String::new(),
            selected_file_id: None,
            error_msg: None,
        });
    }

    fn open_options_dialog(&mut self, initial_tab: usize) {
        let s = self.manager.settings();
        self.options_dlg = Some(OptionsDialog {
            tab: initial_tab,
            default_dir: s.default_save_directory,
            max_conn: s.default_max_connections,
            max_concurrent: s.max_concurrent_downloads,
            theme: s.theme,
            language: s.language,
            ffmpeg_path: s.ffmpeg_path,
            show_complete: s.show_complete_dialog,
            start_with_windows: is_startup_enabled() || s.start_with_windows,
            global_limit_enabled: s.global_speed_limit_bytes_per_sec.is_some_and(|v| v > 0),
            global_limit_kb: s.global_speed_limit_bytes_per_sec.map(|b| (b / 1024).to_string()).unwrap_or_else(|| "2048".to_string()),
            custom_ext_id: String::new(),
            status_msg: None,
            status_ok: true,
        });
    }

    fn show_progress_viewports(&self, ctx: &egui::Context, phase: f32) {
        let ids: Vec<String> = self.progress_windows.lock().unwrap().keys().cloned().collect();
        for id in ids {
            let Some(item) = self.manager.get_download(&id) else {
                self.progress_windows.lock().unwrap().remove(&id);
                continue;
            };

            let expanded = self.progress_windows.lock().unwrap().get(&id).map(|s| s.details_expanded).unwrap_or(true);
            let h = if expanded { 560.0_f32 } else { 285.0_f32 };
            let pct_title = if item.total_bytes.is_some_and(|t| t > 0) {
                format!("{:.1}% {}", item.progress_percent(), item.file_name)
            } else {
                item.file_name.clone()
            };

            let vp_id = ViewportId::from_hash_of(format!("idm_rust_prog_{}", id));
            let builder = ViewportBuilder::default()
                .with_title(pct_title)
                .with_inner_size([580.0_f32, h])
                .with_resizable(false)
                .with_taskbar(false);

            let mgr = Arc::clone(&self.manager);
            let map_arc = Arc::clone(&self.progress_windows);
            let dark = self.dark;
            let lang = self.lang;
            let id_c = id.clone();

            ctx.show_viewport_deferred(vp_id, builder, move |ctx_sub, _class| {
                apply_theme(ctx_sub, dark);
                let pal = palette(dark);

                if ctx_sub.input(|i| i.viewport().close_requested()) {
                    map_arc.lock().unwrap().remove(&id_c);
                    return;
                }

                let mut should_close = false;
                let mut hide_only = false;

                egui::CentralPanel::default()
                    .frame(egui::Frame::new().fill(pal.window_bg).inner_margin(Margin::same(8)))
                    .show(ctx_sub, |ui| {
                        let (mut tab, mut expanded_cur, mut kb_txt, mut pwr_sel) = {
                            let g = map_arc.lock().unwrap();
                            let st = g.get(&id_c);
                            (
                                st.map(|s| s.tab).unwrap_or(0),
                                st.map(|s| s.details_expanded).unwrap_or(true),
                                st.map(|s| s.limiter_kb_text.clone()).unwrap_or_else(|| "512".to_string()),
                                st.map(|s| s.power_selected).unwrap_or(CompletionPowerAction::Shutdown),
                            )
                        };

                        // Classic Win32 Boxed Tab Header (0px vertical seam into bordered panel)
                        ui.scope(|ui| {
                        ui.spacing_mut().item_spacing.y = 0.0_f32;
                        let tab_titles = [
                            t(lang, "Trạng thái tải xuống", "Download status"),
                            t(lang, "Giới hạn tốc độ", "Speed limiter"),
                            t(lang, "Tùy chọn khi hoàn tất", "Options on completion"),
                        ];
                        let tab_bar_h = 24.0_f32;
                        let (tab_bar_rect, _) = ui.allocate_exact_size(Vec2::new(ui.available_width(), tab_bar_h), egui::Sense::hover());
                        let mut tx = tab_bar_rect.min.x;
                        let mut active_tab_span = (tx, tx);
                        for (ti, title) in tab_titles.iter().enumerate() {
                            let tw = (title.chars().count() as f32 * 7.0 + 22.0).clamp(112.0, 195.0);
                            let is_act = tab == ti;
                            let tr = Rect::from_min_max(
                                Pos2::new(tx, if is_act { tab_bar_rect.min.y } else { tab_bar_rect.min.y + 2.0 }),
                                Pos2::new(tx + tw, tab_bar_rect.max.y),
                            );
                            let resp = ui.interact(tr, egui::Id::new(("prog_tab", &id_c, ti)), egui::Sense::click());
                            let fill = if is_act {
                                pal.panel_bg
                            } else if resp.hovered() {
                                pal.row_hover
                            } else {
                                pal.button_bg
                            };
                            ui.painter().rect_filled(tr, CornerRadius::ZERO, fill);
                            let b_st = Stroke::new(1.0_f32, pal.border);
                            ui.painter().line_segment([tr.left_bottom(), tr.left_top()], b_st);
                            ui.painter().line_segment([tr.left_top(), tr.right_top()], b_st);
                            ui.painter().line_segment([tr.right_top(), tr.right_bottom()], b_st);
                            ui.painter().text(tr.center(), egui::Align2::CENTER_CENTER, *title, egui::FontId::proportional(13.0_f32), pal.text_primary);
                            if is_act {
                                active_tab_span = (tr.min.x, tr.max.x);
                            }
                            if resp.clicked() {
                                tab = ti;
                            }
                            tx += tw + 2.0;
                        }

                        let body_frame = egui::Frame::new()
                            .fill(pal.panel_bg)
                            .stroke(Stroke::new(1.0_f32, pal.border))
                            .inner_margin(Margin::symmetric(10, 8));
                        let body_resp = body_frame.show(ui, |ui| {
                            ui.spacing_mut().item_spacing.y = 4.0_f32;
                            if tab == 0 {
                                let is_dl = item.status == DownloadStatus::Downloading;
                                let is_conn = item.status == DownloadStatus::Connecting;
                                let is_merge = item.status == DownloadStatus::Merging;
                                let is_paused = item.status == DownloadStatus::Paused;
                                let is_err = item.status == DownloadStatus::Error;
                                let is_active = is_dl || is_conn || is_merge;

                                ui.horizontal(|ui| {
                                    let (ar, _) = ui.allocate_exact_size(Vec2::splat(15.0), egui::Sense::hover());
                                    let bounce = if is_active { (phase * std::f32::consts::TAU).sin() * 1.8 } else { 0.0 };
                                    let p = ui.painter();
                                    p.circle_filled(ar.center(), 7.0, Color32::from_rgba_unmultiplied(pal.green.r(), pal.green.g(), pal.green.b(), 38));
                                    let st = Stroke::new(1.8_f32, pal.green);
                                    let cx_a = ar.center().x;
                                    let tip_y = ar.max.y - 2.5 + bounce;
                                    p.line_segment([Pos2::new(cx_a, ar.min.y + 2.2 + bounce), Pos2::new(cx_a, tip_y)], st);
                                    p.line_segment([Pos2::new(cx_a - 3.0, tip_y - 3.2), Pos2::new(cx_a, tip_y)], st);
                                    p.line_segment([Pos2::new(cx_a + 3.0, tip_y - 3.2), Pos2::new(cx_a, tip_y)], st);
                                    ui.add(egui::Label::new(egui::RichText::new(&item.url).size(12.5_f32)).truncate());
                                });

                                ui.add_space(4.0);
                                egui::Grid::new(format!("stats_{}", id_c)).num_columns(2).min_col_width(128.0).spacing([14.0, 2.0]).show(ui, |ui| {
                                    let st_str = match item.status {
                                        DownloadStatus::Downloading => t(lang, "Đang nhận dữ liệu...", "Receiving data...").to_string(),
                                        DownloadStatus::Connecting => t(lang, "Đang kết nối...", "Connecting...").to_string(),
                                        DownloadStatus::Merging => t(lang, "Đang ghép đoạn...", "Merging segments...").to_string(),
                                        DownloadStatus::Paused => t(lang, "Tạm dừng", "Paused").to_string(),
                                        DownloadStatus::Error => format!("Error: {}", item.last_error.as_deref().unwrap_or("")),
                                        DownloadStatus::Completed => t(lang, "Hoàn tất", "Complete").to_string(),
                                        DownloadStatus::Queued => t(lang, "Đang chờ", "Queued").to_string(),
                                    };
                                    ui.label(t(lang, "Trạng thái:", "Download status:"));
                                    ui.label(st_str);
                                    ui.end_row();

                                    ui.label(t(lang, "Dung lượng tệp:", "File size:"));
                                    ui.label(format_bytes(item.total_bytes, t(lang, "Không rõ", "Unknown")));
                                    ui.end_row();

                                    ui.label(t(lang, "Đã tải:", "Downloaded:"));
                                    let dl_str = if item.total_bytes.is_some_and(|t| t > 0) {
                                        format!("{} ({:.2} %)", format_bytes(Some(item.downloaded_bytes), "0 B"), item.progress_percent())
                                    } else {
                                        format_bytes(Some(item.downloaded_bytes), "0 B")
                                    };
                                    ui.label(dl_str);
                                    ui.end_row();

                                    ui.label(t(lang, "Tốc độ tải:", "Transfer rate:"));
                                    let sp = if is_dl {
                                        let f = format_speed(item.current_speed_bytes_per_sec);
                                        if f.is_empty() { "0 B/sec".to_string() } else { f }
                                    } else {
                                        "-".to_string()
                                    };
                                    ui.label(sp);
                                    ui.end_row();

                                    ui.label(t(lang, "Thời gian còn:", "Time left:"));
                                    let eta = if is_dl {
                                        let e = format_eta(item.eta_seconds);
                                        if e.is_empty() { t(lang, "Đang tính...", "Calculating...").to_string() } else { e }
                                    } else {
                                        "-".to_string()
                                    };
                                    ui.label(eta);
                                    ui.end_row();

                                    ui.label(t(lang, "Hỗ trợ Resume:", "Resume capability:"));
                                    ui.label(if item.supports_range { t(lang, "Có", "Yes") } else { t(lang, "Không", "No") });
                                    ui.end_row();
                                });

                                ui.add_space(6.0);
                                let bar_w = ui.available_width();
                                draw_idm_progress_bar(
                                    ui,
                                    Vec2::new(bar_w, 18.0),
                                    item.progress_percent(),
                                    None,
                                    is_dl,
                                    is_conn || is_merge || (is_dl && item.total_bytes.unwrap_or(0) == 0),
                                    is_paused,
                                    is_err,
                                    phase,
                                    &pal,
                                );

                                ui.add_space(6.0);
                                ui.horizontal(|ui| {
                                    let det_lbl = if expanded_cur {
                                        t(lang, "<< Ẩn chi tiết", "<< Hide details")
                                    } else {
                                        t(lang, "Hiện chi tiết >>", "Show details >>")
                                    };
                                    if ui.add_sized([114.0_f32, 24.0_f32], egui::Button::new(det_lbl)).clicked() {
                                        expanded_cur = !expanded_cur;
                                        let nh = if expanded_cur { 560.0_f32 } else { 285.0_f32 };
                                        ctx_sub.send_viewport_cmd(ViewportCommand::InnerSize(Vec2::new(580.0_f32, nh)));
                                    }
                                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                        if ui.add_sized([78.0_f32, 24.0_f32], egui::Button::new(t(lang, "Hủy", "Cancel"))).clicked() {
                                            let m_c = Arc::clone(&mgr);
                                            let i_c = id_c.clone();
                                            std::thread::spawn(move || m_c.pause_download(&i_c));
                                            should_close = true;
                                        }
                                        let pr_lbl = if is_active { t(lang, "Tạm dừng", "Pause") } else { t(lang, "Tiếp tục", "Resume") };
                                        let btn = egui::Button::new(pr_lbl).stroke(Stroke::new(1.5_f32, pal.accent));
                                        if ui.add_enabled_ui(!is_merge && item.status != DownloadStatus::Completed, |ui| ui.add_sized([82.0_f32, 24.0_f32], btn)).inner.clicked() {
                                            if is_active {
                                                let m_c = Arc::clone(&mgr);
                                                let i_c = id_c.clone();
                                                std::thread::spawn(move || m_c.pause_download(&i_c));
                                            } else {
                                                mgr.start_download(&id_c);
                                            }
                                        }
                                        if ui.add_sized([72.0_f32, 24.0_f32], egui::Button::new(t(lang, "Ẩn cửa sổ", "Hide"))).clicked() {
                                            hide_only = true;
                                        }
                                    });
                                });

                                if expanded_cur {
                                    ui.add_space(6.0);
                                    ui.label(t(lang, "Vị trí bắt đầu và tiến độ tải theo từng kết nối:", "Start positions and download progress by connections:"));
                                    ui.add_space(3.0);
                                    draw_segment_progress_bar(
                                        ui,
                                        Vec2::new(ui.available_width(), 18.0),
                                        item.total_bytes,
                                        &item.segments,
                                        item.status == DownloadStatus::Completed,
                                        is_dl || is_conn,
                                        is_merge,
                                        phase,
                                        &pal,
                                    );
                                    ui.add_space(6.0);
                                    egui::Frame::new()
                                        .fill(pal.panel_bg)
                                        .stroke(Stroke::new(1.0_f32, pal.seg_border))
                                        .inner_margin(Margin::same(0))
                                        .show(ui, |ui| {
                                            let tbl_w = ui.available_width();
                                            let cw_n = 42.0_f32;
                                            let cw_dl = 104.0_f32;
                                             let (sh_rect, _) = ui.allocate_exact_size(Vec2::new(tbl_w, 22.0), egui::Sense::hover());
                                            let hdr_stops = if dark {
                                                [(0.0, Color32::from_rgb(0x28, 0x28, 0x2A)), (1.0, Color32::from_rgb(0x22, 0x22, 0x24))]
                                            } else {
                                                [(0.0, Color32::WHITE), (1.0, Color32::from_rgb(0xF1, 0xF4, 0xF8))]
                                            };
                                            paint_vertical_gradient(ui.painter(), sh_rect, &hdr_stops);
                                            ui.painter().line_segment([sh_rect.left_bottom(), sh_rect.right_bottom()], Stroke::new(1.0_f32, pal.border));
                                            let hf = egui::FontId::proportional(12.6_f32);
                                            ui.painter().text(Pos2::new(sh_rect.min.x + cw_n * 0.5, sh_rect.center().y), egui::Align2::CENTER_CENTER, t(lang, "STT", "N"), hf.clone(), pal.text_primary);
                                            ui.painter().line_segment([Pos2::new(sh_rect.min.x + cw_n, sh_rect.min.y), Pos2::new(sh_rect.min.x + cw_n, sh_rect.max.y)], Stroke::new(1.0_f32, pal.grid_line));
                                            ui.painter().text(Pos2::new(sh_rect.min.x + cw_n + 6.0, sh_rect.center().y), egui::Align2::LEFT_CENTER, t(lang, "Đã tải", "Downloaded"), hf.clone(), pal.text_primary);
                                            ui.painter().line_segment([Pos2::new(sh_rect.min.x + cw_n + cw_dl, sh_rect.min.y), Pos2::new(sh_rect.min.x + cw_n + cw_dl, sh_rect.max.y)], Stroke::new(1.0_f32, pal.grid_line));
                                            ui.painter().text(Pos2::new(sh_rect.min.x + cw_n + cw_dl + 6.0, sh_rect.center().y), egui::Align2::LEFT_CENTER, t(lang, "Thông tin", "Info"), hf, pal.text_primary);

                                            egui::ScrollArea::vertical().max_height(162.0).show(ui, |ui| {
                                                let rf = egui::FontId::proportional(12.6_f32);
                                                for seg in &item.segments {
                                                    let (rr, _) = ui.allocate_exact_size(Vec2::new(tbl_w, 20.0), egui::Sense::hover());
                                                    let p = ui.painter();
                                                    p.text(Pos2::new(rr.min.x + cw_n * 0.5, rr.center().y), egui::Align2::CENTER_CENTER, (seg.index + 1).to_string(), rf.clone(), pal.text_primary);
                                                    p.text(Pos2::new(rr.min.x + cw_n + 6.0, rr.center().y), egui::Align2::LEFT_CENTER, format_bytes(Some(seg.downloaded_bytes), "0 B"), rf.clone(), pal.text_primary);
                                                    let info = match seg.status {
                                                        SegmentStatus::Receiving => format!("{} {}", t(lang, "Đang nhận dữ liệu...", "Receiving data..."), format_speed(seg.current_speed_bytes_per_sec)),
                                                        SegmentStatus::Connecting => t(lang, "Đang kết nối...", "Connecting...").to_string(),
                                                        SegmentStatus::Completed => t(lang, "Hoàn tất", "Completed").to_string(),
                                                        SegmentStatus::Paused => t(lang, "Tạm dừng", "Paused").to_string(),
                                                        SegmentStatus::Error => seg.last_error.clone().unwrap_or_else(|| "Error".to_string()),
                                                        SegmentStatus::Pending => t(lang, "Đang chờ", "Queued").to_string(),
                                                    };
                                                    p.text(Pos2::new(rr.min.x + cw_n + cw_dl + 6.0, rr.center().y), egui::Align2::LEFT_CENTER, info, rf.clone(), pal.text_primary);
                                                    p.line_segment([Pos2::new(rr.min.x + cw_n, rr.min.y), Pos2::new(rr.min.x + cw_n, rr.max.y)], Stroke::new(1.0_f32, pal.grid_line));
                                                    p.line_segment([Pos2::new(rr.min.x + cw_n + cw_dl, rr.min.y), Pos2::new(rr.min.x + cw_n + cw_dl, rr.max.y)], Stroke::new(1.0_f32, pal.grid_line));
                                                    p.line_segment([rr.left_bottom(), rr.right_bottom()], Stroke::new(1.0_f32, pal.grid_line));
                                                }
                                            });
                                        });
                                }
                            } else if tab == 1 {
                                ui.add_space(6.0);
                                let mut use_lim = item.speed_limit_bytes_per_sec.is_some_and(|v| v > 0);
                                if ui.checkbox(&mut use_lim, t(lang, "Giới hạn tốc độ cho lượt tải này", "Use speed limiter for this download")).changed() {
                                    if !use_lim {
                                        mgr.update_speed_limit(&id_c, None);
                                    }
                                }
                                ui.horizontal(|ui| {
                                    ui.label(t(lang, "Tốc độ tối đa (KB/s):", "Maximum speed (KB/s):"));
                                    ui.add(egui::TextEdit::singleline(&mut kb_txt).desired_width(90.0));
                                    if ui.button(t(lang, "Áp dụng", "Apply")).clicked() {
                                        if use_lim {
                                            if let Ok(kb) = kb_txt.trim().parse::<u64>() {
                                                if kb > 0 {
                                                    mgr.update_speed_limit(&id_c, Some(kb * 1024));
                                                }
                                            }
                                        } else {
                                            mgr.update_speed_limit(&id_c, None);
                                        }
                                    }
                                });
                            } else {
                                ui.add_space(6.0);
                                let mut open_dir = item.open_folder_on_complete;
                                let mut exit_done = item.exit_app_on_complete;
                                let mut pwr_on = item.power_action_on_complete != CompletionPowerAction::None;
                                let mut wait_all = item.wait_for_all_before_power;
                                let mut force_pwr = item.force_power_action;
                                let mut changed = false;

                                changed |= ui.checkbox(&mut open_dir, t(lang, "Mở thư mục đích khi tải hoàn tất", "Open destination folder when done")).changed();
                                changed |= ui.checkbox(&mut exit_done, t(lang, "Thoát IDM Clone khi tải xong", "Exit IDM Clone when done")).changed();
                                ui.separator();
                                changed |= ui.checkbox(&mut pwr_on, t(lang, "Tắt / Ngủ máy tính khi tải xong:", "Turn off / power action when done:")).changed();
                                ui.add_enabled_ui(pwr_on, |ui| {
                                    egui::ComboBox::from_id_salt(format!("pwr_{}", id_c))
                                        .selected_text(power_label(lang, pwr_sel))
                                        .show_ui(ui, |ui| {
                                            for a in [
                                                CompletionPowerAction::Shutdown,
                                                CompletionPowerAction::Sleep,
                                                CompletionPowerAction::Hibernate,
                                                CompletionPowerAction::Restart,
                                                CompletionPowerAction::Lock,
                                            ] {
                                                if ui.selectable_value(&mut pwr_sel, a, power_label(lang, a)).changed() {
                                                    changed = true;
                                                }
                                            }
                                        });
                                    changed |= ui.checkbox(&mut force_pwr, t(lang, "Ép đóng các ứng dụng nếu bị treo", "Force processes to terminate")).changed();
                                });
                                changed |= ui.add_enabled(pwr_on || exit_done, egui::Checkbox::new(&mut wait_all, t(lang, "Chờ tất cả lượt đang tải hoàn tất", "Wait until all active downloads finish"))).changed();

                                if changed {
                                    mgr.with_download_mut(&id_c, |it| {
                                        it.open_folder_on_complete = open_dir;
                                        it.exit_app_on_complete = exit_done;
                                        it.power_action_on_complete = if pwr_on { pwr_sel } else { CompletionPowerAction::None };
                                        it.wait_for_all_before_power = wait_all;
                                        it.force_power_action = force_pwr;
                                    });
                                }
                            }
                        });
                        let top_y = body_resp.response.rect.min.y;
                        ui.painter().line_segment(
                            [Pos2::new(active_tab_span.0 + 1.0, top_y), Pos2::new(active_tab_span.1 - 1.0, top_y)],
                            Stroke::new(2.0_f32, pal.panel_bg),
                        );
                        });

                        if let Some(st) = map_arc.lock().unwrap().get_mut(&id_c) {
                            st.tab = tab;
                            st.details_expanded = expanded_cur;
                            st.limiter_kb_text = kb_txt;
                            st.power_selected = pwr_sel;
                        }
                    });

                if should_close || hide_only {
                    map_arc.lock().unwrap().remove(&id_c);
                } else {
                    ctx_sub.request_repaint_after(std::time::Duration::from_millis(33));
                }
            });
        }
    }

    fn show_countdown_viewport(&mut self, ctx: &egui::Context, phase: f32) {
        let maybe_cd = self.countdown.lock().unwrap().as_ref().map(|c| (c.action, c.force, c.total_secs, c.started_at));
        let Some((action, force, total_secs, started_at)) = maybe_cd else {
            return;
        };

        let elapsed = started_at.elapsed().as_secs();
        let remaining = total_secs.saturating_sub(elapsed);
        if remaining == 0 {
            *self.countdown.lock().unwrap() = None;
            if action == CompletionPowerAction::ExitApp {
                if !self.dry_run_power {
                    self.should_exit = true;
                    ctx.send_viewport_cmd(ViewportCommand::Close);
                }
            } else {
                if !self.dry_run_power {
                    self.manager.pause_all();
                }
                execute_power_action(action, force, self.dry_run_power);
            }
            return;
        }

        let vp_id = ViewportId::from_hash_of("idm_rust_countdown");
        let builder = ViewportBuilder::default()
            .with_title(t(self.lang, "IDM Clone - Tác vụ sau khi tải xong", "IDM Clone - Completion Action"))
            .with_inner_size([470.0_f32, 175.0_f32])
            .with_resizable(false)
            .with_always_on_top()
            .with_taskbar(true);

        let cd_arc = Arc::clone(&self.countdown);
        let mgr = Arc::clone(&self.manager);
        let dark = self.dark;
        let lang = self.lang;
        let dry = self.dry_run_power;
        let main_ctx = ctx.clone();

        ctx.show_viewport_deferred(vp_id, builder, move |ctx_sub, _| {
            apply_theme(ctx_sub, dark);
            let pal = palette(dark);

            if ctx_sub.input(|i| i.viewport().close_requested()) {
                *cd_arc.lock().unwrap() = None;
                return;
            }

            let act_name = power_label(lang, action);
            let msg = if lang == Lang::Vi {
                format!("Tải xuống đã hoàn tất. Tác vụ \"{}\" sẽ thực hiện sau {} giây.", act_name, remaining)
            } else {
                format!("Download completed. Action \"{}\" will run in {} sec.", act_name, remaining)
            };
            let pct = (remaining as f64 / total_secs as f64) * 100.0;

            egui::CentralPanel::default()
                .frame(egui::Frame::new().fill(pal.window_bg).inner_margin(Margin::same(14)))
                .show(ctx_sub, |ui| {
                    ui.label(egui::RichText::new(msg).size(13.0_f32));
                    ui.add_space(10.0);
                    draw_idm_progress_bar(
                        ui,
                        Vec2::new(ui.available_width(), 18.0),
                        pct,
                        None,
                        true,
                        false,
                        false,
                        false,
                        phase,
                        &pal,
                    );
                    ui.add_space(12.0);
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        let cancel_btn = egui::Button::new(t(lang, "Hủy", "Cancel")).stroke(Stroke::new(1.5_f32, pal.accent));
                        if ui.add_sized([90.0, 26.0], cancel_btn).clicked() {
                            *cd_arc.lock().unwrap() = None;
                        }
                        if ui.add_sized([115.0, 26.0], egui::Button::new(t(lang, "Thực hiện ngay", "Execute Now"))).clicked() {
                            *cd_arc.lock().unwrap() = None;
                            if action == CompletionPowerAction::ExitApp {
                                if !dry {
                                    mgr.pause_all();
                                    main_ctx.send_viewport_cmd(ViewportCommand::Close);
                                }
                            } else {
                                if !dry {
                                    mgr.pause_all();
                                }
                                execute_power_action(action, force, dry);
                            }
                        }
                    });
                });

            ctx_sub.request_repaint_after(std::time::Duration::from_millis(100));
        });
    }
}

impl eframe::App for IdmRustApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        if let Some(bmp_path) = self.dump_screenshot_path.clone() {
            let mut captured = None;
            ctx.input(|i| {
                for ev in &i.events {
                    if let egui::Event::Screenshot { image, .. } = ev {
                        captured = Some(Arc::clone(image));
                    }
                }
            });
            if let Some(img) = captured {
                write_color_image_bmp(std::path::Path::new(&bmp_path), &img);
                self.dump_screenshot_path = None;
                self.should_exit = true;
                ctx.send_viewport_cmd(ViewportCommand::Close);
                return;
            }
            self.dump_frame += 1;
            if self.dump_frame == 2 && self.dump_options {
                self.open_options_dialog(2);
            }
            if self.dump_frame == 4 {
                ctx.send_viewport_cmd(ViewportCommand::Screenshot(egui::UserData::default()));
            }
            ctx.request_repaint();
        }

        self.process_async_events(ctx);
        self.refresh_tray_menu(false);

        if ctx.input(|i| i.viewport().close_requested()) && !self.should_exit {
            ctx.send_viewport_cmd(ViewportCommand::CancelClose);
            crate::windows_os::hide_window_to_tray_by_title(crate::MAIN_WINDOW_TITLE);
            self.main_visible = false;
            return;
        }

        let phase = ((ctx.input(|i| i.time) * 0.72) % 1.0) as f32;
        self.show_progress_viewports(ctx, phase);
        self.show_countdown_viewport(ctx, phase);

        let pal = palette(self.dark);
        let lang = self.lang;
        let mut all_items = self.manager.get_all_downloads();
        if self.dump_sample && all_items.is_empty() {
            all_items = build_visual_qa_sample_items();
            if self.dump_frame == 1 && self.selected_ids.is_empty() {
                self.selected_ids.insert(all_items[0].id.clone());
            }
        }
        let active_count = all_items
            .iter()
            .filter(|i| matches!(i.status, DownloadStatus::Connecting | DownloadStatus::Downloading | DownloadStatus::Merging))
            .count();
        let completed_count = all_items.iter().filter(|i| i.status == DownloadStatus::Completed).count();

        let has_popups = !self.progress_windows.lock().unwrap().is_empty() || self.countdown.lock().unwrap().is_some();
        if (self.main_visible && active_count > 0) || has_popups {
            ctx.request_repaint_after(std::time::Duration::from_millis(33));
        }
        if !self.main_visible {
            return;
        }

        // 1. Authentic 5-Item Native IDM Menu Bar (Tasks | File | Downloads | View | Help)
        let menu_bg = if self.dark { Color32::from_rgb(0x23, 0x23, 0x26) } else { Color32::from_rgb(0xFA, 0xFB, 0xFD) };
        egui::TopBottomPanel::top("menu_bar")
            .frame(egui::Frame::new().fill(menu_bg).inner_margin(Margin::symmetric(4, 2)))
            .show(ctx, |ui| {
                egui::menu::bar(ui, |ui| {
                    ui.menu_button(t(lang, "Tác vụ", "Tasks"), |ui| {
                        if ui.button(t(lang, "Thêm liên kết tải mới...", "Add New Download...")).clicked() {
                            self.add_url_dlg = Some(AddUrlDialog { url: String::new(), referer: String::new(), cookies: String::new(), user_agent: String::new() });
                            ui.close_menu();
                        }
                        if ui.button(t(lang, "Tải hàng loạt (Danh sách URL)...", "Add Batch Download (URL List)...")).clicked() {
                            self.batch_dlg = Some(BatchDialog {
                                urls_text: String::new(),
                                queue_name: self.selected_queue_name.clone(),
                                save_dir: self.manager.settings().default_save_directory,
                            });
                            ui.close_menu();
                        }
                        ui.separator();
                        if ui.button(t(lang, "Thoát", "Exit")).clicked() {
                            self.should_exit = true;
                            self.manager.pause_all();
                            ctx.send_viewport_cmd(ViewportCommand::Close);
                        }
                    });

                    ui.menu_button(t(lang, "Tệp", "File"), |ui| {
                        let first_sel = all_items.iter().find(|i| self.selected_ids.contains(&i.id)).cloned();
                        if ui.add_enabled(first_sel.is_some(), egui::Button::new(t(lang, "Mở tệp", "Open File"))).clicked() {
                            if let Some(it) = &first_sel {
                                open_file(&it.full_path());
                            }
                            ui.close_menu();
                        }
                        if ui.add_enabled(first_sel.is_some(), egui::Button::new(t(lang, "Mở thư mục chứa", "Open Containing Folder"))).clicked() {
                            if let Some(it) = &first_sel {
                                open_containing_folder(&it.full_path(), &PathBuf::from(&it.save_directory));
                            }
                            ui.close_menu();
                        }
                        ui.separator();
                        if ui.add_enabled(!self.selected_ids.is_empty(), egui::Button::new(t(lang, "Xóa mục đã chọn", "Remove Selected"))).clicked() {
                            let ids: Vec<String> = self.selected_ids.iter().cloned().collect();
                            let mgr = Arc::clone(&self.manager);
                            std::thread::spawn(move || {
                                for id in ids { mgr.remove_download(&id, false); }
                            });
                            self.selected_ids.clear();
                            ui.close_menu();
                        }
                    });

                    ui.menu_button(t(lang, "Tải xuống", "Downloads"), |ui| {
                        if ui.button(t(lang, "Tiếp tục", "Resume")).clicked() {
                            let ids: Vec<String> = self.selected_ids.iter().cloned().collect();
                            for id in ids {
                                if self.manager.start_download(&id) {
                                    self.open_progress_window(&id);
                                }
                            }
                            ui.close_menu();
                        }
                        if ui.button(t(lang, "Tạm dừng", "Stop")).clicked() {
                            let ids: Vec<String> = self.selected_ids.iter().cloned().collect();
                            let mgr = Arc::clone(&self.manager);
                            std::thread::spawn(move || {
                                for id in ids { mgr.pause_download(&id); }
                            });
                            ui.close_menu();
                        }
                        if ui.button(t(lang, "Dừng tất cả", "Stop All")).clicked() {
                            let mgr = Arc::clone(&self.manager);
                            std::thread::spawn(move || mgr.pause_all());
                            ui.close_menu();
                        }
                        ui.separator();
                        if ui.button(t(lang, "Chạy hàng đợi", "Start Queue")).clicked() {
                            self.manager.start_queue(Some(&self.selected_queue_name));
                            ui.close_menu();
                        }
                        if ui.button(t(lang, "Dừng hàng đợi", "Stop Queue")).clicked() {
                            let m = Arc::clone(&self.manager);
                            let q = self.selected_queue_name.clone();
                            std::thread::spawn(move || m.stop_queue(Some(&q)));
                            ui.close_menu();
                        }
                        if ui.button(t(lang, "Lập lịch tải (Scheduler)...", "Scheduler...")).clicked() {
                            self.open_scheduler_dialog();
                            ui.close_menu();
                        }
                        ui.separator();
                        ui.menu_button(t(lang, "Khi tải xong", "When Done"), |ui| {
                            for act in CompletionPowerAction::all() {
                                if ui.selectable_label(self.global_power_action == act, power_label(lang, act)).clicked() {
                                    self.global_power_action = act;
                                    self.refresh_tray_menu(true);
                                    ui.close_menu();
                                }
                            }
                        });
                        ui.separator();
                        if ui.button(t(lang, "Xóa mục đã xong", "Delete All Completed")).clicked() {
                            let done_ids: Vec<String> = all_items.iter().filter(|i| i.status == DownloadStatus::Completed).map(|i| i.id.clone()).collect();
                            let mgr = Arc::clone(&self.manager);
                            std::thread::spawn(move || {
                                for id in done_ids { mgr.remove_download(&id, false); }
                            });
                            ui.close_menu();
                        }
                        if ui.button(t(lang, "Tùy chọn...", "Options...")).clicked() {
                            self.open_options_dialog(0);
                            ui.close_menu();
                        }
                    });

                    ui.menu_button(t(lang, "Hiển thị", "View"), |ui| {
                        if ui.button(t(lang, "Đổi giao diện Sáng / Tối", "Toggle Light / Dark")).clicked() {
                            self.sync_theme_and_lang(ctx, !self.dark, self.lang);
                            ui.close_menu();
                        }
                        ui.menu_button(t(lang, "Ngôn ngữ", "Language"), |ui| {
                            if ui.selectable_label(self.lang == Lang::Vi, "Tiếng Việt (VI)").clicked() {
                                self.sync_theme_and_lang(ctx, self.dark, Lang::Vi);
                                ui.close_menu();
                            }
                            if ui.selectable_label(self.lang == Lang::En, "English (EN)").clicked() {
                                self.sync_theme_and_lang(ctx, self.dark, Lang::En);
                                ui.close_menu();
                            }
                        });
                    });

                    ui.menu_button(t(lang, "Trợ giúp", "Help"), |ui| {
                        if ui.button(t(lang, "Cài đặt Extension trình duyệt...", "Browser Extension Setup...")).clicked() {
                            self.open_options_dialog(2);
                            ui.close_menu();
                        }
                        if ui.button(t(lang, "Giới thiệu IDM Clone", "About IDM Clone")).clicked() {
                            self.about_open = true;
                            ui.close_menu();
                        }
                    });
                });
                let mr = ui.max_rect();
                ui.painter().line_segment([mr.left_bottom(), mr.right_bottom()], Stroke::new(1.0_f32, pal.grid_line));
            });

        // 2. Classic IDM Glossy 3D Toolbar (4-stop Silver-Blue Gradient + 32x32 Multi-Layer Vector Icons)
        let any_sel = !self.selected_ids.is_empty();
        let can_resume = all_items.iter().any(|i| {
            self.selected_ids.contains(&i.id)
                && matches!(i.status, DownloadStatus::Paused | DownloadStatus::Queued | DownloadStatus::Error)
        });
        let can_stop = all_items.iter().any(|i| {
            self.selected_ids.contains(&i.id)
                && matches!(i.status, DownloadStatus::Connecting | DownloadStatus::Downloading | DownloadStatus::Merging)
        });

        egui::TopBottomPanel::top("toolbar")
            .frame(egui::Frame::new().fill(pal.toolbar_bg).inner_margin(Margin::symmetric(5, 3)))
            .show(ctx, |ui| {
                let full_tb = ui.max_rect().expand2(Vec2::new(5.0, 3.0));
                if self.dark {
                    paint_vertical_gradient(
                        ui.painter(),
                        full_tb,
                        &[
                            (0.0, Color32::from_rgb(0x2B, 0x2B, 0x2D)),
                            (1.0, Color32::from_rgb(0x21, 0x21, 0x23)),
                        ],
                    );
                } else {
                    paint_vertical_gradient(
                        ui.painter(),
                        full_tb,
                        &[
                            (0.0, Color32::from_rgb(0xFF, 0xFF, 0xFF)),
                            (0.48, Color32::from_rgb(0xF3, 0xF7, 0xFC)),
                            (0.52, Color32::from_rgb(0xE4, 0xED, 0xF8)),
                            (1.0, Color32::from_rgb(0xED, 0xF3, 0xFB)),
                        ],
                    );
                }
                ui.painter().line_segment([full_tb.left_bottom(), full_tb.right_bottom()], Stroke::new(1.0_f32, pal.border));

                // Single-row proportional toolbar (never wraps; scales smoothly with window width >= 960px)
                ui.horizontal(|ui| {
                    ui.spacing_mut().item_spacing = Vec2::new(2.0, 0.0);
                    let btns = [
                        (ToolbarIcon::AddUrl, t(lang, "Thêm URL", "Add URL"), true, 1.02_f32),
                        (ToolbarIcon::Resume, t(lang, "Tiếp tục", "Resume"), can_resume, 0.98_f32),
                        (ToolbarIcon::Stop, t(lang, "Dừng", "Stop"), can_stop, 0.86_f32),
                        (ToolbarIcon::StopAll, t(lang, "Dừng hết", "Stop All"), active_count > 0, 1.02_f32),
                        (ToolbarIcon::Delete, t(lang, "Xóa", "Delete"), any_sel, 0.84_f32),
                        (ToolbarIcon::DelCompleted, t(lang, "Xóa đã xong", "Del Completed"), completed_count > 0, 1.34_f32),
                        (ToolbarIcon::Options, t(lang, "Tùy chọn", "Options"), true, 0.98_f32),
                        (ToolbarIcon::Scheduler, t(lang, "Lịch biểu", "Scheduler"), true, 1.04_f32),
                        (ToolbarIcon::StartQueue, t(lang, "Chạy hàng", "Start Queue"), true, 1.18_f32),
                        (ToolbarIcon::StopQueue, t(lang, "Dừng hàng", "Stop Queue"), true, 1.18_f32),
                        (ToolbarIcon::Theme, t(lang, "Giao diện", "Theme"), true, 1.02_f32),
                        (ToolbarIcon::Language, if lang == Lang::Vi { "VI" } else { "EN" }, true, 0.78_f32),
                    ];

                    let avail_tb = ui.available_width();
                    let sep_total = 16.0_f32; // 2 separators * 8px
                    let gaps_total = 13.0_f32 * 2.0_f32; // 14 items -> 13 gaps * 2px
                    let usable_w = (avail_tb - sep_total - gaps_total - 2.0_f32).max(680.0_f32);
                    let weight_sum: f32 = btns.iter().map(|b| b.3).sum();

                    let ppp_tb = ui.ctx().pixels_per_point();
                    for (idx, (icon, label, enabled, weight)) in btns.iter().enumerate() {
                        if idx == 6 || idx == 10 {
                            let (sep_r, _) = ui.allocate_exact_size(Vec2::new(8.0, 50.0), egui::Sense::hover());
                            ui.painter().line_segment(
                                [Pos2::new(sep_r.center().x, sep_r.min.y + 4.0), Pos2::new(sep_r.center().x, sep_r.max.y - 4.0)],
                                Stroke::new(1.0_f32, pal.border),
                            );
                        }
                        let btn_w = (usable_w * (*weight / weight_sum)).floor().max(52.0_f32);
                        let sense = if *enabled { egui::Sense::click() } else { egui::Sense::hover() };
                        let (rect, resp) = ui.allocate_exact_size(Vec2::new(btn_w, 52.0_f32), sense);
                        if *enabled && resp.hovered() {
                            ui.painter().rect_filled(rect, CornerRadius::same(2), pal.toolbar_hover_bg);
                            ui.painter().rect_stroke(rect, CornerRadius::same(2), Stroke::new(1.0_f32, pal.toolbar_hover_border), egui::StrokeKind::Inside);
                        }
                        let op = if *enabled { 1.0_f32 } else { 0.45_f32 };
                        let icon_rect = Rect::from_center_size(Pos2::new(rect.center().x, rect.min.y + 18.0_f32), Vec2::splat(29.0_f32));
                        paint_toolbar_icon(ui.painter(), icon_rect, *icon, self.dark, op);
                        let txt_col = if *enabled {
                            pal.text_primary
                        } else {
                            let [r, g, b, _] = pal.text_muted.to_srgba_unmultiplied();
                            Color32::from_rgba_unmultiplied(r, g, b, 165)
                        };
                        let lbl_pos = Pos2::new((rect.center().x * ppp_tb).round() / ppp_tb, ((rect.max.y - 8.5_f32) * ppp_tb).round() / ppp_tb);
                        ui.painter().text(
                            lbl_pos,
                            egui::Align2::CENTER_CENTER,
                            label,
                            egui::FontId::proportional(12.6_f32),
                            txt_col,
                        );
                        if *enabled && resp.clicked() {
                            match idx {
                                0 => {
                                    self.add_url_dlg = Some(AddUrlDialog { url: String::new(), referer: String::new(), cookies: String::new(), user_agent: String::new() });
                                }
                                1 => {
                                    let ids: Vec<String> = self.selected_ids.iter().cloned().collect();
                                    for id in ids {
                                        if self.manager.start_download(&id) {
                                            self.open_progress_window(&id);
                                        }
                                    }
                                }
                                2 => {
                                    let ids: Vec<String> = self.selected_ids.iter().cloned().collect();
                                    let mgr = Arc::clone(&self.manager);
                                    std::thread::spawn(move || {
                                        for id in ids { mgr.pause_download(&id); }
                                    });
                                }
                                3 => {
                                    let mgr = Arc::clone(&self.manager);
                                    std::thread::spawn(move || mgr.pause_all());
                                }
                                4 => {
                                    let ids: Vec<String> = self.selected_ids.iter().cloned().collect();
                                    let mgr = Arc::clone(&self.manager);
                                    std::thread::spawn(move || {
                                        for id in ids { mgr.remove_download(&id, false); }
                                    });
                                    self.selected_ids.clear();
                                }
                                5 => {
                                    let done_ids: Vec<String> = all_items.iter().filter(|i| i.status == DownloadStatus::Completed).map(|i| i.id.clone()).collect();
                                    let mgr = Arc::clone(&self.manager);
                                    std::thread::spawn(move || {
                                        for id in done_ids { mgr.remove_download(&id, false); }
                                    });
                                }
                                6 => self.open_options_dialog(0),
                                7 => self.open_scheduler_dialog(),
                                8 => self.manager.start_queue(Some(&self.selected_queue_name)),
                                9 => {
                                    let mgr = Arc::clone(&self.manager);
                                    let q = self.selected_queue_name.clone();
                                    std::thread::spawn(move || mgr.stop_queue(Some(&q)));
                                }
                                10 => self.sync_theme_and_lang(ctx, !self.dark, self.lang),
                                11 => {
                                    let next_lang = if self.lang == Lang::Vi { Lang::En } else { Lang::Vi };
                                    self.sync_theme_and_lang(ctx, self.dark, next_lang);
                                }
                                _ => {}
                            }
                        }
                    }
                });
            });

        // 3. Bottom Status Bar
        let total_speed: f64 = all_items
            .iter()
            .filter(|i| i.status == DownloadStatus::Downloading)
            .map(|i| i.current_speed_bytes_per_sec)
            .sum();

        egui::TopBottomPanel::bottom("status_bar")
            .frame(egui::Frame::new().fill(pal.window_bg).inner_margin(Margin::symmetric(8, 3)))
            .show(ctx, |ui| {
                let sb_r = ui.max_rect().expand2(Vec2::new(8.0, 3.0));
                ui.painter().line_segment([sb_r.left_top(), sb_r.right_top()], Stroke::new(1.0_f32, pal.border));
                ui.horizontal(|ui| {
                    ui.label(egui::RichText::new(format!("{}: {}", t(lang, "Tổng tệp", "Downloads"), all_items.len())).size(12.8_f32).color(pal.text_primary));
                    ui.separator();
                    let q_on = if self.manager.is_any_queue_running() { t(lang, " (Hàng đợi BẬT)", " (Queue ON)") } else { "" };
                    ui.label(egui::RichText::new(format!("{}: {}{}", t(lang, "Đang tải", "Active"), active_count, q_on)).size(12.8_f32).color(pal.text_primary));
                    ui.separator();
                    let sp = if total_speed > 0.5 { format_speed(total_speed) } else { "0 B/s".to_string() };
                    ui.label(egui::RichText::new(format!("{}: {}", t(lang, "Tốc độ", "Speed"), sp)).size(12.8_f32).color(pal.accent));

                    if self.global_power_action != CompletionPowerAction::None {
                        ui.separator();
                        ui.label(egui::RichText::new(format!("{}: {}", t(lang, "Khi xong", "When done"), power_label(lang, self.global_power_action))).size(12.8_f32).color(pal.warning));
                    }

                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        let s = self.manager.settings();
                        ui.label(egui::RichText::new(format!("v{}  |  Bridge: 127.0.0.1:{}", APP_VERSION, s.bridge_port)).size(12.6_f32).color(pal.text_muted));
                        let (r, _) = ui.allocate_exact_size(Vec2::splat(10.0), egui::Sense::hover());
                        ui.painter().circle_filled(r.center(), 4.0, pal.green);
                    });
                });
            });

        // 4. Left Collapsible Shaded-Folder Category Tree + 4px Win32 Splitter Gutter
        let cnt_all = all_items.len();
        let cnt_comp = all_items.iter().filter(|i| i.category == DownloadCategory::Compressed).count();
        let cnt_doc = all_items.iter().filter(|i| i.category == DownloadCategory::Documents).count();
        let cnt_mus = all_items.iter().filter(|i| i.category == DownloadCategory::Music).count();
        let cnt_prog = all_items.iter().filter(|i| i.category == DownloadCategory::Programs).count();
        let cnt_vid = all_items.iter().filter(|i| i.category == DownloadCategory::Video).count();
        let cnt_unf = cnt_all.saturating_sub(completed_count);

        egui::SidePanel::left("sidebar")
            .default_width(205.0_f32)
            .min_width(165.0_f32)
            .max_width(360.0_f32)
            .resizable(true)
            .frame(egui::Frame::new().fill(pal.panel_bg).stroke(Stroke::new(1.0_f32, pal.border)).inner_margin(Margin::symmetric(4, 5)))
            .show(ctx, |ui| {
                egui::ScrollArea::vertical().show(ui, |ui| {
                    ui.spacing_mut().item_spacing.y = 1.0_f32;
                    fn draw_tree_node(
                        ui: &mut egui::Ui,
                        cur_filter: &mut TreeFilter,
                        selected_queue: &mut String,
                        pal: &IdmColors,
                        filter: Option<TreeFilter>,
                        label: &str,
                        indent: f32,
                        expand_state: Option<&mut bool>,
                        icon_cat: Option<DownloadCategory>,
                        folder_kind: Option<TreeFolderIcon>,
                    ) {
                        let sel = filter.as_ref().is_some_and(|f| *cur_filter == *f);
                        let row_h = 24.0_f32;
                        let (full_r, _) = ui.allocate_exact_size(Vec2::new(ui.available_width(), row_h), egui::Sense::hover());
                        let arrow_w = 14.0_f32;
                        let arrow_r = Rect::from_min_size(Pos2::new(full_r.min.x + indent, full_r.min.y), Vec2::new(arrow_w, row_h));
                        let item_r = Rect::from_min_max(Pos2::new(arrow_r.max.x, full_r.min.y), full_r.max);

                        let item_resp = ui.interact(item_r, ui.make_persistent_id(("tree_item", label)), egui::Sense::click());
                        if sel {
                            ui.painter().rect_filled(item_r, CornerRadius::same(2), pal.row_selected);
                            ui.painter().rect_stroke(item_r, CornerRadius::same(2), Stroke::new(1.0_f32, pal.row_selected_border), egui::StrokeKind::Inside);
                        } else if item_resp.hovered() {
                            ui.painter().rect_filled(item_r, CornerRadius::same(2), pal.row_hover);
                        }

                        if let Some(exp) = expand_state {
                            let arr_resp = ui.interact(arrow_r, ui.make_persistent_id(("tree_arr", label)), egui::Sense::click());
                            if arr_resp.clicked() {
                                *exp = !*exp;
                            }
                            let ac = arrow_r.center();
                            let tri = if *exp {
                                vec![Pos2::new(ac.x - 3.6, ac.y - 1.8), Pos2::new(ac.x + 3.6, ac.y - 1.8), Pos2::new(ac.x, ac.y + 2.6)]
                            } else {
                                vec![Pos2::new(ac.x - 1.8, ac.y - 3.6), Pos2::new(ac.x + 2.6, ac.y), Pos2::new(ac.x - 1.8, ac.y + 3.6)]
                            };
                            ui.painter().add(egui::Shape::convex_polygon(tri, pal.text_muted, Stroke::NONE));
                        }

                        let ic = Rect::from_min_size(Pos2::new(item_r.min.x + 3.0, item_r.min.y + 4.0), Vec2::splat(16.0_f32));
                        if let Some(c) = icon_cat {
                            paint_category_icon(ui.painter(), ic, c);
                        } else if let Some(fk) = folder_kind {
                            paint_tree_folder_icon(ui.painter(), ic, fk);
                        }

                        let ppp_tr = ui.ctx().pixels_per_point();
                        let tr_pos = Pos2::new(((item_r.min.x + 24.0_f32) * ppp_tr).round() / ppp_tr, (item_r.center().y * ppp_tr).round() / ppp_tr);
                        ui.painter().text(
                            tr_pos,
                            egui::Align2::LEFT_CENTER,
                            label,
                            egui::FontId::proportional(13.5_f32),
                            pal.text_primary,
                        );

                        if item_resp.clicked() {
                            if let Some(f) = filter {
                                if let TreeFilter::Queue(ref qn) = f {
                                    *selected_queue = qn.clone();
                                }
                                *cur_filter = f;
                            }
                        }
                    }

                    fn fmt_tree_count(label: &str, n: usize) -> String {
                        if n > 0 {
                            format!("{label} ({n})")
                        } else {
                            label.to_string()
                        }
                    }

                    let lbl_all = fmt_tree_count(t(lang, "Tất cả tải xuống", "All Downloads"), cnt_all);
                    draw_tree_node(
                        ui,
                        &mut self.filter,
                        &mut self.selected_queue_name,
                        &pal,
                        Some(TreeFilter::All),
                        &lbl_all,
                        0.0,
                        Some(&mut self.tree_all_expanded),
                        None,
                        Some(TreeFolderIcon::AllDownloads),
                    );

                    if self.tree_all_expanded {
                        let cats = [
                            (DownloadCategory::Compressed, fmt_tree_count(t(lang, "Tệp nén", "Compressed"), cnt_comp)),
                            (DownloadCategory::Documents, fmt_tree_count(t(lang, "Tài liệu", "Documents"), cnt_doc)),
                            (DownloadCategory::Music, fmt_tree_count(t(lang, "Âm nhạc", "Music"), cnt_mus)),
                            (DownloadCategory::Programs, fmt_tree_count(t(lang, "Phần mềm", "Programs"), cnt_prog)),
                            (DownloadCategory::Video, fmt_tree_count(t(lang, "Video", "Video"), cnt_vid)),
                        ];
                        for (cat, clbl) in cats {
                            draw_tree_node(
                                ui,
                                &mut self.filter,
                                &mut self.selected_queue_name,
                                &pal,
                                Some(TreeFilter::Category(cat)),
                                &clbl,
                                14.0,
                                None,
                                Some(cat),
                                None,
                            );
                        }
                    }

                    let lbl_unf = fmt_tree_count(t(lang, "Chưa hoàn tất", "Unfinished"), cnt_unf);
                    draw_tree_node(
                        ui,
                        &mut self.filter,
                        &mut self.selected_queue_name,
                        &pal,
                        Some(TreeFilter::Unfinished),
                        &lbl_unf,
                        0.0,
                        None,
                        None,
                        Some(TreeFolderIcon::Unfinished),
                    );

                    let lbl_fin = fmt_tree_count(t(lang, "Đã hoàn tất", "Finished"), completed_count);
                    draw_tree_node(
                        ui,
                        &mut self.filter,
                        &mut self.selected_queue_name,
                        &pal,
                        Some(TreeFilter::Finished),
                        &lbl_fin,
                        0.0,
                        None,
                        None,
                        Some(TreeFolderIcon::Finished),
                    );

                    draw_tree_node(
                        ui,
                        &mut self.filter,
                        &mut self.selected_queue_name,
                        &pal,
                        None,
                        t(lang, "Hàng đợi", "Queues"),
                        0.0,
                        Some(&mut self.tree_queues_expanded),
                        None,
                        Some(TreeFolderIcon::QueuesRoot),
                    );

                    if self.tree_queues_expanded {
                        for q in self.manager.get_queues() {
                            let disp_name = if q.name.eq_ignore_ascii_case(MAIN_QUEUE_NAME) {
                                t(lang, "Hàng đợi chính", MAIN_QUEUE_NAME).to_string()
                            } else {
                                q.name.clone()
                            };
                            let lbl = if q.start_at_enabled {
                                format!("{} ({})", disp_name, q.start_time)
                            } else {
                                disp_name
                            };
                            draw_tree_node(
                                ui,
                                &mut self.filter,
                                &mut self.selected_queue_name,
                                &pal,
                                Some(TreeFilter::Queue(q.name)),
                                &lbl,
                                14.0,
                                None,
                                None,
                                Some(TreeFolderIcon::QueueChild),
                            );
                        }
                    }
                });
            });

        // 4px Win32 Splitter Gutter between TreeView and ListView
        egui::SidePanel::left("splitter_gutter")
            .exact_width(4.0_f32)
            .resizable(false)
            .show_separator_line(false)
            .frame(egui::Frame::new().fill(pal.window_bg).inner_margin(Margin::same(0)))
            .show(ctx, |_ui| {});

        // 5. Classic Windows ListView-Style IDM DataGrid
        egui::CentralPanel::default()
            .frame(egui::Frame::new().fill(pal.panel_bg).stroke(Stroke::new(1.0_f32, pal.border)).inner_margin(Margin::same(0)))
            .show(ctx, |ui| {
                let filtered: Vec<DownloadItem> = all_items
                    .iter()
                    .filter(|i| match &self.filter {
                        TreeFilter::All => true,
                        TreeFilter::Category(c) => i.category == *c,
                        TreeFilter::Unfinished => i.status != DownloadStatus::Completed,
                        TreeFilter::Finished => i.status == DownloadStatus::Completed,
                        TreeFilter::Queue(qn) => i.queue_name.eq_ignore_ascii_case(qn),
                    })
                    .cloned()
                    .collect();

                let total_w = ui
                    .available_width()
                    .min(ui.ctx().screen_rect().max.x - ui.cursor().min.x - 3.0_f32)
                    .floor();
                let min_file_w = 172.0_f32.min((total_w * 0.25).max(120.0));
                let raw_sum: f32 = self.col_widths.iter().sum();
                let avail_rest = (total_w - min_file_w).max(200.0_f32);
                let scale = if raw_sum > avail_rest {
                    avail_rest / raw_sum
                } else {
                    (1.0_f32 + (avail_rest - raw_sum) / raw_sum * 0.35_f32).min(1.35_f32)
                };
                let w_q = (self.col_widths[0] * scale).round();
                let w_size = (self.col_widths[1] * scale).round();
                let w_status = (self.col_widths[2] * scale).round();
                let w_eta = (self.col_widths[3] * scale).round();
                let w_rate = (self.col_widths[4] * scale).round();
                let w_last = (self.col_widths[5] * scale).round();
                let w_desc_raw = (self.col_widths[6] * scale).round();
                let others_sum = w_q + w_size + w_status + w_eta + w_rate + w_last;
                let w_file = (total_w - others_sum - w_desc_raw).max(120.0_f32);
                // Last column fills only the remaining width (never past the right edge), keeping 1px border room
                let w_desc = (total_w - others_sum - w_file - 1.0_f32).floor().max(36.0_f32).min(w_desc_raw.max(36.0_f32));

                fn paint_cell_ellipsis(
                    ui: &egui::Ui,
                    x_left: f32,
                    y_center: f32,
                    max_w: f32,
                    text: &str,
                    font: egui::FontId,
                    color: Color32,
                ) {
                    if max_w <= 4.0 || text.is_empty() {
                        return;
                    }
                    let mut job = egui::text::LayoutJob::simple_singleline(text.to_owned(), font, color);
                    job.wrap = egui::epaint::text::TextWrapping::truncate_at_width(max_w);
                    let galley = ui.fonts(|f| f.layout_job(job));
                    let ppp = ui.ctx().pixels_per_point();
                    let raw_y = y_center - galley.size().y * 0.5;
                    let pos = Pos2::new((x_left * ppp).round() / ppp, (raw_y * ppp).round() / ppp);
                    ui.painter().galley(pos, galley, color);
                }

                // 2-Stop Gradient ListView Column Header
                let (hdr_rect, _) = ui.allocate_exact_size(Vec2::new(total_w, 26.0_f32), egui::Sense::hover());
                let hdr_stops = if self.dark {
                    [(0.0, Color32::from_rgb(0x2A, 0x2A, 0x2D)), (1.0, Color32::from_rgb(0x21, 0x21, 0x24))]
                } else {
                    [(0.0, Color32::WHITE), (1.0, Color32::from_rgb(0xF1, 0xF4, 0xF8))]
                };
                paint_vertical_gradient(ui.painter(), hdr_rect, &hdr_stops);
                ui.painter().line_segment([hdr_rect.left_bottom(), hdr_rect.right_bottom()], Stroke::new(1.0_f32, pal.border));

                let cols = [
                    (w_file, t(lang, "Tên tệp", "File Name"), None),
                    (w_q, t(lang, "H", "Q"), Some(0usize)),
                    (w_size, t(lang, "Kích thước", "Size"), Some(1)),
                    (w_status, t(lang, "Trạng thái", "Status"), Some(2)),
                    (w_eta, t(lang, "Còn lại", "Time left"), Some(3)),
                    (w_rate, t(lang, "Tốc độ tải", "Transfer rate"), Some(4)),
                    (w_last, t(lang, "Lần thử cuối", "Last Try Date"), Some(5)),
                    (w_desc, t(lang, "Mô tả", "Description"), Some(6)),
                ];

                let mut x = hdr_rect.min.x;
                let mut col_dividers = Vec::with_capacity(8);
                for (ci, (cw, title, resize_idx)) in cols.iter().enumerate() {
                    if ci == 1 {
                        ui.painter().text(
                            Pos2::new(x + cw * 0.5, hdr_rect.center().y),
                            egui::Align2::CENTER_CENTER,
                            *title,
                            egui::FontId::proportional(13.0_f32),
                            pal.text_primary,
                        );
                    } else {
                        paint_cell_ellipsis(ui, x + 5.0_f32, hdr_rect.center().y, *cw - 8.0_f32, title, egui::FontId::proportional(13.0_f32), pal.text_primary);
                    }
                    x += cw;
                    col_dividers.push(x);
                    if ci < 7 {
                        ui.painter().line_segment([Pos2::new(x, hdr_rect.min.y + 2.0), Pos2::new(x, hdr_rect.max.y - 2.0)], Stroke::new(1.0_f32, pal.border));
                    }
                    if let Some(r_idx) = resize_idx {
                        let grip = Rect::from_center_size(Pos2::new(x, hdr_rect.center().y), Vec2::new(6.0, hdr_rect.height()));
                        let g_resp = ui.interact(grip, ui.make_persistent_id(("col_grip", *r_idx)), egui::Sense::drag());
                        if g_resp.hovered() || g_resp.dragged() {
                            ctx.set_cursor_icon(egui::CursorIcon::ResizeHorizontal);
                        }
                        if g_resp.dragged() {
                            self.col_widths[*r_idx] = (self.col_widths[*r_idx] + g_resp.drag_delta().x).clamp(24.0, 320.0);
                        }
                    }
                }

                let body_rect = ui.available_rect_before_wrap();
                for &dx in col_dividers.iter().take(7) {
                    if dx < body_rect.max.x {
                        ui.painter().line_segment([Pos2::new(dx, body_rect.min.y), Pos2::new(dx, body_rect.max.y)], Stroke::new(1.0_f32, pal.grid_line));
                    }
                }

                // Rows
                egui::ScrollArea::vertical().show(ui, |ui| {
                    ui.spacing_mut().item_spacing.y = 0.0;
                    for item in &filtered {
                        let row_h = 24.0_f32;
                        let (row_rect, resp) = ui.allocate_exact_size(Vec2::new(total_w, row_h), egui::Sense::click());
                        let is_sel = self.selected_ids.contains(&item.id);
                        if is_sel {
                            ui.painter().rect_filled(row_rect, CornerRadius::ZERO, pal.row_selected);
                            ui.painter().rect_stroke(row_rect, CornerRadius::ZERO, Stroke::new(1.0_f32, pal.row_selected_border), egui::StrokeKind::Inside);
                        } else if resp.hovered() {
                            ui.painter().rect_filled(row_rect, CornerRadius::ZERO, pal.row_hover);
                        }
                        ui.painter().line_segment([row_rect.left_bottom(), row_rect.right_bottom()], Stroke::new(1.0_f32, pal.grid_line));

                        if resp.clicked() {
                            if ui.input(|i| i.modifiers.ctrl) {
                                if is_sel { self.selected_ids.remove(&item.id); } else { self.selected_ids.insert(item.id.clone()); }
                            } else {
                                self.selected_ids.clear();
                                self.selected_ids.insert(item.id.clone());
                            }
                        }
                        if resp.double_clicked() {
                            if item.status == DownloadStatus::Completed {
                                open_file(&item.full_path());
                            } else {
                                self.open_progress_window(&item.id);
                            }
                        }

                        resp.context_menu(|ui| {
                            if ui.button(t(lang, "Mở tệp", "Open File")).clicked() {
                                open_file(&item.full_path());
                                ui.close_menu();
                            }
                            if ui.button(t(lang, "Mở thư mục chứa", "Open Containing Folder")).clicked() {
                                open_containing_folder(&item.full_path(), &PathBuf::from(&item.save_directory));
                                ui.close_menu();
                            }
                            if ui.button(t(lang, "Hiện cửa sổ tiến độ", "Show Progress Window")).clicked() {
                                self.open_progress_window(&item.id);
                                ui.close_menu();
                            }
                            ui.separator();
                            if ui.button(t(lang, "Tiếp tục", "Resume")).clicked() {
                                if self.manager.start_download(&item.id) {
                                    self.open_progress_window(&item.id);
                                }
                                ui.close_menu();
                            }
                            if ui.button(t(lang, "Tạm dừng", "Stop")).clicked() {
                                let m = Arc::clone(&self.manager);
                                let id_c = item.id.clone();
                                std::thread::spawn(move || m.pause_download(&id_c));
                                ui.close_menu();
                            }
                            ui.menu_button(t(lang, "Chuyển vào hàng đợi", "Move to Queue"), |ui| {
                                for q in self.manager.get_queues() {
                                    if ui.button(&q.name).clicked() {
                                        self.manager.assign_to_queue(&item.id, &q.name);
                                        ui.close_menu();
                                    }
                                }
                            });
                            ui.separator();
                            if ui.button(t(lang, "Xóa khỏi danh sách", "Remove from List")).clicked() {
                                let m = Arc::clone(&self.manager);
                                let id_c = item.id.clone();
                                std::thread::spawn(move || m.remove_download(&id_c, false));
                                ui.close_menu();
                            }
                            if ui.button(t(lang, "Xóa cả tệp trên đĩa", "Delete File from Disk")).clicked() {
                                let m = Arc::clone(&self.manager);
                                let id_c = item.id.clone();
                                std::thread::spawn(move || m.remove_download(&id_c, true));
                                ui.close_menu();
                            }
                        });

                        let font = egui::FontId::proportional(13.2_f32);
                        let mut cx = row_rect.min.x;

                        {
                            // 1. File Icon + Name (with ellipsis truncation)
                            let icon_r = Rect::from_min_size(Pos2::new(cx + 5.0_f32, row_rect.min.y + 4.0_f32), Vec2::splat(16.0_f32));
                            paint_category_icon(ui.painter(), icon_r, item.category);
                            paint_cell_ellipsis(ui, cx + 25.0_f32, row_rect.center().y, w_file - 29.0_f32, &item.file_name, font.clone(), pal.text_primary);
                            cx += w_file;

                            let p = ui.painter();
                            // 2. Q
                            let q_badge = if item.status == DownloadStatus::Completed {
                                String::new()
                            } else if item.queue_name.eq_ignore_ascii_case(MAIN_QUEUE_NAME) {
                                "1".to_string()
                            } else {
                                item.queue_name.chars().take(5).collect()
                            };
                            p.text(Pos2::new(cx + w_q * 0.5_f32, row_rect.center().y), egui::Align2::CENTER_CENTER, q_badge, font.clone(), pal.text_primary);
                            cx += w_q;

                            // 3. Size (right-aligned, clipped inside cell so it never crosses into Q)
                            let sz = format_bytes(item.total_bytes.or(if item.status == DownloadStatus::Completed { Some(item.downloaded_bytes) } else { None }), t(lang, "Không rõ", "Unknown"));
                            let sz_clip = Rect::from_min_size(Pos2::new(cx + 2.0_f32, row_rect.min.y), Vec2::new((w_size - 4.0_f32).max(4.0_f32), row_h));
                            p.with_clip_rect(sz_clip).text(Pos2::new(cx + w_size - 5.0_f32, row_rect.center().y), egui::Align2::RIGHT_CENTER, sz, font.clone(), pal.text_primary);
                            cx += w_size;
                        }

                        // 4. Status (Animated Aero bar for active)
                        let st_rect = Rect::from_min_size(Pos2::new(cx + 3.0_f32, row_rect.min.y + 4.0_f32), Vec2::new(w_status - 6.0_f32, 16.0_f32));
                        let pct_txt = format!("{:.1}%", item.progress_percent());
                        if matches!(item.status, DownloadStatus::Connecting | DownloadStatus::Downloading | DownloadStatus::Merging) {
                            let is_dl = item.status == DownloadStatus::Downloading;
                            let is_ind = !is_dl || item.total_bytes.unwrap_or(0) == 0;
                            let bar_label = if is_dl && item.total_bytes.is_some_and(|t| t > 0) {
                                pct_txt.as_str()
                            } else if item.status == DownloadStatus::Merging {
                                t(lang, "Ghép đoạn...", "Merging...")
                            } else {
                                t(lang, "Kết nối...", "Connecting...")
                            };
                            ui.scope_builder(egui::UiBuilder::new().max_rect(st_rect), |ui| {
                                draw_idm_progress_bar(ui, st_rect.size(), item.progress_percent(), Some(bar_label), is_dl, is_ind, false, false, phase, &pal);
                            });
                        } else {
                            let st_str = match item.status {
                                DownloadStatus::Completed => t(lang, "Hoàn tất", "Complete").to_string(),
                                DownloadStatus::Paused => format!("{} ({})", t(lang, "Tạm dừng", "Paused"), pct_txt),
                                DownloadStatus::Error => format!("Error: {}", item.last_error.as_deref().unwrap_or("")),
                                _ => t(lang, "Đang chờ", "Queued").to_string(),
                            };
                            paint_cell_ellipsis(ui, cx + 5.0_f32, row_rect.center().y, w_status - 8.0_f32, &st_str, font.clone(), pal.text_primary);
                        }
                        cx += w_status;

                        // 5. Time left
                        let eta = if item.status == DownloadStatus::Downloading { format_eta(item.eta_seconds) } else { String::new() };
                        paint_cell_ellipsis(ui, cx + 5.0_f32, row_rect.center().y, w_eta - 8.0_f32, &eta, font.clone(), pal.text_primary);
                        cx += w_eta;

                        // 6. Rate
                        let rate = if item.status == DownloadStatus::Downloading { format_speed(item.current_speed_bytes_per_sec) } else { String::new() };
                        paint_cell_ellipsis(ui, cx + 5.0_f32, row_rect.center().y, w_rate - 8.0_f32, &rate, font.clone(), pal.text_primary);
                        cx += w_rate;

                        // 7. Last Try
                        let lt = item.last_try_at.unwrap_or(item.created_at).with_timezone(&chrono::Local).format("%Y-%m-%d %H:%M").to_string();
                        paint_cell_ellipsis(ui, cx + 5.0_f32, row_rect.center().y, w_last - 8.0_f32, &lt, font.clone(), pal.text_primary);
                        cx += w_last;

                        // 8. Description
                        paint_cell_ellipsis(ui, cx + 5.0_f32, row_rect.center().y, w_desc - 8.0_f32, &item.description, font, pal.text_primary);
                    }
                });
            });

        self.render_modal_dialogs(ctx);

        if self.dump_progress {
            let sample_items = build_visual_qa_sample_items();
            let sample = &sample_items[0];
            egui::Window::new(format!("{:.1}% {}", sample.progress_percent(), sample.file_name))
                .collapsible(false)
                .resizable(false)
                .default_width(530.0)
                .anchor(egui::Align2::CENTER_CENTER, [0.0, 0.0])
                .show(ctx, |ui| {
                    ui.scope(|ui| {
                    ui.spacing_mut().item_spacing.y = 0.0_f32;
                    let tab_titles = [
                        t(lang, "Trạng thái tải xuống", "Download status"),
                        t(lang, "Giới hạn tốc độ", "Speed limiter"),
                        t(lang, "Tùy chọn khi hoàn tất", "Options on completion"),
                    ];
                    let (tab_bar_rect, _) = ui.allocate_exact_size(Vec2::new(514.0, 24.0), egui::Sense::hover());
                    let mut tx = tab_bar_rect.min.x;
                    let mut active_span = (tx, tx);
                    for (ti, title) in tab_titles.iter().enumerate() {
                        let tw = (title.chars().count() as f32 * 7.0 + 22.0).clamp(112.0, 195.0);
                        let is_act = ti == 0;
                        let tr = Rect::from_min_max(Pos2::new(tx, if is_act { tab_bar_rect.min.y } else { tab_bar_rect.min.y + 2.0 }), Pos2::new(tx + tw, tab_bar_rect.max.y));
                        ui.painter().rect_filled(tr, CornerRadius::ZERO, if is_act { pal.panel_bg } else { pal.button_bg });
                        let b_st = Stroke::new(1.0_f32, pal.border);
                        ui.painter().line_segment([tr.left_bottom(), tr.left_top()], b_st);
                        ui.painter().line_segment([tr.left_top(), tr.right_top()], b_st);
                        ui.painter().line_segment([tr.right_top(), tr.right_bottom()], b_st);
                        ui.painter().text(tr.center(), egui::Align2::CENTER_CENTER, *title, egui::FontId::proportional(13.0_f32), pal.text_primary);
                        if is_act { active_span = (tr.min.x, tr.max.x); }
                        tx += tw + 2.0;
                    }
                    let body_resp = egui::Frame::new()
                        .fill(pal.panel_bg)
                        .stroke(Stroke::new(1.0_f32, pal.border))
                        .inner_margin(Margin::symmetric(10, 8))
                        .show(ui, |ui| {
                            ui.spacing_mut().item_spacing.y = 4.0_f32;
                            ui.set_width(492.0);
                            ui.horizontal(|ui| {
                                let (ar, _) = ui.allocate_exact_size(Vec2::splat(15.0), egui::Sense::hover());
                                let p = ui.painter();
                                p.circle_filled(ar.center(), 7.0, Color32::from_rgba_unmultiplied(pal.green.r(), pal.green.g(), pal.green.b(), 38));
                                let st = Stroke::new(1.8_f32, pal.green);
                                let cx_a = ar.center().x;
                                let tip_y = ar.max.y - 2.5;
                                p.line_segment([Pos2::new(cx_a, ar.min.y + 2.2), Pos2::new(cx_a, tip_y)], st);
                                p.line_segment([Pos2::new(cx_a - 3.0, tip_y - 3.2), Pos2::new(cx_a, tip_y)], st);
                                p.line_segment([Pos2::new(cx_a + 3.0, tip_y - 3.2), Pos2::new(cx_a, tip_y)], st);
                                ui.add(egui::Label::new(egui::RichText::new(&sample.url).size(12.5_f32)).truncate());
                            });
                            egui::Grid::new("qa_stats").num_columns(2).min_col_width(128.0).spacing([14.0, 2.0]).show(ui, |ui| {
                                ui.label(t(lang, "Trạng thái:", "Download status:"));
                                ui.label(t(lang, "Đang nhận dữ liệu...", "Receiving data..."));
                                ui.end_row();
                                ui.label(t(lang, "Dung lượng tệp:", "File size:"));
                                ui.label("1.20 GB");
                                ui.end_row();
                                ui.label(t(lang, "Đã tải:", "Downloaded:"));
                                ui.label("792.58 MB (64.50 %)");
                                ui.end_row();
                                ui.label(t(lang, "Tốc độ tải:", "Transfer rate:"));
                                ui.label("18.42 MB/sec");
                                ui.end_row();
                                ui.label(t(lang, "Thời gian còn:", "Time left:"));
                                ui.label("22 sec");
                                ui.end_row();
                                ui.label(t(lang, "Hỗ trợ Resume:", "Resume capability:"));
                                ui.label(t(lang, "Có", "Yes"));
                                ui.end_row();
                            });
                            ui.add_space(6.0);
                            draw_idm_progress_bar(ui, Vec2::new(ui.available_width(), 18.0), sample.progress_percent(), None, true, false, false, false, 0.42, &pal);
                            ui.add_space(6.0);
                            ui.horizontal(|ui| {
                                let _ = ui.add_sized([114.0, 24.0], egui::Button::new(t(lang, "<< Ẩn chi tiết", "<< Hide details")));
                                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                    let _ = ui.add_sized([78.0, 24.0], egui::Button::new(t(lang, "Hủy", "Cancel")));
                                    let _ = ui.add_sized([82.0, 24.0], egui::Button::new(t(lang, "Tạm dừng", "Pause")).stroke(Stroke::new(1.5_f32, pal.accent)));
                                    let _ = ui.add_sized([72.0, 24.0], egui::Button::new(t(lang, "Ẩn cửa sổ", "Hide")));
                                });
                            });
                            ui.add_space(6.0);
                            ui.label(t(lang, "Vị trí bắt đầu và tiến độ tải theo từng kết nối:", "Start positions and download progress by connections:"));
                            ui.add_space(3.0);
                            draw_segment_progress_bar(ui, Vec2::new(ui.available_width(), 18.0), sample.total_bytes, &sample.segments, false, true, false, 0.42, &pal);
                            ui.add_space(6.0);
                            egui::Frame::new().fill(pal.panel_bg).stroke(Stroke::new(1.0_f32, pal.seg_border)).inner_margin(Margin::same(0)).show(ui, |ui| {
                                let tbl_w = ui.available_width();
                                let cw_n = 42.0_f32;
                                let cw_dl = 104.0_f32;
                                let (sh_rect, _) = ui.allocate_exact_size(Vec2::new(tbl_w, 22.0), egui::Sense::hover());
                                let hdr_stops = if self.dark {
                                    [(0.0, Color32::from_rgb(0x28, 0x28, 0x2A)), (1.0, Color32::from_rgb(0x22, 0x22, 0x24))]
                                } else {
                                    [(0.0, Color32::WHITE), (1.0, Color32::from_rgb(0xF1, 0xF4, 0xF8))]
                                };
                                paint_vertical_gradient(ui.painter(), sh_rect, &hdr_stops);
                                ui.painter().line_segment([sh_rect.left_bottom(), sh_rect.right_bottom()], Stroke::new(1.0_f32, pal.border));
                                let hf = egui::FontId::proportional(12.6_f32);
                                ui.painter().text(Pos2::new(sh_rect.min.x + cw_n * 0.5, sh_rect.center().y), egui::Align2::CENTER_CENTER, t(lang, "STT", "N"), hf.clone(), pal.text_primary);
                                ui.painter().line_segment([Pos2::new(sh_rect.min.x + cw_n, sh_rect.min.y), Pos2::new(sh_rect.min.x + cw_n, sh_rect.max.y)], Stroke::new(1.0_f32, pal.grid_line));
                                ui.painter().text(Pos2::new(sh_rect.min.x + cw_n + 6.0, sh_rect.center().y), egui::Align2::LEFT_CENTER, t(lang, "Đã tải", "Downloaded"), hf.clone(), pal.text_primary);
                                ui.painter().line_segment([Pos2::new(sh_rect.min.x + cw_n + cw_dl, sh_rect.min.y), Pos2::new(sh_rect.min.x + cw_n + cw_dl, sh_rect.max.y)], Stroke::new(1.0_f32, pal.grid_line));
                                ui.painter().text(Pos2::new(sh_rect.min.x + cw_n + cw_dl + 6.0, sh_rect.center().y), egui::Align2::LEFT_CENTER, t(lang, "Thông tin", "Info"), hf, pal.text_primary);
                                let rf = egui::FontId::proportional(12.6_f32);
                                for seg in &sample.segments {
                                    let (rr, _) = ui.allocate_exact_size(Vec2::new(tbl_w, 20.0), egui::Sense::hover());
                                    let p = ui.painter();
                                    p.text(Pos2::new(rr.min.x + cw_n * 0.5, rr.center().y), egui::Align2::CENTER_CENTER, (seg.index + 1).to_string(), rf.clone(), pal.text_primary);
                                    p.text(Pos2::new(rr.min.x + cw_n + 6.0, rr.center().y), egui::Align2::LEFT_CENTER, format_bytes(Some(seg.downloaded_bytes), "0 B"), rf.clone(), pal.text_primary);
                                    p.text(Pos2::new(rr.min.x + cw_n + cw_dl + 6.0, rr.center().y), egui::Align2::LEFT_CENTER, format!("{} {}", t(lang, "Đang nhận dữ liệu...", "Receiving data..."), format_speed(seg.current_speed_bytes_per_sec)), rf.clone(), pal.text_primary);
                                    p.line_segment([Pos2::new(rr.min.x + cw_n, rr.min.y), Pos2::new(rr.min.x + cw_n, rr.max.y)], Stroke::new(1.0_f32, pal.grid_line));
                                    p.line_segment([Pos2::new(rr.min.x + cw_n + cw_dl, rr.min.y), Pos2::new(rr.min.x + cw_n + cw_dl, rr.max.y)], Stroke::new(1.0_f32, pal.grid_line));
                                    p.line_segment([rr.left_bottom(), rr.right_bottom()], Stroke::new(1.0_f32, pal.grid_line));
                                }
                            });
                        });
                    let top_y = body_resp.response.rect.min.y;
                    ui.painter().line_segment([Pos2::new(active_span.0 + 1.0, top_y), Pos2::new(active_span.1 - 1.0, top_y)], Stroke::new(2.0_f32, pal.panel_bg));
                    });
                });
        }
    }
}

impl IdmRustApp {
    fn render_modal_dialogs(&mut self, ctx: &egui::Context) {
        let lang = self.lang;

        // Add URL
        let mut close_add = false;
        let mut pending_cap: Option<CaptureRequest> = None;
        if let Some(ref mut dlg) = self.add_url_dlg {
            egui::Window::new(t(lang, "Nhập địa chỉ tải xuống mới", "Enter new address to download"))
                .collapsible(false)
                .resizable(false)
                .default_width(480.0)
                .show(ctx, |ui| {
                    ui.label(t(lang, "Địa chỉ (URL):", "Address (URL):"));
                    ui.add(egui::TextEdit::singleline(&mut dlg.url).desired_width(450.0));
                    ui.collapsing(t(lang, "Headers tùy chọn (Referer, Cookie, User-Agent)", "Optional Headers"), |ui| {
                        ui.label("Referer:");
                        ui.add(egui::TextEdit::singleline(&mut dlg.referer).desired_width(440.0));
                        ui.label("Cookie:");
                        ui.add(egui::TextEdit::singleline(&mut dlg.cookies).desired_width(440.0));
                        ui.label("User-Agent:");
                        ui.add(egui::TextEdit::singleline(&mut dlg.user_agent).desired_width(440.0));
                    });
                    ui.add_space(8.0);
                    ui.horizontal(|ui| {
                        if ui.button(t(lang, "Đồng ý", "OK")).clicked() && (dlg.url.starts_with("http://") || dlg.url.starts_with("https://")) {
                            pending_cap = Some(CaptureRequest {
                                url: dlg.url.trim().to_string(),
                                referrer: (!dlg.referer.trim().is_empty()).then(|| dlg.referer.trim().to_string()),
                                cookies: (!dlg.cookies.trim().is_empty()).then(|| dlg.cookies.trim().to_string()),
                                user_agent: (!dlg.user_agent.trim().is_empty()).then(|| dlg.user_agent.trim().to_string()),
                                ..Default::default()
                            });
                            close_add = true;
                        }
                        if ui.button(t(lang, "Hủy", "Cancel")).clicked() {
                            close_add = true;
                        }
                    });
                });
        }
        if close_add { self.add_url_dlg = None; }
        if let Some(cap) = pending_cap { self.begin_info_dialog(cap); }

        // Download File Info
        let mut close_info = false;
        let mut start_choice: Option<bool> = None;
        if let Some(ref mut dlg) = self.info_dlg {
            if let Some(ref rx) = dlg.probe_rx {
                if let Ok(res) = rx.try_recv() {
                    match res {
                        Ok(p) => {
                            let dir = PathBuf::from(&dlg.save_as).parent().map(|x| x.to_path_buf()).unwrap_or_else(|| PathBuf::from(self.manager.settings().default_save_directory));
                            dlg.save_as = dir.join(&p.file_name).to_string_lossy().to_string();
                            dlg.category = p.category;
                            dlg.probed = Some(p);
                        }
                        Err(e) => dlg.probe_error = Some(e),
                    }
                    dlg.probe_rx = None;
                }
            }
            let queues = self.manager.get_queues();
            egui::Window::new(t(lang, "Thông tin tệp tải xuống", "Download File Info"))
                .collapsible(false)
                .resizable(false)
                .default_width(540.0)
                .show(ctx, |ui| {
                    ui.horizontal(|ui| {
                        ui.vertical(|ui| {
                            egui::Grid::new("info_form").num_columns(2).spacing([8.0, 5.0]).show(ui, |ui| {
                                ui.label("URL:");
                                ui.add_enabled(false, egui::TextEdit::singleline(&mut dlg.capture.url).desired_width(300.0));
                                ui.end_row();

                                ui.label(t(lang, "Phân loại:", "Category:"));
                                egui::ComboBox::from_id_salt("info_cat").selected_text(format!("{:?}", dlg.category)).show_ui(ui, |ui| {
                                    for c in DownloadCategory::all() { ui.selectable_value(&mut dlg.category, c, format!("{:?}", c)); }
                                });
                                ui.end_row();

                                ui.label(t(lang, "Lưu tại:", "Save As:"));
                                ui.horizontal(|ui| {
                                    ui.add(egui::TextEdit::singleline(&mut dlg.save_as).desired_width(250.0));
                                    if ui.button("...").clicked() {
                                        if let Some(f) = rfd::FileDialog::new().save_file() {
                                            dlg.save_as = f.to_string_lossy().to_string();
                                        }
                                    }
                                });
                                ui.end_row();

                                ui.label(t(lang, "Hàng đợi:", "Queue:"));
                                egui::ComboBox::from_id_salt("info_q").selected_text(&dlg.queue_name).show_ui(ui, |ui| {
                                    for q in &queues { ui.selectable_value(&mut dlg.queue_name, q.name.clone(), &q.name); }
                                });
                                ui.end_row();

                                ui.label(t(lang, "Mô tả:", "Description:"));
                                ui.add(egui::TextEdit::singleline(&mut dlg.description).desired_width(300.0));
                                ui.end_row();

                                ui.label(t(lang, "Số luồng:", "Connections:"));
                                egui::ComboBox::from_id_salt("info_con").selected_text(dlg.connections.to_string()).show_ui(ui, |ui| {
                                    for c in [1, 2, 4, 8, 12, 16] { ui.selectable_value(&mut dlg.connections, c, c.to_string()); }
                                });
                                ui.end_row();
                            });
                        });
                        ui.separator();
                        ui.vertical_centered(|ui| {
                            let (r, _) = ui.allocate_exact_size(Vec2::splat(46.0), egui::Sense::hover());
                            paint_category_icon(ui.painter(), r, dlg.category);
                            if let Some(ref p) = dlg.probed {
                                ui.strong(format_bytes(p.total_bytes, t(lang, "Không rõ", "Unknown")));
                                ui.label(if p.supports_range { "Resume: Yes" } else { "Resume: No" });
                            } else if let Some(ref e) = dlg.probe_error {
                                ui.label(e);
                            } else {
                                ui.label(t(lang, "Đang dò...", "Probing..."));
                            }
                        });
                    });
                    ui.separator();
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        if ui.button(t(lang, "Hủy", "Cancel")).clicked() { close_info = true; }
                        if ui.button(t(lang, "Bắt đầu tải", "Start Download")).clicked() { start_choice = Some(true); close_info = true; }
                        if ui.button(t(lang, "Tải sau", "Download Later")).clicked() { start_choice = Some(false); close_info = true; }
                    });
                });
        }
        if let (Some(start_now), Some(dlg)) = (start_choice, self.info_dlg.as_ref()) {
            let p = PathBuf::from(dlg.save_as.trim());
            let dir = p.parent().map(|x| x.to_string_lossy().to_string());
            let fname = p.file_name().map(|x| x.to_string_lossy().to_string());
            let mut hdrs = HashMap::new();
            if let Some(ref r) = dlg.capture.referrer { hdrs.insert("Referer".to_string(), r.clone()); }
            if let Some(ref u) = dlg.capture.user_agent { hdrs.insert("User-Agent".to_string(), u.clone()); }
            if let Some(ref c) = dlg.capture.cookies { hdrs.insert("Cookie".to_string(), c.clone()); }
            let added = self.manager.add_download(
                dlg.capture.url.clone(),
                fname,
                dir,
                Some(dlg.category),
                dlg.probed.as_ref().and_then(|pr| pr.total_bytes),
                dlg.probed.as_ref().is_some_and(|pr| pr.supports_range),
                Some(dlg.connections),
                hdrs,
                dlg.description.clone(),
                dlg.probed.as_ref().map(|pr| pr.media_type.clone()),
                start_now,
                CompletionPowerAction::None,
                Some(&dlg.queue_name),
            );
            if start_now { self.open_progress_window(&added.id); }
        }
        if close_info { self.info_dlg = None; }

        // Batch URL List
        let mut close_batch = false;
        if let Some(ref mut dlg) = self.batch_dlg {
            let queues = self.manager.get_queues();
            egui::Window::new(t(lang, "Tải hàng loạt (Danh sách URL)", "Add Batch Download (URL List)"))
                .default_width(540.0)
                .show(ctx, |ui| {
                    ui.horizontal(|ui| {
                        ui.label(t(lang, "Mỗi dòng 1 link http/https:", "One http:// or https:// URL per line:"));
                        if ui.button(t(lang, "Nhập từ .txt...", "Import .txt...")).clicked() {
                            if let Some(path) = rfd::FileDialog::new().add_filter("Text", &["txt"]).pick_file() {
                                if let Ok(txt) = std::fs::read_to_string(path) {
                                    dlg.urls_text.push_str(&txt);
                                }
                            }
                        }
                    });
                    egui::ScrollArea::vertical().max_height(180.0).show(ui, |ui| {
                        ui.add(egui::TextEdit::multiline(&mut dlg.urls_text).desired_rows(9).desired_width(510.0));
                    });
                    ui.horizontal(|ui| {
                        ui.label(t(lang, "Hàng đợi:", "Queue:"));
                        egui::ComboBox::from_id_salt("batch_q").selected_text(&dlg.queue_name).show_ui(ui, |ui| {
                            for q in &queues { ui.selectable_value(&mut dlg.queue_name, q.name.clone(), &q.name); }
                        });
                    });
                    ui.horizontal(|ui| {
                        ui.label(t(lang, "Lưu tại:", "Save to:"));
                        ui.add(egui::TextEdit::singleline(&mut dlg.save_dir).desired_width(350.0));
                    });
                    ui.horizontal(|ui| {
                        let add_urls = |start_q: bool, dlg: &BatchDialog| {
                            for line in dlg.urls_text.lines().map(str::trim).filter(|l| l.starts_with("http://") || l.starts_with("https://")) {
                                let name = crate::models::resolve_file_name(None, None, line);
                                self.manager.add_download(
                                    line.to_string(),
                                    Some(name),
                                    Some(dlg.save_dir.clone()),
                                    None, None, false, None,
                                    HashMap::new(), String::new(), None, false, CompletionPowerAction::None, Some(&dlg.queue_name),
                                );
                            }
                            if start_q { self.manager.start_queue(Some(&dlg.queue_name)); }
                        };
                        if ui.button(t(lang, "Thêm vào hàng đợi", "Add to Queue")).clicked() { add_urls(false, dlg); close_batch = true; }
                        if ui.button(t(lang, "Thêm & Chạy Q", "Add & Start Queue")).clicked() { add_urls(true, dlg); close_batch = true; }
                        if ui.button(t(lang, "Hủy", "Cancel")).clicked() { close_batch = true; }
                    });
                });
        }
        if close_batch { self.batch_dlg = None; }

        // Scheduler Window
        let mut close_sched = false;
        let mut open_batch_for_q: Option<String> = None;
        if let Some(ref mut dlg) = self.sched_dlg {
            let queues = self.manager.get_queues();
            egui::Window::new(t(lang, "Lập lịch tải xuống (Scheduler)", "IDM Clone Scheduler"))
                .default_width(680.0)
                .default_height(460.0)
                .show(ctx, |ui| {
                    ui.horizontal(|ui| {
                        // Left column: queues
                        ui.vertical(|ui| {
                            ui.set_width(195.0);
                            ui.strong(t(lang, "Hàng đợi:", "Queues:"));
                            egui::ScrollArea::vertical().max_height(240.0).show(ui, |ui| {
                                for q in &queues {
                                    let active = self.manager.is_queue_active(&q.name);
                                    let lbl = format!("{}{}", if active { "▶ " } else if q.start_at_enabled { "⏰ " } else { "" }, q.name);
                                    if ui.selectable_label(dlg.selected_queue.eq_ignore_ascii_case(&q.name), lbl).clicked() {
                                        if let Some(found) = self.manager.get_queue(&q.name) {
                                            dlg.selected_queue = found.name.clone();
                                            dlg.start_at_enabled = found.start_at_enabled;
                                            dlg.start_time = found.start_time;
                                            dlg.start_once = found.start_once_on_date;
                                            dlg.start_date = found.start_date.unwrap_or_else(|| chrono::Local::now().format("%Y-%m-%d").to_string());
                                            dlg.days = [false; 7];
                                            for d in found.repeat_days_of_week { if (d as usize) < 7 { dlg.days[d as usize] = true; } }
                                            dlg.stop_at_enabled = found.stop_at_enabled;
                                            dlg.stop_time = found.stop_time;
                                            dlg.completion_action = found.completion_action;
                                            dlg.force_power = found.force_power_action;
                                            dlg.max_concurrent = found.max_concurrent_downloads.clamp(1, 10);
                                        }
                                    }
                                }
                            });
                            ui.horizontal(|ui| {
                                ui.add(egui::TextEdit::singleline(&mut dlg.new_queue_name).desired_width(115.0));
                                if ui.button(t(lang, "Tạo", "New")).clicked() && !dlg.new_queue_name.trim().is_empty() {
                                    if let Ok(q) = self.manager.create_queue(&dlg.new_queue_name) {
                                        dlg.selected_queue = q.name;
                                        dlg.new_queue_name.clear();
                                    }
                                }
                            });
                            ui.horizontal(|ui| {
                                if ui.button(t(lang, "Chạy ngay", "Start Now")).clicked() {
                                    self.manager.start_queue(Some(&dlg.selected_queue));
                                }
                                if ui.button(t(lang, "Dừng", "Stop")).clicked() {
                                    let m = Arc::clone(&self.manager);
                                    let qn = dlg.selected_queue.clone();
                                    std::thread::spawn(move || m.stop_queue(Some(&qn)));
                                }
                                if !dlg.selected_queue.eq_ignore_ascii_case(MAIN_QUEUE_NAME) && ui.button(t(lang, "Xóa", "Delete")).clicked() {
                                    self.manager.delete_queue(&dlg.selected_queue);
                                    dlg.selected_queue = MAIN_QUEUE_NAME.to_string();
                                }
                            });
                        });

                        ui.separator();

                        // Right column: tabs
                        ui.vertical(|ui| {
                            ui.horizontal(|ui| {
                                if ui.selectable_label(dlg.tab == 0, t(lang, "Lịch biểu", "Schedule")).clicked() { dlg.tab = 0; }
                                if ui.selectable_label(dlg.tab == 1, t(lang, "Danh sách tệp", "Files in queue")).clicked() { dlg.tab = 1; }
                            });
                            ui.separator();

                            if dlg.tab == 0 {
                                ui.horizontal(|ui| {
                                    ui.checkbox(&mut dlg.start_at_enabled, t(lang, "Bắt đầu tải lúc (HH:mm):", "Start at (HH:mm):"));
                                    ui.add_enabled(dlg.start_at_enabled, egui::TextEdit::singleline(&mut dlg.start_time).desired_width(65.0));
                                });
                                ui.add_enabled_ui(dlg.start_at_enabled, |ui| {
                                    ui.horizontal(|ui| {
                                        ui.radio_value(&mut dlg.start_once, true, t(lang, "1 lần vào ngày:", "One time (yyyy-MM-dd):"));
                                        ui.add_enabled(dlg.start_once, egui::TextEdit::singleline(&mut dlg.start_date).desired_width(95.0));
                                    });
                                    ui.radio_value(&mut dlg.start_once, false, t(lang, "Lặp lại theo thứ:", "Repeat days:"));
                                    ui.horizontal(|ui| {
                                        let day_names = if lang == Lang::Vi { ["CN", "T2", "T3", "T4", "T5", "T6", "T7"] } else { ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"] };
                                        for (i, dn) in day_names.iter().enumerate() {
                                            ui.add_enabled(!dlg.start_once, egui::Checkbox::new(&mut dlg.days[i], *dn));
                                        }
                                    });
                                });
                                ui.separator();
                                ui.horizontal(|ui| {
                                    ui.checkbox(&mut dlg.stop_at_enabled, t(lang, "Tự dừng lúc (HH:mm):", "Stop at (HH:mm):"));
                                    ui.add_enabled(dlg.stop_at_enabled, egui::TextEdit::singleline(&mut dlg.stop_time).desired_width(65.0));
                                });
                                ui.separator();
                                ui.label(t(lang, "Khi tải hết hàng đợi:", "When queue completes:"));
                                egui::ComboBox::from_id_salt("sched_pwr").selected_text(power_label(lang, dlg.completion_action)).show_ui(ui, |ui| {
                                    for a in CompletionPowerAction::all() { ui.selectable_value(&mut dlg.completion_action, a, power_label(lang, a)); }
                                });
                                ui.checkbox(&mut dlg.force_power, t(lang, "Ép đóng ứng dụng nếu bị treo", "Force processes to terminate"));
                            } else {
                                ui.horizontal(|ui| {
                                    ui.label(t(lang, "Số tệp tải cùng lúc:", "Download at same time:"));
                                    egui::ComboBox::from_id_salt("sched_cc").selected_text(dlg.max_concurrent.to_string()).show_ui(ui, |ui| {
                                        for n in 1..=10 { ui.selectable_value(&mut dlg.max_concurrent, n, n.to_string()); }
                                    });
                                });
                                let q_items = self.manager.get_queue_items(&dlg.selected_queue);
                                egui::ScrollArea::vertical().max_height(210.0).show(ui, |ui| {
                                    for (idx, it) in q_items.iter().enumerate() {
                                        let sel = dlg.selected_file_id.as_deref() == Some(it.id.as_str());
                                        let line = format!("{}. {}  ({})", idx + 1, it.file_name, format_bytes(it.total_bytes, "?"));
                                        if ui.selectable_label(sel, line).clicked() {
                                            dlg.selected_file_id = Some(it.id.clone());
                                        }
                                    }
                                });
                                ui.horizontal(|ui| {
                                    if ui.button(t(lang, "Lên", "Up")).clicked() {
                                        if let Some(ref fid) = dlg.selected_file_id { self.manager.move_item_in_queue(&dlg.selected_queue, fid, -1); }
                                    }
                                    if ui.button(t(lang, "Xuống", "Down")).clicked() {
                                        if let Some(ref fid) = dlg.selected_file_id { self.manager.move_item_in_queue(&dlg.selected_queue, fid, 1); }
                                    }
                                    if ui.button(t(lang, "Bỏ khỏi Q", "Remove")).clicked() {
                                        if let Some(ref fid) = dlg.selected_file_id { self.manager.remove_from_queue(&dlg.selected_queue, fid); }
                                    }
                                    if ui.button(t(lang, "Thêm list URL...", "Add URL List...")).clicked() {
                                        open_batch_for_q = Some(dlg.selected_queue.clone());
                                    }
                                });
                            }

                            if let Some(ref err) = dlg.error_msg {
                                ui.colored_label(Color32::RED, err);
                            }
                        });
                    });
                    ui.separator();
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        if ui.button(t(lang, "Đóng", "Close")).clicked() { close_sched = true; }
                        if ui.button(t(lang, "Áp dụng", "Apply")).clicked() {
                            if (dlg.start_at_enabled && scheduler::try_parse_time(&dlg.start_time).is_none())
                                || (dlg.stop_at_enabled && scheduler::try_parse_time(&dlg.stop_time).is_none())
                            {
                                dlg.error_msg = Some(t(lang, "Giờ không hợp lệ (HH:mm).", "Invalid time (HH:mm).").to_string());
                            } else if let Some(mut q) = self.manager.get_queue(&dlg.selected_queue) {
                                q.start_at_enabled = dlg.start_at_enabled;
                                q.start_time = dlg.start_time.trim().to_string();
                                q.start_once_on_date = dlg.start_once;
                                q.start_date = Some(dlg.start_date.trim().to_string());
                                q.repeat_days_of_week = dlg.days.iter().enumerate().filter_map(|(i, &b)| if b { Some(i as u32) } else { None }).collect();
                                q.stop_at_enabled = dlg.stop_at_enabled;
                                q.stop_time = dlg.stop_time.trim().to_string();
                                q.completion_action = dlg.completion_action;
                                q.force_power_action = dlg.force_power;
                                q.max_concurrent_downloads = dlg.max_concurrent.clamp(1, 10);
                                self.manager.save_queue(q);
                                dlg.error_msg = Some("Saved!".to_string());
                            }
                        }
                    });
                });
        }
        if close_sched { self.sched_dlg = None; }
        if let Some(qn) = open_batch_for_q {
            self.batch_dlg = Some(BatchDialog {
                urls_text: String::new(),
                queue_name: qn,
                save_dir: self.manager.settings().default_save_directory,
            });
        }

        // Options Window
        let mut close_opt = false;
        let mut apply_opt: Option<(String, String)> = None;
        let pal_opt = palette(self.dark);
        if let Some(ref mut dlg) = self.options_dlg {
            egui::Window::new(t(lang, "Cấu hình IDM Clone (Rust)", "IDM Clone Configuration (Rust)"))
                .default_width(660.0_f32)
                .show(ctx, |ui| {
                    ui.horizontal(|ui| {
                        if ui.selectable_label(dlg.tab == 0, t(lang, "Chung", "General")).clicked() { dlg.tab = 0; }
                        if ui.selectable_label(dlg.tab == 1, t(lang, "Giới hạn tốc độ", "Speed Limiter")).clicked() { dlg.tab = 1; }
                        if ui.selectable_label(dlg.tab == 2, t(lang, "Tích hợp trình duyệt", "Browser Integration")).clicked() { dlg.tab = 2; }
                    });
                    ui.separator();

                    egui::ScrollArea::vertical().max_height(460.0_f32).show(ui, |ui| {
                    if dlg.tab == 0 {
                        egui::Grid::new("opt_gen").num_columns(2).spacing([10.0, 8.0]).show(ui, |ui| {
                            ui.label(t(lang, "Thư mục lưu:", "Default directory:"));
                            ui.add(egui::TextEdit::singleline(&mut dlg.default_dir).desired_width(360.0_f32));
                            ui.end_row();

                            ui.label(t(lang, "Kết nối/tệp:", "Max connections:"));
                            egui::ComboBox::from_id_salt("opt_mc").selected_text(dlg.max_conn.to_string()).show_ui(ui, |ui| {
                                for c in [1, 2, 4, 8, 12, 16] { ui.selectable_value(&mut dlg.max_conn, c, c.to_string()); }
                            });
                            ui.end_row();

                            ui.label(t(lang, "Giao diện:", "Theme:"));
                            egui::ComboBox::from_id_salt("opt_th").selected_text(&dlg.theme).show_ui(ui, |ui| {
                                ui.selectable_value(&mut dlg.theme, "Light".to_string(), "Light");
                                ui.selectable_value(&mut dlg.theme, "Dark".to_string(), "Dark");
                            });
                            ui.end_row();

                            ui.label(t(lang, "Ngôn ngữ:", "Language:"));
                            egui::ComboBox::from_id_salt("opt_lg").selected_text(&dlg.language).show_ui(ui, |ui| {
                                ui.selectable_value(&mut dlg.language, "vi".to_string(), "Tiếng Việt (vi)");
                                ui.selectable_value(&mut dlg.language, "en".to_string(), "English (en)");
                            });
                            ui.end_row();
                        });
                        ui.add_space(4.0);
                        ui.checkbox(&mut dlg.show_complete, t(lang, "Hiện hộp thoại khi tải xong", "Show complete dialog"));
                        ui.checkbox(&mut dlg.start_with_windows, t(lang, "Khởi động cùng Windows (thu gọn xuống tray)", "Start with Windows (minimized to tray)"));
                    } else if dlg.tab == 1 {
                        ui.checkbox(&mut dlg.global_limit_enabled, t(lang, "Bật giới hạn tốc độ chung", "Enable global speed limit"));
                        ui.horizontal(|ui| {
                            ui.label(t(lang, "Tốc độ tối đa (KB/s):", "Max speed (KB/s):"));
                            ui.add(egui::TextEdit::singleline(&mut dlg.global_limit_kb).desired_width(120.0_f32));
                        });
                    } else {
                        let (is_ok, status_detail) = bridge::native_host_status();
                        let s_info = self.manager.settings();
                        egui::Frame::new()
                            .fill(pal_opt.surface_alt)
                            .stroke(Stroke::new(1.0_f32, pal_opt.border))
                            .inner_margin(Margin::same(10))
                            .show(ui, |ui| {
                                let status_col = if is_ok { pal_opt.green } else { Color32::from_rgb(0xDC, 0x26, 0x26) };
                                let hdr_txt = if is_ok {
                                    t(lang, "Trạng thái: Đã đăng ký Native Messaging Host (Chrome / Edge / Cốc Cốc / Brave)", "Status: Native Messaging Host registered (Chrome / Edge / Brave / Vivaldi)")
                                } else {
                                    t(lang, "Trạng thái: Chưa đăng ký trình duyệt hoặc thiếu tệp cấu hình", "Status: Native Messaging Host not registered or missing manifest")
                                };
                                ui.colored_label(status_col, egui::RichText::new(hdr_txt).strong());
                                ui.add(egui::Label::new(egui::RichText::new(status_detail).color(pal_opt.text_muted)).wrap());
                            });

                        ui.add_space(6.0);
                        egui::Frame::new()
                            .fill(pal_opt.surface_alt)
                            .stroke(Stroke::new(1.0_f32, pal_opt.border))
                            .inner_margin(Margin::same(10))
                            .show(ui, |ui| {
                                let guide = if lang == Lang::Vi {
                                    "Cách cài Extension bắt link trình duyệt (3 bước):\n\
                                     1. Bấm 'Mở thư mục Extension' bên dưới (tự giải nén nếu chạy file Portable).\n\
                                     2. Mở chrome://extensions (hoặc edge://extensions, coccoc://extensions), bật 'Developer mode' -> 'Load unpacked' và chọn thư mục vừa mở.\n\
                                     3. Bấm 'Đăng ký trình duyệt'. Nếu Extension ID khác mặc định, dán ID rồi bấm 'Đăng ký ID'."
                                } else {
                                    "How to enable Browser Capture Extension (3 steps):\n\
                                     1. Click 'Open Extension Folder' below (auto-extracts in Portable mode).\n\
                                     2. Open chrome://extensions (or edge://extensions), enable 'Developer mode' -> 'Load unpacked', and select that folder.\n\
                                     3. Click 'Repair Browser Registration'. If using a custom Extension ID, paste it below and click 'Register ID'."
                                };
                                ui.add(egui::Label::new(guide).wrap());
                            });

                        ui.add_space(8.0);
                        ui.horizontal_wrapped(|ui| {
                            if ui.button(t(lang, "Mở thư mục Extension", "Open Extension Folder")).clicked() {
                                match bridge::locate_or_extract_extension_dir() {
                                    Ok(dir) => {
                                        let _ = std::process::Command::new("explorer.exe").arg(&dir).spawn();
                                        dlg.status_ok = true;
                                        dlg.status_msg = Some(format!(
                                            "{}: {}",
                                            t(lang, "Đã mở thư mục Extension", "Opened extension folder"),
                                            dir.display()
                                        ));
                                    }
                                    Err(e) => {
                                        dlg.status_ok = false;
                                        dlg.status_msg = Some(format!("Error: {}", e));
                                    }
                                }
                            }
                            if ui.button(t(lang, "Đăng ký trình duyệt (Chrome/Edge/Cốc Cốc/Brave)", "Repair Browser Registration")).clicked() {
                                match bridge::register_native_host_default() {
                                    Ok(p) => {
                                        dlg.status_ok = true;
                                        dlg.status_msg = Some(format!(
                                            "{}: {}",
                                            t(lang, "Đăng ký thành công", "Registered successfully"),
                                            p
                                        ));
                                    }
                                    Err(e) => {
                                        dlg.status_ok = false;
                                        dlg.status_msg = Some(format!("Error: {}", e));
                                    }
                                }
                            }
                        });

                        ui.add_space(8.0);
                        ui.horizontal_wrapped(|ui| {
                            ui.strong(format!("Bridge: 127.0.0.1:{}", s_info.bridge_port));
                            ui.label(" | Token:");
                            let mut tok_ro = s_info.bridge_token.clone();
                            ui.add_enabled(false, egui::TextEdit::singleline(&mut tok_ro).desired_width(240.0_f32));
                            if ui.button(t(lang, "Sao chép Token", "Copy Token")).clicked() {
                                ctx.copy_text(s_info.bridge_token.clone());
                                dlg.status_ok = true;
                                dlg.status_msg = Some(t(lang, "Đã sao chép Token vào Clipboard.", "Copied bridge token to clipboard.").to_string());
                            }
                        });

                        ui.add_space(8.0);
                        ui.label(t(lang, "Đăng ký Extension ID tùy chỉnh (nếu trình duyệt cấp ID khác):", "Custom Extension ID (optional):"));
                        ui.horizontal_wrapped(|ui| {
                            ui.add(
                                egui::TextEdit::singleline(&mut dlg.custom_ext_id)
                                    .hint_text("kgakekdkkigdnfpdmdpmiieocibgpocn")
                                    .desired_width(340.0_f32),
                            );
                            if ui.button(t(lang, "Đăng ký ID", "Register ID")).clicked() {
                                if dlg.custom_ext_id.trim().is_empty() {
                                    dlg.status_ok = false;
                                    dlg.status_msg = Some(t(lang, "Vui lòng dán Extension ID (32 ký tự) trước khi đăng ký.", "Please paste a 32-character Extension ID first.").to_string());
                                } else {
                                    match bridge::register_native_host(&dlg.custom_ext_id) {
                                        Ok(p) => {
                                            dlg.status_ok = true;
                                            dlg.status_msg = Some(format!(
                                                "{}: {}",
                                                t(lang, "Đã đăng ký ID tùy chỉnh", "Registered custom ID"),
                                                p
                                            ));
                                        }
                                        Err(e) => {
                                            dlg.status_ok = false;
                                            dlg.status_msg = Some(format!("Error: {}", e));
                                        }
                                    }
                                }
                            }
                        });

                        if let Some(ref m) = dlg.status_msg {
                            ui.add_space(6.0);
                            let col = if dlg.status_ok { pal_opt.green } else { Color32::from_rgb(0xDC, 0x26, 0x26) };
                            ui.add(egui::Label::new(egui::RichText::new(m).color(col).strong()).wrap());
                        }
                    }
                    });

                    ui.separator();
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        if ui.button(t(lang, "Hủy", "Cancel")).clicked() { close_opt = true; }
                        if ui.button(t(lang, "Đồng ý", "OK")).clicked() {
                            let _ = set_startup_enabled(dlg.start_with_windows);
                            let mut s = self.manager.settings();
                            s.default_save_directory = dlg.default_dir.clone();
                            s.default_max_connections = dlg.max_conn;
                            s.max_concurrent_downloads = dlg.max_concurrent;
                            s.theme = dlg.theme.clone();
                            s.language = dlg.language.clone();
                            s.ffmpeg_path = dlg.ffmpeg_path.clone();
                            s.show_complete_dialog = dlg.show_complete;
                            s.start_with_windows = dlg.start_with_windows;
                            s.global_speed_limit_bytes_per_sec = if dlg.global_limit_enabled {
                                dlg.global_limit_kb.trim().parse::<u64>().ok().filter(|&k| k > 0).map(|k| k * 1024)
                            } else {
                                None
                            };
                            self.manager.save_settings(s);
                            apply_opt = Some((dlg.theme.clone(), dlg.language.clone()));
                            close_opt = true;
                        }
                    });
                });
        }
        if let Some((th, lg)) = apply_opt {
            self.sync_theme_and_lang(ctx, th.eq_ignore_ascii_case("Dark"), Lang::from_code(&lg));
        }
        if close_opt { self.options_dlg = None; }

        // Download Complete popups
        self.complete_dlgs.retain(|cd| {
            let mut keep = true;
            egui::Window::new(t(lang, "Tải xuống hoàn tất", "Download complete"))
                .id(egui::Id::new(format!("done_{}", cd.file_name)))
                .collapsible(false)
                .resizable(false)
                .show(ctx, |ui| {
                    ui.strong(t(lang, "Đã tải xuống thành công!", "Download completed successfully!"));
                    ui.label(&cd.file_name);
                    ui.label(format_bytes(Some(cd.size_bytes), "0 B"));
                    ui.horizontal(|ui| {
                        if ui.button(t(lang, "Mở tệp", "Open")).clicked() { open_file(&cd.full_path); keep = false; }
                        if ui.button(t(lang, "Mở thư mục", "Open Folder")).clicked() { open_containing_folder(&cd.full_path, &PathBuf::from(&cd.save_dir)); keep = false; }
                        if ui.button(t(lang, "Đóng", "Close")).clicked() { keep = false; }
                    });
                });
            keep
        });

        if self.about_open {
            egui::Window::new(t(lang, "Giới thiệu", "About"))
                .collapsible(false)
                .resizable(false)
                .show(ctx, |ui| {
                    ui.strong(format!("IDM Clone Rust Edition v{}", APP_VERSION));
                    ui.label("Native Rust (Tokio + egui/eframe) multi-segment HTTP/HLS Downloader.");
                    if ui.button("OK").clicked() { self.about_open = false; }
                });
        }
    }
}

fn write_color_image_bmp(path: &std::path::Path, img: &egui::ColorImage) {
    let w = img.width() as i32;
    let h = img.height() as i32;
    if w <= 0 || h <= 0 {
        return;
    }
    let pixel_bytes = (w as usize) * (h as usize) * 4;
    let file_size = 54 + pixel_bytes;
    let mut out = Vec::with_capacity(file_size);
    // BITMAPFILEHEADER (14 bytes)
    out.extend_from_slice(b"BM");
    out.extend_from_slice(&(file_size as u32).to_le_bytes());
    out.extend_from_slice(&0u32.to_le_bytes());
    out.extend_from_slice(&54u32.to_le_bytes());
    // BITMAPINFOHEADER (40 bytes), negative height = top-down
    out.extend_from_slice(&40u32.to_le_bytes());
    out.extend_from_slice(&w.to_le_bytes());
    out.extend_from_slice(&(-h).to_le_bytes());
    out.extend_from_slice(&1u16.to_le_bytes());
    out.extend_from_slice(&32u16.to_le_bytes());
    out.extend_from_slice(&0u32.to_le_bytes());
    out.extend_from_slice(&(pixel_bytes as u32).to_le_bytes());
    out.extend_from_slice(&2835i32.to_le_bytes());
    out.extend_from_slice(&2835i32.to_le_bytes());
    out.extend_from_slice(&0u32.to_le_bytes());
    out.extend_from_slice(&0u32.to_le_bytes());
    for px in &img.pixels {
        let [r, g, b, a] = px.to_srgba_unmultiplied();
        out.extend_from_slice(&[b, g, r, a]);
    }
    let _ = std::fs::write(path, out);
}

fn build_visual_qa_sample_items() -> Vec<DownloadItem> {
    let total = 1_288_490_188u64;
    let chunk = total / 8;
    let pcts = [0.78, 0.65, 0.71, 0.54, 0.62, 0.69, 0.59, 0.58];
    let mut segs = Vec::with_capacity(8);
    let mut sum_dl = 0u64;
    for (i, &p) in pcts.iter().enumerate() {
        let s = i as u64 * chunk;
        let e = if i == 7 { total - 1 } else { (i as u64 + 1) * chunk - 1 };
        let dl = (((e - s + 1) as f64) * p) as u64;
        sum_dl += dl;
        segs.push(DownloadSegment {
            index: i,
            start_byte: s,
            end_byte: e,
            downloaded_bytes: dl,
            status: SegmentStatus::Receiving,
            temp_file_path: String::new(),
            retry_count: 0,
            last_error: None,
            current_speed_bytes_per_sec: 2_415_000.0,
        });
    }
    let now = chrono::Utc::now();
    vec![
        DownloadItem {
            id: "qa1".to_string(),
            url: "https://releases.ubuntu.com/24.04/ubuntu-24.04.1-desktop-amd64.iso".to_string(),
            final_url: "https://releases.ubuntu.com/24.04/ubuntu-24.04.1-desktop-amd64.iso".to_string(),
            file_name: "ubuntu-24.04.1-desktop-amd64.iso".to_string(),
            save_directory: r"C:\Users\k9\Downloads\IdmClone".to_string(),
            category: DownloadCategory::Compressed,
            total_bytes: Some(total),
            downloaded_bytes: sum_dl,
            status: DownloadStatus::Downloading,
            supports_range: true,
            max_connections: 8,
            speed_limit_bytes_per_sec: None,
            headers: HashMap::new(),
            description: "Ubuntu Desktop 24.04 LTS ISO".to_string(),
            queue_name: MAIN_QUEUE_NAME.to_string(),
            media_type: "Direct".to_string(),
            created_at: now,
            last_try_at: Some(now),
            completed_at: None,
            last_error: None,
            segments: segs,
            current_speed_bytes_per_sec: 19_320_000.0,
            eta_seconds: Some(22.0),
            open_folder_on_complete: false,
            exit_app_on_complete: false,
            power_action_on_complete: CompletionPowerAction::None,
            force_power_action: false,
            wait_for_all_before_power: true,
        },
        DownloadItem {
            id: "qa2".to_string(),
            url: "https://cdn.example.com/AOE2_HD_Pack.zip".to_string(),
            final_url: "https://cdn.example.com/AOE2_HD_Pack.zip".to_string(),
            file_name: "AOE2_HD_Pack.zip".to_string(),
            save_directory: r"C:\Users\k9\Downloads\IdmClone".to_string(),
            category: DownloadCategory::Compressed,
            total_bytes: Some(542_113_792),
            downloaded_bytes: 542_113_792,
            status: DownloadStatus::Completed,
            supports_range: true,
            max_connections: 8,
            speed_limit_bytes_per_sec: None,
            headers: HashMap::new(),
            description: "Game Archive".to_string(),
            queue_name: MAIN_QUEUE_NAME.to_string(),
            media_type: "Direct".to_string(),
            created_at: now,
            last_try_at: Some(now),
            completed_at: Some(now),
            last_error: None,
            segments: Vec::new(),
            current_speed_bytes_per_sec: 0.0,
            eta_seconds: None,
            open_folder_on_complete: false,
            exit_app_on_complete: false,
            power_action_on_complete: CompletionPowerAction::None,
            force_power_action: false,
            wait_for_all_before_power: true,
        },
        DownloadItem {
            id: "qa3".to_string(),
            url: "https://media.example.com/Demo_4K_60fps.mp4".to_string(),
            final_url: "https://media.example.com/Demo_4K_60fps.mp4".to_string(),
            file_name: "Demo_4K_60fps.mp4".to_string(),
            save_directory: r"C:\Users\k9\Downloads\IdmClone".to_string(),
            category: DownloadCategory::Video,
            total_bytes: Some(418_381_824),
            downloaded_bytes: 172_373_311,
            status: DownloadStatus::Paused,
            supports_range: true,
            max_connections: 8,
            speed_limit_bytes_per_sec: None,
            headers: HashMap::new(),
            description: "4K Demo Video".to_string(),
            queue_name: MAIN_QUEUE_NAME.to_string(),
            media_type: "Direct".to_string(),
            created_at: now,
            last_try_at: Some(now),
            completed_at: None,
            last_error: None,
            segments: Vec::new(),
            current_speed_bytes_per_sec: 0.0,
            eta_seconds: None,
            open_folder_on_complete: false,
            exit_app_on_complete: false,
            power_action_on_complete: CompletionPowerAction::None,
            force_power_action: false,
            wait_for_all_before_power: true,
        },
        DownloadItem {
            id: "qa4".to_string(),
            url: "https://dl.example.com/Rust_Systems_Guide.pdf".to_string(),
            final_url: "https://dl.example.com/Rust_Systems_Guide.pdf".to_string(),
            file_name: "Rust_Systems_Guide.pdf".to_string(),
            save_directory: r"C:\Users\k9\Downloads\IdmClone".to_string(),
            category: DownloadCategory::Documents,
            total_bytes: Some(18_432_000),
            downloaded_bytes: 0,
            status: DownloadStatus::Queued,
            supports_range: true,
            max_connections: 8,
            speed_limit_bytes_per_sec: None,
            headers: HashMap::new(),
            description: "Technical PDF".to_string(),
            queue_name: MAIN_QUEUE_NAME.to_string(),
            media_type: "Direct".to_string(),
            created_at: now,
            last_try_at: None,
            completed_at: None,
            last_error: None,
            segments: Vec::new(),
            current_speed_bytes_per_sec: 0.0,
            eta_seconds: None,
            open_folder_on_complete: false,
            exit_app_on_complete: false,
            power_action_on_complete: CompletionPowerAction::None,
            force_power_action: false,
            wait_for_all_before_power: true,
        },
    ]
}
