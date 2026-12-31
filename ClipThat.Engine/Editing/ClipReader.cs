using System.Runtime.InteropServices;
using ClipThat.Core;
using ClipThat.Engine.Recording;

namespace ClipThat.Engine.Editing;

/// <param name="Name">What it is called in the clip.</param>
/// <param name="Track">Which of the sound tracks Windows lists it is.</param>
/// <param name="Shift">How many samples too late Windows says its sound is.</param>
internal sealed record ClipTrack(string Name, int Track, int Shift);

/// <param name="Sounds">The separate sounds in the clip.</param>
/// <param name="HasMix">The first track is everything together, which is made again when saving.</param>
internal sealed record ClipDetails(int Width, int Height, int Fps, long Length, List<ClipTrack> Sounds, bool HasMix, string MixName)
{
    public static unsafe ClipDetails Read(string path)
    {
        using var source = new MediaSource(path, 0);
        var type = source.NativeType(MediaSource.Video);
        if (type == 0) throw new MediaException("This file has no video", 0);
        ulong size;
        var key = Media.FrameSize;
        ((delegate* unmanaged<nint, Guid*, ulong*, int>)Com.Method(type, 8))(type, &key, &size);
        Com.Release(ref type);
        var length = source.Length;
        var (listed, pictures) = Mp4.ReadTracks(path);
        var names = listed.Select(t => t.Name).ToList();
        var fps = pictures / Math.Max(0.1, length / (double)EditPlan.Second);
        var tracks = source.SoundStreams.Count;

        // Clips with a microphone hold the mix, each sound on its own, and the mix again.
        var mixed = names.Count >= 4 && names.Count == tracks && names[0] == names[^1];
        var ours = mixed || names is ["Game"];
        List<ClipTrack> sounds = mixed ? Match(source, listed) : tracks > 0 ? [new(ours ? "Game" : "Sound", 0, ours ? Late(listed[0]) : 0)] : [];
        return new ClipDetails((int)(size >> 32), (int)size, fps is > 1 and < 40 ? 30 : 60, length, sounds, mixed, mixed ? names[0] : "Game");
    }

    /// <summary>Windows adds the unheard start of a track to its times instead of removing it, and leaves out the first packet.</summary>
    private static int Late(Mp4.SoundInfo track) => 2 * track.Trim - 1024;

    /// <summary>Windows lists tracks in another order than the file does, so each is found by the sizes of its packets.</summary>
    private static List<ClipTrack> Match(MediaSource source, List<Mp4.SoundInfo> listed)
    {
        var streams = source.SoundStreams;
        var left = Enumerable.Range(0, streams.Count).Reverse().ToList(); // reversed is what Windows does so far
        var sizes = streams.Select(s => source.PacketSizes(s, 60)).ToList();
        int Alike(int stream, Mp4.SoundInfo track) => Enumerable.Range(0, 2).Max(skip => sizes[stream].Zip(track.Sizes.Skip(skip)).Count(p => p.First == p.Second));
        var found = new int[listed.Count];
        // Everything together comes first and last, and is matched too so that it is not mistaken for one of the others.
        for (var i = 0; i < listed.Count; i++)
        {
            found[i] = left.MaxBy(s => Alike(s, listed[i]));
            left.Remove(found[i]);
        }
        return Enumerable.Range(1, listed.Count - 2).Select(i => new ClipTrack(listed[i].Name, found[i], Late(listed[i]))).ToList();
    }
}

/// <summary>Opens a video, sound or music file with the decoders built into Windows. Used from one thread at a time.</summary>
internal sealed unsafe partial class MediaSource : IDisposable
{
    public const uint Video = 0xFFFFFFFC, FirstSound = 0xFFFFFFFD;
    private const uint All = 0xFFFFFFFE, Whole = 0xFFFFFFFF;
    private nint _reader;

