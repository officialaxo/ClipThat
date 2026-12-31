using System.Runtime.InteropServices;
using ClipThat.Core;

namespace ClipThat.Engine.Recording;

/// <summary>
/// Supplies the game's picture, and a covered still of it whenever the game is not in front.
/// Privacy rules: the monitor is only read while the game is in front, a new picture is held back briefly before use so
/// anything taken as the user switches away is thrown out, and after switching back there is a pause until the other window is gone.
/// </summary>
internal sealed unsafe partial class GamePicture : IDisposable
{
    /// <summary>How long a new picture is held back, in frames.</summary>
    public static int HeldFrames(int fps) => (int)Math.Ceiling((double)HoldTime * fps / Clock.Second);

    private const long HoldTime = 45 * Clock.Millisecond;
    private const long ReturnPause = 300 * Clock.Millisecond, RetryPause = 250 * Clock.Millisecond, RefusedLimit = 5 * Clock.Second;

    private readonly Graphics _graphics;
    private readonly int _processId;
    private readonly Func<nint> _window;
    private readonly int _outWidth, _outHeight;

    // A ring of recent pictures and when each was taken. Zero means empty.
    private readonly nint[] _textures = new nint[5];
    private readonly long[] _takenAt = new long[5];
    private int _newest;
    private bool _coverReady;
    private int _width, _height;
    private Scaler? _toVideo, _coverToVideo;
    private HdrConverter? _hdr;
    private nint _duplication, _cover;
    private long _inFrontSince, _retryAt, _refusedSince;
    private readonly BlackCheck _black;

    /// <summary>Why the clip has no picture of the game, although the game is in front.</summary>
    public string? Trouble { get; private set; }

    /// <summary>Set to keep a small picture of the game for the app.</summary>
    public SessionPreview? Preview { get; set; }

    public GamePicture(Graphics graphics, int processId, Func<nint> window, int outWidth, int outHeight)
    {
        (_graphics, _processId, _window, _outWidth, _outHeight) = (graphics, processId, window, outWidth, outHeight);
        _black = new BlackCheck(graphics);
        _cover = graphics.Texture(outWidth, outHeight, Graphics.Bgra, drawable: true);
        _coverToVideo = new Scaler(graphics, outWidth, outHeight, outWidth, outHeight, toVideo: true);
    }

    /// <summary>Where the game is, in front or not. Null while it is minimized.</summary>
    public static Rect? Area(int processId, nint gameWindow, out nint monitor)
    {
        if (AreaInFront(processId, gameWindow, out monitor) is { } front) return front;
        if (gameWindow == 0 || !TryArea(gameWindow, out var area) || area.Width < 400 || area.Height < 300) return null;
        monitor = MonitorFromPoint(new Point { X = area.Left + area.Width / 2, Y = area.Top + area.Height / 2 }, 2);
        return area;
    }

    /// <summary>The game's picture area on screen, or null when the game is not in front.</summary>
    public static Rect? AreaInFront(int processId, nint gameWindow, out nint monitor)
    {
        monitor = 0;
        var front = GetForegroundWindow();
        if (front == 0) return null;
        GetWindowThreadProcessId(front, out var owner);
        if (owner != processId && front != gameWindow) return null;
        // A game may put a small window of its own in front. The main one is still what matters.
        if (!TryArea(front, out var area) || area.Width < 400 || area.Height < 300)
            if (!TryArea(gameWindow, out area)) return null;
        monitor = MonitorFromPoint(new Point { X = area.Left + area.Width / 2, Y = area.Top + area.Height / 2 }, 2);
        return area;
    }

    private static bool TryArea(nint window, out Rect area)
    {
        area = default;
        if (IsIconic(window) != 0 || GetClientRect(window, out area) == 0 || area.Width < 16 || area.Height < 16) return false;
        var origin = new Point();
        ClientToScreen(window, ref origin);
        area = new Rect(origin.X, origin.Y, origin.X + area.Width, origin.Y + area.Height);
        return true;
    }

