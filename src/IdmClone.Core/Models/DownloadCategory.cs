namespace IdmClone.Core.Models;

public enum DownloadCategory
{
    General = 0,
    Compressed = 1,
    Documents = 2,
    Music = 3,
    Programs = 4,
    Video = 5
}

public static class CategoryClassifier
{
    private static readonly HashSet<string> CompressedExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".cab", ".zst"
    };

    private static readonly HashSet<string> DocumentExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".csv", ".md", ".epub", ".rtf"
    };

    private static readonly HashSet<string> MusicExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a", ".wma", ".opus"
    };

    private static readonly HashSet<string> ProgramExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".bat", ".cmd", ".ps1", ".apk", ".dmg", ".deb", ".rpm", ".appimage"
    };

    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts", ".m3u8", ".mpd"
    };

    public static DownloadCategory FromFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return DownloadCategory.General;

        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext))
            return DownloadCategory.General;

        if (CompressedExts.Contains(ext)) return DownloadCategory.Compressed;
        if (DocumentExts.Contains(ext)) return DownloadCategory.Documents;
        if (MusicExts.Contains(ext)) return DownloadCategory.Music;
        if (ProgramExts.Contains(ext)) return DownloadCategory.Programs;
        if (VideoExts.Contains(ext)) return DownloadCategory.Video;
        return DownloadCategory.General;
    }
}
