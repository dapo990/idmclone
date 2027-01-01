using System.Diagnostics;
using System.IO;
using System.Windows;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Themes;
using IdmClone.Core.Manager;
using IdmClone.Core.Update;

namespace IdmClone.App.Views;

public partial class UpdateWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly Func<Task>? _requestAppExit;
    private UpdateCheckResult? _currentResult;
    private CancellationTokenSource? _activeCts;
    private bool _isDownloading;

    public bool SkippedThisVersion { get; private set; }

    public UpdateWindow(DownloadManager manager, UpdateCheckResult? initialResult = null, Func<Task>? requestAppExit = null)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);
        _manager = manager;
        _requestAppExit = requestAppExit;
        _currentResult = initialResult;

        Loaded += UpdateWindow_Loaded;
        Closing += (_, _) => _activeCts?.Cancel();
    }

    private async void UpdateWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_currentResult != null)
        {
            ApplyResultToUi(_currentResult);
            return;
        }

        await RunCheckAsync();
    }

    private async Task RunCheckAsync()
    {
        _activeCts?.Cancel();
        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;

        string currentVersion = GitHubUpdateService.GetCurrentAppVersion(typeof(App).Assembly);
        SetCheckingState(currentVersion);

        using var service = new GitHubUpdateService();
        UpdateCheckResult result;
        try
        {
            result = await service.CheckForUpdateAsync(GitHubUpdateService.DefaultGitHubRepo, currentVersion, cancellationToken: ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _currentResult = result;

        if (result.Status is UpdateCheckStatus.UpToDate or UpdateCheckStatus.UpdateAvailable)
        {
            var settings = _manager.Settings;
            settings.UpdateGitHubRepo = GitHubUpdateService.DefaultGitHubRepo;
            settings.LastUpdateCheckUtc = result.CheckedAtUtc;
            _manager.SaveSettings(settings);
        }

        ApplyResultToUi(result);
    }

    private void SetCheckingState(string currentVersion)
    {
        HeaderText.Text = LocalizationManager.Get("Loc_Upd_Checking", "Checking GitHub for the latest release...");
        HeaderText.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        VersionMetaText.Text = $"{LocalizationManager.Get("Loc_Opt_UpdCurrentVer", "Current version:")} v{currentVersion}";
        AssetMetaText.Visibility = Visibility.Collapsed;
        DownloadProgressPanel.Visibility = Visibility.Collapsed;
        DownloadInstallBtn.Visibility = Visibility.Collapsed;
        OpenGitHubBtn.Visibility = Visibility.Collapsed;
        SkipVersionBtn.Visibility = Visibility.Collapsed;
        RecheckBtn.IsEnabled = false;
        ReleaseNotesBox.Text = string.Empty;
    }

    private void ApplyResultToUi(UpdateCheckResult result)
    {
        RecheckBtn.IsEnabled = true;
        DownloadProgressPanel.Visibility = Visibility.Collapsed;

        switch (result.Status)
        {
            case UpdateCheckStatus.UpToDate:
                HeaderText.Text = string.Format(
                    LocalizationManager.Get("Loc_Upd_UpToDateHeader", "You are up to date (v{0})"),
                    result.CurrentVersion);
                HeaderText.SetResourceReference(ForegroundProperty, "IdmGreenBrush");
                DownloadInstallBtn.Visibility = Visibility.Collapsed;
                SkipVersionBtn.Visibility = Visibility.Collapsed;

                if (result.LatestRelease != null)
                {
                    string pubText = result.LatestRelease.PublishedAt.HasValue
                        ? string.Format(
                            LocalizationManager.Get("Loc_Upd_PublishedAt", "Published: {0}"),
                            result.LatestRelease.PublishedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))
                        : string.Empty;
                    VersionMetaText.Text = string.IsNullOrEmpty(pubText)
                        ? $"GitHub: {GitHubUpdateService.DefaultGitHubRepo}"
                        : $"GitHub: {GitHubUpdateService.DefaultGitHubRepo}  •  {pubText}";
                    OpenGitHubBtn.Visibility = Visibility.Visible;
                    ReleaseNotesBox.Text = string.IsNullOrWhiteSpace(result.LatestRelease.ReleaseNotes)
                        ? LocalizationManager.Get("Loc_Upd_NoNotes", "No release notes provided.")
                        : result.LatestRelease.ReleaseNotes;
                }
                else
                {
                    VersionMetaText.Text = $"GitHub: {GitHubUpdateService.DefaultGitHubRepo}";
                    OpenGitHubBtn.Visibility = Visibility.Collapsed;
                    ReleaseNotesBox.Text = string.Empty;
                }

                AssetMetaText.Visibility = Visibility.Collapsed;
                break;

            case UpdateCheckStatus.UpdateAvailable when result.LatestRelease != null:
                var rel = result.LatestRelease;
                HeaderText.Text = string.Format(
                    LocalizationManager.Get("Loc_Upd_AvailableHeader", "New update available: v{0}"),
                    rel.Version);
                HeaderText.SetResourceReference(ForegroundProperty, "AccentBrush");

                string compare = string.Format(
                    LocalizationManager.Get("Loc_Upd_VersionCompare", "Current: v{0}  →  Latest: v{1}"),
                    result.CurrentVersion,
                    rel.Version);
                if (rel.PublishedAt.HasValue)
                {
                    compare += "  •  " + string.Format(
                        LocalizationManager.Get("Loc_Upd_PublishedAt", "Published: {0}"),
                        rel.PublishedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                }
                VersionMetaText.Text = compare;

                if (rel.PreferredAsset != null)
                {
                    string assetFmt = rel.PreferredAsset.IsPatchPackage
                        ? LocalizationManager.Get("Loc_Upd_AssetPatchInfo", "Lightweight patch package: {0} ({1})")
                        : LocalizationManager.Get("Loc_Upd_AssetInfo", "Recommended package: {0} ({1})");
                    AssetMetaText.Text = string.Format(
                        assetFmt,
                        rel.PreferredAsset.Name,
                        FormatHelper.FormatBytes(rel.PreferredAsset.SizeBytes));
                    AssetMetaText.Visibility = Visibility.Visible;
                    DownloadInstallBtn.Visibility = Visibility.Visible;
                    DownloadInstallBtn.IsEnabled = true;
                }
                else
                {
                    AssetMetaText.Text = LocalizationManager.Get("Loc_Upd_NoAsset",
                        "No matching .exe asset found in this release.");
                    AssetMetaText.Visibility = Visibility.Visible;
                    DownloadInstallBtn.Visibility = Visibility.Collapsed;
                }

                OpenGitHubBtn.Visibility = Visibility.Visible;
                SkipVersionBtn.Visibility = Visibility.Visible;
                ReleaseNotesBox.Text = string.IsNullOrWhiteSpace(rel.ReleaseNotes)
                    ? LocalizationManager.Get("Loc_Upd_NoNotes", "No release notes provided.")
                    : rel.ReleaseNotes;
                break;

            default:
                HeaderText.Text = LocalizationManager.Get("Loc_Upd_ErrorHeader", "Unable to Check for Updates");
                HeaderText.SetResourceReference(ForegroundProperty, "DangerBrush");
                VersionMetaText.Text = $"{LocalizationManager.Get("Loc_Opt_UpdCurrentVer", "Current version:")} v{result.CurrentVersion}";
                AssetMetaText.Visibility = Visibility.Collapsed;
                DownloadInstallBtn.Visibility = Visibility.Collapsed;
                OpenGitHubBtn.Visibility = Visibility.Visible;
                SkipVersionBtn.Visibility = Visibility.Collapsed;
                ReleaseNotesBox.Text = result.ErrorMessage ?? "Unknown error.";
                break;
        }
    }

    private async void Recheck_Click(object sender, RoutedEventArgs e)
    {
        await RunCheckAsync();
    }

    private async void DownloadInstall_Click(object sender, RoutedEventArgs e)
    {
        var asset = _currentResult?.LatestRelease?.PreferredAsset;
        if (asset == null || _isDownloading)
            return;

        _isDownloading = true;
        _activeCts?.Cancel();
        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;

        DownloadInstallBtn.IsEnabled = false;
        RecheckBtn.IsEnabled = false;
        SkipVersionBtn.IsEnabled = false;
        CloseBtn.Content = LocalizationManager.Get("Loc_Upd_BtnCancelDownload", "Cancel Download");
        DownloadProgressPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.Value = 0;
        DownloadProgressBar.IsIndeterminate = asset.SizeBytes <= 0;

        try
        {
            using var service = new GitHubUpdateService();
            string updatesDir = GitHubUpdateService.GetDefaultUpdatesDirectory();

            async Task<string> DownloadWithUiAsync(UpdateAssetInfo targetAsset)
            {
                DownloadProgressBar.Value = 0;
                DownloadProgressBar.IsIndeterminate = targetAsset.SizeBytes <= 0;
                var progress = new Progress<UpdateDownloadProgress>(p =>
                {
                    DownloadProgressBar.IsIndeterminate = p.TotalBytes <= 0;
                    DownloadProgressBar.Value = p.Percentage;
                    DownloadStatusText.Text = string.Format(
                        LocalizationManager.Get("Loc_Upd_Downloading", "Downloading {0}... {1:F1}% ({2} / {3})"),
                        targetAsset.Name,
                        p.Percentage,
                        FormatHelper.FormatBytes(p.BytesReceived),
                        p.TotalBytes > 0 ? FormatHelper.FormatBytes(p.TotalBytes) : "?");
                });
                return await service.DownloadAssetAsync(targetAsset, updatesDir, progress, ct);
            }

            string filePath = await DownloadWithUiAsync(asset);

            try
            {
                if (asset.IsPortableDeltaPatch)
                {
                    DownloadProgressBar.IsIndeterminate = true;
                    DownloadStatusText.Text = LocalizationManager.Get("Loc_Upd_ApplyingPatch", "Applying delta patch and verifying SHA-256...");
                }
                else
                {
                    DownloadStatusText.Text = LocalizationManager.Get("Loc_Upd_Launching", "Download complete! Launching updater...");
                    DownloadProgressBar.IsIndeterminate = false;
                    DownloadProgressBar.Value = 100;
                }

                await Task.Run(() => GitHubUpdateService.LaunchDownloadedUpdate(filePath, asset.Kind), ct);
            }
            catch (InvalidDataException) when (asset.IsPatchPackage && _currentResult?.LatestRelease?.FallbackFullAsset != null)
            {
                // Seamless fallback to full installer/portable EXE if delta patch base does not match
                var fallback = _currentResult.LatestRelease.FallbackFullAsset;
                DownloadStatusText.Text = LocalizationManager.Get("Loc_Upd_FallbackFull", "Patch base mismatch; falling back to full package download...");
                string fullPath = await DownloadWithUiAsync(fallback);
                DownloadStatusText.Text = LocalizationManager.Get("Loc_Upd_Launching", "Download complete! Launching updater...");
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = 100;
                await Task.Run(() => GitHubUpdateService.LaunchDownloadedUpdate(fullPath, fallback.Kind), ct);
            }

            if (_requestAppExit != null)
            {
                await _requestAppExit();
            }
            else
            {
                Close();
            }
        }
        catch (OperationCanceledException)
        {
            DownloadProgressPanel.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            DownloadProgressPanel.Visibility = Visibility.Collapsed;
            System.Windows.MessageBox.Show(
                this,
                ex.Message,
                "IDM Clone",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isDownloading = false;
            DownloadInstallBtn.IsEnabled = true;
            RecheckBtn.IsEnabled = true;
            SkipVersionBtn.IsEnabled = true;
            CloseBtn.Content = LocalizationManager.Get("Loc_Upd_BtnClose", "Close");
        }
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        string url = _currentResult?.LatestRelease?.HtmlUrl
            ?? $"https://github.com/{GitHubUpdateService.DefaultGitHubRepo}/releases";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void SkipVersion_Click(object sender, RoutedEventArgs e)
    {
        string? version = _currentResult?.LatestRelease?.Version;
        if (!string.IsNullOrWhiteSpace(version))
        {
            var settings = _manager.Settings;
            settings.SkippedUpdateVersion = version;
            _manager.SaveSettings(settings);
            SkippedThisVersion = true;
        }

        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _activeCts?.Cancel();
            return;
        }

        Close();
    }
}
