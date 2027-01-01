using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaPixelFormats = System.Windows.Media.PixelFormats;

namespace IdmClone.App.Helpers;

public static class WindowSnapshotHelper
{
    private static int _sequence;

    public static void CaptureOpenWindows(string outputDirectory)
    {
        var app = System.Windows.Application.Current;
        if (app == null)
            return;

        Directory.CreateDirectory(outputDirectory);
        int seq = Interlocked.Increment(ref _sequence);

        foreach (Window win in app.Windows)
        {
            if (!win.IsVisible || win.Content is not FrameworkElement root)
                continue;

            double w = root.ActualWidth;
            double h = root.ActualHeight;
            if (w < 50 || h < 50)
                continue;

            var offset = VisualTreeHelper.GetOffset(root);
            double totalW = w + Math.Max(0, offset.X) * 2;
            double totalH = h + Math.Max(0, offset.Y) * 2;

            var source = PresentationSource.FromVisual(win);
            double dpiScaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiScaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            int pxW = Math.Max(1, (int)Math.Ceiling(totalW * dpiScaleX));
            int pxH = Math.Max(1, (int)Math.Ceiling(totalH * dpiScaleY));

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(win.Background ?? System.Windows.Media.Brushes.White, null, new Rect(0, 0, totalW, totalH));
                var vb = new VisualBrush(root)
                {
                    Stretch = Stretch.None,
                    AlignmentX = AlignmentX.Left,
                    AlignmentY = AlignmentY.Top
                };
                dc.DrawRectangle(vb, null, new Rect(Math.Max(0, offset.X), Math.Max(0, offset.Y), w, h));
            }

            var rtb = new RenderTargetBitmap(pxW, pxH, 96.0 * dpiScaleX, 96.0 * dpiScaleY, MediaPixelFormats.Pbgra32);
            rtb.Render(dv);

            string tag = win is MainWindow ? "main"
                : win is Views.DownloadProgressWindow ? "progress"
                : win is Views.PowerActionCountdownWindow ? "countdown"
                : win is Views.SchedulerWindow ? "scheduler"
                : "dialog";
            string filePath = Path.Combine(outputDirectory, $"snap_{seq:D3}_{tag}.png");

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(filePath))
            {
                encoder.Save(fs);
            }

            if (win is Views.DownloadProgressWindow)
            {
                string metaPath = Path.Combine(outputDirectory, "progress_meta.json");
                IReadOnlyList<string> trayItems = app.MainWindow is MainWindow mw
                    ? mw.GetTrayMenuPreviewItems()
                    : Array.Empty<string>();
                bool hasActiveTrayEntry = trayItems.Any(t => t.Contains('\u2014'));
                if (!File.Exists(metaPath) || hasActiveTrayEntry)
                {
                    string metaJson = JsonSerializer.Serialize(new
                    {
                        resizeMode = win.ResizeMode.ToString(),
                        showInTaskbar = win.ShowInTaskbar,
                        width = win.ActualWidth,
                        height = win.ActualHeight,
                        trayItems
                    }, new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(metaPath, metaJson, new UTF8Encoding(false));
                }
            }
        }
    }
}
