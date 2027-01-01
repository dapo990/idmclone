using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using IdmClone.Core.Models;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;

namespace IdmClone.App.Helpers;

public static class CategoryIconHelper
{
    private static readonly Geometry CompressedGeo = Geometry.Parse("M4,3 H20 V21 H4 Z M10,3 V21 M10,7 H14 V9 H10 M10,11 H14 V13 H10 M10,15 H14 V17 H10");
    private static readonly Geometry DocumentsGeo = Geometry.Parse("M5,2 H15 L19,6 V22 H5 Z M15,2 V6 H19 M8,10 H16 M8,14 H16 M8,18 H13");
    private static readonly Geometry MusicGeo = Geometry.Parse("M9,19 A3,3 0 1,1 9,13 A3,3 0 1,1 9,19 M12,16 V4 L20,2 V14 M17,17 A3,3 0 1,1 17,11");
    private static readonly Geometry ProgramsGeo = Geometry.Parse("M3,4 H21 V20 H3 Z M3,9 H21 M7,13 L10,15.5 L7,18 M12,18 H17");
    private static readonly Geometry VideoGeo = Geometry.Parse("M2,5 H17 V19 H2 Z M17,9.5 L22,6.5 V17.5 L17,14.5 Z");
    private static readonly Geometry GeneralGeo = Geometry.Parse("M6,2 H15 L19,6 V22 H6 Z M15,2 V6 H19");

    private static readonly SolidColorBrush CompressedBrush = CreateFrozenBrush(217, 138, 22);
    private static readonly SolidColorBrush DocumentsBrush = CreateFrozenBrush(43, 124, 211);
    private static readonly SolidColorBrush MusicBrush = CreateFrozenBrush(31, 164, 99);
    private static readonly SolidColorBrush ProgramsBrush = CreateFrozenBrush(91, 103, 202);
    private static readonly SolidColorBrush VideoBrush = CreateFrozenBrush(217, 65, 65);
    private static readonly SolidColorBrush GeneralBrush = CreateFrozenBrush(100, 116, 139);

