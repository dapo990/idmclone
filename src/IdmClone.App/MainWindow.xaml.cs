using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Models;
using IdmClone.App.Themes;
using IdmClone.App.Views;
using IdmClone.Core.Bridge;
using IdmClone.Core.Manager;
using IdmClone.Core.Models;
using IdmClone.Core.Update;

namespace IdmClone.App;

public partial class MainWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly LocalBridgeServer _bridgeServer;
    private readonly ObservableCollection<DownloadRowViewModel> _visibleRows = new();
    private readonly Dictionary<string, DownloadRowViewModel> _allRowMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DownloadProgressWindow> _progressWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.NotifyIcon _trayIcon;
    private readonly DispatcherTimer _statusTimer;

    private string _activeFilter = "All";
    private string _selectedQueueName = DownloadQueue.MainQueueName;
    private bool _allowRealClose;
    private CompletionPowerAction _globalCompletionAction = CompletionPowerAction.None;
    private bool _globalForcePowerAction;
    private bool _countdownOpen;
    private UpdateCheckResult? _pendingUpdateResult;
    private bool _startupUpdateCheckRan;

    public MainWindow(DownloadManager manager, LocalBridgeServer bridgeServer)
    {
        InitializeComponent();
        _manager = manager;
        _bridgeServer = bridgeServer;

        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);
        RestoreWindowPlacement();

        DownloadsGrid.ItemsSource = _visibleRows;

        foreach (var item in _manager.GetAllDownloads())
        {
            _allRowMap[item.Id] = new DownloadRowViewModel(item);
        }

        _manager.DownloadAdded += OnManagerDownloadAdded;
        _manager.DownloadUpdated += OnManagerDownloadUpdated;
        _manager.DownloadCompleted += OnManagerDownloadCompleted;
        _manager.DownloadRemoved += OnManagerDownloadRemoved;
        _manager.QueuesChanged += OnManagerQueuesChanged;
        _manager.QueueCompletedWithAction += OnQueueCompletedWithAction;
        _manager.SettingsChanged += OnManagerSettingsChanged;
        _bridgeServer.CaptureReceived += OnBridgeCaptureReceived;
        LocalizationManager.LanguageChanged += OnLanguageChanged;

        _globalCompletionAction = _manager.Settings.EffectiveCompletionPowerAction;
        _globalForcePowerAction = _manager.Settings.ForcePowerAction;

        _trayIcon = CreateTrayIcon();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _statusTimer.Tick += (_, _) => UpdateStatusBarAndTreeCounts();
        _statusTimer.Start();

        RebuildQueueTreeNodes();
        UpdateGlobalPowerMenuChecks();
        ApplyFilter();
        UpdateStatusBarAndTreeCounts();

        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupUpdateCheckRan)
            return;
        _startupUpdateCheckRan = true;

        var settings = _manager.Settings;
        if (!settings.AutoCheckUpdates)
            return;

        try
        {
            await Task.Delay(2000);
            string currentVer = GitHubUpdateService.GetCurrentAppVersion(typeof(App).Assembly);
            using var service = new GitHubUpdateService();
            var result = await service.CheckForUpdateAsync(GitHubUpdateService.DefaultGitHubRepo, currentVer);

            if (result.Status is UpdateCheckStatus.UpToDate or UpdateCheckStatus.UpdateAvailable)
            {
                var s = _manager.Settings;
                s.LastUpdateCheckUtc = result.CheckedAtUtc;
                _manager.SaveSettings(s);
            }

            if (result.Status == UpdateCheckStatus.UpdateAvailable && result.LatestRelease != null)
            {
                string skipped = _manager.Settings.SkippedUpdateVersion;
                if (!string.IsNullOrWhiteSpace(skipped) &&
                    skipped.Equals(result.LatestRelease.Version, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _pendingUpdateResult = result;
                RefreshUpdateBannerText();
                UpdateBanner.Visibility = Visibility.Visible;

                try
                {
                    _trayIcon.ShowBalloonTip(
                        5000,
                        LocalizationManager.Get("Loc_Upd_TrayTitle", "IDM Clone Update Available"),
                        string.Format(
                            LocalizationManager.Get("Loc_Upd_TrayBody", "Version v{0} is available. Open IDM Clone to view details and update."),
                            result.LatestRelease.Version),
                        System.Windows.Forms.ToolTipIcon.Info);
                }
                catch
                {
                }
            }
        }
        catch
        {
            // Silent background check: ignore transient network errors on startup
        }
    }

    private void RefreshUpdateBannerText()
    {
        if (_pendingUpdateResult?.LatestRelease == null)
            return;

        UpdateBannerText.Text = string.Format(
            LocalizationManager.Get("Loc_Upd_BannerText", "New update available: IDM Clone v{0} (current: v{1})"),
            _pendingUpdateResult.LatestRelease.Version,
            _pendingUpdateResult.CurrentVersion);
    }

    private void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new UpdateWindow(_manager, initialResult: null, requestAppExit: ExitInternalAsync)
        {
            Owner = this
        };
        dlg.ShowDialog();
        if (dlg.SkippedThisVersion)
        {
            UpdateBanner.Visibility = Visibility.Collapsed;
            _pendingUpdateResult = null;
        }
    }

    private void OpenPendingUpdate_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new UpdateWindow(_manager, initialResult: _pendingUpdateResult, requestAppExit: ExitInternalAsync)
        {
            Owner = this
        };
        dlg.ShowDialog();
        if (dlg.SkippedThisVersion)
        {
            UpdateBanner.Visibility = Visibility.Collapsed;
            _pendingUpdateResult = null;
        }
    }

    private void DismissUpdateBanner_Click(object sender, RoutedEventArgs e)
    {
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    private void OnManagerSettingsChanged(AppSettings updated)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _globalCompletionAction = updated.EffectiveCompletionPowerAction;
            _globalForcePowerAction = updated.ForcePowerAction;
            UpdateGlobalPowerMenuChecks();
            UpdateStatusBarAndTreeCounts();
        });
    }

    private void RestoreWindowPlacement()
    {
        var s = _manager.Settings;
        var workArea = SystemParameters.WorkArea;

        double w = Math.Clamp(s.MainWindowWidth, MinWidth, workArea.Width);
        double h = Math.Clamp(s.MainWindowHeight, MinHeight, workArea.Height);
        Width = w;
        Height = h;

        if (s.MainWindowLeft.HasValue && s.MainWindowTop.HasValue)
        {
            double left = s.MainWindowLeft.Value;
            double top = s.MainWindowTop.Value;
            if (left >= workArea.Left - 50 && left + 120 <= workArea.Right &&
                top >= workArea.Top - 20 && top + 120 <= workArea.Bottom)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = left;
                Top = top;
            }
        }

        if (s.SidebarWidth is >= 150 and <= 380)
        {
            SidebarCol.Width = new GridLength(s.SidebarWidth);
        }

        if (s.MainWindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void SaveWindowPlacement()
    {
        var s = _manager.Settings;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (bounds.Width >= MinWidth && bounds.Height >= MinHeight)
        {
            s.MainWindowWidth = bounds.Width;
            s.MainWindowHeight = bounds.Height;
            s.MainWindowLeft = bounds.Left;
            s.MainWindowTop = bounds.Top;
        }
        s.MainWindowMaximized = WindowState == WindowState.Maximized;
        s.SidebarWidth = SidebarCol.Width.Value;
        _manager.SaveSettings(s);
    }

    private System.Windows.Forms.NotifyIcon CreateTrayIcon()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Opening += (_, _) => PopulateTrayMenu(menu);

        var icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = WindowAppearanceHelper.LoadTrayIcon(),
            Text = "IDM Clone",
            Visible = true,
            ContextMenuStrip = menu
        };
        PopulateTrayMenu(menu);
        icon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowFromTray);
        return icon;
    }

    private void RebuildTrayMenu(System.Windows.Forms.NotifyIcon icon)
    {
        if (icon.ContextMenuStrip != null)
        {
            PopulateTrayMenu(icon.ContextMenuStrip);
        }
    }

    private void PopulateTrayMenu(System.Windows.Forms.ContextMenuStrip menu)
    {
        menu.Items.Clear();

        var showItem = new System.Windows.Forms.ToolStripMenuItem(
            LocalizationManager.Get("Loc_Tray_Show", "Show IDM Clone"),
            null,
            (_, _) => Dispatcher.Invoke(ShowFromTray));
        showItem.Font = new System.Drawing.Font(showItem.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add(showItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        var activeItems = _allRowMap.Values
            .Select(v => v.Item)
            .Where(i => i.Status is DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Merging)
            .OrderByDescending(i => i.CreatedAt)
            .ToList();

        if (activeItems.Count == 0)
        {
            menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem(
                LocalizationManager.Get("Loc_Tray_NoActive", "No active downloads"))
            {
                Enabled = false
            });
        }
        else
        {
            foreach (var active in activeItems)
            {
                string id = active.Id;
                string label = FormatTrayDownloadLabel(active);
                menu.Items.Add(label, null, (_, _) => Dispatcher.Invoke(() => ShowProgressWindow(id)));
            }

            if (activeItems.Count >= 2)
            {
                var activeIds = activeItems.Select(a => a.Id).ToList();
                menu.Items.Add(
                    LocalizationManager.Format("Loc_Tray_ShowAllProgress", activeItems.Count),
                    null,
                    (_, _) => Dispatcher.Invoke(() =>
                    {
                        foreach (string id in activeIds)
                            ShowProgressWindow(id);
                    }));
            }
        }

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(
            LocalizationManager.Get("Loc_Menu_Scheduler", "Scheduler...").Replace("_", string.Empty),
            null,
            (_, _) => Dispatcher.Invoke(OpenSchedulerWindow));

        var powerSubMenu = new System.Windows.Forms.ToolStripMenuItem(
            LocalizationManager.Get("Loc_Menu_OnComplete", "When Done").Replace("_", string.Empty));
        foreach (CompletionPowerAction act in Enum.GetValues<CompletionPowerAction>())
        {
            CompletionPowerAction capturedAct = act;
            var actItem = new System.Windows.Forms.ToolStripMenuItem(GetLocalizedPowerActionName(capturedAct))
            {
                Checked = _globalCompletionAction == capturedAct
            };
            actItem.Click += (_, _) => Dispatcher.Invoke(() => SetGlobalCompletionAction(capturedAct));
            powerSubMenu.DropDownItems.Add(actItem);
            if (act == CompletionPowerAction.ExitApp)
                powerSubMenu.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
        }
        menu.Items.Add(powerSubMenu);

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem(
            LocalizationManager.Get("Loc_Tray_PauseAll", "Pause All"),
            null,
            (_, _) => _ = _manager.PauseAllAsync())
        {
            Enabled = activeItems.Count > 0
        });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(
            LocalizationManager.Get("Loc_Tray_Exit", "Exit"),
            null,
            (_, _) => Dispatcher.Invoke(() => _ = ExitInternalAsync()));
    }

    private static string FormatTrayDownloadLabel(DownloadItem item)
    {
        string name = item.FileName;
        if (name.Length > 34)
        {
            name = string.Concat(name.AsSpan(0, 31), "...");
        }

        string statusPart = item.TotalBytes is > 0
            ? $"{FormatHelper.DisplayProgressPercent(item, 99.9):F1}%"
            : FormatHelper.FormatStatus(item);
        string speed = item.Status == DownloadStatus.Downloading
            ? FormatHelper.FormatSpeed(item.CurrentSpeedBytesPerSec)
            : string.Empty;
        string speedPart = string.IsNullOrEmpty(speed) ? string.Empty : $" ({speed})";
        return $"{statusPart} \u2014 {name}{speedPart}";
    }

    internal IReadOnlyList<string> GetTrayMenuPreviewItems()
    {
        using var menu = new System.Windows.Forms.ContextMenuStrip();
        PopulateTrayMenu(menu);
        return menu.Items
            .OfType<System.Windows.Forms.ToolStripMenuItem>()
            .Select(i => i.Text ?? string.Empty)
            .ToList();
    }

    private void OnLanguageChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            RebuildTrayMenu(_trayIcon);
            foreach (var vm in _allRowMap.Values)
                vm.Refresh();
            UpdateStatusBarAndTreeCounts();
            RefreshUpdateBannerText();
        });
    }

    public void HideToTray()
    {
        Hide();
        ShowInTaskbar = false;
    }

    public void ShowFromTray()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = _manager.Settings.MainWindowMaximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        SaveWindowPlacement();

        if (!_allowRealClose)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        LocalizationManager.LanguageChanged -= OnLanguageChanged;
        _manager.QueuesChanged -= OnManagerQueuesChanged;
        _manager.QueueCompletedWithAction -= OnQueueCompletedWithAction;
        _statusTimer.Stop();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        base.OnClosing(e);
    }

    private void OnManagerDownloadAdded(DownloadItem item)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var vm = new DownloadRowViewModel(item);
            _allRowMap[item.Id] = vm;
            ApplyFilter();
            UpdateStatusBarAndTreeCounts();

            if (item.Status is DownloadStatus.Connecting or DownloadStatus.Downloading)
            {
                ShowProgressWindow(item.Id);
            }
        });
    }

    private void OnManagerDownloadUpdated(DownloadItem item)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_allRowMap.TryGetValue(item.Id, out var vm))
            {
                vm.Refresh();
            }
        });
    }

    private void OnManagerDownloadCompleted(DownloadItem item)
    {
        Dispatcher.BeginInvoke(async () =>
        {
            if (_allRowMap.TryGetValue(item.Id, out var vm))
            {
                vm.Refresh();
            }

            bool shouldOpenFolder = item.OpenFolderOnComplete || _manager.Settings.OpenFolderOnComplete;
            bool shouldOpenFile = item.OpenFileOnComplete || _manager.Settings.OpenFileOnComplete;

            if (shouldOpenFolder && File.Exists(item.FullPath))
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.FullPath}\"") { UseShellExecute = true }); } catch { }
            }

            if (shouldOpenFile && File.Exists(item.FullPath))
            {
                try { Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true }); } catch { }
            }

            CompletionPowerAction effectiveAction = item.PowerActionOnComplete != CompletionPowerAction.None
                ? item.PowerActionOnComplete
                : item.ExitAppOnComplete
                    ? CompletionPowerAction.ExitApp
                    : _globalCompletionAction;
            bool effectiveForce = item.ForcePowerAction || _globalForcePowerAction || _manager.Settings.ForcePowerAction;

            if (effectiveAction != CompletionPowerAction.None && !_countdownOpen)
            {
                bool shouldWait = item.WaitForAllDownloadsBeforePowerAction || _manager.Settings.WaitForAllDownloadsBeforePowerAction;
                bool anyOthersPending = _allRowMap.Values
                    .Select(v => v.Item)
                    .Any(i => !string.Equals(i.Id, item.Id, StringComparison.OrdinalIgnoreCase) &&
                              (i.Status is DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Merging ||
                               (_manager.IsQueueRunning && i.Status == DownloadStatus.Queued)));

                if (shouldWait && anyOthersPending)
                {
                    if (_globalCompletionAction == CompletionPowerAction.None)
                    {
                        _globalCompletionAction = effectiveAction;
                        _globalForcePowerAction = effectiveForce;
                        UpdateGlobalPowerMenuChecks();
                    }
                    item.PowerActionOnComplete = CompletionPowerAction.None;
                    item.ExitAppOnComplete = false;
                    UpdateStatusBarAndTreeCounts();
                    return;
                }

                // Clear armed power/exit state before showing confirmation so completion/next boot doesn't re-trigger
                item.PowerActionOnComplete = CompletionPowerAction.None;
                item.ExitAppOnComplete = false;
                _globalCompletionAction = CompletionPowerAction.None;
                _globalForcePowerAction = false;
                _manager.UpdateCompletionSettings(s =>
                {
                    s.PowerActionOnCompleteEnabled = false;
                    s.ExitAppOnComplete = false;
                });
                UpdateGlobalPowerMenuChecks();
                UpdateStatusBarAndTreeCounts();

                _countdownOpen = true;
                try
                {
                    await ExecutePowerCountdownAsync(effectiveAction, effectiveForce);
                }
                finally
                {
                    _countdownOpen = false;
                }
                return;
            }

            if (_manager.Settings.ShowCompleteDialog && IsVisible)
            {
                var dlg = new DownloadCompleteWindow(item) { Owner = this };
                dlg.Show();
            }
        });
    }

    private void OnManagerQueuesChanged() => Dispatcher.BeginInvoke(() =>
    {
        RebuildQueueTreeNodes();
        UpdateStatusBarAndTreeCounts();
    });

    private void OnQueueCompletedWithAction(DownloadQueue queue, CompletionPowerAction action, bool force)
    {
        Dispatcher.BeginInvoke(async () =>
        {
            if (_countdownOpen || action == CompletionPowerAction.None)
                return;

            _countdownOpen = true;
            try
            {
                await ExecutePowerCountdownAsync(action, force);
            }
            finally
            {
                _countdownOpen = false;
            }
        });
    }

    private async Task ExecutePowerCountdownAsync(CompletionPowerAction effectiveAction, bool effectiveForce)
    {
        var countdown = new PowerActionCountdownWindow(effectiveAction, GetLocalizedPowerActionName(effectiveAction), countdownSeconds: 30);
        if (IsVisible)
            countdown.Owner = this;

        if (countdown.ShowDialog() == true && countdown.Confirmed)
        {
            if (effectiveAction == CompletionPowerAction.ExitApp)
            {
                if (!App.DryRunPower)
                    await ExitInternalAsync();
            }
            else
            {
                if (!App.DryRunPower)
                    await _manager.ShutdownAsync();
                PowerActionRunner.Execute(effectiveAction, effectiveForce, dryRun: App.DryRunPower);
            }
        }
    }

    private void OnManagerDownloadRemoved(string id)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _allRowMap.Remove(id);
            ApplyFilter();
            UpdateStatusBarAndTreeCounts();
        });
    }

    private void OnBridgeCaptureReceived(CaptureRequest capture)
    {
        Dispatcher.BeginInvoke(async () =>
        {
            if (capture.AutoStart)
            {
                CompletionPowerAction powerAction = PowerActionRunner.Parse(capture.OnCompleteAction);
                try
                {
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (!string.IsNullOrWhiteSpace(capture.Referrer)) headers["Referer"] = capture.Referrer;
                    if (!string.IsNullOrWhiteSpace(capture.UserAgent)) headers["User-Agent"] = capture.UserAgent;
                    if (!string.IsNullOrWhiteSpace(capture.Cookies)) headers["Cookie"] = capture.Cookies;

                    var probe = await _manager.ProbeAsync(capture.Url, headers, capture.FileName);
                    var added = await _manager.AddDownloadAsync(
                        capture.Url,
                        probe.FileName,
                        capture.SaveDirectory ?? _manager.Settings.DefaultSaveDirectory,
                        probe.Category,
                        probe.TotalBytes,
                        probe.SupportsRange,
                        capture.MaxConnections ?? _manager.Settings.DefaultMaxConnections,
                        headers,
                        capture.PageTitle,
                        probe.MediaType,
                        startImmediately: true,
                        powerActionOnComplete: powerAction);
                    ShowProgressWindow(added.Id);
                    return;
                }
                catch
                {
                    var fallbackAdded = await _manager.AddDownloadAsync(
                        capture.Url,
                        capture.FileName,
                        capture.SaveDirectory ?? _manager.Settings.DefaultSaveDirectory,
                        maxConnections: capture.MaxConnections ?? _manager.Settings.DefaultMaxConnections,
                        description: capture.PageTitle,
                        mediaType: capture.MediaType,
                        startImmediately: true,
                        powerActionOnComplete: powerAction);
                    ShowProgressWindow(fallbackAdded.Id);
                    return;
                }
            }

            ShowDownloadInfoDialog(capture);
        });
    }

    private async void ShowDownloadInfoDialog(CaptureRequest capture)
    {
        var infoDlg = new DownloadInfoWindow(_manager, capture);
        if (IsVisible)
            infoDlg.Owner = this;
        else
            infoDlg.Topmost = true;

        if (infoDlg.ShowDialog() == true)
        {
            var item = await _manager.AddDownloadAsync(
                capture.Url,
                infoDlg.ChosenFileName,
                infoDlg.ChosenSaveDirectory,
                infoDlg.ChosenCategory,
                infoDlg.ProbedTotalBytes,
                infoDlg.ProbedSupportsRange,
                infoDlg.ChosenConnections,
                infoDlg.Headers,
                infoDlg.ChosenDescription,
                infoDlg.ProbedMediaType,
                startImmediately: infoDlg.StartImmediately,
                queueName: infoDlg.ChosenQueueName);

            if (infoDlg.StartImmediately)
            {
                ShowProgressWindow(item.Id);
            }
        }
    }

    private void ShowProgressWindow(string downloadId)
    {
        if (_progressWindows.TryGetValue(downloadId, out var existing))
        {
            if (existing.IsLoaded)
            {
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;
                if (!existing.IsVisible)
                    existing.Show();
                existing.Activate();
                existing.Topmost = true;
                existing.Topmost = false;
                return;
            }
            _progressWindows.Remove(downloadId);
        }

        var win = new DownloadProgressWindow(_manager, downloadId);
        win.Closed += (_, _) => _progressWindows.Remove(downloadId);
        _progressWindows[downloadId] = win;
        win.Show();
        win.Activate();
    }

    private void ApplyFilter()
    {
        var all = _allRowMap.Values.OrderByDescending(v => v.Item.CreatedAt);
        IEnumerable<DownloadRowViewModel> filtered = _activeFilter switch
        {
            "Unfinished" => all.Where(v => v.Status != DownloadStatus.Completed),
            "Finished" => all.Where(v => v.Status == DownloadStatus.Completed),
            "Cat:Compressed" => all.Where(v => v.Category == DownloadCategory.Compressed),
            "Cat:Documents" => all.Where(v => v.Category == DownloadCategory.Documents),
            "Cat:Music" => all.Where(v => v.Category == DownloadCategory.Music),
            "Cat:Programs" => all.Where(v => v.Category == DownloadCategory.Programs),
            "Cat:Video" => all.Where(v => v.Category == DownloadCategory.Video),
            _ when _activeFilter.StartsWith("Queue:", StringComparison.Ordinal) =>
                all.Where(v => string.Equals(v.QueueName, _activeFilter["Queue:".Length..], StringComparison.OrdinalIgnoreCase)),
            _ => all
        };

        var target = filtered.ToList();
        _visibleRows.Clear();
        foreach (var vm in target)
        {
            _visibleRows.Add(vm);
        }
    }

    private void UpdateStatusBarAndTreeCounts()
    {
        var items = _allRowMap.Values.Select(v => v.Item).ToList();
        int activeCount = items.Count(i => i.Status is DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Merging);
        double totalSpeed = items.Where(i => i.Status == DownloadStatus.Downloading).Sum(i => i.CurrentSpeedBytesPerSec);

        StatusTotalText.Text = LocalizationManager.Format("Loc_Sb_Downloads", items.Count);
        StatusActiveText.Text = LocalizationManager.Format("Loc_Sb_Active", activeCount) +
            (_manager.IsQueueRunning ? LocalizationManager.Get("Loc_Sb_QueueOn", " (Queue ON)") : string.Empty);
        StatusSpeedText.Text = LocalizationManager.Format("Loc_Sb_Speed", totalSpeed > 0.5 ? FormatHelper.FormatSpeed(totalSpeed) : "0 B/sec");

        CompletionPowerAction armedAction = _globalCompletionAction;
        if (armedAction == CompletionPowerAction.None)
        {
            var itemWithPower = items.FirstOrDefault(i =>
                (i.Status is DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Merging or DownloadStatus.Queued) &&
                (i.PowerActionOnComplete != CompletionPowerAction.None || i.ExitAppOnComplete));
            if (itemWithPower != null)
            {
                armedAction = itemWithPower.PowerActionOnComplete != CompletionPowerAction.None
                    ? itemWithPower.PowerActionOnComplete
                    : CompletionPowerAction.ExitApp;
            }
        }

        if (armedAction != CompletionPowerAction.None)
        {
            StatusPowerText.Text = LocalizationManager.Format("Loc_Sb_PowerArmed", GetLocalizedPowerActionName(armedAction));
            StatusPowerItem.Visibility = Visibility.Visible;
        }
        else
        {
            StatusPowerItem.Visibility = Visibility.Collapsed;
        }

        TreeAllText.Text = LocalizationManager.Get("Loc_Tree_All", "All Downloads");
        TreeCompressedText.Text = LocalizationManager.Get("Loc_Tree_Compressed", "Compressed");
        TreeDocumentsText.Text = LocalizationManager.Get("Loc_Tree_Documents", "Documents");
        TreeMusicText.Text = LocalizationManager.Get("Loc_Tree_Music", "Music");
        TreeProgramsText.Text = LocalizationManager.Get("Loc_Tree_Programs", "Programs");
        TreeVideoText.Text = LocalizationManager.Get("Loc_Tree_Video", "Video");
        TreeUnfinishedText.Text = LocalizationManager.Get("Loc_Tree_Unfinished", "Unfinished");
        TreeFinishedText.Text = LocalizationManager.Get("Loc_Tree_Finished", "Finished");
        TreeQueuesText.Text = LocalizationManager.Get("Loc_Tree_Queues", "Queues");

        if (activeCount > 0)
        {
            var activeWithSize = items
                .Where(i => i.Status is DownloadStatus.Downloading or DownloadStatus.Merging && i.TotalBytes is > 0)
                .ToList();
            if (activeWithSize.Count > 0)
            {
                long total = activeWithSize.Sum(i => i.TotalBytes!.Value);
                long done = activeWithSize.Sum(i => i.DownloadedBytes);
                MainTaskbarInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Normal;
                MainTaskbarInfo.ProgressValue = total > 0 ? Math.Clamp((double)done / total, 0.0, 1.0) : 0.0;
            }
            else
            {
                MainTaskbarInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Indeterminate;
            }
        }
        else
        {
            MainTaskbarInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.None;
        }
    }

    private void RebuildQueueTreeNodes()
    {
        TreeQueuesNode.Items.Clear();
        foreach (var q in _manager.GetQueues())
        {
            bool running = _manager.IsQueueActive(q.Name);
            string display = q.IsSystemQueue
                ? LocalizationManager.Get("Loc_Tree_MainQueue", q.Name)
                : q.Name;
            if (q.StartAtEnabled)
                display += $" ({q.StartTime})";

            var iconPath = new System.Windows.Shapes.Path
            {
                Data = System.Windows.Media.Geometry.Parse("M4,2 L13,8 L4,14 Z"),
                Width = 11,
                Height = 11,
                Stretch = System.Windows.Media.Stretch.Uniform,
                Margin = new Thickness(0, 0, 6, 0),
                Fill = running
                    ? System.Windows.Media.Brushes.LimeGreen
                    : (System.Windows.Media.Brush)FindResource("IdmGreenBrush")
            };

            var header = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            header.Children.Add(iconPath);
            header.Children.Add(new TextBlock { Text = display });

            TreeQueuesNode.Items.Add(new TreeViewItem
            {
                Tag = $"Queue:{q.Name}",
                Header = header,
                IsSelected = string.Equals(_activeFilter, $"Queue:{q.Name}", StringComparison.Ordinal)
            });
        }
    }

    private List<DownloadRowViewModel> GetSelectedRows() =>
        DownloadsGrid.SelectedItems.OfType<DownloadRowViewModel>().ToList();

    private void CategoryTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is TreeViewItem tvi && tvi.Tag is string tag)
        {
            _activeFilter = tag;
            if (tag.StartsWith("Queue:", StringComparison.Ordinal))
            {
                _selectedQueueName = tag["Queue:".Length..];
            }
            ApplyFilter();
        }
    }

    private void AddUrl_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AddUrlWindow { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            ShowDownloadInfoDialog(new CaptureRequest
            {
                Url = dlg.Url,
                Referrer = dlg.Referer,
                Cookies = dlg.Cookies,
                UserAgent = dlg.UserAgent
            });
        }
    }

    private void ResumeSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in GetSelectedRows())
        {
            if (_manager.StartDownload(row.Id))
                ShowProgressWindow(row.Id);
        }
    }

    private async void StopSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in GetSelectedRows())
        {
            await _manager.PauseDownloadAsync(row.Id);
        }
    }

    private async void StopAll_Click(object sender, RoutedEventArgs e) =>
        await _manager.PauseAllAsync();

    private async void DeleteSelected_Click(object sender, RoutedEventArgs e)
    {
        var rows = GetSelectedRows();
        await PromptAndDeleteRowsAsync(rows, isCompletedCleanup: false, precheckDeleteFile: false);
    }

    private async void DeleteWithFile_Click(object sender, RoutedEventArgs e)
    {
        var rows = GetSelectedRows();
        await PromptAndDeleteRowsAsync(rows, isCompletedCleanup: false, precheckDeleteFile: true);
    }

    private async void DeleteCompleted_Click(object sender, RoutedEventArgs e)
    {
        var completed = _allRowMap.Values.Where(v => v.Status == DownloadStatus.Completed).ToList();
        await PromptAndDeleteRowsAsync(completed, isCompletedCleanup: true, precheckDeleteFile: false);
    }

    private async void DownloadsGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Delete)
        {
            var rows = GetSelectedRows();
            if (rows.Count > 0)
            {
                e.Handled = true;
                await PromptAndDeleteRowsAsync(rows, isCompletedCleanup: false, precheckDeleteFile: false);
            }
        }
    }

    private async Task PromptAndDeleteRowsAsync(
        IReadOnlyList<DownloadRowViewModel> rows,
        bool isCompletedCleanup,
        bool precheckDeleteFile = false)
    {
        if (rows.Count == 0)
            return;

        string prompt;
        string? singleFileName = null;
        if (isCompletedCleanup)
        {
            prompt = LocalizationManager.Format("Loc_Del_PromptCompleted", rows.Count);
            if (rows.Count == 1)
                singleFileName = rows[0].FileName;
        }
        else if (rows.Count == 1)
        {
            prompt = LocalizationManager.Get(
                "Loc_Del_PromptSingle",
                "Are you sure you want to remove the selected download from the list?");
            singleFileName = rows[0].FileName;
        }
        else
        {
            prompt = LocalizationManager.Format("Loc_Del_PromptMultiple", rows.Count);
        }

        var dlg = new DeleteConfirmWindow(prompt, singleFileName, precheckDeleteFile)
        {
            Owner = IsVisible ? this : null
        };

        if (dlg.ShowDialog() != true)
            return;

        bool deleteFile = dlg.DeleteDownloadedFiles;
        foreach (var row in rows)
        {
            await _manager.RemoveDownloadAsync(row.Id, deleteDownloadedFile: deleteFile);
        }
    }

    private void StartQueue_Click(object sender, RoutedEventArgs e)
    {
        _manager.StartQueue(_selectedQueueName);
        UpdateStatusBarAndTreeCounts();
    }

    private async void StopQueue_Click(object sender, RoutedEventArgs e)
    {
        await _manager.StopQueueAsync(_selectedQueueName);
        UpdateStatusBarAndTreeCounts();
    }

    private void Scheduler_Click(object sender, RoutedEventArgs e) => OpenSchedulerWindow();

    internal void OpenSchedulerWindow()
    {
        var dlg = new SchedulerWindow(_manager, _selectedQueueName);
        if (IsVisible)
            dlg.Owner = this;
        dlg.ShowDialog();
    }

    private void BatchDownload_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new BatchDownloadWindow(_manager, _selectedQueueName) { Owner = this };
        dlg.ShowDialog();
    }

    private void DownloadsContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        CtxMoveToQueueMenu.Items.Clear();
        var selected = GetSelectedRows();
        CtxMoveToQueueMenu.IsEnabled = selected.Count > 0;
        if (selected.Count == 0)
            return;

        foreach (var q in _manager.GetQueues())
        {
            string qName = q.Name;
            var mi = new MenuItem { Header = qName };
            mi.Click += (_, _) =>
            {
                foreach (var row in GetSelectedRows())
                    _manager.AssignToQueue(row.Id, qName);
            };
            CtxMoveToQueueMenu.Items.Add(mi);
        }
    }

    private void Options_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OptionsWindow(_manager) { Owner = this };
        dlg.ShowDialog();
    }

    private void OptionsBrowser_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OptionsWindow(_manager, initialTabIndex: 3) { Owner = this };
        dlg.ShowDialog();
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        string next = ThemeManager.IsDark ? "Light" : "Dark";
        ThemeManager.Apply(next);

        var settings = _manager.Settings;
        settings.Theme = next;
        _manager.SaveSettings(settings);
    }

    private void ToggleLanguage_Click(object sender, RoutedEventArgs e)
    {
        string next = string.Equals(LocalizationManager.CurrentLanguage, "vi", StringComparison.OrdinalIgnoreCase)
            ? "en"
            : "vi";
        ApplyLanguage(next);
    }

    private void SetLangVi_Click(object sender, RoutedEventArgs e) => ApplyLanguage("vi");
    private void SetLangEn_Click(object sender, RoutedEventArgs e) => ApplyLanguage("en");

    private void ApplyLanguage(string lang)
    {
        LocalizationManager.Apply(lang);
        var settings = _manager.Settings;
        settings.Language = LocalizationManager.CurrentLanguage;
        _manager.SaveSettings(settings);
    }

    private void SetGlobalPowerAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.Tag is string tag)
        {
            SetGlobalCompletionAction(PowerActionRunner.Parse(tag));
        }
    }

    private void SetGlobalCompletionAction(CompletionPowerAction action)
    {
        _globalCompletionAction = action;
        if (action == CompletionPowerAction.None)
            _globalForcePowerAction = false;

        _manager.UpdateCompletionSettings(s =>
        {
            if (action == CompletionPowerAction.None)
            {
                s.ExitAppOnComplete = false;
                s.PowerActionOnCompleteEnabled = false;
            }
            else if (action == CompletionPowerAction.ExitApp)
            {
                s.ExitAppOnComplete = true;
                s.PowerActionOnCompleteEnabled = false;
            }
            else
            {
                s.PowerActionOnCompleteEnabled = true;
                s.PreferredPowerAction = action;
            }
        });

        UpdateGlobalPowerMenuChecks();
        UpdateStatusBarAndTreeCounts();
    }

    private void UpdateGlobalPowerMenuChecks()
    {
        MenuPowerNone.IsChecked = _globalCompletionAction == CompletionPowerAction.None;
        MenuPowerExit.IsChecked = _globalCompletionAction == CompletionPowerAction.ExitApp;
        MenuPowerSleep.IsChecked = _globalCompletionAction == CompletionPowerAction.Sleep;
        MenuPowerHibernate.IsChecked = _globalCompletionAction == CompletionPowerAction.Hibernate;
        MenuPowerShutdown.IsChecked = _globalCompletionAction == CompletionPowerAction.Shutdown;
        MenuPowerRestart.IsChecked = _globalCompletionAction == CompletionPowerAction.Restart;
        MenuPowerLock.IsChecked = _globalCompletionAction == CompletionPowerAction.Lock;
    }

    private static string GetLocalizedPowerActionName(CompletionPowerAction action) => action switch
    {
        CompletionPowerAction.ExitApp => LocalizationManager.Get("Loc_Power_ExitApp", "Exit IDM Clone"),
        CompletionPowerAction.Sleep => LocalizationManager.Get("Loc_Power_Sleep", "Sleep"),
        CompletionPowerAction.Hibernate => LocalizationManager.Get("Loc_Power_Hibernate", "Hibernate"),
        CompletionPowerAction.Shutdown => LocalizationManager.Get("Loc_Power_Shutdown", "Shut down"),
        CompletionPowerAction.Restart => LocalizationManager.Get("Loc_Power_Restart", "Restart"),
        CompletionPowerAction.Lock => LocalizationManager.Get("Loc_Power_Lock", "Lock PC"),
        _ => LocalizationManager.Get("Loc_Power_None", "Do nothing")
    };

    private void DownloadsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DownloadsGrid.SelectedItem is not DownloadRowViewModel row)
            return;

        if (row.Status == DownloadStatus.Completed)
        {
            if (File.Exists(row.Item.FullPath))
                Process.Start(new ProcessStartInfo(row.Item.FullPath) { UseShellExecute = true });
        }
        else
        {
            ShowProgressWindow(row.Id);
        }
    }

    private void ContextOpen_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row != null && File.Exists(row.Item.FullPath))
            Process.Start(new ProcessStartInfo(row.Item.FullPath) { UseShellExecute = true });
    }

    private void ContextOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row == null)
            return;

        if (File.Exists(row.Item.FullPath))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{row.Item.FullPath}\"") { UseShellExecute = true });
        else if (Directory.Exists(row.Item.SaveDirectory))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{row.Item.SaveDirectory}\"") { UseShellExecute = true });
    }

    private void ContextShowProgress_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row != null)
            ShowProgressWindow(row.Id);
    }

    private void ContextCopyUrl_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row != null)
        {
            try { System.Windows.Clipboard.SetText(row.Item.Url); } catch { }
        }
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        string ver = GitHubUpdateService.GetCurrentAppVersion(typeof(App).Assembly);
        string msg = LocalizationManager.Get("Loc_Msg_About", $"IDM Clone v{ver}");
        System.Windows.MessageBox.Show(
            this,
            msg,
            "IDM Clone",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private async void ExitApp_Click(object sender, RoutedEventArgs e) =>
        await ExitInternalAsync();

    private async Task ExitInternalAsync()
    {
        _allowRealClose = true;
        Close();
        if (System.Windows.Application.Current is App app)
        {
            await app.ShutdownApplicationAsync();
        }
    }
}
