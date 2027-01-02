using System.Diagnostics;
using System.IO;
using System.Windows;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Themes;
using IdmClone.Core.Models;

namespace IdmClone.App.Views;

public partial class DownloadCompleteWindow : Window
{
    private readonly DownloadItem _item;

    public DownloadCompleteWindow(DownloadItem item)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);

        _item = item;
        FileTypeIcon.Source = CategoryIconHelper.GetIcon(item.Category);
        FileNameText.Text = item.FileName;
        SavedToBox.Text = item.FullPath;
        SizeText.Text = LocalizationManager.Format("Loc_Done_Size", FormatHelper.FormatBytes(item.TotalBytes ?? item.DownloadedBytes));
    }

    private void OpenBtn_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_item.FullPath))
        {
            Process.Start(new ProcessStartInfo(_item.FullPath) { UseShellExecute = true });
        }
        Close();
    }

    private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_item.FullPath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_item.FullPath}\"") { UseShellExecute = true });
        }
        else if (Directory.Exists(_item.SaveDirectory))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_item.SaveDirectory}\"") { UseShellExecute = true });
        }
        Close();
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
