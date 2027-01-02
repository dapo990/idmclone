[CmdletBinding()]
param(
    [switch]$SkipTests,
    [ValidateSet('none', 'patch', 'minor', 'major')]
    [string]$Bump = 'none'
)

$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$AppCsproj = Join-Path $RepoRoot "src\IdmClone.App\IdmClone.App.csproj"
$NativeHostCsproj = Join-Path $RepoRoot "src\IdmClone.NativeHost\IdmClone.NativeHost.csproj"
$SlnPath = Join-Path $RepoRoot "IdmClone.sln"
$IssPath = Join-Path $RepoRoot "installer\IdmClone.iss"
$DistDir = Join-Path $RepoRoot "dist"
$SingleFileStagingDir = Join-Path $DistDir "singlefile"
$SetupStagingDir = Join-Path $DistDir "setup-staging"
$EmbeddedExtZip = Join-Path $RepoRoot "src\IdmClone.App\Assets\extension.zip"

# Read version from App csproj
[xml]$csprojXml = Get-Content $AppCsproj -Encoding UTF8
$Version = ($csprojXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = "2.0.6"
}

if ($Bump -ne 'none') {
    $vParts = $Version.Split('.')
    $maj = [int]$vParts[0]
    $min = if ($vParts.Length -gt 1) { [int]$vParts[1] } else { 0 }
    $pat = if ($vParts.Length -gt 2) { [int]$vParts[2] } else { 0 }
    switch ($Bump) {
        'patch' { $pat++ }
        'minor' { $min++; $pat = 0 }
        'major' { $maj++; $min = 0; $pat = 0 }
    }
    $NewVersion = "$maj.$min.$pat"
    $csprojRaw = Get-Content $AppCsproj -Raw -Encoding UTF8
    $csprojUpdated = [regex]::Replace($csprojRaw, '(<Version>)[^<]+(</Version>)', "`${1}$NewVersion`${2}")
    [System.IO.File]::WriteAllText($AppCsproj, $csprojUpdated, (New-Object System.Text.UTF8Encoding($true)))
    Write-Host "Bumped version: $Version -> $NewVersion" -ForegroundColor Magenta
    $Version = $NewVersion
}

Write-Host "=== Building IDM Clone v$Version Release ===" -ForegroundColor Cyan

# Keep extension/manifest.json, LocalBridgeServer.cs, and Localization About strings synced with IdmClone.App.csproj
$ExtManifestPath = Join-Path $RepoRoot "extension\manifest.json"
if (Test-Path $ExtManifestPath) {
    $manifestRaw = Get-Content $ExtManifestPath -Raw -Encoding UTF8
    $manifestUpdated = [regex]::Replace($manifestRaw, '("version"\s*:\s*)"[^"]+"', "`${1}`"$Version`"")
    [System.IO.File]::WriteAllText($ExtManifestPath, $manifestUpdated, (New-Object System.Text.UTF8Encoding($false)))
}
$BridgeServerPath = Join-Path $RepoRoot "src\IdmClone.Core\Bridge\LocalBridgeServer.cs"
if (Test-Path $BridgeServerPath) {
    $bridgeRaw = Get-Content $BridgeServerPath -Raw -Encoding UTF8
    $bridgeUpdated = [regex]::Replace($bridgeRaw, '(version\s*=\s*)"[^"]+"', "`${1}`"$Version`"")
    [System.IO.File]::WriteAllText($BridgeServerPath, $bridgeUpdated, (New-Object System.Text.UTF8Encoding($false)))
}
foreach ($locFile in @("src\IdmClone.App\Localization\Strings.vi.xaml", "src\IdmClone.App\Localization\Strings.en.xaml")) {
    $locPath = Join-Path $RepoRoot $locFile
    if (Test-Path $locPath) {
        $locRaw = Get-Content $locPath -Raw -Encoding UTF8
        $locUpdated = [regex]::Replace($locRaw, '(x:Key="Loc_AppTitle">IDM Clone v)[0-9]+\.[0-9]+\.[0-9]+', "`${1}$Version")
        $locUpdated = [regex]::Replace($locUpdated, '(x:Key="Loc_Msg_About">IDM Clone v)[0-9]+\.[0-9]+\.[0-9]+', "`${1}$Version")
        [System.IO.File]::WriteAllText($locPath, $locUpdated, (New-Object System.Text.UTF8Encoding($false)))
    }
}