    /// <summary>Draws the current picture into a video frame. Returns false until there has been one.</summary>
    public bool Render(nint target, long now)
    {
        var area = AreaInFront(_processId, _window(), out var monitor);
        if (area is null || monitor != _graphics.Monitor)
        {
            Leave(now);
        }
        else
        {
            if (_inFrontSince == 0) _inFrontSince = now;
            if (now - _inFrontSince >= ReturnPause) Take(area.Value, now);
        }

        // Covered from the moment of leaving until a safe new picture has come through.
        var shown = Shown(now);
        if (shown >= 0)
        {
            _coverReady = false;
            _toVideo!.Run(_textures[shown], target);
            if (_black.Wanted(now))
            {
                _black.Look(_textures[shown], _width, _height, now);
                Trouble = _black.OnlyBlack ? "The game's picture is black. Try borderless or windowed mode." : null;
            }
            if (Preview?.Wanted(now) == true) Preview.Update(_textures[shown], _width, _height, now);
        }
        else if (_coverReady) _coverToVideo!.Run(_cover, target);
        else return false;
        return true;
    }

    /// <summary>The newest picture that has been held long enough, or -1.</summary>
    private int Shown(long now)
    {
        for (var i = 0; i < _textures.Length; i++)
        {
            var index = (_newest + _textures.Length - i) % _textures.Length;
            if (_takenAt[index] != 0 && _takenAt[index] <= now - HoldTime) return index;
        }
        return -1;
    }

    private void Leave(long now)
    {
        _hdr?.Dispose(); // the brightness setting may change while away
        _hdr = null;
        Com.Release(ref _duplication); // nothing is read from the monitor while the user is elsewhere
        _inFrontSince = _refusedSince = 0;
        _black.Pause();
        if (Shown(now) is >= 0 and var shown)
            Cover(_textures[shown]);
        else if (!_coverReady) Cover(0);
        Array.Clear(_takenAt);
    }