    public MediaSource(string path, nint deviceManager)
    {
        Media.Start();
        nint attributes = 0, reader = 0;
        Com.Check(Media.MFCreateAttributes(&attributes, 2), "Media file");
        Media.Set(attributes, new Guid("a634a91c-822b-41b9-a494-4de4643612b0"), 1); // use the graphics card's decoder
        if (deviceManager != 0)
        {
            var key = new Guid("ec822da2-e1e9-4b29-a0d8-563c719f5269");
            ((delegate* unmanaged<nint, Guid*, nint, int>)Com.Method(attributes, 27))(attributes, &key, deviceManager);
        }
        int code;
        fixed (char* url = path) code = MFCreateSourceReaderFromURL(url, attributes, &reader);
        Com.Release(ref attributes);
        Com.Check(code, "This file can't be opened");
        _reader = reader;
    }

    public nint NativeType(uint stream)
    {
        nint type = 0;
        return ((delegate* unmanaged<nint, uint, uint, nint*, int>)Com.Method(_reader, 5))(_reader, stream, 0, &type) < 0 ? 0 : type;
    }

    public List<uint> SoundStreams
    {
        get
        {
            var found = new List<uint>();
            for (uint i = 0; NativeType(i) is var type && type != 0; i++)
            {
                Guid key = Media.MajorType, kind;
                ((delegate* unmanaged<nint, Guid*, Guid*, int>)Com.Method(type, 10))(type, &key, &kind);
                Com.Release(ref type);
                if (kind == Media.Audio) found.Add(i);
            }
            return found;
        }
    }

    public long Length
    {
        get
        {
            var key = new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
            var value = stackalloc long[3];
            return ((delegate* unmanaged<nint, uint, Guid*, long*, int>)Com.Method(_reader, 12))(_reader, Whole, &key, value) < 0 ? 0 : value[1];
        }
    }

    /// <summary>Decodes only this stream, into this format.</summary>
    public void Select(uint stream, nint type)
    {
        ((delegate* unmanaged<nint, uint, int, int>)Com.Method(_reader, 4))(_reader, All, 0);
        ((delegate* unmanaged<nint, uint, int, int>)Com.Method(_reader, 4))(_reader, stream, 1);
        var code = ((delegate* unmanaged<nint, uint, void*, nint, int>)Com.Method(_reader, 7))(_reader, stream, null, type);
        Com.Release(ref type);
        Com.Check(code, "This file can't be played");
    }

    /// <summary>Reads packets without decoding them.</summary>
    public List<int> PacketSizes(uint stream, int count)
    {
        ((delegate* unmanaged<nint, uint, int, int>)Com.Method(_reader, 4))(_reader, All, 0);
        ((delegate* unmanaged<nint, uint, int, int>)Com.Method(_reader, 4))(_reader, stream, 1);
        Seek(0);
        var sizes = new List<int>();
        while (sizes.Count < count && Next(stream, out _) is var sample && sample != 0)
        {
            Media.Read(sample, data => sizes.Add(data.Length));
            Com.Release(ref sample);
        }
        return sizes;
    }

    public void Seek(long time)
    {
        var none = Guid.Empty;
        var value = stackalloc long[3] { 20, Math.Max(0, time), 0 };
        Com.Check(((delegate* unmanaged<nint, Guid*, long*, int>)Com.Method(_reader, 8))(_reader, &none, value), "Could not move in this file");
    }

    /// <summary>The next decoded piece, which the caller must release, or 0 at the end.</summary>
    public nint Next(uint stream, out long time)
    {
        while (true)
        {
            uint flags; long at; nint sample = 0;
            Com.Check(((delegate* unmanaged<nint, uint, uint, uint*, uint*, long*, nint*, int>)Com.Method(_reader, 9))(_reader, stream, 0, null, &flags, &at, &sample), "This file could not be read");
            time = at;
            if (sample != 0) return sample;
            if ((flags & 3) != 0) return 0;
        }
    }

    public void Dispose() => Com.Release(ref _reader);

    /// <summary>Must be called once on every thread that reads media.</summary>
    public static void PrepareThread() => _ = CoInitializeEx(0, 0);

