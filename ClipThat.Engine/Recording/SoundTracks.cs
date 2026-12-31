using ClipThat.Core;

namespace ClipThat.Engine.Recording;

internal sealed record SoundTrack(string Name, PacketRing Ring, int BytesPerSecond, SoundApp? App = null)
{
    private long _heard = long.MinValue;

    /// <summary>When there was last anything to hear. Apps that were silent for a whole clip get no track in it.</summary>
    public long Heard => Volatile.Read(ref _heard);

    public void Listen(ReadOnlySpan<short> samples)
    {
        if (samples.ContainsAnyExceptInRange((short)-3, (short)3)) Volatile.Write(ref _heard, Clock.Now);
    }
}

/// <summary>Records every sound track of one recording. With more than the game, the first track is everything mixed, so any player plays it all.</summary>
internal sealed class SoundTracks : IDisposable
{
    private const int Full = 24000, Voice = 12000;

    private readonly List<AacEncoder> _encoders = [];
    private readonly List<SoundCapture> _captures = [];
    private readonly PhraseListener? _phrases;
    private volatile RecordingSettings _volumes;

    public static SoundTrack[] Create(RecordingSettings settings)
    {
        var apps = settings.Apps.Where(a => a.Enabled).ToList();
        if (!settings.Microphone && apps.Count == 0) return [New("Game", Full)];
        List<SoundTrack> tracks = [New(apps.Count == 0 ? "Game and microphone" : "Everything", Full), New("Game", Full)];
        if (settings.Microphone) tracks.Add(New("Microphone", Voice));
        tracks.AddRange(apps.Select(a => New(a.Name, Full, a)));
        return [.. tracks];
        SoundTrack New(string name, int rate, SoundApp? app = null) => new(name, new PacketRing((long)rate * (settings.Reach + 30) * 5 / 4), rate, app);
    }

    public SoundTracks(SoundTrack[] tracks, int processId, RecordingSettings settings, long start, Action<string, string?> trouble, Action phrase, Action<string> notice)
    {
        _volumes = settings;
        void microphone(string? problem) => trouble("microphone", problem);
        void game(string? problem) => trouble("sound", problem);
        try
        {
            foreach (var track in tracks) _encoders.Add(new AacEncoder(track.Ring, start, track.BytesPerSecond));
            if (settings.Voice) _phrases = new PhraseListener(phrase, notice);
            SoundOutput? listener = _phrases is null ? null : _phrases.Add;
            if (!settings.Microphone && listener is not null)
                _captures.Add(new Microphone(settings.MicrophoneDevice, TalkMode.Always, 0, start, _ => { }, microphone, listener)); // heard, never recorded
            if (tracks.Length == 1)
            {
                _captures.Add(new GameSound(processId, start, _encoders[0].Add, game) { Volume = () => _volumes.GameVolume });
                return;
            }

            var mixer = new Mixer(_encoders[0].Add, tracks.Length - 1);
            for (var i = 1; i < tracks.Length; i++)
            {
                var (track, encoder, source) = (tracks[i], _encoders[i], i - 1);
                void Output(ReadOnlySpan<short> samples)
                {
                    if (track.App is not null) track.Listen(samples);
                    encoder.Add(samples);
                    mixer.Add(source, samples);
                }
                void Ended() => mixer.End(source);
                _captures.Add(track.App is { } app ? new AppSound(app.Program, app.Name, processId, start, Output) { Ended = Ended, Volume = () => VolumeOf(app.Program) }
                    : source == 0 ? new GameSound(processId, start, Output, game) { Ended = Ended, Volume = () => _volumes.GameVolume }
                    : new Microphone(settings.MicrophoneDevice, settings.Talk, settings.TalkKey, start, Output, microphone, listener) { Ended = Ended, Volume = () => _volumes.MicrophoneVolume });
            }
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Applies new volumes from now on, without interrupting the recording.</summary>
    public void SetVolumes(RecordingSettings settings) => _volumes = settings;

    private int VolumeOf(string program)
    {
        foreach (var app in _volumes.Apps) if (app.Program == program) return app.Volume;
        return 100;
    }

    public void Dispose()
    {
        foreach (var capture in _captures) capture.Dispose();
        _phrases?.Dispose();
        foreach (var encoder in _encoders) encoder.Dispose();
    }
}
