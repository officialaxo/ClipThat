using System.IO;
using System.Windows;
using System.Windows.Media;
using ClipThat.Core;

namespace ClipThat.App.Themes;

internal enum ThemeKind { Solid, Framed, Animated }

/// <summary>A look for the whole app: its colors, and what is drawn behind and around the pages.</summary>
/// <param name="Scene">The pattern of a framed theme, or the moving picture of an animated one.</param>
internal sealed record Theme(string Id, string Name, ThemeKind Kind, Color Base, Color Accent, string Scene = "")
{
    public static readonly IReadOnlyList<Theme> All =
    [
        Solid("graphite", "Graphite", "#111214", "#ECEDF0"),
        Solid("snow", "Snow", "#F1F2F5", "#23262D"),
        Solid("navy", "Navy", "#0E1A33", "#A9C6FF"),
        Solid("forest", "Forest", "#10261C", "#A8E6C1"),
        Solid("plum", "Plum", "#27132F", "#EBB8FF"),
        Framed("onyx", "Onyx", "#12100C", "#DDB765", "fans"),
        Framed("ruby", "Ruby", "#260C12", "#FF97A2", "slashes"),
        Framed("jade", "Jade", "#08231D", "#6FE3BC", "waves"),
        Framed("sapphire", "Sapphire", "#0A1734", "#8DB8FF", "hexagons"),
        Framed("amethyst", "Amethyst", "#1C1136", "#C9A9FF", "facets"),
        Animated("sunset", "Sunset", "#2A1026", "#FFD0A6"),
        Animated("lagoon", "Lagoon", "#06232B", "#A6F5E4"),
        Animated("berry", "Berry", "#1D1040", "#F3BFFF"),
        Animated("ocean", "Ocean", "#04202F", "#A5EBFF"),
        Animated("space", "Space", "#0A0B1C", "#CFD5FF"),
        Animated("blackhole", "Black hole", "#0C0806", "#FFCF9A"),
        Animated("rain", "Rainy window", "#0C1420", "#FFD9A0"),
        Animated("aurora", "Northern lights", "#06161D", "#A4FFD2"),
        Animated("synthwave", "Synthwave", "#180A2E", "#FF9BE8"),
        Animated("glass", "Liquid glass", "#131728", "#FFFFFF"),
    ];

    public static Theme Current { get; private set; } = All[0];
    public static event Action? Changed;

    public bool Glass => Id == "glass";

    private static string File => Path.Combine(AppPaths.DataFolder, "theme.txt");

    private static Theme Solid(string id, string name, string color, string accent) => new(id, name, ThemeKind.Solid, Parse(color), Parse(accent));
    private static Theme Framed(string id, string name, string color, string accent, string pattern) => new(id, name, ThemeKind.Framed, Parse(color), Parse(accent), pattern);
    private static Theme Animated(string id, string name, string color, string accent) => new(id, name, ThemeKind.Animated, Parse(color), Parse(accent), id);

    public static Brush Brush(string name) => (Brush)Application.Current.Resources[name];

    public static void Load()
    {
        try { if (System.IO.File.Exists(File) && All.FirstOrDefault(t => t.Id == System.IO.File.ReadAllText(File).Trim()) is { } saved) Current = saved; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the usual look is fine
        Current.Apply();
    }

    public static void Choose(Theme theme)
    {
        if (theme == Current) return;
        Current = theme;
        theme.Apply();
        try
        {
            Directory.CreateDirectory(AppPaths.DataFolder);
            System.IO.File.WriteAllText(File, theme.Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it still applies until the app closes
        Changed?.Invoke();
    }

    private void Apply()
    {
        Color white = Colors.White, black = Colors.Black;
        var light = Base.R + Base.G + Base.B > 450;
        var ink = light ? Parse("#1A1C21") : Mix(Accent, white, Id == "graphite" ? 0 : 0.72);

        Set("Base", Base);
        Set("Text", ink);
        Set("Muted", light ? Parse("#5D626D") : Mix(ink, Base, 0.36));
        Set("Accent", Accent);
        Set("OnAccent", light ? white : Mix(Base, black, 0.3));
        Set("Warning", light ? Parse("#A35A00") : Parse("#F0B45B"));
        Set("Good", light ? Parse("#1E8A4C") : Parse("#58C27D"));
        Set("Veil", Fade(Base, 0.92));
        Set("Popup", light ? white : Mix(Base, white, 0.08));
        Set("Edge", Colors.Transparent);
        Application.Current.Resources["Inset"] = new Thickness(Kind == ThemeKind.Framed ? 14 : Glass ? 12 : 0);
        Application.Current.Resources["SideCorners"] = new CornerRadius(Glass ? 20 : 0);

        if (light)
        {
            Set("Back", Mix(Base, black, 0.05)); Set("Side", Mix(Base, black, 0.045)); Set("Card", white); Set("CardHover", Mix(Base, white, 0.5));
            Set("Line", Mix(Base, black, 0.1)); Set("Track", Mix(Base, black, 0.22)); Set("Bar", Mix(Base, black, 0.26));
            return;
        }
        if (Kind == ThemeKind.Animated)
        {
            // See-through, so the picture behind stays visible, but dark enough to read on.
            Set("Back", Fade(black, 0.34)); Set("Line", Fade(white, 0.15)); Set("Track", Fade(white, 0.22)); Set("Bar", Fade(white, 0.3));
            Set("Side", Glass ? Fade(white, 0.012) : Fade(Mix(Base, black, 0.35), 0.62));
            Set("Card", Glass ? Fade(white, 0.02) : Fade(Mix(Base, black, 0.15), 0.72));
            Set("CardHover", Glass ? Fade(white, 0.1) : Fade(Mix(Base, white, 0.1), 0.8));
            if (!Glass) Set("Edge", Fade(white, 0.08));
            return;
        }
        Set("Back", Mix(Base, black, Id == "graphite" ? 0 : 0.18));
        Set("Side", Mix(Base, black, 0.27));
        Set("Card", Mix(Base, white, 0.042)); Set("CardHover", Mix(Base, white, 0.078)); Set("Line", Mix(Base, white, 0.115));
        Set("Track", Mix(Base, white, 0.155)); Set("Bar", Mix(Base, white, 0.24));
        if (Kind != ThemeKind.Framed) return;

        // Depth: lit from above.
        Set("Side", Slope(Fade(Mix(Base, black, 0.15), 0.8), Fade(Mix(Base, black, 0.5), 0.9)));
        Set("Card", Slope(Mix(Base, Accent, 0.13), Mix(Base, Accent, 0.045)));
        Set("CardHover", Slope(Mix(Base, Accent, 0.19), Mix(Base, Accent, 0.09)));
        Set("Line", Mix(Base, Accent, 0.2));
        Set("Edge", Fade(Accent, 0.24));
    }

    private static void Set(string name, Color color) => Set(name, new SolidColorBrush(color));

    private static void Set(string name, Brush brush)
    {
        brush.Freeze();
        Application.Current.Resources[name] = brush;
    }

    private static Brush Slope(Color top, Color bottom) => new LinearGradientBrush(top, bottom, 90);
    public static Color Parse(string color) => (Color)ColorConverter.ConvertFromString(color);
    public static Color Fade(Color color, double opacity) => Color.FromArgb((byte)Math.Round(opacity * 255), color.R, color.G, color.B);

    public static Color Mix(Color a, Color b, double part)
    {
        byte Blend(byte x, byte y) => (byte)Math.Round(x + (y - x) * part);
        return Color.FromRgb(Blend(a.R, b.R), Blend(a.G, b.G), Blend(a.B, b.B));
    }
}
