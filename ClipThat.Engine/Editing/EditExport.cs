using ClipThat.Core;
using ClipThat.Engine.Recording;

namespace ClipThat.Engine.Editing;

/// <summary>Text or an image, already drawn. Colors are multiplied by their opacity.</summary>
internal sealed record EditArt(EditItem Item, Area Place, int Width, int Height, byte[] Pixels);

/// <summary>Writes an edited clip to a new file.</summary>
internal static class EditExport
{
    private const int BytesPerSecond = 24000;
    private const int SoundStart = 512; // half a packet, the one amount that Windows and other players both line up correctly

    /// <param name="art">In drawing order, the last on top.</param>
    /// <param name="target">Set to make a smaller video than the original.</param>
    public static void Save(string path, ClipDetails clip, EditPlan plan, IReadOnlyList<EditArt> art, string output, long adapter, IProgress<double> progress, CancellationToken cancel, LinkSize? target = null)
    {
        MediaSource.PrepareThread();
        var timeline = new EditTimeline(plan);
        var (width, height) = target is null ? plan.Size(clip.Width, clip.Height) : (target.Width, target.Height);
        var fps = target?.Fps ?? clip.Fps;
        var frames = Math.Max(1, (int)(timeline.Length * fps / EditPlan.Second));

        // Close to the original's quality, since compressing twice loses a little.
        var limit = new RecordingSettings { Fps = fps }.Bitrate(width, height);
        var original = new FileInfo(path).Length * 8.0 / (clip.Length / (double)EditPlan.Second);
        var bitrate = target?.Bitrate ?? (int)Math.Clamp(original * 1.25 * Math.Max(1, width * (double)height / (clip.Width * (double)clip.Height)), 2_000_000, limit);
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(output))!).AvailableFreeSpace < (bitrate / 8.0 + BytesPerSecond * 3) * timeline.Length / EditPlan.Second + 200_000_000)
            throw new IOException("There isn't enough free space on this drive.");

        List<string> names = clip.HasMix ? [clip.MixName, .. clip.Sounds.Select(s => s.Name)] : [clip.Sounds.Count > 0 ? clip.Sounds[0].Name : "Game"];
        var rings = names.Select(_ => new PacketRing(BytesPerSecond * 30)).ToArray();
        var encoders = new List<AacEncoder>();
        var textures = new List<nint>();
        SessionFile? file = null;
        using var video = new PacketRing(Math.Max(48_000_000, bitrate / 8L * 4));
        try
        {
            using var graphics = Graphics.ForAdapter(adapter);
            using var composer = new Composer(graphics, path, clip);
            using var canvas = new Canvas(graphics, width, height);
            using var toVideo = new Scaler(graphics, width, height, width, height, toVideo: true);
            using var encoder = new VideoEncoder(graphics, video, width, height, fps, bitrate);
            using var sound = new EditSound(path, clip);
            foreach (var ring in rings) encoders.Add(new AacEncoder(ring, SoundStart * EditPlan.Second / EditSound.Rate, BytesPerSecond));
            foreach (var drawn in art)
            {
                var texture = graphics.Texture(drawn.Width, drawn.Height, Graphics.Bgra);
                textures.Add(texture);
                graphics.Upload(texture, drawn.Pixels, drawn.Width * 4);
            }

            var tracks = Enumerable.Range(0, sound.Tracks).Select(_ => new float[EditSound.Block * 2]).ToArray();
            var samples = new short[EditSound.Block * 2];
            var last = new Packet?[1 + rings.Length];
            long written = SoundStart;

            for (var n = 0; n < frames; n++)
            {
                cancel.ThrowIfCancellationRequested();
                var time = n * EditPlan.Second / fps;
                composer.Draw(canvas, plan, timeline, time, prepareNext: false);
                for (var i = 0; i < art.Count; i++) if (Composer.Showing(timeline, art[i].Item, time)) canvas.Art(textures[i], art[i].Place);
                toVideo.Run(canvas.Texture, encoder.NextFrameWaiting());
                encoder.Submit(time);
                AddSound(time + EditPlan.Second / fps);
                if (n % 20 != 19) continue;
                Write();
                progress.Report((double)n / frames);
            }
            encoder.Finish();
            AddSound(timeline.Length + EditPlan.Second / 10); // pushes the last real sound out of the encoder
            Write();
            if (file is null) throw new MediaException("The video encoder made no video", 0);
            file.Flush(toDisk: true);
            file.Finish();
            file = null;

            void AddSound(long until)
            {
                while (written * EditPlan.Second / EditSound.Rate < until)
                {
                    sound.Read(plan, timeline, written, tracks);
                    if (clip.HasMix) for (var t = 0; t < tracks.Length; t++) Encode(t + 1, [tracks[t]]);
                    Encode(0, tracks);
                    written += EditSound.Block;
                }
            }

            void Encode(int track, float[][] sources)
            {
                for (var i = 0; i < samples.Length; i++)
                {
                    var sum = 0f;
                    foreach (var source in sources) sum += source[i];
                    samples[i] = (short)Math.Clamp(sum * 32767, -32768, 32767);
                }
                encoders[track].Add(samples);
            }

            void Write()
            {
                if (file is null)
                {
                    if (encoder.Sps is null || encoder.Pps is null) return;
                    file = new SessionFile(output, width, height, encoder.Sps, encoder.Pps, names);
                }
                for (var t = 0; t <= rings.Length; t++)
                {
                    var ring = t == 0 ? video : rings[t - 1];
                    var packets = ring.After(last[t]).Where(p => p.Time < timeline.Length).ToList();
                    if (packets.Count == 0) continue;
                    if (!file.Add(ring, packets, t)) throw new IOException("This drive is too slow to save the clip.");
                    last[t] = packets[^1];
                }
            }
        }
        finally
        {
            foreach (var texture in textures) { var t = texture; Com.Release(ref t); }
            foreach (var encoder in encoders) encoder.Dispose();
            foreach (var ring in rings) ring.Dispose();
            file?.Discard();
        }
    }

    /// <summary>Small pictures spread evenly over a clip, for the timeline.</summary>
    public static void Strip(string path, ClipDetails clip, int count, int height, long adapter, Action<int, int, byte[]> made, CancellationToken cancel)
    {
        MediaSource.PrepareThread();
        var width = Math.Max(2, height * clip.Width / clip.Height);
        using var graphics = Graphics.ForAdapter(adapter);
        using var reader = new PictureReader(graphics, path, clip.Width, clip.Height);
        // Halving a few times keeps fine detail from turning into noise.
        var steps = new List<Canvas>();
        try
        {
            for (int w = clip.Width / 2, h = clip.Height / 2; h > height * 3 / 2; w /= 2, h /= 2) steps.Add(new Canvas(graphics, w, h));
            steps.Add(new Canvas(graphics, width, height));
            for (var i = 0; i < count && !cancel.IsCancellationRequested; i++)
            {
                var picture = reader.At(clip.Length * (2 * i + 1) / (2 * count));
                foreach (var step in steps) { step.Clear(); step.Video(picture, Area.Full, Area.Full, 1); picture = step.Texture; }
                made(i, width, graphics.Read(picture, width, height));
            }
        }
        finally { foreach (var step in steps) step.Dispose(); }
    }
}
