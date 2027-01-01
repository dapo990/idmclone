using System.IO.Compression;

namespace IdmClone.Core.Engine;

public static class FfmpegManager
{
    public const string EssentialsZipUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    public static string GetManagedFfmpegPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "IdmClone",
        "tools",
        "ffmpeg.exe");

    public static string? ResolveFfmpegPath(string? configuredPath = null, string? appBaseDir = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) &&
            !string.Equals(configuredPath, "ffmpeg", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(configuredPath, "ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(configuredPath))
                return Path.GetFullPath(configuredPath);
        }

        string baseDir = string.IsNullOrWhiteSpace(appBaseDir) ? AppContext.BaseDirectory : appBaseDir;
        var localCandidates = new[]
        {
            Path.Combine(baseDir, "ffmpeg.exe"),
            Path.Combine(baseDir, "tools", "ffmpeg.exe"),
            GetManagedFfmpegPath()
        };

        foreach (var c in localCandidates)
        {
            if (File.Exists(c))
                return Path.GetFullPath(c);
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir, "ffmpeg.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch
                {
                }
            }
        }

        return null;
    }

    public static async Task<string> InstallAutomaticallyAsync(
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        string targetExe = GetManagedFfmpegPath();
        Directory.CreateDirectory(Path.GetDirectoryName(targetExe)!);

        string tempZip = Path.Combine(Path.GetTempPath(), $"idmclone_ffmpeg_{Guid.NewGuid():N}.zip");
        try
        {
            statusProgress?.Report("Connecting to FFmpeg mirror...");
            using var http = HttpMetadataProber.CreateDefaultHttpClient();
            http.Timeout = TimeSpan.FromMinutes(10);

            using var resp = await http.GetAsync(EssentialsZipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long? total = resp.Content.Headers.ContentLength;
            await using (var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fs = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 65_536, FileOptions.Asynchronous))
            {
                var buffer = new byte[65_536];
                long readTotal = 0;
                int lastPct = -1;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    readTotal += read;

                    if (total is > 0)
                    {
                        int pct = (int)(readTotal * 100 / total.Value);
                        if (pct != lastPct && pct % 5 == 0)
                        {
                            lastPct = pct;
                            statusProgress?.Report($"Downloading FFmpeg... {pct}% ({readTotal / 1024 / 1024} MB)");
                        }
                    }
                }
            }

            statusProgress?.Report("Extracting ffmpeg.exe...");
            await Task.Run(() =>
            {
                using var archive = ZipFile.OpenRead(tempZip);
                var entry = archive.Entries.FirstOrDefault(e =>
                    e.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));

                if (entry == null)
                    throw new FileNotFoundException("ffmpeg.exe was not found inside the downloaded archive.");

                string tempOut = targetExe + ".tmp";
                entry.ExtractToFile(tempOut, overwrite: true);
                File.Move(tempOut, targetExe, overwrite: true);
            }, ct).ConfigureAwait(false);

            statusProgress?.Report($"Installed: {targetExe}");
            return targetExe;
        }
        finally
        {
            try
            {
                if (File.Exists(tempZip))
                    File.Delete(tempZip);
            }
            catch
            {
            }
        }
    }
}
