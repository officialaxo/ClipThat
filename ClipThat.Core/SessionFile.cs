using System.Buffers.Binary;

namespace ClipThat.Core;

/// <summary>
/// A long recording written straight to disk. The media goes in one file, and a list of what is in it goes in a second.
/// Finishing turns the pair into a normal MP4, which works the same after a crash because nothing needed is kept only in memory.
/// </summary>
public sealed class SessionFile : IDisposable
{
    private const string Extension = ".recording", IndexExtension = ".index";
    private const byte Mark = 255; // in place of a track number
    private const int RecordSize = 14, Magic = 0x32535443, OldMagic = 0x31535443;

    private readonly string _path;
    private readonly FileStream _media, _index;
    private byte[] _buffer = new byte[256 * 1024];

    public SessionFile(string finalPath, int width, int height, byte[] sps, byte[] pps, IReadOnlyList<string> sounds)
    {
        _path = finalPath + Extension;
        Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
        _media = new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 20);
        _index = new FileStream(_path + IndexExtension, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        _media.Write(Mp4.Header());
        _media.Write(MediaHeader(0));

        using var w = new BinaryWriter(_index, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(Magic); w.Write(width); w.Write(height);
        w.Write(sps.Length); w.Write(sps); w.Write(pps.Length); w.Write(pps);
        w.Write(sounds.Count);
        foreach (var name in sounds) w.Write(name);
    }

    /// <summary>Copies packets from a buffer. Returns false if any were already overwritten.</summary>
    public bool Add(PacketRing ring, IReadOnlyList<Packet> packets, int track)
    {
        Span<byte> record = stackalloc byte[RecordSize];
        foreach (var packet in packets)
        {
            if (_buffer.Length < packet.Length) _buffer = new byte[packet.Length * 2];
            if (!ring.TryRead(packet, _buffer)) return false;
            _media.Write(_buffer, 0, packet.Length);
            record[0] = (byte)track;
            record[1] = packet.Key ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteInt32LittleEndian(record[2..], packet.Length);
            BinaryPrimitives.WriteInt64LittleEndian(record[6..], packet.Time);
            _index.Write(record);
        }
        return true;
    }

    /// <summary>Remembers a moment the user marked.</summary>
    public void AddMark(long time)
    {
        Span<byte> record = stackalloc byte[RecordSize];
        record.Clear();
        record[0] = Mark;
        BinaryPrimitives.WriteInt64LittleEndian(record[6..], time);
        _index.Write(record);
    }

    /// <summary>Media goes first, so the list never describes something that isn't there.</summary>
    public void Flush(bool toDisk)
    {
        _media.Flush(toDisk);
        _index.Flush(toDisk);
    }

    public void Dispose() { _media.Dispose(); _index.Dispose(); }

    public string Finish() { Dispose(); return Finish(_path); }

    public void Discard()
    {
        Dispose();
        File.Delete(_path + IndexExtension);
        File.Delete(_path);
    }

    public static List<string> FindUnfinished(string clipFolder)
    {
        try { return Directory.EnumerateDirectories(clipFolder).SelectMany(game => Directory.EnumerateFiles(game, "*" + Extension)).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static string Finish(string path)
    {
        List<Mp4.TrackLayout> tracks = [new() { Video = true, Packets = [] }];
        List<long> marks = [];
        Mp4.Picture picture;
        var dataStart = Mp4.Header().Length;
        long end = dataStart + 16;

        using (var media = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using (var index = new BinaryReader(new FileStream(path + IndexExtension, FileMode.Open, FileAccess.Read, FileShare.None, 1 << 16)))
            {
                var magic = index.ReadInt32();
                if (magic is not (Magic or OldMagic)) throw new InvalidDataException("The session index is damaged");
                int width = index.ReadInt32(), height = index.ReadInt32();
                picture = new Mp4.Picture(width, height, index.ReadBytes(index.ReadInt32()), index.ReadBytes(index.ReadInt32()));

                // The first version had only game sound and did not name it.
                for (var i = magic == Magic ? index.ReadInt32() : 1; i > 0; i--)
                    tracks.Add(new() { Video = false, Packets = [], Name = magic == Magic ? index.ReadString() : "Game" });

                var previous = -1;
                while (index.ReadBytes(RecordSize) is { Length: RecordSize } record)
                {
                    if (record[0] == Mark) { marks.Add(BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(6))); continue; }
                    var length = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(2));
                    if (record[0] >= tracks.Count || length <= 0 || end + length > media.Length) break; // cut off mid-write
                    var track = tracks[record[0]];
                    if (record[0] != previous) { track.Chunks.Add((track.Packets.Count, 0)); track.Offsets.Add(end); }
                    track.Packets.Add(new Packet(end, length, BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(6)), record[1] == 1));
                    track.Chunks[^1] = (track.Chunks[^1].First, track.Chunks[^1].Count + 1);
                    previous = record[0];
                    end += length;
                }
            }
            if (tracks[0].Packets.Count == 0) throw new InvalidDataException("The session has no video");
            tracks.RemoveAll(t => t.Packets.Count == 0);

            media.SetLength(end);
            media.Position = end;
            media.Write(Mp4.Index(tracks, picture, marks));
            media.Position = dataStart;
            media.Write(MediaHeader(end - dataStart));
            media.Flush(true);
        }
        var final = path[..^Extension.Length];
        File.Move(path, final);
        File.Delete(path + IndexExtension);
        return final;
    }

    private static byte[] MediaHeader(long size)
    {
        var box = new byte[16];
        box[3] = 1; // the real size follows
        "mdat"u8.CopyTo(box.AsSpan(4));
        BinaryPrimitives.WriteInt64BigEndian(box.AsSpan(8), size);
        return box;
    }
}
