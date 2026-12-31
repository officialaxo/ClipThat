using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ClipThat.Core;
using ClipThat.Engine.Recording;

// Decodes a clip of FakeGame and reports what is really in it.
// Usage: ClipCheck clip.mp4 [picture folder]
unsafe
{
    var path = args[0];
    Media.Start();
    if (args.Contains("tracks")) { Tracks.Report(path); return; }
    nint attributes = 0, opened = 0;
    Media.MFCreateAttributes(&attributes, 1);
    Media.Set(attributes, new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d"), 1);
    fixed (char* url = path) Com.Check(Native.MFCreateSourceReaderFromURL(url, attributes, &opened), "open clip");
    var reader = opened;

    const uint VideoStream = 0xFFFFFFFC, AudioStream = 0xFFFFFFFD;
    void Want(uint stream, nint type) => Com.Check(((delegate* unmanaged<nint, uint, void*, nint, int>)Com.Method(reader, 7))(reader, stream, null, type), "decode format");
    Want(VideoStream, Media.NewType((Media.MajorType, Media.Video), (Media.SubType, new Guid(22, 0, 0x10, 0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71))));
    Want(AudioStream, Media.NewType((Media.MajorType, Media.Audio), (Media.SubType, Media.Pcm), (Media.SampleBits, 16u)));

    nint current = 0;
    ((delegate* unmanaged<nint, uint, nint*, int>)Com.Method(reader, 6))(reader, VideoStream, &current);
    ulong size;
    var key = Media.FrameSize;
    ((delegate* unmanaged<nint, Guid*, ulong*, int>)Com.Method(current, 8))(current, &key, &size);
    int width = (int)(size >> 32), height = (int)size;

    bool Next(uint stream, out nint sample, out long time)
    {
        while (true)
        {
            uint flags; long at; nint got = 0;
            Com.Check(((delegate* unmanaged<nint, uint, uint, uint*, uint*, long*, nint*, int>)Com.Method(reader, 9))(reader, stream, 0, null, &flags, &at, &got), "decode");
            (sample, time) = (got, at);
            if (got != 0) return true;
            if ((flags & 2) != 0) return false;
        }
    }

    var frames = new List<(double Time, double Light, double Detail, double Private)>();
    var pictures = args.Length > 1 ? args[1] : null;
    var wanted = 0;
    string patch = "";
    while (Next(VideoStream, out var sample, out var time))
    {
        Media.Read(sample, data =>
        {
            var pixels = MemoryMarshal.Cast<byte, uint>(data);
            double light = 0, detail = 0; int magenta = 0, count = 0;
            for (var y = 4; y < height; y += 24)
                for (var x = 4; x < width - 8; x += 12)
                {
                    uint p = pixels[y * width + x], q = pixels[y * width + x + 2];
                    int r = (int)(p >> 16 & 255), g = (int)(p >> 8 & 255), b = (int)(p & 255);
                    light += g; count++;
                    detail += Math.Abs(g - (int)(q >> 8 & 255));
                    if (r > 180 && b > 180 && g < 90) magenta++;
                }
            frames.Add((time / 1e7, light / count, detail / count, 100.0 * magenta / count));
            if (frames.Count == 40)
            {
                patch = string.Join("  ", new[] { ("red", 0.05), ("green", 0.15), ("blue", 0.25), ("grey", 0.35) }.Select(c => c.Item1));
                foreach (var fx in new[] { 0.05, 0.15, 0.25, 0.35 }) { var p = pixels[(int)(height * 0.9) * width + (int)(width * fx)]; patch += $" | {p >> 16 & 255},{p >> 8 & 255},{p & 255}"; }
            }
            if (pictures is not null && frames.Count is 101 or 102)
                fixed (byte* p = data) { using var whole = new Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, (nint)p); using var part = whole.Clone(new Rectangle(0, 80, 320, 120), PixelFormat.Format32bppRgb); using var big = new Bitmap(part, 960, 360); big.Save(Path.Combine(pictures, $"frame{frames.Count}.png")); }
            if (pictures is not null && time / 1e7 >= wanted)
            {
                fixed (byte* p = data)
                {
                    using var image = new Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, (nint)p);
                    using var small = new Bitmap(image, 640, 640 * height / width);
                    small.Save(Path.Combine(pictures, $"at{wanted:00}.png"));
                }
                wanted++;
            }
        });
        Com.Release(ref sample);
    }

    var sound = new List<short>();
    double soundStart = -1;
    while (Next(AudioStream, out var sample, out var time))
    {
        if (soundStart < 0) soundStart = time / 1e7;
        Media.Read(sample, data => { var s = MemoryMarshal.Cast<byte, short>(data); for (var i = 0; i < s.Length; i += 2) sound.Add(s[i]); });
        Com.Release(ref sample);
    }

    double Tone(int from, int length, double pitch)
    {
        double a = 0, b = 0;
        for (var i = 0; i < length && from + i < sound.Count; i++) { a += sound[from + i] * Math.Cos(2 * Math.PI * pitch * i / 48000); b += sound[from + i] * Math.Sin(2 * Math.PI * pitch * i / 48000); }
        return 2 * Math.Sqrt(a * a + b * b) / length;
    }

    var flashes = new List<double>();
    for (var i = 1; i < frames.Count; i++) if (frames[i].Light > 200 && frames[i - 1].Light <= 200) flashes.Add(frames[i].Time);
    var beeps = new List<double>();
    var quiet = true;
    for (var i = 0; i < sound.Count; i += 48)
    {
        var peak = 0; for (var j = i; j < Math.Min(i + 48, sound.Count); j++) peak = Math.Max(peak, Math.Abs((int)sound[j]));
        if (peak > 25 && quiet) { beeps.Add(soundStart + i / 48000.0); quiet = false; }
        if (peak < 25 && !quiet && i / 48000.0 + soundStart > beeps[^1] + 0.3) quiet = true;
    }
    var offsets = flashes.Select(f => beeps.Select(b => b - f).DefaultIfEmpty(9).MinBy(Math.Abs) * 1000).Where(o => Math.Abs(o) < 400).ToList();
    var gaps = frames.Zip(frames.Skip(1), (a, b) => (b.Time - a.Time) * 1000).ToList();
    var privateTone = Enumerable.Range(0, Math.Max(0, sound.Count / 4800)).Where(i => !beeps.Any(b => b - soundStart > i * 0.1 - 0.15 && b - soundStart < i * 0.1 + 0.1)).Select(i => Tone(i * 4800, 4800, 400)).DefaultIfEmpty(0).Max();
    var typical = frames.Select(f => f.Detail).Order().ElementAt(frames.Count * 3 / 4);
    var blurred = frames.Where(f => f.Detail < typical * 0.15 && f.Light < 200).ToList();

    Console.WriteLine($"file {new FileInfo(path).Length / 1048576.0:0.0} MB, header length {Mp4.ReadDuration(path)?.TotalSeconds:0.00}s, {width}x{height}");
    Console.WriteLine($"video {frames.Count} frames, {frames[0].Time:0.000}s to {frames[^1].Time:0.000}s, longest gap {gaps.Max():0.0} ms");
    Console.WriteLine($"sound {soundStart:0.000}s to {soundStart + sound.Count / 48000.0:0.000}s, loudest {sound.Max(s => Math.Abs((int)s))}");
    Console.WriteLine($"flashes {flashes.Count}, beeps {beeps.Count}, beep after flash ms: {string.Join(" ", offsets.Select(o => o.ToString("0")))}");
    Console.WriteLine("detail of frames 100-111: " + string.Join(" ", frames.Skip(100).Take(12).Select(f => f.Detail.ToString("0.0"))));
    Console.WriteLine($"colors {patch}");
    Console.WriteLine($"blurred {blurred.Count} frames{(blurred.Count > 0 ? $", {blurred[0].Time:0.00}s to {blurred[^1].Time:0.00}s" : "")}, sharp frames inside that: {(blurred.Count > 0 ? frames.Count(f => f.Time > blurred[0].Time && f.Time < blurred[^1].Time) - blurred.Count + 2 : 0)}");
    Console.WriteLine($"PRIVATE picture worst {frames.Max(f => f.Private):0.000}% of a frame, PRIVATE sound {privateTone:0.0}");
}

