using System.IO;
using System.Windows;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Themes;
using IdmClone.Core.Engine;
using IdmClone.Core.Manager;
using IdmClone.Core.Models;

namespace IdmClone.App.Views;

public partial class BatchDownloadWindow : Window
{
    private readonly DownloadManager _manager;

    public string SelectedQueueName { get; private set; } = DownloadQueue.MainQueueName;
    public int AddedCount { get; private set; }
    public bool StartQueueImmediately { get; private set; }

    public BatchDownloadWindow(DownloadManager manager, string? preselectedQueue = null)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);
        _manager = manager;

        var queueNames = _manager.GetQueues().Select(q => q.Name).ToList();
        QueueCombo.ItemsSource = queueNames;
        QueueCombo.SelectedItem = !string.IsNullOrWhiteSpace(preselectedQueue) &&
                                   queueNames.Contains(preselectedQueue, StringComparer.OrdinalIgnoreCase)
            ? queueNames.First(n => string.Equals(n, preselectedQueue, StringComparison.OrdinalIgnoreCase))
            : DownloadQueue.MainQueueName;

        SaveDirBox.Text = _manager.Settings.DefaultSaveDirectory;
    }

    private void ImportTxt_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                string content = File.ReadAllText(dlg.FileName);
                UrlsBox.Text = string.IsNullOrWhiteSpace(UrlsBox.Text)
                    ? content
                    : UrlsBox.Text.TrimEnd() + Environment.NewLine + content;
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(this, ex.Message, "IDM Clone", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void BrowseDir_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            SelectedPath = SaveDirBox.Text
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            SaveDirBox.Text = dlg.SelectedPath;
        }
    }

    private async Task<bool> AddAllUrlsAsync(bool startQueue)
    {
        var urls = UrlsBox.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) &&
                        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (urls.Count == 0)
        {
            System.Windows.MessageBox.Show(
                this,
                LocalizationManager.Get("Loc_Batch_NoValid", "No valid http:// or https:// URLs found."),
                "IDM Clone",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        string saveDir = string.IsNullOrWhiteSpace(SaveDirBox.Text)
            ? _manager.Settings.DefaultSaveDirectory
            : SaveDirBox.Text.Trim();
        Directory.CreateDirectory(saveDir);

        string targetQueue = QueueCombo.SelectedItem as string ?? DownloadQueue.MainQueueName;
        SelectedQueueName = targetQueue;

        foreach (string url in urls)
        {
            string fileName = HttpMetadataProber.ResolveFileName(null, null, url, null);
            await _manager.AddDownloadAsync(
                url,
                fileName,
                saveDir,
                CategoryClassifier.FromFileName(fileName),
                startImmediately: false,
                queueName: targetQueue);
            AddedCount++;
        }

        StartQueueImmediately = startQueue;
        if (startQueue)
        {
            _manager.StartQueue(targetQueue);
        }

        return true;
    }

    private async void AddOnlyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (await AddAllUrlsAsync(startQueue: false))
            DialogResult = true;
    }

    private async void AddStartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (await AddAllUrlsAsync(startQueue: true))
            DialogResult = true;
    }
}