use crate::models::DownloadQueue;
use chrono::{Datelike, NaiveDate, NaiveDateTime, Timelike};

pub fn try_parse_time(hhmm: &str) -> Option<(u32, u32)> {
    let trimmed = hhmm.trim();
    let (h_str, m_str) = trimmed.split_once(':')?;
    let h: u32 = h_str.trim().parse().ok()?;
    let m: u32 = m_str.trim().parse().ok()?;
    if h <= 23 && m <= 59 {
        Some((h, m))
    } else {
        None
    }
}

pub fn minute_stamp(dt: NaiveDateTime) -> String {
    format!("{:04}-{:02}-{:02} {:02}:{:02}", dt.year(), dt.month(), dt.day(), dt.hour(), dt.minute())
}

pub fn should_trigger_start(queue: &DownloadQueue, local_now: NaiveDateTime) -> bool {
    if !queue.start_at_enabled {
        return false;
    }
    let Some((h, m)) = try_parse_time(&queue.start_time) else {
        return false;
    };
    if local_now.hour() != h || local_now.minute() != m {
        return false;
    }

    let key = minute_stamp(local_now);
    if queue.last_triggered_start_minute.as_deref() == Some(key.as_str()) {
        return false;
    }

    if queue.start_once_on_date {
        let Some(ref date_str) = queue.start_date else {
            return false;
        };
        let Ok(target_date) = NaiveDate::parse_from_str(date_str.trim(), "%Y-%m-%d") else {
            return false;
        };
        target_date == local_now.date()
    } else {
        let dow = local_now.weekday().num_days_from_sunday();
        queue.repeat_days_of_week.contains(&dow)
    }
}

pub fn should_trigger_stop(queue: &DownloadQueue, local_now: NaiveDateTime) -> bool {
    if !queue.stop_at_enabled {
        return false;
    }
    let Some((h, m)) = try_parse_time(&queue.stop_time) else {
        return false;
    };
    if local_now.hour() != h || local_now.minute() != m {
        return false;
    }
    let key = minute_stamp(local_now);
    queue.last_triggered_stop_minute.as_deref() != Some(key.as_str())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn one_time_and_periodic_schedules_match_properly() {
        let mut q = DownloadQueue {
            start_at_enabled: true,
            start_time: "02:30".to_string(),
            start_once_on_date: true,
            start_date: Some("2026-12-15".to_string()),
            ..Default::default()
        };

        let mismatch_day = NaiveDate::from_ymd_opt(2026, 12, 14).unwrap().and_hms_opt(2, 30, 0).unwrap();
        let exact = NaiveDate::from_ymd_opt(2026, 12, 15).unwrap().and_hms_opt(2, 30, 20).unwrap();
        assert!(!should_trigger_start(&q, mismatch_day));
        assert!(should_trigger_start(&q, exact));

        q.last_triggered_start_minute = Some(minute_stamp(exact));
        assert!(!should_trigger_start(&q, exact));

        let periodic = DownloadQueue {
            start_at_enabled: true,
            start_time: "23:15".to_string(),
            start_once_on_date: false,
            repeat_days_of_week: vec![1, 5], // Mon, Fri
            ..Default::default()
        };
        let mon = NaiveDate::from_ymd_opt(2026, 12, 14).unwrap().and_hms_opt(23, 15, 0).unwrap();
        let tue = NaiveDate::from_ymd_opt(2026, 12, 15).unwrap().and_hms_opt(23, 15, 0).unwrap();
        assert!(should_trigger_start(&periodic, mon));
        assert!(!should_trigger_start(&periodic, tue));
    }

    #[test]
    fn stop_schedule_and_dedupe_work() {
        let mut q = DownloadQueue {
            stop_at_enabled: true,
            stop_time: "06:00".to_string(),
            ..Default::default()
        };
        let before = NaiveDate::from_ymd_opt(2026, 12, 12).unwrap().and_hms_opt(5, 59, 0).unwrap();
        let exact = NaiveDate::from_ymd_opt(2026, 12, 12).unwrap().and_hms_opt(6, 0, 5).unwrap();
        assert!(!should_trigger_stop(&q, before));
        assert!(should_trigger_stop(&q, exact));
        q.last_triggered_stop_minute = Some(minute_stamp(exact));
        assert!(!should_trigger_stop(&q, exact));
    }
}
