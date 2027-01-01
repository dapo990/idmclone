using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Themes;
using IdmClone.Core.Manager;
using IdmClone.Core.Models;

namespace IdmClone.App.Views;

public partial class DownloadProgressWindow : Window
{
    public sealed class SegmentRow : INotifyPropertyChanged
    {
        private string _downloadedText = string.Empty;
        private string _infoText = string.Empty;

        public int Index { get; init; }

        public string DownloadedText
        {
            get => _downloadedText;
            set
            {
                if (_downloadedText != value)
                {
                    _downloadedText = value;
                    OnPropertyChanged();
                }
            }
        }

        public string InfoText
        {
            get => _infoText;
            set
            {
                if (_infoText != value)
                {
                    _infoText = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private sealed class PowerActionOption
    {
        public required CompletionPowerAction Action { get; init; }
        public required string Label { get; init; }
    }

    private readonly DownloadManager _manager;
    private readonly string _downloadId;
    private readonly DispatcherTimer _refreshTimer;
    private readonly ObservableCollection<SegmentRow> _segmentRows = new();
    private Storyboard? _arrowStoryboard;
    private bool _arrowAnimating;
    private bool _loadingCompletionOptions;
    private bool _detailsExpanded = true;
    private double _expandedHeight = 558;

    public string DownloadId => _downloadId;

    public DownloadProgressWindow(DownloadManager manager, string downloadId)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);

        _manager = manager;
        _downloadId = downloadId;
        SegmentsGrid.ItemsSource = _segmentRows;

        var item = _manager.GetDownload(downloadId);
        if (item?.SpeedLimitBytesPerSec is > 0)
        {
            UseLimiterCheck.IsChecked = true;
            SpeedLimitKbBox.Text = (item.SpeedLimitBytesPerSec.Value / 1024).ToString();
        }

        LoadCompletionOptionsFromSettings(_manager.Settings, item);
        InitArrowAnimation();

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(200)
        };
        _refreshTimer.Tick += (_, _) => RefreshUi();
        _refreshTimer.Start();

        _manager.SettingsChanged += OnManagerSettingsChanged;
        LocalizationManager.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) =>
        {
            _manager.SettingsChanged -= OnManagerSettingsChanged;
            LocalizationManager.LanguageChanged -= OnLanguageChanged;
            _refreshTimer.Stop();
            _arrowStoryboard?.Stop();
        };
        RefreshUi();
    }

    private void OnManagerSettingsChanged(AppSettings updated)
    {
        Dispatcher.BeginInvoke(() => LoadCompletionOptionsFromSettings(updated, null));
    }

    private void InitArrowAnimation()
    {
        var anim = new DoubleAnimation(-2.0, 2.0, TimeSpan.FromMilliseconds(480))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(anim, ArrowTranslate);
        Storyboard.SetTargetProperty(anim, new PropertyPath(System.Windows.Media.TranslateTransform.YProperty));
        _arrowStoryboard = new Storyboard();
        _arrowStoryboard.Children.Add(anim);
    }

