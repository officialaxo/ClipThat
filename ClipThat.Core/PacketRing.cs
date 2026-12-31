using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClipThat.Core;

/// <param name="Time">In 100 nanosecond units on the Windows performance clock.</param>
public readonly record struct Packet(long Position, int Length, long Time, bool Key);

/// <summary>
/// Holds the most recent compressed media in a fixed amount of memory or disk. Old data is overwritten, so recording allocates nothing.
/// One thread adds. Any thread may read, and a read reports whether the data was overwritten in the meantime.
/// </summary>
public sealed unsafe class PacketRing : IDisposable
{
    private readonly long _capacity;
    private readonly byte* _memory;
    private readonly SafeFileHandle? _file;
    private readonly Queue<Packet> _packets = new();
    private readonly Lock _gate = new();
    private long _head;
    private Packet? _last;

    public PacketRing(long capacity, string? file = null)
    {
        _capacity = capacity;
        if (file is null) _memory = (byte*)NativeMemory.Alloc((nuint)capacity);
        else _file = File.OpenHandle(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None, FileOptions.DeleteOnClose);
    }

    public Packet? Last { get { lock (_gate) return _last; } }

    public void Add(ReadOnlySpan<byte> data, long time, bool key)
    {
        if (data.Length > _capacity) return;
        Packet packet;
        lock (_gate)
        {
            packet = new Packet(_head, data.Length, time, key);
            _head += data.Length; // moved first, so a reader can tell its data is being replaced
            while (_packets.TryPeek(out var old) && old.Position < _head - _capacity) _packets.Dequeue();
        }
        var offset = packet.Position % _capacity;
        var first = (int)Math.Min(data.Length, _capacity - offset);
        WriteAt(offset, data[..first]);
        if (first < data.Length) WriteAt(0, data[first..]);
        lock (_gate) { _packets.Enqueue(packet); _last = packet; }
    }

    /// <summary>Everything between two times, starting from the last key packet at or before the first.</summary>
    public List<Packet> Between(long from, long to)
    {
        lock (_gate)
        {
            var found = new List<Packet>();
            foreach (var packet in _packets)
            {
                if (packet.Time > to) break;
                if (packet.Key && packet.Time <= from) found.Clear();
                if (found.Count > 0 || packet.Key) found.Add(packet);
            }
            return found;
        }
    }

    /// <summary>Everything added after a packet, or everything held when none is given.</summary>
    public List<Packet> After(Packet? last)
    {
        lock (_gate) return _packets.Where(p => last is not { } l || p.Position > l.Position).ToList();
    }

    public bool TryRead(Packet packet, Span<byte> target)
    {
        var offset = packet.Position % _capacity;
        var first = (int)Math.Min(packet.Length, _capacity - offset);
        ReadAt(offset, target[..first]);
        if (first < packet.Length) ReadAt(0, target[first..packet.Length]);
        lock (_gate) return packet.Position >= _head - _capacity;
    }

    private void WriteAt(long offset, ReadOnlySpan<byte> data)
    {
        if (_file is not null) RandomAccess.Write(_file, data, offset);
        else data.CopyTo(new Span<byte>(_memory + offset, data.Length));
    }

    private void ReadAt(long offset, Span<byte> target)
    {
        if (_file is null) { new ReadOnlySpan<byte>(_memory + offset, target.Length).CopyTo(target); return; }
        while (target.Length > 0)
        {
            var count = RandomAccess.Read(_file, target, offset);
            if (count == 0) throw new EndOfStreamException();
            target = target[count..];
            offset += count;
        }
    }

    public void Dispose()
    {
        if (_file is not null) _file.Dispose();
        else NativeMemory.Free(_memory);
    }
}
