using IdmClone.App.Localization;
using IdmClone.Core.Models;

namespace IdmClone.App.Helpers;

public static class FormatHelper
{
    public static string FormatBytes(long? bytes)
    {
        if (!bytes.HasValue || bytes.Value < 0)
            return LocalizationManager.Get("Loc_St_Unknown", "Unknown");

        double val = bytes.Value;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int idx = 0;
        while (val >= 1024.0 && idx < units.Length - 1)
        {
            val /= 1024.0;
            idx++;
        }

        return idx == 0 ? $"{bytes.Value} B" : $"{val:F2} {units[idx]}";
    }

    public static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec <= 0.5)
            return string.Empty;

        double val = bytesPerSec;
        string[] units = { "B/sec", "KB/sec", "MB/sec", "GB/sec" };
        int idx = 0;
        while (val >= 1024.0 && idx < units.Length - 1)
        {
            val /= 1024.0;
            idx++;
        }

        string fmt = idx >= 2 ? $"{val:F2}" : $"{val:F1}";
        return $"{fmt} {units[idx]}";
    }

    public static string FormatEta(double? seconds)
    {
        if (!seconds.HasValue || double.IsNaN(seconds.Value) || double.IsInfinity(seconds.Value) || seconds.Value < 0)
            return string.Empty;

        var ts = TimeSpan.FromSeconds(Math.Min(seconds.Value, 359999));
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours} hr {ts.Minutes:D2} min";
        if (ts.TotalMinutes >= 1)
            return $"{ts.Minutes} min {ts.Seconds:D2} sec";
        return $"{ts.Seconds} sec";
    }

    public static double DisplayProgressPercent(DownloadItem item, double maxIncomplete = 99.9)
    {
        if (item.Status == DownloadStatus.Completed)
            return 100.0;
        if (item.TotalBytes is not > 0)
            return 0.0;
        double pct = item.ProgressPercent;
        if (item.DownloadedBytes < item.TotalBytes.Value && pct > maxIncomplete)
            return maxIncomplete;
        return pct;
    }

    public static string FormatStatus(DownloadItem item)
    {
        return item.Status switch
        {
            DownloadStatus.Queued => LocalizationManager.Get("Loc_St_Queued", "Queued"),
            DownloadStatus.Connecting => LocalizationManager.Get("Loc_St_Connecting", "Connecting..."),
            DownloadStatus.Downloading => item.TotalBytes is > 0
                ? $"{DisplayProgressPercent(item, 99.9):F1}%"
                : LocalizationManager.Format("Loc_St_Receiving", FormatBytes(item.DownloadedBytes)),
            DownloadStatus.Paused => item.TotalBytes is > 0
                ? LocalizationManager.Format("Loc_St_Paused", $"{DisplayProgressPercent(item, 99.9):F1}%")
                : LocalizationManager.Format("Loc_St_Paused", FormatBytes(item.DownloadedBytes)),
            DownloadStatus.Merging => LocalizationManager.Get("Loc_St_Merging", "Merging segments..."),
            DownloadStatus.Completed => LocalizationManager.Get("Loc_St_Complete", "Complete"),
            DownloadStatus.Error => LocalizationManager.Format("Loc_St_Error", item.LastError ?? LocalizationManager.Get("Loc_St_Failed", "Failed")),
            _ => item.Status.ToString()
        };
    }
}