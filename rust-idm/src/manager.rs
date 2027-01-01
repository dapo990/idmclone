use crate::downloader::{build_http_client, download_hls, download_multi_segment, probe_url};
use crate::models::{
    sanitize_file_name, AppSettings, CompletionPowerAction, DownloadCategory, DownloadItem, DownloadQueue,
    DownloadStatus, ProbeResult, MAIN_QUEUE_NAME,
};
use crate::scheduler;
use crate::storage::{PersistedState, StateStore};
use crate::throttler::SpeedThrottler;
use reqwest::Client;
use std::collections::{HashMap, HashSet};
use std::path::PathBuf;
use std::sync::{Arc, RwLock as StdRwLock};
use tokio::sync::{mpsc, watch, RwLock};
use tokio::task::JoinHandle;

#[derive(Debug, Clone)]
pub enum ManagerEvent {
    DownloadStarted(String),
    DownloadCompleted(String),
    QueueCompletedWithAction(DownloadQueue, CompletionPowerAction, bool),
}

struct ActiveRun {
    cancel_tx: watch::Sender<bool>,
    item_throttler: Arc<SpeedThrottler>,
    handle: JoinHandle<()>,
}

pub struct DownloadManager {
    store: StateStore,
    temp_root: PathBuf,
    http_client: Client,
    global_throttler: Arc<SpeedThrottler>,
    settings: StdRwLock<AppSettings>,
    items: StdRwLock<HashMap<String, Arc<RwLock<DownloadItem>>>>,
    queues: StdRwLock<Vec<DownloadQueue>>,
    running_queues: StdRwLock<HashSet<String>>,
    active_runs: StdRwLock<HashMap<String, ActiveRun>>,
    event_tx: mpsc::UnboundedSender<ManagerEvent>,
    rt: tokio::runtime::Handle,
}

impl DownloadManager {
    pub fn new(
        rt: tokio::runtime::Handle,
        event_tx: mpsc::UnboundedSender<ManagerEvent>,
        store: Option<StateStore>,
        temp_root: Option<PathBuf>,
    ) -> Arc<Self> {
        let store = store.unwrap_or_else(|| StateStore::new(None));
        let loaded = store.load();
        let _ = std::fs::create_dir_all(&loaded.settings.default_save_directory);

        let temp_root = temp_root.unwrap_or_else(|| StateStore::default_data_dir().join("Temp"));
        let _ = std::fs::create_dir_all(&temp_root);

        let global_throttler = Arc::new(SpeedThrottler::new(loaded.settings.global_speed_limit_bytes_per_sec));
        let mut item_map = HashMap::new();
        for item in loaded.downloads {
            item_map.insert(item.id.clone(), Arc::new(RwLock::new(item)));
        }

        let mgr = Arc::new(Self {
            store,
            temp_root,
            http_client: build_http_client(),
            global_throttler,
            settings: StdRwLock::new(loaded.settings),
            items: StdRwLock::new(item_map),
            queues: StdRwLock::new(loaded.queues),
            running_queues: StdRwLock::new(HashSet::new()),
            active_runs: StdRwLock::new(HashMap::new()),
            event_tx,
            rt,
        });

        let weak_mgr = Arc::downgrade(&mgr);
        std::thread::spawn(move || {
            loop {
                std::thread::sleep(std::time::Duration::from_secs(5));
                let Some(sched_mgr) = weak_mgr.upgrade() else {
                    break;
                };
                let now = chrono::Local::now().naive_local();
                sched_mgr.evaluate_schedules(now);
            }
        });

        mgr
    }

    pub fn settings(&self) -> AppSettings {
        self.settings.read().unwrap().clone()
    }

    pub fn save_settings(&self, updated: AppSettings) {
        let _ = std::fs::create_dir_all(&updated.default_save_directory);
        self.global_throttler.set_limit(updated.global_speed_limit_bytes_per_sec);
        *self.settings.write().unwrap() = updated;
        self.persist();
    }

