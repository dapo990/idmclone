use crate::models::CompletionPowerAction;
use std::path::Path;
use std::process::Command;

#[cfg(target_os = "windows")]
use std::os::windows::process::CommandExt;

#[cfg(target_os = "windows")]
const CREATE_NO_WINDOW: u32 = 0x0800_0000;

pub fn build_shutdown_args(action: CompletionPowerAction, force: bool) -> Option<Vec<&'static str>> {
    match action {
        CompletionPowerAction::Shutdown => Some(if force { vec!["/s", "/f", "/t", "0"] } else { vec!["/s", "/t", "0"] }),
        CompletionPowerAction::Restart => Some(if force { vec!["/r", "/f", "/t", "0"] } else { vec!["/r", "/t", "0"] }),
        _ => None,
    }
}

pub fn execute_power_action(action: CompletionPowerAction, force: bool, dry_run: bool) -> String {
    if matches!(action, CompletionPowerAction::None | CompletionPowerAction::ExitApp) {
        return "NOOP".to_string();
    }
    if dry_run {
        return format!("DRY_RUN:{:?}:force={}", action, force);
    }

    #[cfg(target_os = "windows")]
    {
        match action {
            CompletionPowerAction::Shutdown | CompletionPowerAction::Restart => {
                if let Some(args) = build_shutdown_args(action, force) {
                    let _ = Command::new("shutdown.exe")
                        .args(args)
                        .creation_flags(CREATE_NO_WINDOW)
                        .spawn();
                }
            }
            CompletionPowerAction::Sleep => unsafe {
                let f = if force { 1 } else { 0 };
                windows_sys::Win32::System::Power::SetSuspendState(0, f, 0);
            },
            CompletionPowerAction::Hibernate => unsafe {
                let f = if force { 1 } else { 0 };
                windows_sys::Win32::System::Power::SetSuspendState(1, f, 0);
            },
            CompletionPowerAction::Lock => unsafe {
                windows_sys::Win32::System::Shutdown::LockWorkStation();
            },
            _ => {}
        }
    }

    format!("EXECUTED:{:?}:force={}", action, force)
}

pub fn open_file(path: &Path) {
    #[cfg(target_os = "windows")]
    {
        if path.exists() {
            let _ = Command::new("cmd")
                .args(["/C", "start", "", &path.to_string_lossy()])
                .creation_flags(CREATE_NO_WINDOW)
                .spawn();
        }
    }
}

pub fn open_containing_folder(file_path: &Path, fallback_dir: &Path) {
    #[cfg(target_os = "windows")]
    {
        if file_path.exists() {
            let arg = format!("/select,\"{}\"", file_path.to_string_lossy());
            let _ = Command::new("explorer.exe").raw_arg(&arg).spawn();
        } else if fallback_dir.exists() {
            let _ = Command::new("explorer.exe").arg(fallback_dir).spawn();
        }
    }
}

pub fn is_startup_enabled() -> bool {
    #[cfg(target_os = "windows")]
    {
        use winreg::enums::HKEY_CURRENT_USER;
        use winreg::RegKey;
        let hkcu = RegKey::predef(HKEY_CURRENT_USER);
        if let Ok(key) = hkcu.open_subkey(r"Software\Microsoft\Windows\CurrentVersion\Run") {
            let val: Result<String, _> = key.get_value("IdmCloneRust");
            return val.map(|s| !s.trim().is_empty()).unwrap_or(false);
        }
    }
    false
}

pub fn set_startup_enabled(enabled: bool) -> Result<(), String> {
    #[cfg(target_os = "windows")]
    {
        use winreg::enums::{HKEY_CURRENT_USER, KEY_WRITE};
        use winreg::RegKey;
        let hkcu = RegKey::predef(HKEY_CURRENT_USER);
        let (key, _) = hkcu
            .create_subkey_with_flags(r"Software\Microsoft\Windows\CurrentVersion\Run", KEY_WRITE)
            .map_err(|e| e.to_string())?;
        if enabled {
            let exe = std::env::current_exe().map_err(|e| e.to_string())?;
            let cmd = format!("\"{}\" --minimized", exe.to_string_lossy());
            key.set_value("IdmCloneRust", &cmd).map_err(|e| e.to_string())?;
        } else {
            let _ = key.delete_value("IdmCloneRust");
        }
    }
    Ok(())
}

