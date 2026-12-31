namespace ClipThat.Core;

public delegate void SoundOutput(ReadOnlySpan<short> samples);

/// <summary>Adds streams of samples together. All must start at the same moment and have no gaps.</summary>
public sealed class Mixer(SoundOutput output, int sources = 2)
{
    private sealed class Source { public short[] Waiting = new short[24000]; public int Count; public bool Ended; }

    private readonly Source[] _sources = [.. Enumerable.Range(0, sources).Select(_ => new Source())];
    private int[] _sums = new int[24000];
    private short[] _mixed = new short[24000];

    public void Add(int source, ReadOnlySpan<short> samples)
    {
        lock (_sources)
        {
            var s = _sources[source];
            var needed = s.Count + samples.Length;
            if (s.Waiting.Length < needed) Array.Resize(ref s.Waiting, needed * 2);
            samples.CopyTo(s.Waiting.AsSpan(s.Count));
            s.Count = needed;
            Mix();
        }
    }

    /// <summary>The others carry on without it.</summary>
    public void End(int source)
    {
        lock (_sources) { _sources[source].Ended = true; Mix(); }
    }

    private void Mix()
    {
        var going = _sources.Where(s => !s.Ended).ToList();
        var ready = going.Count > 0 ? going.Min(s => s.Count) : _sources.Max(s => s.Count);
        if (ready == 0) return;
        if (_mixed.Length < ready) (_mixed, _sums) = (new short[ready * 2], new int[ready * 2]);
        Array.Clear(_sums, 0, ready);
        foreach (var s in _sources)
        {
            var used = Math.Min(ready, s.Count);
            for (var i = 0; i < used; i++) _sums[i] += s.Waiting[i];
            Array.Copy(s.Waiting, used, s.Waiting, 0, s.Count - used);
            s.Count -= used;
        }
        for (var i = 0; i < ready; i++) _mixed[i] = Limit(_sums[i]);
        output(_mixed.AsSpan(0, ready));
    }

    /// <summary>Several loud sounds together are rounded off near the top, which sounds far better than cutting them.</summary>
    public static short Limit(int value)
    {
        const int free = 26000, room = short.MaxValue - free;
        var size = Math.Abs(value);
        if (size <= free) return (short)value;
        size = free + (int)(room * Math.Tanh((size - free) / (double)room));
        return (short)(value < 0 ? -size : size);
    }
}
