using ClipThat.Core;
using ClipThat.Engine.Recording;

namespace ClipThat.Engine.Editing;

/// <param name="Handle">Lets the window's own graphics device open the picture without copying it through memory.</param>
internal sealed record PreviewPicture(nint Handle, int Width, int Height);

/// <summary>Plays an edited clip on its own thread. Everything here may be called from the window's thread.</summary>
internal sealed unsafe class EditPlayer : IDisposable
{
    private readonly string _path;
    private readonly ClipDetails _clip;
    private readonly long _adapter;
    private readonly Action _drawn;
    private readonly Action<string> _failed;
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _changed = new(false);
    private readonly Thread _thread;
    private EditPlan _plan;
    private EditTimeline _timeline;
    private long _position;
    private bool _playing, _moved = true, _stop;

    /// <summary>The picture last drawn. Replaced when the shape of the video changes.</summary>
    public PreviewPicture? Picture { get; private set; }

    /// <param name="drawn">Called from the player's thread after every new picture.</param>
    public EditPlayer(string path, ClipDetails clip, EditPlan plan, long adapter, Action drawn, Action<string> failed)
    {
        (_path, _clip, _plan, _timeline, _adapter, _drawn, _failed) = (path, clip, plan, new EditTimeline(plan), adapter, drawn, failed);
        _thread = new Thread(Run) { IsBackground = true, Name = "Edit preview" };
        _thread.Start();
    }

    public long Position { get { lock (_gate) return _position; } }
    public bool Playing { get { lock (_gate) return _playing; } }

    public void Show(EditPlan plan, long position)
    {
        lock (_gate)
        {
            (_plan, _timeline) = (plan, new EditTimeline(plan));
            _position = Math.Clamp(position, 0, _timeline.Length);
            _moved = true;
        }
        _changed.Set();
    }

    public void Seek(long position)
    {
        lock (_gate) { _position = Math.Clamp(position, 0, _timeline.Length); _moved = true; }
        _changed.Set();
    }

    public void Play(bool on)
    {
        lock (_gate)
        {
            if (on && _position >= _timeline.Length - EditPlan.Second / 30) _position = 0;
            (_playing, _moved) = (on, true);
        }
        _changed.Set();
    }

    private void Run()
    {
        MediaSource.PrepareThread();
        var timer = Recorder.CreateWaitableTimerEx(0, 0, 2, 0x1F0003);
        Speaker? speaker = null;
        Canvas? canvas = null;
        nint shared = 0;
        try
        {
            using var graphics = Graphics.ForAdapter(_adapter);
            using var composer = new Composer(graphics, _path, _clip);
            using var sound = new EditSound(_path, _clip);
            var tracks = Enumerable.Range(0, sound.Tracks).Select(_ => new float[EditSound.Block * 2]).ToArray();
            var mix = new float[EditSound.Block * 2];
            var running = false;
            long startedAt = 0, startedFrom = 0, written = 0;

            while (true)
            {
                EditPlan plan; EditTimeline timeline; long position; bool playing, moved;
                lock (_gate)
                {
                    if (_stop) break;
                    (plan, timeline, position, playing, moved, _moved) = (_plan, _timeline, _position, _playing, _moved, false);
                }
                if (!playing && !moved)
                {
                    if (running) { speaker?.Stop(); running = false; }
                    _changed.WaitOne();
                    continue;
                }

                if (playing && (!running || moved))
                {
                    if (running) speaker?.Stop();
                    try { speaker ??= new Speaker(); }
                    catch (MediaException) { } // no speakers, so the clock keeps time instead
                    written = position * EditSound.Rate / EditPlan.Second;
                    startedFrom = position;
                    Draw(plan, timeline, position); // the first picture can take a moment, so it comes before the sound
                    Fill();
                    try { speaker?.Start(); } catch (MediaException) { Drop(); }
                    startedAt = Clock.Now;
                    running = true;
                }
                else if (!playing && running) { speaker?.Stop(); running = false; }

                if (playing)
                {
                    var waiting = Fill();
                    position = speaker is not null ? Math.Max(startedFrom, (written - waiting) * EditPlan.Second / EditSound.Rate) : startedFrom + Clock.Now - startedAt;
                    var ended = position >= timeline.Length - EditPlan.Second / 100;
                    if (ended) position = timeline.Length;
                    lock (_gate)
                    {
                        if (_moved) continue;
                        _position = position;
                        if (ended) _playing = false;
                    }
                }
                var began = Clock.Now;
                Draw(plan, timeline, position);
                if (playing && Clock.Second / 60 - (Clock.Now - began) is > 0 and var rest) Recorder.Sleep(timer, rest);

                int Fill()
                {
                    if (speaker is null) return 0;
                    try
                    {
                        var waiting = speaker.Waiting;
                        while (speaker.HasRoom(waiting))
                        {
                            sound.Read(plan, timeline, written, tracks);
                            for (var i = 0; i < mix.Length; i++)
                            {
                                var sum = 0f;
                                foreach (var track in tracks) sum += track[i];
                                mix[i] = Math.Clamp(sum, -1, 1);
                            }
                            speaker.Add(mix);
                            written += EditSound.Block;
                            waiting += EditSound.Block;
                        }
                        return waiting;
                    }
                    catch (MediaException) { Drop(); return 0; } // the speakers were unplugged
                }

                void Drop()
                {
                    speaker?.Dispose();
                    speaker = null;
                    (startedFrom, startedAt) = (position, Clock.Now);
                }
            }

            void Draw(EditPlan plan, EditTimeline timeline, long time)
            {
                var (width, height) = plan.Size(_clip.Width, _clip.Height);
                if (canvas is null || canvas.Width != width || canvas.Height != height)
                {
                    canvas?.Dispose();
                    canvas = new Canvas(graphics, width, height);
                    Com.Release(ref shared);
                    shared = graphics.Texture(width, height, Graphics.Bgra, shared: true);
                    var resource = Com.Query(shared, new Guid("035f3ab4-482e-4e50-b41f-8a7f8bd8960b"), "Preview");
                    nint handle;
                    var code = ((delegate* unmanaged<nint, nint*, int>)Com.Method(resource, 8))(resource, &handle);
                    Com.Release(ref resource);
                    Com.Check(code, "Preview");
                    Picture = new PreviewPicture(handle, width, height);
                }
                composer.Draw(canvas, plan, timeline, Math.Min(time, timeline.Length - 1), prepareNext: true);
                graphics.Copy(canvas.Texture, shared, new Rect(0, 0, width, height));
                graphics.Finish();
                _drawn();
            }
        }
        catch (Exception e)
        {
            Log.Write($"Error: the edit preview stopped. {e}");
            _failed(e is MediaException ? e.Message : "The preview stopped working");
        }
        finally
        {
            speaker?.Dispose();
            canvas?.Dispose();
            Com.Release(ref shared);
            Recorder.CloseHandle(timer);
        }
    }