    private void OnLanguageChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            PopulatePowerActionCombo();
            UpdateDetailsButtonText();
            RefreshUi();
        });
    }

    private void PopulatePowerActionCombo(CompletionPowerAction? overrideSelected = null)
    {
        var current = overrideSelected ?? (PowerActionCombo.SelectedValue is CompletionPowerAction a
            ? a
            : CompletionPowerAction.Shutdown);
        bool prevLoading = _loadingCompletionOptions;
        _loadingCompletionOptions = true;
        try
        {
            PowerActionCombo.ItemsSource = new[]
            {
                new PowerActionOption { Action = CompletionPowerAction.Shutdown, Label = LocalizationManager.Get("Loc_Power_Shutdown", "Shut down") },
                new PowerActionOption { Action = CompletionPowerAction.Sleep, Label = LocalizationManager.Get("Loc_Power_Sleep", "Sleep") },
                new PowerActionOption { Action = CompletionPowerAction.Hibernate, Label = LocalizationManager.Get("Loc_Power_Hibernate", "Hibernate") },
                new PowerActionOption { Action = CompletionPowerAction.Restart, Label = LocalizationManager.Get("Loc_Power_Restart", "Restart") },
                new PowerActionOption { Action = CompletionPowerAction.Lock, Label = LocalizationManager.Get("Loc_Power_Lock", "Lock PC") }
            };
            PowerActionCombo.SelectedValue = current is CompletionPowerAction.None or CompletionPowerAction.ExitApp
                ? CompletionPowerAction.Shutdown
                : current;
        }
        finally
        {
            _loadingCompletionOptions = prevLoading;
        }
    }

    private void LoadCompletionOptionsFromSettings(AppSettings s, DownloadItem? item)
    {
        _loadingCompletionOptions = true;
        try
        {
            CompletionPowerAction itemExplicitPower = item?.PowerActionOnComplete is not null and not CompletionPowerAction.None
                ? item.PowerActionOnComplete
                : s.PreferredPowerAction;
            PopulatePowerActionCombo(itemExplicitPower);

            ShowCompleteWhenDoneCheck.IsChecked = s.ShowCompleteDialog;
            OpenFolderWhenDoneCheck.IsChecked = s.OpenFolderOnComplete || (item?.OpenFolderOnComplete == true);
            OpenFileWhenDoneCheck.IsChecked = s.OpenFileOnComplete || (item?.OpenFileOnComplete == true);
            ExitWhenDoneCheck.IsChecked = s.ExitAppOnComplete || (item?.ExitAppOnComplete == true);

            bool hasPower = s.PowerActionOnCompleteEnabled ||
                            (item != null && item.PowerActionOnComplete is not CompletionPowerAction.None and not CompletionPowerAction.ExitApp);
            PowerActionCheck.IsChecked = hasPower;
            WaitAllDownloadsCheck.IsChecked = s.WaitForAllDownloadsBeforePowerAction;
            ForcePowerCheck.IsChecked = s.ForcePowerAction || (item?.ForcePowerAction == true);

            UpdateCompletionControlsEnabled();
        }
        finally
        {
            _loadingCompletionOptions = false;
        }
    }

    private void UpdateCompletionControlsEnabled()
    {
        bool powerChecked = PowerActionCheck.IsChecked == true;
        bool exitChecked = ExitWhenDoneCheck.IsChecked == true;
        PowerActionCombo.IsEnabled = powerChecked;
        ForcePowerCheck.IsEnabled = powerChecked;
        WaitAllDownloadsCheck.IsEnabled = powerChecked || exitChecked;
    }

    private void CompletionOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _loadingCompletionOptions)
            return;
        SyncCompletionOptionsToItem();
    }

    private void PowerActionCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _loadingCompletionOptions)
            return;
        SyncCompletionOptionsToItem();
    }

    private void SyncCompletionOptionsToItem()
    {
        UpdateCompletionControlsEnabled();
        bool showComplete = ShowCompleteWhenDoneCheck.IsChecked == true;
        bool openFolder = OpenFolderWhenDoneCheck.IsChecked == true;
        bool openFile = OpenFileWhenDoneCheck.IsChecked == true;
        bool exitDone = ExitWhenDoneCheck.IsChecked == true;
        bool powerEnabled = PowerActionCheck.IsChecked == true;
        CompletionPowerAction selectedPower = PowerActionCombo.SelectedValue is CompletionPowerAction a
            ? a
            : CompletionPowerAction.Shutdown;
        bool waitAll = WaitAllDownloadsCheck.IsChecked == true;
        bool forcePower = ForcePowerCheck.IsChecked == true;

        _manager.UpdateCompletionSettings(s =>
        {
            s.ShowCompleteDialog = showComplete;
            s.OpenFolderOnComplete = openFolder;
            s.OpenFileOnComplete = openFile;
            s.ExitAppOnComplete = exitDone;
            s.PowerActionOnCompleteEnabled = powerEnabled;
            s.PreferredPowerAction = selectedPower;
            s.WaitForAllDownloadsBeforePowerAction = waitAll;
            s.ForcePowerAction = forcePower;
        });
    }

    private void UpdateDetailsButtonText()
    {
        ToggleDetailsBtn.Content = _detailsExpanded
            ? LocalizationManager.Get("Loc_Prog_HideDetails", "<< Hide details")
            : LocalizationManager.Get("Loc_Prog_ShowDetails", "Show details >>");
    }

    private void ToggleDetailsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_detailsExpanded)
        {
            _expandedHeight = Math.Max(360, ActualHeight);
            _detailsExpanded = false;
            DetailsPanel.Visibility = Visibility.Collapsed;
            MinHeight = 235;
            SizeToContent = SizeToContent.Height;
        }
        else
        {
            _detailsExpanded = true;
            DetailsPanel.Visibility = Visibility.Visible;
            SizeToContent = SizeToContent.Manual;
            MinHeight = 360;
            Height = _expandedHeight;
        }
        UpdateDetailsButtonText();
    }

    public void RefreshUi()
    {
        var item = _manager.GetDownload(_downloadId);
        if (item == null)
        {
            Close();
            return;
        }

        bool isDownloading = item.Status == DownloadStatus.Downloading;
        bool isConnecting = item.Status == DownloadStatus.Connecting;
        bool isMerging = item.Status == DownloadStatus.Merging;
        bool isPaused = item.Status == DownloadStatus.Paused;
        bool isError = item.Status == DownloadStatus.Error;
        bool isActive = isDownloading || isConnecting || isMerging;

        string pct = item.TotalBytes is > 0 ? $"{FormatHelper.DisplayProgressPercent(item, 99.9):F1}% " : string.Empty;
        Title = $"{pct}{item.FileName}";
        UrlText.Text = item.Url;
        StatusText.Text = isDownloading
            ? LocalizationManager.Get("Loc_Prog_ReceivingData", "Receiving data...")
            : FormatHelper.FormatStatus(item);
        FileSizeText.Text = FormatHelper.FormatBytes(item.TotalBytes);
        DownloadedText.Text = item.TotalBytes is > 0
            ? $"{FormatHelper.FormatBytes(item.DownloadedBytes)} ({FormatHelper.DisplayProgressPercent(item, 99.99):F2} %)"
            : FormatHelper.FormatBytes(item.DownloadedBytes);

        OverallProgressBar.Value = item.Status == DownloadStatus.Completed ? 100 : item.ProgressPercent;
        OverallProgressBar.Text = null;
        OverallProgressBar.IsActive = isDownloading;
        OverallProgressBar.IsIndeterminate = isConnecting || isMerging || (isDownloading && item.TotalBytes is null or <= 0);
        OverallProgressBar.IsPaused = isPaused;
        OverallProgressBar.IsError = isError;

        // Animated header arrow (only start/stop on state transition to avoid 200ms reset)
        if (_arrowStoryboard != null && isActive != _arrowAnimating)
        {
            _arrowAnimating = isActive;
            if (isActive)
                _arrowStoryboard.Begin(this, isControllable: true);
            else
                _arrowStoryboard.Stop(this);
        }

        SpeedText.Text = isDownloading
            ? (FormatHelper.FormatSpeed(item.CurrentSpeedBytesPerSec) is { Length: > 0 } s ? s : "0 B/sec")
            : "-";
        EtaText.Text = isDownloading
            ? (FormatHelper.FormatEta(item.EtaSeconds) is { Length: > 0 } e ? e : LocalizationManager.Get("Loc_Prog_Calculating", "Calculating..."))
            : "-";
        ResumeText.Text = item.SupportsRange
            ? LocalizationManager.Get("Loc_Prog_Yes", "Yes")
            : LocalizationManager.Get("Loc_Prog_No", "No");

        List<DownloadSegment> snapshot;
        lock (item.Segments)
        {
            snapshot = item.Segments.Select(s => s.Clone()).ToList();
        }

        SegmentBar.TotalBytes = item.TotalBytes;
        SegmentBar.IsCompleted = item.Status == DownloadStatus.Completed;
        SegmentBar.IsAnimating = isDownloading || isConnecting;
        SegmentBar.IsMerging = isMerging;
        SegmentBar.Segments = snapshot;
        SegmentBar.InvalidateVisual();

        if (_detailsExpanded)
        {
            UpdateSegmentRowsInPlace(snapshot);
        }

        PauseResumeBtn.Content = isActive
            ? LocalizationManager.Get("Loc_Prog_Pause", "Pause")
            : LocalizationManager.Get("Loc_Prog_Resume", "Resume");
        PauseResumeBtn.IsEnabled = item.Status != DownloadStatus.Completed && !isMerging;

        if (item.Status == DownloadStatus.Completed)
        {
            _refreshTimer.Stop();
            Close();
        }
    }

    private void UpdateSegmentRowsInPlace(List<DownloadSegment> snapshot)
    {
        for (int i = 0; i < snapshot.Count; i++)
        {
            var s = snapshot[i];
            string dlText = FormatHelper.FormatBytes(s.DownloadedBytes);
            string infoText = s.Status switch
            {
                SegmentStatus.Receiving => LocalizationManager.Format("Loc_Prog_SegReceiving", FormatHelper.FormatSpeed(s.CurrentSpeedBytesPerSec)),
                SegmentStatus.Connecting => LocalizationManager.Get("Loc_Prog_SegConnecting", "Connecting..."),
                SegmentStatus.Completed => LocalizationManager.Get("Loc_Prog_SegCompleted", "Completed"),
                SegmentStatus.Paused => LocalizationManager.Get("Loc_Prog_SegPaused", "Paused"),
                SegmentStatus.Error => LocalizationManager.Format("Loc_St_Error", s.LastError ?? string.Empty),
                _ => LocalizationManager.Get("Loc_Prog_SegQueued", "Queued")
            };

            if (i < _segmentRows.Count)
            {
                _segmentRows[i].DownloadedText = dlText;
                _segmentRows[i].InfoText = infoText;
            }
            else
            {
                _segmentRows.Add(new SegmentRow
                {
                    Index = s.Index + 1,
                    DownloadedText = dlText,
                    InfoText = infoText
                });
            }
        }

        while (_segmentRows.Count > snapshot.Count)
        {
            _segmentRows.RemoveAt(_segmentRows.Count - 1);
        }
    }

    private void ApplySpeedLimit_Click(object sender, RoutedEventArgs e)
    {
        if (UseLimiterCheck.IsChecked != true)
        {
            _manager.UpdateSpeedLimit(_downloadId, null);
            return;
        }

        if (long.TryParse(SpeedLimitKbBox.Text.Trim(), out long kb) && kb > 0)
        {
            _manager.UpdateSpeedLimit(_downloadId, kb * 1024);
        }
        else
        {
            System.Windows.MessageBox.Show(this, "Enter a valid positive number of KB/s.", "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void HideBtn_Click(object sender, RoutedEventArgs e) => Close();

    private async void PauseResumeBtn_Click(object sender, RoutedEventArgs e)
    {
        var item = _manager.GetDownload(_downloadId);
        if (item == null)
            return;

        if (item.Status is DownloadStatus.Downloading or DownloadStatus.Connecting)
        {
            await _manager.PauseDownloadAsync(_downloadId);
        }
        else
        {
            _manager.StartDownload(_downloadId);
        }
        RefreshUi();
    }

    private async void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        await _manager.PauseDownloadAsync(_downloadId);
        Close();
    }
}
