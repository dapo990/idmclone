using System.Diagnostics;
using System.IO;
using System.Windows;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Themes;
using IdmClone.Core.Bridge;
using IdmClone.Core.Engine;
using IdmClone.Core.Manager;
using IdmClone.Core.Models;
using IdmClone.Core.Update;

namespace IdmClone.App.Views;

public partial class OptionsWindow : Window
{
    public sealed class LanguageOption
    {
        public required string Code { get; init; }
        public required string Label { get; init; }
    }

    private sealed class PowerActionOption
    {
        public required CompletionPowerAction Action { get; init; }
        public required string Label { get; init; }
    }

    private readonly DownloadManager _manager;
    private bool _loadingCompletionUi;

    public OptionsWindow(DownloadManager manager, int initialTabIndex = 0)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);
        _manager = manager;

        if (initialTabIndex >= 0 && initialTabIndex < MainTabControl.Items.Count)
        {
            MainTabControl.SelectedIndex = initialTabIndex;
        }

        var s = manager.Settings;
        DefaultDirBox.Text = s.DefaultSaveDirectory;

        MaxConnCombo.ItemsSource = new[] { 1, 2, 4, 8, 12, 16 };
        MaxConnCombo.SelectedItem = new[] { 1, 2, 4, 8, 12, 16 }.Contains(s.DefaultMaxConnections) ? s.DefaultMaxConnections : 8;

        MaxConcurrentCombo.ItemsSource = new[] { 1, 2, 3, 4, 5, 6 };
        MaxConcurrentCombo.SelectedItem = new[] { 1, 2, 3, 4, 5, 6 }.Contains(s.MaxConcurrentDownloads) ? s.MaxConcurrentDownloads : 3;

        ThemeCombo.ItemsSource = new[] { "Light", "Dark" };
        ThemeCombo.SelectedItem = string.Equals(s.Theme, "Dark", StringComparison.OrdinalIgnoreCase) ? "Dark" : "Light";

        LanguageCombo.ItemsSource = new[]
        {
            new LanguageOption { Code = "vi", Label = "Tiếng Việt (VI)" },
            new LanguageOption { Code = "en", Label = "English (EN)" }
        };
        LanguageCombo.SelectedValue = string.Equals(s.Language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";

        FfmpegBox.Text = s.FfmpegPath;
        RefreshFfmpegStatus();
        RefreshAutoRegStatus();

        StartWithWindowsCheck.IsChecked = StartupManager.IsEnabled() || s.StartWithWindows;
        LoadCompletionUiFromSettings(s);

        _manager.SettingsChanged += OnManagerSettingsChanged;
        Closed += (_, _) => _manager.SettingsChanged -= OnManagerSettingsChanged;

        if (s.GlobalSpeedLimitBytesPerSec is > 0)
        {
            GlobalLimitCheck.IsChecked = true;
            GlobalLimitKbBox.Text = (s.GlobalSpeedLimitBytesPerSec.Value / 1024).ToString();
        }
        else
        {
            GlobalLimitKbBox.Text = "2048";
        }

        BridgePortBox.Text = s.BridgePort.ToString();
        BridgeTokenBox.Text = s.BridgeToken;

        AutoCheckUpdatesCheck.IsChecked = s.AutoCheckUpdates;
        RefreshUpdateTabUi(s);
    }

    private void RefreshUpdateTabUi(AppSettings s)
    {
        string ver = GitHubUpdateService.GetCurrentAppVersion(typeof(App).Assembly);
        string dist = GitHubUpdateService.IsInstalledDistribution()
            ? LocalizationManager.Get("Loc_Upd_DistInstalled", "Installed (Setup)")
            : LocalizationManager.Get("Loc_Upd_DistPortable", "Portable");
        UpdateCurrentVersionText.Text = $"{LocalizationManager.Get("Loc_Opt_UpdCurrentVer", "Current version:")} v{ver} ({dist})";

        UpdateLastCheckText.Text = s.LastUpdateCheckUtc.HasValue
            ? string.Format(
                LocalizationManager.Get("Loc_Opt_UpdLastCheck", "Last checked: {0}"),
                s.LastUpdateCheckUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))
            : LocalizationManager.Get("Loc_Opt_UpdLastCheckNever", "Never checked");

        if (!string.IsNullOrWhiteSpace(s.SkippedUpdateVersion))
        {
            SkippedVersionText.Text = string.Format(
                LocalizationManager.Get("Loc_Opt_UpdSkipped", "Skipped version: v{0}"),
                s.SkippedUpdateVersion);
            SkippedVersionPanel.Visibility = Visibility.Visible;
        }
        else
        {
            SkippedVersionPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void ResetSkippedVersion_Click(object sender, RoutedEventArgs e)
    {
        var s = _manager.Settings;
        s.SkippedUpdateVersion = string.Empty;
        _manager.SaveSettings(s);
        RefreshUpdateTabUi(s);
    }

    private void CheckUpdatesNow_Click(object sender, RoutedEventArgs e)
    {
        var s = _manager.Settings;
        s.AutoCheckUpdates = AutoCheckUpdatesCheck.IsChecked == true;
        s.UpdateGitHubRepo = GitHubUpdateService.DefaultGitHubRepo;
        _manager.SaveSettings(s);

        var dlg = new UpdateWindow(_manager) { Owner = this };
        dlg.ShowDialog();
        RefreshUpdateTabUi(_manager.Settings);
    }

    private void OnManagerSettingsChanged(AppSettings updated)
    {
        Dispatcher.BeginInvoke(() => LoadCompletionUiFromSettings(updated));
    }

    private void LoadCompletionUiFromSettings(AppSettings s)
    {
        _loadingCompletionUi = true;
        try
        {
            OptPowerActionCombo.ItemsSource = new[]
            {
                new PowerActionOption { Action = CompletionPowerAction.Shutdown, Label = LocalizationManager.Get("Loc_Power_Shutdown", "Shut down") },
                new PowerActionOption { Action = CompletionPowerAction.Sleep, Label = LocalizationManager.Get("Loc_Power_Sleep", "Sleep") },
                new PowerActionOption { Action = CompletionPowerAction.Hibernate, Label = LocalizationManager.Get("Loc_Power_Hibernate", "Hibernate") },
                new PowerActionOption { Action = CompletionPowerAction.Restart, Label = LocalizationManager.Get("Loc_Power_Restart", "Restart") },
                new PowerActionOption { Action = CompletionPowerAction.Lock, Label = LocalizationManager.Get("Loc_Power_Lock", "Lock PC") }
            };
            var pref = s.PreferredPowerAction is CompletionPowerAction.None or CompletionPowerAction.ExitApp
                ? CompletionPowerAction.Shutdown
                : s.PreferredPowerAction;
            OptPowerActionCombo.SelectedValue = pref;

            ShowCompleteCheck.IsChecked = s.ShowCompleteDialog;
            OptShowCompleteCheck.IsChecked = s.ShowCompleteDialog;
            OptOpenFolderCheck.IsChecked = s.OpenFolderOnComplete;
            OptOpenFileCheck.IsChecked = s.OpenFileOnComplete;
            OptExitWhenDoneCheck.IsChecked = s.ExitAppOnComplete;
            OptPowerActionCheck.IsChecked = s.PowerActionOnCompleteEnabled;
            OptWaitAllDownloadsCheck.IsChecked = s.WaitForAllDownloadsBeforePowerAction;
            OptForcePowerCheck.IsChecked = s.ForcePowerAction;
            UpdateOptCompletionEnabled();
        }
        finally
        {
            _loadingCompletionUi = false;
        }
    }

    private void UpdateOptCompletionEnabled()
    {
        bool powerOn = OptPowerActionCheck.IsChecked == true;
        bool exitOn = OptExitWhenDoneCheck.IsChecked == true;
        OptPowerActionCombo.IsEnabled = powerOn;
        OptForcePowerCheck.IsEnabled = powerOn;
        OptWaitAllDownloadsCheck.IsEnabled = powerOn || exitOn;
    }

    private void ShowCompleteGeneral_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _loadingCompletionUi)
            return;
        _loadingCompletionUi = true;
        OptShowCompleteCheck.IsChecked = ShowCompleteCheck.IsChecked == true;
        _loadingCompletionUi = false;
        PushCompletionChangesLive();
    }

    private void OptCompletion_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _loadingCompletionUi)
            return;
        _loadingCompletionUi = true;
        ShowCompleteCheck.IsChecked = OptShowCompleteCheck.IsChecked == true;
        _loadingCompletionUi = false;
        UpdateOptCompletionEnabled();
        PushCompletionChangesLive();
    }

    private void OptPowerActionCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!IsInitialized || _loadingCompletionUi)
            return;
        PushCompletionChangesLive();
    }

    private void PushCompletionChangesLive()
    {
        bool showComplete = OptShowCompleteCheck.IsChecked == true;
        bool openFolder = OptOpenFolderCheck.IsChecked == true;
        bool openFile = OptOpenFileCheck.IsChecked == true;
        bool exitDone = OptExitWhenDoneCheck.IsChecked == true;
        bool powerEnabled = OptPowerActionCheck.IsChecked == true;
        var selectedPower = OptPowerActionCombo.SelectedValue is CompletionPowerAction a
            ? a
            : CompletionPowerAction.Shutdown;
        bool waitAll = OptWaitAllDownloadsCheck.IsChecked == true;
        bool forcePower = OptForcePowerCheck.IsChecked == true;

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

    private void RefreshFfmpegStatus()
    {
        string? resolved = FfmpegManager.ResolveFfmpegPath(FfmpegBox.Text);
        if (resolved != null)
        {
            FfmpegStatusText.Text = LocalizationManager.Format("Loc_Opt_FfmpegReady", resolved);
            FfmpegStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "ChunkCompleteBrush");
        }
        else
        {
            FfmpegStatusText.Text = LocalizationManager.Get("Loc_Opt_FfmpegMissing", "FFmpeg not found.");
            FfmpegStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "WarningBrush");
        }
    }

    private void RefreshAutoRegStatus()
    {
        if (NativeHostInstaller.IsRegistered())
        {
            AutoRegStatusText.Text = LocalizationManager.Format("Loc_Opt_AutoRegOk", NativeHostInstaller.DefaultExtensionId);
            AutoRegStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "ChunkCompleteBrush");
        }
        else
        {
            AutoRegStatusText.Text = LocalizationManager.Get("Loc_Opt_AutoRegPending", "Not registered yet.");
            AutoRegStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "WarningBrush");
        }
    }

    private async void DownloadFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        DownloadFfmpegBtn.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(msg => FfmpegStatusText.Text = msg);
            string installedPath = await FfmpegManager.InstallAutomaticallyAsync(progress);
            FfmpegBox.Text = installedPath;
            RefreshFfmpegStatus();
        }
        catch (Exception ex)
        {
            FfmpegStatusText.Text = $"Error: {ex.Message}";
            FfmpegStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DangerBrush");
        }
        finally
        {
            DownloadFfmpegBtn.IsEnabled = true;
        }
    }

    private void OpenExtFolder_Click(object sender, RoutedEventArgs e)
    {
        string? extDir = LocateExtensionDirectory();
        if (extDir == null)
        {
            System.Windows.MessageBox.Show(this, "Could not locate the 'extension' folder.", "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{extDir}\"") { UseShellExecute = true });
    }

    private void RepairAutoReg_Click(object sender, RoutedEventArgs e)
    {
        if (NativeHostInstaller.TryAutoRegisterDefault(out string? manifestPath))
        {
            RefreshAutoRegStatus();
            HostStatusText.Text = $"Manifest: {manifestPath}";
        }
        else
        {
            System.Windows.MessageBox.Show(this, "Could not locate IdmClone.NativeHost.exe.", "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public static string? SyncEmbeddedExtensionToLocalAppData()
    {
        try
        {
            var asm = typeof(OptionsWindow).Assembly;
            using var stream = asm.GetManifestResourceStream("IdmClone.App.Assets.extension.zip");
            if (stream != null)
            {
                string extractDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "IdmClone",
                    "extension");
                if (Directory.Exists(extractDir))
                    Directory.Delete(extractDir, recursive: true);
                Directory.CreateDirectory(extractDir);
                System.IO.Compression.ZipFile.ExtractToDirectory(stream, extractDir, overwriteFiles: true);
                return extractDir;
            }
        }
        catch
        {
        }

        return null;
    }

    private static string? LocateExtensionDirectory()
    {
        string baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "extension"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "extension"))
        };
        string? existing = candidates.FirstOrDefault(Directory.Exists);
        if (existing != null)
            return existing;

        return SyncEmbeddedExtensionToLocalAppData();
    }

    private void BrowseDir_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            SelectedPath = DefaultDirBox.Text
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            DefaultDirBox.Text = dlg.SelectedPath;
        }
    }

    private void CopyToken_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(BridgeTokenBox.Text);
            HostStatusText.Text = "Bridge token copied to clipboard.";
        }
        catch { }
    }

    private void RegisterHost_Click(object sender, RoutedEventArgs e)
    {
        string extId = ExtensionIdBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(extId))
        {
            System.Windows.MessageBox.Show(this, "Please paste your Chrome/Edge Extension ID first.", "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string? hostExe = NativeHostInstaller.LocateNativeHostExe();
        if (hostExe == null)
        {
            System.Windows.MessageBox.Show(this, "Could not locate IdmClone.NativeHost.exe.", "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            string manifestPath = NativeHostInstaller.Register(hostExe, extId);
            RefreshAutoRegStatus();
            HostStatusText.Text = $"Registered successfully! Manifest: {manifestPath}";
        }
        catch (Exception ex)
        {
            HostStatusText.Text = $"Registration error: {ex.Message}";
        }
    }

    private void OkBtn_Click(object sender, RoutedEventArgs e)
    {
        long? globalLimit = null;
        if (GlobalLimitCheck.IsChecked == true)
        {
            if (long.TryParse(GlobalLimitKbBox.Text.Trim(), out long kb) && kb > 0)
            {
                globalLimit = kb * 1024;
            }
            else
            {
                System.Windows.MessageBox.Show(this, "Invalid global speed limit (KB/s).", "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        bool startWithWin = StartWithWindowsCheck.IsChecked == true;
        try
        {
            StartupManager.SetEnabled(startWithWin);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, $"Could not update Windows startup setting: {ex.Message}", "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        string chosenLang = LanguageCombo.SelectedValue as string ?? "vi";
        string chosenTheme = ThemeCombo.SelectedItem as string ?? "Light";

        var current = _manager.Settings;
        var updated = new AppSettings
        {
            DefaultSaveDirectory = string.IsNullOrWhiteSpace(DefaultDirBox.Text) ? current.DefaultSaveDirectory : DefaultDirBox.Text.Trim(),
            DefaultMaxConnections = MaxConnCombo.SelectedItem is int mc ? mc : 8,
            MaxConcurrentDownloads = MaxConcurrentCombo.SelectedItem is int mcd ? mcd : 3,
            Theme = chosenTheme,
            Language = chosenLang,
            StartWithWindows = startWithWin,
            FfmpegPath = string.IsNullOrWhiteSpace(FfmpegBox.Text) ? "ffmpeg" : FfmpegBox.Text.Trim(),
            ShowCompleteDialog = OptShowCompleteCheck.IsChecked == true,
            OpenFolderOnComplete = OptOpenFolderCheck.IsChecked == true,
            OpenFileOnComplete = OptOpenFileCheck.IsChecked == true,
            ExitAppOnComplete = OptExitWhenDoneCheck.IsChecked == true,
            PowerActionOnCompleteEnabled = OptPowerActionCheck.IsChecked == true,
            PreferredPowerAction = OptPowerActionCombo.SelectedValue is CompletionPowerAction pa ? pa : current.PreferredPowerAction,
            WaitForAllDownloadsBeforePowerAction = OptWaitAllDownloadsCheck.IsChecked == true,
            ForcePowerAction = OptForcePowerCheck.IsChecked == true,
            GlobalSpeedLimitBytesPerSec = globalLimit,
            BridgePort = current.BridgePort,
            BridgeToken = current.BridgeToken,
            MainWindowWidth = current.MainWindowWidth,
            MainWindowHeight = current.MainWindowHeight,
            MainWindowLeft = current.MainWindowLeft,
            MainWindowTop = current.MainWindowTop,
            MainWindowMaximized = current.MainWindowMaximized,
            SidebarWidth = current.SidebarWidth,
            AutoCheckUpdates = AutoCheckUpdatesCheck.IsChecked == true,
            UpdateGitHubRepo = GitHubUpdateService.DefaultGitHubRepo,
            SkippedUpdateVersion = current.SkippedUpdateVersion,
            LastUpdateCheckUtc = current.LastUpdateCheckUtc
        };

        _manager.SaveSettings(updated);
        ThemeManager.Apply(updated.Theme);
        LocalizationManager.Apply(updated.Language);
        DialogResult = true;
    }
}