    [LibraryImport("mfreadwrite")] private static partial int MFCreateSourceReaderFromURL(char* url, nint attributes, nint* reader);
    [LibraryImport("ole32")] private static partial int CoInitializeEx(nint reserved, uint kind);
}

/// <summary>Gives the picture at any moment of a clip, decoded on the graphics card.</summary>
internal sealed unsafe class PictureReader : IDisposable
{
    private const long Tolerance = 2 * Clock.Millisecond, SkipAhead = Clock.Second * 3 / 2;

    private readonly Lock _gate = new();
    private readonly MediaSource _source;
    private readonly Scaler _toScreen;
    private nint _manager, _picture, _current, _next;
    private long _currentTime, _nextTime, _earliest;
    private bool _drawn;

    public PictureReader(Graphics graphics, string path, int width, int height)
    {
        uint token;
        nint manager = 0;
        Media.Start();
        Com.Check(Media.MFCreateDXGIDeviceManager(&token, &manager), "Video decoder");
        _manager = manager;
        Com.Check(((delegate* unmanaged<nint, nint, uint, int>)Com.Method(_manager, 7))(_manager, graphics.Device, token), "Video decoder");
        _source = new MediaSource(path, _manager);
        _source.Select(MediaSource.Video, Media.NewType((Media.MajorType, Media.Video), (Media.SubType, Media.Nv12)));
        _picture = graphics.Texture(width, height, Graphics.Bgra);
        _toScreen = new Scaler(graphics, width, height, width, height, toVideo: false, stretch: true, fromVideo: true);
    }

    /// <summary>Gets a moment ready in the background, so moving to it later doesn't cause a pause.</summary>
    public void Prepare(long time) => ThreadPool.QueueUserWorkItem(_ =>
    {
        MediaSource.PrepareThread();
        lock (_gate)
        {
            try { if (_picture != 0) MoveTo(time); }
            catch (MediaException) { } // reported when the picture is really needed
        }
    });

    /// <summary>The same texture every time, holding the picture shown at this moment.</summary>
    public nint At(long time)
    {
        lock (_gate)
        {
            MoveTo(time);
            if (!_drawn && _current != 0) { Draw(); _drawn = true; }
            return _picture;
        }
    }

    private void MoveTo(long time)
    {
        time += Tolerance;
        if (_current == 0 || time < _earliest || time > _currentTime + SkipAhead)
        {
            Com.Release(ref _current);
            Com.Release(ref _next);
            _source.Seek(time - Tolerance);
            _current = _source.Next(MediaSource.Video, out _currentTime);
            _next = _current == 0 ? 0 : _source.Next(MediaSource.Video, out _nextTime);
            _earliest = Math.Min(time, _currentTime); // a clip's first picture may come slightly after its start
            _drawn = false;
        }
        while (_next != 0 && _nextTime <= time)
        {
            Com.Release(ref _current);
            (_current, _currentTime, _drawn) = (_next, _nextTime, false);
            _earliest = _currentTime;
            _next = _source.Next(MediaSource.Video, out _nextTime);
        }
    }

    private void Draw()
    {
        nint buffer = 0, texture = 0, surface = 0;
        try
        {
            Com.Check(((delegate* unmanaged<nint, uint, nint*, int>)Com.Method(_current, 40))(_current, 0, &buffer), "Video picture");
            surface = Com.Query(buffer, new Guid("e7174cfa-1c9e-48b1-8866-626226bfc258"), "This graphics card can't decode the video");
            var type = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            uint slice;
            Com.Check(((delegate* unmanaged<nint, Guid*, nint*, int>)Com.Method(surface, 3))(surface, &type, &texture), "Video picture");
            ((delegate* unmanaged<nint, uint*, int>)Com.Method(surface, 4))(surface, &slice);
            _toScreen.Run(texture, _picture, slice);
        }
        finally { Com.Release(ref texture); Com.Release(ref surface); Com.Release(ref buffer); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            Com.Release(ref _current);
            Com.Release(ref _next);
            _toScreen?.Dispose();
            _source?.Dispose();
            Com.Release(ref _picture);
            Com.Release(ref _manager);
        }
    }
}

