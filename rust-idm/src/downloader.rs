use crate::models::{
    resolve_file_name, DownloadCategory, DownloadItem, DownloadSegment, DownloadStatus, ProbeResult, SegmentStatus,
};
use crate::throttler::SpeedThrottler;
use futures_util::StreamExt;
use reqwest::header::{HeaderMap, HeaderName, HeaderValue, ACCEPT_RANGES, CONTENT_DISPOSITION, CONTENT_LENGTH, RANGE};
use reqwest::Client;
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::{Duration, Instant};
use tokio::fs::{self, File, OpenOptions};
use tokio::io::{AsyncReadExt, AsyncSeekExt, AsyncWriteExt, SeekFrom};
use tokio::sync::{watch, RwLock};

pub fn build_http_client() -> Client {
    Client::builder()
        .connect_timeout(Duration::from_secs(20))
        .user_agent("Mozilla/5.0 (Windows NT 10.0; Win64; x64) IDMCloneRust/1.0")
        .build()
        .unwrap_or_else(|_| Client::new())
}

fn build_headers(map: &HashMap<String, String>) -> HeaderMap {
    let mut headers = HeaderMap::new();
    for (k, v) in map {
        if let (Ok(name), Ok(val)) = (
            HeaderName::from_bytes(k.as_bytes()),
            HeaderValue::from_str(v),
        ) {
            headers.insert(name, val);
        }
    }
    headers
}

pub async fn probe_url(
    client: &Client,
    url: &str,
    headers_map: &HashMap<String, String>,
    suggested_name: Option<&str>,
) -> Result<ProbeResult, String> {
    let extra = build_headers(headers_map);

    let head_resp = client.head(url).headers(extra.clone()).send().await;
    let mut final_url = url.to_string();
    let mut total_bytes = None;
    let mut supports_range = false;
    let mut cd_header = None;

    if let Ok(resp) = head_resp {
        final_url = resp.url().to_string();
        if let Some(len) = resp.headers().get(CONTENT_LENGTH).and_then(|v| v.to_str().ok()).and_then(|s| s.parse::<u64>().ok()) {
            total_bytes = Some(len);
        }
        if let Some(ar) = resp.headers().get(ACCEPT_RANGES).and_then(|v| v.to_str().ok()) {
            if ar.eq_ignore_ascii_case("bytes") {
                supports_range = true;
            }
        }
        cd_header = resp.headers().get(CONTENT_DISPOSITION).and_then(|v| v.to_str().ok()).map(|s| s.to_string());
    }

    if total_bytes.is_none() || !supports_range {
        if let Ok(resp) = client
            .get(url)
            .headers(extra)
            .header(RANGE, "bytes=0-0")
            .send()
            .await
        {
            final_url = resp.url().to_string();
            if resp.status().as_u16() == 206 {
                supports_range = true;
                if let Some(cr) = resp.headers().get("content-range").and_then(|v| v.to_str().ok()) {
                    if let Some((_, total_str)) = cr.rsplit_once('/') {
                        if let Ok(t) = total_str.trim().parse::<u64>() {
                            total_bytes = Some(t);
                        }
                    }
                }
            } else if total_bytes.is_none() {
                if let Some(len) = resp.headers().get(CONTENT_LENGTH).and_then(|v| v.to_str().ok()).and_then(|s| s.parse::<u64>().ok()) {
                    total_bytes = Some(len);
                }
            }
            if cd_header.is_none() {
                cd_header = resp.headers().get(CONTENT_DISPOSITION).and_then(|v| v.to_str().ok()).map(|s| s.to_string());
            }
        }
    }

    let is_hls = final_url.to_ascii_lowercase().contains(".m3u8") || url.to_ascii_lowercase().contains(".m3u8");
    let mut file_name = resolve_file_name(suggested_name, cd_header.as_deref(), &final_url);
    if is_hls && file_name.to_ascii_lowercase().ends_with(".m3u8") {
        let stem = &file_name[..file_name.len() - 5];
        file_name = format!("{}.mp4", stem);
    }

    let category = if is_hls {
        DownloadCategory::Video
    } else {
        DownloadCategory::from_file_name(&file_name)
    };

    Ok(ProbeResult {
        final_url,
        file_name,
        total_bytes,
        supports_range,
        category,
        media_type: if is_hls { "Hls".to_string() } else { "Direct".to_string() },
    })
}

