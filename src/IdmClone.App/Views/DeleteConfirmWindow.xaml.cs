using System.Windows;
using IdmClone.App.Helpers;
using IdmClone.App.Themes;

namespace IdmClone.App.Views;

public partial class DeleteConfirmWindow : Window
{
    public bool DeleteDownloadedFiles => DeleteFilesCheckBox.IsChecked == true;

    public DeleteConfirmWindow(string promptMessage, string? singleFileName = null, bool precheckDeleteFile = false)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);

        PromptMessageText.Text = promptMessage;
        if (!string.IsNullOrWhiteSpace(singleFileName))
        {
            TargetFileNameText.Text = singleFileName;
            TargetFileNameText.Visibility = Visibility.Visible;
        }

        // Unchecked by default unless explicitly invoked from "Delete File from Disk"
        DeleteFilesCheckBox.IsChecked = precheckDeleteFile;
    }

    private void OkBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
