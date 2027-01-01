namespace IdmClone.Core.Models;

public sealed class DownloadItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = string.Empty;
    public string FinalUrl { get; set; } = string.Empty;
    public string FileName { get; set; } = "download.bin";
    public string SaveDirectory { get; set; } = string.Empty;
    public string FullPath => Path.Combine(SaveDirectory, FileName);
    public DownloadCategory Category { get; set; } = DownloadCategory.General;
    public long? TotalBytes { get; set; }
    public long DownloadedBytes { get; set; }
    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    public bool SupportsRange { get; set; }
    public int MaxConnections { get; set; } = 8;
    public long? SpeedLimitBytesPerSec { get; set; }
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Description { get; set; } = string.Empty;
    public string QueueName { get; set; } = "Main Download Queue";
    public string MediaType { get; set; } = "Direct";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastTryAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? LastError { get; set; }
    public double CurrentSpeedBytesPerSec { get; set; }
    public double? EtaSeconds { get; set; }
    public List<DownloadSegment> Segments { get; set; } = new();

    // Runtime completion options (synchronized with AppSettings & DownloadProgressWindow)
    public bool OpenFolderOnComplete { get; set; }
    public bool OpenFileOnComplete { get; set; }
    public bool ExitAppOnComplete { get; set; }
    public CompletionPowerAction PowerActionOnComplete { get; set; } = CompletionPowerAction.None;
    public bool ForcePowerAction { get; set; }
    public bool WaitForAllDownloadsBeforePowerAction { get; set; } = true;

    public double ProgressPercent => TotalBytes is > 0
        ? Math.Clamp((double)DownloadedBytes / TotalBytes.Value * 100.0, 0.0, 100.0)
        : 0.0;
}
