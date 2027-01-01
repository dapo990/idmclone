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
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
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
        return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "2.0.5";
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

    /// <summary>
    /// Normalizes inputs like "owner/repo", "https://github.com/owner/repo", or "https://github.com/owner/repo/releases"
    /// into "owner/repo". Returns null if invalid.
    /// </summary>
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

        // Strip build metadata (+...) and pre-release (-...)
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
                // Check same line first
                var sameLine = Sha256Regex.Match(lines[i]);
                if (sameLine.Success)
                    return sameLine.Value.ToUpperInvariant();

                // Check up to 3 following lines (matches build-release.ps1 output format: File / Size / SHA256)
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

    public static UpdateAssetInfo? SelectBestAsset(IReadOnlyList<UpdateAssetInfo> assets, bool preferSetup)
    {
        if (assets.Count == 0)
            return null;

        // Filter to .NET Windows x64 executables, ignoring Rust edition assets if both are published together.
        var dotnetExes = assets
            .Where(a =>
                a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                !a.Name.Contains("rust", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (dotnetExes.Count == 0)
            return null;

        if (preferSetup)
        {
            return dotnetExes.FirstOrDefault(a => a.IsSetupInstaller)
                ?? dotnetExes.FirstOrDefault(a => a.IsPortableExe)
                ?? dotnetExes[0];
        }

        return dotnetExes.FirstOrDefault(a => a.IsPortableExe)
            ?? dotnetExes.FirstOrDefault(a => a.IsSetupInstaller)
            ?? dotnetExes[0];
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

                    bool isSetup = assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                                   assetName.Contains("setup", StringComparison.OrdinalIgnoreCase);
                    bool isPortable = assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                                      assetName.Contains("portable", StringComparison.OrdinalIgnoreCase);

                    assets.Add(new UpdateAssetInfo
                    {
                        Name = assetName,
                        DownloadUrl = downloadUrl,
                        SizeBytes = size,
                        IsSetupInstaller = isSetup,
                        IsPortableExe = isPortable,
                        ExpectedSha256 = ExtractSha256FromNotes(body, assetName)
                    });
                }
            }

            string cleanVersion = tagName.TrimStart('v', 'V');
            bool useSetup = preferSetup ?? IsInstalledDistribution();
            var preferred = SelectBestAsset(assets, useSetup);

            var release = new UpdateReleaseInfo
            {
                TagName = tagName,
                Version = cleanVersion,
                ReleaseName = releaseName,
                ReleaseNotes = body,
                HtmlUrl = htmlUrl,
                PublishedAt = publishedAt,
                PreferredAsset = preferred,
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
        bool isSetupInstaller,
        string? currentExecutablePath = null)
    {
        if (!File.Exists(downloadedFilePath))
            throw new FileNotFoundException("Downloaded update file not found.", downloadedFilePath);

        if (isSetupInstaller)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = downloadedFilePath,
                UseShellExecute = true
            });
            return;
        }

        string targetExe = currentExecutablePath ?? Environment.ProcessPath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(targetExe) ||
            !File.Exists(targetExe) ||
            Path.GetFileName(targetExe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            // Running via `dotnet run` or unknown path: open the downloaded portable exe directly
            Process.Start(new ProcessStartInfo
            {
                FileName = downloadedFilePath,
                UseShellExecute = true
            });
            return;
        }

        int pid = Environment.ProcessId;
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
            copy /Y "{downloadedFilePath}" "{targetExe}" >NUL
            if errorlevel 1 (
                timeout /t 2 /nobreak >NUL
                copy /Y "{downloadedFilePath}" "{targetExe}" >NUL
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

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, cancellationToken);
        return Convert.ToHexString(hash);
    }

    private static string SanitizeUserAgentVersion(string version)
    {
        string cleaned = new string(version.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "2.0.5" : cleaned;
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