    #[allow(dead_code)]
    pub fn update_global_speed_limit(&self, limit: Option<u64>) {
        let normalized = limit.filter(|&v| v > 0);
        {
            let mut s = self.settings.write().unwrap();
            s.global_speed_limit_bytes_per_sec = normalized;
        }
        self.global_throttler.set_limit(normalized);
        self.persist();
    }

    pub fn persist(&self) {
        let settings = self.settings();
        let queues = self.queues.read().unwrap().clone();
        let item_arcs: Vec<Arc<RwLock<DownloadItem>>> = self.items.read().unwrap().values().cloned().collect();
        let downloads: Vec<DownloadItem> = item_arcs
            .into_iter()
            .filter_map(|arc| arc.try_read().ok().map(|g| g.clone()))
            .collect();
        self.store.save(&PersistedState { settings, downloads, queues });
    }

    pub fn get_all_downloads(&self) -> Vec<DownloadItem> {
        let arcs: Vec<_> = self.items.read().unwrap().values().cloned().collect();
        let mut out: Vec<DownloadItem> = arcs
            .into_iter()
            .filter_map(|arc| arc.try_read().ok().map(|g| g.clone()))
            .collect();
        out.sort_by(|a, b| b.created_at.cmp(&a.created_at));
        out
    }

    pub fn get_download(&self, id: &str) -> Option<DownloadItem> {
        let arc = self.items.read().unwrap().get(id).cloned()?;
        arc.try_read().ok().map(|g| g.clone())
    }

    pub fn with_download_mut<F: FnOnce(&mut DownloadItem)>(&self, id: &str, f: F) {
        if let Some(arc) = self.items.read().unwrap().get(id).cloned() {
            let mut guard = arc.blocking_write();
            f(&mut guard);
        }
    }

    pub fn probe_blocking(
        &self,
        url: &str,
        headers: &HashMap<String, String>,
        suggested: Option<&str>,
    ) -> Result<ProbeResult, String> {
        let client = self.http_client.clone();
        let url_s = url.to_string();
        let hdrs = headers.clone();
        let sug = suggested.map(|s| s.to_string());
        self.rt.block_on(async move {
            probe_url(&client, &url_s, &hdrs, sug.as_deref()).await
        })
    }

    pub fn add_download(
        self: &Arc<Self>,
        url: String,
        file_name: Option<String>,
        save_directory: Option<String>,
        category: Option<DownloadCategory>,
        total_bytes: Option<u64>,
        supports_range: bool,
        max_connections: Option<usize>,
        headers: HashMap<String, String>,
        description: String,
        media_type: Option<String>,
        start_immediately: bool,
        power_action: CompletionPowerAction,
        queue_name: Option<&str>,
    ) -> DownloadItem {
        let s = self.settings();
        let resolved_queue = self.resolve_queue_name(queue_name);
        let clean_name = sanitize_file_name(file_name.as_deref()).unwrap_or_else(|| "download.bin".to_string());
        let cat = category.unwrap_or_else(|| DownloadCategory::from_file_name(&clean_name));
        let item = DownloadItem {
            id: uuid::Uuid::new_v4().simple().to_string(),
            url: url.clone(),
            final_url: url,
            file_name: clean_name,
            save_directory: save_directory.filter(|d| !d.trim().is_empty()).unwrap_or(s.default_save_directory),
            category: cat,
            total_bytes,
            downloaded_bytes: 0,
            status: DownloadStatus::Queued,
            supports_range,
            max_connections: max_connections.unwrap_or(s.default_max_connections).clamp(1, 16),
            speed_limit_bytes_per_sec: None,
            headers,
            description,
            queue_name: resolved_queue.clone(),
            media_type: media_type.unwrap_or_else(|| "Direct".to_string()),
            created_at: chrono::Utc::now(),
            last_try_at: None,
            completed_at: None,
            last_error: None,
            segments: Vec::new(),
            current_speed_bytes_per_sec: 0.0,
            eta_seconds: None,
            open_folder_on_complete: false,
            exit_app_on_complete: power_action == CompletionPowerAction::ExitApp,
            power_action_on_complete: if matches!(power_action, CompletionPowerAction::None | CompletionPowerAction::ExitApp) {
                CompletionPowerAction::None
            } else {
                power_action
            },
            force_power_action: false,
            wait_for_all_before_power: true,
        };

        let id = item.id.clone();
        self.items.write().unwrap().insert(id.clone(), Arc::new(RwLock::new(item.clone())));
        {
            let mut qs = self.queues.write().unwrap();
            if let Some(q) = qs.iter_mut().find(|x| x.name.eq_ignore_ascii_case(&resolved_queue)) {
                if !q.ordered_item_ids.iter().any(|x| x.eq_ignore_ascii_case(&id)) {
                    q.ordered_item_ids.push(id.clone());
                }
            }
        }
        self.persist();

        if start_immediately {
            self.start_download(&id);
        }
        item
    }

