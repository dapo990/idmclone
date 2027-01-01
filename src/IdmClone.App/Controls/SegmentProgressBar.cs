using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using IdmClone.Core.Models;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;

namespace IdmClone.App.Controls;

/// <summary>
/// Renders IDM's iconic multi-segment chunk progress bar: crisp white track, bright pink/magenta start-position vertical lines,
/// vibrant cobalt-blue downloaded fills, and 30 FPS sweeping sheen + glowing leading tips + merging wave.
/// </summary>
public sealed class SegmentProgressBar : FrameworkElement
{
    public static readonly DependencyProperty TotalBytesProperty =
        DependencyProperty.Register(nameof(TotalBytes), typeof(long?), typeof(SegmentProgressBar),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SegmentsProperty =
        DependencyProperty.Register(nameof(Segments), typeof(IReadOnlyList<DownloadSegment>), typeof(SegmentProgressBar),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsCompletedProperty =
        DependencyProperty.Register(nameof(IsCompleted), typeof(bool), typeof(SegmentProgressBar),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsAnimatingProperty =
        DependencyProperty.Register(nameof(IsAnimating), typeof(bool), typeof(SegmentProgressBar),
            new FrameworkPropertyMetadata(false, OnAnimPropertyChanged));

    public static readonly DependencyProperty IsMergingProperty =
        DependencyProperty.Register(nameof(IsMerging), typeof(bool), typeof(SegmentProgressBar),
            new FrameworkPropertyMetadata(false, OnAnimPropertyChanged));

    public static readonly DependencyProperty TrackBrushProperty =
        DependencyProperty.Register(nameof(TrackBrush), typeof(MediaBrush), typeof(SegmentProgressBar),
            new FrameworkPropertyMetadata(new SolidColorBrush(MediaColor.FromRgb(255, 255, 255)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty =
        DependencyProperty.Register(nameof(FillBrush), typeof(MediaBrush), typeof(SegmentProgressBar),
            new FrameworkPropertyMetadata(new SolidColorBrush(MediaColor.FromRgb(31, 122, 224)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CompletedBrushProperty =
        DependencyProperty.Register(nameof(CompletedBrush), typeof(MediaBrush), typeof(SegmentProgressBar),
            new FrameworkPropertyMetadata(new SolidColorBrush(MediaColor.FromRgb(6, 176, 37)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BorderBrushProperty =
        DependencyProperty.Register(nameof(BorderBrush), typeof(MediaBrush), typeof(SegmentProgressBar),
            new FrameworkPropertyMetadata(new SolidColorBrush(MediaColor.FromRgb(160, 160, 160)), FrameworkPropertyMetadataOptions.AffectsRender));

    // Classic IDM vibrant cobalt blue segment bars
    private static readonly LinearGradientBrush CobaltBlueFill = CreateGlossyBrush(
        MediaColor.FromRgb(102, 181, 255),
        MediaColor.FromRgb(31, 122, 224),
        MediaColor.FromRgb(18, 93, 192));

    private static readonly LinearGradientBrush GlossyGreenFill = CreateGlossyBrush(
        MediaColor.FromRgb(140, 238, 160),
        MediaColor.FromRgb(18, 178, 46),
        MediaColor.FromRgb(10, 138, 34));

    // Signature IDM PINK / MAGENTA vertical start-position boundary marker (1.5px sharp full-height)
    private static readonly MediaPen PinkStartLinePen = CreateFrozenPen(MediaColor.FromRgb(245, 36, 152), 1.5);
    private static readonly MediaPen InnerShadowPen = CreateFrozenPen(MediaColor.FromArgb(26, 0, 0, 0), 1.0);
    private static readonly MediaPen GlossHighlightPen = CreateFrozenPen(MediaColor.FromArgb(110, 255, 255, 255), 1.0);

    private readonly DispatcherTimer _animTimer;
    private double _animPhase;

    public SegmentProgressBar()
    {
        _animTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _animTimer.Tick += (_, _) =>
        {
            _animPhase = (_animPhase + 0.032) % 1.0;
            InvalidateVisual();
        };

        Loaded += (_, _) => UpdateTimerState();
        Unloaded += (_, _) => _animTimer.Stop();
        IsVisibleChanged += (_, _) => UpdateTimerState();
    }

    public long? TotalBytes
    {
        get => (long?)GetValue(TotalBytesProperty);
        set => SetValue(TotalBytesProperty, value);
    }

    public IReadOnlyList<DownloadSegment>? Segments
    {
        get => (IReadOnlyList<DownloadSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public bool IsCompleted
    {
        get => (bool)GetValue(IsCompletedProperty);
        set => SetValue(IsCompletedProperty, value);
    }

    public bool IsAnimating
    {
        get => (bool)GetValue(IsAnimatingProperty);
        set => SetValue(IsAnimatingProperty, value);
    }

    public bool IsMerging
    {
        get => (bool)GetValue(IsMergingProperty);
        set => SetValue(IsMergingProperty, value);
    }

    public MediaBrush TrackBrush
    {
        get => (MediaBrush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public MediaBrush FillBrush
    {
        get => (MediaBrush)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public MediaBrush CompletedBrush
    {
        get => (MediaBrush)GetValue(CompletedBrushProperty);
        set => SetValue(CompletedBrushProperty, value);
    }

    public MediaBrush BorderBrush
    {
        get => (MediaBrush)GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    private static void OnAnimPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SegmentProgressBar bar)
        {
            bar.UpdateTimerState();
            bar.InvalidateVisual();
        }
    }

    private void UpdateTimerState()
    {
        bool shouldRun = IsLoaded && IsVisible && (IsAnimating || IsMerging) && !IsCompleted;
        if (shouldRun)
        {
            if (!_animTimer.IsEnabled)
                _animTimer.Start();
        }
        else if (_animTimer.IsEnabled)
        {
            _animTimer.Stop();
        }
    }

    private static LinearGradientBrush CreateGlossyBrush(MediaColor top, MediaColor mid, MediaColor bottom)
    {
        var g = new LinearGradientBrush
        {
            StartPoint = new MediaPoint(0, 0),
            EndPoint = new MediaPoint(0, 1)
        };
        g.GradientStops.Add(new GradientStop(top, 0.0));
        g.GradientStops.Add(new GradientStop(mid, 0.45));
        g.GradientStops.Add(new GradientStop(bottom, 1.0));
        g.Freeze();
        return g;
    }

    private static MediaPen CreateFrozenPen(MediaColor c, double thickness)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        var p = new MediaPen(b, thickness);
        p.Freeze();
        return p;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 2 || h <= 2)
            return;

        // Sharp Win32 square border & pure white/charcoal track
        dc.DrawRectangle(TrackBrush, null, new Rect(0, 0, w, h));
        dc.DrawLine(InnerShadowPen, new MediaPoint(1, 1.5), new MediaPoint(w - 1, 1.5));

        double innerW = Math.Max(1, w - 2);
        double innerH = Math.Max(1, h - 2);

        if (IsCompleted)
        {
            dc.DrawRectangle(GlossyGreenFill, null, new Rect(1, 1, innerW, innerH));
            dc.DrawLine(GlossHighlightPen, new MediaPoint(1, 1.5), new MediaPoint(w - 1, 1.5));
        }
        else if (TotalBytes is > 0 && Segments is { Count: > 0 })
        {
            double total = TotalBytes.Value;
            double pulse = 0.5 + 0.5 * Math.Sin(_animPhase * Math.PI * 2.0);
            var tickXs = new List<double>(Segments.Count);

            // Pass 1: Draw all cobalt-blue segment downloaded fills & animations
            foreach (var seg in Segments)
            {
                if (seg.EndByte < seg.StartByte)
                    continue;

                double xStart = Math.Clamp(1 + (seg.StartByte / total * innerW), 1, w - 1);
                double segWidth = Math.Max(0, (seg.EndByte - seg.StartByte + 1) / total * innerW);
                double doneBytes = Math.Clamp(seg.DownloadedBytes, 0, seg.TotalBytes);
                double doneWidth = segWidth * (doneBytes / Math.Max(1.0, seg.TotalBytes));
                tickXs.Add(xStart);

                if (doneWidth > 0.4)
                {
                    double clampedDoneW = Math.Min(doneWidth, (w - 1) - xStart);
                    if (clampedDoneW <= 0)
                        continue;

                    var segRect = new Rect(xStart, 1, clampedDoneW, innerH);
                    dc.DrawRectangle(CobaltBlueFill, null, segRect);
                    if (clampedDoneW > 2)
                    {
                        dc.DrawLine(GlossHighlightPen, new MediaPoint(xStart, 1.5), new MediaPoint(xStart + clampedDoneW, 1.5));
                    }

                    // Sweeping sheen & pulsing bright cyan-white leading edge tip while actively receiving
                    if (IsAnimating && seg.Status == SegmentStatus.Receiving && clampedDoneW > 3)
                    {
                        double sheenW = Math.Clamp(clampedDoneW * 0.38, 10, 30);
                        double sheenX = xStart + (_animPhase * (clampedDoneW + sheenW)) - sheenW;
                        var sheenBrush = new LinearGradientBrush
                        {
                            StartPoint = new MediaPoint(0, 0),
                            EndPoint = new MediaPoint(1, 0)
                        };
                        sheenBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0, 255, 255, 255), 0.0));
                        sheenBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(130, 255, 255, 255), 0.5));
                        sheenBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0, 255, 255, 255), 1.0));

                        dc.PushClip(new RectangleGeometry(segRect));
                        dc.DrawRectangle(sheenBrush, null, new Rect(sheenX, 1, sheenW, innerH));
                        dc.Pop();

                        byte tipAlpha = (byte)(155 + (int)(100 * pulse));
                        var tipBrush = new SolidColorBrush(MediaColor.FromArgb(tipAlpha, 195, 245, 255));
                        double tipX = Math.Max(xStart, xStart + clampedDoneW - 2.5);
                        dc.DrawRectangle(tipBrush, null, new Rect(tipX, 1, Math.Min(2.5, xStart + clampedDoneW - tipX), innerH));
                    }
                }
                else if (IsAnimating && seg.Status == SegmentStatus.Connecting)
                {
                    byte connAlpha = (byte)(110 + (int)(135 * pulse));
                    var connBrush = new SolidColorBrush(MediaColor.FromArgb(connAlpha, 60, 155, 255));
                    dc.DrawRectangle(connBrush, null, new Rect(xStart, 1, Math.Min(3.5, Math.Max(2, segWidth)), innerH));
                }
            }

            // Pass 2: Draw IDM's iconic PINK/MAGENTA vertical start-position lines ON TOP so every connection boundary stands out clearly
            foreach (double tx in tickXs)
            {
                double lineX = Math.Clamp(Math.Round(tx) + 0.5, 1.5, w - 1.5);
                dc.DrawLine(PinkStartLinePen, new MediaPoint(lineX, 1), new MediaPoint(lineX, h - 1));
            }

            // Pass 3: Smooth emerald merging wave when rebuilding segments into target file
            if (IsMerging)
            {
                double waveW = Math.Max(40, innerW * 0.26);
                double waveX = 1 + (_animPhase * (innerW + waveW)) - waveW;
                var mergeBrush = new LinearGradientBrush
                {
                    StartPoint = new MediaPoint(0, 0),
                    EndPoint = new MediaPoint(1, 0)
                };
                mergeBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0, 16, 185, 70), 0.0));
                mergeBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(185, 110, 245, 150), 0.5));
                mergeBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0, 16, 185, 70), 1.0));

                dc.PushClip(new RectangleGeometry(new Rect(1, 1, innerW, innerH)));
                dc.DrawRectangle(mergeBrush, null, new Rect(waveX, 1, waveW, innerH));
                dc.Pop();
            }
        }

        var borderPen = new MediaPen(BorderBrush, 1.0);
        dc.DrawRectangle(MediaBrushes.Transparent, borderPen, new Rect(0.5, 0.5, w - 1, h - 1));
    }
}