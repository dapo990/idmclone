namespace IdmClone.Core.Models;

public enum DownloadStatus
{
    Queued = 0,
    Connecting = 1,
    Downloading = 2,
    Paused = 3,
    Merging = 4,
    Completed = 5,
    Error = 6
}