    pub fn start_download(self: &Arc<Self>, id: &str) -> bool {
        let Some(item_arc) = self.items.read().unwrap().get(id).cloned() else {
            return false;
        };

        {
            let guard = item_arc.blocking_read();
            if guard.status == DownloadStatus::Completed {
                return false;
            }
        }

        if self.active_runs.read().unwrap().contains_key(id) {
            return false;
        }

        let speed_limit = item_arc.blocking_read().speed_limit_bytes_per_sec;
        let item_throttler = Arc::new(SpeedThrottler::new(speed_limit));
        let (cancel_tx, cancel_rx) = watch::channel(false);

        let mgr = Arc::clone(self);
        let id_owned = id.to_string();
        let client = self.http_client.clone();
        let temp_root = self.temp_root.clone();
        let global_t = Arc::clone(&self.global_throttler);
        let item_t = Arc::clone(&item_throttler);
        let ffmpeg_path = self.settings().ffmpeg_path;

        let _ = self.event_tx.send(ManagerEvent::DownloadStarted(id_owned.clone()));

        let handle = self.rt.spawn(async move {
            let media_type = item_arc.read().await.media_type.clone();
            let on_progress: Arc<dyn Fn() + Send + Sync> = Arc::new(|| {});
            let res = if media_type.eq_ignore_ascii_case("Hls") {
                download_hls(&client, Arc::clone(&item_arc), &ffmpeg_path, &temp_root, global_t, item_t, cancel_rx, on_progress).await
            } else {
                download_multi_segment(&client, Arc::clone(&item_arc), &temp_root, global_t, item_t, cancel_rx, on_progress).await
            };

            if let Err(e) = res {
                let mut g = item_arc.write().await;
                if g.status != DownloadStatus::Paused {
                    g.status = DownloadStatus::Error;
                    g.last_error = Some(e);
                }
            }

            let (status, q_name) = {
                let g = item_arc.read().await;
                (g.status, g.queue_name.clone())
            };

            mgr.active_runs.write().unwrap().remove(&id_owned);
            mgr.persist();

            if status == DownloadStatus::Completed {
                let _ = mgr.event_tx.send(ManagerEvent::DownloadCompleted(id_owned));
            }

            if mgr.is_queue_active(&q_name) {
                let mgr_p = Arc::clone(&mgr);
                std::thread::spawn(move || mgr_p.try_pump_queue(&q_name));
            }
        });

        self.active_runs.write().unwrap().insert(
            id.to_string(),
            ActiveRun { cancel_tx, item_throttler, handle },
        );
        true
    }

    pub fn pause_download(&self, id: &str) {
        let run_opt = self.active_runs.write().unwrap().remove(id);
        if let Some(run) = run_opt {
            let _ = run.cancel_tx.send(true);
            let _ = self.rt.block_on(async { run.handle.await });
        } else if let Some(arc) = self.items.read().unwrap().get(id).cloned() {
            let mut g = arc.blocking_write();
            if g.status == DownloadStatus::Queued {
                g.status = DownloadStatus::Paused;
            }
        }
        self.persist();
    }

