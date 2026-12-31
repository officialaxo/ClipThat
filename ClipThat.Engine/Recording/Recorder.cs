using System.Runtime.InteropServices;
using ClipThat.Core;

namespace ClipThat.Engine.Recording;

/// <summary>Keeps the last stretch of one game ready to save.</summary>
internal sealed partial class Recorder
{
    private const long SizeSettleTime = 2 * Clock.Second, SessionRetry = 10 * Clock.Second;

    private sealed class Buffers(PacketRing video, SoundTrack[] sounds, VideoEncoder encoder, int width, int height)
    {
        private int _users = 1;
        public PacketRing Video => video;
        public SoundTrack[] Sounds => sounds;
        public VideoEncoder Encoder => encoder;
        public int Width => width;
        public int Height => height;

        // A clip being saved keeps the recording alive, even if the game closes.
        public bool Hold()
        {
            lock (this) { if (_users == 0) return false; _users++; return true; }
        }

        public void Free()
        {
            lock (this) { if (--_users > 0) return; }
            video.Dispose();
            foreach (var sound in sounds) sound.Ring.Dispose();
        }
    }

    private readonly RunningGame _game;
    private readonly RecordingSettings _settings;
    private readonly string _clipFolder;
    private readonly Func<nint> _window;
    private readonly Action<string, string?> _trouble;
    private string? _pictureTrouble;
    private readonly Action _sessionStarted;
    private readonly Action<string?> _sessionSaved;
    private readonly Action<string> _notice;
    private readonly Action _phrase;
    private readonly SessionTime _played;
    private readonly TaskCompletionSource _done = new();
    private readonly ManualResetEventSlim _stop = new(false);
    private volatile Buffers? _buffers;
    private volatile SessionWriter? _session;
    private volatile SoundTracks? _soundTracks;
    private volatile RecordingSettings _latest;

    public Recorder(RunningGame game, RecordingSettings settings, string clipFolder, Func<nint> window, Action<string, string?> trouble, Action sessionStarted, Action<string?> sessionSaved, Action<string> notice, Action phrase, SessionTime played)
    {
        (_game, _settings, _clipFolder, _window, _trouble, _sessionStarted) = (game, settings, clipFolder, window, trouble, sessionStarted);
        (_sessionSaved, _notice, _phrase, _latest, _played) = (sessionSaved, notice, phrase, settings, played);
        new Thread(Run) { IsBackground = true, Name = "Recorder", Priority = ThreadPriority.Highest }.Start();
    }

    public void Stop() => _stop.Set();

    /// <summary>Completes once recording has ended and any full session is saved.</summary>
    public Task Done => _done.Task;

    /// <summary>Changes the clip lengths and volumes without losing what is recorded. Returns false when that needs more room than was reserved.</summary>
    public bool TryChange(RecordingSettings settings)
    {
        if (settings.Reach > _settings.Reach) return false;
        _latest = settings;
        _soundTracks?.SetVolumes(settings);
        return true;
    }

    private void Run()
    {
        try
        {
            while (!_stop.IsSet)
            {
                // Recording begins as soon as the game has a window, whether or not it is in front.
                if (GamePicture.Area(_game.ProcessId, _window(), out var monitor) is { } area) Record(monitor, area);
                else _stop.Wait(200);
            }
        }
        catch (Exception e)
        {
            Log.Write($"Error: recording stopped. {e}");
            if (!_stop.IsSet) _trouble("recording", e switch
            {
                MediaException known => known.What,
                IOException or UnauthorizedAccessException => "The clip drive can't be used",
                _ => "Something went wrong",
            });
        }
        finally { _done.SetResult(); }
    }