static unsafe class Tracks
{
    /// <summary>For each sound track, how loud the game beep (1000 Hz) and the stand-in voice (400 Hz) are in every quarter second.</summary>
    public static void Report(string path)
    {
        for (var track = 0u; ; track++)
        {
            nint attributes = 0, reader = 0;
            Media.MFCreateAttributes(&attributes, 1);
            fixed (char* url = path) Com.Check(Native.MFCreateSourceReaderFromURL(url, attributes, &reader), "open clip");
            int byDefault = 0; Guid major; nint type = 0; var majorKey = Media.MajorType;
            if (((delegate* unmanaged<nint, uint, int*, int>)Com.Method(reader, 3))(reader, track, &byDefault) < 0) return;
            ((delegate* unmanaged<nint, uint, uint, nint*, int>)Com.Method(reader, 5))(reader, track, 0, &type);
            ((delegate* unmanaged<nint, Guid*, Guid*, int>)Com.Method(type, 10))(type, &majorKey, &major);
            if (major != Media.Audio) continue;
            ((delegate* unmanaged<nint, uint, int, int>)Com.Method(reader, 4))(reader, 0xFFFFFFFE, 0);
            if (((delegate* unmanaged<nint, uint, int, int>)Com.Method(reader, 4))(reader, track, 1) < 0) return;
            var pcm = Media.NewType((Media.MajorType, Media.Audio), (Media.SubType, Media.Pcm), (Media.SampleBits, 16u));
            Com.Check(((delegate* unmanaged<nint, uint, void*, nint, int>)Com.Method(reader, 7))(reader, track, null, pcm), "decode format");
            var sound = new List<short>();
            while (true)
            {
                uint flags; long at; nint got = 0;
                Com.Check(((delegate* unmanaged<nint, uint, uint, uint*, uint*, long*, nint*, int>)Com.Method(reader, 9))(reader, track, 0, null, &flags, &at, &got), "decode");
                if (got != 0) { Media.Read(got, data => { var s = MemoryMarshal.Cast<byte, short>(data); for (var i = 0; i < s.Length; i += 2) sound.Add(s[i]); }); Com.Release(ref got); }
                if ((flags & 2) != 0) break;
            }
            string Levels(double pitch) => string.Join(" ", Enumerable.Range(0, sound.Count / 12000).Select(n =>
            {
                double a = 0, b = 0;
                for (var i = 0; i < 12000; i++) { a += sound[n * 12000 + i] * Math.Cos(2 * Math.PI * pitch * i / 48000); b += sound[n * 12000 + i] * Math.Sin(2 * Math.PI * pitch * i / 48000); }
                return (Math.Sqrt(a * a + b * b) / 6000).ToString("0").PadLeft(2);
            }));
            Console.WriteLine($"stream {track}{(byDefault != 0 ? " (played by default)" : "")}: {sound.Count / 48000.0:0.00}s, loudest {sound.Select(s => Math.Abs((int)s)).DefaultIfEmpty(0).Max()}\n   game  {Levels(1000)}\n   voice {Levels(400)}");
            // How much of each half second holds anything at all. Even a quiet room does, a muted microphone does not.
            Console.WriteLine($"   filled {string.Join(" ", Enumerable.Range(0, sound.Count / 24000).Select(n => Enumerable.Range(n * 24000, 24000).Count(i => sound[i] != 0) / 240))}");
            Com.Release(ref reader);
        }
    }
}

static unsafe partial class Native
{
    [LibraryImport("mfreadwrite")] public static partial int MFCreateSourceReaderFromURL(char* url, nint attributes, nint* reader);
}