    public static readonly DrawingImage CompressedImage = BuildCompressedIcon();
    public static readonly DrawingImage DocumentsImage = BuildDocumentsIcon();
    public static readonly DrawingImage MusicImage = BuildMusicIcon();
    public static readonly DrawingImage ProgramsImage = BuildProgramsIcon();
    public static readonly DrawingImage VideoImage = BuildVideoIcon();
    public static readonly DrawingImage GeneralImage = BuildGeneralIcon();

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(MediaColor.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static MediaPen CreateFrozenPen(byte r, byte g, byte b, double thickness = 1.0)
    {
        var pen = new MediaPen(CreateFrozenBrush(r, g, b), thickness);
        pen.Freeze();
        return pen;
    }

    private static DrawingImage FreezeImage(DrawingGroup group)
    {
        // Invisible frame ensures consistent 24x24 viewbox alignment
        group.Children.Insert(0, new GeometryDrawing(
            MediaBrushes.Transparent,
            null,
            new RectangleGeometry(new Rect(0, 0, 24, 24))));
        group.Freeze();
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    private static DrawingImage BuildCompressedIcon()
    {
        var g = new DrawingGroup();
        var purpleGrad = new LinearGradientBrush(MediaColor.FromRgb(186, 85, 211), MediaColor.FromRgb(120, 40, 145), new MediaPoint(0, 0), new MediaPoint(0, 1));
        purpleGrad.Freeze();
        var blueGrad = new LinearGradientBrush(MediaColor.FromRgb(74, 152, 247), MediaColor.FromRgb(30, 88, 185), new MediaPoint(0, 0), new MediaPoint(0, 1));
        blueGrad.Freeze();
        var greenGrad = new LinearGradientBrush(MediaColor.FromRgb(56, 193, 114), MediaColor.FromRgb(22, 128, 68), new MediaPoint(0, 0), new MediaPoint(0, 1));
        greenGrad.Freeze();
        var goldGrad = new LinearGradientBrush(MediaColor.FromRgb(255, 232, 120), MediaColor.FromRgb(220, 165, 20), new MediaPoint(0, 0), new MediaPoint(1, 0));
        goldGrad.Freeze();

        // Top purple book, middle blue book, bottom green book
        g.Children.Add(new GeometryDrawing(purpleGrad, CreateFrozenPen(82, 26, 100, 0.9), new RectangleGeometry(new Rect(3, 2, 18, 6.2), 1, 1)));
        g.Children.Add(new GeometryDrawing(CreateFrozenBrush(245, 245, 245), null, new RectangleGeometry(new Rect(4.2, 6.6, 15.6, 1.3))));
        g.Children.Add(new GeometryDrawing(blueGrad, CreateFrozenPen(20, 62, 138, 0.9), new RectangleGeometry(new Rect(3, 8.5, 18, 6.2), 1, 1)));
        g.Children.Add(new GeometryDrawing(CreateFrozenBrush(245, 245, 245), null, new RectangleGeometry(new Rect(4.2, 13.1, 15.6, 1.3))));
        g.Children.Add(new GeometryDrawing(greenGrad, CreateFrozenPen(14, 92, 48, 0.9), new RectangleGeometry(new Rect(3, 15, 18, 6.5), 1, 1)));
        g.Children.Add(new GeometryDrawing(CreateFrozenBrush(245, 245, 245), null, new RectangleGeometry(new Rect(4.2, 19.7, 15.6, 1.3))));

        // Classic golden clasp belt & buckle down center
        g.Children.Add(new GeometryDrawing(goldGrad, CreateFrozenPen(158, 114, 12, 0.9), new RectangleGeometry(new Rect(10.2, 1.5, 3.6, 20.8))));
        g.Children.Add(new GeometryDrawing(CreateFrozenBrush(255, 245, 185), CreateFrozenPen(140, 98, 8, 0.9), new RectangleGeometry(new Rect(9.3, 9.6, 5.4, 4.4), 0.6, 0.6)));
        return FreezeImage(g);
    }

    private static DrawingImage BuildDocumentsIcon()
    {
        var g = new DrawingGroup();
        var paperGrad = new LinearGradientBrush(MediaColor.FromRgb(255, 255, 255), MediaColor.FromRgb(236, 242, 249), new MediaPoint(0, 0), new MediaPoint(1, 1));
        paperGrad.Freeze();
        g.Children.Add(new GeometryDrawing(paperGrad, CreateFrozenPen(110, 126, 146, 1.1), Geometry.Parse("M4,2 H15 L20,7 V22 H4 Z")));
        g.Children.Add(new GeometryDrawing(CreateFrozenBrush(209, 222, 238), CreateFrozenPen(110, 126, 146, 1.0), Geometry.Parse("M15,2 V7 H20 Z")));
        var linePen = CreateFrozenPen(43, 124, 211, 1.5);
        g.Children.Add(new GeometryDrawing(null, linePen, Geometry.Parse("M7,10.5 H17 M7,14 H17 M7,17.5 H13.5")));
        return FreezeImage(g);
    }

    private static DrawingImage BuildMusicIcon()
    {
        var g = new DrawingGroup();
        var noteGrad = new LinearGradientBrush(MediaColor.FromRgb(56, 214, 130), MediaColor.FromRgb(20, 122, 68), new MediaPoint(0, 0), new MediaPoint(0, 1));
        noteGrad.Freeze();
        g.Children.Add(new GeometryDrawing(noteGrad, CreateFrozenPen(14, 92, 50, 0.9),
            Geometry.Parse("M9.5,5 V16.5 A3,2.6 0 1,1 7.2,14.5 C7.9,14.5 8.5,14.7 8.5,14.9 V4.2 L20,2 V14.2 A3,2.6 0 1,1 17.7,12.2 C18.4,12.2 19,12.4 19,12.6 V5.2 L9.5,7 Z")));
        return FreezeImage(g);
    }

    private static DrawingImage BuildProgramsIcon()
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(CreateFrozenBrush(255, 255, 255), CreateFrozenPen(95, 112, 134, 1.1), new RectangleGeometry(new Rect(2.5, 3.5, 19, 17), 1.2, 1.2)));
        var barGrad = new LinearGradientBrush(MediaColor.FromRgb(64, 145, 245), MediaColor.FromRgb(29, 92, 186), new MediaPoint(0, 0), new MediaPoint(0, 1));
        barGrad.Freeze();
        g.Children.Add(new GeometryDrawing(barGrad, null, new RectangleGeometry(new Rect(3, 4, 18, 4.5))));
        g.Children.Add(new GeometryDrawing(CreateFrozenBrush(235, 244, 255), null, new EllipseGeometry(new MediaPoint(18.5, 6.2), 1.0, 1.0)));
        g.Children.Add(new GeometryDrawing(CreateFrozenBrush(59, 130, 246), null, Geometry.Parse("M6.5,12 L10.5,14.8 L6.5,17.6 Z")));
        g.Children.Add(new GeometryDrawing(null, CreateFrozenPen(100, 116, 139, 1.4), Geometry.Parse("M12,13.5 H17.5 M12,16.5 H16")));
        return FreezeImage(g);
    }

