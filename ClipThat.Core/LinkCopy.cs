using System.Buffers.Binary;
using System.Text;

namespace ClipThat.Core;

/// <summary>
/// Makes the copy of a clip that goes online. It has only the picture and the first sound track, which is everything mixed together,
/// so the separate voice and app tracks are never published. The index goes first, so it plays before it is fully loaded.
/// </summary>
public static class LinkCopy
{
    private sealed record Chunk(long From, long Length, int Entry, bool Wide);

    /// <summary>Returns the size of the copy, which is only made when it is within the limit. Returns 0 when the clip is stored in a way this can't copy.</summary>
    public static long Write(string source, string target, long limit)
    {
        using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        byte[]? kind = ReadBox(file, "ftyp"), index = ReadBox(file, "moov");
        if (kind is null || index is null) return 0;

        List<(int From, int Length)> kept = [];
        List<Chunk> chunks = [];
        bool video = false, sound = false;
        foreach (var (type, from, length) in Boxes(index, 8, index.Length))
        {
            if (type == "mvhd") kept.Add((from, length));
            if (type != "trak" || Find(index, from, length, "mdia", "hdlr") is not { } handler) continue;
            var media = Encoding.ASCII.GetString(index, handler + 16, 4);
            if (media == "vide" ? video : media != "soun" || sound) continue;
            if (Chunks(index, from, length) is not { Count: > 0 } found) return 0;
            if (media == "vide") video = true; else sound = true;
            kept.Add((from, length));
            chunks.AddRange(found);
        }
        if (!video) return 0;

        var indexSize = 8 + kept.Sum(k => k.Length);
        var data = chunks.Sum(c => c.Length);
        var total = kind.Length + indexSize + 16 + data;
        if (total > limit || chunks.Any(c => c.From < 0 || c.From + c.Length > file.Length)) return total > limit ? total : 0;

        chunks.Sort((a, b) => a.From.CompareTo(b.From));
        long to = kind.Length + indexSize + 16;
        foreach (var chunk in chunks)
        {
            if (chunk.Wide) BinaryPrimitives.WriteInt64BigEndian(index.AsSpan(chunk.Entry), to);
            else BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(chunk.Entry), checked((uint)to));
            to += chunk.Length;
        }

        using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        output.Write(kind);
        var box8 = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(box8, indexSize);
        "moov"u8.CopyTo(box8.AsSpan(4));
        output.Write(box8);
        foreach (var (from, length) in kept) output.Write(index, from, length);
        var box16 = new byte[16];
        box16[3] = 1; // the real size follows
        "mdat"u8.CopyTo(box16.AsSpan(4));
        BinaryPrimitives.WriteInt64BigEndian(box16.AsSpan(8), data + 16);
        output.Write(box16);
        var buffer = new byte[1 << 20];
        foreach (var chunk in chunks)
        {
            file.Position = chunk.From;
            for (var left = chunk.Length; left > 0;)
            {
                var part = (int)Math.Min(left, buffer.Length);
                file.ReadExactly(buffer, 0, part);
                output.Write(buffer, 0, part);
                left -= part;
            }
        }
        return total;
    }

    /// <summary>Reads one of the parts a file is made of, with its header.</summary>
    internal static byte[]? ReadBox(FileStream file, string wanted)
    {
        var head = new byte[16];
        for (long at = 0; at + 8 <= file.Length;)
        {
            file.Position = at;
            file.ReadExactly(head, 0, 8);
            var (size, start) = ((long)BinaryPrimitives.ReadUInt32BigEndian(head), 8);
            if (size == 1) { file.ReadExactly(head, 8, 8); (size, start) = (BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8)), 16); }
            if (size == 0) size = file.Length - at;
            if (size < start || at + size > file.Length) return null;
            if (Encoding.ASCII.GetString(head, 4, 4) == wanted)
            {
                if (start != 8 || size >= 1 << 30) return null;
                var box = new byte[size];
                file.Position = at;
                file.ReadExactly(box);
                return box;
            }
            at += size;
        }
        return null;
    }

    private static List<Chunk>? Chunks(byte[] index, int from, int length)
    {
        int? Table(string name) => Find(index, from, length, "mdia", "minf", "stbl", name);
        int Number(int at) => BinaryPrimitives.ReadInt32BigEndian(index.AsSpan(at));
        var wide = Table("co64") is not null;
        if (Table("stsz") is not { } sizes || Table("stsc") is not { } groups || (Table("co64") ?? Table("stco")) is not { } places) return null;
        int same = Number(sizes + 12), samples = Number(sizes + 16), runs = Number(groups + 12), count = Number(places + 12);
        List<Chunk> chunks = [];
        for (int c = 0, run = 0, sample = 0; c < count; c++)
        {
            while (run + 1 < runs && Number(groups + 16 + (run + 1) * 12) <= c + 1) run++;
            long size = 0;
            for (var i = runs == 0 ? 0 : Number(groups + 16 + run * 12 + 4); i > 0 && sample < samples; i--, sample++) size += same > 0 ? same : Number(sizes + 20 + sample * 4);
            var entry = places + 16 + c * (wide ? 8 : 4);
            chunks.Add(new Chunk(wide ? BinaryPrimitives.ReadInt64BigEndian(index.AsSpan(entry)) : (uint)Number(entry), size, entry, wide));
        }
        return chunks;
    }

    internal static int? Find(byte[] index, int from, int length, params ReadOnlySpan<string> path)
    {
        foreach (var box in Boxes(index, from + 8, from + length))
            if (box.Type == path[0]) return path.Length == 1 ? box.From : Find(index, box.From, box.Length, path[1..]);
        return null;
    }

    private static List<(string Type, int From, int Length)> Boxes(byte[] index, int from, int to)
    {
        List<(string, int, int)> found = [];
        while (from + 8 <= to)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(index.AsSpan(from));
            if (length < 8 || from + length > to) break;
            found.Add((Encoding.ASCII.GetString(index, from + 4, 4), from, length));
            from += length;
        }
        return found;
    }
}

/// <summary>How a clip that is too big to share is made smaller.</summary>
public sealed record LinkSize(int Width, int Height, int Fps, int Bitrate)
{
    public const long Limit = 500_000_000; // Discord plays videos of up to 524 MB from a link
    public const long Discord = 20_000_000; // and takes files of up to 20 MB from someone without Nitro
    private const int Sound = 200_000;

    // A file for a chat may look a little worse than a link, so more clips fit.
    private static int Lowest(long limit) => limit >= Limit ? 1_200_000 : 500_000;
    public static TimeSpan Longest(long limit) => TimeSpan.FromSeconds(Room(limit) / (Lowest(limit) + Sound));
    private static double Room(long limit) => limit * 8 * 0.93; // the encoder doesn't hit its target exactly

    /// <summary>Picks the sharpest picture the bits are enough for. Returns null when the clip is too long to look like anything.</summary>
    public static LinkSize? For(int width, int height, int fps, TimeSpan length, long limit = Limit)
    {
        var bits = Room(limit) / Math.Max(1, length.TotalSeconds) - Sound;
        if (bits < Lowest(limit)) return null;
        double pixels = bits >= 7_000_000 ? 1920 * 1080 : bits >= 3_500_000 ? 1280 * 720 : bits >= 1_200_000 ? 960 * 540 : 640 * 360;
        var scale = Math.Min(1, Math.Sqrt(pixels / (width * (double)height)));
        return new LinkSize((int)(width * scale) / 2 * 2, (int)(height * scale) / 2 * 2, bits >= 3_500_000 ? fps : Math.Min(fps, 30), (int)Math.Min(bits, 40_000_000));
    }
}
