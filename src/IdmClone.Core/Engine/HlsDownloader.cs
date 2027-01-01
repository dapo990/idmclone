using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using IdmClone.Core.Models;

namespace IdmClone.Core.Engine;

public sealed class HlsDownloader
{
    private readonly HttpClient _httpClient;
    private readonly string _tempRootDirectory;

    public HlsDownloader(HttpClient? httpClient = null, string? tempRootDirectory = null)
    {
        _httpClient = httpClient ?? HttpMetadataProber.CreateDefaultHttpClient();
        _tempRootDirectory = tempRootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IdmClone",
            "Temp");
    }

    public async Task DownloadAsync(
        DownloadItem item,
        string ffmpegPath,
        SpeedThrottler? globalThrottler,
        SpeedThrottler? itemThrottler,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(item.SaveDirectory);
        string tempDir = Path.Combine(_tempRootDirectory, item.Id);
        Directory.CreateDirectory(tempDir);

        item.LastTryAt = DateTimeOffset.UtcNow;
        item.Status = DownloadStatus.Connecting;
        item.LastError = null;
        onProgress?.Invoke(item);

        string playlistUrl = string.IsNullOrWhiteSpace(item.FinalUrl) ? item.Url : item.FinalUrl;
        string playlistText = await FetchStringAsync(playlistUrl, item.Headers, ct).ConfigureAwait(false);

        // If master playlist, pick highest-bandwidth variant
        if (playlistText.Contains("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase))
        {
            var variantUrl = PickHighestBandwidthVariant(playlistUrl, playlistText);
            if (variantUrl != null)
            {
                playlistUrl = variantUrl;
                playlistText = await FetchStringAsync(playlistUrl, item.Headers, ct).ConfigureAwait(false);
            }
        }

        var segmentUrls = ParseMediaSegments(playlistUrl, playlistText);
        if (segmentUrls.Count == 0)
            throw new InvalidOperationException("No media segments found in HLS playlist.");

        lock (item.Segments)
        {
            item.Segments.Clear();
            for (int i = 0; i < segmentUrls.Count; i++)
            {
                item.Segments.Add(new DownloadSegment
                {
                    Index = i,
                    StartByte = i,
                    EndByte = i,
                    TempFilePath = Path.Combine(tempDir, $"hls_{i:D5}.ts"),
                    Status = SegmentStatus.Pending
                });
            }
        }

        item.TotalBytes = null;
        item.Status = DownloadStatus.Downloading;
        onProgress?.Invoke(item);

        int maxConns = Math.Clamp(item.MaxConnections, 1, 8);
        using var sem = new SemaphoreSlim(maxConns, maxConns);
        long totalBytesDownloaded = 0;
        var sw = Stopwatch.StartNew();

        List<DownloadSegment> segmentsSnapshot;
        lock (item.Segments)
        {
            segmentsSnapshot = item.Segments.ToList();
        }

        var tasks = segmentsSnapshot.Select(async seg =>
        {
            await sem.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                const int maxRetries = 3;
                for (int attempt = 0; attempt <= maxRetries; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    long bytesThisAttempt = 0;
                    try
                    {
                        seg.Status = SegmentStatus.Receiving;
                        using var req = HttpMetadataProber.BuildRequest(HttpMethod.Get, new Uri(segmentUrls[seg.Index]), item.Headers);
                        if (attempt > 0)
                            req.Headers.ConnectionClose = true;

                        using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                        resp.EnsureSuccessStatusCode();

                        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        await using var fs = new FileStream(seg.TempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 65_536, FileOptions.Asynchronous);

                        var buffer = new byte[65_536];
                        seg.DownloadedBytes = 0;
                        while (true)
                        {
                            int read;
                            using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                            {
                                readCts.CancelAfter(TimeSpan.FromSeconds(15));
                                try
                                {
                                    read = await stream.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                                }
                                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                                {
                                    throw new TimeoutException($"HLS segment {seg.Index} stalled (no data for 15s).");
                                }
                            }

                            if (read == 0)
                                break;

                            if (itemThrottler != null)
                                await itemThrottler.ThrottleAsync(read, ct).ConfigureAwait(false);
                            if (globalThrottler != null)
                                await globalThrottler.ThrottleAsync(read, ct).ConfigureAwait(false);

                            await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                            seg.DownloadedBytes += read;
                            bytesThisAttempt += read;
                            long total = Interlocked.Add(ref totalBytesDownloaded, read);
                            item.DownloadedBytes = total;
                            item.CurrentSpeedBytesPerSec = total / Math.Max(0.2, sw.Elapsed.TotalSeconds);
                        }

                        seg.Status = SegmentStatus.Completed;
                        seg.LastError = null;
                        onProgress?.Invoke(item);
                        break;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        seg.Status = SegmentStatus.Paused;
                        throw;
                    }
                    catch (Exception ex)
                    {
                        if (bytesThisAttempt > 0)
                        {
                            Interlocked.Add(ref totalBytesDownloaded, -bytesThisAttempt);
                            item.DownloadedBytes = Math.Max(0, Interlocked.Read(ref totalBytesDownloaded));
                        }
                        seg.RetryCount = attempt + 1;
                        seg.LastError = ex.Message;

                        if (attempt >= maxRetries)
                        {
                            seg.Status = SegmentStatus.Error;
                            throw;
                        }

                        await Task.Delay(500 * (attempt + 1), ct).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                sem.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);

        item.Status = DownloadStatus.Merging;
        item.CurrentSpeedBytesPerSec = 0;
        onProgress?.Invoke(item);

        string targetPath = MultiSegmentDownloader.EnsureUniqueFilePath(item.FullPath);
        item.FileName = Path.GetFileName(targetPath);

        string concatListPath = Path.Combine(tempDir, "concat.txt");
        var concatLines = item.Segments.Select(s => $"file '{s.TempFilePath.Replace("'", "'\\''")}'");
        await File.WriteAllLinesAsync(concatListPath, concatLines, ct).ConfigureAwait(false);

        bool muxed = await TryMuxWithFfmpegAsync(ffmpegPath, concatListPath, targetPath, ct).ConfigureAwait(false);
        if (!muxed)
        {
            // Fallback: binary concatenation as .ts
            if (targetPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            {
                targetPath = MultiSegmentDownloader.EnsureUniqueFilePath(Path.ChangeExtension(targetPath, ".ts"));
                item.FileName = Path.GetFileName(targetPath);
            }

            await using var outFs = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
            foreach (var seg in item.Segments)
            {
                await using var inFs = new FileStream(seg.TempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                await inFs.CopyToAsync(outFs, ct).ConfigureAwait(false);
            }
        }

        var len = new FileInfo(targetPath).Length;
        item.TotalBytes = len;
        item.DownloadedBytes = len;
        item.Status = DownloadStatus.Completed;
        item.CompletedAt = DateTimeOffset.UtcNow;
        onProgress?.Invoke(item);

        try { Directory.Delete(tempDir, recursive: true); } catch { }
    }

    private async Task<string> FetchStringAsync(string url, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        using var req = HttpMetadataProber.BuildRequest(HttpMethod.Get, new Uri(url), headers);
        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static string? PickHighestBandwidthVariant(string masterUrl, string playlistText)
    {
        var baseUri = new Uri(masterUrl);
        var lines = playlistText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        long bestBandwidth = -1;
        string? bestUrl = null;

        for (int i = 0; i < lines.Length - 1; i++)
        {
            string line = lines[i].Trim();
            if (!line.StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase))
                continue;

            var match = Regex.Match(line, @"BANDWIDTH=(\d+)", RegexOptions.IgnoreCase);
            long bw = match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0;

            string nextLine = lines[i + 1].Trim();
            if (!nextLine.StartsWith("#") && bw >= bestBandwidth)
            {
                bestBandwidth = bw;
                bestUrl = new Uri(baseUri, nextLine).ToString();
            }
        }

        return bestUrl;
    }

    private static List<string> ParseMediaSegments(string playlistUrl, string playlistText)
    {
        var baseUri = new Uri(playlistUrl);
        var urls = new List<string>();
        var lines = playlistText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
                continue;

            urls.Add(new Uri(baseUri, line).ToString());
        }

        return urls;
    }

    private static async Task<bool> TryMuxWithFfmpegAsync(string ffmpegPath, string concatListPath, string outputPath, CancellationToken ct)
    {
        try
        {
            string resolvedFfmpeg = FfmpegManager.ResolveFfmpegPath(ffmpegPath) ?? (string.IsNullOrWhiteSpace(ffmpegPath) ? "ffmpeg" : ffmpegPath);
            var psi = new ProcessStartInfo
            {
                FileName = resolvedFfmpeg,
                Arguments = $"-y -f concat -safe 0 -i \"{concatListPath}\" -c copy \"{outputPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return false;

            // Drain stdout & stderr concurrently to prevent pipe buffer deadlock on verbose ffmpeg output.
            var stdoutDrain = proc.StandardOutput.ReadToEndAsync(ct);
            var stderrDrain = proc.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(proc.WaitForExitAsync(ct), stdoutDrain, stderrDrain).ConfigureAwait(false);
            return proc.ExitCode == 0 && File.Exists(outputPath);
        }
        catch
        {
            return false;
        }
    }
}
