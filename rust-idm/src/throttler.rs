use std::sync::atomic::{AtomicI64, AtomicU64, Ordering};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

pub struct SpeedThrottler {
    limit_bytes_per_sec: AtomicU64,
    available_bytes: AtomicI64,
    last_refill_ms: AtomicU64,
    lock: tokio::sync::Mutex<()>,
}

impl SpeedThrottler {
    pub fn new(limit_bytes_per_sec: Option<u64>) -> Self {
        let limit = limit_bytes_per_sec.unwrap_or(0);
        Self {
            limit_bytes_per_sec: AtomicU64::new(limit),
            available_bytes: AtomicI64::new(limit as i64),
            last_refill_ms: AtomicU64::new(now_ms()),
            lock: tokio::sync::Mutex::new(()),
        }
    }

    pub fn set_limit(&self, limit_bytes_per_sec: Option<u64>) {
        let limit = limit_bytes_per_sec.unwrap_or(0);
        self.limit_bytes_per_sec.store(limit, Ordering::Relaxed);
        self.available_bytes.store(limit as i64, Ordering::Relaxed);
        self.last_refill_ms.store(now_ms(), Ordering::Relaxed);
    }

    #[allow(dead_code)]
    pub fn limit(&self) -> u64 {
        self.limit_bytes_per_sec.load(Ordering::Relaxed)
    }

    pub async fn consume(&self, bytes_count: usize, mut cancel_rx: tokio::sync::watch::Receiver<bool>) -> bool {
        let limit = self.limit_bytes_per_sec.load(Ordering::Relaxed);
        if limit == 0 || bytes_count == 0 {
            return true;
        }

        loop {
            if *cancel_rx.borrow() {
                return false;
            }
            let wait_ms = {
                let _guard = self.lock.lock().await;
                let cur_limit = self.limit_bytes_per_sec.load(Ordering::Relaxed);
                if cur_limit == 0 {
                    return true;
                }
                let now = now_ms();
                let prev = self.last_refill_ms.swap(now, Ordering::Relaxed);
                let elapsed_ms = now.saturating_sub(prev);
                if elapsed_ms > 0 {
                    let added = ((cur_limit as f64) * (elapsed_ms as f64 / 1000.0)) as i64;
                    let cur = self.available_bytes.load(Ordering::Relaxed);
                    let max_burst = (cur_limit / 2).max(32 * 1024) as i64;
                    self.available_bytes
                        .store((cur + added).min(max_burst), Ordering::Relaxed);
                }

                let avail = self.available_bytes.load(Ordering::Relaxed);
                if avail >= bytes_count as i64 {
                    self.available_bytes.fetch_sub(bytes_count as i64, Ordering::Relaxed);
                    0
                } else {
                    let deficit = (bytes_count as i64 - avail).max(1) as f64;
                    ((deficit / cur_limit as f64) * 1000.0).ceil().clamp(5.0, 250.0) as u64
                }
            };

            if wait_ms == 0 {
                return true;
            }
            tokio::select! {
                _ = tokio::time::sleep(Duration::from_millis(wait_ms)) => {}
                _ = cancel_rx.changed() => {
                    if *cancel_rx.borrow() {
                        return false;
                    }
                }
            }
        }
    }
}

fn now_ms() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_millis() as u64
}
