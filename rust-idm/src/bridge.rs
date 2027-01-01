use crate::models::{CaptureRequest, DEFAULT_EXTENSION_ID};
use std::io::{Read, Write};
use std::path::PathBuf;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::{TcpListener, TcpStream};
use tokio::sync::mpsc;

pub const APP_VERSION: &str = env!("CARGO_PKG_VERSION");
pub const NATIVE_HOST_NAME: &str = "com.idmclone.host";

pub async fn start_bridge_server(
    port: u16,
    token: String,
    capture_tx: mpsc::UnboundedSender<CaptureRequest>,
) -> Result<(), String> {
    let addr = format!("127.0.0.1:{}", port);
    let listener = TcpListener::bind(&addr).await.map_err(|e| e.to_string())?;
    crate::storage::write_bridge_json(port, &token);

    tokio::spawn(async move {
        loop {
            let Ok((stream, _)) = listener.accept().await else {
                break;
            };
            let tok = token.clone();
            let tx = capture_tx.clone();
            tokio::spawn(async move {
                let _ = handle_http_connection(stream, port, &tok, tx).await;
            });
        }
    });

    Ok(())
}

async fn handle_http_connection(
    mut stream: TcpStream,
    port: u16,
    expected_token: &str,
    capture_tx: mpsc::UnboundedSender<CaptureRequest>,
) -> std::io::Result<()> {
    let mut buf = Vec::with_capacity(8192);
    let mut tmp = [0u8; 4096];
    let header_end;
    loop {
        let n = stream.read(&mut tmp).await?;
        if n == 0 {
            return Ok(());
        }
        buf.extend_from_slice(&tmp[..n]);
        if let Some(pos) = buf.windows(4).position(|w| w == b"\r\n\r\n") {
            header_end = pos + 4;
            break;
        }
        if buf.len() > 65536 {
            write_http_json(&mut stream, 400, r#"{"ok":false,"error":"header too large"}"#).await?;
            return Ok(());
        }
    }

    let header_text = String::from_utf8_lossy(&buf[..header_end]);
    let mut lines = header_text.split("\r\n");
    let request_line = lines.next().unwrap_or("");
    let mut parts = request_line.split_whitespace();
    let method = parts.next().unwrap_or("");
    let raw_path = parts.next().unwrap_or("/");
    let path = raw_path.split('?').next().unwrap_or("/");

    let mut content_length: usize = 0;
    let mut provided_token = String::new();
    for line in lines {
        if let Some((k, v)) = line.split_once(':') {
            let kl = k.trim().to_ascii_lowercase();
            if kl == "content-length" {
                content_length = v.trim().parse().unwrap_or(0);
            } else if kl == "x-idmclone-token" {
                provided_token = v.trim().to_string();
            }
        }
    }

    if method.eq_ignore_ascii_case("OPTIONS") {
        let cors = "HTTP/1.1 204 No Content\r\nAccess-Control-Allow-Origin: *\r\nAccess-Control-Allow-Headers: *\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        stream.write_all(cors.as_bytes()).await?;
        return Ok(());
    }

    if method.eq_ignore_ascii_case("GET") && path.eq_ignore_ascii_case("/health") {
        let body = format!(
            r#"{{"ok":true,"engine":"rust","version":"{}","port":{}}}"#,
            APP_VERSION, port
        );
        write_http_json(&mut stream, 200, &body).await?;
        return Ok(());
    }

    if method.eq_ignore_ascii_case("POST") && path.eq_ignore_ascii_case("/capture") {
        if provided_token != expected_token {
            write_http_json(&mut stream, 401, r#"{"ok":false,"error":"invalid token"}"#).await?;
            return Ok(());
        }
        while buf.len() < header_end + content_length && content_length <= 1_048_576 {
            let n = stream.read(&mut tmp).await?;
            if n == 0 {
                break;
            }
            buf.extend_from_slice(&tmp[..n]);
        }
        let body_bytes = &buf[header_end..(header_end + content_length).min(buf.len())];
        match serde_json::from_slice::<CaptureRequest>(body_bytes) {
            Ok(req) if !req.url.trim().is_empty() => {
                let _ = capture_tx.send(req);
                write_http_json(&mut stream, 200, r#"{"ok":true,"accepted":true}"#).await?;
            }
            _ => {
                write_http_json(&mut stream, 400, r#"{"ok":false,"error":"invalid capture payload"}"#).await?;
            }
        }
        return Ok(());
    }

    write_http_json(&mut stream, 404, r#"{"ok":false,"error":"not found"}"#).await?;
    Ok(())
}

async fn write_http_json(stream: &mut TcpStream, status: u16, json: &str) -> std::io::Result<()> {
    let reason = match status {
        200 => "OK",
        400 => "Bad Request",
        401 => "Unauthorized",
        404 => "Not Found",
        _ => "Error",
    };
    let resp = format!(
        "HTTP/1.1 {} {}\r\nContent-Type: application/json; charset=utf-8\r\nAccess-Control-Allow-Origin: *\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
        status,
        reason,
        json.len(),
        json
    );
    stream.write_all(resp.as_bytes()).await
}

pub fn read_native_message<R: Read>(reader: &mut R) -> std::io::Result<Option<serde_json::Value>> {
    let mut len_buf = [0u8; 4];
    match reader.read_exact(&mut len_buf) {
        Ok(()) => {}
        Err(e) if e.kind() == std::io::ErrorKind::UnexpectedEof => return Ok(None),
        Err(e) => return Err(e),
    }
    let len = u32::from_le_bytes(len_buf) as usize;
    if len == 0 || len > 4 * 1024 * 1024 {
        return Ok(None);
    }
    let mut payload = vec![0u8; len];
    reader.read_exact(&mut payload)?;
    let val = serde_json::from_slice(&payload).ok();
    Ok(val)
}

pub fn write_native_message<W: Write>(writer: &mut W, value: &serde_json::Value) -> std::io::Result<()> {
    let bytes = serde_json::to_vec(value).unwrap_or_default();
    let len_bytes = (bytes.len() as u32).to_le_bytes();
    writer.write_all(&len_bytes)?;
    writer.write_all(&bytes)?;
    writer.flush()
}

pub fn run_native_host_stdio() {
    let mut stdin = std::io::stdin().lock();
    let mut stdout = std::io::stdout().lock();

    while let Ok(Some(msg)) = read_native_message(&mut stdin) {
        let msg_type = msg.get("type").and_then(|v| v.as_str()).unwrap_or("");
        if msg_type.eq_ignore_ascii_case("ping") {
            let reply = serde_json::json!({ "ok": true, "pong": true, "engine": "rust" });
            let _ = write_native_message(&mut stdout, &reply);
            continue;
        }

        let payload = msg.get("payload").cloned().unwrap_or(msg);
        let rt = tokio::runtime::Builder::new_current_thread().enable_all().build();
        let reply = match rt {
            Ok(rt) => rt.block_on(async {
                let Some((port, token)) = ensure_bridge_ready().await else {
                    return serde_json::json!({ "ok": false, "error": "Could not connect to or start IDM Clone desktop app" });
                };
                let client = reqwest::Client::builder()
                    .timeout(std::time::Duration::from_secs(5))
                    .build()
                    .unwrap_or_else(|_| reqwest::Client::new());
                let resp = client
                    .post(format!("http://127.0.0.1:{}/capture", port))
                    .header("X-IdmClone-Token", token)
                    .json(&payload)
                    .send()
                    .await;
                match resp {
                    Ok(r) if r.status().is_success() => serde_json::json!({ "ok": true }),
                    Ok(r) => serde_json::json!({ "ok": false, "status": r.status().as_u16() }),
                    Err(e) => serde_json::json!({ "ok": false, "error": e.to_string() }),
                }
            }),
            Err(e) => serde_json::json!({ "ok": false, "error": e.to_string() }),
        };
        let _ = write_native_message(&mut stdout, &reply);
    }
}

fn read_bridge_json() -> Option<(u16, String)> {
    let bridge_path = std::env::var("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|_| PathBuf::from("."))
        .join("IdmClone")
        .join("bridge.json");
    let text = std::fs::read_to_string(bridge_path).ok()?;
    let info: serde_json::Value = serde_json::from_str(&text).ok()?;
    let port = info.get("port").and_then(|v| v.as_u64()).unwrap_or(19742) as u16;
    let token = info.get("token").and_then(|v| v.as_str())?.to_string();
    Some((port, token))
}

async fn check_bridge_health(client: &reqwest::Client, port: u16) -> bool {
    let url = format!("http://127.0.0.1:{}/health", port);
    matches!(client.get(url).send().await, Ok(r) if r.status().is_success())
}

async fn ensure_bridge_ready() -> Option<(u16, String)> {
    let client = reqwest::Client::builder()
        .timeout(std::time::Duration::from_millis(900))
        .build()
        .unwrap_or_else(|_| reqwest::Client::new());

    if let Some((port, token)) = read_bridge_json() {
        if check_bridge_health(&client, port).await {
            return Some((port, token));
        }
    }

    if let Ok(exe) = std::env::current_exe() {
        let _ = std::process::Command::new(exe).arg("--minimized").spawn();
    }

    for _ in 0..24 {
        tokio::time::sleep(std::time::Duration::from_millis(250)).await;
        if let Some((port, token)) = read_bridge_json() {
            if check_bridge_health(&client, port).await {
                return Some((port, token));
            }
        }
    }
    None
}

const EMBEDDED_EXT_FILES: &[(&str, &[u8])] = &[
    ("manifest.json", include_bytes!("../../extension/manifest.json")),
    ("background.js", include_bytes!("../../extension/background.js")),
    ("content.js", include_bytes!("../../extension/content.js")),
    ("content.css", include_bytes!("../../extension/content.css")),
    ("popup.html", include_bytes!("../../extension/popup.html")),
    ("popup.js", include_bytes!("../../extension/popup.js")),
    ("popup.css", include_bytes!("../../extension/popup.css")),
    ("icons/icon16.png", include_bytes!("../../extension/icons/icon16.png")),
    ("icons/icon48.png", include_bytes!("../../extension/icons/icon48.png")),
    ("icons/icon128.png", include_bytes!("../../extension/icons/icon128.png")),
];

pub fn locate_or_extract_extension_dir() -> Result<PathBuf, String> {
    if let Ok(exe) = std::env::current_exe() {
        if let Some(dir) = exe.parent() {
            let direct = dir.join("extension");
            if direct.join("manifest.json").exists() {
                return Ok(direct);
            }
            if let Some(parent) = dir.parent() {
                let sibling = parent.join("extension");
                if sibling.join("manifest.json").exists() {
                    return Ok(sibling);
                }
            }
        }
    }

    let data_ext = std::env::var("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|_| PathBuf::from("."))
        .join("IdmClone")
        .join("extension");
    for (rel, bytes) in EMBEDDED_EXT_FILES {
        let dest = data_ext.join(rel);
        if let Some(p) = dest.parent() {
            std::fs::create_dir_all(p).map_err(|e| e.to_string())?;
        }
        std::fs::write(&dest, bytes).map_err(|e| e.to_string())?;
    }
    Ok(data_ext)
}

pub fn normalize_extension_id(raw: &str) -> Result<String, String> {
    let mut s = raw.trim().to_ascii_lowercase();
    if let Some(rest) = s.strip_prefix("chrome-extension://") {
        s = rest.to_string();
    }
    s = s.trim_matches('/').to_string();
    if let Some((head, _)) = s.split_once('/') {
        s = head.to_string();
    }
    if s.is_empty() {
        return Err("Extension ID is empty".to_string());
    }
    if s.len() != 32 || !s.chars().all(|c| ('a'..='p').contains(&c)) {
        return Err("Extension ID must be 32 characters (a-p), e.g. kgakekdkkigdnfpdmdpmiieocibgpocn".to_string());
    }
    Ok(s)
}

pub fn build_allowed_origins(extension_id: &str) -> Result<Vec<String>, String> {
    let mut origins = vec![format!("chrome-extension://{}/", DEFAULT_EXTENSION_ID)];
    let trimmed = extension_id.trim();
    if !trimmed.is_empty() {
        let clean = normalize_extension_id(trimmed)?;
        let custom_origin = format!("chrome-extension://{}/", clean);
        if !origins.iter().any(|o| o.eq_ignore_ascii_case(&custom_origin)) {
            origins.push(custom_origin);
        }
    }
    Ok(origins)
}

fn clean_exe_path(path: &std::path::Path) -> String {
    let resolved = std::fs::canonicalize(path).unwrap_or_else(|_| path.to_path_buf());
    let s = resolved.to_string_lossy();
    s.strip_prefix(r"\\?\").unwrap_or(&s).to_string()
}

pub fn register_native_host_default() -> Result<String, String> {
    register_native_host(DEFAULT_EXTENSION_ID)
}

pub fn register_native_host(extension_id: &str) -> Result<String, String> {
    let allowed_origins = build_allowed_origins(extension_id)?;
    let exe = std::env::current_exe().map_err(|e| e.to_string())?;
    let exe_str = clean_exe_path(&exe);

    let data_dir = std::env::var("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|_| PathBuf::from("."))
        .join("IdmClone");
    std::fs::create_dir_all(&data_dir).map_err(|e| e.to_string())?;
    let manifest_path = data_dir.join("com.idmclone.host.json");

    let manifest = serde_json::json!({
        "name": NATIVE_HOST_NAME,
        "description": "IDM Clone Native Messaging Host (Rust)",
        "path": exe_str,
        "type": "stdio",
        "allowed_origins": allowed_origins
    });
    let text = serde_json::to_string_pretty(&manifest).map_err(|e| e.to_string())?;
    std::fs::write(&manifest_path, text.as_bytes()).map_err(|e| e.to_string())?;

    #[cfg(target_os = "windows")]
    {
        use winreg::enums::HKEY_CURRENT_USER;
        use winreg::RegKey;
        let hkcu = RegKey::predef(HKEY_CURRENT_USER);
        let manifest_str = manifest_path.to_string_lossy().to_string();

        let core_keys = [
            format!(r"Software\Google\Chrome\NativeMessagingHosts\{}", NATIVE_HOST_NAME),
            format!(r"Software\Microsoft\Edge\NativeMessagingHosts\{}", NATIVE_HOST_NAME),
        ];
        let extra_keys = [
            format!(r"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\{}", NATIVE_HOST_NAME),
            format!(r"Software\CocCoc\Browser\NativeMessagingHosts\{}", NATIVE_HOST_NAME),
            format!(r"Software\Chromium\NativeMessagingHosts\{}", NATIVE_HOST_NAME),
            format!(r"Software\Vivaldi\NativeMessagingHosts\{}", NATIVE_HOST_NAME),
        ];

        let mut core_ok = 0usize;
        let mut last_err = String::new();
        for subkey in &core_keys {
            match hkcu.create_subkey(subkey) {
                Ok((key, _)) => match key.set_value("", &manifest_str) {
                    Ok(()) => core_ok += 1,
                    Err(e) => last_err = e.to_string(),
                },
                Err(e) => last_err = e.to_string(),
            }
        }
        for subkey in &extra_keys {
            if let Ok((key, _)) = hkcu.create_subkey(subkey) {
                let _ = key.set_value("", &manifest_str);
            }
        }
        if core_ok == 0 {
            return Err(if last_err.is_empty() {
                "Failed to write Chrome/Edge HKCU registry key".to_string()
            } else {
                last_err
            });
        }
    }

    Ok(manifest_path.to_string_lossy().to_string())
}

pub fn native_host_status() -> (bool, String) {
    #[cfg(target_os = "windows")]
    {
        use winreg::enums::HKEY_CURRENT_USER;
        use winreg::RegKey;
        let hkcu = RegKey::predef(HKEY_CURRENT_USER);
        let cur_exe = std::env::current_exe()
            .map(|p| clean_exe_path(&p))
            .unwrap_or_default();

        for (browser, subkey) in [
            ("Chrome", format!(r"Software\Google\Chrome\NativeMessagingHosts\{}", NATIVE_HOST_NAME)),
            ("Edge", format!(r"Software\Microsoft\Edge\NativeMessagingHosts\{}", NATIVE_HOST_NAME)),
        ] {
            if let Ok(key) = hkcu.open_subkey(&subkey) {
                if let Ok(manifest_str) = key.get_value::<String, _>("") {
                    let mf_path = PathBuf::from(&manifest_str);
                    if !mf_path.exists() {
                        return (false, format!("{} registry points to missing manifest: {}", browser, manifest_str));
                    }
                    if let Ok(raw) = std::fs::read_to_string(&mf_path) {
                        if let Ok(v) = serde_json::from_str::<serde_json::Value>(&raw) {
                            let host_path = v.get("path").and_then(|x| x.as_str()).unwrap_or("");
                            if !host_path.is_empty() && PathBuf::from(host_path).exists() {
                                if !cur_exe.is_empty() && !host_path.eq_ignore_ascii_case(&cur_exe) {
                                    return (true, format!("Registered (points to another exe: {})", host_path));
                                }
                                return (true, manifest_str);
                            }
                            return (false, format!("Manifest host exe missing: {}", host_path));
                        }
                    }
                    return (false, format!("Invalid JSON manifest: {}", manifest_str));
                }
            }
        }
    }
    (false, "Not registered in HKCU Chrome/Edge NativeMessagingHosts".to_string())
}

#[allow(dead_code)]
pub fn is_native_host_registered() -> bool {
    native_host_status().0
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Cursor;

    #[test]
    fn native_messaging_4byte_le_framing_roundtrip() {
        let mut buf = Vec::new();
        let msg = serde_json::json!({ "type": "ping", "id": 42 });
        write_native_message(&mut buf, &msg).unwrap();

        let len = u32::from_le_bytes([buf[0], buf[1], buf[2], buf[3]]) as usize;
        assert_eq!(len, buf.len() - 4);

        let mut cur = Cursor::new(buf);
        let decoded = read_native_message(&mut cur).unwrap().unwrap();
        assert_eq!(decoded["type"], "ping");
        assert_eq!(decoded["id"], 42);
    }

    #[test]
    fn normalize_extension_id_strips_prefix_and_validates() {
        let stripped = normalize_extension_id("chrome-extension://KGAKEKDKKIGDNFPDMDPMIIEOCIBGPOCN/").unwrap();
        assert_eq!(stripped, DEFAULT_EXTENSION_ID);
        assert!(normalize_extension_id("   ").is_err());
        assert!(normalize_extension_id("not-valid-id").is_err());
        assert!(normalize_extension_id("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz").is_err());
    }

    #[test]
    fn build_allowed_origins_deduplicates_default() {
        let same = build_allowed_origins(DEFAULT_EXTENSION_ID).unwrap();
        assert_eq!(same.len(), 1);
        let empty = build_allowed_origins("  ").unwrap();
        assert_eq!(empty.len(), 1);

        let custom = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        let both = build_allowed_origins(&format!("chrome-extension://{}/", custom)).unwrap();
        assert_eq!(both.len(), 2);
        assert_eq!(both[0], format!("chrome-extension://{}/", DEFAULT_EXTENSION_ID));
        assert_eq!(both[1], format!("chrome-extension://{}/", custom));
    }
}
