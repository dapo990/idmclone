use chrono::{DateTime, Utc};
use serde::{Deserialize, Serialize};
use std::collections::HashMap;
use std::path::PathBuf;
use uuid::Uuid;

pub const MAIN_QUEUE_NAME: &str = "Main Download Queue";
pub const DEFAULT_EXTENSION_ID: &str = "kgakekdkkigdnfpdmdpmiieocibgpocn";

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize, Default)]
pub enum DownloadCategory {
    #[default]
    General,
    Compressed,
    Documents,
    Music,
    Programs,
    Video,
}

impl DownloadCategory {
    pub fn from_file_name(file_name: &str) -> Self {
        let lower = file_name.trim().to_ascii_lowercase();
        let ext = lower.rsplit('.').next().unwrap_or("");
        match ext {
            "zip" | "rar" | "7z" | "tar" | "gz" | "xz" | "bz2" | "iso" => Self::Compressed,
            "pdf" | "doc" | "docx" | "xls" | "xlsx" | "ppt" | "pptx" | "txt" | "csv" | "md" => Self::Documents,
            "mp3" | "flac" | "wav" | "aac" | "ogg" | "m4a" | "opus" => Self::Music,
            "exe" | "msi" | "msix" | "bat" | "cmd" | "ps1" | "apk" | "dmg" => Self::Programs,
            "mp4" | "mkv" | "webm" | "avi" | "mov" | "ts" | "m3u8" | "flv" => Self::Video,
            _ => Self::General,
        }
    }

    pub fn all() -> [Self; 6] {
        [
            Self::General,
            Self::Compressed,
            Self::Documents,
            Self::Music,
            Self::Programs,
            Self::Video,
        ]
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, Default)]
pub enum DownloadStatus {
    #[default]
    Queued,
    Connecting,
    Downloading,
    Paused,
    Merging,
    Completed,
    Error,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, Default)]
pub enum SegmentStatus {
    #[default]
    Pending,
    Connecting,
    Receiving,
    Completed,
    Paused,
    Error,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, Default)]
pub enum CompletionPowerAction {
    #[default]
    None,
    ExitApp,
    Sleep,
    Hibernate,
    Shutdown,
    Restart,
    Lock,
}

impl CompletionPowerAction {
    pub fn parse(raw: Option<&str>) -> Self {
        let Some(s) = raw else { return Self::None };
        match s.trim().to_ascii_lowercase().as_str() {
            "exitapp" | "exit" => Self::ExitApp,
            "sleep" => Self::Sleep,
            "hibernate" => Self::Hibernate,
            "shutdown" => Self::Shutdown,
            "restart" | "reboot" => Self::Restart,
            "lock" => Self::Lock,
            _ => Self::None,
        }
    }

