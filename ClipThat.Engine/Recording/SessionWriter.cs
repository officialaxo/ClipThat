using ClipThat.Core;

namespace ClipThat.Engine.Recording;

/// <summary>
/// How long one run of a game has been recorded in full sessions, over all their parts. A game that is opened and closed again leaves
/// nothing behind, but the last part of a long one is kept however short it is.
/// </summary>
internal sealed class SessionTime(int processId)
{
    // A shorter time is only for tests.
    private static readonly long Least = (int.TryParse(Environment.GetEnvironmentVariable("CLIPTHAT_SHORT"), out var seconds) ? seconds : 60) * Clock.Second;
    private long _total;

    public int ProcessId => processId;
    public bool Enough(long more) => Interlocked.Add(ref _total, more) >= Least;
}

/// <summary>Copies everything recorded to disk once a second, from its own thread so a slow drive never holds up the game picture.</summary>
internal sealed class SessionWriter
{
    private const long KeepFree = 2_000_000_000, ShortSession = 10 * Clock.Second;

    private readonly string _clipFolder, _game;
    private readonly PacketRing _video;
    private readonly SoundTrack[] _sounds;
    private readonly Packet?[] _lastSounds;
    private readonly int _width, _height;
    private readonly Func<(byte[]? Sps, byte[]? Pps)> _headers;
    private readonly Action<string> _notice, _failed;
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread _thread;
    private SessionFile? _file;
    private Packet? _lastVideo;
    private long _start;
    private readonly System.Collections.Concurrent.ConcurrentQueue<long> _marks = new();

    public bool Mark(long time)
    {
        if (!_thread.IsAlive) return false; // stopped because the drive is full
        _marks.Enqueue(time);
        return true;
    }

    public SessionWriter(string clipFolder, string game, PacketRing video, SoundTrack[] sounds, int width, int height, Func<(byte[]?, byte[]?)> headers, Action<string> notice, Action<string> failed)
    {
        (_clipFolder, _game, _video, _sounds, _width, _height, _headers, _notice, _failed) = (clipFolder, game, video, sounds, width, height, headers, notice, failed);
        _lastSounds = new Packet?[sounds.Length];
        _thread = new Thread(Run) { IsBackground = true, Name = "Full session" };
        _thread.Start();
    }

    /// <summary>When it stopped by itself, or 0.</summary>
    public long FailedAt { get => Volatile.Read(ref _failedAt); private set => Volatile.Write(ref _failedAt, value); }
    private long _failedAt;

    /// <summary>Whether a new session could be recorded, with some room to spare so it doesn't stop again right away.</summary>
    public static bool HasRoom(string clipFolder)
    {
        try { return Directory.Exists(clipFolder) && new DriveInfo(Path.GetPathRoot(clipFolder)!).AvailableFreeSpace > KeepFree * 3 / 2; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private void Run()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(_clipFolder)!);
            for (var i = 1; ; i++)
            {
                var stopping = _stop.Wait(1000);
                if (drive.AvailableFreeSpace < KeepFree)
                {
                    Log.Write("Full session ended because the drive is almost full");
                    _failed("The clip drive is almost full");
                    FailedAt = Clock.Now;
                    return;
                }
                Copy();
                _file?.Flush(toDisk: i % 10 == 0);
                if (stopping) return;
            }
        }
        catch (Exception e)
        {
            Log.Write($"Error: full session stopped. {e}");
            _failed("The clip drive couldn't keep up or was removed");
            FailedAt = Clock.Now;
        }
    }

    private void Copy()
    {
        var video = _video.After(_lastVideo);
        if (_file is null)
        {
            var first = video.FindIndex(p => p.Key);
            if (first < 0 || _headers() is not ({ } sps, { } pps)) return;
            video.RemoveRange(0, first);
            _start = video[0].Time;
            _file = new SessionFile(ClipFiles.NewPath(_clipFolder, _game, DateTime.Now, session: true), _width, _height, sps, pps, _sounds.Select(s => s.Name).ToList());
        }
        if (!_file.Add(_video, video, track: 0)) throw new IOException("The drive is too slow");
        if (video.Count > 0) _lastVideo = video[^1];
        while (_marks.TryDequeue(out var mark)) _file.AddMark(mark);
        for (var i = 0; i < _sounds.Length; i++)
        {
            var sound = _sounds[i].Ring.After(_lastSounds[i]);
            sound.RemoveAll(p => p.Time < _start);
            if (!_file.Add(_sounds[i].Ring, sound, track: i + 1)) throw new IOException("The drive is too slow");
            if (sound.Count > 0) _lastSounds[i] = sound[^1];
        }
    }

    /// <summary>Writes what is left and returns the finished file, if there is one.</summary>
    public string? Finish(bool discardShort, SessionTime played)
    {
        _stop.Set();
        _thread.Join();
        if (_file is null) return null;
        try
        {
            var length = (_lastVideo?.Time ?? _start) - _start;
            if (!played.Enough(length) || discardShort && length < ShortSession)
            {
                _file.Discard();
                Log.Write($"Full session of {length / Clock.Second} seconds not kept");
                return null;
            }
            var path = _file.Finish();
            Log.Write($"Full session saved: {path}");
            return path;
        }
        catch (Exception e)
        {
            // Both files stay in place, and are tried again the next time ClipThat starts.
            Log.Write($"Error: full session not finished. {e}");
            _file.Dispose();
            _notice("The full session couldn't be finished. ClipThat will try again next time it starts.");
            return null;
        }
    }
}
