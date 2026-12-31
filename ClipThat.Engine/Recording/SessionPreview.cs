using System.Buffers.Binary;
using ClipThat.Core;

namespace ClipThat.Engine.Recording;

/// <summary>Now and then puts a small picture of the game where the app can show it, while a full session records. Never waits for the graphics card.</summary>
internal sealed class SessionPreview(Graphics graphics) : IDisposable
{
    private const int Width = 432, Height = 244;
    private const long Soon = 3 * Clock.Second, Later = 15 * Clock.Second;

    private Scaler? _scaler;
    private (int, int) _from;
    private nint _small, _copy;
    private bool _pending, _failed;
    private int _taken;
    private long _due;
    private Task _write = Task.CompletedTask;

    public bool Wanted(long now) => !_failed && (_pending || now >= _due);

    /// <param name="texture">The game's picture, or 0 when there is none that may be shown.</param>
    public void Update(nint texture, int width, int height, long now)
    {
        try
        {
            if (_pending)
            {
                if (graphics.TryRead(_copy, Width, Height) is not { } pixels) return;
                _pending = false;
                if (_write.IsCompleted) _write = Task.Run(() => Save(pixels));
                return;
            }
            if (texture == 0) return;
            if (_small == 0) (_small, _copy) = (graphics.Texture(Width, Height, Graphics.Bgra, drawable: true), graphics.Readable(Width, Height));
            if (_from != (width, height))
            {
                _scaler?.Dispose();
                _scaler = new Scaler(graphics, width, height, Width, Height, toVideo: false);
                _from = (width, height);
            }
            _scaler!.Run(texture, _small);
            graphics.Copy(_small, _copy, new Rect(0, 0, Width, Height));
            _pending = true;
            _due = now + (_taken++ < 5 ? Soon : Later); // more often at first, when a game is still loading
        }
        catch (MediaException e)
        {
            _failed = true; // the recording matters more
            Log.Write($"Error: no preview of the session. {e.Message}");
        }
    }

    /// <summary>For when the pictures it reads from are replaced.</summary>
    public void Forget()
    {
        _scaler?.Dispose();
        (_scaler, _from) = (null, default);
    }

    private static void Save(byte[] pixels)
    {
        try
        {
            var header = new byte[54]; // a plain bitmap file
            header[0] = (byte)'B'; header[1] = (byte)'M';
            void Put(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(at), value);
            Put(2, header.Length + pixels.Length); Put(10, header.Length); Put(14, 40); Put(18, Width); Put(22, -Height); Put(26, 1 | 32 << 16);
            var unfinished = AppPaths.PreviewFile + ".part";
            using (var file = File.Create(unfinished)) { file.Write(header); file.Write(pixels); }
            File.Move(unfinished, AppPaths.PreviewFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the app is reading the last one, so try again next time
    }

    public void Dispose()
    {
        Forget();
        Com.Release(ref _small);
        Com.Release(ref _copy);
        _write.Wait();
        try { File.Delete(AppPaths.PreviewFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
