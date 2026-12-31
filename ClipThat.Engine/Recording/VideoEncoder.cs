using System.Runtime.InteropServices;
using ClipThat.Core;

namespace ClipThat.Engine.Recording;

/// <summary>Compresses frames on the graphics card's own encoder. Used from one thread only.</summary>
internal sealed unsafe class VideoEncoder : IDisposable
{
    private const int PoolSize = 8;
    private const int NoEvents = unchecked((int)0xC00D3E80), StreamChanged = unchecked((int)0xC00D6D61);

    private readonly PacketRing _ring;
    private readonly nint[] _pool = new nint[PoolSize];
    private readonly int _frameBytes;
    private readonly long _frameTime;
    private readonly H264 _stream = new();
    private nint _manager, _transform, _events, _outputType;
    private int _wanted, _inside, _next;
    private bool _drained;
    private readonly nint _timer = Recorder.CreateWaitableTimerEx(0, 0, 2, 0x1F0003); // ordinary waits last a whole frame

    public byte[]? Sps => _stream.Sps;
    public byte[]? Pps => _stream.Pps;
    public long Skipped { get; private set; }
    private long _busySince;

    // Finished pictures waiting for the encoder. A graphics card that is saving power can take longer than one frame for each.
    private readonly Queue<(nint Texture, long Time)> _waiting = new();
    public bool Behind => _waiting.Count > 0;
    private bool Room => _inside + _waiting.Count < PoolSize - 1;

