using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using IdmClone.App.Helpers;
using IdmClone.Core.Models;

namespace IdmClone.App.Models;

public sealed class DownloadRowViewModel : INotifyPropertyChanged
{
    public DownloadItem Item { get; }

    public string Id => Item.Id;
    public string FileName => Item.FileName;
    public string QueueName => Item.QueueName;
    public string ShortQueueText => Item.Status == DownloadStatus.Completed
        ? string.Empty
        : string.Equals(Item.QueueName, DownloadQueue.MainQueueName, StringComparison.OrdinalIgnoreCase)
            ? "1"
            : (Item.QueueName.Length > 6 ? Item.QueueName[..6] : Item.QueueName);
    public DownloadCategory Category => Item.Category;
    public DownloadStatus Status => Item.Status;
    public string SizeText => FormatHelper.FormatBytes(Item.TotalBytes ?? (Item.Status == DownloadStatus.Completed ? Item.DownloadedBytes : null));
    public string StatusText => FormatHelper.FormatStatus(Item);
    public double ProgressPercent => Item.Status == DownloadStatus.Completed ? 100.0 : Item.ProgressPercent;
    public bool IsProgressVisible => Item.Status is DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Merging;
    public bool IsActiveDownloading => Item.Status == DownloadStatus.Downloading;
    public bool IsIndeterminate => Item.Status is DownloadStatus.Connecting or DownloadStatus.Merging || (Item.Status == DownloadStatus.Downloading && Item.TotalBytes is null or <= 0);
    public bool IsPaused => Item.Status == DownloadStatus.Paused;
    public bool IsError => Item.Status == DownloadStatus.Error;
    public Visibility ProgressBarVisibility => IsProgressVisible ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StatusPlainVisibility => IsProgressVisible ? Visibility.Collapsed : Visibility.Visible;
    public string TimeLeftText => Item.Status == DownloadStatus.Downloading ? FormatHelper.FormatEta(Item.EtaSeconds) : string.Empty;
    public string TransferRateText => Item.Status == DownloadStatus.Downloading ? FormatHelper.FormatSpeed(Item.CurrentSpeedBytesPerSec) : string.Empty;
    public string LastTryText => (Item.LastTryAt ?? Item.CreatedAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string Description => Item.Description;

    public DownloadRowViewModel(DownloadItem item)
    {
        Item = item;
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(QueueName));
        OnPropertyChanged(nameof(ShortQueueText));
        OnPropertyChanged(nameof(Category));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(IsProgressVisible));
        OnPropertyChanged(nameof(IsActiveDownloading));
        OnPropertyChanged(nameof(IsIndeterminate));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(IsError));
        OnPropertyChanged(nameof(ProgressBarVisibility));
        OnPropertyChanged(nameof(StatusPlainVisibility));
        OnPropertyChanged(nameof(TimeLeftText));
        OnPropertyChanged(nameof(TransferRateText));
        OnPropertyChanged(nameof(LastTryText));
        OnPropertyChanged(nameof(Description));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