    private void Take(Rect area, long now)
    {
        if (_duplication == 0)
        {
            if (now < _retryAt) return;
            if (Graphics.AreaOf(_graphics.Monitor) != _graphics.MonitorArea) { _retryAt = now + RetryPause; return; } // recording starts over with the new size
            _duplication = _graphics.Duplicate(out var reason);
            if (_duplication == 0)
            {
                _retryAt = now + RetryPause;
                if (reason == unchecked((int)0x887A0005)) throw new MediaException("The graphics card was reset", reason);
                if (_refusedSince == 0) _refusedSince = now;
                else if (now - _refusedSince > RefusedLimit && Trouble is null)
                {
                    Log.Write($"Error: Windows doesn't share the game's picture (0x{reason:X8})");
                    Trouble = "Windows won't share the game's picture. Try borderless or windowed mode.";
                }
                return;
            }
        }

        FrameInfo info;
        nint resource = 0;
        var code = ((delegate* unmanaged<nint, uint, FrameInfo*, nint*, int>)Com.Method(_duplication, 8))(_duplication, 0, &info, &resource);
        if (code == unchecked((int)0x887A0027)) return; // nothing new on screen
        if (code < 0)
        {
            // Normal when a game changes display mode or Windows shows a secure prompt.
            Com.Release(ref _duplication);
            _retryAt = now + RetryPause / 5;
            return;
        }
        try
        {
            // Check again: if the user left while this was being taken, it must not be used.
            if (AreaInFront(_processId, _window(), out _) is null) return;

            var screen = _graphics.MonitorArea;
            var visible = new Rect(Math.Max(area.Left, screen.Left), Math.Max(area.Top, screen.Top), Math.Min(area.Right, screen.Right), Math.Min(area.Bottom, screen.Bottom));
            if (visible.Width < 16 || visible.Height < 16) return;
            if (visible.Width != _width || visible.Height != _height) Resize(visible.Width, visible.Height);

            var texture = Com.Query(resource, new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"), "Screen picture");
            _newest = (_newest + 1) % _textures.Length;
            var part = new Rect(visible.Left - screen.Left, visible.Top - screen.Top, visible.Right - screen.Left, visible.Bottom - screen.Top);
            if (Graphics.FormatOf(texture) == Graphics.Float16)
            {
                _hdr ??= new HdrConverter(_graphics, _width, _height, HdrConverter.WhiteLevel(_graphics.MonitorName));
                _hdr.Run(texture, part, _textures[_newest]);
            }
            else _graphics.Copy(texture, _textures[_newest], part);
            Com.Release(ref texture);
            DrawCursor(_textures[_newest], visible);

            _takenAt[_newest] = now;
            if (_refusedSince != 0) (_refusedSince, Trouble) = (0, null);
        }
        finally
        {
            Com.Release(ref resource);
            if (_duplication != 0) ((delegate* unmanaged<nint, int>)Com.Method(_duplication, 14))(_duplication);
        }
    }

    private void Resize(int width, int height)
    {
        _toVideo?.Dispose();
        Preview?.Forget();
        _black.Forget();
        _hdr?.Dispose();
        _hdr = null;
        for (var i = 0; i < _textures.Length; i++)
        {
            Com.Release(ref _textures[i]);
            _textures[i] = _graphics.Texture(width, height, Graphics.Bgra, drawable: true);
        }
        (_width, _height) = (width, height);
        _toVideo = new Scaler(_graphics, width, height, _outWidth, _outHeight, toVideo: true);
        Array.Clear(_takenAt);
    }

    private void DrawCursor(nint texture, Rect area)
    {
        var cursor = new CursorInfo { Size = sizeof(CursorInfo) };
        if (GetCursorInfo(ref cursor) == 0 || (cursor.Flags & 1) == 0 || cursor.Cursor == 0) return;
        if (cursor.X < area.Left || cursor.Y < area.Top || cursor.X >= area.Right || cursor.Y >= area.Bottom) return;
        if (GetIconInfo(cursor.Cursor, out var icon) == 0) return;
        if (icon.Mask != 0) DeleteObject(icon.Mask);
        if (icon.Color != 0) DeleteObject(icon.Color);

        if (Com.TryQuery(texture, new Guid("4AE63092-6327-4c1b-80AE-BFE12EA32B86"), out var surface) < 0) return;
        nint canvas = 0;
        if (((delegate* unmanaged<nint, int, nint*, int>)Com.Method(surface, 11))(surface, 0, &canvas) >= 0)
        {
            DrawIconEx(canvas, cursor.X - area.Left - icon.HotX, cursor.Y - area.Top - icon.HotY, cursor.Cursor, 0, 0, 0, 0, 3);
            ((delegate* unmanaged<nint, Rect*, int>)Com.Method(surface, 12))(surface, null);
        }
        Com.Release(ref surface);
    }

    /// <summary>Prepares the still shown while away. Without a game picture it is only the logo and name.</summary>
    private void Cover(nint picture)
    {
        if (picture != 0)
        {
            using var scaler = new Scaler(_graphics, _width, _height, _outWidth, _outHeight, toVideo: false);
            scaler.Run(picture, _cover);
        }
        Overlay.Draw(_cover, _outWidth, _outHeight, overPicture: picture != 0);
        _coverReady = true;
    }

    public void Dispose()
    {
        Preview?.Dispose();
        _black.Dispose();
        Com.Release(ref _duplication);
        _hdr?.Dispose();
        _toVideo?.Dispose();
        _coverToVideo?.Dispose();
        Com.Release(ref _cover);
        for (var i = 0; i < _textures.Length; i++) Com.Release(ref _textures[i]);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct CursorInfo { public int Size, Flags; public nint Cursor; public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct IconInfo { public int IsIcon, HotX, HotY; public nint Mask, Color; }
    [StructLayout(LayoutKind.Sequential)] private struct FrameInfo { public long Presented, MouseMoved; public uint Frames; public int Coalesced, Protected; public int PointerX, PointerY, PointerVisible; public uint MetadataSize, ShapeSize; }

    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, out int pid);
    [LibraryImport("user32")] private static partial int IsIconic(nint window);
    [LibraryImport("user32")] private static partial int GetClientRect(nint window, out Rect rect);
    [LibraryImport("user32")] private static partial int ClientToScreen(nint window, ref Point point);
    [LibraryImport("user32")] private static partial nint MonitorFromPoint(Point point, uint flags);
    [LibraryImport("user32")] private static partial int GetCursorInfo(ref CursorInfo info);
    [LibraryImport("user32")] private static partial int GetIconInfo(nint icon, out IconInfo info);
    [LibraryImport("user32")] private static partial int DrawIconEx(nint canvas, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [LibraryImport("gdi32")] private static partial int DeleteObject(nint handle);
}
