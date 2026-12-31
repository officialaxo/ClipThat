using ClipThat.Core;
using ClipThat.Engine.Recording;

namespace ClipThat.Engine.Editing;

/// <summary>Works out the sound of an edited clip. Each separate sound of the clip stays separate until the caller mixes them.</summary>
internal sealed class EditSound(string path, ClipDetails clip) : IDisposable
{
    public const int Rate = 48000, Block = 480;
    private const double Soften = Rate * 0.003; // keeps hard cuts from clicking

    private readonly Dictionary<(int Track, int Side), SoundReader?> _clip = [];
    private readonly Dictionary<string, SoundReader?> _files = [];

    public int Tracks => Math.Max(1, clip.Sounds.Count);

    /// <summary>Fills one block for each track, starting at a position counted in samples per channel.</summary>
    public void Read(EditPlan plan, EditTimeline timeline, long from, float[][] tracks)
    {
        foreach (var track in tracks) track.AsSpan().Clear();
        long time = from * EditPlan.Second / Rate, end = (from + Block) * EditPlan.Second / Rate;
        for (var i = 0; i < timeline.Parts.Count; i++)
        {
            var part = timeline.Parts[i];
            if (part.End <= time || part.Start >= end) continue;
            for (var t = 0; t < clip.Sounds.Count; t++)
            {
                var volume = part.Piece.Volume * plan.Volumes.GetValueOrDefault(clip.Sounds[t].Name, 1);
                if (volume > 0 && Reader(t, i % 2) is { } reader) AddPart(timeline, i, reader, volume, from, tracks[t]);
            }
        }
        foreach (var item in plan.Items)
        {
            if (item.Kind != EditItemKind.Sound || item.Volume <= 0) continue;
            var (start, stop) = timeline.Span(item);
            if (stop > time && start < end && FileReader(item) is { } reader) AddFile(item, reader, start, stop, from, tracks[0]);
        }
    }

    private static void AddPart(EditTimeline timeline, int index, SoundReader reader, double volume, long from, float[] track)
    {
        var part = timeline.Parts[index];
        double start = Samples(part.Start), length = Samples(part.End) - start, speed = part.Piece.Speed, first = Samples(part.Piece.Start);
        var before = index > 0 ? timeline.Parts[index - 1] : null;
        var after = index + 1 < timeline.Parts.Count ? timeline.Parts[index + 1] : null;
        double rise = part.In > 0 ? Samples(part.In) : Continues(before, part) ? 0 : Soften;
        double fall = part.Out > 0 ? Samples(part.Out) : after is { Overlaps: true, In: > 0 } ? Samples(after.In) : Continues(part, after) ? 0 : Soften;

        var begin = (int)Math.Max(0, Math.Ceiling(start - from));
        var stop = (int)Math.Min(Block, start + length - from);
        if (stop <= begin) return;
        var source = first + (from + begin - start) * speed;
        var origin = (long)Math.Max(0, Math.Floor(source));
        var samples = reader.Get(origin, (int)Math.Ceiling((stop - begin) * speed) + 3);
        for (var i = begin; i < stop; i++)
        {
            var at = Math.Max(0, source + (i - begin) * speed - origin);
            var whole = (int)at;
            var rest = (float)(at - whole);
            double played = from + i - start, left = length - played;
            var gain = (float)(volume * (played < rise ? played / rise : 1) * (left < fall ? left / fall : 1));
            track[i * 2] += (samples[whole * 2] * (1 - rest) + samples[whole * 2 + 2] * rest) * gain;
            track[i * 2 + 1] += (samples[whole * 2 + 1] * (1 - rest) + samples[whole * 2 + 3] * rest) * gain;
        }
    }

    private static void AddFile(EditItem item, SoundReader reader, long start, long stop, long from, float[] track)
    {
        double first = Samples(start), length = Samples(stop) - first, fall = Math.Min(Rate * 0.4, length / 4);
        var begin = (int)Math.Max(0, Math.Ceiling(first - from));
        var end = (int)Math.Min(Block, first + length - from);
        if (end <= begin) return;
        var samples = reader.Get((long)(Samples(item.Skip) + from + begin - first), end - begin);
        for (var i = begin; i < end; i++)
        {
            double played = from + i - first, left = length - played;
            var gain = (float)(item.Volume * Math.Min(1, played / Soften) * Math.Min(1, left / fall));
            track[i * 2] += samples[(i - begin) * 2] * gain;
            track[i * 2 + 1] += samples[(i - begin) * 2 + 1] * gain;
        }
    }

    private static double Samples(long time) => time * (double)Rate / EditPlan.Second;