    /// <summary>Records until stopped, or until the game settles on a different size or monitor.</summary>
    private void Record(nint monitor, Rect area)
    {
        var (width, height) = _settings.OutputSize(area.Width, area.Height);
        var bitrate = _settings.Bitrate(width, height);
        using var graphics = new Graphics(monitor);
        var video = NewVideoRing(bitrate);
        var sounds = SoundTracks.Create(_settings);
        VideoEncoder? encoder = null;
        SoundTracks? recording = null;
        SessionWriter? session = null;
        var restarting = false;
        Buffers? buffers = null;
        var timer = CreateWaitableTimerEx(0, 0, 2, 0x1F0003);
        try
        {
            encoder = new VideoEncoder(graphics, video, width, height, _settings.Fps, bitrate);
            using var picture = new GamePicture(graphics, _game.ProcessId, _window, width, height);
            var start = Clock.Now;
            recording = new SoundTracks(sounds, _game.ProcessId, _settings, start, _trouble, _phrase, _notice);
            recording.SetVolumes(_latest);
            _soundTracks = recording;
            buffers = new Buffers(video, sounds, encoder, width, height);
            _buffers = buffers;
            _trouble("recording", null);
            if (_settings.Mode == RecordingMode.FullSession)
            {
                picture.Preview = new SessionPreview(graphics);
                session = new SessionWriter(_clipFolder, _game.Name, video, sounds, width, height, () => (encoder.Sps, encoder.Pps), _notice, reason => _trouble("session", reason));
                _session = session;
                _trouble("session", null);
                _sessionStarted();
            }
            Log.Write($"Recording {_game.Name} at {width}x{height}, {_settings.Fps} FPS, {bitrate / 1_000_000.0:0.#} Mbps");

            var held = GamePicture.HeldFrames(_settings.Fps);
            long frame = 0, changedAt = 0;
            while (!_stop.IsSet)
            {
                frame++;
                var due = start + frame * Clock.Second / _settings.Fps;
                var now = Clock.Now;
                if (now > due + Clock.Second / 10) frame = (now - start) * _settings.Fps / Clock.Second; // fell behind, so skip ahead
                else if (now < due)
                {
                    // Only while the encoder is behind, it is looked after between frames too.
                    for (; encoder.Behind && due - now > 2 * Clock.Millisecond; now = Clock.Now) { Sleep(timer, Clock.Millisecond); encoder.Work(); }
                    if (now < due) Sleep(timer, due - now);
                }

                now = Clock.Now;
                var target = encoder.NextFrame();
                // Pictures are held briefly for privacy, so they are stamped with the time they were taken.
                if (target != 0 && picture.Render(target, now))
                    encoder.Submit(start + (frame - held) * Clock.Second / _settings.Fps);

                if (frame % 30 != 0) continue;
                if (picture.Trouble != _pictureTrouble) _trouble("picture", _pictureTrouble = picture.Trouble);
                if (session is { FailedAt: > 0 } && now - session.FailedAt > SessionRetry && frame % 300 == 0 && SessionWriter.HasRoom(_clipFolder))
                {
                    Log.Write("Starting a new full session");
                    break;
                }
                var current = GamePicture.Area(_game.ProcessId, _window(), out var currentMonitor);
                var same = current is not { } c || (currentMonitor == monitor && Graphics.AreaOf(monitor) == graphics.MonitorArea && _settings.OutputSize(c.Width, c.Height) == (width, height));
                if (same) changedAt = 0;
                else if (changedAt == 0) changedAt = now;
                else if (now - changedAt > SizeSettleTime) { Log.Write("The game changed size or monitor"); restarting = true; break; }
            }
            if (encoder.Skipped > 0) Log.Write($"Frames skipped while the encoder was busy: {encoder.Skipped} of {frame}");
        }
        finally
        {
            _buffers = null;
            _soundTracks = null;
            _session = null;
            CloseHandle(timer);
            recording?.Dispose();
            if (session is not null)
            {
                string? saved = null;
                // A few seconds before a size change is only the game starting up.
                try { saved = session.Finish(discardShort: restarting, _played); }
                finally { _sessionSaved(saved); }
            }
            encoder?.Dispose();
            if (buffers is not null) buffers.Free();
            else { video.Dispose(); foreach (var sound in sounds) sound.Ring.Dispose(); }
        }
    }