    public VideoEncoder(Graphics graphics, PacketRing ring, int width, int height, int fps, int bitrate)
    {
        _ring = ring;
        _frameBytes = width * height * 3 / 2;
        _frameTime = Clock.Second / fps;
        try
        {
            Media.Start();
            uint token;
            nint manager = 0;
            Com.Check(Media.MFCreateDXGIDeviceManager(&token, &manager), "The video encoder couldn't start");
            _manager = manager;
            Com.Check(((delegate* unmanaged<nint, nint, uint, int>)Com.Method(_manager, 7))(_manager, graphics.Device, token), "The video encoder couldn't start");

            _transform = Find(graphics.AdapterId);
            nint attributes = 0;
            Com.Check(((delegate* unmanaged<nint, nint*, int>)Com.Method(_transform, 8))(_transform, &attributes), "The video encoder couldn't start");
            Media.Set(attributes, Media.AsyncUnlock, 1);
            Com.Release(ref attributes);
            Com.Check(Media.Message(_transform, 2, _manager), "The video encoder couldn't start");

            // Not every encoder accepts every option, and each has a workable default.
            if (Com.TryQuery(_transform, new Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"), out var options) >= 0)
            {
                Option(options, "1c0608e9-370c-4710-8a58-cb6181c42423", 1); // variable bitrate with a ceiling
                Option(options, "f7222374-2144-4815-b550-a37f8e12ee52", (uint)bitrate);
                Option(options, "9651eae4-39b9-4ebf-85ef-d7f444ec7465", (uint)(bitrate * 5L / 4));
                Option(options, "95f31b26-95a4-41aa-9303-246a7fc6eef1", (uint)fps); // a starting point every second
                Option(options, "8d390aac-dc5c-4200-b57f-814d04babab2", 0); // frames stay in order
                Com.Release(ref options);
            }

            _outputType = Media.NewType((Media.MajorType, Media.Video), (Media.SubType, Media.H264), (Media.AvgBitrate, (uint)bitrate),
                (Media.FrameSize, Media.Pair(width, height)), (Media.FrameRate, Media.Pair(fps, 1)), (Media.PixelAspect, Media.Pair(1, 1)),
                (Media.Interlace, 2u), (Media.Profile, 100u), (Media.Primaries, 2u), (Media.Transfer, 5u), (Media.Matrix, 1u), (Media.Range, 2u));
            Com.Check(Media.SetOutput(_transform, _outputType), "The video encoder doesn't support this size");
            var input = Media.NewType((Media.MajorType, Media.Video), (Media.SubType, Media.Nv12), (Media.FrameSize, Media.Pair(width, height)),
                (Media.FrameRate, Media.Pair(fps, 1)), (Media.PixelAspect, Media.Pair(1, 1)), (Media.Interlace, 2u),
                (Media.Primaries, 2u), (Media.Transfer, 5u), (Media.Matrix, 1u), (Media.Range, 2u));
            var accepted = Media.SetInput(_transform, input);
            Com.Release(ref input);
            Com.Check(accepted, "The video encoder doesn't support this format");
            ReadHeader();

            _events = Com.Query(_transform, new Guid("2CD0BD52-BCD5-4B89-B62C-EADC0C031E7D"), "The video encoder couldn't start");
            for (var i = 0; i < PoolSize; i++) _pool[i] = graphics.Texture(width, height, Graphics.Nv12);
            Com.Check(Media.Message(_transform, 0x10000000), "The video encoder couldn't start");
            Com.Check(Media.Message(_transform, 0x10000003), "The video encoder couldn't start");
        }
        catch { Dispose(); throw; }
    }

    private static nint Find(long adapter)
    {
        nint filter = 0;
        Com.Check(Media.MFCreateAttributes(&filter, 1), "The video encoder couldn't start");
        var key = Media.AdapterLuid;
        ((delegate* unmanaged<nint, Guid*, long*, uint, int>)Com.Method(filter, 26))(filter, &key, &adapter, 8);
        var output = stackalloc Guid[2] { Media.Video, Media.H264 };
        nint* found = null;
        uint count = 0;
        var code = Media.MFTEnum2(new Guid("f79eac7d-e545-4387-bdee-d647d7bde42a"), 0x4 | 0x40, null, output, filter, &found, &count);
        Com.Release(ref filter);
        nint result = 0;
        for (var i = 0; i < count && code >= 0; i++)
        {
            if (result == 0)
            {
                var type = Media.Transform;
                nint transform = 0;
                if (((delegate* unmanaged<nint, Guid*, nint*, int>)Com.Method(found[i], 33))(found[i], &type, &transform) >= 0) result = transform;
            }
            Com.Release(ref found[i]);
        }
        Marshal.FreeCoTaskMem((nint)found);
        return result != 0 ? result : throw new MediaException("This graphics card has no video encoder", code);
    }

    private static void Option(nint options, string key, uint value)
    {
        var id = new Guid(key);
        var variant = stackalloc ulong[3] { 19, value, 0 }; // a 32-bit number
        ((delegate* unmanaged<nint, Guid*, void*, int>)Com.Method(options, 9))(options, &id, variant);
    }

    /// <summary>A texture to draw the next frame into, or 0 when the encoder is still busy with earlier ones.</summary>
    public nint NextFrame()
    {
        Pump();
        if (Room) { _busySince = 0; return _pool[_next]; }
        if (_busySince == 0) _busySince = Clock.Now;
        else if (Clock.Now - _busySince > 5 * Clock.Second) throw new MediaException("The video encoder stopped responding", 0);
        Skipped++;
        return 0;
    }

    /// <summary>Waits for room instead of skipping, for when every frame counts.</summary>
    public nint NextFrameWaiting()
    {
        for (var waited = 0; ; waited++)
        {
            Pump();
            if (Room) return _pool[_next];
            if (waited > 20_000) throw new MediaException("The video encoder stopped responding", 0);
            Recorder.Sleep(_timer, Clock.Millisecond / 2);
        }
    }

    /// <summary>Waits for the last frames to come out.</summary>
    public void Finish()
    {
        for (var waited = 0; Behind; waited++)
        {
            Pump();
            if (waited > 10_000) throw new MediaException("The video encoder stopped responding", 0);
            if (Behind) Thread.Sleep(1);
        }
        Media.Message(_transform, 0x10000002);
        Com.Check(Media.Message(_transform, 1), "Video encoding failed");
        for (var waited = 0; !_drained; waited++)
        {
            Pump();
            if (waited > 10_000) throw new MediaException("The video encoder stopped responding", 0);
            Thread.Sleep(1);
        }
    }

    public void Submit(long time)
    {
        _waiting.Enqueue((_pool[_next], time));
        _next = (_next + 1) % PoolSize;
        if (_wanted > 0) Feed();
    }

    /// <summary>Takes in finished frames and hands over waiting ones.</summary>
    public void Work() => Pump();

    private void Feed()
    {
        var (texture, time) = _waiting.Dequeue();
        var buffer = Media.TextureBuffer(texture, _frameBytes);
        var sample = Media.NewSample(buffer, time, _frameTime);
        Com.Release(ref buffer);
        var code = Media.Input(_transform, sample);
        Com.Release(ref sample);
        Com.Check(code, "Video encoding failed");
        _wanted--;
        _inside++;
    }

    private void Pump()
    {
        while (true)
        {
            nint item = 0;
            var code = ((delegate* unmanaged<nint, uint, nint*, int>)Com.Method(_events, 3))(_events, 1, &item);
            if (code == NoEvents) return;
            Com.Check(code, "Video encoding failed");
            uint kind;
            int status;
            ((delegate* unmanaged<nint, uint*, int>)Com.Method(item, 33))(item, &kind);
            ((delegate* unmanaged<nint, int*, int>)Com.Method(item, 35))(item, &status);
            Com.Release(ref item);
            Com.Check(status, "Video encoding failed");
            if (kind == 601) { _wanted++; if (Behind) Feed(); }
            if (kind == 602) Collect();
            if (kind == 603) _drained = true;
        }
    }

    private void Collect()
    {
        nint sample = 0;
        var code = Media.Output(_transform, ref sample);
        if (code == StreamChanged)
        {
            Com.Check(Media.SetOutput(_transform, _outputType), "Video encoding failed");
            ReadHeader();
            return;
        }
        Com.Check(code, "Video encoding failed");
        _inside--;
        var time = Media.Time(sample);
        try
        {
            Media.Read(sample, data =>
            {
                var packet = _stream.Convert(data, out var key);
                if (packet.Length > 0) _ring.Add(packet, time, key);
            });
        }
        finally { Com.Release(ref sample); }
    }

    /// <summary>Some encoders give the stream headers here rather than inside the video.</summary>
    private void ReadHeader()
    {
        nint type = 0;
        if (((delegate* unmanaged<nint, uint, nint*, int>)Com.Method(_transform, 18))(_transform, 0, &type) < 0) return;
        if (Media.Blob(type, Media.SequenceHeader) is { } header) _stream.Convert(header, out _);
        Com.Release(ref type);
    }

    public void Dispose()
    {
        Recorder.CloseHandle(_timer);
        if (_transform != 0)
        {
            Media.Message(_transform, 0); // drop anything unfinished
            Media.Message(_transform, 0x10000001);
            if (Com.TryQuery(_transform, new Guid("97ec2ea4-0e42-4937-97ac-9d6d328824e1"), out var shutdown) >= 0)
            {
                ((delegate* unmanaged<nint, int>)Com.Method(shutdown, 3))(shutdown);
                Com.Release(ref shutdown);
            }
        }
        Com.Release(ref _events);
        Com.Release(ref _outputType);
        Com.Release(ref _transform);
        for (var i = 0; i < PoolSize; i++) Com.Release(ref _pool[i]);
        Com.Release(ref _manager);
    }
}
