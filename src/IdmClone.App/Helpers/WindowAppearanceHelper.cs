using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace IdmClone.App.Helpers;

public static class WindowAppearanceHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static readonly Uri IconPackUri = new("pack://application:,,,/Assets/idmclone.ico", UriKind.Absolute);

    public static void ApplyWindowChrome(Window window, bool isDark)
    {
        try
        {
            window.Icon ??= BitmapFrame.Create(IconPackUri);
        }
        catch
        {
            // Ignore missing resource in design-time
        }

        void SetTitleBarDark(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
                return;

            int val = isDark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref val, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref val, sizeof(int));
            }
        }

        var helper = new WindowInteropHelper(window);
        if (helper.Handle != IntPtr.Zero)
        {
            SetTitleBarDark(helper.Handle);
        }
        else
        {
            window.SourceInitialized += (_, _) =>
            {
                SetTitleBarDark(new WindowInteropHelper(window).Handle);
            };
        }
    }

    public static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var info = System.Windows.Application.GetResourceStream(IconPackUri);
            if (info != null)
            {
                using var stream = info.Stream;
                return new System.Drawing.Icon(stream);
            }
        }
        catch
        {
            // Fallback below
        }

        return System.Drawing.SystemIcons.Application;
    }
}
