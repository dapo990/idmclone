using System.Collections.Concurrent;
using IdmClone.Core.Engine;
using IdmClone.Core.Models;
using IdmClone.Core.Persistence;

namespace IdmClone.Core.Manager;

public sealed class DownloadManager : IDisposable
{
    private sealed class ActiveRun
    {
        public required CancellationTokenSource Cts { get; init; }
        public required SpeedThrottler ItemThrottler { get; init; }
        public required Task Task { get; init; }
    }

    private readonly SqliteDownloadRepository _repository;
    private readonly HttpClient _httpClient;
    private readonly HttpMetadataProber _prober;
    private readonly MultiSegmentDownloader _multiDownloader;
    private readonly HlsDownloader _hlsDownloader;
    private readonly SpeedThrottler _globalThrottler;
    private readonly string _tempRootDirectory;

    private readonly ConcurrentDictionary<string, DownloadItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ActiveRun> _activeRuns = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastPersistTime = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _runningQueues = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DownloadQueue> _queues;
    private readonly object _queueLock = new();
    private readonly System.Threading.Timer _scheduleTimer;

    public AppSettings Settings { get; private set; }
    public bool IsQueueRunning => !_runningQueues.IsEmpty;

    public event Action<DownloadItem>? DownloadAdded;
    public event Action<DownloadItem>? DownloadUpdated;
    public event Action<DownloadItem>? DownloadCompleted;
    public event Action<string>? DownloadRemoved;
    public event Action? QueuesChanged;
    public event Action<DownloadQueue, CompletionPowerAction, bool>? QueueCompletedWithAction;
    public event Action<AppSettings>? SettingsChanged;

    public DownloadManager(
        SqliteDownloadRepository? repository = null,
        HttpClient? httpClient = null,
        string? tempRootDirectory = null)
    {
        _repository = repository ?? new SqliteDownloadRepository();
        _httpClient = httpClient ?? HttpMetadataProber.CreateDefaultHttpClient();
        _tempRootDirectory = tempRootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IdmClone",
            "Temp");

        _prober = new HttpMetadataProber(_httpClient);
        _multiDownloader = new MultiSegmentDownloader(_httpClient, _tempRootDirectory);
        _hlsDownloader = new HlsDownloader(_httpClient, _tempRootDirectory);

        Settings = _repository.LoadSettings();
        Directory.CreateDirectory(Settings.DefaultSaveDirectory);
        _globalThrottler = new SpeedThrottler(Settings.GlobalSpeedLimitBytesPerSec);

        foreach (var item in _repository.LoadAllDownloads())
        {
            _items[item.Id] = item;
        }

        _queues = _repository.LoadQueues();
        var mainQ = _queues.First(q => string.Equals(q.Name, DownloadQueue.MainQueueName, StringComparison.OrdinalIgnoreCase));
        if (mainQ.MaxConcurrentDownloads <= 0)
            mainQ.MaxConcurrentDownloads = Settings.MaxConcurrentDownloads;

