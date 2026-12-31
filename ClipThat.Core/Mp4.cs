using System.Buffers.Binary;
using System.Text;

namespace ClipThat.Core;

public sealed record VideoTrack(PacketRing Ring, List<Packet> Packets, int Width, int Height, byte[] Sps, byte[] Pps);
public sealed record AudioTrack(PacketRing Ring, List<Packet> Packets, string Name);

/// <summary>Writes MP4 files from already compressed media. The index goes first, so clips play while still uploading.</summary>
public static class Mp4
{
    private const int MovieScale = 1000, VideoScale = 90000, AudioRate = 48000, AacFrame = 1024;
    private const long Second = 10_000_000;

    internal sealed record Picture(int Width, int Height, byte[] Sps, byte[] Pps);

    internal sealed class TrackLayout
    {
        public PacketRing? Ring;
        public string Name = "";
        public required List<Packet> Packets;
        public required bool Video;
        public List<(int First, int Count)> Chunks = [];
        public List<long> Offsets = [];
    }

    public static void Write(Stream output, VideoTrack video, IReadOnlyList<AudioTrack> audio)
    {
        var start = video.Packets[0].Time;
        List<TrackLayout> tracks = [new() { Ring = video.Ring, Packets = video.Packets, Video = true }];
        foreach (var track in audio)
            if (track.Packets.Count > 0) tracks.Add(new() { Ring = track.Ring, Packets = track.Packets, Video = false, Name = track.Name });
        var picture = new Picture(video.Width, video.Height, video.Sps, video.Pps);

        // Half a second of each track in turn, so players never have to seek back and forth.
        var order = new List<(TrackLayout Track, int Chunk)>();
        var next = new int[tracks.Count];
        for (var until = start + Second / 2; ; until += Second / 2)
        {
            for (var t = 0; t < tracks.Count; t++)
            {
                var first = next[t];
                while (next[t] < tracks[t].Packets.Count && tracks[t].Packets[next[t]].Time < until) next[t]++;
                if (next[t] == first) continue;
                order.Add((tracks[t], tracks[t].Chunks.Count));
                tracks[t].Chunks.Add((first, next[t] - first));
            }
            if (tracks.Select((t, i) => next[i] == t.Packets.Count).All(done => done)) break;
        }

        // The index size does not depend on the offsets inside it, so build it once to measure and once for real.
        var header = Header();
        Place(0);
        var dataStart = header.Length + Index(tracks, picture).Length + 16L;
        Place(dataStart);
        var index = Index(tracks, picture);

        output.Write(header);
        output.Write(index);
        var total = tracks.Sum(t => t.Packets.Sum(p => (long)p.Length));
        Span<byte> box = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(box, 1);
        "mdat"u8.CopyTo(box[4..]);
        BinaryPrimitives.WriteInt64BigEndian(box[8..], total + 16);
        output.Write(box);

        var buffer = new byte[tracks.Max(t => t.Packets.Max(p => p.Length))];
        foreach (var (track, chunk) in order)
        {
            var (first, count) = track.Chunks[chunk];
            for (var i = first; i < first + count; i++)
            {
                var packet = track.Packets[i];
                if (!track.Ring!.TryRead(packet, buffer)) throw new IOException("The recording was overwritten before it could be saved.");
                output.Write(buffer, 0, packet.Length);
            }
        }

        void Place(long offset)
        {
            foreach (var track in tracks) track.Offsets.Clear();
            foreach (var (track, chunk) in order)
            {
                track.Offsets.Add(offset);
                var (first, count) = track.Chunks[chunk];
                for (var i = first; i < first + count; i++) offset += track.Packets[i].Length;
            }
        }

    }

