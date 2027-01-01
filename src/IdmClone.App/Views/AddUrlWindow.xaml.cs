using System.Windows;
using IdmClone.App.Helpers;
using IdmClone.App.Localization;
using IdmClone.App.Themes;

namespace IdmClone.App.Views;

public partial class AddUrlWindow : Window
{
    public string Url => UrlTextBox.Text.Trim();
    public string? Referer => string.IsNullOrWhiteSpace(RefererTextBox.Text) ? null : RefererTextBox.Text.Trim();
    public string? Cookies => string.IsNullOrWhiteSpace(CookieTextBox.Text) ? null : CookieTextBox.Text.Trim();
    public string? UserAgent => string.IsNullOrWhiteSpace(UserAgentTextBox.Text) ? null : UserAgentTextBox.Text.Trim();

    public AddUrlWindow()
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyWindowChrome(this, ThemeManager.IsDark);
        Loaded += (_, _) =>
        {
            TryPrefillFromClipboard();
            UrlTextBox.Focus();
            UrlTextBox.SelectAll();
        };
    }

    private void TryPrefillFromClipboard()
    {
        try
        {
            if (System.Windows.Clipboard.ContainsText())
            {
                string text = System.Windows.Clipboard.GetText().Trim();
                if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    UrlTextBox.Text = text;
                }
            }
        }
        catch
        {
        }
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            StatusText.Text = LocalizationManager.Get("Loc_AddUrl_Invalid", "Please enter a valid http:// or https:// URL.");
            return;
        }

        DialogResult = true;
    }
}
