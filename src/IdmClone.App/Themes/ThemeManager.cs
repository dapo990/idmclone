using System.Windows;
using IdmClone.App.Helpers;

namespace IdmClone.App.Themes;

public static class ThemeManager
{
    public static string CurrentTheme { get; private set; } = "Light";
    public static bool IsDark => string.Equals(CurrentTheme, "Dark", StringComparison.OrdinalIgnoreCase);

    public static void Apply(string? theme)
    {
        string normalized = string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase) ? "Dark" : "Light";
        CurrentTheme = normalized;

        var app = System.Windows.Application.Current;
        if (app == null)
            return;

        var uri = new Uri($"Themes/{normalized}Theme.xaml", UriKind.Relative);
        var dict = new ResourceDictionary { Source = uri };

        var merged = app.Resources.MergedDictionaries;
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            var src = merged[i].Source?.OriginalString ?? string.Empty;
            if (src.Contains("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                src.Contains("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase))
            {
                merged.RemoveAt(i);
            }
        }

        merged.Insert(0, dict);

        foreach (Window win in app.Windows)
        {
            WindowAppearanceHelper.ApplyWindowChrome(win, IsDark);
        }
    }
}
