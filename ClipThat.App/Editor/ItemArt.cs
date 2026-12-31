using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipThat.Core;
using ClipThat.Engine.Editing;

namespace ClipThat.App.Editor;

/// <summary>Draws text and images. The preview and the saved file use the same drawing, in the finished video's pixels.</summary>
internal static class ItemArt
{
    public static readonly string[] Fonts = [.. new[] { "Segoe UI", "Impact", "Arial Black", "Comic Sans MS", "Georgia", "Consolas" }
        .Where(f => System.Windows.Media.Fonts.SystemFontFamilies.Any(s => s.Source == f))];

    private static readonly Dictionary<string, BitmapSource?> Images = [];
    private static readonly Brush Backing = Frozen(new SolidColorBrush(Color.FromArgb(190, 12, 13, 14)));

    /// <summary>Null when the file is missing or isn't a picture.</summary>
    public static BitmapSource? Image(string path)
    {
        if (Images.TryGetValue(path, out var known)) return known;
        try
        {
            using var file = File.OpenRead(path);
            BitmapSource image = BitmapFrame.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            // Photos can be far bigger than any clip.
            var scale = Math.Min(1, 2160.0 / Math.Max(image.PixelWidth, image.PixelHeight));
            if (scale < 1) image = new CachedBitmap(new TransformedBitmap(image, new ScaleTransform(scale, scale)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            image.Freeze();
            return Images[path] = image;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FormatException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            return Images[path] = null;
        }
    }

    public static Rect Bounds(EditItem item, double width, double height)
    {
        Size size;
        if (item.Kind == EditItemKind.Text)
        {
            var text = Format(item, width, height);
            var em = item.Height * height;
            size = new Size(text.Width + em * 0.5, text.Height + em * 0.16);
        }
        else if (item.Kind == EditItemKind.Image)
            size = new Size(item.Width * width, item.Width * width * (Image(item.Path) is { } image ? (double)image.PixelHeight / image.PixelWidth : 0.5));
        else size = new Size(item.Width * width, item.Height * height);
        return new Rect(item.X * width - size.Width / 2, item.Y * height - size.Height / 2, size.Width, size.Height);
    }

    public static void Draw(DrawingContext drawing, EditItem item, double width, double height)
    {
        var bounds = Bounds(item, width, height);
        if (item.Kind == EditItemKind.Image && Image(item.Path) is { } image) drawing.DrawImage(image, bounds);
        if (item.Kind != EditItemKind.Text) return;

        var text = Format(item, width, height);
        var em = item.Height * height;
        var at = new Point(item.X * width - text.MaxTextWidth / 2, item.Y * height - text.Height / 2);
        if (item.Look == TextLook.Box) drawing.DrawRoundedRectangle(Backing, null, bounds, em * 0.18, em * 0.18);
        if (item.Look == TextLook.Outline)
        {
            var pen = new Pen(Brushes.Black, em * 0.14) { LineJoin = PenLineJoin.Round };
            drawing.DrawGeometry(null, pen, text.BuildGeometry(at));
        }
        drawing.DrawGeometry(Tint(item.Color), null, text.BuildGeometry(at));
    }

    /// <summary>The finished pixels for saving, or null when nothing of the item is inside the picture.</summary>
    public static EditArt? Render(EditItem item, int width, int height)
    {
        var bounds = Bounds(item, width, height);
        bounds.Inflate(4, 4);
        bounds.Intersect(new Rect(0, 0, width, height));
        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) return null;
        int left = (int)bounds.Left, top = (int)bounds.Top, w = Math.Min(width - left, (int)Math.Ceiling(bounds.Width) + 1), h = Math.Min(height - top, (int)Math.Ceiling(bounds.Height) + 1);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var drawing = visual.RenderOpen())
        {
            drawing.PushTransform(new TranslateTransform(-left, -top));
            Draw(drawing, item, width, height);
        }
        var target = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        var pixels = new byte[w * h * 4];
        target.CopyPixels(pixels, w * 4, 0);
        return new EditArt(item, new Area((double)left / width, (double)top / height, (double)w / width, (double)h / height), w, h, pixels);
    }

    private static FormattedText Format(EditItem item, double width, double height)
    {
        var face = new Typeface(new FontFamily(item.Font), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        return new FormattedText(item.Text.Length == 0 ? " " : item.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, Math.Clamp(item.Height * height, 4, 2000), Brushes.White, 1)
        {
            TextAlignment = TextAlignment.Center,
            MaxTextWidth = width * 0.94,
        };
    }

    public static Brush Tint(string color)
    {
        try { return Frozen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color))); }
        catch (FormatException) { return Brushes.White; }
    }

    private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }
}
