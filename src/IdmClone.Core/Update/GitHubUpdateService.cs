using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IdmClone.Core.Update;

public sealed class GitHubUpdateService : IDisposable
{
    public const string DefaultGitHubRepo = "dapo990/idmclone";

    private static readonly Regex RepoSlugRegex = new(
        @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$",
        RegexOptions.Compiled);

    private static readonly Regex Sha256Regex = new(
        @"\b[a-fA-F0-9]{64}\b",
        RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _apiBaseUrl;

    public GitHubUpdateService(HttpClient? httpClient = null, string apiBaseUrl = "https://api.github.com")
    {
        _ownsHttpClient = httpClient == null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _apiBaseUrl = apiBaseUrl.TrimEnd('/');
    }

    public static string GetCurrentAppVersion(Assembly? assembly = null)
    {
        var asm = assembly ?? Assembly.GetEntryAssembly() ?? typeof(GitHubUpdateService).Assembly;
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            int plusIdx = infoVer.IndexOf('+');
            string cleaned = plusIdx >= 0 ? infoVer[..plusIdx] : infoVer;
            if (!string.IsNullOrWhiteSpace(cleaned))
                return cleaned.Trim();
        }

        var v = asm.GetName().Version;
        return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "2.0.9";
    }

    /// <summary>
    /// Detects whether the current process is an installed copy (Inno Setup) vs. a single-file portable executable.
    /// </summary>
    public static bool IsInstalledDistribution(string? baseDirectory = null, string? processPath = null)
    {
        string dir = baseDirectory ?? AppContext.BaseDirectory;
        string exe = processPath ?? Environment.ProcessPath ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(exe))
        {
            string fileName = Path.GetFileName(exe);
            if (fileName.Contains("portable", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            if (File.Exists(Path.Combine(dir, "unins000.exe")) ||
                File.Exists(Path.Combine(dir, "IdmClone.NativeHost.exe")))
            {
                return true;
            }
        }

        return false;
    }

    public static string? NormalizeRepoSlug(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        string trimmed = input.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
                return null;

            if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
                !uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
                return null;

            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                return null;

            trimmed = $"{parts[0]}/{parts[1]}";
        }
        else if (trimmed.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase))
        {
            var parts = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
                return null;

            trimmed = $"{parts[1]}/{parts[2]}";
        }

        if (trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];

        trimmed = trimmed.Trim('/');
        return RepoSlugRegex.IsMatch(trimmed) ? trimmed : null;
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            s = s[1..];

        int cut = s.IndexOfAny(['-', '+']);
        if (cut >= 0)
            s = s[..cut];