    /// <summary>Up to a minute stays in memory. Longer lengths use a file on the drive the user chose for clips.</summary>
    private PacketRing NewVideoRing(int bitrate)
    {
        var spare = Math.Max(10, _settings.Reach / 3);
        var size = bitrate / 8L * (_settings.Reach + spare);
        if (_settings.Reach <= 60) return new PacketRing(size);
        var file = Path.Combine(_clipFolder, ".clipthat-buffer");
        var free = new DriveInfo(Path.GetPathRoot(_clipFolder)!).AvailableFreeSpace;
        if (free < size + 500_000_000) throw new MediaException("The clip drive is almost full", 0);
        for (var i = 0; ; i++)
        {
            try
            {
                var path = i == 0 ? file : file + i;
                var ring = new PacketRing(size, path);
                File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.Temporary);
                return ring;
            }
            catch (IOException) when (i < 5) { } // an earlier recording is still finishing a save
        }
    }

    /// <summary>Marks the stretch that ends now. Run the result on another thread to save it and get the new file.</summary>
    public Func<string> Clip(int seconds)
    {
        var end = Clock.Now;
        var buffers = _buffers;
        if (buffers is null || !buffers.Hold()) return () => throw new IOException("Nothing has been recorded yet");
        return () => Save(buffers, end, seconds);
    }

    /// <summary>Marks this moment in the full session. Returns false when none is being recorded.</summary>
    public bool Bookmark() => _session?.Mark(Clock.Now) == true;

    private string Save(Buffers buffers, long end, int seconds)
    {
        try
        {
            // The last frames are still being compressed.
            var from = end - seconds * Clock.Second;
            for (var i = 0; i < 60 && !(buffers.Video.Last?.Time >= end - Clock.Second / 10 && buffers.Sounds.All(s => s.Ring.Last?.Time >= end - Clock.Second / 10)); i++) Thread.Sleep(10);

            var video = buffers.Video.Between(from, end);
            if (video.Count == 0 || buffers.Encoder.Sps is not { } sps || buffers.Encoder.Pps is not { } pps) throw new IOException("Nothing has been recorded yet");
            var kept = buffers.Sounds.Where(s => s.App is null || s.Heard >= video[0].Time).ToList();
            if (kept.Count == 2) kept.RemoveAt(0); // only the game is left, so there is nothing to mix
            var sounds = kept.Select(s => new AudioTrack(s.Ring, s.Ring.Between(video[0].Time, end), s.Name)).ToList();

            if (!Directory.Exists(_clipFolder)) throw new IOException("The clip folder can't be found");
            var needed = video.Sum(p => (long)p.Length) + 50_000_000;
            if (new DriveInfo(Path.GetPathRoot(_clipFolder)!).AvailableFreeSpace < needed) throw new IOException("The clip drive is full");

            var path = ClipFiles.NewPath(_clipFolder, _game.Name, DateTime.Now);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var unfinished = path + ".part";
            try
            {
                using (var file = new FileStream(unfinished, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    Mp4.Write(file, new VideoTrack(buffers.Video, video, buffers.Width, buffers.Height, sps, pps), sounds);
                File.Move(unfinished, path);
            }
            catch { File.Delete(unfinished); throw; }
            Log.Write($"Clip saved in {(Clock.Now - end) / Clock.Millisecond} ms: {path}");
            return path;
        }
        finally { buffers.Free(); }
    }

    internal static void Sleep(nint timer, long time)
    {
        var due = -time;
        if (timer == 0 || SetWaitableTimer(timer, ref due, 0, 0, 0, 0) == 0) Thread.Sleep((int)(time / Clock.Millisecond));
        else _ = WaitForSingleObject(timer, 100);
    }

    [LibraryImport("kernel32", EntryPoint = "CreateWaitableTimerExW")] internal static partial nint CreateWaitableTimerEx(nint security, nint name, uint flags, uint access);
    [LibraryImport("kernel32")] private static partial int SetWaitableTimer(nint timer, ref long due, int period, nint routine, nint argument, int resume);
    [LibraryImport("kernel32")] private static partial uint WaitForSingleObject(nint handle, uint milliseconds);
    [LibraryImport("kernel32")] internal static partial int CloseHandle(nint handle);
}
