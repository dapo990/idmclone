fn main() {
    println!("cargo:rerun-if-changed=Cargo.toml");
    #[cfg(target_os = "windows")]
    {
        let pkg_ver = std::env::var("CARGO_PKG_VERSION").unwrap_or_else(|_| "1.0.4".to_string());
        let win_ver = format!("{pkg_ver}.0");
        let ico_path = std::path::Path::new("../src/IdmClone.App/Assets/idmclone.ico");
        if ico_path.exists() {
            let mut res = winres::WindowsResource::new();
            res.set_icon(ico_path.to_str().unwrap());
            res.set("ProductName", "IDM Clone (Rust Edition)");
            res.set("FileDescription", "Native Rust Multi-Segment Download Manager");
            res.set("FileVersion", &win_ver);
            res.set("ProductVersion", &win_ver);
            let _ = res.compile();
        }
    }
}
