using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using ClipThat.Core;

namespace ClipThat.Engine.Recording;

/// <summary>Records only the sound made by one program and the programs it started.</summary>
internal sealed unsafe class GameSound : SoundCapture
{
    private readonly int _processId;
    private readonly Action<string?> _report;

    public GameSound(int processId, long start, SoundOutput output, Action<string?> report) : base("Game sound", start, output)
    {
        (_processId, _report) = (processId, report);
        Begin();
    }

    protected override void Open() => OpenProgram(_processId);
    protected override void Opened() => _report(null);
    protected override int QuickTries => 10; // Windows can refuse for a moment while an earlier recording of the game is closing

    protected override void Failed(MediaException e)
    {
        base.Failed(e);
        _report("Windows isn't sharing it");
    }
}

/// <summary>Turns a Windows sound source into an unbroken stream of 48 kHz stereo samples that stays in step with the video.</summary>
internal abstract unsafe partial class SoundCapture : IDisposable
{
    private const int Rate = 48000;
    private const long GapLimit = 40 * Clock.Millisecond, Late = 200 * Clock.Millisecond;

    private readonly string _name;
    private readonly SoundOutput _output;
    private readonly Thread _thread;
    private readonly ManualResetEvent _stop = new(false);
    private readonly AutoResetEvent _ready = new(false);
    private readonly long _start;
    private long _written;
    private nint _client, _capture;

    protected string Name => _name;

    /// <summary>How loud this is in the clip, in percent. Read again for every bit of sound.</summary>
    public Func<int>? Volume { get; init; }
    private double _level = -1;
    private short[] _scaled = [];

    /// <summary>Called when no more sound will come.</summary>
    public Action? Ended { get; init; }