    pub fn pause_all(&self) {
        self.running_queues.write().unwrap().clear();
        let runs: Vec<ActiveRun> = self.active_runs.write().unwrap().drain().map(|(_, r)| r).collect();
        for r in &runs {
            let _ = r.cancel_tx.send(true);
        }
        for r in runs {
            let _ = self.rt.block_on(async { r.handle.await });
        }
        self.persist();
    }

    pub fn remove_download(&self, id: &str, delete_file: bool) {
        self.pause_download(id);
        let removed = self.items.write().unwrap().remove(id);
        {
            let mut qs = self.queues.write().unwrap();
            for q in qs.iter_mut() {
                q.ordered_item_ids.retain(|x| !x.eq_ignore_ascii_case(id));
            }
        }
        let temp_dir = self.temp_root.join(id);
        let _ = std::fs::remove_dir_all(temp_dir);
        if delete_file {
            if let Some(arc) = removed {
                let path = arc.blocking_read().full_path();
                if path.exists() {
                    let _ = std::fs::remove_file(path);
                }
            }
        }
        self.persist();
    }

    pub fn update_speed_limit(&self, id: &str, limit: Option<u64>) {
        let normalized = limit.filter(|&v| v > 0);
        if let Some(arc) = self.items.read().unwrap().get(id).cloned() {
            arc.blocking_write().speed_limit_bytes_per_sec = normalized;
        }
        if let Some(run) = self.active_runs.read().unwrap().get(id) {
            run.item_throttler.set_limit(normalized);
        }
        self.persist();
    }

    pub fn get_queues(&self) -> Vec<DownloadQueue> {
        self.queues.read().unwrap().clone()
    }

    pub fn get_queue(&self, name: &str) -> Option<DownloadQueue> {
        self.queues
            .read()
            .unwrap()
            .iter()
            .find(|q| q.name.eq_ignore_ascii_case(name.trim()))
            .cloned()
    }

    pub fn is_queue_active(&self, name: &str) -> bool {
        self.running_queues.read().unwrap().iter().any(|x| x.eq_ignore_ascii_case(name.trim()))
    }

    pub fn is_any_queue_running(&self) -> bool {
        !self.running_queues.read().unwrap().is_empty()
    }

    fn resolve_queue_name(&self, requested: Option<&str>) -> String {
        if let Some(req) = requested {
            let qs = self.queues.read().unwrap();
            if let Some(found) = qs.iter().find(|q| q.name.eq_ignore_ascii_case(req.trim())) {
                return found.name.clone();
            }
        }
        MAIN_QUEUE_NAME.to_string()
    }

    pub fn create_queue(&self, name: &str) -> Result<DownloadQueue, String> {
        let clean = name.trim();
        if clean.is_empty() {
            return Err("Queue name cannot be empty.".to_string());
        }
        let max_c = self.settings().max_concurrent_downloads.clamp(1, 10);
        let created = {
            let mut qs = self.queues.write().unwrap();
            if qs.iter().any(|q| q.name.eq_ignore_ascii_case(clean)) {
                return Err(format!("Queue '{}' already exists.", clean));
            }
            let q = DownloadQueue {
                name: clean.to_string(),
                is_system_queue: false,
                max_concurrent_downloads: max_c,
                ..Default::default()
            };
            qs.push(q.clone());
            q
        };
        self.persist();
        Ok(created)
    }