        _scheduleTimer = new System.Threading.Timer(_ =>
        {
            try { EvaluateSchedules(DateTime.Now); } catch { }
        }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public IReadOnlyList<DownloadItem> GetAllDownloads() =>
        _items.Values.OrderByDescending(i => i.CreatedAt).ToList();

    public DownloadItem? GetDownload(string id) =>
        _items.TryGetValue(id, out var item) ? item : null;

    public Task<ProbeResult> ProbeAsync(
        string url,
        IReadOnlyDictionary<string, string>? headers = null,
        string? suggestedFileName = null,
        CancellationToken ct = default)
    {
        return _prober.ProbeAsync(url, headers, suggestedFileName, ct);
    }

    public Task<DownloadItem> AddDownloadAsync(
        string url,
        string? fileName = null,
        string? saveDirectory = null,
        DownloadCategory? category = null,
        long? totalBytes = null,
        bool? supportsRange = null,
        int? maxConnections = null,
        IReadOnlyDictionary<string, string>? headers = null,
        string? description = null,
        string? mediaType = null,
        bool startImmediately = true,
        CompletionPowerAction powerActionOnComplete = CompletionPowerAction.None,
        string? queueName = null,
        CancellationToken ct = default)
    {
        string resolvedQueue = ResolveExistingQueueName(queueName);
        CompletionPowerAction effectivePower = powerActionOnComplete != CompletionPowerAction.None
            ? powerActionOnComplete
            : Settings.EffectiveCompletionPowerAction;

        var item = new DownloadItem
        {
            Url = url,
            FinalUrl = url,
            FileName = HttpMetadataProber.SanitizeFileName(fileName) ?? "download.bin",
            SaveDirectory = string.IsNullOrWhiteSpace(saveDirectory) ? Settings.DefaultSaveDirectory : saveDirectory,
            Category = category ?? CategoryClassifier.FromFileName(fileName),
            TotalBytes = totalBytes,
            SupportsRange = supportsRange ?? false,
            MaxConnections = Math.Clamp(maxConnections ?? Settings.DefaultMaxConnections, 1, 16),
            Headers = headers != null
                ? new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            Description = description ?? string.Empty,
            QueueName = resolvedQueue,
            MediaType = string.IsNullOrWhiteSpace(mediaType) ? "Direct" : mediaType,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTimeOffset.UtcNow,
            OpenFolderOnComplete = Settings.OpenFolderOnComplete,
            OpenFileOnComplete = Settings.OpenFileOnComplete,
            WaitForAllDownloadsBeforePowerAction = Settings.WaitForAllDownloadsBeforePowerAction,
            ForcePowerAction = Settings.ForcePowerAction,
            ExitAppOnComplete = effectivePower == CompletionPowerAction.ExitApp || Settings.ExitAppOnComplete,
            PowerActionOnComplete = effectivePower is CompletionPowerAction.None or CompletionPowerAction.ExitApp
                ? CompletionPowerAction.None
                : effectivePower
        };

        _items[item.Id] = item;
        _repository.UpsertDownload(item);
        AppendToQueueOrder(resolvedQueue, item.Id);
        DownloadAdded?.Invoke(item);
        QueuesChanged?.Invoke();

        if (startImmediately)
        {
            StartDownload(item.Id);
        }

        return Task.FromResult(item);
    }

    private string ResolveExistingQueueName(string? requested)
    {
        lock (_queueLock)
        {
            if (!string.IsNullOrWhiteSpace(requested))
            {
                var found = _queues.FirstOrDefault(q => string.Equals(q.Name, requested.Trim(), StringComparison.OrdinalIgnoreCase));
                if (found != null)
                    return found.Name;
            }
            return DownloadQueue.MainQueueName;
        }
    }

    private void AppendToQueueOrder(string queueName, string downloadId)
    {
        lock (_queueLock)
        {
            var q = _queues.FirstOrDefault(x => string.Equals(x.Name, queueName, StringComparison.OrdinalIgnoreCase));
            if (q != null && !q.OrderedItemIds.Contains(downloadId, StringComparer.OrdinalIgnoreCase))
            {
                q.OrderedItemIds.Add(downloadId);
                _repository.SaveQueues(_queues);
            }
        }
    }

    public bool StartDownload(string id)
    {
        if (!_items.TryGetValue(id, out var item))
            return false;

        if (item.Status == DownloadStatus.Completed)
            return false;

        if (_activeRuns.ContainsKey(id))
            return false;

        var cts = new CancellationTokenSource();
        var itemThrottler = new SpeedThrottler(item.SpeedLimitBytesPerSec);

        var runTask = Task.Run(async () =>
        {
            try
            {
                if (string.Equals(item.MediaType, "Hls", StringComparison.OrdinalIgnoreCase))
                {
                    await _hlsDownloader.DownloadAsync(
                        item,
                        Settings.FfmpegPath,
                        _globalThrottler,
                        itemThrottler,
                        OnItemProgress,
                        cts.Token).ConfigureAwait(false);
                }
                else
                {
                    await _multiDownloader.DownloadAsync(
                        item,
                        _globalThrottler,
                        itemThrottler,
                        OnItemProgress,
                        cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                if (item.Status != DownloadStatus.Paused)
                {
                    item.Status = DownloadStatus.Paused;
                    item.CurrentSpeedBytesPerSec = 0;
                    item.EtaSeconds = null;
                }
            }
            catch (Exception ex)
            {
                item.Status = DownloadStatus.Error;
                item.LastError = ex.Message;
                item.CurrentSpeedBytesPerSec = 0;
                item.EtaSeconds = null;
            }
            finally
            {
                _activeRuns.TryRemove(id, out _);
                try { cts.Dispose(); } catch { }
                _repository.UpsertDownload(item);
                DownloadUpdated?.Invoke(item);

                if (item.Status == DownloadStatus.Completed)
                {
                    DownloadCompleted?.Invoke(item);
                }

                string qName = string.IsNullOrWhiteSpace(item.QueueName) ? DownloadQueue.MainQueueName : item.QueueName;
                if (_runningQueues.ContainsKey(qName))
                {
                    TryPumpQueue(qName);
                }
            }
        });

        var run = new ActiveRun
        {
            Cts = cts,
            ItemThrottler = itemThrottler,
            Task = runTask
        };

        if (!_activeRuns.TryAdd(id, run))
        {
            cts.Cancel();
            cts.Dispose();
            return false;
        }

        return true;
    }

    public async Task PauseDownloadAsync(string id)
    {
        if (_activeRuns.TryGetValue(id, out var run))
        {
            try { run.Cts.Cancel(); } catch (ObjectDisposedException) { }
            try
            {
                await run.Task.ConfigureAwait(false);
            }
            catch
            {
                // Handled in task
            }
        }
        else if (_items.TryGetValue(id, out var item) && item.Status == DownloadStatus.Queued)
        {
            item.Status = DownloadStatus.Paused;
            _repository.UpsertDownload(item);
            DownloadUpdated?.Invoke(item);
        }
    }

    public async Task PauseAllAsync()
    {
        _runningQueues.Clear();
        var runs = _activeRuns.Values.ToList();
        foreach (var run in runs)
        {
            try { run.Cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        foreach (var run in runs)
        {
            try { await run.Task.ConfigureAwait(false); } catch { }
        }
        QueuesChanged?.Invoke();
    }

    public void ResumeAll()
    {
        foreach (var item in _items.Values.Where(i => i.Status is DownloadStatus.Paused or DownloadStatus.Error or DownloadStatus.Queued))
        {
            StartDownload(item.Id);
        }
    }

    public IReadOnlyList<DownloadQueue> GetQueues()
    {
        lock (_queueLock)
        {
            return _queues.Select(q => q.Clone()).ToList();
        }
    }

    public DownloadQueue? GetQueue(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        lock (_queueLock)
        {
            return _queues.FirstOrDefault(q => string.Equals(q.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))?.Clone();
        }
    }

    public bool IsQueueActive(string name) =>
        !string.IsNullOrWhiteSpace(name) && _runningQueues.ContainsKey(name.Trim());

    public DownloadQueue CreateQueue(string name)
    {
        string clean = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clean))
            throw new ArgumentException("Queue name cannot be empty.", nameof(name));

        DownloadQueue created;
        lock (_queueLock)
        {
            if (_queues.Any(q => string.Equals(q.Name, clean, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Queue '{clean}' already exists.");

            created = new DownloadQueue
            {
                Name = clean,
                IsSystemQueue = false,
                MaxConcurrentDownloads = Math.Clamp(Settings.MaxConcurrentDownloads, 1, 10)
            };
            _queues.Add(created);
            _repository.SaveQueues(_queues);
        }

        QueuesChanged?.Invoke();
        return created.Clone();
    }

    public bool DeleteQueue(string name)
    {
        string clean = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clean))
            return false;

        lock (_queueLock)
        {
            var q = _queues.FirstOrDefault(x => string.Equals(x.Name, clean, StringComparison.OrdinalIgnoreCase));
            if (q == null || q.IsSystemQueue)
                return false;

            _runningQueues.TryRemove(q.Name, out _);
            _queues.Remove(q);

            var mainQ = _queues.First(x => string.Equals(x.Name, DownloadQueue.MainQueueName, StringComparison.OrdinalIgnoreCase));
            foreach (var item in _items.Values.Where(i => string.Equals(i.QueueName, q.Name, StringComparison.OrdinalIgnoreCase)))
            {
                item.QueueName = DownloadQueue.MainQueueName;
                if (!mainQ.OrderedItemIds.Contains(item.Id, StringComparer.OrdinalIgnoreCase))
                    mainQ.OrderedItemIds.Add(item.Id);
                _repository.UpsertDownload(item);
                DownloadUpdated?.Invoke(item);
            }

            _repository.SaveQueues(_queues);
        }

        QueuesChanged?.Invoke();
        return true;
    }

    public void SaveQueue(DownloadQueue updated)
    {
        if (updated == null || string.IsNullOrWhiteSpace(updated.Name))
            return;

        lock (_queueLock)
        {
            int idx = _queues.FindIndex(q => string.Equals(q.Name, updated.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                return;

            var existing = _queues[idx];
            var clone = updated.Clone();
            clone.Name = existing.Name;
            clone.IsSystemQueue = existing.IsSystemQueue;
            clone.MaxConcurrentDownloads = Math.Clamp(clone.MaxConcurrentDownloads, 1, 10);
            _queues[idx] = clone;
            _repository.SaveQueues(_queues);
        }

        QueuesChanged?.Invoke();
    }

    public void AssignToQueue(string downloadId, string queueName)
    {
        if (!_items.TryGetValue(downloadId, out var item))
            return;

        string targetName = ResolveExistingQueueName(queueName);
        lock (_queueLock)
        {
            foreach (var q in _queues)
            {
                q.OrderedItemIds.RemoveAll(id => string.Equals(id, downloadId, StringComparison.OrdinalIgnoreCase));
            }
            var target = _queues.First(q => string.Equals(q.Name, targetName, StringComparison.OrdinalIgnoreCase));
            target.OrderedItemIds.Add(downloadId);
            item.QueueName = target.Name;
            _repository.SaveQueues(_queues);
        }

        _repository.UpsertDownload(item);
        DownloadUpdated?.Invoke(item);
        QueuesChanged?.Invoke();
    }

    public void MoveItemInQueue(string queueName, string downloadId, int delta)
    {
        if (delta == 0)
            return;

        lock (_queueLock)
        {
            var q = _queues.FirstOrDefault(x => string.Equals(x.Name, queueName, StringComparison.OrdinalIgnoreCase));
            if (q == null)
                return;

            // Ensure OrderedItemIds includes current unfinished queue items
            var activeIds = _items.Values
                .Where(i => i.Status != DownloadStatus.Completed && string.Equals(i.QueueName, q.Name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(i => i.CreatedAt)
                .Select(i => i.Id)
                .ToList();
            foreach (var id in activeIds)
            {
                if (!q.OrderedItemIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                    q.OrderedItemIds.Add(id);
            }

            int idx = q.OrderedItemIds.FindIndex(id => string.Equals(id, downloadId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                return;

            int newIdx = Math.Clamp(idx + delta, 0, q.OrderedItemIds.Count - 1);
            if (newIdx == idx)
                return;

            q.OrderedItemIds.RemoveAt(idx);
            q.OrderedItemIds.Insert(newIdx, downloadId);
            _repository.SaveQueues(_queues);
        }

        QueuesChanged?.Invoke();
    }

    public void RemoveFromQueue(string queueName, string downloadId)
    {
        if (!_items.TryGetValue(downloadId, out var item))
            return;

        lock (_queueLock)
        {
            var q = _queues.FirstOrDefault(x => string.Equals(x.Name, queueName, StringComparison.OrdinalIgnoreCase));
            if (q == null)
                return;

            q.OrderedItemIds.RemoveAll(id => string.Equals(id, downloadId, StringComparison.OrdinalIgnoreCase));
            if (!q.IsSystemQueue && string.Equals(item.QueueName, q.Name, StringComparison.OrdinalIgnoreCase))
            {
                item.QueueName = DownloadQueue.MainQueueName;
                var mainQ = _queues.First(x => string.Equals(x.Name, DownloadQueue.MainQueueName, StringComparison.OrdinalIgnoreCase));
                if (!mainQ.OrderedItemIds.Contains(downloadId, StringComparer.OrdinalIgnoreCase))
                    mainQ.OrderedItemIds.Add(downloadId);
                _repository.UpsertDownload(item);
                DownloadUpdated?.Invoke(item);
            }
            _repository.SaveQueues(_queues);
        }

        QueuesChanged?.Invoke();
    }

    public IReadOnlyList<DownloadItem> GetQueueItems(string queueName)
    {
        List<string> order;
        lock (_queueLock)
        {
            var q = _queues.FirstOrDefault(x => string.Equals(x.Name, queueName, StringComparison.OrdinalIgnoreCase));
            order = q != null ? new List<string>(q.OrderedItemIds) : new List<string>();
        }

        var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < order.Count; i++)
        {
            rank[order[i]] = i;
        }

        return _items.Values
            .Where(i => i.Status != DownloadStatus.Completed && string.Equals(i.QueueName, queueName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => rank.TryGetValue(i.Id, out int r) ? r : int.MaxValue)
            .ThenBy(i => i.CreatedAt)
            .ToList();
    }

    public void StartQueue(string? queueName = null)
    {
        string target = ResolveExistingQueueName(queueName);
        _runningQueues[target] = true;
        QueuesChanged?.Invoke();
        TryPumpQueue(target);
    }

    public async Task StopQueueAsync(string? queueName = null)
    {
        if (string.IsNullOrWhiteSpace(queueName))
        {
            await PauseAllAsync().ConfigureAwait(false);
            return;
        }

        string target = ResolveExistingQueueName(queueName);
        _runningQueues.TryRemove(target, out _);

        var matchingRuns = _activeRuns
            .Where(kv => _items.TryGetValue(kv.Key, out var item) &&
                         string.Equals(item.QueueName, target, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Value)
            .ToList();

        foreach (var run in matchingRuns)
        {
            try { run.Cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        foreach (var run in matchingRuns)
        {
            try { await run.Task.ConfigureAwait(false); } catch { }
        }

        QueuesChanged?.Invoke();
    }

    public void EvaluateSchedules(DateTime localNow)
    {
        List<string> toStart = new();
        List<string> toStop = new();
        var minuteKey = new DateTime(localNow.Year, localNow.Month, localNow.Day, localNow.Hour, localNow.Minute, 0);

        lock (_queueLock)
        {
            foreach (var q in _queues)
            {
                if (QueueScheduleEvaluator.ShouldTriggerStart(q, localNow))
                {
                    q.LastTriggeredStartMinute = minuteKey;
                    toStart.Add(q.Name);
                }
                if (QueueScheduleEvaluator.ShouldTriggerStop(q, localNow))
                {
                    q.LastTriggeredStopMinute = minuteKey;
                    toStop.Add(q.Name);
                }
            }
        }

        foreach (string name in toStart)
            StartQueue(name);
        foreach (string name in toStop)
            _ = StopQueueAsync(name);
    }

    private void TryPumpQueue(string queueName)
    {
        if (!_runningQueues.ContainsKey(queueName))
            return;

        int maxConcurrent;
        lock (_queueLock)
        {
            var q = _queues.FirstOrDefault(x => string.Equals(x.Name, queueName, StringComparison.OrdinalIgnoreCase));
            maxConcurrent = q != null
                ? Math.Clamp(q.MaxConcurrentDownloads, 1, 10)
                : Math.Clamp(Settings.MaxConcurrentDownloads, 1, 10);
        }

        var queueItems = GetQueueItems(queueName);
        int activeInQueue = _activeRuns.Keys.Count(id =>
            _items.TryGetValue(id, out var it) &&
            string.Equals(it.QueueName, queueName, StringComparison.OrdinalIgnoreCase));

        var waiting = queueItems
            .Where(i => i.Status is DownloadStatus.Queued or DownloadStatus.Paused)
            .ToList();

        if (activeInQueue == 0 && waiting.Count == 0)
        {
            // All items in this queue are finished!
            _runningQueues.TryRemove(queueName, out _);
            DownloadQueue? finishedQueue = null;
            CompletionPowerAction action = CompletionPowerAction.None;
            bool force = false;
            lock (_queueLock)
            {
                var q = _queues.FirstOrDefault(x => string.Equals(x.Name, queueName, StringComparison.OrdinalIgnoreCase));
                if (q != null)
                {
                    action = q.CompletionAction;
                    force = q.ForcePowerAction;
                    finishedQueue = q.Clone();
                }
            }

            QueuesChanged?.Invoke();
            if (finishedQueue != null && action != CompletionPowerAction.None)
            {
                QueueCompletedWithAction?.Invoke(finishedQueue, action, force);
            }
            return;
        }

        int slots = maxConcurrent - activeInQueue;
        if (slots <= 0)
            return;

        foreach (var item in waiting.Take(slots))
        {
            StartDownload(item.Id);
        }
    }

    public async Task RemoveDownloadAsync(string id, bool deleteDownloadedFile = false)
    {
        await PauseDownloadAsync(id).ConfigureAwait(false);

        if (_items.TryRemove(id, out var item))
        {
            _repository.DeleteDownload(id);
            _lastPersistTime.TryRemove(id, out _);

            string tempDir = Path.Combine(_tempRootDirectory, id);
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch { }

            if (deleteDownloadedFile && File.Exists(item.FullPath))
            {
                try { File.Delete(item.FullPath); } catch { }
            }

            DownloadRemoved?.Invoke(id);
        }
    }

    public void UpdateSpeedLimit(string id, long? bytesPerSec)
    {
        long? normalized = bytesPerSec is > 0 ? bytesPerSec : null;
        if (_items.TryGetValue(id, out var item))
        {
            item.SpeedLimitBytesPerSec = normalized;
            _repository.UpsertDownload(item);
            DownloadUpdated?.Invoke(item);
        }

        if (_activeRuns.TryGetValue(id, out var run))
        {
            run.ItemThrottler.SetLimit(normalized);
        }
    }

    public void UpdateGlobalSpeedLimit(long? bytesPerSec)
    {
        long? normalized = bytesPerSec is > 0 ? bytesPerSec : null;
        Settings.GlobalSpeedLimitBytesPerSec = normalized;
        _globalThrottler.SetLimit(normalized);
        _repository.SaveSettings(Settings);
    }

    public void SaveSettings(AppSettings updated)
    {
        Settings = updated;
        Directory.CreateDirectory(Settings.DefaultSaveDirectory);
        _globalThrottler.SetLimit(Settings.GlobalSpeedLimitBytesPerSec);
        SyncPendingItemsFromSettings();
        _repository.SaveSettings(Settings);
        SettingsChanged?.Invoke(Settings);
    }

    public void UpdateCompletionSettings(Action<AppSettings> mutator)
    {
        mutator(Settings);
        SyncPendingItemsFromSettings();
        _repository.SaveSettings(Settings);
        SettingsChanged?.Invoke(Settings);
    }

    private void SyncPendingItemsFromSettings()
    {
        CompletionPowerAction pwr = Settings.PowerActionOnCompleteEnabled &&
                                    Settings.PreferredPowerAction is not CompletionPowerAction.None and not CompletionPowerAction.ExitApp
            ? Settings.PreferredPowerAction
            : CompletionPowerAction.None;

        foreach (var item in _items.Values)
        {
            if (item.Status == DownloadStatus.Completed)
                continue;

            item.OpenFolderOnComplete = Settings.OpenFolderOnComplete;
            item.OpenFileOnComplete = Settings.OpenFileOnComplete;
            item.ExitAppOnComplete = Settings.ExitAppOnComplete;
            item.PowerActionOnComplete = pwr;
            item.WaitForAllDownloadsBeforePowerAction = Settings.WaitForAllDownloadsBeforePowerAction;
            item.ForcePowerAction = Settings.ForcePowerAction;
        }
    }

    private void OnItemProgress(DownloadItem item)
    {
        var now = DateTimeOffset.UtcNow;
        if (!_lastPersistTime.TryGetValue(item.Id, out var prev) || (now - prev).TotalSeconds >= 2.0)
        {
            _lastPersistTime[item.Id] = now;
            _repository.UpsertDownload(item);
        }
        DownloadUpdated?.Invoke(item);
    }

    public async Task ShutdownAsync()
    {
        await PauseAllAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        _scheduleTimer.Dispose();
        foreach (var run in _activeRuns.Values)
        {
            run.Cts.Cancel();
            run.Cts.Dispose();
        }
        _repository.Dispose();
    }
}
