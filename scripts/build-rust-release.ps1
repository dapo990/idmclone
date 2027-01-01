param(
    [string]$Version = "",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"

$RootDir = Split-Path -Parent $PSScriptRoot
$RustDir = Join-Path $RootDir "rust-idm"
$DistDir = Join-Path $RootDir "dist-rust"
$IssPath = Join-Path $RootDir "installer\IdmCloneRust.iss"

if ([string]::IsNullOrWhiteSpace($Version)) {
    $CargoToml = Get-Content (Join-Path $RustDir "Cargo.toml") -Raw
    if ($CargoToml -match '(?m)^version\s*=\s*"([^"]+)"') {
        $Version = $matches[1]
    } else {
        throw "Could not parse version from rust-idm/Cargo.toml"
    }
}

Write-Host "=== IDM Clone Rust Edition Release Packager (v$Version) ===" -ForegroundColor Cyan

Push-Location $RustDir
try {
    if (-not $SkipTests) {
        Write-Host "[1/4] Running cargo test --release..." -ForegroundColor Yellow
        cargo test --release
        if ($LASTEXITCODE -ne 0) {
            throw "cargo test --release failed with exit code $LASTEXITCODE"
        }
    }

    Write-Host "[2/4] Building cargo build --release..." -ForegroundColor Yellow
    cargo build --release
    if ($LASTEXITCODE -ne 0) {
        throw "cargo build --release failed with exit code $LASTEXITCODE"
    }
}
finally {
    Pop-Location
}

$ReleaseExe = Join-Path $RustDir "target\release\idm-clone-rust.exe"
if (-not (Test-Path $ReleaseExe)) {
    throw "Missing release binary: $ReleaseExe"
}

if (Test-Path $DistDir) {
    Get-ChildItem -Path $DistDir -Force | Remove-Item -Recurse -Force
} else {
    New-Item -ItemType Directory -Path $DistDir | Out-Null
}

$PortablePath = Join-Path $DistDir "IdmClone-Rust-v$Version-win-x64-portable.exe"
Write-Host "[3/4] Creating single-file portable EXE -> $PortablePath" -ForegroundColor Yellow
Copy-Item -Path $ReleaseExe -Destination $PortablePath -Force

$IsccCandidates = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$Iscc = $IsccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

if ($Iscc) {
    Write-Host "[4/4] Building Inno Setup installer via $Iscc..." -ForegroundColor Yellow
    & $Iscc "/DMyAppVersion=$Version" $IssPath
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC.exe failed with exit code $LASTEXITCODE"
    }
} else {
    Write-Warning "ISCC.exe not found; skipped setup installer build."
}

Write-Host "`nArtifacts in ${DistDir}:" -ForegroundColor Green
Get-ChildItem -Path $DistDir | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