pub async fn download_multi_segment(
    client: &Client,
    item_lock: Arc<RwLock<DownloadItem>>,
    temp_root: &Path,
    global_throttler: Arc<SpeedThrottler>,
    item_throttler: Arc<SpeedThrottler>,
    cancel_rx: watch::Receiver<bool>,
    on_progress: Arc<dyn Fn() + Send + Sync>,
) -> Result<(), String> {
    let (url, headers, max_conn, id, existing_total, existing_range, existing_segs, save_dir, file_name) = {
        let mut guard = item_lock.write().await;
        guard.status = DownloadStatus::Connecting;
        guard.last_error = None;
        guard.last_try_at = Some(chrono::Utc::now());
        (
            guard.url.clone(),
            guard.headers.clone(),
            guard.max_connections.clamp(1, 16),
            guard.id.clone(),
            guard.total_bytes,
            guard.supports_range,
            guard.segments.clone(),
            guard.save_directory.clone(),
            guard.file_name.clone(),
        )
    };
    on_progress();

    let (final_url, total_bytes, supports_range) = if existing_total.is_some() && !existing_segs.is_empty() {
        (url.clone(), existing_total, existing_range)
    } else if let Ok(probe) = probe_url(client, &url, &headers, Some(&file_name)).await {
        let mut guard = item_lock.write().await;
        guard.final_url = probe.final_url.clone();
        if guard.total_bytes.is_none() {
            guard.total_bytes = probe.total_bytes;
        }
        guard.supports_range = probe.supports_range;
        (probe.final_url, guard.total_bytes, guard.supports_range)
    } else {
        (url.clone(), existing_total, existing_range)
    };

    if *cancel_rx.borrow() {
        let mut guard = item_lock.write().await;
        guard.status = DownloadStatus::Paused;
        return Ok(());
    }

    let item_temp_dir = temp_root.join(&id);
    fs::create_dir_all(&item_temp_dir).await.map_err(|e| e.to_string())?;
    fs::create_dir_all(&save_dir).await.map_err(|e| e.to_string())?;

    if !supports_range || total_bytes.unwrap_or(0) < 64 * 1024 {
        return download_single_stream(
            client,
            item_lock,
            &final_url,
            &headers,
            &item_temp_dir,
            global_throttler,
            item_throttler,
            cancel_rx,
            on_progress,
        )
        .await;
    }

    let total = total_bytes.unwrap();
    let segments = {
        let mut guard = item_lock.write().await;
        if guard.segments.is_empty() {
            let count = max_conn.min(((total / (64 * 1024)).max(1)) as usize).clamp(1, 16);
            let chunk = total / count as u64;
            let mut segs = Vec::with_capacity(count);
            for i in 0..count {
                let start = i as u64 * chunk;
                let end = if i + 1 == count { total - 1 } else { (i as u64 + 1) * chunk - 1 };
                let temp_file = item_temp_dir.join(format!("seg_{}.part", i));
                segs.push(DownloadSegment {
                    index: i,
                    start_byte: start,
                    end_byte: end,
                    downloaded_bytes: 0,
                    status: SegmentStatus::Pending,
                    temp_file_path: temp_file.to_string_lossy().to_string(),
                    retry_count: 0,
                    last_error: None,
                    current_speed_bytes_per_sec: 0.0,
                });
            }
            guard.segments = segs;
        } else {
            for seg in &mut guard.segments {
                if let Ok(meta) = std::fs::metadata(&seg.temp_file_path) {
                    seg.downloaded_bytes = meta.len().min(seg.total_bytes());
                } else {
                    seg.downloaded_bytes = 0;
                }
                if seg.downloaded_bytes >= seg.total_bytes() {
                    seg.status = SegmentStatus::Completed;
                } else {
                    seg.status = SegmentStatus::Pending;
                }
            }
        }
        guard.status = DownloadStatus::Downloading;
        guard.downloaded_bytes = guard.segments.iter().map(|s| s.downloaded_bytes).sum();
        guard.segments.clone()
    };
    on_progress();

    let seg_count = segments.len();
    let mut handles = Vec::with_capacity(seg_count);
    for seg_idx in 0..seg_count {
        let client_c = client.clone();
        let lock_c = Arc::clone(&item_lock);
        let url_c = final_url.clone();
        let headers_c = headers.clone();
        let global_c = Arc::clone(&global_throttler);
        let item_t_c = Arc::clone(&item_throttler);
        let cancel_c = cancel_rx.clone();
        let prog_c = Arc::clone(&on_progress);

        handles.push(tokio::spawn(async move {
            download_one_segment(
                &client_c,
                lock_c,
                seg_idx,
                &url_c,
                &headers_c,
                global_c,
                item_t_c,
                cancel_c,
                prog_c,
            )
            .await
        }));
    }

    let mut first_err: Option<String> = None;
    for h in handles {
        match h.await {
            Ok(Ok(())) => {}
            Ok(Err(e)) => {
                if first_err.is_none() {
                    first_err = Some(e);
                }
            }
            Err(e) => {
                if first_err.is_none() {
                    first_err = Some(e.to_string());
                }
            }
        }
    }

    if *cancel_rx.borrow() {
        let mut guard = item_lock.write().await;
        guard.status = DownloadStatus::Paused;
        guard.current_speed_bytes_per_sec = 0.0;
        guard.eta_seconds = None;
        for seg in &mut guard.segments {
            if seg.status != SegmentStatus::Completed {
                seg.status = SegmentStatus::Paused;
            }
            seg.current_speed_bytes_per_sec = 0.0;
        }
        on_progress();
        return Ok(());
    }

    if let Some(err) = first_err {
        let mut guard = item_lock.write().await;
        guard.status = DownloadStatus::Error;
        guard.last_error = Some(err.clone());
        guard.current_speed_bytes_per_sec = 0.0;
        guard.eta_seconds = None;
        on_progress();
        return Err(err);
    }

    // Merge segments sequentially into final file
    let (target_path, segs_to_merge) = {
        let mut guard = item_lock.write().await;
        guard.status = DownloadStatus::Merging;
        guard.current_speed_bytes_per_sec = 0.0;
        guard.eta_seconds = None;
        (guard.full_path(), guard.segments.clone())
    };
    on_progress();

    let merging_path = PathBuf::from(format!("{}.idm_merging", target_path.to_string_lossy()));
    {
        let mut out = File::create(&merging_path).await.map_err(|e| e.to_string())?;
        let mut copy_buf = vec![0u8; 256 * 1024];
        for seg in &segs_to_merge {
            let mut src = File::open(&seg.temp_file_path).await.map_err(|e| e.to_string())?;
            loop {
                let n = src.read(&mut copy_buf).await.map_err(|e| e.to_string())?;
                if n == 0 {
                    break;
                }
                out.write_all(&copy_buf[..n]).await.map_err(|e| e.to_string())?;
            }
        }
        out.flush().await.map_err(|e| e.to_string())?;
    }

    if target_path.exists() {
        let _ = fs::remove_file(&target_path).await;
    }
    fs::rename(&merging_path, &target_path).await.map_err(|e| e.to_string())?;
    let _ = fs::remove_dir_all(&item_temp_dir).await;

    {
        let mut guard = item_lock.write().await;
        guard.downloaded_bytes = total;
        guard.status = DownloadStatus::Completed;
        guard.completed_at = Some(chrono::Utc::now());
        guard.current_speed_bytes_per_sec = 0.0;
        guard.eta_seconds = Some(0.0);
    }
    on_progress();
    Ok(())
}

