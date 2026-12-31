namespace ClipThat.Engine.Recording;

/// <summary>
/// Notices when a game gives nothing but black. Looks at a tiny copy every few seconds, never waits for the graphics card,
/// and stops for good as soon as there has been a real picture.
/// </summary>
internal sealed class BlackCheck(Graphics graphics) : IDisposable
{
    private const int Width = 64, Height = 36;
    private const long Every = 5 * Clock.Second;
    // Long enough for a slow black loading screen. Shorter only while testing.
    private static readonly long Limit = (int.TryParse(Environment.GetEnvironmentVariable("CLIPTHAT_BLACK"), out var seconds) ? seconds : 60) * Clock.Second;

    private Scaler? _scaler;
    private nint _small, _copy;
    private bool _pending, _done;
    private long _due, _blackSince;

    public bool OnlyBlack { get; private set; }
    public bool Wanted(long now) => !_done && (_pending || now >= _due);

    public void Look(nint texture, int width, int height, long now)
    {
        try
        {
            if (_pending)
            {
                if (graphics.TryRead(_copy, Width, Height) is not { } pixels) return;
                _pending = false;
                if (Bright(pixels)) { (_done, OnlyBlack) = (true, false); Dispose(); return; }
                if (_blackSince == 0) _blackSince = now;
                OnlyBlack = now - _blackSince >= Limit;
                return;
            }
            if (_small == 0) (_small, _copy) = (graphics.Texture(Width, Height, Graphics.Bgra, drawable: true), graphics.Readable(Width, Height));
            _scaler ??= new Scaler(graphics, width, height, Width, Height, toVideo: false);
            _scaler.Run(texture, _small);
            graphics.Copy(_small, _copy, new Rect(0, 0, Width, Height));
            (_pending, _due) = (true, now + Every);
        }
        catch (MediaException e)
        {
            _done = true; // the recording matters more
            Log.Write($"Error: can't check for a black picture. {e.Message}");
        }
    }

    // A mouse pointer on a black picture covers one or two of these pixels.
    private static bool Bright(byte[] pixels)
    {
        var bright = 0;
        for (var i = 0; i < pixels.Length; i += 4)
            if (Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) > 12 && ++bright > 6) return true;
        return false;
    }

    /// <summary>Time spent in another window doesn't count.</summary>
    public void Pause() => _blackSince = 0;

    /// <summary>For when the pictures it reads from are replaced.</summary>
    public void Forget()
    {
        _scaler?.Dispose();
        _scaler = null;
    }

    public void Dispose()
    {
        Forget();
        Com.Release(ref _small);
        Com.Release(ref _copy);
    }
}
