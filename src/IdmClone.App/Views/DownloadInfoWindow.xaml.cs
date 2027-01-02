using System.IO;
using System.Windows;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Themes;
using IdmClone.Core.Engine;
using IdmClone.Core.Manager;
using IdmClone.Core.Models;

namespace IdmClone.App.Views;

public partial class DownloadInfoWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly CaptureRequest _request;
    private readonly Dictionary<string, string> _headers;
    private ProbeResult? _probeResult;
    private bool _userEditedSavePath;

    public bool StartImmediately { get; private set; }
    public string ChosenFileName { get; private set; } = "download.bin";
    public string ChosenSaveDirectory { get; private set; } = string.Empty;
    public DownloadCategory ChosenCategory { get; private set; } = DownloadCategory.General;
    public int ChosenConnections { get; private set; } = 8;
    public string ChosenQueueName { get; private set; } = DownloadQueue.MainQueueName;
    public string ChosenDescription => DescriptionBox.Text.Trim();
    public long? ProbedTotalBytes => _probeResult?.TotalBytes;
    public bool ProbedSupportsRange => _probeResult?.SupportsRange ?? false;
    public string ProbedMediaType => _probeResult?.MediaType ?? _request.MediaType;
    public IReadOnlyDictionary<string, string> Headers => _headers;

    public DownloadInfoWindow(DownloadManager manager, CaptureRequest request)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);

        _manager = manager;
        _request = request;

        _headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(request.Referrer))
            _headers["Referer"] = request.Referrer;
        if (!string.IsNullOrWhiteSpace(request.UserAgent))
            _headers["User-Agent"] = request.UserAgent;
        if (!string.IsNullOrWhiteSpace(request.Cookies))
            _headers["Cookie"] = request.Cookies;

        UrlBox.Text = request.Url;
        DescriptionBox.Text = request.PageTitle ?? string.Empty;

        CategoryCombo.ItemsSource = Enum.GetValues<DownloadCategory>();
        QueueCombo.ItemsSource = _manager.GetQueues().Select(q => q.Name).ToList();
        QueueCombo.SelectedItem = DownloadQueue.MainQueueName;
        ConnectionsCombo.ItemsSource = new[] { 1, 2, 4, 8, 12, 16 };
        ConnectionsCombo.SelectedItem = new[] { 1, 2, 4, 8, 12, 16 }.Contains(request.MaxConnections ?? manager.Settings.DefaultMaxConnections)
            ? (request.MaxConnections ?? manager.Settings.DefaultMaxConnections)
            : 8;

        string initialDir = string.IsNullOrWhiteSpace(request.SaveDirectory)
            ? manager.Settings.DefaultSaveDirectory
            : request.SaveDirectory;
        string initialName = HttpMetadataProber.ResolveFileName(request.FileName, null, request.Url, null);
        SaveAsBox.Text = Path.Combine(initialDir, initialName);
        var initialCat = CategoryClassifier.FromFileName(initialName);
        CategoryCombo.SelectedItem = initialCat;
        UpdateLargeCategoryIcon(initialCat);

        SaveAsBox.TextChanged += (_, _) => _userEditedSavePath = true;

        Loaded += async (_, _) =>
        {
            Topmost = true;
            Activate();
            await RunProbeAsync();
        };
    }

    private void CategoryCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (CategoryCombo.SelectedItem is DownloadCategory cat)
        {
            UpdateLargeCategoryIcon(cat);
        }
    }

    private void UpdateLargeCategoryIcon(DownloadCategory cat)
    {
        LargeCategoryIcon.Source = CategoryIconHelper.GetIcon(cat);
    }

    private async Task RunProbeAsync()
    {
        try
        {
            var probe = await _manager.ProbeAsync(_request.Url, _headers, _request.FileName);
            _probeResult = probe;

            SizeLabel.Text = LocalizationManager.Format("Loc_Info_SizeVal", FormatHelper.FormatBytes(probe.TotalBytes));
            ResumeLabel.Text = probe.SupportsRange
                ? LocalizationManager.Get("Loc_Info_ResumeYes", "Resume: Yes (Multi-segment)")
                : LocalizationManager.Get("Loc_Info_ResumeNo", "Resume: No (Single stream)");
            MediaTypeBadge.Text = probe.MediaType == "Hls"
                ? LocalizationManager.Get("Loc_Info_HlsBadge", "HLS Video Stream (.m3u8 -> .mp4)")
                : string.Empty;

            if (!_userEditedSavePath)
            {
                string baseDir = string.IsNullOrWhiteSpace(_request.SaveDirectory)
                    ? _manager.Settings.DefaultSaveDirectory
                    : _request.SaveDirectory;
                SaveAsBox.Text = Path.Combine(baseDir, probe.FileName);
                _userEditedSavePath = false;
                CategoryCombo.SelectedItem = probe.Category;
            }
        }
        catch (Exception ex)
        {
            SizeLabel.Text = LocalizationManager.Get("Loc_Info_SizeUnknown", "Size: Unknown");
            ResumeLabel.Text = LocalizationManager.Get("Loc_Info_ResumeUnknown", "Resume: Unknown");
            ProbeNoteText.Text = ex.Message;
        }
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = Path.GetFileName(SaveAsBox.Text),
            InitialDirectory = Path.GetDirectoryName(SaveAsBox.Text) ?? _manager.Settings.DefaultSaveDirectory
        };
        if (dlg.ShowDialog(this) == true)
        {
            SaveAsBox.Text = dlg.FileName;
        }
    }

    private bool CaptureChoices()
    {
        string full = SaveAsBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(full))
        {
            System.Windows.MessageBox.Show(this, "Please specify a valid save path.", "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        string? dir = Path.GetDirectoryName(full);
        string name = Path.GetFileName(full);
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(name))
        {
            System.Windows.MessageBox.Show(this, "Invalid save path.", "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        ChosenSaveDirectory = dir;
        ChosenFileName = HttpMetadataProber.SanitizeFileName(name) ?? "download.bin";
        ChosenCategory = CategoryCombo.SelectedItem is DownloadCategory cat ? cat : CategoryClassifier.FromFileName(ChosenFileName);
        ChosenQueueName = QueueCombo.SelectedItem as string ?? DownloadQueue.MainQueueName;
        ChosenConnections = ConnectionsCombo.SelectedItem is int conns ? conns : 8;
        return true;
    }

    private void StartDownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!CaptureChoices())
            return;
        StartImmediately = true;
        DialogResult = true;
    }

    private void DownloadLaterBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!CaptureChoices())
            return;
        StartImmediately = false;
        DialogResult = true;
    }
}