/// <summary>Gives 48 kHz stereo sound from any moment of a file.</summary>
internal sealed class SoundReader : IDisposable
{
    private const int Rate = 48000, Keep = Rate * 2;

    private readonly MediaSource _source;
    private readonly uint _stream;
    private readonly int _shift;
    private readonly long _length;
    private float[] _data = new float[Rate * 4];
    private long _start = -1;
    private int _count;
    private bool _ended;

    /// <param name="track">Which sound track of the file, counted from 0.</param>
    /// <param name="shift">How many samples too late the file's times are.</param>
    public SoundReader(string path, int track, int shift = 0)
    {
        _shift = shift;
        _source = new MediaSource(path, 0);
        try
        {
            var streams = _source.SoundStreams;
            if (track >= streams.Count) throw new MediaException("This file has no sound", 0);
            _stream = streams[track];
            _length = _source.Length * Rate / EditPlan.Second;
            _source.Select(_stream, Media.NewType((Media.MajorType, Media.Audio), (Media.SubType, new Guid(3, 0, 0x10, 0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71)),
                (Media.SampleBits, 32u), (Media.SampleRate, (uint)Rate), (Media.Channels, 2u), (Media.BlockAlign, 8u), (Media.AvgBytes, Rate * 8u)));
        }
        catch { _source.Dispose(); throw; }
    }

    public static long LengthOf(string path)
    {
        using var source = new MediaSource(path, 0);
        if (source.SoundStreams.Count == 0) throw new MediaException("This file has no sound", 0);
        return source.Length;
    }

    /// <summary>Stereo samples from a position counted in samples per channel. Anything outside the file is silent.</summary>
    public ReadOnlySpan<float> Get(long from, int count)
    {
        if (from < 0) from = 0;
        if (from >= _length) return new float[count * 2];
        if (_start < 0 || from < _start || from > _start + _count + Rate)
        {
            _source.Seek((from + _shift) * EditPlan.Second / Rate);
            (_start, _count, _ended) = (-1, 0, false);
        }
        while (!_ended && (_start < 0 || _start + _count < from + count))
        {
            var sample = _source.Next(_stream, out var time);
            if (sample == 0) { _ended = true; if (_start < 0) _start = from; break; }
            if (_start < 0)
            {
                var first = (long)Math.Round(time * (double)Rate / EditPlan.Second) - _shift;
                _start = first > from ? Pad(from, first) : first;
            }
            Media.Read(sample, data =>
            {
                var samples = MemoryMarshal.Cast<byte, float>(data);
                Room(samples.Length / 2, from);
                samples.CopyTo(_data.AsSpan(_count * 2));
                _count += samples.Length / 2;
            });
            Com.Release(ref sample);
        }
        var need = (int)(from - _start) + count;
        if (need > _count)
        {
            var missing = need - _count;
            Room(missing, from); // may drop old sound, which moves the start
            _data.AsSpan(_count * 2, missing * 2).Clear();
        }
        return _data.AsSpan((int)(from - _start) * 2, count * 2);
    }

    /// <summary>Fills the time before a track's first sound with silence.</summary>
    private long Pad(long from, long first)
    {
        var silent = (int)Math.Min(Rate * 30L, first - from);
        Room(silent, from);
        _data.AsSpan(0, silent * 2).Clear();
        _count = silent;
        return from;
    }

    private void Room(int more, long from)
    {
        if (_start >= 0 && from - _start > Keep)
        {
            var drop = (int)Math.Min(_count, from - _start - Rate / 10);
            Array.Copy(_data, drop * 2, _data, 0, (_count - drop) * 2);
            _start += drop;
            _count -= drop;
        }
        if ((_count + more) * 2 > _data.Length) Array.Resize(ref _data, (_count + more) * 3);
    }

    public void Dispose() => _source.Dispose();
}
