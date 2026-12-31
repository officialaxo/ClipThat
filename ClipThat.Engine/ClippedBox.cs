using System.Runtime.InteropServices;
using ClipThat.Engine.Recording;

namespace ClipThat.Engine;

/// <summary>A small box that slides out of the right side of the screen, for example when a clip is saved. It never takes focus or clicks, and Windows leaves it out of recordings.</summary>
internal static unsafe partial class ClippedBox
{
    private const double SlideTime = 0.26, ShortStay = 1.7, LongStay = 6;
    private static int s_latest;
    private static readonly SemaphoreSlim Warnings = new(1);

    /// <summary>Turned off only to photograph the box in a test.</summary>
    internal static bool LeftOutOfRecordings { get; set; } = true;

    /// <param name="near">The box appears on the monitor this window is on.</param>
    public static void Show(nint near, string words = "Clipped") => Start(near, words, null);

    /// <summary>Stays longer and says why. Several warnings are shown one after another.</summary>
    public static void Warn(nint near, string words, string reason) => Start(near, words, reason);

    private static void Start(nint near, string words, string? reason)
    {
        if (reason is not null)
        {
            new Thread(() =>
            {
                Warnings.Wait();
                try { Run(near, Interlocked.Increment(ref s_latest), words, reason); }
                catch (Exception e) { Log.Write($"Error: a warning didn't show. {e.Message}"); }
                finally { Warnings.Release(); }
            }) { IsBackground = true, Name = "Warning box" }.Start();
            return;
        }
        var turn = Interlocked.Increment(ref s_latest); // a newer box replaces this one
        new Thread(() =>
        {
            try { Run(near, turn, words, null); }
            catch (Exception e) { Log.Write($"Error: the Clipped box didn't show. {e.Message}"); }
        }) { IsBackground = true, Name = "Clipped box" }.Start();
    }

    private static void Run(nint near, int turn, string words, string? reason)
    {
        var StayTime = reason is null ? ShortStay : LongStay;
        var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
        if (GetMonitorInfo(MonitorFromWindow(near, 1), ref info) == 0) return;
        var screen = info.Monitor;
        var window = CreateWindowEx(0x80000 | 0x20 | 0x8 | 0x80 | 0x08000000, "Static", null, 0x80000000, 0, 0, 0, 0, 0, 0, 0, 0);
        if (window == 0) return;
        nint canvas = 0, picture = 0;
        try
        {
            // Windows can only leave out a window with one opacity. The rounded corners come from telling it to respect the picture's own transparency.
            SetLayeredWindowAttributes(window, 0, 255, 2);
            if (LeftOutOfRecordings && SetWindowDisplayAffinity(window, 0x11) == 0)
            {
                Log.Write($"The Clipped box can't be left out of recordings here, so it isn't shown ({Marshal.GetLastPInvokeError()})");
                return;
            }
            var nothing = CreateRectRgn(0, 0, -1, -1);
            var behind = new BlurBehind { Flags = 3, Enable = 1, Region = nothing };
            _ = DwmEnableBlurBehindWindow(window, &behind);
            DeleteObject(nothing);
            canvas = CreateCompatibleDC(0);
            var size = Draw(canvas, words, reason, screen.Height, out picture);
            var top = screen.Top + screen.Height / 14;
            var clock = Clock.Now;
            while (s_latest == turn)
            {
                var time = (Clock.Now - clock) / (double)Clock.Second;
                if (time > SlideTime * 2 + StayTime) break;
                var part = Math.Clamp(Math.Min(time, SlideTime * 2 + StayTime - time) / SlideTime, 0, 1);
                part = 1 - Math.Pow(1 - part, 3);
                // Only the part that has come out exists, so nothing appears on a monitor next to this one.
                var width = Math.Max(1, (int)Math.Round(size.Width * part));
                SetWindowPos(window, -1, screen.Right - width, top, width, size.Height, 0x10 | 0x8 | 0x40); // on top, without focus or redrawing
                var surface = GetDC(window);
                BitBlt(surface, 0, 0, width, size.Height, canvas, 0, 0, 0x00CC0020);
                ReleaseDC(window, surface);
                ValidateRect(window, 0);
                Message message;
                while (PeekMessage(&message, 0, 0, 0, 1) != 0) DispatchMessage(&message);
                if (part < 1) { if (DwmFlush() != 0) Thread.Sleep(8); } // once for every picture the screen shows
                else Thread.Sleep(30);
            }
        }
        finally
        {
            DestroyWindow(window);
            if (canvas != 0) DeleteDC(canvas);
            if (picture != 0) DeleteObject(picture);
        }
    }