    /// <summary>Describes where every frame and sound packet is. The first track must be the video.</summary>
    internal static byte[] Index(List<TrackLayout> tracks, Picture video, IReadOnlyList<long>? marks = null)
    {
        // Browsers play the first sound track, but Windows plays the last one and ignores which is marked as default.
        // Listing the full mix at both ends makes every player use it. Both entries share the same data.
        if (tracks.Count > 2) tracks = [.. tracks, tracks[1]];
        var frames = tracks[0].Packets;
        var start = frames[0].Time;
        var end = frames[^1].Time + (frames.Count > 1 ? (frames[^1].Time - start) / (frames.Count - 1) : Second / 60);
        return Build();

        byte[] Build()
        {
            var w = new BoxWriter();
            var duration = (end - start) * MovieScale / Second;
            w.Box("moov", () =>
            {
                w.Box("mvhd", () =>
                {
                    w.U32(0); w.U32(0); w.U32(0); w.U32(MovieScale); w.U32((uint)duration);
                    w.U32(0x00010000); w.U16(0x0100); w.Zero(10); w.Matrix(); w.Zero(24); w.U32((uint)tracks.Count + 1);
                });
                for (var i = 0; i < tracks.Count; i++) Track(w, tracks[i], i + 1, tracks[i].Name, duration);
                // Kept as chapters, so other players can show them too.
                var kept = (marks ?? []).Select(m => m - start).Where(m => m >= 0 && m <= end - start).Order().Take(255).ToList();
                if (kept.Count > 0) w.Box("udta", () => w.Box("chpl", () =>
                {
                    w.U32(0x01000000); w.U32(0); w.U8(kept.Count);
                    for (var i = 0; i < kept.Count; i++)
                    {
                        var name = Encoding.UTF8.GetBytes($"Bookmark {i + 1}");
                        w.U64((ulong)kept[i]); w.U8(name.Length); w.Bytes(name);
                    }
                }));
            });
            return w.ToArray();
        }

        void Track(BoxWriter w, TrackLayout track, int id, string name, long movieDuration)
        {
            var scale = track.Video ? VideoScale : AudioRate;
            var durations = new List<uint>(track.Packets.Count);
            if (track.Video)
            {
                // Rounded from the start each time, so error never builds up over a long clip.
                long At(int i) => ((i < track.Packets.Count ? track.Packets[i].Time : end) - start) * VideoScale / Second;
                for (var i = 0; i < track.Packets.Count; i++) durations.Add((uint)Math.Max(1, At(i + 1) - At(i)));
            }
            else for (var i = 0; i < track.Packets.Count; i++) durations.Add(AacFrame);
            var mediaDuration = durations.Sum(d => (long)d);

            w.Box("trak", () =>
            {
                w.Box("tkhd", () =>
                {
                    // Only the first audio track is on by default. The rest are for editing.
                    w.U32(id <= 2 ? 3u : 2u); w.U32(0); w.U32(0); w.U32((uint)id); w.U32(0); w.U32((uint)movieDuration);
                    w.Zero(8); w.U16(0); w.U16(track.Video ? 0 : 1); w.U16(track.Video ? 0 : 0x0100); w.U16(0); w.Matrix();
                    w.U32(track.Video ? (uint)video.Width << 16 : 0); w.U32(track.Video ? (uint)video.Height << 16 : 0);
                });
                if (!track.Video) w.Box("edts", () => w.Box("elst", () =>
                {
                    // Lines the sound up with the first video frame.
                    var lead = track.Packets[0].Time - start;
                    w.U32(0);
                    w.U32(lead > 0 ? 2u : 1u);
                    if (lead > 0) { w.U32((uint)(lead * MovieScale / Second)); w.U32(0xFFFFFFFF); w.U32(0x00010000); }
                    w.U32((uint)(movieDuration - Math.Max(0, lead) * MovieScale / Second));
                    w.U32((uint)(Math.Max(0, -lead) * AudioRate / Second)); w.U32(0x00010000);
                }));
                w.Box("mdia", () =>
                {
                    w.Box("mdhd", () => { w.U32(0x01000000); w.U64(0); w.U64(0); w.U32((uint)scale); w.U64((ulong)mediaDuration); w.U16(0x55C4); w.U16(0); });
                    w.Box("hdlr", () => { w.U32(0); w.U32(0); w.Text(track.Video ? "vide" : "soun"); w.Zero(12); w.Text(track.Video ? "Video" : name); w.U8(0); });
                    w.Box("minf", () =>
                    {
                        if (track.Video) w.Box("vmhd", () => { w.U32(1); w.Zero(8); });
                        else w.Box("smhd", () => w.Zero(8));
                        w.Box("dinf", () => w.Box("dref", () => { w.U32(0); w.U32(1); w.Box("url ", () => w.U32(1)); }));
                        w.Box("stbl", () => Samples(w, track, durations));
                    });
                });
            });
        }

        void Samples(BoxWriter w, TrackLayout track, List<uint> durations)
        {
            w.Box("stsd", () =>
            {
                w.U32(0); w.U32(1);
                if (track.Video) VideoFormat(w); else AudioFormat(w);
            });
            w.Box("stts", () => w.Runs(durations));
            if (track.Video) w.Box("stss", () =>
            {
                var keys = track.Packets.Select((p, i) => (p.Key, i)).Where(p => p.Key).Select(p => (uint)p.i + 1).ToList();
                w.U32(0); w.U32((uint)keys.Count);
                foreach (var key in keys) w.U32(key);
            });
            w.Box("stsc", () =>
            {
                w.U32(0);
                var runs = track.Chunks.Select((c, i) => (c.Count, i)).Where((c, i) => i == 0 || track.Chunks[i - 1].Count != c.Count).ToList();
                w.U32((uint)runs.Count);
                foreach (var (count, i) in runs) { w.U32((uint)i + 1); w.U32((uint)count); w.U32(1); }
            });
            w.Box("stsz", () => { w.U32(0); w.U32(0); w.U32((uint)track.Packets.Count); foreach (var p in track.Packets) w.U32((uint)p.Length); });
            w.Box("co64", () => { w.U32(0); w.U32((uint)track.Offsets.Count); foreach (var offset in track.Offsets) w.U64((ulong)offset); });
        }

        void VideoFormat(BoxWriter w) => w.Box("avc1", () =>
        {
            w.Zero(6); w.U16(1); w.Zero(16); w.U16(video.Width); w.U16(video.Height); w.U32(0x00480000); w.U32(0x00480000);
            w.U32(0); w.U16(1); w.Zero(32); w.U16(0x18); w.U16(0xFFFF);
            w.Box("avcC", () =>
            {
                w.U8(1); w.Bytes(video.Sps.AsSpan(1, 3)); w.U8(0xFF);
                w.U8(0xE1); w.U16(video.Sps.Length); w.Bytes(video.Sps);
                w.U8(1); w.U16(video.Pps.Length); w.Bytes(video.Pps);
                if (video.Sps[1] >= 100) { w.U8(0xFD); w.U8(0xF8); w.U8(0xF8); w.U8(0); }
            });
            w.Box("colr", () => { w.Text("nclx"); w.U16(1); w.U16(1); w.U16(1); w.U8(0); });
        });
    }