# Locate .NET 8 SDK
$LocalDotnetDir = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet"
$LocalDotnetExe = Join-Path $LocalDotnetDir "dotnet.exe"
if (Test-Path $LocalDotnetExe) {
    $DotnetExe = $LocalDotnetExe
    $env:DOTNET_ROOT = $LocalDotnetDir
} else {
    $DotnetExe = (Get-Command dotnet -ErrorAction Stop).Source
}

# Stop running IdmClone processes so binaries are unlocked
Get-Process -Name "IdmClone*" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

if (-not $SkipTests) {
    Write-Host "[1/5] Running test suite..." -ForegroundColor Yellow
    & $DotnetExe test $SlnPath -c Release --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "Tests failed with exit code $LASTEXITCODE" }
} else {
    Write-Host "[1/5] Skipping tests (-SkipTests specified)." -ForegroundColor DarkYellow
}

Write-Host "[2/5] Cleaning old dist artifacts (preserving previous portable EXE for binary delta patch)..." -ForegroundColor Yellow
$PrevPortableTempDir = Join-Path $env:TEMP "idmclone_prev_portable"
$PrevPortablePath = $null
$PrevPortableVersion = $null
if (Test-Path $DistDir) {
    $prevExe = Get-ChildItem -Path $DistDir -Filter "IdmClone-v*-win-x64-portable.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($prevExe -and $prevExe.Name -match '^IdmClone-v([0-9]+\.[0-9]+\.[0-9]+)-win-x64-portable\.exe$') {
        $foundVer = $Matches[1]
        if ($foundVer -ne $Version) {
            if (Test-Path $PrevPortableTempDir) { Remove-Item $PrevPortableTempDir -Recurse -Force }
            New-Item -ItemType Directory -Force -Path $PrevPortableTempDir | Out-Null
            $PrevPortablePath = Join-Path $PrevPortableTempDir $prevExe.Name
            Copy-Item -Path $prevExe.FullName -Destination $PrevPortablePath -Force
            $PrevPortableVersion = $foundVer
            Write-Host "  Saved previous portable base: v$PrevPortableVersion" -ForegroundColor DarkCyan
        }
    }
    Get-ChildItem -Path $DistDir -Force | Remove-Item -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

# Bundle extension/ into EmbeddedResource extension.zip for single-file portable
$ExtSrc = Join-Path $RepoRoot "extension"
if (Test-Path $EmbeddedExtZip) {
    Remove-Item $EmbeddedExtZip -Force
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($ExtSrc, $EmbeddedExtZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host "[3/5] Publishing single-file Portable EXE..." -ForegroundColor Yellow
New-Item -ItemType Directory -Force -Path $SingleFileStagingDir | Out-Null
& $DotnetExe publish $AppCsproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $SingleFileStagingDir
if ($LASTEXITCODE -ne 0) { throw "Single-file portable publish failed" }

$PortableExePath = Join-Path $DistDir "IdmClone-v$Version-win-x64-portable.exe"
Move-Item -Path (Join-Path $SingleFileStagingDir "IdmClone.App.exe") -Destination $PortableExePath -Force
Remove-Item -Path $SingleFileStagingDir -Recurse -Force

Write-Host "[4/5] Publishing Setup staging & compiling Windows Setup EXE..." -ForegroundColor Yellow
New-Item -ItemType Directory -Force -Path $SetupStagingDir | Out-Null

& $DotnetExe publish $NativeHostCsproj -c Release -r win-x64 --self-contained true -o $SetupStagingDir
if ($LASTEXITCODE -ne 0) { throw "NativeHost publish failed" }

& $DotnetExe publish $AppCsproj -c Release -r win-x64 --self-contained true -o $SetupStagingDir
if ($LASTEXITCODE -ne 0) { throw "IdmClone.App publish failed" }

Copy-Item -Path $ExtSrc -Destination (Join-Path $SetupStagingDir "extension") -Recurse -Force
Copy-Item -Path (Join-Path $RepoRoot "README.md") -Destination (Join-Path $SetupStagingDir "README.md") -Force
Get-ChildItem -Path $SetupStagingDir -Filter "*.pdb" -Recurse | Remove-Item -Force

$IsccCandidates = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
)
$IsccExe = $IsccCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $IsccExe) {
    throw "ISCC.exe (Inno Setup 6) not found. Install with: winget install JRSoftware.InnoSetup --scope user"
}