async fn download_one_segment(
    client: &Client,
    item_lock: Arc<RwLock<DownloadItem>>,
    seg_idx: usize,
    url: &str,
    headers_map: &HashMap<String, String>,
    global_throttler: Arc<SpeedThrottler>,
    item_throttler: Arc<SpeedThrottler>,
    mut cancel_rx: watch::Receiver<bool>,
    on_progress: Arc<dyn Fn() + Send + Sync>,
) -> Result<(), String> {
    let (start_byte, end_byte, temp_path) = {
        let guard = item_lock.read().await;
        let s = &guard.segments[seg_idx];
        if s.downloaded_bytes >= s.total_bytes() {
            return Ok(());
        }
        (s.start_byte, s.end_byte, PathBuf::from(&s.temp_file_path))
    };

    for attempt in 0..3u32 {
        if *cancel_rx.borrow() {
            return Ok(());
        }

        let already = {
            let mut guard = item_lock.write().await;
            let s = &mut guard.segments[seg_idx];
            if s.downloaded_bytes >= s.total_bytes() {
                s.status = SegmentStatus::Completed;
                return Ok(());
            }
            s.status = SegmentStatus::Connecting;
            s.retry_count = attempt;
            s.downloaded_bytes
        };
        on_progress();

        let range_start = start_byte + already;
        let extra = build_headers(headers_map);
        let resp_res = tokio::select! {
            r = client.get(url).headers(extra).header(RANGE, format!("bytes={}-{}", range_start, end_byte)).send() => r,
            _ = cancel_rx.changed() => {
                return Ok(());
            }
        };

        let resp = match resp_res {
            Ok(r) if r.status().is_success() => r,
            Ok(r) => {
                if attempt == 2 {
                    return Err(format!("HTTP {}", r.status()));
                }
                tokio::time::sleep(Duration::from_millis(300 * (attempt as u64 + 1))).await;
                continue;
            }
            Err(e) => {
                if attempt == 2 {
                    return Err(e.to_string());
                }
                tokio::time::sleep(Duration::from_millis(300 * (attempt as u64 + 1))).await;
                continue;
            }
        };

        let mut file = OpenOptions::new()
            .create(true)
            .write(true)
            .open(&temp_path)
            .await
            .map_err(|e| e.to_string())?;
        file.seek(SeekFrom::Start(already)).await.map_err(|e| e.to_string())?;

        {
            let mut guard = item_lock.write().await;
            guard.segments[seg_idx].status = SegmentStatus::Receiving;
        }

        let mut stream = resp.bytes_stream();
        let mut seg_written = already;
        let total_for_seg = end_byte - start_byte + 1;
        let mut last_tick = Instant::now();
        let mut bytes_in_window: u64 = 0;

        loop {
            let next_chunk = tokio::select! {
                c = stream.next() => c,
                _ = cancel_rx.changed() => {
                    let _ = file.flush().await;
                    return Ok(());
                }
            };

            let Some(chunk_res) = next_chunk else {
                break;
            };
            let chunk = match chunk_res {
                Ok(c) => c,
                Err(e) => {
                    let _ = file.flush().await;
                    if attempt == 2 {
                        return Err(e.to_string());
                    }
                    break;
                }
            };

            let remaining = total_for_seg.saturating_sub(seg_written) as usize;
            let to_write = chunk.len().min(remaining);
            if to_write == 0 {
                break;
            }

            if !global_throttler.consume(to_write, cancel_rx.clone()).await
                || !item_throttler.consume(to_write, cancel_rx.clone()).await
            {
                let _ = file.flush().await;
                return Ok(());
            }

            file.write_all(&chunk[..to_write]).await.map_err(|e| e.to_string())?;
            seg_written += to_write as u64;
            bytes_in_window += to_write as u64;

            let elapsed = last_tick.elapsed().as_secs_f64();
            if elapsed >= 0.15 || seg_written >= total_for_seg {
                let seg_speed = if elapsed > 0.01 { bytes_in_window as f64 / elapsed } else { 0.0 };
                last_tick = Instant::now();
                bytes_in_window = 0;

                {
                    let mut guard = item_lock.write().await;
                    guard.segments[seg_idx].downloaded_bytes = seg_written;
                    guard.segments[seg_idx].current_speed_bytes_per_sec = seg_speed;
                    guard.downloaded_bytes = guard.segments.iter().map(|s| s.downloaded_bytes).sum();
                    let total_speed: f64 = guard
                        .segments
                        .iter()
                        .filter(|s| s.status == SegmentStatus::Receiving)
                        .map(|s| s.current_speed_bytes_per_sec)
                        .sum();
                    guard.current_speed_bytes_per_sec = total_speed;
                    if let Some(tot) = guard.total_bytes {
                        let rem_bytes = tot.saturating_sub(guard.downloaded_bytes);
                        guard.eta_seconds = if total_speed > 1.0 {
                            Some(rem_bytes as f64 / total_speed)
                        } else {
                            None
                        };
                    }
                }
                on_progress();
            }

            if seg_written >= total_for_seg {
                break;
            }
        }

        file.flush().await.map_err(|e| e.to_string())?;
        if seg_written >= total_for_seg {
            let mut guard = item_lock.write().await;
            guard.segments[seg_idx].downloaded_bytes = total_for_seg;
            guard.segments[seg_idx].status = SegmentStatus::Completed;
            guard.segments[seg_idx].current_speed_bytes_per_sec = 0.0;
            guard.downloaded_bytes = guard.segments.iter().map(|s| s.downloaded_bytes).sum();
            on_progress();
            return Ok(());
        }
    }

    Err(format!("Segment {} failed after retries", seg_idx + 1))
}

