using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;

namespace IdmClone.App.Controls;

/// <summary>
/// Classic Win32/IDM square Windows Aero green gloss progress bar with 30 FPS sweeping sheen and indeterminate pulse.
/// </summary>
public sealed class IdmProgressBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(IdmProgressBar),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(IdmProgressBar),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(IdmProgressBar),
            new FrameworkPropertyMetadata(false, OnAnimationStateChanged));

    public static readonly DependencyProperty IsIndeterminateProperty =
        DependencyProperty.Register(nameof(IsIndeterminate), typeof(bool), typeof(IdmProgressBar),
            new FrameworkPropertyMetadata(false, OnAnimationStateChanged));

    public static readonly DependencyProperty IsPausedProperty =
        DependencyProperty.Register(nameof(IsPaused), typeof(bool), typeof(IdmProgressBar),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsErrorProperty =
        DependencyProperty.Register(nameof(IsError), typeof(bool), typeof(IdmProgressBar),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty =
        DependencyProperty.Register(nameof(TrackBrush), typeof(MediaBrush), typeof(IdmProgressBar),
            new FrameworkPropertyMetadata(CreateFrozenBrush(230, 230, 230), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BorderBrushProperty =
        DependencyProperty.Register(nameof(BorderBrush), typeof(MediaBrush), typeof(IdmProgressBar),
            new FrameworkPropertyMetadata(CreateFrozenBrush(188, 188, 188), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TextBrushProperty =
        DependencyProperty.Register(nameof(TextBrush), typeof(MediaBrush), typeof(IdmProgressBar),
            new FrameworkPropertyMetadata(CreateFrozenBrush(0, 0, 0), FrameworkPropertyMetadataOptions.AffectsRender));

    // Authentic classic Windows Vista/7/10 Aero 2-band green gloss
    private static readonly LinearGradientBrush AeroGreenGloss = CreateAeroGloss(
        MediaColor.FromRgb(205, 255, 205),
        MediaColor.FromRgb(152, 234, 152),
        MediaColor.FromRgb(6, 176, 37),
        MediaColor.FromRgb(40, 212, 70));

    private static readonly LinearGradientBrush AmberGloss = CreateAeroGloss(
        MediaColor.FromRgb(255, 236, 179),
        MediaColor.FromRgb(248, 200, 90),
        MediaColor.FromRgb(217, 132, 12),
        MediaColor.FromRgb(234, 156, 36));

    private static readonly LinearGradientBrush RedGloss = CreateAeroGloss(
        MediaColor.FromRgb(255, 205, 205),
        MediaColor.FromRgb(244, 130, 130),
        MediaColor.FromRgb(206, 36, 36),
        MediaColor.FromRgb(226, 62, 62));

    private static readonly MediaPen TopHighlightPen = CreateFrozenPen(MediaColor.FromArgb(145, 255, 255, 255), 1.0);
    private static readonly MediaPen InnerTrackShadowPen = CreateFrozenPen(MediaColor.FromArgb(32, 0, 0, 0), 1.0);
    private static readonly Typeface LabelTypeface = new("Segoe UI");

    private readonly DispatcherTimer _timer;
    private double _phase;

    public IdmProgressBar()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _timer.Tick += (_, _) =>
        {
            _phase = (_phase + 0.024) % 1.0;
            InvalidateVisual();
        };

        Loaded += (_, _) => UpdateTimerState();
        Unloaded += (_, _) => _timer.Stop();
        IsVisibleChanged += (_, _) => UpdateTimerState();
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public bool IsIndeterminate
    {
        get => (bool)GetValue(IsIndeterminateProperty);
        set => SetValue(IsIndeterminateProperty, value);
    }

    public bool IsPaused
    {
        get => (bool)GetValue(IsPausedProperty);
        set => SetValue(IsPausedProperty, value);
    }

    public bool IsError
    {
        get => (bool)GetValue(IsErrorProperty);
        set => SetValue(IsErrorProperty, value);
    }

    public MediaBrush TrackBrush
    {
        get => (MediaBrush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public MediaBrush BorderBrush
    {
        get => (MediaBrush)GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    public MediaBrush TextBrush
    {
        get => (MediaBrush)GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    private static void OnAnimationStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is IdmProgressBar bar)
        {
            bar.UpdateTimerState();
            bar.InvalidateVisual();
        }
    }

    private void UpdateTimerState()
    {
        bool shouldRun = IsLoaded && IsVisible && (IsActive || IsIndeterminate) && !IsPaused && !IsError;
        if (shouldRun)
        {
            if (!_timer.IsEnabled)
                _timer.Start();
        }
        else if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 2 || h <= 2)
            return;

        // Sharp square Win32 track + subtle inner top/left shadow
        dc.DrawRectangle(TrackBrush, null, new Rect(0, 0, w, h));
        dc.DrawLine(InnerTrackShadowPen, new MediaPoint(1, 1.5), new MediaPoint(w - 1, 1.5));
        dc.DrawLine(InnerTrackShadowPen, new MediaPoint(1.5, 1), new MediaPoint(1.5, h - 1));

        double innerW = Math.Max(0, w - 2);
        double innerH = Math.Max(1, h - 2);
        MediaBrush fillBrush = IsError ? RedGloss : IsPaused ? AmberGloss : AeroGreenGloss;
        Rect? activeFillRect = null;

        if (IsIndeterminate && !IsPaused && !IsError)
        {
            double pulseW = Math.Max(42, innerW * 0.28);
            double x = 1 + (_phase * (innerW + pulseW)) - pulseW;
            dc.PushClip(new RectangleGeometry(new Rect(1, 1, innerW, innerH)));
            dc.DrawRectangle(fillBrush, null, new Rect(x, 1, pulseW, innerH));
            dc.DrawLine(TopHighlightPen, new MediaPoint(x, 1.5), new MediaPoint(x + pulseW, 1.5));
            dc.Pop();
            activeFillRect = new Rect(Math.Max(1, x), 1, Math.Max(0, Math.Min(1 + innerW, x + pulseW) - Math.Max(1, x)), innerH);
        }
        else
        {
            double pct = Math.Clamp(Value, 0.0, 100.0) / 100.0;
            double fillW = innerW * pct;
            if (fillW > 0.5)
            {
                var fillRect = new Rect(1, 1, fillW, innerH);
                activeFillRect = fillRect;
                dc.DrawRectangle(fillBrush, null, fillRect);
                if (fillW > 2)
                {
                    dc.DrawLine(TopHighlightPen, new MediaPoint(1, 1.5), new MediaPoint(1 + fillW, 1.5));
                }

                if (IsActive && !IsPaused && !IsError && fillW > 8)
                {
                    double sheenW = Math.Clamp(fillW * 0.36, 30, 80);
                    double sheenX = 1 + (_phase * (fillW + sheenW)) - sheenW;

                    var sheenBrush = new LinearGradientBrush
                    {
                        StartPoint = new MediaPoint(0, 0),
                        EndPoint = new MediaPoint(1, 0)
                    };
                    sheenBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0, 255, 255, 255), 0.0));
                    sheenBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(115, 255, 255, 255), 0.5));
                    sheenBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0, 255, 255, 255), 1.0));

                    dc.PushClip(new RectangleGeometry(fillRect));
                    dc.DrawRectangle(sheenBrush, null, new Rect(sheenX, 1, sheenW, innerH));
                    dc.Pop();
                }
            }
        }

        var borderPen = new MediaPen(BorderBrush, 1.0);
        dc.DrawRectangle(MediaBrushes.Transparent, borderPen, new Rect(0.5, 0.5, w - 1, h - 1));

        if (!string.IsNullOrEmpty(Text))
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double fontSize = Math.Clamp(h * 0.62, 10.0, 11.5);
            var ftDark = CreateLabelText(Text, fontSize, TextBrush, w, dpi);
            double tx = Math.Max(4, (w - ftDark.Width) * 0.5);
            double ty = Math.Max(0, (h - ftDark.Height) * 0.5 - 0.5);

            dc.DrawText(ftDark, new MediaPoint(tx, ty));

            if (activeFillRect is { Width: > 1 } clipRect)
            {
                var fillTextBrush = IsError ? MediaBrushes.White : MediaBrushes.Black;
                var ftOverFill = CreateLabelText(Text, fontSize, fillTextBrush, w, dpi);
                dc.PushClip(new RectangleGeometry(clipRect));
                dc.DrawText(ftOverFill, new MediaPoint(tx, ty));
                dc.Pop();
            }
        }
    }

    private static FormattedText CreateLabelText(string text, double fontSize, MediaBrush brush, double totalWidth, double dpi)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            LabelTypeface,
            fontSize,
            brush,
            dpi);
        ft.SetFontWeight(FontWeights.SemiBold);
        ft.MaxTextWidth = Math.Max(1, totalWidth - 8);
        ft.Trimming = TextTrimming.CharacterEllipsis;
        ft.MaxLineCount = 1;
        return ft;
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(MediaColor.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static MediaPen CreateFrozenPen(MediaColor c, double thickness)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        var pen = new MediaPen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private static LinearGradientBrush CreateAeroGloss(MediaColor topLight, MediaColor midLight, MediaColor midDark, MediaColor bottom)
    {
        var g = new LinearGradientBrush
        {
            StartPoint = new MediaPoint(0, 0),
            EndPoint = new MediaPoint(0, 1)
        };
        g.GradientStops.Add(new GradientStop(topLight, 0.0));
        g.GradientStops.Add(new GradientStop(midLight, 0.44));
        g.GradientStops.Add(new GradientStop(midDark, 0.46));
        g.GradientStops.Add(new GradientStop(bottom, 1.0));
        g.Freeze();
        return g;
    }
}