    pub fn delete_queue(&self, name: &str) -> bool {
        let clean = name.trim();
        {
            let mut qs = self.queues.write().unwrap();
            let Some(pos) = qs.iter().position(|q| q.name.eq_ignore_ascii_case(clean)) else {
                return false;
            };
            if qs[pos].is_system_queue {
                return false;
            }
            let q_name = qs[pos].name.clone();
            qs.remove(pos);
            self.running_queues.write().unwrap().remove(&q_name);

            let arcs: Vec<_> = self.items.read().unwrap().values().cloned().collect();
            let mut moved_ids = Vec::new();
            for arc in arcs {
                let mut g = arc.blocking_write();
                if g.queue_name.eq_ignore_ascii_case(&q_name) {
                    g.queue_name = MAIN_QUEUE_NAME.to_string();
                    moved_ids.push(g.id.clone());
                }
            }
            if let Some(main_q) = qs.iter_mut().find(|q| q.name.eq_ignore_ascii_case(MAIN_QUEUE_NAME)) {
                for mid in moved_ids {
                    if !main_q.ordered_item_ids.iter().any(|x| x == &mid) {
                        main_q.ordered_item_ids.push(mid);
                    }
                }
            }
        }
        self.persist();
        true
    }

    pub fn save_queue(&self, updated: DownloadQueue) {
        {
            let mut qs = self.queues.write().unwrap();
            if let Some(existing) = qs.iter_mut().find(|q| q.name.eq_ignore_ascii_case(&updated.name)) {
                let sys = existing.is_system_queue;
                let exact_name = existing.name.clone();
                *existing = updated;
                existing.name = exact_name;
                existing.is_system_queue = sys;
                existing.max_concurrent_downloads = existing.max_concurrent_downloads.clamp(1, 10);
            }
        }
        self.persist();
    }

    pub fn assign_to_queue(&self, download_id: &str, queue_name: &str) {
        let target = self.resolve_queue_name(Some(queue_name));
        if let Some(arc) = self.items.read().unwrap().get(download_id).cloned() {
            arc.blocking_write().queue_name = target.clone();
        }
        {
            let mut qs = self.queues.write().unwrap();
            for q in qs.iter_mut() {
                q.ordered_item_ids.retain(|x| !x.eq_ignore_ascii_case(download_id));
            }
            if let Some(q) = qs.iter_mut().find(|x| x.name.eq_ignore_ascii_case(&target)) {
                q.ordered_item_ids.push(download_id.to_string());
            }
        }
        self.persist();
    }

    pub fn move_item_in_queue(&self, queue_name: &str, download_id: &str, delta: isize) {
        if delta == 0 {
            return;
        }
        let items_snapshot = self.get_queue_items(queue_name);
        {
            let mut qs = self.queues.write().unwrap();
            if let Some(q) = qs.iter_mut().find(|x| x.name.eq_ignore_ascii_case(queue_name)) {
                for it in &items_snapshot {
                    if !q.ordered_item_ids.iter().any(|x| x == &it.id) {
                        q.ordered_item_ids.push(it.id.clone());
                    }
                }
                if let Some(idx) = q.ordered_item_ids.iter().position(|x| x == download_id) {
                    let new_idx = (idx as isize + delta).clamp(0, q.ordered_item_ids.len() as isize - 1) as usize;
                    if new_idx != idx {
                        let id = q.ordered_item_ids.remove(idx);
                        q.ordered_item_ids.insert(new_idx, id);
                    }
                }
            }
        }
        self.persist();
    }

    pub fn remove_from_queue(&self, queue_name: &str, download_id: &str) {
        {
            let mut qs = self.queues.write().unwrap();
            if let Some(q) = qs.iter_mut().find(|x| x.name.eq_ignore_ascii_case(queue_name)) {
                q.ordered_item_ids.retain(|x| x != download_id);
                if !q.is_system_queue {
                    if let Some(arc) = self.items.read().unwrap().get(download_id).cloned() {
                        arc.blocking_write().queue_name = MAIN_QUEUE_NAME.to_string();
                    }
                    if let Some(main_q) = qs.iter_mut().find(|x| x.is_system_queue) {
                        if !main_q.ordered_item_ids.iter().any(|x| x == download_id) {
                            main_q.ordered_item_ids.push(download_id.to_string());
                        }
                    }
                }
            }
        }
        self.persist();
    }