    public void Dispose()
    {
        lock (_gate) _stop = true;
        _changed.Set();
        _thread.Join();
        _changed.Dispose();
    }
}

/// <summary>Opens preview pictures in the form Windows' own window drawing accepts.</summary>
internal sealed unsafe partial class PreviewSurface : IDisposable
{
    private nint _direct3D, _device, _surface;

    /// <summary>The graphics card that draws the desktop, which the player has to use too.</summary>
    public long AdapterId { get; }

    public PreviewSurface(nint window)
    {
        nint made = 0;
        Com.Check(Direct3DCreate9Ex(32, &made), "Preview");
        _direct3D = made;
        long id;
        Com.Check(((delegate* unmanaged<nint, uint, long*, int>)Com.Method(_direct3D, 21))(_direct3D, 0, &id), "Preview");
        AdapterId = id;
        var options = new Options { Width = 1, Height = 1, Count = 1, Swap = 1, Window = window, Windowed = 1 };
        Com.Check(((delegate* unmanaged<nint, uint, int, nint, uint, Options*, void*, nint*, int>)Com.Method(_direct3D, 20))(_direct3D, 0, 1, window, 0x40 | 0x4 | 0x2, &options, null, &made), "Preview");
        _device = made;
    }

    /// <summary>Returns 0 when the picture has already been replaced by a newer one.</summary>
    public nint Open(PreviewPicture picture)
    {
        nint texture = 0, surface = 0, handle = picture.Handle;
        if (((delegate* unmanaged<nint, uint, uint, uint, uint, int, int, nint*, nint*, int>)Com.Method(_device, 23))
            (_device, (uint)picture.Width, (uint)picture.Height, 1, 1, 21, 0, &texture, &handle) < 0) return 0;
        ((delegate* unmanaged<nint, uint, nint*, int>)Com.Method(texture, 18))(texture, 0, &surface);
        Com.Release(ref texture);
        Com.Release(ref _surface);
        return _surface = surface;
    }

    public void Dispose()
    {
        Com.Release(ref _surface);
        Com.Release(ref _device);
        Com.Release(ref _direct3D);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Options { public uint Width, Height; public int Format; public uint Count; public int Samples; public uint Quality; public int Swap; public nint Window; public int Windowed, Depth, DepthFormat; public uint Flags, Refresh, Interval; }

    [System.Runtime.InteropServices.LibraryImport("d3d9")] private static partial int Direct3DCreate9Ex(uint version, nint* result);
}