    protected SoundCapture(string name, long start, SoundOutput output)
    {
        (_name, _start, _output) = (name, start, output);
        _thread = new Thread(Run) { IsBackground = true, Name = name, Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>Called by the finished object, so the thread never sees one half built.</summary>
    protected void Begin() => _thread.Start();

    protected abstract void Open();
    protected virtual void Opened() { }
    protected virtual void Closed() { }
    protected virtual bool Lost => false;
    protected virtual int RetrySeconds => 5;
    /// <summary>How often it tries again right away before that counts as a failure.</summary>
    protected virtual int QuickTries => 0;
    protected virtual void Failed(MediaException e) => Log.Write($"{_name} isn't available: {e.Message}");
    protected virtual ReadOnlySpan<short> Prepare(ReadOnlySpan<short> samples) => samples;

    private void Run()
    {
        var retryAt = 0L;
        int failure = 0, tries = 0;
        try
        {
            while (true)
            {
                if (_client == 0 && Clock.Now >= retryAt)
                {
                    try { Open(); Opened(); failure = tries = 0; }
                    catch (MediaException e)
                    {
                        if (++tries <= QuickTries)
                        {
                            Close();
                            retryAt = Clock.Now + 300 * Clock.Millisecond;
                            continue;
                        }
                        if (e.Code != failure) Failed(e);
                        failure = e.Code == 0 ? -1 : e.Code;
                        Close();
                        retryAt = Clock.Now + RetrySeconds * Clock.Second;
                    }
                }
                if (WaitHandle.WaitAny([_stop, _ready], 100) == 0) break;
                if (_client != 0 && (!Collect() || Lost)) { Close(); retryAt = Clock.Now + Clock.Second; }
                // Keeps the track in step with the video while the game is silent.
                FillTo(Clock.Now - Late);
            }
        }
        catch (Exception e) { Log.Write($"Error: {_name} stopped. {e}"); }
        finally { Close(); Ended?.Invoke(); }
    }

    private bool Collect()
    {
        while (true)
        {
            uint size;
            if (((delegate* unmanaged<nint, uint*, int>)Com.Method(_capture, 5))(_capture, &size) < 0) return false;
            if (size == 0) return true;
            byte* data;
            uint frames, flags;
            ulong position, time;
            var code = ((delegate* unmanaged<nint, byte**, uint*, uint*, ulong*, ulong*, int>)Com.Method(_capture, 3))(_capture, &data, &frames, &flags, &position, &time);
            if (code < 0) return false;
            if (frames > 0) Add(new ReadOnlySpan<short>(data, (int)frames * 2), (flags & 2) != 0, (flags & 4) != 0 || time == 0 ? Clock.Now : (long)time);
            ((delegate* unmanaged<nint, uint, int>)Com.Method(_capture, 4))(_capture, frames);
        }
    }

    private void Add(ReadOnlySpan<short> samples, bool silent, long time)
    {
        var drift = time - (_start + _written * Clock.Second / Rate);
        if (drift > GapLimit) FillTo(time);
        else if (drift < -GapLimit)
        {
            var skip = (int)Math.Min(samples.Length / 2, -drift * Rate / Clock.Second);
            samples = samples[(skip * 2)..];
        }
        if (samples.IsEmpty) return;
        if (silent) { Silence(samples.Length / 2); return; }
        _output(Scale(Prepare(samples)));
        _written += samples.Length / 2;
    }

    private ReadOnlySpan<short> Scale(ReadOnlySpan<short> samples)
    {
        var wanted = (Volume?.Invoke() ?? 100) / 100.0;
        if (_level < 0) _level = wanted;
        if (wanted == 1 && _level == 1) return samples;
        if (_scaled.Length < samples.Length) _scaled = new short[samples.Length];
        for (var i = 0; i < samples.Length; i++) // moves over to a new volume, because a sudden change clicks
        {
            var level = _level + (wanted - _level) * i / samples.Length;
            _scaled[i] = level <= 1 ? (short)(samples[i] * level) : Mixer.Limit((int)(samples[i] * level));
        }
        _level = wanted;
        return _scaled.AsSpan(0, samples.Length);
    }

    private void FillTo(long time) => Silence((time - _start) * Rate / Clock.Second - _written);

    private void Silence(long frames)
    {
        Span<short> empty = stackalloc short[960];
        empty.Clear();
        while (frames > 0)
        {
            var count = (int)Math.Min(frames, 480);
            _output(empty[..(count * 2)]);
            _written += count;
            frames -= count;
        }
    }

    protected void OpenProgram(int id)
    {
        var options = stackalloc int[3] { 1, id, 0 }; // process loopback, including programs it started
        var variant = stackalloc ulong[3] { 65, 12, (ulong)options };
        Open(@"VAD\Process_Loopback", variant, 0x00020000);
    }

    protected void Open(string device, void* options = null, uint kind = 0)
    {
        using var done = new ManualResetEvent(false);
        var handler = new Completion(done);
        var wrappers = new StrategyBasedComWrappers();
        var unknown = wrappers.GetOrCreateComInterfaceForObject(handler, CreateComInterfaceFlags.None);
        nint callback = 0, operation = 0, client = 0;
        try
        {
            callback = Com.Query(unknown, typeof(ICompletion).GUID, _name);
            var type = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
            Com.Check(ActivateAudioInterfaceAsync(device, &type, options, callback, &operation), _name);
            if (!done.WaitOne(5000)) throw new MediaException($"{_name} took too long to start", 0);
            int result;
            Com.Check(((delegate* unmanaged<nint, int*, nint*, int>)Com.Method(operation, 3))(operation, &result, &client), _name);
            Com.Check(result, _name);
            _client = client;
            GC.KeepAlive(handler);
        }
        finally { Com.Release(ref operation); Com.Release(ref callback); Com.Release(ref unknown); }

        var format = stackalloc ushort[9] { 1, 2, Rate & 0xFFFF, Rate >> 16, (Rate * 4) & 0xFFFF, (Rate * 4) >> 16, 4, 16, 0 };
        Com.Check(((delegate* unmanaged<nint, int, uint, long, long, ushort*, Guid*, int>)Com.Method(_client, 3))
            (_client, 0, kind | 0x00040000 | 0x80000000 | 0x08000000, 200 * Clock.Millisecond, 0, format, null), _name);
        Com.Check(((delegate* unmanaged<nint, nint, int>)Com.Method(_client, 13))(_client, _ready.SafeWaitHandle.DangerousGetHandle()), _name);
        var service = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
        nint capture = 0;
        Com.Check(((delegate* unmanaged<nint, Guid*, nint*, int>)Com.Method(_client, 14))(_client, &service, &capture), _name);
        _capture = capture;
        Com.Check(((delegate* unmanaged<nint, int>)Com.Method(_client, 10))(_client), _name);
    }

    private void Close()
    {
        if (_client != 0) ((delegate* unmanaged<nint, int>)Com.Method(_client, 11))(_client);
        Com.Release(ref _capture);
        Com.Release(ref _client);
        Closed();
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join();
        _stop.Dispose();
        _ready.Dispose();
    }

    [GeneratedComInterface, Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    internal partial interface ICompletion { void ActivateCompleted(nint operation); }

    // Tells Windows the object may be called from any thread.
    [GeneratedComInterface, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90")]
    internal partial interface IAgile;

    [GeneratedComClass]
    internal sealed partial class Completion(ManualResetEvent done) : ICompletion, IAgile
    {
        public void ActivateCompleted(nint operation) => done.Set();
    }

    [LibraryImport("mmdevapi", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ActivateAudioInterfaceAsync(string device, Guid* type, void* options, nint handler, nint* operation);
}

/// <summary>Compresses 48 kHz stereo sound with the encoder built into Windows.</summary>
internal sealed unsafe partial class AacEncoder : IDisposable
{
    private const int NeedMore = unchecked((int)0xC00D6D72);
    private readonly PacketRing _ring;
    private readonly long _start;
    private nint _transform;
    private long _in, _out;

    public AacEncoder(PacketRing ring, long start, int bytesPerSecond)
    {
        (_ring, _start) = (ring, start);
        Media.Start();
        _ = CoInitializeEx(0, 0);
        var encoder = new Guid("93AF0C51-2275-45d2-A35B-F2BA21CAED00");
        var type = Media.Transform;
        nint transform = 0;
        Com.Check(CoCreateInstance(&encoder, 0, 1, &type, &transform), "The sound encoder couldn't start");
        _transform = transform;
        var input = Media.NewType((Media.MajorType, Media.Audio), (Media.SubType, Media.Pcm), (Media.SampleBits, 16u), (Media.SampleRate, 48000u),
            (Media.Channels, 2u), (Media.BlockAlign, 4u), (Media.AvgBytes, 192000u));
        var output = Media.NewType((Media.MajorType, Media.Audio), (Media.SubType, Media.Aac), (Media.SampleBits, 16u), (Media.SampleRate, 48000u),
            (Media.Channels, 2u), (Media.AvgBytes, (uint)bytesPerSecond), (Media.AacPayload, 0u));
        var code = Media.SetInput(_transform, input);
        if (code >= 0) code = Media.SetOutput(_transform, output);
        Com.Release(ref input);
        Com.Release(ref output);
        if (code < 0) Com.Release(ref _transform);
        Com.Check(code, "The sound encoder couldn't start");
        Media.Message(_transform, 0x10000000);
        Media.Message(_transform, 0x10000003);
    }

    public void Add(ReadOnlySpan<short> samples)
    {
        var buffer = Media.NewBuffer(samples.Length * 2);
        Media.Fill(buffer, MemoryMarshal.AsBytes(samples));
        var frames = samples.Length / 2;
        var sample = Media.NewSample(buffer, _in * Clock.Second / 48000, frames * Clock.Second / 48000);
        Com.Release(ref buffer);
        _in += frames;
        var code = Media.Input(_transform, sample);
        Com.Release(ref sample);
        Com.Check(code, "Sound encoding failed");
        while (Collect()) { }
    }

    private bool Collect()
    {
        var buffer = Media.NewBuffer(8192);
        var sample = Media.NewSample(buffer, 0, 0);
        Com.Release(ref buffer);
        try
        {
            var code = Media.Output(_transform, ref sample);
            if (code == NeedMore) return false;
            Com.Check(code, "Sound encoding failed");
            // The encoder adds one packet of lead-in, so each packet is heard one packet earlier than it is counted.
            var time = _start + (_out++ - 1) * 1024 * Clock.Second / 48000;
            Media.Read(sample, data => _ring.Add(data, time, key: true));
            return true;
        }
        finally { Com.Release(ref sample); }
    }

    public void Dispose() => Com.Release(ref _transform);

    [LibraryImport("ole32")] private static partial int CoInitializeEx(nint reserved, uint kind);
    [LibraryImport("ole32")] private static partial int CoCreateInstance(Guid* type, nint outer, uint context, Guid* asType, nint* result);
}