        if (!Version.TryParse(s, out var parsed) || parsed == null)
            return false;

        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build),
            Math.Max(0, parsed.Revision));
        return true;
    }

    public static bool IsNewerVersion(string currentVersion, string latestVersion)
    {
        if (!TryParseVersion(currentVersion, out var cur))
            return false;
        if (!TryParseVersion(latestVersion, out var lat))
            return false;

        return lat > cur;
    }

    public static string? ExtractSha256FromNotes(string? releaseNotes, string assetName)
    {
        if (string.IsNullOrWhiteSpace(releaseNotes) || string.IsNullOrWhiteSpace(assetName))
            return null;

        var lines = releaseNotes.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(assetName, StringComparison.OrdinalIgnoreCase))
            {
                var sameLine = Sha256Regex.Match(lines[i]);
                if (sameLine.Success)
                    return sameLine.Value.ToUpperInvariant();

                for (int j = i + 1; j <= Math.Min(i + 3, lines.Length - 1); j++)
                {
                    var nextLine = Sha256Regex.Match(lines[j]);
                    if (nextLine.Success)
                        return nextLine.Value.ToUpperInvariant();
                }
            }
        }

        return null;
    }

    public static UpdateAssetKind ClassifyAsset(string assetName)
    {
        if (string.IsNullOrWhiteSpace(assetName) ||
            assetName.Contains("rust", StringComparison.OrdinalIgnoreCase))
        {
            return UpdateAssetKind.Unknown;
        }

        if (assetName.EndsWith("-setup-patch.zip", StringComparison.OrdinalIgnoreCase) ||
            (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
             assetName.Contains("patch", StringComparison.OrdinalIgnoreCase)))
        {
            return UpdateAssetKind.SetupPatchZip;
        }

        if (assetName.EndsWith(".binpatch", StringComparison.OrdinalIgnoreCase) &&
            assetName.Contains("portable", StringComparison.OrdinalIgnoreCase))
        {
            return UpdateAssetKind.PortableDeltaPatch;
        }

        if (assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            if (assetName.Contains("setup", StringComparison.OrdinalIgnoreCase))
                return UpdateAssetKind.SetupInstallerExe;
            if (assetName.Contains("portable", StringComparison.OrdinalIgnoreCase))
                return UpdateAssetKind.PortableFullExe;
        }

        return UpdateAssetKind.Unknown;
    }

    public static UpdateAssetInfo? SelectBestAsset(
        IReadOnlyList<UpdateAssetInfo> assets,
        bool preferSetup,
        string? currentVersion = null)
    {
        if (assets.Count == 0)
            return null;

        var valid = assets
            .Where(a => a.Kind != UpdateAssetKind.Unknown &&
                        !a.Name.Contains("rust", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (valid.Count == 0)
            return null;

        if (preferSetup)
        {
            // Prefer lightweight Setup Patch ZIP (~1-2 MB) over full Setup EXE (~50 MB)
            return valid.FirstOrDefault(a => a.Kind == UpdateAssetKind.SetupPatchZip)
                ?? valid.FirstOrDefault(a => a.Kind == UpdateAssetKind.SetupInstallerExe)
                ?? valid.FirstOrDefault(a => a.Kind == UpdateAssetKind.PortableFullExe);
        }

        // Portable: prefer matching binary delta patch (e.g. IdmClone-v2.0.8-to-v2.0.9-win-x64-portable.binpatch)
        if (!string.IsNullOrWhiteSpace(currentVersion))
        {
            string cleanCurrent = currentVersion.Trim().TrimStart('v', 'V');
            string expectedFromMarker = $"v{cleanCurrent}-to-";
            var matchingDelta = valid.FirstOrDefault(a =>
                a.Kind == UpdateAssetKind.PortableDeltaPatch &&
                a.Name.Contains(expectedFromMarker, StringComparison.OrdinalIgnoreCase));
            if (matchingDelta != null)
                return matchingDelta;
        }

        return valid.FirstOrDefault(a => a.Kind == UpdateAssetKind.PortableFullExe)
            ?? valid.FirstOrDefault(a => a.Kind == UpdateAssetKind.SetupInstallerExe);
    }

    public static UpdateAssetInfo? SelectFallbackFullAsset(
        IReadOnlyList<UpdateAssetInfo> assets,
        bool preferSetup)
    {
        var valid = assets
            .Where(a => a.Kind is UpdateAssetKind.SetupInstallerExe or UpdateAssetKind.PortableFullExe &&
                        !a.Name.Contains("rust", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (valid.Count == 0)
            return null;

        return preferSetup
            ? valid.FirstOrDefault(a => a.Kind == UpdateAssetKind.SetupInstallerExe) ?? valid[0]
            : valid.FirstOrDefault(a => a.Kind == UpdateAssetKind.PortableFullExe) ?? valid[0];
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        string? repoInput,
        string currentVersion,
        bool? preferSetup = null,
        CancellationToken cancellationToken = default)
    {
        string? slug = NormalizeRepoSlug(repoInput);
        if (slug == null)
        {
            return new UpdateCheckResult
            {
                Status = UpdateCheckStatus.NotConfigured,
                CurrentVersion = currentVersion,
                ErrorMessage = "GitHub repository is not configured (expected owner/repo)."
            };
        }

        try
        {
            string url = $"{_apiBaseUrl}/repos/{slug}/releases/latest";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("IdmClone", SanitizeUserAgentVersion(currentVersion)));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                string err = resp.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? $"No published GitHub release found for '{slug}' (HTTP 404)."
                    : $"GitHub API returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).";

                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.Error,
                    CurrentVersion = currentVersion,
                    ErrorMessage = err
                };
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = doc.RootElement;

            string tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
            string releaseName = root.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString())
                ? nameEl.GetString()!
                : tagName;
            string body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "" : "";
            string htmlUrl = root.TryGetProperty("html_url", out var htmlEl) && !string.IsNullOrWhiteSpace(htmlEl.GetString())
                ? htmlEl.GetString()!
                : $"https://github.com/{slug}/releases/latest";

            DateTimeOffset? publishedAt = null;
            if (root.TryGetProperty("published_at", out var pubEl) &&
                DateTimeOffset.TryParse(pubEl.GetString(), out var parsedPub))
            {
                publishedAt = parsedPub;
            }

            var assets = new List<UpdateAssetInfo>();
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assetsEl.EnumerateArray())
                {
                    string assetName = a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    string downloadUrl = a.TryGetProperty("browser_download_url", out var du) ? du.GetString() ?? "" : "";
                    long size = a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long s) ? s : 0;

                    if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(downloadUrl))
                        continue;

                    var kind = ClassifyAsset(assetName);
                    assets.Add(new UpdateAssetInfo
                    {
                        Name = assetName,
                        DownloadUrl = downloadUrl,
                        SizeBytes = size,
                        Kind = kind,
                        ExpectedSha256 = ExtractSha256FromNotes(body, assetName)
                    });
                }
            }

            string cleanVersion = tagName.TrimStart('v', 'V');
            bool useSetup = preferSetup ?? IsInstalledDistribution();
            var preferred = SelectBestAsset(assets, useSetup, currentVersion);
            var fallback = SelectFallbackFullAsset(assets, useSetup);

            var release = new UpdateReleaseInfo
            {
                TagName = tagName,
                Version = cleanVersion,
                ReleaseName = releaseName,
                ReleaseNotes = body,
                HtmlUrl = htmlUrl,
                PublishedAt = publishedAt,
                PreferredAsset = preferred,
                FallbackFullAsset = fallback,
                AllAssets = assets
            };

            bool isNewer = IsNewerVersion(currentVersion, tagName);
            return new UpdateCheckResult
            {
                Status = isNewer ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate,
                CurrentVersion = currentVersion,
                LatestRelease = release
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult
            {
                Status = UpdateCheckStatus.Error,
                CurrentVersion = currentVersion,
                ErrorMessage = ex.Message
            };
        }
    }

    public async Task<string> DownloadAssetAsync(
        UpdateAssetInfo asset,
        string destinationDirectory,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        string safeFileName = Path.GetFileName(asset.Name);
        string finalPath = Path.Combine(destinationDirectory, safeFileName);
        string partPath = finalPath + ".part";

        using var req = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("IdmClone", SanitizeUserAgentVersion(GetCurrentAppVersion())));

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        resp.EnsureSuccessStatusCode();

        long totalBytes = resp.Content.Headers.ContentLength ?? asset.SizeBytes;
        long received = 0;

        try
        {
            await using (var remote = await resp.Content.ReadAsStreamAsync(cancellationToken))
            await using (var local = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await remote.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    received += read;
                    progress?.Report(new UpdateDownloadProgress(received, totalBytes));
                }
            }

            if (!string.IsNullOrWhiteSpace(asset.ExpectedSha256))
            {
                string actualHash = await ComputeSha256Async(partPath, cancellationToken);
                if (!actualHash.Equals(asset.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(partPath);
                    throw new InvalidDataException(
                        $"SHA-256 mismatch for {safeFileName}. Expected {asset.ExpectedSha256}, got {actualHash}.");
                }
            }

            if (File.Exists(finalPath))
                File.Delete(finalPath);
            File.Move(partPath, finalPath);

            progress?.Report(new UpdateDownloadProgress(received, totalBytes > 0 ? totalBytes : received));
            return finalPath;
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    public static void LaunchDownloadedUpdate(
        string downloadedFilePath,
        UpdateAssetKind assetKind,
        string? currentExecutablePath = null,
        string? installDirectory = null)
    {
        if (!File.Exists(downloadedFilePath))
            throw new FileNotFoundException("Downloaded update file not found.", downloadedFilePath);

        if (assetKind == UpdateAssetKind.SetupInstallerExe)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = downloadedFilePath,
                UseShellExecute = true
            });
            return;
        }

        int pid = Environment.ProcessId;
        string targetExe = currentExecutablePath ?? Environment.ProcessPath ?? string.Empty;

        if (assetKind == UpdateAssetKind.SetupPatchZip)
        {
            string appDir = (installDirectory ?? AppContext.BaseDirectory).TrimEnd('\\', '/');
            string relaunchExe = !string.IsNullOrWhiteSpace(targetExe) && File.Exists(targetExe)
                ? targetExe
                : Path.Combine(appDir, "IdmClone.App.exe");

            string psPath = Path.Combine(Path.GetTempPath(), $"idmclone_setup_patch_{Guid.NewGuid():N}.ps1");
            string psScript = $$"""
                $ErrorActionPreference = 'Stop'
                $pidToWait = {{pid}}
                for ($i = 0; $i -lt 60; $i++) {
                    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }
                    Start-Sleep -Milliseconds 500
                }
                Start-Sleep -Milliseconds 400
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                $zip = [System.IO.Compression.ZipFile]::OpenRead("{{EscapePs(downloadedFilePath)}}")
                try {
                    foreach ($entry in $zip.Entries) {
                        $dest = Join-Path "{{EscapePs(appDir)}}" $entry.FullName
                        if ([string]::IsNullOrEmpty($entry.Name)) {
                            New-Item -ItemType Directory -Force -Path $dest | Out-Null
                        } else {
                            $parent = Split-Path -Parent $dest
                            if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
                            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dest, $true)
                        }
                    }
                } finally {
                    $zip.Dispose()
                }
                Start-Process "{{EscapePs(relaunchExe)}}"
                Remove-Item -LiteralPath "{{EscapePs(psPath)}}" -Force -ErrorAction SilentlyContinue
                """;

            File.WriteAllText(psPath, psScript, new UTF8Encoding(false));
            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{psPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            return;
        }

        string exeToSwap = downloadedFilePath;
        if (assetKind == UpdateAssetKind.PortableDeltaPatch)
        {
            if (string.IsNullOrWhiteSpace(targetExe) ||
                !File.Exists(targetExe) ||
                Path.GetFileName(targetExe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Cannot apply binary delta patch when running outside a packaged portable executable.");
            }

            string reconstructedExe = Path.Combine(
                Path.GetDirectoryName(downloadedFilePath) ?? GetDefaultUpdatesDirectory(),
                Path.GetFileNameWithoutExtension(downloadedFilePath) + ".reconstructed.exe");

            BinaryDeltaPatcher.ApplyPatch(targetExe, downloadedFilePath, reconstructedExe);
            exeToSwap = reconstructedExe;
        }

        if (string.IsNullOrWhiteSpace(targetExe) ||
            !File.Exists(targetExe) ||
            Path.GetFileName(targetExe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exeToSwap,
                UseShellExecute = true
            });
            return;
        }

        string scriptPath = Path.Combine(Path.GetTempPath(), $"idmclone_update_{Guid.NewGuid():N}.cmd");
        string script = $"""
            @echo off
            setlocal
            :waitloop
            tasklist /FI "PID eq {pid}" 2>NUL | find /I "{pid}" >NUL
            if "%ERRORLEVEL%"=="0" (
                timeout /t 1 /nobreak >NUL
                goto waitloop
            )
            copy /Y "{exeToSwap}" "{targetExe}" >NUL
            if errorlevel 1 (
                timeout /t 2 /nobreak >NUL
                copy /Y "{exeToSwap}" "{targetExe}" >NUL
            )
            start "" "{targetExe}"
            del "%~f0" >NUL 2>&1
            """;

        File.WriteAllText(scriptPath, script, Encoding.ASCII);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"\"{scriptPath}\"\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }

    public static string GetDefaultUpdatesDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IdmClone",
            "updates");

    private static string EscapePs(string s) => s.Replace("`", "``").Replace("\"", "`\"");

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, cancellationToken);
        return Convert.ToHexString(hash);
    }

    private static string SanitizeUserAgentVersion(string version)
    {
        string cleaned = new string(version.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "2.0.9" : cleaned;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _http.Dispose();
    }
}
