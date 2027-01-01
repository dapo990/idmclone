using System.Diagnostics;
using System.Net.Http.Headers;
using IdmClone.Core.Models;

namespace IdmClone.Core.Engine;

public sealed class MultiSegmentDownloader
{
    private const long MinMultiSegmentSize = 262_144; // 256 KB
    private const long MinSplitRemainingBytes = 524_288; // 512 KB
    private const int BufferSize = 65_536; // 64 KB
    private const int MaxRetriesPerSegment = 5;

    private readonly HttpClient _httpClient;
    private readonly string _tempRootDirectory;

    public MultiSegmentDownloader(HttpClient? httpClient = null, string? tempRootDirectory = null)
    {
        _httpClient = httpClient ?? HttpMetadataProber.CreateDefaultHttpClient();
        _tempRootDirectory = tempRootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IdmClone",
            "Temp");
    }

    public async Task DownloadAsync(
        DownloadItem item,
        SpeedThrottler? globalThrottler,
        SpeedThrottler? itemThrottler,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);

        Directory.CreateDirectory(item.SaveDirectory);
        string itemTempDir = Path.Combine(_tempRootDirectory, item.Id);
        Directory.CreateDirectory(itemTempDir);

        item.LastTryAt = DateTimeOffset.UtcNow;
        item.LastError = null;
        item.Status = DownloadStatus.Connecting;
        onProgress?.Invoke(item);

        // Probe fresh metadata if needed (e.g., unknown size or fresh download)
        if (string.IsNullOrWhiteSpace(item.FinalUrl) || (!item.TotalBytes.HasValue && item.Segments.Count == 0))
        {
            var prober = new HttpMetadataProber(_httpClient);
            var probe = await prober.ProbeAsync(item.Url, item.Headers, item.FileName, ct).ConfigureAwait(false);
            item.FinalUrl = probe.FinalUrl;
            item.TotalBytes ??= probe.TotalBytes;
            if (item.Segments.Count == 0)
            {
                item.SupportsRange = probe.SupportsRange;
            }
        }

        string effectiveUrl = string.IsNullOrWhiteSpace(item.FinalUrl) ? item.Url : item.FinalUrl;
        int maxConns = Math.Clamp(item.MaxConnections, 1, 16);
        var segmentLock = new object();
        int nextSegmentIndex;

        lock (segmentLock)
        {
            if (item.Segments.Count == 0)
            {
                if (item.SupportsRange && item.TotalBytes is >= MinMultiSegmentSize)
                {
                    long total = item.TotalBytes.Value;
                    int segCount = (int)Math.Min(maxConns, Math.Max(1, total / MinMultiSegmentSize));
                    long chunkSize = total / segCount;
                    long offset = 0;

                    for (int i = 0; i < segCount; i++)
                    {
                        long end = (i == segCount - 1) ? total - 1 : (offset + chunkSize - 1);
                        item.Segments.Add(new DownloadSegment
                        {
                            Index = i,
                            StartByte = offset,
                            EndByte = end,
                            DownloadedBytes = 0,
                            Status = SegmentStatus.Pending,
                            TempFilePath = Path.Combine(itemTempDir, $"part_{i}.tmp")
                        });
                        offset = end + 1;
                    }
                }
                else
                {
                    item.SupportsRange = false;
                    item.Segments.Add(new DownloadSegment
                    {
                        Index = 0,
                        StartByte = 0,
                        EndByte = item.TotalBytes.HasValue ? item.TotalBytes.Value - 1 : -1,
                        DownloadedBytes = 0,
                        Status = SegmentStatus.Pending,
                        TempFilePath = Path.Combine(itemTempDir, "part_0.tmp")
                    });
                }
            }
            else
            {
                // Prepare existing segments for resume
                foreach (var seg in item.Segments)
                {
                    if (string.IsNullOrWhiteSpace(seg.TempFilePath))
                    {
                        seg.TempFilePath = Path.Combine(itemTempDir, $"part_{seg.Index}.tmp");
                    }

                    if (seg.Status != SegmentStatus.Completed)
                    {
                        long diskLen = File.Exists(seg.TempFilePath) ? new FileInfo(seg.TempFilePath).Length : 0;
                        seg.DownloadedBytes = Math.Min(seg.DownloadedBytes, diskLen);
                        if (seg.EndByte >= seg.StartByte && seg.DownloadedBytes >= seg.TotalBytes)
                        {
                            seg.DownloadedBytes = seg.TotalBytes;
                            seg.Status = SegmentStatus.Completed;
                        }
                        else
                        {
                            seg.Status = SegmentStatus.Pending;
                        }
                        seg.CurrentSpeedBytesPerSec = 0;
                        seg.LastError = null;
                    }
                }
            }

            nextSegmentIndex = item.Segments.Count > 0 ? item.Segments.Max(s => s.Index) + 1 : 0;
            item.DownloadedBytes = item.Segments.Sum(s => s.DownloadedBytes);
        }

        item.Status = DownloadStatus.Downloading;
        onProgress?.Invoke(item);

        // Progress sampler loop
        using var progressCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var progressTask = RunProgressReporterAsync(item, segmentLock, onProgress, progressCts.Token);

        Exception? fatalError = null;
        var activeTasks = new List<Task>();

        try
        {
            lock (segmentLock)
            {
                var pending = item.Segments.Where(s => s.Status == SegmentStatus.Pending).ToList();
                int initialSlots = item.SupportsRange ? Math.Min(maxConns, pending.Count) : Math.Min(1, pending.Count);
                for (int i = 0; i < initialSlots; i++)
                {
                    var seg = pending[i];
                    seg.Status = SegmentStatus.Connecting;
                    activeTasks.Add(RunWorkerLoopAsync(seg));
                }
            }

            await Task.WhenAll(activeTasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Clean pause requested; handled below.
        }
        catch (Exception ex)
        {
            fatalError = ex;
        }
        finally
        {
            progressCts.Cancel();
            try { await progressTask.ConfigureAwait(false); } catch { }
        }

        if (ct.IsCancellationRequested)
        {
            lock (segmentLock)
            {
                foreach (var seg in item.Segments)
                {
                    if (seg.Status != SegmentStatus.Completed)
                        seg.Status = SegmentStatus.Paused;
                    seg.CurrentSpeedBytesPerSec = 0;
                }
                item.DownloadedBytes = item.Segments.Sum(s => s.DownloadedBytes);
            }
            item.CurrentSpeedBytesPerSec = 0;
            item.EtaSeconds = null;
            item.Status = DownloadStatus.Paused;
            onProgress?.Invoke(item);
            return;
        }

        if (fatalError != null)
        {
            item.CurrentSpeedBytesPerSec = 0;
            item.EtaSeconds = null;
            item.Status = DownloadStatus.Error;
            item.LastError = fatalError.Message;
            onProgress?.Invoke(item);
            throw fatalError;
        }

        // Verify all segments completed
        lock (segmentLock)
        {
            var incomplete = item.Segments.FirstOrDefault(s => s.Status != SegmentStatus.Completed);
            if (incomplete != null)
            {
                item.Status = DownloadStatus.Error;
                item.LastError = incomplete.LastError ?? $"Segment {incomplete.Index} did not complete.";
                onProgress?.Invoke(item);
                throw new IOException(item.LastError);
            }
            item.DownloadedBytes = item.Segments.Sum(s => s.DownloadedBytes);
        }

        // Merge segments sequentially into final file
        item.Status = DownloadStatus.Merging;
        item.CurrentSpeedBytesPerSec = 0;
        item.EtaSeconds = 0;
        onProgress?.Invoke(item);

        await MergeSegmentsAsync(item, segmentLock, itemTempDir, ct).ConfigureAwait(false);

        item.Status = DownloadStatus.Completed;
        item.CompletedAt = DateTimeOffset.UtcNow;
        item.LastError = null;
        onProgress?.Invoke(item);
        return;

        async Task RunWorkerLoopAsync(DownloadSegment initialSegment)
        {
            DownloadSegment? current = initialSegment;
            while (current != null && !ct.IsCancellationRequested)
            {
                await DownloadSingleSegmentAsync(
                    item,
                    effectiveUrl,
                    current,
                    segmentLock,
                    globalThrottler,
                    itemThrottler,
                    ct).ConfigureAwait(false);

                // Look for next pending segment, or dynamically split the largest active segment!
                DownloadSegment? next = null;
                lock (segmentLock)
                {
                    next = item.Segments.FirstOrDefault(s => s.Status == SegmentStatus.Pending);
                    if (next == null && item.SupportsRange)
                    {
                        var splittable = item.Segments
                            .Where(s => (s.Status == SegmentStatus.Receiving || s.Status == SegmentStatus.Connecting)
                                        && s.EndByte > s.StartByte
                                        && s.RemainingBytes >= MinSplitRemainingBytes)
                            .OrderByDescending(s => s.RemainingBytes)
                            .FirstOrDefault();

                        if (splittable != null)
                        {
                            long remaining = splittable.RemainingBytes;
                            long oldEnd = splittable.EndByte;
                            long mid = splittable.CurrentPosition + (remaining / 2);

                            if (mid > splittable.CurrentPosition && mid < oldEnd)
                            {
                                splittable.EndByte = mid;
                                next = new DownloadSegment
                                {
                                    Index = nextSegmentIndex++,
                                    StartByte = mid + 1,
                                    EndByte = oldEnd,
                                    DownloadedBytes = 0,
                                    Status = SegmentStatus.Connecting,
                                    TempFilePath = Path.Combine(itemTempDir, $"part_{nextSegmentIndex - 1}.tmp")
                                };
                                item.Segments.Add(next);
                            }
                        }
                    }

                    if (next != null && next.Status == SegmentStatus.Pending)
                    {
                        next.Status = SegmentStatus.Connecting;
                    }
                }

                current = next;
            }
        }
    }

    private async Task DownloadSingleSegmentAsync(
        DownloadItem item,
        string effectiveUrl,
        DownloadSegment seg,
        object segmentLock,
        SpeedThrottler? globalThrottler,
        SpeedThrottler? itemThrottler,
        CancellationToken ct)
    {
        var buffer = new byte[BufferSize];

        for (int attempt = 0; attempt <= MaxRetriesPerSegment; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                long startOffset;
                long endByte;
                lock (segmentLock)
                {
                    if (seg.EndByte >= seg.StartByte && seg.DownloadedBytes >= seg.TotalBytes)
                    {
                        seg.Status = SegmentStatus.Completed;
                        seg.CurrentSpeedBytesPerSec = 0;
                        return;
                    }

                    seg.Status = SegmentStatus.Connecting;
                    startOffset = seg.StartByte + seg.DownloadedBytes;
                    endByte = seg.EndByte;
                }

                using var req = HttpMetadataProber.BuildRequest(HttpMethod.Get, new Uri(effectiveUrl), item.Headers);
                if (item.SupportsRange && endByte >= startOffset)
                {
                    req.Headers.Range = new RangeHeaderValue(startOffset, endByte);
                }

                using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    int code = (int)resp.StatusCode;
                    if (code >= 400 && code < 500 && code != 408 && code != 429)
                    {
                        throw new HttpRequestException($"HTTP {code} ({resp.ReasonPhrase})", null, resp.StatusCode);
                    }
                    throw new HttpRequestException($"Transient HTTP {code} ({resp.ReasonPhrase})", null, resp.StatusCode);
                }

                // If server ignored Range and returned 200 OK for a multi-segment probe, handle cleanly
                if (item.SupportsRange && resp.StatusCode == System.Net.HttpStatusCode.OK && startOffset > 0)
                {
                    throw new IOException("Server returned 200 OK instead of 206 Partial Content for range request.");
                }

                await using var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fileStream = new FileStream(
                    seg.TempFilePath,
                    FileMode.OpenOrCreate,
                    FileAccess.Write,
                    FileShare.Read,
                    BufferSize,
                    FileOptions.Asynchronous);

                long seekPos;
                lock (segmentLock)
                {
                    seekPos = seg.DownloadedBytes;
                    seg.Status = SegmentStatus.Receiving;
                }
                fileStream.Seek(seekPos, SeekOrigin.Begin);

                while (!ct.IsCancellationRequested)
                {
                    int bytesToRead = buffer.Length;
                    bool alreadyDone = false;
                    lock (segmentLock)
                    {
                        if (seg.EndByte >= seg.StartByte)
                        {
                            long remaining = seg.RemainingBytes;
                            if (remaining <= 0)
                            {
                                seg.Status = SegmentStatus.Completed;
                                seg.CurrentSpeedBytesPerSec = 0;
                                alreadyDone = true;
                            }
                            else
                            {
                                bytesToRead = (int)Math.Min(buffer.Length, remaining);
                            }
                        }
                    }

                    if (alreadyDone)
                    {
                        await fileStream.FlushAsync(ct).ConfigureAwait(false);
                        return;
                    }

                    int read = await netStream.ReadAsync(buffer.AsMemory(0, bytesToRead), ct).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    if (itemThrottler != null)
                        await itemThrottler.ThrottleAsync(read, ct).ConfigureAwait(false);
                    if (globalThrottler != null)
                        await globalThrottler.ThrottleAsync(read, ct).ConfigureAwait(false);

                    int bytesToWrite;
                    lock (segmentLock)
                    {
                        if (seg.EndByte >= seg.StartByte)
                        {
                            long remaining = seg.RemainingBytes;
                            if (remaining <= 0)
                            {
                                seg.Status = SegmentStatus.Completed;
                                seg.CurrentSpeedBytesPerSec = 0;
                                break;
                            }
                            bytesToWrite = (int)Math.Min(read, remaining);
                        }
                        else
                        {
                            bytesToWrite = read;
                        }
                    }

                    if (bytesToWrite > 0)
                    {
                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesToWrite), ct).ConfigureAwait(false);
                        lock (segmentLock)
                        {
                            seg.DownloadedBytes += bytesToWrite;
                        }
                    }

                    lock (segmentLock)
                    {
                        if (seg.EndByte >= seg.StartByte && seg.DownloadedBytes >= seg.TotalBytes)
                        {
                            seg.Status = SegmentStatus.Completed;
                            seg.CurrentSpeedBytesPerSec = 0;
                            break;
                        }
                    }
                }

                await fileStream.FlushAsync(ct).ConfigureAwait(false);

                lock (segmentLock)
                {
                    if (seg.EndByte < 0 || seg.DownloadedBytes >= seg.TotalBytes)
                    {
                        seg.Status = SegmentStatus.Completed;
                        seg.CurrentSpeedBytesPerSec = 0;
                        return;
                    }
                }

                // Stream ended prematurely before EndByte; retry if attempts remain
                throw new IOException($"Segment {seg.Index} ended prematurely ({seg.DownloadedBytes}/{seg.TotalBytes}).");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lock (segmentLock)
                {
                    seg.RetryCount = attempt + 1;
                    seg.LastError = ex.Message;
                }

                bool isNonTransientClientError = ex is HttpRequestException hre &&
                    hre.StatusCode is { } sc &&
                    (int)sc >= 400 && (int)sc < 500 &&
                    (int)sc != 408 && (int)sc != 429;

                if (isNonTransientClientError || attempt >= MaxRetriesPerSegment)
                {
                    lock (segmentLock)
                    {
                        seg.Status = SegmentStatus.Error;
                        seg.CurrentSpeedBytesPerSec = 0;
                    }
                    throw;
                }

                int delayMs = (int)(500 * Math.Pow(2, attempt));
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task RunProgressReporterAsync(
        DownloadItem item,
        object segmentLock,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        if (onProgress == null)
            return;

        var lastSegBytes = new Dictionary<int, long>();
        long lastTick = Stopwatch.GetTimestamp();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            long now = Stopwatch.GetTimestamp();
            double dt = Math.Max(0.05, (double)(now - lastTick) / Stopwatch.Frequency);
            lastTick = now;

            lock (segmentLock)
            {
                long totalDownloaded = 0;
                double totalSpeed = 0;

                foreach (var seg in item.Segments)
                {
                    totalDownloaded += seg.DownloadedBytes;
                    lastSegBytes.TryGetValue(seg.Index, out long prev);
                    long delta = Math.Max(0, seg.DownloadedBytes - prev);
                    lastSegBytes[seg.Index] = seg.DownloadedBytes;

                    double instSpeed = delta / dt;
                    seg.CurrentSpeedBytesPerSec = seg.Status == SegmentStatus.Receiving
                        ? (seg.CurrentSpeedBytesPerSec <= 0 ? instSpeed : seg.CurrentSpeedBytesPerSec * 0.6 + instSpeed * 0.4)
                        : 0;

                    totalSpeed += seg.CurrentSpeedBytesPerSec;
                }

                item.DownloadedBytes = totalDownloaded;
                item.CurrentSpeedBytesPerSec = totalSpeed;

                if (item.TotalBytes is > 0 && totalSpeed > 1)
                {
                    long remaining = Math.Max(0, item.TotalBytes.Value - totalDownloaded);
                    item.EtaSeconds = remaining / totalSpeed;
                }
                else
                {
                    item.EtaSeconds = null;
                }
            }

            onProgress(item);
        }
    }

    private static async Task MergeSegmentsAsync(
        DownloadItem item,
        object segmentLock,
        string itemTempDir,
        CancellationToken ct)
    {
        List<DownloadSegment> ordered;
        lock (segmentLock)
        {
            ordered = item.Segments.OrderBy(s => s.StartByte).ToList();
        }

        string uniqueTarget = EnsureUniqueFilePath(item.FullPath);
        item.FileName = Path.GetFileName(uniqueTarget);

        string tempMergedPath = uniqueTarget + ".idm_merging";
        var copyBuffer = new byte[131_072];

        await using (var destStream = new FileStream(tempMergedPath, FileMode.Create, FileAccess.Write, FileShare.None, copyBuffer.Length, FileOptions.Asynchronous))
        {
            foreach (var seg in ordered)
            {
                ct.ThrowIfCancellationRequested();
                await using var srcStream = new FileStream(seg.TempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, copyBuffer.Length, FileOptions.Asynchronous);

                long remainingToCopy = seg.EndByte >= seg.StartByte ? seg.TotalBytes : srcStream.Length;
                while (remainingToCopy > 0)
                {
                    int toRead = (int)Math.Min(copyBuffer.Length, remainingToCopy);
                    int read = await srcStream.ReadAsync(copyBuffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    await destStream.WriteAsync(copyBuffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    remainingToCopy -= read;
                }
            }

            await destStream.FlushAsync(ct).ConfigureAwait(false);
        }

        if (File.Exists(uniqueTarget))
        {
            uniqueTarget = EnsureUniqueFilePath(uniqueTarget);
            item.FileName = Path.GetFileName(uniqueTarget);
        }

        File.Move(tempMergedPath, uniqueTarget);

        var finalLen = new FileInfo(uniqueTarget).Length;
        item.TotalBytes ??= finalLen;
        item.DownloadedBytes = finalLen;

        try
        {
            if (Directory.Exists(itemTempDir))
                Directory.Delete(itemTempDir, recursive: true);
        }
        catch
        {
            // Non-fatal temp cleanup failure
        }
    }

    public static string EnsureUniqueFilePath(string desiredPath)
    {
        if (!File.Exists(desiredPath))
            return desiredPath;

        string dir = Path.GetDirectoryName(desiredPath) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(desiredPath);
        string ext = Path.GetExtension(desiredPath);

        for (int i = 1; i < 10_000; i++)
        {
            string candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate))
                return candidate;
        }

        return Path.Combine(dir, $"{name}_{Guid.NewGuid():N}{ext}");
    }
}