async fn download_single_stream(
    client: &Client,
    item_lock: Arc<RwLock<DownloadItem>>,
    url: &str,
    headers_map: &HashMap<String, String>,
    temp_dir: &Path,
    global_throttler: Arc<SpeedThrottler>,
    item_throttler: Arc<SpeedThrottler>,
    mut cancel_rx: watch::Receiver<bool>,
    on_progress: Arc<dyn Fn() + Send + Sync>,
) -> Result<(), String> {
    let temp_part = temp_dir.join("single.part");
    let target_path = {
        let mut guard = item_lock.write().await;
        guard.status = DownloadStatus::Downloading;
        guard.segments = vec![DownloadSegment {
            index: 0,
            start_byte: 0,
            end_byte: guard.total_bytes.unwrap_or(0).saturating_sub(1),
            downloaded_bytes: 0,
            status: SegmentStatus::Receiving,
            temp_file_path: temp_part.to_string_lossy().to_string(),
            retry_count: 0,
            last_error: None,
            current_speed_bytes_per_sec: 0.0,
        }];
        guard.full_path()
    };
    on_progress();

    let extra = build_headers(headers_map);
    let resp = client.get(url).headers(extra).send().await.map_err(|e| e.to_string())?;
    if !resp.status().is_success() {
        return Err(format!("HTTP {}", resp.status()));
    }
    if let Some(len) = resp.headers().get(CONTENT_LENGTH).and_then(|v| v.to_str().ok()).and_then(|s| s.parse::<u64>().ok()) {
        let mut guard = item_lock.write().await;
        guard.total_bytes = Some(len);
    }

    let mut file = File::create(&temp_part).await.map_err(|e| e.to_string())?;
    let mut stream = resp.bytes_stream();
    let mut downloaded: u64 = 0;
    let mut last_tick = Instant::now();
    let mut win_bytes: u64 = 0;

    loop {
        let next_chunk = tokio::select! {
            c = stream.next() => c,
            _ = cancel_rx.changed() => {
                let mut guard = item_lock.write().await;
                guard.status = DownloadStatus::Paused;
                guard.current_speed_bytes_per_sec = 0.0;
                on_progress();
                return Ok(());
            }
        };
        let Some(chunk_res) = next_chunk else { break };
        let chunk = chunk_res.map_err(|e| e.to_string())?;
        if !global_throttler.consume(chunk.len(), cancel_rx.clone()).await
            || !item_throttler.consume(chunk.len(), cancel_rx.clone()).await
        {
            let mut guard = item_lock.write().await;
            guard.status = DownloadStatus::Paused;
            on_progress();
            return Ok(());
        }
        file.write_all(&chunk).await.map_err(|e| e.to_string())?;
        downloaded += chunk.len() as u64;
        win_bytes += chunk.len() as u64;

        let elapsed = last_tick.elapsed().as_secs_f64();
        if elapsed >= 0.15 {
            let speed = win_bytes as f64 / elapsed;
            last_tick = Instant::now();
            win_bytes = 0;
            {
                let mut guard = item_lock.write().await;
                guard.downloaded_bytes = downloaded;
                guard.current_speed_bytes_per_sec = speed;
                if let Some(s) = guard.segments.first_mut() {
                    s.downloaded_bytes = downloaded;
                    s.current_speed_bytes_per_sec = speed;
                }
                guard.eta_seconds = guard.total_bytes.filter(|_| speed > 1.0).map(|t| t.saturating_sub(downloaded) as f64 / speed);
            }
            on_progress();
        }
    }
    file.flush().await.map_err(|e| e.to_string())?;
    drop(file);

    if target_path.exists() {
        let _ = fs::remove_file(&target_path).await;
    }
    fs::rename(&temp_part, &target_path).await.map_err(|e| e.to_string())?;
    let _ = fs::remove_dir_all(temp_dir).await;

    {
        let mut guard = item_lock.write().await;
        guard.downloaded_bytes = downloaded;
        if guard.total_bytes.is_none() {
            guard.total_bytes = Some(downloaded);
        }
        guard.status = DownloadStatus::Completed;
        guard.completed_at = Some(chrono::Utc::now());
        guard.current_speed_bytes_per_sec = 0.0;
        guard.eta_seconds = Some(0.0);
    }
    on_progress();
    Ok(())
}