    private static Size Draw(nint canvas, string words, string? reason, int screenHeight, out nint picture)
    {
        int unit = Math.Max(40, screenHeight / 21), height = reason is null ? unit : unit * 3 / 2, pad = unit / 4, icon = unit - pad * 2, margin = unit / 3, letters = unit * 38 / 100, iconTop = (height - icon) / 2;
        var font = CreateFont(-letters, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
        var fontBefore = SelectObject(canvas, font);
        var area = new Rect();
        DrawText(canvas, words, words.Length, ref area, 0x400 | 0x20);
        var small = CreateFont(-letters * 4 / 5, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
        if (reason is not null)
        {
            var second = new Rect();
            SelectObject(canvas, small);
            DrawText(canvas, reason, reason.Length, ref second, 0x400 | 0x20);
            SelectObject(canvas, font);
            if (second.Width > area.Width) area = second;
        }
        int box = pad + icon + pad + area.Width + pad * 3 / 2, width = box + margin;

        var header = stackalloc int[10] { 40, width, -height, 1 | 32 << 16, 0, 0, 0, 0, 0, 0 };
        uint* pixels;
        picture = CreateDIBSection(canvas, header, 0, &pixels, 0, 0);
        if (picture == 0) throw new InvalidOperationException("No picture");
        SelectObject(canvas, picture);
        new Span<uint>(pixels, width * height).Clear();
        SetBkMode(canvas, 1);
        SetTextColor(canvas, 0xFFFFFF);
        area = new Rect(pad * 2 + icon, reason is null ? 0 : height / 8, box, reason is null ? height : height * 9 / 16);
        DrawText(canvas, words, words.Length, ref area, 0x4 | 0x20);
        if (reason is not null)
        {
            SelectObject(canvas, small);
            SetTextColor(canvas, 0xB4B4B4);
            area = new Rect(pad * 2 + icon, height / 2, box, height * 7 / 8);
            DrawText(canvas, reason, reason.Length, ref area, 0x4 | 0x20);
        }
        for (var y = iconTop; y < iconTop + icon; y++) new Span<uint>(pixels + y * width + pad, icon).Fill(0x16181E); // shows through the logo's clear parts
        var logo = LoadImage(GetModuleHandle(0), 32512, 1, icon, icon, 0); // the program's own icon
        if (logo != 0) { DrawIconEx(canvas, pad, iconTop, logo, icon, icon, 0, 0, 3); DestroyIcon(logo); }
        GdiFlush();
        SelectObject(canvas, fontBefore);
        DeleteObject(font);
        DeleteObject(small);

        // Windows drew white letters on black, which says how much of each pixel they cover. The rounded box goes behind them.
        var radius = unit * 0.28;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                double dx = Math.Abs(x + 0.5 - box / 2.0) - box / 2.0 + radius, dy = Math.Abs(y + 0.5 - height / 2.0) - height / 2.0 + radius;
                var far = Math.Sqrt(Math.Pow(Math.Max(dx, 0), 2) + Math.Pow(Math.Max(dy, 0), 2)) + Math.Min(Math.Max(dx, dy), 0) - radius;
                var cover = Math.Clamp(0.5 - far, 0, 1);
                ref var pixel = ref pixels[y * width + x];
                var old = pixel;
                double r, g, b;
                if (x >= pad && x < pad + icon && y >= iconTop && y < iconTop + icon) (r, g, b) = (old >> 16 & 255, old >> 8 & 255, old & 255);
                else
                {
                    var edge = Math.Clamp(far + 2, 0, 1) * 36; // a thin lighter rim
                    var letter = (old >> 8 & 255) / 255.0;
                    (r, g, b) = (22 + edge + (240 - 22) * letter, 24 + edge + (240 - 24) * letter, 30 + edge + (244 - 30) * letter);
                }
                uint Part(double value) => (uint)Math.Clamp(value * cover, 0, 255);
                pixel = Part(255) << 24 | Part(r) << 16 | Part(g) << 8 | Part(b);
            }
        return new Size { Width = width, Height = height };
    }

    [StructLayout(LayoutKind.Sequential)] private struct BlurBehind { public uint Flags; public int Enable; public nint Region; public int Maximized; }
    [StructLayout(LayoutKind.Sequential)] private struct Size { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; public uint Private; }

    [LibraryImport("user32")] private static partial nint MonitorFromWindow(nint window, uint flags);
    [LibraryImport("user32", EntryPoint = "GetMonitorInfoW")] private static partial int GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [LibraryImport("user32", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateWindowEx(uint ex, string className, string? title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32")] private static partial int DestroyWindow(nint window);
    [LibraryImport("user32")] private static partial int SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32")] private static partial int SetLayeredWindowAttributes(nint window, uint key, byte opacity, uint flags);
    [LibraryImport("user32")] private static partial nint GetDC(nint window);
    [LibraryImport("user32")] private static partial int ReleaseDC(nint window, nint canvas);
    [LibraryImport("user32")] private static partial int ValidateRect(nint window, nint area);
    [LibraryImport("dwmapi")] private static partial int DwmEnableBlurBehindWindow(nint window, BlurBehind* settings);
    [LibraryImport("gdi32")] private static partial nint CreateRectRgn(int left, int top, int right, int bottom);
    [LibraryImport("gdi32")] private static partial int BitBlt(nint canvas, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint how);
    [LibraryImport("user32", SetLastError = true)] private static partial int SetWindowDisplayAffinity(nint window, uint affinity);
    [LibraryImport("user32", EntryPoint = "PeekMessageW")] private static partial int PeekMessage(Message* message, nint window, uint min, uint max, uint remove);
    [LibraryImport("user32", EntryPoint = "DispatchMessageW")] private static partial nint DispatchMessage(Message* message);
    [LibraryImport("dwmapi")] private static partial int DwmFlush();
    [LibraryImport("kernel32", EntryPoint = "GetModuleHandleW")] private static partial nint GetModuleHandle(nint name);
    [LibraryImport("user32", EntryPoint = "LoadImageW")] private static partial nint LoadImage(nint module, nint name, uint type, int width, int height, uint flags);
    [LibraryImport("user32")] private static partial int DrawIconEx(nint canvas, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [LibraryImport("user32")] private static partial int DestroyIcon(nint icon);
    [LibraryImport("user32", EntryPoint = "DrawTextW", StringMarshalling = StringMarshalling.Utf16)] private static partial int DrawText(nint canvas, string text, int length, ref Rect area, uint format);
    [LibraryImport("gdi32", EntryPoint = "CreateFontW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint precision, uint clip, uint quality, uint family, string name);
    [LibraryImport("gdi32")] private static partial nint CreateDIBSection(nint canvas, int* header, uint usage, uint** pixels, nint section, uint offset);
    [LibraryImport("gdi32")] private static partial nint SelectObject(nint canvas, nint item);
    [LibraryImport("gdi32")] private static partial int DeleteObject(nint item);
    [LibraryImport("gdi32")] private static partial nint CreateCompatibleDC(nint canvas);
    [LibraryImport("gdi32")] private static partial int DeleteDC(nint canvas);
    [LibraryImport("gdi32")] private static partial int SetBkMode(nint canvas, int mode);
    [LibraryImport("gdi32")] private static partial int SetTextColor(nint canvas, int color);
    [LibraryImport("gdi32")] private static partial int GdiFlush();
}