pub struct SingleInstanceGuard {
    #[cfg(target_os = "windows")]
    handle: windows_sys::Win32::Foundation::HANDLE,
    pub already_exists: bool,
}

impl SingleInstanceGuard {
    pub fn acquire(name: &str) -> Self {
        #[cfg(target_os = "windows")]
        unsafe {
            let wide: Vec<u16> = name.encode_utf16().chain(std::iter::once(0)).collect();
            let handle = windows_sys::Win32::System::Threading::CreateMutexW(
                std::ptr::null(),
                1,
                wide.as_ptr(),
            );
            let err = windows_sys::Win32::Foundation::GetLastError();
            let already_exists = err == windows_sys::Win32::Foundation::ERROR_ALREADY_EXISTS;
            return Self { handle, already_exists };
        }
        #[cfg(not(target_os = "windows"))]
        Self { already_exists: false }
    }
}

impl Drop for SingleInstanceGuard {
    fn drop(&mut self) {
        #[cfg(target_os = "windows")]
        unsafe {
            if !self.handle.is_null() {
                windows_sys::Win32::Foundation::CloseHandle(self.handle);
            }
        }
    }
}

#[cfg(target_os = "windows")]
static SAVED_POS: std::sync::Mutex<Option<(i32, i32)>> = std::sync::Mutex::new(None);
static PARKED_IN_TRAY: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);

pub fn is_window_visible_by_title(title: &str) -> bool {
    if PARKED_IN_TRAY.load(std::sync::atomic::Ordering::Relaxed) {
        return false;
    }
    #[cfg(target_os = "windows")]
    unsafe {
        let wide: Vec<u16> = title.encode_utf16().chain(std::iter::once(0)).collect();
        let hwnd = windows_sys::Win32::UI::WindowsAndMessaging::FindWindowW(std::ptr::null(), wide.as_ptr());
        !hwnd.is_null() && windows_sys::Win32::UI::WindowsAndMessaging::IsWindowVisible(hwnd) != 0
    }
    #[cfg(not(target_os = "windows"))]
    {
        let _ = title;
        true
    }
}

pub fn hide_window_to_tray_by_title(title: &str) {
    PARKED_IN_TRAY.store(true, std::sync::atomic::Ordering::Relaxed);
    #[cfg(target_os = "windows")]
    unsafe {
        use windows_sys::Win32::Foundation::RECT;
        use windows_sys::Win32::UI::WindowsAndMessaging::{
            FindWindowW, GetWindowLongPtrW, GetWindowRect, SetWindowLongPtrW, SetWindowPos, ShowWindow,
            GWL_EXSTYLE, SWP_FRAMECHANGED, SWP_NOACTIVATE, SWP_NOSIZE, SWP_NOZORDER, SW_HIDE,
            SW_SHOWNOACTIVATE, WS_EX_APPWINDOW, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW,
        };
        let wide: Vec<u16> = title.encode_utf16().chain(std::iter::once(0)).collect();
        let hwnd = FindWindowW(std::ptr::null(), wide.as_ptr());
        if !hwnd.is_null() {
            let mut rect = RECT { left: 0, top: 0, right: 0, bottom: 0 };
            if GetWindowRect(hwnd, &mut rect) != 0 && rect.left > -10000 && rect.top > -10000 {
                *SAVED_POS.lock().unwrap() = Some((rect.left, rect.top));
            }
            ShowWindow(hwnd, SW_HIDE);
            let ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
            let new_ex = (ex & !(WS_EX_APPWINDOW as isize))
                | (WS_EX_TOOLWINDOW as isize)
                | (WS_EX_NOACTIVATE as isize);
            SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new_ex);
            SetWindowPos(
                hwnd,
                std::ptr::null_mut(),
                -20000,
                -20000,
                0,
                0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED,
            );
            ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        }
    }
    #[cfg(not(target_os = "windows"))]
    let _ = title;
}