    /// <summary>A split with nothing removed should not be heard.</summary>
    private static bool Continues(EditTimeline.Part? a, EditTimeline.Part? b) =>
        a is not null && b is not null && a.Piece.End == b.Piece.Start && a.Piece.Speed == b.Piece.Speed && a.Piece.Volume == b.Piece.Volume;

    private SoundReader? Reader(int track, int side)
    {
        if (!_clip.TryGetValue((track, side), out var reader)) _clip[(track, side)] = reader = Open(path, clip.Sounds[track].Track, clip.Sounds[track].Shift);
        return reader;
    }

    private SoundReader? FileReader(EditItem item)
    {
        var key = $"{item.Id}|{item.Path}"; // the same file may be used twice at different moments
        if (!_files.TryGetValue(key, out var reader)) _files[key] = reader = Open(item.Path, 0);
        return reader;
    }

    /// <summary>A sound that can't be opened, such as a music file that was moved, is left silent.</summary>
    private static SoundReader? Open(string file, int track, int shift = 0)
    {
        try { return new SoundReader(file, track, shift); }
        catch (MediaException e) { Log.Write($"Error: a sound could not be opened for editing. {e.Message}"); return null; }
    }

    public void Dispose() { foreach (var reader in _clip.Values.Concat(_files.Values)) reader?.Dispose(); }
}

/// <summary>Plays sound on the default output, and knows how much has really been heard.</summary>
internal sealed unsafe partial class Speaker : IDisposable
{
    private nint _client, _render;
    private uint _size;

    public Speaker()
    {
        nint devices = 0, device = 0, made = 0;
        try
        {
            Guid type = new("BCDE0395-E52F-467C-8E3D-C4579291692E"), wanted = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
            Com.Check(CoCreateInstance(&type, 0, 23, &wanted, &devices), "Speakers");
            Com.Check(((delegate* unmanaged<nint, int, int, nint*, int>)Com.Method(devices, 4))(devices, 0, 0, &device), "Speakers");
            var client = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
            Com.Check(((delegate* unmanaged<nint, Guid*, uint, void*, nint*, int>)Com.Method(device, 3))(device, &client, 23, null, &made), "Speakers");
            _client = made;
            const int rate = EditSound.Rate;
            var format = stackalloc ushort[9] { 3, 2, rate & 0xFFFF, rate >> 16, (rate * 8) & 0xFFFF, (rate * 8) >> 16, 8, 32, 0 };
            Com.Check(((delegate* unmanaged<nint, int, uint, long, long, ushort*, Guid*, int>)Com.Method(_client, 3))(_client, 0, 0x80000000 | 0x08000000, 200 * Clock.Millisecond, 0, format, null), "Speakers");
            uint size;
            ((delegate* unmanaged<nint, uint*, int>)Com.Method(_client, 4))(_client, &size);
            _size = size;
            var service = new Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
            Com.Check(((delegate* unmanaged<nint, Guid*, nint*, int>)Com.Method(_client, 14))(_client, &service, &made), "Speakers");
            _render = made;
        }
        catch { Dispose(); throw; }
        finally { Com.Release(ref device); Com.Release(ref devices); }
    }

    /// <summary>Samples per channel handed over but not heard yet.</summary>
    public int Waiting
    {
        get
        {
            uint waiting;
            Com.Check(((delegate* unmanaged<nint, uint*, int>)Com.Method(_client, 6))(_client, &waiting), "Speakers");
            return (int)waiting;
        }
    }

    public bool HasRoom(int waiting) => waiting + EditSound.Block <= Math.Min(_size, EditSound.Rate / 8);

    public void Add(ReadOnlySpan<float> samples)
    {
        byte* target;
        var frames = (uint)samples.Length / 2;
        Com.Check(((delegate* unmanaged<nint, uint, byte**, int>)Com.Method(_render, 3))(_render, frames, &target), "Speakers");
        samples.CopyTo(new Span<float>(target, samples.Length));
        ((delegate* unmanaged<nint, uint, uint, int>)Com.Method(_render, 4))(_render, frames, 0);
    }

    public void Start() => Com.Check(((delegate* unmanaged<nint, int>)Com.Method(_client, 10))(_client), "Speakers");

    public void Stop()
    {
        ((delegate* unmanaged<nint, int>)Com.Method(_client, 11))(_client);
        ((delegate* unmanaged<nint, int>)Com.Method(_client, 12))(_client);
    }

    public void Dispose()
    {
        if (_client != 0) ((delegate* unmanaged<nint, int>)Com.Method(_client, 11))(_client);
        Com.Release(ref _render);
        Com.Release(ref _client);
    }

    [System.Runtime.InteropServices.LibraryImport("ole32")] private static partial int CoCreateInstance(Guid* type, nint outer, uint context, Guid* asType, nint* result);
}
