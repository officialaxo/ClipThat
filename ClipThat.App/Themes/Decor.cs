using System.Windows;
using System.Windows.Media;

namespace ClipThat.App.Themes;

/// <summary>Draws the framed themes: a pattern with depth behind the pages, and a border with triangles in its corners.</summary>
internal static class Decor
{
    public static void Background(DrawingContext d, Theme theme, Rect area, double scale = 1)
    {
        var glow = new RadialGradientBrush(Theme.Mix(theme.Base, theme.Accent, 0.17), Theme.Mix(theme.Base, Colors.Black, 0.45))
        { GradientOrigin = new Point(0.6, 0.1), Center = new Point(0.6, 0.25), RadiusX = 0.85, RadiusY = 0.95 };
        d.DrawRectangle(glow, null, area);
        var (tile, shape) = Pattern(theme.Scene);
        var pen = new Pen(new SolidColorBrush(Theme.Fade(theme.Accent, 0.1)), 1.2);
        var dark = new Pen(new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)), 1.2);
        var pattern = new DrawingGroup();
        // A dark copy just below makes the lines look carved in.
        pattern.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(tile))));
        pattern.Children.Add(new DrawingGroup { Transform = new TranslateTransform(0, 1.5), Children = { new GeometryDrawing(null, dark, shape) } });
        pattern.Children.Add(new GeometryDrawing(null, pen, shape));
        var brush = new DrawingBrush(pattern) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(tile), Viewport = new Rect(0, 0, tile.Width * scale, tile.Height * scale) };
        // Strongest at the top right, gone behind most of the text.
        var fade = new LinearGradientBrush(Colors.Black, Color.FromArgb(70, 0, 0, 0), new Point(1, 0), new Point(0.25, 0.9));
        d.PushOpacityMask(fade);
        d.DrawRectangle(brush, null, area);
        d.Pop();
    }

    private static (Size Tile, Geometry Shape) Pattern(string name) => name switch
    {
        "fans" => (new(64, 64), Geometry.Parse("M0,64 A32,32 0 0 1 64,64 M10,64 A22,22 0 0 1 54,64 M20,64 A12,12 0 0 1 44,64 M32,64 V32 M-32,32 A32,32 0 0 1 32,32 M-22,32 A22,22 0 0 1 22,32 M-12,32 A12,12 0 0 1 12,32 M0,32 V0 M32,32 A32,32 0 0 1 96,32 M42,32 A22,22 0 0 1 86,32 M52,32 A12,12 0 0 1 76,32 M64,32 V0")),
        "slashes" => (new(72, 72), Geometry.Parse("M-4,76 L76,-4 M14,76 L40,50 M46,44 L76,14 M-4,58 L22,32 M28,26 L58,-4 M-4,22 L22,-4 M50,76 L76,50")),
        "waves" => (new(48, 24), Geometry.Parse("M0,24 A24,24 0 0 1 48,24 M8,24 A16,16 0 0 1 40,24 M16,24 A8,8 0 0 1 32,24 M-24,12 A24,24 0 0 1 24,12 M24,12 A24,24 0 0 1 72,12")),
        "hexagons" => (new(60, 104), Geometry.Parse("M0,17 L30,0 L60,17 M0,17 V52 L30,69 L60,52 V17 M30,69 V104 M30,12 L49,23 V46 L30,57 L11,46 V23 Z")),
        _ => (new(80, 80), Geometry.Parse("M0,0 L80,80 M80,0 L0,80 M40,0 V80 M0,40 H80 M40,0 L80,40 L40,80 L0,40 Z")),
    };

    public static void Frame(DrawingContext d, Theme theme, Rect area, double scale = 1)
    {
        var strong = new SolidColorBrush(Theme.Fade(theme.Accent, 0.85));
        var line = new Pen(new SolidColorBrush(Theme.Fade(theme.Accent, 0.6)), Math.Max(1, 1.5 * scale));
        var thin = new Pen(new SolidColorBrush(Theme.Fade(theme.Accent, 0.22)), 1);
        double gap = 6 * scale, leg = 17 * scale, near = 5 * scale;
        var outer = Rect.Inflate(area, -gap, -gap);
        if (outer.Width < leg * 5 || outer.Height < leg * 5) return;

        // A shadow falling inward from the border.
        for (var i = 1; i <= 5; i++) d.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(60 - i * 10), 0, 0, 0)), 2 * scale), Rect.Inflate(outer, -i * 2 * scale, -i * 2 * scale));
        d.DrawRectangle(null, line, outer);
        d.DrawRectangle(null, thin, Rect.Inflate(area, -gap / 3, -gap / 3));

        foreach (var (x, y, right, down) in new[] { (outer.Left, outer.Top, 1, 1), (outer.Right, outer.Top, -1, 1), (outer.Left, outer.Bottom, 1, -1), (outer.Right, outer.Bottom, -1, -1) })
        {
            d.DrawGeometry(strong, null, Shape(true, new(x, y), new(x + right * leg, y), new(x, y + down * leg)));
            var far = leg + near;
            d.DrawGeometry(null, line, Shape(false, new(x + right * far, y), new(x, y + down * far)));
        }
        // Small diamonds in the middle of the top and bottom.
        var half = 4.5 * scale;
        foreach (var y in new[] { outer.Top, outer.Bottom })
        {
            var x = area.Left + area.Width / 2;
            d.DrawGeometry(strong, null, Shape(true, new(x - half * 1.6, y), new(x, y - half), new(x + half * 1.6, y), new(x, y + half)));
            foreach (var side in new[] { -1, 1 }) d.DrawLine(new Pen(strong, 2.5 * scale), new(x + side * 14 * scale, y), new(x + side * 34 * scale, y));
        }
    }

    private static StreamGeometry Shape(bool closed, params Point[] points)
    {
        var shape = new StreamGeometry();
        using (var pen = shape.Open()) { pen.BeginFigure(points[0], closed, closed); pen.PolyLineTo(points[1..], true, false); }
        shape.Freeze();
        return shape;
    }
}

/// <summary>The border of a framed theme, drawn over the edge of the pages.</summary>
internal sealed class FrameLines : FrameworkElement
{
    public FrameLines()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => Theme.Changed += InvalidateVisual;
        Unloaded += (_, _) => Theme.Changed -= InvalidateVisual;
    }

    protected override void OnRender(DrawingContext d)
    {
        if (Theme.Current.Kind == ThemeKind.Framed) Decor.Frame(d, Theme.Current, new Rect(RenderSize));
    }
}