pub fn set_window_dark_titlebar(title: &str, dark: bool) {
    #[cfg(target_os = "windows")]
    unsafe {
        let wide: Vec<u16> = title.encode_utf16().chain(std::iter::once(0)).collect();
        let hwnd = windows_sys::Win32::UI::WindowsAndMessaging::FindWindowW(std::ptr::null(), wide.as_ptr());
        if !hwnd.is_null() {
            let val: i32 = if dark { 1 } else { 0 };
            let _ = windows_sys::Win32::Graphics::Dwm::DwmSetWindowAttribute(
                hwnd,
                20,
                &val as *const i32 as *const core::ffi::c_void,
                core::mem::size_of::<i32>() as u32,
            );
        }
    }
    #[cfg(not(target_os = "windows"))]
    {
        let _ = (title, dark);
    }
}

pub fn show_window_by_title(title: &str) {
    PARKED_IN_TRAY.store(false, std::sync::atomic::Ordering::Relaxed);
    #[cfg(target_os = "windows")]
    unsafe {
        use windows_sys::Win32::Foundation::RECT;
        use windows_sys::Win32::UI::WindowsAndMessaging::{
            FindWindowW, GetSystemMetrics, GetWindowLongPtrW, GetWindowRect, SetForegroundWindow,
            SetWindowLongPtrW, SetWindowPos, ShowWindow, GWL_EXSTYLE, SM_CXSCREEN, SM_CYSCREEN,
            SWP_FRAMECHANGED, SWP_NOSIZE, SWP_NOZORDER, SW_HIDE, SW_RESTORE, SW_SHOW, WS_EX_APPWINDOW,
            WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW,
        };
        let wide: Vec<u16> = title.encode_utf16().chain(std::iter::once(0)).collect();
        let hwnd = FindWindowW(std::ptr::null(), wide.as_ptr());
        if !hwnd.is_null() {
            let mut rect = RECT { left: 0, top: 0, right: 1060, bottom: 640 };
            let _ = GetWindowRect(hwnd, &mut rect);
            let w = (rect.right - rect.left).max(760);
            let h = (rect.bottom - rect.top).max(480);
            let (rx, ry) = SAVED_POS.lock().unwrap().unwrap_or_else(|| {
                let sw = GetSystemMetrics(SM_CXSCREEN).max(1024);
                let sh = GetSystemMetrics(SM_CYSCREEN).max(768);
                (((sw - w) / 2).max(20), ((sh - h) / 2).max(20))
            });
            ShowWindow(hwnd, SW_HIDE);
            let ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
            let new_ex = (ex & !((WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) as isize)) | (WS_EX_APPWINDOW as isize);
            SetWindowLongPtrW(hwnd, GWL_EXSTYLE, new_ex);
            SetWindowPos(
                hwnd,
                std::ptr::null_mut(),
                rx,
                ry,
                0,
                0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED,
            );
            ShowWindow(hwnd, SW_SHOW);
            ShowWindow(hwnd, SW_RESTORE);
            SetForegroundWindow(hwnd);
        }
    }
    #[cfg(not(target_os = "windows"))]
    let _ = title;
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn shutdown_args_and_dry_run_work() {
        assert_eq!(
            build_shutdown_args(CompletionPowerAction::Shutdown, false),
            Some(vec!["/s", "/t", "0"])
        );
        assert_eq!(
            build_shutdown_args(CompletionPowerAction::Shutdown, true),
            Some(vec!["/s", "/f", "/t", "0"])
        );
        assert_eq!(
            build_shutdown_args(CompletionPowerAction::Restart, true),
            Some(vec!["/r", "/f", "/t", "0"])
        );
        assert_eq!(build_shutdown_args(CompletionPowerAction::Sleep, false), None);

        assert_eq!(
            execute_power_action(CompletionPowerAction::Sleep, false, true),
            "DRY_RUN:Sleep:force=false"
        );
        assert_eq!(
            execute_power_action(CompletionPowerAction::None, false, true),
            "NOOP"
        );
    }
}
