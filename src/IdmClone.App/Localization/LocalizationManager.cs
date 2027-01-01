using System.Windows;

namespace IdmClone.App.Localization;

public static class LocalizationManager
{
    public static string CurrentLanguage { get; private set; } = "vi";

    public static event Action? LanguageChanged;

    public static void Apply(string? language)
    {
        string normalized = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";
        CurrentLanguage = normalized;

        var app = System.Windows.Application.Current;
        if (app == null)
            return;

        var uri = new Uri($"Localization/Strings.{normalized}.xaml", UriKind.Relative);
        var dict = new ResourceDictionary { Source = uri };

        var merged = app.Resources.MergedDictionaries;
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            var src = merged[i].Source?.OriginalString ?? string.Empty;
            if (src.Contains("Strings.en.xaml", StringComparison.OrdinalIgnoreCase) ||
                src.Contains("Strings.vi.xaml", StringComparison.OrdinalIgnoreCase))
            {
                merged.RemoveAt(i);
            }
        }

        merged.Add(dict);
        LanguageChanged?.Invoke();
    }

    public static string Get(string key, string fallback = "")
    {
        var app = System.Windows.Application.Current;
        if (app != null && app.TryFindResource(key) is string val)
            return val;
        return fallback;
    }

    public static string Format(string key, params object[] args)
    {
        string template = Get(key, string.Empty);
        if (string.IsNullOrEmpty(template))
            return string.Join(" ", args);
        return string.Format(template, args);
    }
}
