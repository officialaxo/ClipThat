using ClipThat.Core;

namespace ClipThat.Engine.Recording;

/// <summary>Listens for the phrase on its own low priority thread, so it never delays sound or picture.</summary>
internal sealed class PhraseListener : IDisposable
{
    private const int Step = 4800, Limit = 48000 * 3;
    private const long Pause = 2 * Clock.Second; // one phrase never saves two clips

    private readonly Action _heard;
    private readonly Action<string> _notice;
    private readonly float[] _waiting = new float[Limit];
    private readonly AutoResetEvent _ready = new(false);
    private readonly Thread _thread;
    private volatile bool _stop;
    private int _count;

    public PhraseListener(Action heard, Action<string> notice)
    {
        (_heard, _notice) = (heard, notice);
        _thread = new Thread(Run) { IsBackground = true, Name = "Phrase listener", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Takes 48 kHz stereo. Anything more than a few seconds behind is dropped.</summary>
    public void Add(ReadOnlySpan<short> samples)
    {
        lock (_waiting)
        {
            for (var i = 0; i + 1 < samples.Length && _count < Limit; i += 2) _waiting[_count++] = (samples[i] + samples[i + 1]) / 65536f;
            if (_count >= Step) _ready.Set();
        }
    }

    private void Run()
    {
        try
        {
            using var spotter = new PhraseSpotter();
            Log.Write("Listening for the phrase");
            var part = new float[Step];
            var heardAt = Clock.Now - Pause;
            while (!_stop)
            {
                _ready.WaitOne();
                while (!_stop && Take(part))
                {
                    if (!spotter.Heard(part) || Clock.Now - heardAt < Pause) continue;
                    heardAt = Clock.Now;
                    Log.Write("Heard the phrase");
                    _heard();
                }
            }
        }
        catch (Exception e)
        {
            Log.Write($"Error: the listener stopped. {e}");
            _notice("Voice clipping isn't working. Try installing ClipThat again.");
        }
    }

    private bool Take(float[] part)
    {
        lock (_waiting)
        {
            if (_count < Step) return false;
            Array.Copy(_waiting, part, Step);
            _count -= Step;
            Array.Copy(_waiting, Step, _waiting, 0, _count);
            return true;
        }
    }

    public void Dispose()
    {
        _stop = true;
        _ready.Set();
        _thread.Join();
        _ready.Dispose();
    }
}