    private static DrawingImage BuildVideoIcon()
    {
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(CreateFrozenBrush(42, 50, 62), CreateFrozenPen(24, 30, 38, 1.0), new RectangleGeometry(new Rect(2, 3.5, 20, 17), 1.2, 1.2)));
        var sprockets = CreateFrozenBrush(226, 234, 244);
        foreach (double y in new[] { 5.2, 9.2, 13.2, 17.2 })
        {
            g.Children.Add(new GeometryDrawing(sprockets, null, new RectangleGeometry(new Rect(3.4, y, 2.0, 1.8))));
            g.Children.Add(new GeometryDrawing(sprockets, null, new RectangleGeometry(new Rect(18.6, y, 2.0, 1.8))));
        }
        var screenGrad = new LinearGradientBrush(MediaColor.FromRgb(74, 182, 255), MediaColor.FromRgb(24, 110, 200), new MediaPoint(0, 0), new MediaPoint(0, 1));
        screenGrad.Freeze();
        g.Children.Add(new GeometryDrawing(screenGrad, null, new RectangleGeometry(new Rect(6.8, 5.5, 10.4, 13), 0.8, 0.8)));
        g.Children.Add(new GeometryDrawing(MediaBrushes.White, null, Geometry.Parse("M10.2,8.5 L15.2,12 L10.2,15.5 Z")));
        return FreezeImage(g);
    }

    private static DrawingImage BuildGeneralIcon()
    {
        var g = new DrawingGroup();
        var paperGrad = new LinearGradientBrush(MediaColor.FromRgb(255, 255, 255), MediaColor.FromRgb(234, 238, 244), new MediaPoint(0, 0), new MediaPoint(1, 1));
        paperGrad.Freeze();
        g.Children.Add(new GeometryDrawing(paperGrad, CreateFrozenPen(120, 132, 148, 1.1), Geometry.Parse("M5,2 H15 L19,6.5 V22 H5 Z")));
        g.Children.Add(new GeometryDrawing(CreateFrozenBrush(210, 218, 228), CreateFrozenPen(120, 132, 148, 1.0), Geometry.Parse("M15,2 V6.5 H19 Z")));
        return FreezeImage(g);
    }

    public static DrawingImage GetIcon(DownloadCategory category) => category switch
    {
        DownloadCategory.Compressed => CompressedImage,
        DownloadCategory.Documents => DocumentsImage,
        DownloadCategory.Music => MusicImage,
        DownloadCategory.Programs => ProgramsImage,
        DownloadCategory.Video => VideoImage,
        _ => GeneralImage
    };

    public static Geometry GetGeometry(DownloadCategory category) => category switch
    {
        DownloadCategory.Compressed => CompressedGeo,
        DownloadCategory.Documents => DocumentsGeo,
        DownloadCategory.Music => MusicGeo,
        DownloadCategory.Programs => ProgramsGeo,
        DownloadCategory.Video => VideoGeo,
        _ => GeneralGeo
    };

    public static SolidColorBrush GetBrush(DownloadCategory category) => category switch
    {
        DownloadCategory.Compressed => CompressedBrush,
        DownloadCategory.Documents => DocumentsBrush,
        DownloadCategory.Music => MusicBrush,
        DownloadCategory.Programs => ProgramsBrush,
        DownloadCategory.Video => VideoBrush,
        _ => GeneralBrush
    };
}

public sealed class CategoryToImageConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DownloadCategory cat ? CategoryIconHelper.GetIcon(cat) : CategoryIconHelper.GetIcon(DownloadCategory.General);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class CategoryToGeometryConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DownloadCategory cat ? CategoryIconHelper.GetGeometry(cat) : CategoryIconHelper.GetGeometry(DownloadCategory.General);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class CategoryToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DownloadCategory cat ? CategoryIconHelper.GetBrush(cat) : CategoryIconHelper.GetBrush(DownloadCategory.General);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}