$SetupPath = Join-Path $DistDir "IdmClone-v$Version-win-x64-setup.exe"
& $IsccExe "/DMyAppVersion=$Version" "/DSourceDir=$SetupStagingDir" "/DOutputDir=$DistDir" $IssPath
if ($LASTEXITCODE -ne 0) { throw "Inno Setup build failed with exit code $LASTEXITCODE" }

# Build lightweight Setup Patch ZIP (app binaries + extension only, ~1-2 MB)
$SetupPatchZipPath = Join-Path $DistDir "IdmClone-v$Version-win-x64-setup-patch.zip"
$PatchStagingDir = Join-Path $DistDir "patch-staging"
New-Item -ItemType Directory -Force -Path $PatchStagingDir | Out-Null
$AppPatchPatterns = @(
    "IdmClone.App.exe", "IdmClone.App.dll", "IdmClone.App.deps.json", "IdmClone.App.runtimeconfig.json",
    "IdmClone.Core.dll",
    "IdmClone.NativeHost.exe", "IdmClone.NativeHost.dll", "IdmClone.NativeHost.deps.json", "IdmClone.NativeHost.runtimeconfig.json",
    "README.md"
)
foreach ($pat in $AppPatchPatterns) {
    $srcFile = Join-Path $SetupStagingDir $pat
    if (Test-Path $srcFile) {
        Copy-Item -Path $srcFile -Destination (Join-Path $PatchStagingDir $pat) -Force
    }
}
Copy-Item -Path (Join-Path $SetupStagingDir "extension") -Destination (Join-Path $PatchStagingDir "extension") -Recurse -Force
[System.IO.Compression.ZipFile]::CreateFromDirectory($PatchStagingDir, $SetupPatchZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item -Path $PatchStagingDir -Recurse -Force

# Build lightweight Portable Binary Delta Patch (if a previous portable EXE version existed)
$PortablePatchPath = $null
if ($PrevPortablePath -and (Test-Path $PrevPortablePath) -and $PrevPortableVersion) {
    $PortablePatchPath = Join-Path $DistDir "IdmClone-v$PrevPortableVersion-to-v$Version-win-x64-portable.binpatch"
    $NativeHostExe = Join-Path $SetupStagingDir "IdmClone.NativeHost.exe"
    Write-Host "  Generating portable binary delta patch (v$PrevPortableVersion -> v$Version)..." -ForegroundColor Yellow
    & $NativeHostExe --make-binpatch $PrevPortablePath $PortableExePath $PortablePatchPath
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Binary delta patch generation failed; continuing without portable delta patch."
        $PortablePatchPath = $null
    }
    Remove-Item -Path $PrevPortableTempDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "[5/5] Cleaning temporary staging directories..." -ForegroundColor Yellow
Remove-Item -Path $SetupStagingDir -Recurse -Force
if (Test-Path $EmbeddedExtZip) {
    Remove-Item $EmbeddedExtZip -Force
}

# Auto-refresh HKCU Run\IdmClone if it points to a versioned portable EXE in this dist folder
try {
    $runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
    $runVal = (Get-ItemProperty -Path $runKeyPath -Name "IdmClone" -ErrorAction SilentlyContinue).IdmClone
    if (-not [string]::IsNullOrWhiteSpace($runVal)) {
        $distEscaped = [regex]::Escape($DistDir.TrimEnd('\', '/'))
        if ($runVal -match "^`"?$distEscaped\\IdmClone-v[0-9]+\.[0-9]+\.[0-9]+-win-x64-portable\.exe`"?") {
            Set-ItemProperty -Path $runKeyPath -Name "IdmClone" -Value "`"$PortableExePath`" --minimized"
            Write-Host "  Updated Windows startup entry -> $PortableExePath --minimized" -ForegroundColor DarkCyan
        }
    }
} catch {
    Write-Warning "Could not refresh HKCU Run\IdmClone entry: $($_.Exception.Message)"
}

Write-Host ""
Write-Host "=== Release Build Complete (Latest Only) ===" -ForegroundColor Green
$allArtifacts = @($PortableExePath, $SetupPath, $SetupPatchZipPath)
if ($PortablePatchPath -and (Test-Path $PortablePatchPath)) {
    $allArtifacts += $PortablePatchPath
}
foreach ($artifact in $allArtifacts) {
    $fi = Get-Item $artifact
    $mb = [Math]::Round($fi.Length / 1MB, 2)
    $hash = (Get-FileHash $artifact -Algorithm SHA256).Hash
    Write-Host ("  File  : " + $fi.FullName)
    Write-Host ("  Size  : " + $mb + " MB")
    Write-Host ("  SHA256: " + $hash)
}
