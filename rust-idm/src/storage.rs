use crate::models::{AppSettings, DownloadItem, DownloadQueue, DownloadStatus, SegmentStatus, MAIN_QUEUE_NAME};
use serde::{Deserialize, Serialize};
use std::fs;
use std::path::{Path, PathBuf};

#[derive(Debug, Clone, Serialize, Deserialize, Default)]
pub struct PersistedState {
    pub settings: AppSettings,
    pub downloads: Vec<DownloadItem>,
    pub queues: Vec<DownloadQueue>,
}

pub struct StateStore {
    state_path: PathBuf,
}

impl StateStore {
    pub fn default_data_dir() -> PathBuf {
        std::env::var("LOCALAPPDATA")
            .map(PathBuf::from)
            .unwrap_or_else(|_| PathBuf::from("."))
            .join("IdmCloneRust")
    }

    pub fn new(state_path: Option<PathBuf>) -> Self {
        let path = state_path.unwrap_or_else(|| Self::default_data_dir().join("state.json"));
        if let Some(parent) = path.parent() {
            let _ = fs::create_dir_all(parent);
        }
        Self { state_path: path }
    }

    #[allow(dead_code)]
    pub fn state_path(&self) -> &Path {
        &self.state_path
    }

    pub fn load(&self) -> PersistedState {
        let existed = self.state_path.exists();
        let mut state = if existed {
            fs::read_to_string(&self.state_path)
                .ok()
                .and_then(|s| serde_json::from_str::<PersistedState>(&s).ok())
                .unwrap_or_default()
        } else {
            PersistedState::default()
        };

        if state.settings.bridge_token.trim().is_empty() {
            state.settings.bridge_token = crate::models::generate_token();
        }

        for item in &mut state.downloads {
            if matches!(
                item.status,
                DownloadStatus::Connecting | DownloadStatus::Downloading | DownloadStatus::Merging
            ) {
                item.status = DownloadStatus::Paused;
            }
            for seg in &mut item.segments {
                if matches!(seg.status, SegmentStatus::Connecting | SegmentStatus::Receiving) {
                    seg.status = SegmentStatus::Paused;
                }
            }
        }

        if !state
            .queues
            .iter()
            .any(|q| q.name.eq_ignore_ascii_case(MAIN_QUEUE_NAME))
        {
            state.queues.insert(0, DownloadQueue::default());
        } else if let Some(main_q) = state
            .queues
            .iter_mut()
            .find(|q| q.name.eq_ignore_ascii_case(MAIN_QUEUE_NAME))
        {
            main_q.name = MAIN_QUEUE_NAME.to_string();
            main_q.is_system_queue = true;
        }

        if !existed {
            self.save(&state);
        }

        state
    }

    pub fn save(&self, state: &PersistedState) {
        if let Some(parent) = self.state_path.parent() {
            let _ = fs::create_dir_all(parent);
        }
        if let Ok(json) = serde_json::to_string_pretty(state) {
            let tmp = self.state_path.with_extension("json.tmp");
            if fs::write(&tmp, json.as_bytes()).is_ok() {
                let _ = fs::rename(&tmp, &self.state_path);
            }
        }
    }
}

pub fn write_bridge_json(port: u16, token: &str) {
    let dir = std::env::var("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|_| PathBuf::from("."))
        .join("IdmClone");
    let _ = fs::create_dir_all(&dir);
    let path = dir.join("bridge.json");
    let json = serde_json::json!({
        "port": port,
        "token": token,
        "engine": "rust"
    });
    if let Ok(text) = serde_json::to_string_pretty(&json) {
        let _ = fs::write(path, text.as_bytes());
    }
}
