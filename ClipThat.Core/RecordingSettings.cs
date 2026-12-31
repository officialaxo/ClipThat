namespace ClipThat.Core;

public enum ClipResolution { P720, P1080, P1440, Game }
public enum RecordingMode { QuickClip, FullSession }
public enum ClipQuality { Low, Medium, High }

/// <summary>When the microphone goes into clips. PressToMute stays muted until the key is pressed again.</summary>
public enum TalkMode { Always, PushToTalk, HoldToMute, PressToMute }

[Flags]
public enum KeyModifiers { None = 0, Alt = 1, Ctrl = 2, Shift = 4 } // same values Windows uses for hotkeys

/// <summary>An app whose sound goes into clips next to the game, such as Discord.</summary>
/// <param name="Program">Its file name, which stays the same when the app updates.</param>
public sealed record SoundApp(string Program, string Name, string Path, bool Enabled = true, int Volume = 100);

/// <summary>Compared by what it holds. Never changed in place, only replaced.</summary>
public sealed class SoundApps : List<SoundApp>
{
    public const int Most = 8;
    public SoundApps() { }
    public SoundApps(IEnumerable<SoundApp> apps) : base(apps) { }
    public override bool Equals(object? other) => other is SoundApps apps && this.SequenceEqual(apps);
    public override int GetHashCode() => Count;
}

/// <summary>Another key that saves a Quick Clip, with its own length. Key is 0 until the user has chosen one.</summary>
public sealed record ClipKey(int Key, KeyModifiers Modifiers, int Seconds);

/// <summary>Compared by what it holds. Never changed in place, only replaced.</summary>
public sealed class ClipKeys : List<ClipKey>
{
    public const int Most = 3;
    public ClipKeys() { }
    public ClipKeys(IEnumerable<ClipKey> keys) : base(keys) { }
    public override bool Equals(object? other) => other is ClipKeys keys && this.SequenceEqual(keys);
    public override int GetHashCode() => Count;
}

public sealed record RecordingSettings
{
    public const int Shortest = 15, Longest = 600;

    public RecordingMode Mode { get; set; }
    public int Seconds { get; set; } = 30;
    public ClipResolution Resolution { get; set; } = ClipResolution.P1080;
    public int Fps { get; set; } = 60;
    public ClipQuality Quality { get; set; } = ClipQuality.High;
    public int Key { get; set; } = 0x77; // F8
    public KeyModifiers Modifiers { get; set; }
    public ClipKeys ExtraKeys { get; set; } = [];
    public int BookmarkKey { get; set; } // 0 for none
    public KeyModifiers BookmarkModifiers { get; set; }

    /// <summary>The longest clip that any key can ask for, which is how much has to be kept ready.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Reach => ExtraKeys.Where(k => k.Key != 0).Select(k => k.Seconds).Append(Seconds).Max();

    // In percent. These change the clip, never what the user hears.
    public const int Loudest = 200;
    public int GameVolume { get; set; } = 100;
    public int MicrophoneVolume { get; set; } = 100;
    public SoundApps Apps { get; set; } = [];

    public bool Microphone { get; set; }
    public string? MicrophoneDevice { get; set; } // null follows the Windows default
    public bool Voice { get; set; } // saying "Clip that" saves a clip
    public TalkMode Talk { get; set; }
    public int TalkKey { get; set; } = 0x56; // V, for pushing to talk or to mute

    /// <summary>Only read, from settings saved before there was a choice of muting.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PushToTalk { get; set; }

    /// <summary>Replaces anything out of range, such as a hand-edited settings file.</summary>
    public RecordingSettings Validated() => this with
    {
        Seconds = Seconds is >= Shortest and <= Longest ? Seconds : 30,
        Mode = Enum.IsDefined(Mode) ? Mode : RecordingMode.QuickClip,
        Resolution = Enum.IsDefined(Resolution) ? Resolution : ClipResolution.P1080,
        Fps = Fps is 30 or 60 ? Fps : 60,
        Quality = Enum.IsDefined(Quality) ? Quality : ClipQuality.High,
        Modifiers = Modifiers & (KeyModifiers.Alt | KeyModifiers.Ctrl | KeyModifiers.Shift),
        Key = Key is > 0 and < 256 ? Key : 0x77,
        ExtraKeys = new((ExtraKeys ?? []).Where(k => k is not null).Take(ClipKeys.Most).Select(k => k with
        {
            Key = KeyNames.Allowed(k.Key, k.Modifiers) ? k.Key : 0,
            Seconds = k.Seconds is >= Shortest and <= Longest ? k.Seconds : 60,
        })),
        BookmarkKey = KeyNames.Allowed(BookmarkKey, BookmarkModifiers) ? BookmarkKey : 0,
        Talk = PushToTalk && Talk == TalkMode.Always ? TalkMode.PushToTalk : Enum.IsDefined(Talk) ? Talk : TalkMode.Always,
        PushToTalk = false,
        MicrophoneDevice = string.IsNullOrWhiteSpace(MicrophoneDevice) ? null : MicrophoneDevice,
        GameVolume = Math.Clamp(GameVolume, 0, Loudest),
        MicrophoneVolume = Math.Clamp(MicrophoneVolume, 0, Loudest),
        Apps = new((Apps ?? []).Where(a => !string.IsNullOrWhiteSpace(a?.Program) && !string.IsNullOrWhiteSpace(a.Name)).DistinctBy(a => a.Program.ToLowerInvariant())
            .Take(SoundApps.Most).Select(a => a with { Path = a.Path ?? "", Volume = Math.Clamp(a.Volume, 0, Loudest) })),
        TalkKey = KeyNames.CanTalk(TalkKey) ? TalkKey : 0x56,
    };

    /// <summary>Everything apart from what can change during a recording: its volumes and length.</summary>
    public RecordingSettings Fixed() => this with { Seconds = 0, GameVolume = 0, MicrophoneVolume = 0, Apps = new(Apps.Select(a => a with { Volume = 0 })) };

    /// <summary>Largest size that keeps the game's shape, fits the chosen resolution, and never enlarges.</summary>
    public (int Width, int Height) OutputSize(int gameWidth, int gameHeight)
    {
        var (maxWidth, maxHeight) = Resolution switch
        {
            ClipResolution.P720 => (1280, 720),
            ClipResolution.P1080 => (1920, 1080),
            ClipResolution.P1440 => (2560, 1440),
            _ => (3840, 2160),
        };
        var scale = Math.Min(1.0, Math.Min((double)maxWidth / gameWidth, (double)maxHeight / gameHeight));
        return (Even(gameWidth * scale), Even(gameHeight * scale));
        static int Even(double size) => Math.Max(180, (int)Math.Round(size / 2) * 2);
    }

    public int Bitrate(int width, int height)
    {
        var bitsPerPixel = Quality switch { ClipQuality.Low => 0.10, ClipQuality.Medium => 0.16, _ => 0.24 };
        var framesWorth = Fps == 60 ? 60 : 36; // fewer frames change more from one to the next
        return (int)Math.Clamp(width * (double)height * framesWorth * bitsPerPixel, 2_000_000, 80_000_000);
    }
}