    pub fn get_queue_items(&self, queue_name: &str) -> Vec<DownloadItem> {
        let order: Vec<String> = self
            .queues
            .read()
            .unwrap()
            .iter()
            .find(|q| q.name.eq_ignore_ascii_case(queue_name))
            .map(|q| q.ordered_item_ids.clone())
            .unwrap_or_default();

        let rank: HashMap<String, usize> = order.into_iter().enumerate().map(|(i, id)| (id, i)).collect();
        let mut items: Vec<DownloadItem> = self
            .get_all_downloads()
            .into_iter()
            .filter(|i| i.status != DownloadStatus::Completed && i.queue_name.eq_ignore_ascii_case(queue_name))
            .collect();
        items.sort_by_key(|i| (rank.get(&i.id).copied().unwrap_or(usize::MAX), i.created_at));
        items
    }

    pub fn start_queue(self: &Arc<Self>, queue_name: Option<&str>) {
        let target = self.resolve_queue_name(queue_name);
        self.running_queues.write().unwrap().insert(target.clone());
        self.try_pump_queue(&target);
    }

    pub fn stop_queue(&self, queue_name: Option<&str>) {
        let Some(name) = queue_name else {
            self.pause_all();
            return;
        };
        let target = self.resolve_queue_name(Some(name));
        self.running_queues.write().unwrap().retain(|q| !q.eq_ignore_ascii_case(&target));
        let matching_ids: Vec<String> = self
            .get_all_downloads()
            .into_iter()
            .filter(|i| i.queue_name.eq_ignore_ascii_case(&target))
            .map(|i| i.id)
            .collect();
        for id in matching_ids {
            self.pause_download(&id);
        }
    }

    pub fn evaluate_schedules(self: &Arc<Self>, local_now: chrono::NaiveDateTime) {
        let key = scheduler::minute_stamp(local_now);
        let mut to_start = Vec::new();
        let mut to_stop = Vec::new();
        {
            let mut qs = self.queues.write().unwrap();
            for q in qs.iter_mut() {
                if scheduler::should_trigger_start(q, local_now) {
                    q.last_triggered_start_minute = Some(key.clone());
                    to_start.push(q.name.clone());
                }
                if scheduler::should_trigger_stop(q, local_now) {
                    q.last_triggered_stop_minute = Some(key.clone());
                    to_stop.push(q.name.clone());
                }
            }
        }
        for name in to_start {
            self.start_queue(Some(&name));
        }
        for name in to_stop {
            self.stop_queue(Some(&name));
        }
    }

    fn try_pump_queue(self: &Arc<Self>, queue_name: &str) {
        if !self.is_queue_active(queue_name) {
            return;
        }
        let max_c = self
            .get_queue(queue_name)
            .map(|q| q.max_concurrent_downloads.clamp(1, 10))
            .unwrap_or(3);

        let queue_items = self.get_queue_items(queue_name);
        let active_in_q = queue_items
            .iter()
            .filter(|i| self.active_runs.read().unwrap().contains_key(&i.id))
            .count();

        let waiting: Vec<DownloadItem> = queue_items
            .into_iter()
            .filter(|i| matches!(i.status, DownloadStatus::Queued | DownloadStatus::Paused))
            .collect();

        if active_in_q == 0 && waiting.is_empty() {
            self.running_queues.write().unwrap().retain(|q| !q.eq_ignore_ascii_case(queue_name));
            if let Some(q) = self.get_queue(queue_name) {
                if q.completion_action != CompletionPowerAction::None {
                    let _ = self.event_tx.send(ManagerEvent::QueueCompletedWithAction(
                        q.clone(),
                        q.completion_action,
                        q.force_power_action,
                    ));
                }
            }
            return;
        }

        let slots = max_c.saturating_sub(active_in_q);
        for item in waiting.into_iter().take(slots) {
            self.start_download(&item.id);
        }
    }
}