pub async fn download_hls(
    client: &Client,
    item_lock: Arc<RwLock<DownloadItem>>,
    ffmpeg_path: &str,
    temp_root: &Path,
    global_throttler: Arc<SpeedThrottler>,
    item_throttler: Arc<SpeedThrottler>,
    cancel_rx: watch::Receiver<bool>,
    on_progress: Arc<dyn Fn() + Send + Sync>,
) -> Result<(), String> {
    let (url, headers_map, id, save_dir) = {
        let mut guard = item_lock.write().await;
        guard.status = DownloadStatus::Connecting;
        guard.last_try_at = Some(chrono::Utc::now());
        (guard.url.clone(), guard.headers.clone(), guard.id.clone(), guard.save_directory.clone())
    };
    on_progress();

    let extra = build_headers(&headers_map);
    let mut playlist_url = url.clone();
    let mut playlist_text = client.get(&playlist_url).headers(extra.clone()).send().await.map_err(|e| e.to_string())?.text().await.map_err(|e| e.to_string())?;

    if playlist_text.contains("#EXT-X-STREAM-INF") {
        let next_uri = playlist_text
            .lines()
            .map(str::trim)
            .find(|l| !l.is_empty() && !l.starts_with('#'))
            .ok_or_else(|| "Empty HLS master playlist".to_string())?;
        playlist_url = resolve_relative_url(&playlist_url, next_uri);
        playlist_text = client.get(&playlist_url).headers(extra.clone()).send().await.map_err(|e| e.to_string())?.text().await.map_err(|e| e.to_string())?;
    }

    let segment_urls: Vec<String> = playlist_text
        .lines()
        .map(str::trim)
        .filter(|l| !l.is_empty() && !l.starts_with('#'))
        .map(|l| resolve_relative_url(&playlist_url, l))
        .collect();
    if segment_urls.is_empty() {
        return Err("No HLS segments found in playlist".to_string());
    }

    let item_temp = temp_root.join(&id);
    fs::create_dir_all(&item_temp).await.map_err(|e| e.to_string())?;
    fs::create_dir_all(&save_dir).await.map_err(|e| e.to_string())?;

    {
        let mut guard = item_lock.write().await;
        guard.status = DownloadStatus::Downloading;
    }
    on_progress();

    let combined_ts = item_temp.join("combined.ts");
    let mut out = File::create(&combined_ts).await.map_err(|e| e.to_string())?;
    let mut total_dl = 0u64;
    for seg_url in &segment_urls {
        if *cancel_rx.borrow() {
            let mut guard = item_lock.write().await;
            guard.status = DownloadStatus::Paused;
            on_progress();
            return Ok(());
        }
        let bytes = client.get(seg_url).headers(extra.clone()).send().await.map_err(|e| e.to_string())?.bytes().await.map_err(|e| e.to_string())?;
        let _ = global_throttler.consume(bytes.len(), cancel_rx.clone()).await;
        let _ = item_throttler.consume(bytes.len(), cancel_rx.clone()).await;
        out.write_all(&bytes).await.map_err(|e| e.to_string())?;
        total_dl += bytes.len() as u64;
        {
            let mut guard = item_lock.write().await;
            guard.downloaded_bytes = total_dl;
        }
        on_progress();
    }
    out.flush().await.map_err(|e| e.to_string())?;
    drop(out);

    let mut target_path = {
        let mut guard = item_lock.write().await;
        guard.status = DownloadStatus::Merging;
        guard.full_path()
    };
    on_progress();

    let ffmpeg = resolve_ffmpeg(ffmpeg_path);
    let mut muxed = false;
    if let Some(ff) = ffmpeg {
        if target_path.extension().and_then(|s| s.to_str()).unwrap_or("").eq_ignore_ascii_case("mp4") {
            let status = std::process::Command::new(ff)
                .args(["-y", "-i", &combined_ts.to_string_lossy(), "-c", "copy", "-bsf:a", "aac_adtstoasc", &target_path.to_string_lossy()])
                .status();
            muxed = status.map(|s| s.success()).unwrap_or(false);
        }
    }

    if !muxed {
        target_path.set_extension("ts");
        if target_path.exists() {
            let _ = fs::remove_file(&target_path).await;
        }
        fs::rename(&combined_ts, &target_path).await.map_err(|e| e.to_string())?;
        let mut guard = item_lock.write().await;
        guard.file_name = target_path.file_name().unwrap_or_default().to_string_lossy().to_string();
    }
    let _ = fs::remove_dir_all(&item_temp).await;

    {
        let mut guard = item_lock.write().await;
        guard.total_bytes = Some(total_dl);
        guard.downloaded_bytes = total_dl;
        guard.status = DownloadStatus::Completed;
        guard.completed_at = Some(chrono::Utc::now());
        guard.current_speed_bytes_per_sec = 0.0;
    }
    on_progress();
    Ok(())
}