    pub fn all() -> [Self; 7] {
        [
            Self::None,
            Self::ExitApp,
            Self::Sleep,
            Self::Hibernate,
            Self::Shutdown,
            Self::Restart,
            Self::Lock,
        ]
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct DownloadSegment {
    pub index: usize,
    pub start_byte: u64,
    pub end_byte: u64,
    pub downloaded_bytes: u64,
    pub status: SegmentStatus,
    pub temp_file_path: String,
    pub retry_count: u32,
    pub last_error: Option<String>,
    #[serde(skip)]
    pub current_speed_bytes_per_sec: f64,
}

impl DownloadSegment {
    pub fn total_bytes(&self) -> u64 {
        if self.end_byte >= self.start_byte {
            self.end_byte - self.start_byte + 1
        } else {
            0
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct DownloadItem {
    pub id: String,
    pub url: String,
    pub final_url: String,
    pub file_name: String,
    pub save_directory: String,
    pub category: DownloadCategory,
    pub total_bytes: Option<u64>,
    pub downloaded_bytes: u64,
    pub status: DownloadStatus,
    pub supports_range: bool,
    pub max_connections: usize,
    pub speed_limit_bytes_per_sec: Option<u64>,
    pub headers: HashMap<String, String>,
    pub description: String,
    pub queue_name: String,
    pub media_type: String,
    pub created_at: DateTime<Utc>,
    pub last_try_at: Option<DateTime<Utc>>,
    pub completed_at: Option<DateTime<Utc>>,
    pub last_error: Option<String>,
    pub segments: Vec<DownloadSegment>,
    #[serde(skip)]
    pub current_speed_bytes_per_sec: f64,
    #[serde(skip)]
    pub eta_seconds: Option<f64>,
    #[serde(skip)]
    pub open_folder_on_complete: bool,
    #[serde(skip)]
    pub exit_app_on_complete: bool,
    #[serde(skip)]
    pub power_action_on_complete: CompletionPowerAction,
    #[serde(skip)]
    pub force_power_action: bool,
    #[serde(skip)]
    pub wait_for_all_before_power: bool,
}

impl DownloadItem {
    pub fn full_path(&self) -> PathBuf {
        PathBuf::from(&self.save_directory).join(&self.file_name)
    }

    pub fn progress_percent(&self) -> f64 {
        if self.status == DownloadStatus::Completed {
            return 100.0;
        }
        match self.total_bytes {
            Some(total) if total > 0 => ((self.downloaded_bytes as f64 / total as f64) * 100.0).clamp(0.0, 100.0),
            _ => 0.0,
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct DownloadQueue {
    pub name: String,
    pub is_system_queue: bool,
    pub max_concurrent_downloads: usize,
    pub start_at_enabled: bool,
    pub start_time: String,
    pub start_once_on_date: bool,
    pub start_date: Option<String>,
    pub repeat_days_of_week: Vec<u32>,
    pub stop_at_enabled: bool,
    pub stop_time: String,
    pub completion_action: CompletionPowerAction,
    pub force_power_action: bool,
    pub ordered_item_ids: Vec<String>,
    #[serde(skip)]
    pub last_triggered_start_minute: Option<String>,
    #[serde(skip)]
    pub last_triggered_stop_minute: Option<String>,
}

impl Default for DownloadQueue {
    fn default() -> Self {
        Self {
            name: MAIN_QUEUE_NAME.to_string(),
            is_system_queue: true,
            max_concurrent_downloads: 3,
            start_at_enabled: false,
            start_time: "02:00".to_string(),
            start_once_on_date: false,
            start_date: None,
            repeat_days_of_week: vec![0, 1, 2, 3, 4, 5, 6],
            stop_at_enabled: false,
            stop_time: "06:00".to_string(),
            completion_action: CompletionPowerAction::None,
            force_power_action: false,
            ordered_item_ids: Vec::new(),
            last_triggered_start_minute: None,
            last_triggered_stop_minute: None,
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(default)]
pub struct AppSettings {
    pub default_save_directory: String,
    pub default_max_connections: usize,
    pub global_speed_limit_bytes_per_sec: Option<u64>,
    pub max_concurrent_downloads: usize,
    pub theme: String,
    pub language: String,
    pub start_with_windows: bool,
    pub show_complete_dialog: bool,
    pub bridge_port: u16,
    pub bridge_token: String,
    pub ffmpeg_path: String,
    pub main_window_width: f32,
    pub main_window_height: f32,
    pub sidebar_width: f32,
}

impl Default for AppSettings {
    fn default() -> Self {
        let dl_dir = std::env::var("USERPROFILE")
            .map(PathBuf::from)
            .unwrap_or_else(|_| PathBuf::from("."))
            .join("Downloads")
            .join("IdmClone");
        Self {
            default_save_directory: dl_dir.to_string_lossy().to_string(),
            default_max_connections: 8,
            global_speed_limit_bytes_per_sec: None,
            max_concurrent_downloads: 3,
            theme: "Light".to_string(),
            language: "vi".to_string(),
            start_with_windows: false,
            show_complete_dialog: true,
            bridge_port: 19742,
            bridge_token: generate_token(),
            ffmpeg_path: "ffmpeg".to_string(),
            main_window_width: 1060.0,
            main_window_height: 640.0,
            sidebar_width: 195.0,
        }
    }
}

pub fn generate_token() -> String {
    Uuid::new_v4().simple().to_string()
}

#[derive(Debug, Clone, Serialize, Deserialize, Default)]
#[serde(rename_all = "camelCase")]
pub struct CaptureRequest {
    pub url: String,
    pub file_name: Option<String>,
    pub referrer: Option<String>,
    pub user_agent: Option<String>,
    pub cookies: Option<String>,
    pub media_type: Option<String>,
    pub page_title: Option<String>,
    #[serde(default)]
    pub auto_start: bool,
    pub save_directory: Option<String>,
    pub max_connections: Option<usize>,
    pub on_complete_action: Option<String>,
}

#[derive(Debug, Clone)]
pub struct ProbeResult {
    pub final_url: String,
    pub file_name: String,
    pub total_bytes: Option<u64>,
    pub supports_range: bool,
    pub category: DownloadCategory,
    pub media_type: String,
}

pub fn sanitize_file_name(raw: Option<&str>) -> Option<String> {
    let s = raw?.trim().trim_matches('"').trim_matches('\'');
    if s.is_empty() {
        return None;
    }
    let cleaned: String = s
        .chars()
        .map(|c| match c {
            '<' | '>' | ':' | '"' | '/' | '\\' | '|' | '?' | '*' => '_',
            c if c.is_control() => '_',
            c => c,
        })
        .collect();
    let trimmed = cleaned.trim().trim_matches('.').to_string();
    if trimmed.is_empty() {
        None
    } else {
        Some(trimmed)
    }
}

pub fn resolve_file_name(suggested: Option<&str>, content_disposition: Option<&str>, url: &str) -> String {
    if let Some(cd) = content_disposition {
        for part in cd.split(';') {
            let p = part.trim();
            if let Some(rest) = p.strip_prefix("filename=").or_else(|| p.strip_prefix("FILENAME=")) {
                if let Some(clean) = sanitize_file_name(Some(rest)) {
                    return clean;
                }
            }
            if let Some(rest) = p.strip_prefix("filename*=") {
                let candidate = rest.split("''").last().unwrap_or(rest);
                if let Some(clean) = sanitize_file_name(Some(candidate)) {
                    return clean;
                }
            }
        }
    }
    if let Some(clean) = sanitize_file_name(suggested) {
        return clean;
    }
    let path_part = url.split('?').next().unwrap_or(url);
    let last_seg = path_part.rsplit('/').next().unwrap_or("");
    sanitize_file_name(Some(last_seg)).unwrap_or_else(|| "download.bin".to_string())
}

pub fn format_bytes(bytes: Option<u64>, unknown_label: &str) -> String {
    let Some(b) = bytes else {
        return unknown_label.to_string();
    };
    let units = ["B", "KB", "MB", "GB", "TB"];
    let mut val = b as f64;
    let mut idx = 0;
    while val >= 1024.0 && idx < units.len() - 1 {
        val /= 1024.0;
        idx += 1;
    }
    if idx == 0 {
        format!("{} B", b)
    } else {
        format!("{:.2} {}", val, units[idx])
    }
}

pub fn format_speed(bytes_per_sec: f64) -> String {
    if bytes_per_sec <= 0.5 {
        return String::new();
    }
    let units = ["B/sec", "KB/sec", "MB/sec", "GB/sec"];
    let mut val = bytes_per_sec;
    let mut idx = 0;
    while val >= 1024.0 && idx < units.len() - 1 {
        val /= 1024.0;
        idx += 1;
    }
    if idx >= 2 {
        format!("{:.2} {}", val, units[idx])
    } else {
        format!("{:.1} {}", val, units[idx])
    }
}

pub fn format_eta(seconds: Option<f64>) -> String {
    let Some(sec) = seconds else {
        return String::new();
    };
    if !sec.is_finite() || sec < 0.0 {
        return String::new();
    }
    let s = (sec.min(359999.0)) as u64;
    let h = s / 3600;
    let m = (s % 3600) / 60;
    let rem = s % 60;
    if h >= 1 {
        format!("{} hr {:02} min", h, m)
    } else if m >= 1 {
        format!("{} min {:02} sec", m, rem)
    } else {
        format!("{} sec", rem)
    }
}
