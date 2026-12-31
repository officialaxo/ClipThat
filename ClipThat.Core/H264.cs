using System.Buffers.Binary;

namespace ClipThat.Core;

/// <summary>Converts encoder output to the form MP4 files use, and picks out the stream headers.</summary>
public sealed class H264
{
    private byte[] _buffer = new byte[256 * 1024];

    public byte[]? Sps { get; private set; }
    public byte[]? Pps { get; private set; }

    /// <summary>Replaces start codes with lengths. The result is valid until the next call.</summary>
    public ReadOnlySpan<byte> Convert(ReadOnlySpan<byte> data, out bool key)
    {
        key = false;
        if (_buffer.Length < data.Length * 2 + 16) _buffer = new byte[data.Length * 2 + 16];
        var length = 0;
        var start = NextStart(data, 0, out var at);
        while (start >= 0)
        {
            var next = NextStart(data, start, out at);
            var unit = data[start..(next < 0 ? data.Length : at)];
            while (unit.Length > 0 && unit[^1] == 0) unit = unit[..^1];
            start = next;
            if (unit.Length == 0) continue;
            switch (unit[0] & 0x1F)
            {
                case 7: if (!unit.SequenceEqual(Sps)) Sps = unit.ToArray(); continue;
                case 8: if (!unit.SequenceEqual(Pps)) Pps = unit.ToArray(); continue;
                case 9: continue; // delimiter, not used in MP4
                case 5: key = true; break;
            }
            BinaryPrimitives.WriteInt32BigEndian(_buffer.AsSpan(length), unit.Length);
            unit.CopyTo(_buffer.AsSpan(length + 4));
            length += 4 + unit.Length;
        }
        return _buffer.AsSpan(0, length);
    }

    private static int NextStart(ReadOnlySpan<byte> data, int from, out int at)
    {
        at = data[from..].IndexOf([(byte)0, (byte)0, (byte)1]);
        if (at < 0) return -1;
        at += from;
        return at + 3;
    }
}
