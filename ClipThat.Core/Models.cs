using System.Text.Json.Serialization;

namespace ClipThat.Core;

public sealed record GameEntry
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required string Path { get; init; }
    public bool Enabled { get; set; } = true;
    public DateTime? LastPlayed { get; init; }
    public GameSettings? Own { get; init; } // null when it follows the usual settings in everything
}

/// <summary>What one game does differently. Anything left empty follows the usual settings, also when those change later.</summary>
public sealed record GameSettings(RecordingMode? Mode = null, int? Seconds = null, ClipResolution? Resolution = null, int? Fps = null, ClipQuality? Quality = null, bool? Microphone = null)
{
    public RecordingSettings Over(RecordingSettings usual) => (usual with
    {
        Mode = Mode ?? usual.Mode,
        Seconds = Seconds ?? usual.Seconds,
        Resolution = Resolution ?? usual.Resolution,
        Fps = Fps ?? usual.Fps,
        Quality = Quality ?? usual.Quality,
        Microphone = Microphone ?? usual.Microphone,
    }).Validated();

    /// <summary>Null when nothing is different.</summary>
    public GameSettings? OrNothing() => this == new GameSettings() ? null : this;
}

public sealed class Settings
{
    public string? ClipFolder { get; set; }
    public int StorageLimit { get; set; } // in GB, 0 for no limit
    public bool CheckUpdates { get; set; } = true;
    public RecordingSettings Recording { get; set; } = new();
    public List<GameEntry> Games { get; set; } = [];
}

public sealed record RunningGame(string Key, string Name, string Path, int ProcessId);

public sealed record EngineState(
    RunningGame? Current,
    List<string> RunningKeys,
    List<GameEntry> Games,
    string? ClipFolder,
    bool StartWithWindows,
    RecordingSettings Recording,
    string? Problem,
    string? LastClip,
    string? Build,
    List<SavingClip> Saving,
    int StorageLimit,
    bool AdminGame, // the game runs as administrator and ClipThat does not
    bool CheckUpdates,
    string? Update); // a newer version that can be installed

/// <summary>
/// A clip being made. A full session is listed from its first moment until the game closes. A Quick Clip has a path once it is finished,
/// and stays listed for a moment after that so it can be seen.
/// </summary>
public sealed record SavingClip(int Id, string Game, DateTime Started, bool Session, string? Path = null);

/// <summary>Engine to app. Quit is true when the user chose Quit, so the app closes instead of restarting the engine.</summary>
public sealed record EngineMessage(EngineState? State, bool Quit = false);

public enum CommandKind { AddGame, SetGameEnabled, RemoveGame, SetClipFolder, SetStartWithWindows, SetRecording, SetStorageLimit, CheckStorage, SetGameSettings, SetCheckUpdates, UpdatesChecked }

/// <summary>App to engine.</summary>
public sealed record EngineCommand(CommandKind Kind, string? Target = null, bool Value = false, RecordingSettings? Recording = null, GameSettings? Game = null);

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(EngineMessage))]
[JsonSerializable(typeof(EngineCommand))]
public sealed partial class WireJson : JsonSerializerContext;

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Settings))]
public sealed partial class SettingsJson : JsonSerializerContext;
