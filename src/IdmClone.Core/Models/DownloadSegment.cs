namespace IdmClone.Core.Models;

public sealed class DownloadSegment
{
    public int Index { get; set; }
    public long StartByte { get; set; }
    public long EndByte { get; set; } = -1;
    public long DownloadedBytes { get; set; }
    public SegmentStatus Status { get; set; } = SegmentStatus.Pending;
    public double CurrentSpeedBytesPerSec { get; set; }
    public string TempFilePath { get; set; } = string.Empty;
    public int RetryCount { get; set; }
    public string? LastError { get; set; }

    public long TotalBytes => EndByte >= StartByte ? (EndByte - StartByte + 1) : -1;

    public long RemainingBytes => EndByte >= StartByte
        ? Math.Max(0, TotalBytes - DownloadedBytes)
        : long.MaxValue;

    public long CurrentPosition => StartByte + DownloadedBytes;

    public DownloadSegment Clone() => new()
    {
        Index = Index,
        StartByte = StartByte,
        EndByte = EndByte,
        DownloadedBytes = DownloadedBytes,
        Status = Status,
        CurrentSpeedBytesPerSec = CurrentSpeedBytesPerSec,
        TempFilePath = TempFilePath,
        RetryCount = RetryCount,
        LastError = LastError
    };
}