    private static void AudioFormat(BoxWriter w) => w.Box("mp4a", () =>
    {
        w.Zero(6); w.U16(1); w.Zero(8); w.U16(2); w.U16(16); w.U32(0); w.U32((uint)AudioRate << 16);
        w.Box("esds", () =>
        {
            w.U32(0);
            w.U8(3); w.U8(25); w.U16(0); w.U8(0);
            w.U8(4); w.U8(17); w.U8(0x40); w.U8(0x15); w.Zero(3); w.U32(192000); w.U32(192000);
            w.U8(5); w.U8(2); w.U8(0x11); w.U8(0x90); // AAC-LC, 48 kHz, stereo
            w.U8(6); w.U8(1); w.U8(2);
        });
    });

    internal static byte[] Header()
    {
        var w = new BoxWriter();
        w.Box("ftyp", () => { w.Text("isom"); w.U32(0x200); w.Text("isom"); w.Text("iso2"); w.Text("avc1"); w.Text("mp41"); });
        return w.ToArray();
    }

    /// <summary>Reads a clip's length without decoding it. Returns null when the file is not a readable MP4.</summary>
    public static TimeSpan? ReadDuration(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            Span<byte> head = stackalloc byte[16];
            for (long at = 0; at + 8 <= file.Length;)
            {
                file.Position = at;
                file.ReadExactly(head[..8]);
                long size = BinaryPrimitives.ReadUInt32BigEndian(head);
                if (head[4..8].SequenceEqual("moov"u8)) { at += 8; continue; }
                if (head[4..8].SequenceEqual("mvhd"u8))
                {
                    Span<byte> body = stackalloc byte[32];
                    file.ReadExactly(body);
                    var wide = body[0] == 1;
                    var scale = BinaryPrimitives.ReadUInt32BigEndian(body[(wide ? 20 : 12)..]);
                    double length = wide ? BinaryPrimitives.ReadUInt64BigEndian(body[24..]) : BinaryPrimitives.ReadUInt32BigEndian(body[16..]);
                    return scale == 0 ? null : TimeSpan.FromSeconds(length / scale);
                }
                if (size == 1) { file.ReadExactly(head[8..]); size = BinaryPrimitives.ReadInt64BigEndian(head[8..]); }
                if (size < 8) return null;
                at += size;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <param name="Trim">How many samples at its start are not meant to be heard.</param>
    /// <param name="Sizes">The sizes of its first packets, which tell tracks apart.</param>
    public sealed record SoundInfo(string Name, int Trim, int[] Sizes);

    /// <summary>A clip's sound tracks in file order, and how many pictures it has.</summary>
    public static (List<SoundInfo> Sounds, int Pictures) ReadTracks(string path)
    {
        var sounds = new List<SoundInfo>();
        var pictures = 0;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            Span<byte> head = stackalloc byte[16];
            for (long at = 0; at + 8 <= file.Length;)
            {
                file.Position = at;
                file.ReadExactly(head[..8]);
                long size = BinaryPrimitives.ReadUInt32BigEndian(head), skip = 8;
                if (size == 1) { file.ReadExactly(head[8..]); size = BinaryPrimitives.ReadInt64BigEndian(head[8..]); skip = 16; }
                if (size < skip) break;
                if (head[4..8].SequenceEqual("moov"u8) && size < 1 << 30)
                {
                    var index = new byte[size - skip];
                    file.ReadExactly(index);
                    var (kind, name, count, trim) = ("", "", 0, 0);
                    int[] sizes = [];
                    void Walk(int from, int to)
                    {
                        while (from + 8 <= to)
                        {
                            var length = BinaryPrimitives.ReadInt32BigEndian(index.AsSpan(from));
                            if (length < 8 || from + length > to) return;
                            var type = Encoding.ASCII.GetString(index, from + 4, 4);
                            if (type is "trak" or "edts" or "mdia" or "minf" or "stbl") Walk(from + 8, from + length);
                            if (type == "hdlr" && kind == "" && length >= 32)
                            {
                                kind = Encoding.ASCII.GetString(index, from + 16, 4);
                                name = Encoding.UTF8.GetString(index, from + 32, length - 32).TrimEnd('\0');
                            }
                            if (type == "elst" && length >= 28 && index[from + 8] == 0) trim = Math.Max(0, BinaryPrimitives.ReadInt32BigEndian(index.AsSpan(from + length - 8)));
                            if (type == "stsz" && length >= 20)
                            {
                                count = BinaryPrimitives.ReadInt32BigEndian(index.AsSpan(from + 16));
                                var at = from + 20;
                                sizes = Enumerable.Range(0, Math.Min(200, (length - 20) / 4)).Select(i => BinaryPrimitives.ReadInt32BigEndian(index.AsSpan(at + i * 4))).ToArray();
                            }
                            if (type == "trak")
                            {
                                if (kind == "soun") sounds.Add(new SoundInfo(name, trim, sizes));
                                if (kind == "vide") pictures = count;
                                (kind, name, count, trim, sizes) = ("", "", 0, 0, []);
                            }
                            from += length;
                        }
                    }
                    Walk(0, index.Length);
                    break;
                }
                at += size;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (sounds, pictures);
    }

    /// <summary>The moments marked in a full session, counted from its start.</summary>
    public static List<long> ReadMarks(string path)
    {
        List<long> marks = [];
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            if (LinkCopy.ReadBox(file, "moov") is not { } index || LinkCopy.Find(index, 0, index.Length, "udta", "chpl") is not { } at) return marks;
            var end = at + BinaryPrimitives.ReadInt32BigEndian(index.AsSpan(at));
            var next = at + (index[at + 8] == 0 ? 13 : 17);
            for (var left = next <= end ? index[next - 1] : 0; left > 0 && next + 9 <= end; left--)
            {
                marks.Add(BinaryPrimitives.ReadInt64BigEndian(index.AsSpan(next)));
                next += 9 + index[next + 8];
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return marks;
    }

    private sealed class BoxWriter
    {
        private readonly MemoryStream _out = new();

        public void Box(string type, Action content)
        {
            var at = _out.Position;
            U32(0); Text(type);
            content();
            var end = _out.Position;
            _out.Position = at;
            U32((uint)(end - at));
            _out.Position = end;
        }

        public void U8(int value) => _out.WriteByte((byte)value);
        public void U16(int value) { U8(value >> 8); U8(value); }
        public void U32(uint value) { U16((int)(value >> 16)); U16((int)(value & 0xFFFF)); }
        public void U64(ulong value) { U32((uint)(value >> 32)); U32((uint)value); }
        public void Zero(int count) { while (count-- > 0) U8(0); }
        public void Bytes(ReadOnlySpan<byte> data) => _out.Write(data);
        public void Text(string text) => _out.Write(Encoding.UTF8.GetBytes(text));
        public void Matrix() { U32(0x00010000); Zero(12); U32(0x00010000); Zero(12); U32(0x40000000); }

        public void Runs(List<uint> values)
        {
            var runs = new List<(uint Count, uint Value)>();
            foreach (var value in values)
                if (runs.Count > 0 && runs[^1].Value == value) runs[^1] = (runs[^1].Count + 1, value);
                else runs.Add((1, value));
            U32(0); U32((uint)runs.Count);
            foreach (var (count, value) in runs) { U32(count); U32(value); }
        }

        public byte[] ToArray() => _out.ToArray();
    }
}