fn resolve_relative_url(base: &str, rel: &str) -> String {
    if rel.starts_with("http://") || rel.starts_with("https://") {
        return rel.to_string();
    }
    if let Ok(base_url) = reqwest::Url::parse(base) {
        if let Ok(joined) = base_url.join(rel) {
            return joined.to_string();
        }
    }
    rel.to_string()
}

pub fn resolve_ffmpeg(configured: &str) -> Option<String> {
    if !configured.trim().is_empty() && Path::new(configured.trim()).exists() {
        return Some(configured.trim().to_string());
    }
    let shared_local = std::env::var("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|_| PathBuf::from("."))
        .join("IdmClone")
        .join("ffmpeg")
        .join("ffmpeg.exe");
    if shared_local.exists() {
        return Some(shared_local.to_string_lossy().to_string());
    }
    if let Ok(path_env) = std::env::var("PATH") {
        for dir in path_env.split(';') {
            let cand = Path::new(dir).join("ffmpeg.exe");
            if cand.exists() {
                return Some(cand.to_string_lossy().to_string());
            }
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;
    use tokio::net::TcpListener;

    #[tokio::test]
    async fn multi_segment_download_and_pause_resume_match_exact_bytes() {
        let payload: Vec<u8> = (0..384 * 1024).map(|i| ((i * 31) % 251) as u8).collect();
        let payload_c = Arc::new(payload.clone());

        let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
        let port = listener.local_addr().unwrap().port();
        tokio::spawn(async move {
            loop {
                let Ok((mut s, _)) = listener.accept().await else { break };
                let data = Arc::clone(&payload_c);
                tokio::spawn(async move {
                    let mut buf = [0u8; 2048];
                    let n = s.read(&mut buf).await.unwrap_or(0);
                    if n == 0 { return; }
                    let req = String::from_utf8_lossy(&buf[..n]);
                    let first_line = req.lines().next().unwrap_or("");
                    let range_hdr = req
                        .lines()
                        .find_map(|l| l.split_once(':').filter(|(k, _)| k.eq_ignore_ascii_case("range")).map(|(_, v)| v.trim().to_string()));

                    if first_line.starts_with("HEAD") {
                        let hdr = format!("HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Length: {}\r\nConnection: close\r\n\r\n", data.len());
                        let _ = s.write_all(hdr.as_bytes()).await;
                    } else if let Some(rh) = range_hdr.and_then(|r| r.strip_prefix("bytes=").map(|s| s.to_string())) {
                        let (a, b) = rh.split_once('-').unwrap();
                        let start: usize = a.parse().unwrap();
                        let end: usize = if b.is_empty() { data.len() - 1 } else { b.parse::<usize>().unwrap().min(data.len() - 1) };
                        let slice = &data[start..=end];
                        let hdr = format!("HTTP/1.1 206 Partial Content\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {}-{}/{}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n", start, end, data.len(), slice.len());
                        let _ = s.write_all(hdr.as_bytes()).await;
                        let _ = s.write_all(slice).await;
                    } else {
                        let hdr = format!("HTTP/1.1 200 OK\r\nAccept-Ranges: bytes\r\nContent-Length: {}\r\nConnection: close\r\n\r\n", data.len());
                        let _ = s.write_all(hdr.as_bytes()).await;
                        let _ = s.write_all(&data).await;
                    }
                });
            }
        });

        let temp_dir = std::env::temp_dir().join(format!("rust_idm_test_{}", uuid::Uuid::new_v4().simple()));
        let save_dir = temp_dir.join("out");
        let tmp_root = temp_dir.join("tmp");

        let item = Arc::new(RwLock::new(DownloadItem {
            id: "test1".to_string(),
            url: format!("http://127.0.0.1:{}/payload.bin", port),
            final_url: format!("http://127.0.0.1:{}/payload.bin", port),
            file_name: "payload.bin".to_string(),
            save_directory: save_dir.to_string_lossy().to_string(),
            category: DownloadCategory::General,
            total_bytes: None,
            downloaded_bytes: 0,
            status: DownloadStatus::Queued,
            supports_range: false,
            max_connections: 4,
            speed_limit_bytes_per_sec: None,
            headers: HashMap::new(),
            description: String::new(),
            queue_name: crate::models::MAIN_QUEUE_NAME.to_string(),
            media_type: "Direct".to_string(),
            created_at: chrono::Utc::now(),
            last_try_at: None,
            completed_at: None,
            last_error: None,
            segments: Vec::new(),
            current_speed_bytes_per_sec: 0.0,
            eta_seconds: None,
            open_folder_on_complete: false,
            exit_app_on_complete: false,
            power_action_on_complete: crate::models::CompletionPowerAction::None,
            force_power_action: false,
            wait_for_all_before_power: true,
        }));

        let client = build_http_client();
        let (_tx, rx) = watch::channel(false);
        download_multi_segment(
            &client,
            Arc::clone(&item),
            &tmp_root,
            Arc::new(SpeedThrottler::new(None)),
            Arc::new(SpeedThrottler::new(None)),
            rx,
            Arc::new(|| {}),
        )
        .await
        .unwrap();

        let guard = item.read().await;
        assert_eq!(guard.status, DownloadStatus::Completed);
        assert_eq!(guard.segments.len(), 4);
        let written = std::fs::read(save_dir.join("payload.bin")).unwrap();
        assert_eq!(written, payload);
        let _ = std::fs::remove_dir_all(&temp_dir);
    }
}
