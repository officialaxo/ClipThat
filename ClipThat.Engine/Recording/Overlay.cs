using System.Runtime.InteropServices;

namespace ClipThat.Engine.Recording;

/// <summary>Draws the picture shown while the game is not in front: the last game picture under a dark layer with the logo and name.</summary>
internal static unsafe partial class Overlay
{
    private const int Dark = 0x1B1817, Light = 0xF0EDEC; // blue, green, red
    private const byte Opacity = 205; // of 255

    /// <param name="overPicture">False when there is no game picture yet, which leaves a plain dark background.</param>
    public static void Draw(nint texture, int width, int height, bool overPicture)
    {
        var surface = Com.Query(texture, new Guid("4AE63092-6327-4c1b-80AE-BFE12EA32B86"), "Overlay");
        nint canvas = 0;
        try
        {
            Com.Check(((delegate* unmanaged<nint, int, nint*, int>)Com.Method(surface, 11))(surface, overPicture ? 0 : 1, &canvas), "Overlay");
            Fill(canvas, width, height, overPicture ? Opacity : (byte)255);

            int logo = Math.Max(48, height / 6), text = Math.Max(20, height / 15), gap = height / 45;
            var top = (height - logo - gap - text) / 2;
            var icon = LoadImage(GetModuleHandle(0), 32512, 1, logo, logo, 0); // the program's own icon
            if (icon != 0)
            {
                DrawIconEx(canvas, (width - logo) / 2, top, icon, logo, logo, 0, 0, 3);
                DestroyIcon(icon);
            }
            var font = CreateFont(-text, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
            var before = SelectObject(canvas, font);
            SetBkMode(canvas, 1);
            SetTextColor(canvas, Light);
            var area = new Rect(0, top + logo + gap, width, height);
            DrawText(canvas, "ClipThat", 8, ref area, 0x1 | 0x20);
            SelectObject(canvas, before);
            DeleteObject(font);
        }
        finally
        {
            if (canvas != 0) ((delegate* unmanaged<nint, Rect*, int>)Com.Method(surface, 12))(surface, null);
            Com.Release(ref surface);
        }
    }

    private static void Fill(nint canvas, int width, int height, byte opacity)
    {
        var memory = CreateCompatibleDC(canvas);
        var dot = CreateCompatibleBitmap(canvas, 1, 1);
        var before = SelectObject(memory, dot);
        SetPixel(memory, 0, 0, Dark);
        AlphaBlend(canvas, 0, 0, width, height, memory, 0, 0, 1, 1, (uint)opacity << 16);
        SelectObject(memory, before);
        DeleteObject(dot);
        DeleteDC(memory);
    }

    [LibraryImport("kernel32", EntryPoint = "GetModuleHandleW")] private static partial nint GetModuleHandle(nint name);
    [LibraryImport("user32", EntryPoint = "LoadImageW")] private static partial nint LoadImage(nint module, nint name, uint type, int width, int height, uint flags);
    [LibraryImport("user32")] private static partial int DrawIconEx(nint canvas, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [LibraryImport("user32")] private static partial int DestroyIcon(nint icon);
    [LibraryImport("user32", EntryPoint = "DrawTextW", StringMarshalling = StringMarshalling.Utf16)] private static partial int DrawText(nint canvas, string text, int length, ref Rect area, uint format);
    [LibraryImport("gdi32", EntryPoint = "CreateFontW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint precision, uint clip, uint quality, uint family, string name);
    [LibraryImport("gdi32")] private static partial nint SelectObject(nint canvas, nint item);
    [LibraryImport("gdi32")] private static partial int DeleteObject(nint item);
    [LibraryImport("gdi32")] private static partial nint CreateCompatibleDC(nint canvas);
    [LibraryImport("gdi32")] private static partial nint CreateCompatibleBitmap(nint canvas, int width, int height);
    [LibraryImport("gdi32")] private static partial int DeleteDC(nint canvas);
    [LibraryImport("gdi32")] private static partial int SetPixel(nint canvas, int x, int y, int color);
    [LibraryImport("gdi32")] private static partial int SetBkMode(nint canvas, int mode);
    [LibraryImport("gdi32")] private static partial int SetTextColor(nint canvas, int color);
    [LibraryImport("msimg32")] private static partial int AlphaBlend(nint canvas, int x, int y, int width, int height, nint source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, uint blend);
}
